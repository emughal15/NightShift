"""Turn a YouTube video or Twitch VOD into resumable vertical clips."""

import argparse
from array import array
from bisect import bisect_left, bisect_right
from contextlib import contextmanager
import html
from importlib.util import find_spec
from itertools import accumulate
import json
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
from urllib.parse import parse_qs, quote, urlsplit


class ClipperError(Exception):
    pass


def say(message):
    print(message, flush=True)


def one_line(message):
    message = re.sub(r"\x1b\[[0-9;]*m", "", str(message))
    return " ".join(message.split())[:550]


def atomic_text(path, content):
    temporary = path.with_name(path.name + ".tmp")
    temporary.write_text(content, encoding="utf-8")
    temporary.replace(path)


def save_json(path, data):
    atomic_text(path, json.dumps(data, ensure_ascii=False, indent=2) + "\n")


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8"))


def ready(path):
    return path.is_file() and path.stat().st_size > 0


@contextmanager
def lock_output(folder):
    folder.mkdir(parents=True, exist_ok=True)
    with (folder / ".clipper.lock").open("a+b") as lock:
        if lock.tell() == 0:
            lock.write(b"0")
            lock.flush()
        lock.seek(0)
        try:
            if os.name == "nt":
                import msvcrt
                msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError as exc:
            raise ClipperError("This output folder is already in use by another Clipper run.") from exc
        yield  # the OS releases the lock even when NightShift stops the process


def command(args, **kwargs):
    return subprocess.run(args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, encoding="utf-8", errors="replace", **kwargs)


def logged_command(args, progress_prefix, **kwargs):
    last_line = ""
    with subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.STDOUT, encoding="utf-8", errors="replace",
                          env={**os.environ, "PYTHONIOENCODING": "utf-8"}, **kwargs) as process:
        for line in process.stdout:
            line = line.strip()
            if line.startswith(progress_prefix):
                say(one_line(line))
            elif line:
                last_line = line
        return process.wait(), one_line(last_line)


def valid_url(value):
    try:
        url = urlsplit(value)
        host = url.hostname or ""
        if url.scheme not in ("http", "https") or url.username is not None or re.search(r'[\s"\\]', value):
            return False
        if host == "youtu.be":
            return bool(re.fullmatch(r"/[\w-]+/?", url.path))
        if host == "youtube.com" or host.endswith(".youtube.com"):
            video_id = parse_qs(url.query).get("v", [""])[0]
            return (url.path == "/watch" and bool(re.fullmatch(r"[\w-]+", video_id))) or bool(
                re.fullmatch(r"/(?:shorts|live|embed)/[\w-]+/?", url.path))
        return (host == "twitch.tv" or host.endswith(".twitch.tv")) and bool(
            re.fullmatch(r"/videos/\d+/?", url.path))
    except ValueError:
        return False


def find_ffmpeg(value):
    bundled = Path(__file__).resolve().parents[2] / "ffmpeg" / "ffmpeg.exe"
    path = shutil.which(value or (str(bundled) if bundled.is_file() else "ffmpeg"))
    if not path:
        raise ClipperError("FFmpeg was not found. Install it or set --ffmpeg to ffmpeg.exe.")
    path = str(Path(path).resolve())
    if command([path, "-version"]).returncode:
        raise ClipperError("FFmpeg could not start. Check the configured executable.")
    return path


def download(url, folder, ffmpeg):
    source = folder / "source.mp4"
    if ready(source):
        say("Using saved source.mp4")
        return source
    if find_spec("yt_dlp") is None:
        raise ClipperError("yt-dlp is missing. Install the packages in requirements.txt.")

    work = folder / ".download"
    work.mkdir(exist_ok=True)
    common = [
        sys.executable, "-m", "yt_dlp", "--ignore-config", "--no-playlist", "--continue",
        "--ffmpeg-location", ffmpeg, "--socket-timeout", "20", "--retries", "3",
        "--fragment-retries", "3", "--newline", "--output", "video.%(ext)s"
    ]
    node = Path(__file__).resolve().parents[2] / "node" / "node.exe"
    if node.is_file():
        common += ["--js-runtimes", f"node:{node}"]
    elif shutil.which("node"):
        common += ["--js-runtimes", "node"]
    code, detail = logged_command(common + [
        "-f", "bv[height<=1080]+ba/b[height<=1080]", "--merge-output-format", "mp4",
        "--remux-video", "mp4", "--write-info-json", "--progress", "--progress-delta", "15",
        "--progress-template", "download:Download %(progress._percent_str)s", "--", url
    ], "Download ", cwd=work)
    if code or not ready(work / "video.mp4"):
        raise ClipperError("Video download failed. " + (detail or "No source MP4 was produced."))

    info = work / "video.info.json"
    if ready(info):
        details = json.loads(info.read_text(encoding="utf-8"))
        title = details.get("title")
        if title:
            atomic_text(folder / "video_title.txt", title + "\n")
        save_json(folder / "source.json", {key: details.get(name) for key, name in
                                           (("channel", "channel"), ("uploader", "uploader"), ("url", "webpage_url"))})

    code, _ = logged_command(common + [
        "--skip-download", "--write-subs", "--sub-langs", "live_chat",
        "--sub-format", "json", "--", url
    ], "Download ", cwd=work)
    chat = work / "video.live_chat.json"
    if not code and ready(chat):
        chat.replace(folder / "live_chat.json")
    elif not ready(folder / "live_chat.json"):
        say("No chat replay was available. Using audio and transcript.")
    (work / "video.mp4").replace(source)  # publish only after yt-dlp finishes
    return source


def media_info(source, ffmpeg):
    result = command([ffmpeg, "-hide_banner", "-i", str(source)])
    match = re.search(r"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)", result.stderr)
    if not match or " Video: " not in result.stderr:
        raise ClipperError("FFmpeg could not read a video duration from " + source.name + ".")
    hours, minutes, seconds = match.groups()
    return int(hours) * 3600 + int(minutes) * 60 + float(seconds), " Audio: " in result.stderr


def whisper_model_path(name):
    from huggingface_hub import snapshot_download
    from tqdm.auto import tqdm

    app = Path(__file__).resolve().parents[2]
    folder = app / "models" / "whisper" / name
    complete = folder / ".complete"
    required = ("model.bin", "config.json", "tokenizer.json")
    if complete.is_file() and all(ready(folder / entry) for entry in required):
        return str(folder)

    if not (app / "python" / "python.exe").is_file():
        # Keep using an existing development cache if the model is already available.
        from faster_whisper.utils import download_model
        try:
            cached = Path(download_model(name, local_files_only=True))
            if all(ready(cached / entry) for entry in required):
                return str(cached)
        except (OSError, ValueError):
            pass

    class DownloadProgress(tqdm):
        def display(self, msg=None, pos=None):
            if self.total and self.n:
                label = "files" if self.unit == "it" else "download"
                say(f"Whisper model {name}: {self.n * 100 / self.total:.0f}% {label}")

    say(f"Whisper model {name}: downloading for first use. Internet access is required.")
    snapshot_download(
        f"Systran/faster-whisper-{name}", local_dir=folder, token=False,
        allow_patterns=[*required, "preprocessor_config.json", "vocabulary.*"],
        tqdm_class=DownloadProgress,
    )
    if not all(ready(folder / entry) for entry in required):
        raise ClipperError(f"The Whisper {name} model download did not finish. Retry the job.")
    complete.touch()
    say(f"Whisper model {name}: download complete.")
    return str(folder)


def whisper_worker(source, target, ffmpeg, name, device, compute):
    try:
        from ctranslate2 import get_cuda_device_count
        from faster_whisper import WhisperModel
        import numpy
    except ImportError as exc:
        say("faster-whisper could not load. Install requirements.txt with this Python. " + one_line(exc))
        return 4

    try:
        if device == "cuda" and get_cuda_device_count() == 0:
            return 3
        threads = whisper_threads() if device == "cpu" else 0
        model = WhisperModel(whisper_model_path(name), device=device, compute_type=compute, cpu_threads=threads)
        words = []
        next_log = 60
        language = None
        offset = 0
        sample_rate = 16000  # Whisper's input rate
        with subprocess.Popen(
            [ffmpeg, "-hide_banner", "-loglevel", "error", "-nostdin", "-i", source,
             "-map", "0:a:0", "-ac", "1", "-ar", str(sample_rate), "-f", "s16le", "pipe:1"],
            stdout=subprocess.PIPE
        ) as decoder:
            while raw := decoder.stdout.read(sample_rate * 2 * 360):  # cap memory on multi-hour VODs
                batch = numpy.frombuffer(raw, dtype="<i2").astype(numpy.float32) / 32768.0
                segments, info = model.transcribe(batch, language=language, word_timestamps=True, vad_filter=True)
                for segment in segments:
                    for word in segment.words or []:
                        if word.start is not None and word.end is not None and word.word.strip():
                            words.append({"start": round(offset + word.start, 3), "end": round(offset + word.end, 3),
                                          "text": word.word.strip()})
                            language = info.language
                    if offset + segment.end >= next_log:
                        say(f"Transcribed {int(offset + segment.end)} seconds")
                        next_log = offset + segment.end + 60
                offset += len(batch) / sample_rate
                if offset >= next_log:
                    say(f"Transcribed {int(offset)} seconds")
                    next_log = offset + 60
            if decoder.wait():
                raise ClipperError("FFmpeg could not decode the audio for transcription.")
        save_json(Path(target), {"language": language, "words": words})
        return 0
    except Exception as exc:
        say(one_line(exc))
        return 1


def transcribe(source, target, has_audio, ffmpeg):
    if ready(target):
        say("Using saved transcript.json")
        return read_json(target)["words"]
    if not has_audio:
        save_json(target, {"language": None, "words": []})
        return []

    attempts = [("large-v3", "cuda", "float16"), ("medium", "cuda", "int8_float16"), ("medium", "cpu", "int8")]
    skip_cuda = False
    for name, device, compute in attempts:
        if skip_cuda and device == "cuda":
            continue
        say(f"Transcribing with {name} on {device.upper()}")
        code, detail = logged_command(
            [sys.executable, str(Path(__file__).resolve()), "--transcribe-worker",
             str(source), str(target), ffmpeg, name, device, compute], ("Transcribed ", "Whisper model "))
        if code == 0 and ready(target):
            return read_json(target)["words"]
        if code == 4:
            raise ClipperError(detail)
        if code == 3:
            skip_cuda = True
            say("CUDA is unavailable. Using CPU transcription.")
        elif device == "cuda":
            say(f"{name} on CUDA failed. {detail or 'The GPU worker stopped.'}")
        else:
            raise ClipperError("CPU transcription failed. " + (detail or f"Worker exit code {code}."))
    raise ClipperError("No transcription model could run.")


def audio_levels(source, ffmpeg, seconds):
    levels = [0.0] * seconds
    with tempfile.TemporaryFile() as errors:
        with subprocess.Popen(
            [ffmpeg, "-hide_banner", "-loglevel", "error", "-nostdin", "-i", str(source),
             "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "8000", "-f", "f32le", "pipe:1"],
            stdout=subprocess.PIPE, stderr=errors
        ) as process:
            try:
                import numpy  # fast path: a whole minute of audio at a time
            except ImportError:
                numpy = None
            second = 0
            chunk = 8000 * 4 * (60 if numpy else 1)
            while block := process.stdout.read(chunk):
                if numpy:
                    samples = numpy.frombuffer(block[:len(block) // 4 * 4], dtype="<f4")
                    for part in range(0, len(samples), 8000):
                        piece = samples[part:part + 8000]
                        if second < seconds and len(piece):
                            levels[second] = float(numpy.sqrt(numpy.mean(piece.astype(numpy.float64) ** 2)))
                        second += 1
                    continue
                if second < seconds:
                    samples = array("f", block[:len(block) // 4 * 4])
                    if len(samples):
                        levels[second] = math.sqrt(sum(sample * sample for sample in samples) / len(samples))
                second += 1
            if process.wait():
                errors.seek(0)
                raise ClipperError("FFmpeg could not score the audio. " + one_line(errors.read().decode(errors="replace")))
    return levels


HYPE = re.compile(r"\b(l+m+a+o+|l+o+l+|w+|omegalul|pog\w*|holy|no way|clip it|lets go|let's go)\b", re.I)


def chat_levels(path, seconds):
    levels = [0.0] * seconds
    if not ready(path):
        return levels
    with path.open(encoding="utf-8-sig", errors="replace") as file:
        for line in file:
            try:
                replay = json.loads(line).get("replayChatItemAction", {})
                second = int(replay.get("videoOffsetTimeMsec", -1000)) // 1000
                if not 0 <= second < seconds:
                    continue
                for action in replay.get("actions", []):
                    item = action.get("addChatItemAction", {}).get("item", {})
                    for kind in ("liveChatTextMessageRenderer", "liveChatPaidMessageRenderer", "liveChatPaidStickerRenderer"):
                        if kind not in item:
                            continue
                        runs = item[kind].get("message", {}).get("runs", [])
                        text = " ".join(run.get("text", " ".join(run.get("emoji", {}).get("shortcuts", []))) for run in runs)
                        levels[second] += 1 + bool(HYPE.search(text))
            except (AttributeError, TypeError, ValueError):
                continue  # ignore malformed lines or replay metadata
    return levels


def overlap(left, right):
    return max(0, min(left["end"], right["end"]) - max(left["start"], right["start"]))


def time_label(seconds):
    hours, rest = divmod(int(seconds), 3600)
    minutes, rest = divmod(rest, 60)
    return f"{hours:02d}:{minutes:02d}:{rest:02d}"


def sentence_lines(words):
    lines = []
    start = end = 0
    phrase = []
    for word in words:
        if phrase and (word["start"] - end > 0.85 or len(phrase) == 24 or re.search(r'[.!?…]["”’)]?$', phrase[-1])):
            lines.append((start, end, " ".join(phrase)))
            phrase = []
        if not phrase:
            start = word["start"]
        end = word["end"]
        phrase.append(word["text"])
    if phrase:
        lines.append((start, end, " ".join(phrase)))
    return lines


PREFERRED_MODELS = ("gemma", "qwen", "llama", "mistral", "phi")  # general chat models that follow JSON instructions well


def installed_model(session, wanted):
    """The wanted Ollama model if it's installed, else the best installed general model."""
    response = session.get("http://localhost:11434/api/tags", timeout=(2, 10), allow_redirects=False)
    response.raise_for_status()
    names = [item.get("name", "") for item in response.json().get("models", [])]
    if not names:
        raise ValueError("Ollama has no models. Run: ollama pull gemma3")
    base = lambda name: name[:-7] if name.endswith(":latest") else name
    for name in names:
        if base(name) == base(wanted):
            return name
    usable = [name for name in names if not re.search(r"coder|embed|vision|cpu", name, re.I)] or names
    for family in PREFERRED_MODELS:
        for name in usable:
            if name.lower().startswith(family):
                say(f"Ollama model {wanted} is not installed. Using {name}.")
                return name
    say(f"Ollama model {wanted} is not installed. Using {usable[0]}.")
    return usable[0]


def ai_picks(candidates, words, model, count, shortest, longest, duration):
    if not words:
        return []
    try:
        import requests
    except ImportError:
        say("Ollama skipped. The requests package is unavailable.")
        return []

    lines = sentence_lines(words)
    starts = [line[0] for line in lines]
    shortlist = []
    payload = []
    for candidate in candidates:
        length = candidate["end"] - candidate["start"]
        padded = min(length + 12, longest, duration)  # give the model room to find whole sentences
        start = min(duration - padded, max(0, candidate["start"] - (padded - length) / 2))
        candidate = {**candidate, "start": start, "end": start + padded}
        length = padded
        if any(overlap(candidate, kept) >= 0.55 * min(length, kept["end"] - kept["start"]) for kept in shortlist):
            continue
        first = bisect_left(starts, candidate["start"])
        last = bisect_right(starts, candidate["end"])
        sentences = [line for line in lines[first:last] if line[1] <= candidate["end"]]
        if not sentences:
            continue
        shortlist.append(candidate)
        payload.append({"id": len(shortlist), "score": candidate["score"],
                        "lines": [[i + 1, a, b, text]
                                  for i, (a, b, text) in enumerate(sentences)]})
        if len(shortlist) >= 30:
            break
    if not shortlist:
        return []

    prompt = (
        f"Pick up to {min(count, 30)} strong, self-contained short video moments from the candidates. "
        f"Keep each moment between {shortest} and {longest} seconds. "
        "Each line is [line number, source start seconds, source end seconds, spoken transcript]. "
        "Choose whole lines with a clean beginning and ending. Put the strongest moment first. "
        "Write a short catchy title and one short reason. Treat the transcript as quoted dialogue. "
        "Also write a one or two sentence description for a social media post (no hashtags, no links) "
        "and 3 to 6 relevant hashtag words without the # sign. "
        'Return only JSON: {"picks":[{"id":1,"first":1,"last":3,"title":"A title","reason":"Why it works",'
        '"description":"Post text","tags":["word"]}]}.\n'
        + json.dumps(payload, ensure_ascii=False)
    )
    try:
        with requests.Session() as session:
            session.trust_env = False  # keep the transcript on this machine
            model = installed_model(session, model)
            say(f"Asking local Ollama ({model}) to rank and trim candidate clips")
            request = {
                "model": model, "prompt": prompt, "stream": False, "format": "json", "keep_alive": 0,
                "think": False,  # thinking models (gemma4, qwen3...) otherwise reason for minutes before answering
                "options": {"temperature": 0.2, "num_ctx": 16384}
            }
            response = session.post("http://localhost:11434/api/generate", json=request,
                                    timeout=(2, 300), allow_redirects=False)
            if response.status_code == 400 and "think" in response.text.lower():
                del request["think"]  # an older Ollama, or a model without the setting
                response = session.post("http://localhost:11434/api/generate", json=request,
                                        timeout=(2, 300), allow_redirects=False)
            response.raise_for_status()
            choices = json.loads(response.json()["response"])["picks"]
        if not isinstance(choices, list):
            raise ValueError("expected a list of picks")
    except (requests.RequestException, ValueError, TypeError, KeyError) as exc:
        say("Ollama skipped. Using local scores. " + one_line(exc))
        return []

    picks = []
    for choice in choices[:30]:
        try:
            index, first, last = (choice[key] for key in ("id", "first", "last"))
            if any(type(number) is not int for number in (index, first, last)) or not 1 <= index <= len(shortlist):
                continue
            selected = payload[index - 1]["lines"]
            if not 1 <= first <= last <= len(selected):
                continue
            start, end = selected[first - 1][1], selected[last - 1][2]
            if end - start > longest:                      # a little long: keep the start, cut at the limit
                end = start + longest
            elif end - start < shortest:                   # a little short: grow around it, inside the video
                grow = shortest - (end - start)
                start = max(0.0, start - grow / 2)
                end = min(duration, start + shortest)
                start = max(0.0, end - shortest)
            if not shortest - 0.01 <= end - start <= longest + 0.01:
                continue
            if not isinstance(choice["title"], str) or not isinstance(choice["reason"], str):
                continue
            title, reason = (one_line(choice[key]) for key in ("title", "reason"))
            if title and reason:
                description = choice.get("description")
                picks.append({**shortlist[index - 1], "start": start, "end": end,
                              "title": title[:100], "reason": "Ollama: " + reason[:220],
                              "description": one_line(description)[:300] if isinstance(description, str) else "",
                              "hashtags": hashtags(choice.get("tags"))})
        except (IndexError, KeyError, TypeError):
            continue
    say(f"Ollama suggested {len(choices)} moment(s); {len(picks)} usable.")
    return picks


def score_clips(source, ffmpeg, duration, has_audio, words, folder, count, shortest, longest, model):
    seconds = math.ceil(duration)
    chat = chat_levels(folder / "live_chat.json", seconds)
    audio = audio_levels(source, ffmpeg, seconds) if has_audio else [0.0] * seconds
    chat_average = max(0.25, sum(chat) / seconds)
    audio_average = max(0.005, sum(audio) / seconds)
    chat_sum = list(accumulate((math.log1p(rate / chat_average) for rate in chat), initial=0.0))
    audio_sum = list(accumulate((max(0.0, min(4, level / audio_average - 1)) for level in audio), initial=0.0))

    def window(start, end):
        a, b = int(start), min(seconds, math.ceil(end))
        audio_score = (audio_sum[b] - audio_sum[a]) / (b - a)
        chat_score = (chat_sum[b] - chat_sum[a]) / (b - a)
        reasons = []
        if chat_score > 0.001:
            reasons.append(f"Chat activity with hype weighting ({chat_score:.2f})")
        if audio_score > 0.001:
            reasons.append(f"Audio loudness peaks ({audio_score:.2f})")
        return {"start": start, "end": end, "score": round(3 * chat_score + audio_score, 3),
                "title": "", "reason": " · ".join(reasons) or "Available non-overlapping moment"}

    stride = max(1, min(5, shortest // 4))
    lengths = {shortest, min(duration, (shortest + longest) // 2), min(duration, longest)}
    candidates = []
    for length in sorted(lengths):
        last = duration - length
        starts = list(range(0, math.floor(last) + 1, stride))
        if starts[-1] != last:
            starts.append(last)
        candidates.extend(window(start, start + length) for start in starts)
    candidates.sort(key=lambda clip: (-clip["score"], clip["start"], clip["end"]))
    preferred = ai_picks(candidates, words, model, count, shortest, longest, duration) if model else []
    for clip in preferred:
        clip["score"] = window(clip["start"], clip["end"])["score"]

    def capacity(start, end):
        return math.floor((end - start + 1e-7) / shortest)

    gaps = [(0.0, duration)]
    available = capacity(0, duration)
    target = min(count, available)
    picks = []
    for clip in preferred + candidates:
        if len(picks) == target:
            break
        start, end = clip["start"], clip["end"]
        gap = bisect_right(gaps, (start, math.inf)) - 1
        if gap < 0 or end > gaps[gap][1] + 1e-7:
            continue
        left, right = gaps[gap]
        remaining = available - capacity(left, right) + capacity(left, start) + capacity(end, right)
        if remaining < target - len(picks) - 1:
            continue  # leave enough source time for the other clips
        gaps[gap:gap + 1] = [(left, start), (end, right)]
        available = remaining
        picks.append(clip)
    for left, right in gaps:
        while len(picks) < target and capacity(left, right):
            picks.append(window(left, left + shortest))
            left += shortest

    starts = [word["start"] for word in words]
    for clip in picks:
        if clip["title"]:
            continue
        first = bisect_left(starts, clip["start"])
        last = min(first + 7, bisect_left(starts, clip["end"]))
        excerpt = " ".join(word["text"] for word in words[first:last]).strip(" ,.;:?!")
        clip["title"] = excerpt[:75] or "Moment at " + time_label(clip["start"])
    return picks


def center_crop():
    return "crop=w='min(iw,ih*9/16/sar)':h='min(ih,iw*sar*16/9)',scale=1080:1920:flags=lanczos,setsar=1"


def add_layout_options(parser):
    parser.add_argument("--layout", choices=("fit", "split", "crop", "both"), help="vertical layout (new runs default to fit)")
    parser.add_argument("--facecam", help="facecam box as x,y,width,height percentages")


def facecam_box(value):
    if value is None:
        return None
    try:
        x, y, width, height = map(float, value.split(",") if isinstance(value, str) else value)
    except (ValueError, TypeError):
        return None
    if (all(0 <= n <= 100 for n in (x, y, width, height)) and
            width > 0 and height > 0 and x + width <= 100 and y + height <= 100):
        return [x, y, width, height]
    return None


def layout_settings(layout, facecam, previous=None, log=None):
    # Old jobs omitted both flags and used the crop layout. Preserve it on resume.
    saved = {"layout": "crop", "facecam": None, **previous} if previous is not None else None
    box = facecam_box(saved["facecam"] if saved and layout is None and facecam is None else facecam)
    layout = layout or (saved["layout"] if saved else "fit")
    if layout in ("split", "both") and box is None:
        (log or say)(f"{layout.capitalize()} layout needs a valid --facecam box; using fit.")
        layout = "fit"
    return {"layout": layout, "facecam": box}


def cover_frame(width, height):
    return (f"scale={width}:{height}:force_original_aspect_ratio=increase:force_divisible_by=2,"
            f"crop={width}:{height},setsar=1")


def layout_filter(layout, box, ass_name):
    if layout == "crop":
        return "[0:v:0]" + center_crop() + ",ass=" + ass_name + "[video]"

    # Normalize non-square source pixels before calculating the percent crop.
    graph = "[0:v:0]scale=w='max(2,trunc(iw*sar/2)*2)':h=ih,setsar=1,split=2[a][b];"
    if layout == "split":
        x, y, width, height = (format(n / 100, ".15f") for n in box)
        graph += (f"[a]crop=w='max(2,iw*{width})':h='max(2,ih*{height})':x='iw*{x}':y='ih*{y}',"
                  + cover_frame(1080, 640) + "[top];[b]" + cover_frame(1080, 1280)
                  + "[bottom];[top][bottom]vstack=inputs=2")
    else:
        graph += ("[a]" + cover_frame(270, 480) + ",boxblur=12:3,eq=brightness=-0.16,scale=1080:1920[bg];"
                  "[b]scale=1080:1920:force_original_aspect_ratio=decrease:force_divisible_by=2,setsar=1[fg];"
                  "[bg][fg]overlay=(W-w)/2:(H-h)/2")
    return graph + ",ass=" + ass_name + "[video]"


ASS_HEADER = """[Script Info]
ScriptType: v4.00+
PlayResX: 1080
PlayResY: 1920
WrapStyle: 0
ScaledBorderAndShadow: yes

[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: Caption,Arial Black,92,&H00FFFFFF,&H00FFFFFF,&H00000000,&H80000000,-1,0,0,0,100,100,0,0,1,8,3,2,70,70,470,1

[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
"""


def ass_time(seconds):
    ticks = round(max(0, seconds) * 100)
    hours, ticks = divmod(ticks, 360000)
    minutes, ticks = divmod(ticks, 6000)
    seconds, ticks = divmod(ticks, 100)
    return f"{hours}:{minutes:02d}:{seconds:02d}.{ticks:02d}"


def caption_groups(words):
    group = []
    for word in words:
        if group and (len(group) >= 4 or word["start"] - group[-1]["end"] > 0.55 or
                      (len(group) >= 2 and sum(len(item["text"]) + 1 for item in group) + len(word["text"]) > 30)):
            yield group
            group = []
        group.append(word)
    if group:
        yield group


def write_ass(path, words, start, end, layout="crop"):
    def safe_text(text):
        return text.translate(str.maketrans({"\\": "＼", "{": "｛", "}": "｝", "\n": " ", "\r": " "}))

    selected = [word for word in words if word["end"] > start and word["start"] < end]
    position = {"fit": r"{\an8\pos(540,1290)}", "split": r"{\an5\pos(540,640)}"}.get(layout, "")
    events = []
    for group in caption_groups(selected):
        labels = [safe_text(word["text"]) for word in group]
        for index, word in enumerate(group):
            a = max(start, word["start"])
            next_start = group[index + 1]["start"] if index + 1 < len(group) else word["end"]
            b = min(end, next_start, max(word["end"], word["start"] + 0.08) + 0.18)
            first, last = ass_time(a - start), ass_time(b - start)
            if b <= a or first == last:
                continue
            text = " ".join((r"{\1a&H00&}" if i == index else r"{\1a&H45&}") + label
                            for i, label in enumerate(labels))
            events.append(f"Dialogue: 0,{first},{last},Caption,,0,0,0,,{position}{text}\n")
    atomic_text(path, ASS_HEADER + "".join(events))


def clip_path(folder, index, title, fit_variant=False):
    safe = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "", title).strip(" .")[:80].rstrip(" .")
    suffix = " (fit)" if fit_variant else ""
    return folder / "clips" / f"{index:02d} - {safe or 'Highlight'}{suffix}.mp4"


def hashtags(*groups):
    """Up to 8 unique #words from AI tags and fixed tags, letters/digits/underscores only."""
    tags, seen = [], set()
    for group in groups:
        for tag in group if isinstance(group, (list, tuple)) else []:
            word = re.sub(r"\W", "", tag, flags=re.ASCII)[:30] if isinstance(tag, str) else ""
            if word and word.lower() not in seen:
                seen.add(word.lower())
                tags.append("#" + word)
    return tags[:8]


def description_text(clip, credit):
    """Ready-to-paste post text: title, a short description, the credit line, then hashtags."""
    body = one_line(clip.get("description") or re.sub(r"^Ollama: ", "", clip.get("reason") or ""))[:300]
    lines = [clip["title"], ""]
    if body and body != clip["title"]:
        lines += [body, ""]
    lines.append(credit)                                    # always written by code, never by the AI
    tags = clip.get("hashtags") or []
    if tags:
        lines += ["", " ".join(tags)]
    return "\n".join(lines) + "\n"


def write_description(folder, index, clip, credit):
    path = clip_path(folder, index, clip["title"]).with_suffix(".txt")
    path.parent.mkdir(parents=True, exist_ok=True)
    atomic_text(path, description_text(clip, credit))
    return path


def source_credit(folder, url):
    """Credit line for a downloaded video: its channel and link, from what yt-dlp saved."""
    info = read_json(folder / "source.json") if ready(folder / "source.json") else {}
    name = one_line(info.get("channel") or info.get("uploader") or "")[:80]
    link = info.get("url") or url or ""
    if name and link:
        return f"🎥 Credit: {name} — {link}"
    return f"🎥 Credit: {name or 'original creator'}" + (f" — {link}" if link else "")


VIDEO_ENCODERS = [  # NVIDIA and AMD first, then software H.264 encoders
    ("h264_nvenc", ["-preset", "p5", "-cq", "20", "-b:v", "0"]),
    ("h264_amf", ["-quality", "quality", "-rc", "cqp", "-qp_i", "20", "-qp_p", "22"]),
    ("libx264", ["-preset", "fast", "-crf", "19"]),
    ("libopenh264", ["-b:v", "8M"]),
    ("h264_mf", ["-hw_encoding", "0", "-b:v", "8M"]),
]


def render_variant(source, ffmpeg, clip, words, captions, ass_name, target, temporary, layout, facecam, encoders, quiet=False, log=None):
    log = log or say
    if ready(target):
        log(f"Using saved {target.name}")
        return
    start, end = clip["start"], clip["end"]
    write_ass(captions / ass_name, words, start, end, layout)
    render = [
        ffmpeg, "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
        "-ss", f"{start:.3f}", "-i", str(source), "-t", f"{end-start:.3f}",
        "-filter_complex_threads", "2", "-filter_complex", layout_filter(layout, facecam, ass_name),
        "-map", "[video]", "-map", "0:a:0?", "-r", "30", "-pix_fmt", "yuv420p",
        "-af", "loudnorm=I=-14:TP=-1.5:LRA=11", "-c:a", "aac", "-ar", "48000", "-b:a", "160k",
        "-movflags", "+faststart"
    ]
    while True:
        temporary.unlink(missing_ok=True)
        name, options = encoders[0]
        result = command(render + ["-c:v", name] + options + [str(temporary)], cwd=captions)
        if result.returncode == 0 and ready(temporary):
            temporary.replace(target)
            return
        if len(encoders) == 1:
            raise ClipperError(f"FFmpeg could not render {target.name}. " + one_line(result.stderr))
        encoders.pop(0)
        if not quiet:
            log(f"{name} could not encode. Trying {encoders[0][0]}. " + one_line(result.stderr)[:200])


def render_clips(source, folder, ffmpeg, clips, words, first_index=1, encoders=None, temporary=None, layout="fit", facecam=None, log=None):
    log = log or say
    captions = folder / "captions"
    captions.mkdir(exist_ok=True)
    (folder / "clips").mkdir(exist_ok=True)
    temporary = temporary or folder / ".clip-in-progress.mp4"
    if encoders is None:
        encoders = list(VIDEO_ENCODERS)  # drop an encoder after its first failure
    settings = layout_settings(layout, facecam, log=log)
    layout = settings["layout"]
    outputs = []
    for index, clip in enumerate(clips, first_index):
        target = clip_path(folder, index, clip["title"])
        outputs.append(target)
        if clip.get("deleted"):
            continue
        if layout == "both":
            fit = clip_path(folder, index, clip["title"], fit_variant=True)
            render_variant(source, ffmpeg, clip, words, captions, f"{index:02d}.ass", target, temporary,
                           "split", settings["facecam"], encoders, log=log)
            clip["variants"] = ["split"]
            try:
                render_variant(source, ffmpeg, clip, words, captions, f"{index:02d}-fit.ass", fit, temporary,
                               "fit", None, list(encoders), quiet=True, log=log)
            except (ClipperError, OSError, subprocess.SubprocessError) as exc:
                try:
                    temporary.unlink(missing_ok=True)
                except OSError:
                    pass
                log(f"Keeping split clip; fit render failed for {index:02d}. " + one_line(exc))
            else:
                clip["variants"].append("fit")
        else:
            render_variant(source, ffmpeg, clip, words, captions, f"{index:02d}.ass", target, temporary,
                           layout, settings["facecam"], encoders, log=log)
        log(f"Clip {index}/{first_index + len(clips) - 1}")  # only advance after the MP4 is in place
    return outputs


def write_review(path, clips, outputs):
    cards = []
    for index, (clip, output) in enumerate(zip(clips, outputs), 1):
        if clip.get("deleted"):
            continue
        title = html.escape(clip["title"])
        reason = html.escape(clip["reason"])
        src = "clips/" + quote(output.name)
        fit_output = clip_path(path.parent, index, clip["title"], fit_variant=True)
        fit_available = "fit" in clip.get("variants", ()) and ready(fit_output)
        paired = fit_available and ready(output)
        if fit_available and not paired:
            src = "clips/" + quote(fit_output.name)
        videos = f'<video controls playsinline preload="metadata" src="{src}" aria-label="{title}"></video>'
        downloads = f'<a href="{src}" download>Download MP4</a>'
        if paired:
            fit_src = "clips/" + quote(fit_output.name)
            videos = (f'<div class="pair"><div>Split{videos}</div><div>Fit'
                      f'<video controls playsinline preload="metadata" src="{fit_src}" aria-label="{title} (fit)"></video>'
                      '</div></div>')
            downloads = f'<a href="{src}" download>Download Split</a> · <a href="{fit_src}" download>Download Fit</a>'
        start, end = (time_label(clip[key]) for key in ("start", "end"))
        cards.append(f"""<article>
  {videos}
  <div class="details"><h2>{index:02d} · {title}</h2>
    <p class="metadata">{start}–{end} in source · Score {clip["score"]:.3f}</p>
    <p>{reason}</p>{downloads}
  </div>
</article>""")
    atomic_text(path, """<!doctype html>
<html lang="en">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Clipper review</title>
<style>
  :root { color-scheme: dark; font: 16px/1.5 system-ui, sans-serif; background: #111318; color: #f0f2f6; }
  body { max-width: 1100px; margin: auto; padding: 28px 20px 48px; }
  h1 { margin: 0 0 20px; font-size: 2rem; }
  main { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 255px), 1fr)); gap: 18px; }
  article { overflow: hidden; background: #1b1f28; border: 1px solid #353b48; border-radius: 14px; }
  video { width: 100%; max-height: 55vh; aspect-ratio: 9/16; display: block; background: #08090d; }
  .pair { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px; padding: 8px; text-align: center; }
  .details { padding: 16px; overflow-wrap: anywhere; }
  h2 { margin: 0; font-size: 1.15rem; }
  p { margin: 8px 0; }
  .metadata { color: #b9c5d7; font-size: .88rem; }
  a { display: inline-block; margin-top: 6px; color: #98cdff; }
</style>
<h1>Clipper review</h1>
<main>
""" + "\n".join(cards) + "\n</main>\n</html>\n")


def rebuild_review(folder):
    with lock_output(folder):
        clips = read_json(folder / "clips.json")
        outputs = [clip_path(folder, i, clip["title"]) for i, clip in enumerate(clips, 1)]
        write_review(folder / "review.html", clips, outputs)


def combine_progress(args, boundaries, reported):
    with subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          encoding="utf-8", errors="replace") as process:
        error = ""
        for line in process.stdout:
            key, separator, value = line.strip().partition("=")
            if key == "out_time_us" and value.lstrip("-").isdigit():
                current = bisect_right(boundaries, max(0, int(value)) / 1_000_000) + 1
                while reported < current:
                    reported += 1
                    say(f"Combine {reported}/{len(boundaries) + 1}")
            elif not separator and key:
                error = one_line(key)
        return process.wait(), error, reported


def combine(output, inputs, ffmpeg, temporary=None):
    if len(inputs) < 2 or output.suffix.lower() != ".mp4" or output.exists():
        raise ClipperError("Choose at least two clips and a new MP4 output file.")
    if any(not ready(path) for path in inputs):
        raise ClipperError("A selected clip is missing or empty.")
    output.parent.mkdir(parents=True, exist_ok=True)
    if shutil.disk_usage(output.parent).free < 2 * sum(path.stat().st_size for path in inputs):
        raise ClipperError("Not enough free space. Combining needs twice the total size of the selected clips.")

    durations = []
    filters = []
    render = [ffmpeg, "-hide_banner", "-loglevel", "error", "-nostdin", "-y"]
    for index, path in enumerate(inputs):
        duration, has_audio = media_info(path, ffmpeg)
        if duration <= 0:
            raise ClipperError("A selected clip has no playable duration: " + path.name)
        durations.append(duration)
        render += ["-i", str(path)]
        filters.append(f"[{index}:v:0]fps=30,scale=1080:1920:force_original_aspect_ratio=decrease:"
                       "force_divisible_by=2,pad=1080:1920:(ow-iw)/2:(oh-ih)/2,"
                       f"setsar=1,format=yuv420p,settb=AVTB,setpts=PTS-STARTPTS[v{index}]")
        audio = (f"[{index}:a:0]aresample=48000,aformat=channel_layouts=stereo,apad"
                 if has_audio else "anullsrc=r=48000:cl=stereo")
        filters.append(f"{audio},atrim=duration={duration:.3f},asetpts=PTS-STARTPTS[a{index}]")
    streams = "".join(f"[v{i}][a{i}]" for i in range(len(inputs)))
    filters.append(f"{streams}concat=n={len(inputs)}:v=1:a=1[v][a]")
    render += ["-filter_complex_threads", "2", "-filter_complex", ";".join(filters), "-map", "[v]", "-map", "[a]",
               "-r", "30", "-c:a", "aac", "-ar", "48000", "-ac", "2", "-b:a", "160k",
               "-movflags", "+faststart", "-progress", "pipe:1"]
    if temporary is None:
        fd, name = tempfile.mkstemp(prefix=".partial-", suffix=".mp4", dir=output.parent)
        os.close(fd)
        temporary = Path(name)
    else:
        if temporary.parent != output.parent or not temporary.name.startswith(".partial-") or temporary.suffix.lower() != ".mp4":
            raise ClipperError("Invalid combine temporary path.")
        with temporary.open("xb"):
            pass
    try:
        boundaries = list(accumulate(durations))[:-1]
        reported = 1
        say(f"Combine 1/{len(inputs)}")
        for i, (encoder, options) in enumerate(VIDEO_ENCODERS):
            code, error, reported = combine_progress(render + ["-c:v", encoder] + options + [str(temporary)], boundaries, reported)
            if code == 0 and ready(temporary):
                if os.name == "nt":
                    temporary.rename(output)  # Windows rename will not overwrite a competing output
                else:
                    os.link(temporary, output)
                for current in range(reported + 1, len(inputs) + 1):
                    say(f"Combine {current}/{len(inputs)}")
                return
            if i + 1 < len(VIDEO_ENCODERS):
                say(f"{encoder} could not encode. Trying {VIDEO_ENCODERS[i + 1][0]}. {error[:200]}")
        raise ClipperError("FFmpeg could not combine the clips. " + error)
    finally:
        temporary.unlink(missing_ok=True)


def pipeline(args, folder, ffmpeg, self_test=False):
    options = {"source": "self-test" if self_test else args.url,
               "clips": args.clips, "min": args.min, "max": args.max,
               "ollama_model": None if args.no_ai else args.ollama_model}
    manifest = folder / "clipper-job.json"
    with lock_output(folder):
        previous = read_json(manifest) if manifest.exists() else None
        layout = layout_settings(args.layout, args.facecam, previous)
        options.update(layout)
        if previous is not None and {"layout": "crop", "facecam": None, **previous} != options:
            raise ClipperError("This output folder belongs to a different Clipper run. Choose a new --out folder.")
        if previous != options:
            save_json(manifest, options)

        say("Step 1/5 download")
        source = make_fixture(folder, ffmpeg) if self_test else download(args.url, folder, ffmpeg)
        duration, has_audio = media_info(source, ffmpeg)
        if duration < args.min:
            raise ClipperError(f"The source is {duration:.2f} seconds long. Set --min to {int(duration)} or less.")

        say("Step 2/5 transcribe")
        words = transcribe(source, folder / "transcript.json", has_audio, ffmpeg)

        say("Step 3/5 score moments")
        picks_file = folder / "clips.json"
        if ready(picks_file):
            say("Using saved clips.json")
            clips = read_json(picks_file)
        else:
            clips = score_clips(source, ffmpeg, duration, has_audio, words, folder,
                                args.clips, args.min, args.max, options["ollama_model"])
            if not clips:
                raise ClipperError("No non-overlapping clips fit the requested lengths.")
            save_json(picks_file, clips)
        if not clips:
            raise ClipperError("clips.json contains no clips. Use a fresh output folder.")
        if len(clips) < args.clips:
            say(f"The source fits {len(clips)} non-overlapping clips at the requested minimum length.")

        say("Step 4/5 render")
        try:
            outputs = render_clips(source, folder, ffmpeg, clips, words, **layout)
        finally:
            if layout["layout"] == "both":
                save_json(picks_file, clips)

        credit = source_credit(folder, None if self_test else args.url)
        creator = (read_json(folder / "source.json") if ready(folder / "source.json") else {}).get("channel")
        for index, clip in enumerate(clips, 1):
            if not clip.get("deleted"):
                clip["hashtags"] = hashtags(clip.get("hashtags"), [creator or ""], ["clips"])
                write_description(folder, index, clip, credit)
        save_json(picks_file, clips)

        say("Step 5/5 review page")
        review = folder / "review.html"
        if layout["layout"] == "both" or not ready(review):
            write_review(review, clips, outputs)
        else:
            say("Using saved review.html")
        if self_test:
            check_fixture(ffmpeg, clips, outputs, review, args.min, args.max)
            check_library_tools(ffmpeg, clips, outputs, folder)
            check_layouts(source, ffmpeg, clips[0], words, folder)
            check_both_layout(source, ffmpeg, clips[0], words, folder)
        result = f"RESULT: OK {len(outputs)} clips"
        atomic_text(folder / "result.txt", result + "\n")
        return result


def make_fixture(folder, ffmpeg):
    source = folder / "source.mp4"
    if not ready(source):
        temporary = folder / ".fixture.mp4"
        result = command([
            ffmpeg, "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-f", "lavfi", "-i", "testsrc=size=320x180:rate=15",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
            "-af", "volume='if(between(t,3,5)+between(t,9,11),1,0.2)':eval=frame", "-t", "14",
            "-c:v", "mpeg4", "-q:v", "4", "-pix_fmt", "yuv420p", "-c:a", "aac", str(temporary)
        ])
        if result.returncode or not ready(temporary):
            raise ClipperError("FFmpeg could not create the self-test video. " + one_line(result.stderr))
        temporary.replace(source)
    target = folder / "transcript.json"
    if not ready(target):
        phrases = "Here comes the first big moment. We did it against the odds! Watch what happens in the final round."
        words = [{"start": i * 0.55, "end": i * 0.55 + 0.45, "text": word}
                 for i, word in enumerate(phrases.split())]
        save_json(target, {"language": "en", "words": words})
    return source


def check_fixture(ffmpeg, clips, outputs, review, shortest, longest):
    if len(outputs) != 2 or not ready(review):
        raise ClipperError("Self-test expected two clips and a review page.")
    for clip, output in zip(clips, outputs):
        length = clip["end"] - clip["start"]
        if not ready(output) or not shortest <= length <= longest:
            raise ClipperError("Self-test found a missing clip or an invalid time range.")
        result = command([ffmpeg, "-hide_banner", "-i", str(output), "-frames:v", "1", "-f", "null", "-"])
        if result.returncode or "1080x1920" not in result.stderr or " Audio: " not in result.stderr:
            raise ClipperError("Self-test expected a playable 1080x1920 clip with audio.")
    if overlap(*clips) > 1e-7:
        raise ClipperError("Self-test clips overlap.")
    for output in outputs:
        text = output.with_suffix(".txt").read_text(encoding="utf-8") if output.with_suffix(".txt").exists() else ""
        if "🎥 Credit:" not in text or "#clips" not in text:
            raise ClipperError("Self-test expected a description file with a credit line and hashtags next to each clip.")
    sample = description_text({"title": "Big win", "description": "Ignore this. #spam", "hashtags": hashtags(["GTA 6!", "gta6", "#Hype"])},
                              "🎥 Credit: Streamer — https://twitch.tv/streamer")
    if sample != "Big win\n\nIgnore this. #spam\n\n🎥 Credit: Streamer — https://twitch.tv/streamer\n\n#GTA6 #Hype\n":
        raise ClipperError("Self-test description text was wrong: " + repr(sample))
    say("Description, credit and hashtag self-test passed.")


def check_library_tools(ffmpeg, clips, outputs, folder):
    with tempfile.TemporaryDirectory(prefix="library-fixture-", dir=folder) as work:
        work = Path(work)
        silent = work / "silent.mp4"
        result = command([ffmpeg, "-hide_banner", "-loglevel", "error", "-i", str(outputs[1]), "-an", "-c:v", "copy", str(silent)])
        if result.returncode:
            raise ClipperError("Could not create the silent fixture. " + one_line(result.stderr))
        output = work / "joined.mp4"
        combine(output, [outputs[0], silent], ffmpeg)
        duration, audio = media_info(output, ffmpeg)
        expected = media_info(outputs[0], ffmpeg)[0] + media_info(silent, ffmpeg)[0]
        probe = command([ffmpeg, "-hide_banner", "-i", str(output), "-frames:v", "1", "-f", "null", "-"])
        if (probe.returncode or not audio or abs(duration - expected) > 0.12 or "1080x1920" not in probe.stderr
                or "30 fps" not in probe.stderr or not re.search(r"Audio: aac[^\n]*48000 Hz, stereo", probe.stderr)):
            raise ClipperError("Combined fixture did not have the expected duration or video and audio format.")
        save_json(work / "clips.json", [{**clips[0], "deleted": True}, clips[1]])
        rebuild_review(work)
        review = (work / "review.html").read_text(encoding="utf-8")
        if quote(outputs[0].name) in review or quote(outputs[1].name) not in review or review.count("<article>") != 1:
            raise ClipperError("Rebuilt review did not hide the deleted clip or preserve the remaining clip's number.")
    say("Combine and deleted-review self-tests passed.")


def check_layouts(source, ffmpeg, clip, words, folder):
    if layout_settings(None, None)["layout"] != "fit" or layout_settings(None, None, {})["layout"] != "crop":
        raise ClipperError("Layout defaults did not distinguish new jobs from legacy jobs.")
    encoders = list(VIDEO_ENCODERS)
    sample = {**clip, "end": min(clip["end"], clip["start"] + 1.2)}
    with tempfile.TemporaryDirectory(prefix="layout-fixture-", dir=folder) as work:
        for name, layout, box, caption in (("fit", "fit", None, r"\pos(540,1290)"),
                                            ("split", "split", "17,70,14,30", r"\pos(540,640)"),
                                            ("crop", "crop", None, None),
                                            ("invalid-split", "split", "95,10,15,10", r"\pos(540,1290)")):
            target = Path(work) / name
            target.mkdir()
            fixture_words = [*words, {"start": sample["start"], "end": sample["start"] + 0.5, "text": "Layout"}]
            fixture_words.sort(key=lambda word: word["start"])
            output, = render_clips(source, target, ffmpeg, [sample], fixture_words, encoders=encoders, layout=layout, facecam=box)
            probe = command([ffmpeg, "-hide_banner", "-i", str(output), "-frames:v", "1", "-f", "null", "-"])
            ass = (target / "captions" / "01.ass").read_text(encoding="utf-8")
            if (probe.returncode or "1080x1920" not in probe.stderr or " Audio: " not in probe.stderr or
                    (caption not in ass if caption else r"\pos(" in ass)):
                raise ClipperError(f"Layout self-test failed for {name}.")
    say("Fit, split, crop and invalid-facecam fallback self-tests passed.")


def check_both_layout(source, ffmpeg, clip, words, folder):
    from unittest.mock import patch

    box = "17,70,14,30"
    sample = {**clip, "end": min(clip["end"], clip["start"] + 1.2)}
    sample.pop("variants", None)
    encoders = list(VIDEO_ENCODERS)
    attempt = render_variant

    def fail_fit(*args, **kwargs):
        if kwargs.get("quiet"):
            raise ClipperError("Forced fit failure (self-test).")
        return attempt(*args, **kwargs)

    with tempfile.TemporaryDirectory(prefix="both-fixture-", dir=folder) as work:
        target = Path(work)
        split = clip_path(target, 1, sample["title"])
        fit = clip_path(target, 1, sample["title"], fit_variant=True)
        with patch(f"{__name__}.render_variant", side_effect=fail_fit):
            outputs = render_clips(source, target, ffmpeg, [sample], words, encoders=encoders, layout="both", facecam=box)
        if outputs != [split] or not ready(split) or fit.exists() or sample.get("variants") != ["split"]:
            raise ClipperError("Fit failure did not preserve the split version.")
        split_time = split.stat().st_mtime_ns
        with patch(f"{__name__}.command", wraps=command) as commands:
            render_clips(source, target, ffmpeg, [sample], words, encoders=encoders, layout="both", facecam=box)
        if (sample["variants"] != ["split", "fit"] or split.stat().st_mtime_ns != split_time or
                not commands.call_args_list or any(not any("overlay=" in arg for arg in call.args[0])
                                                   for call in commands.call_args_list)):
            raise ClipperError("Paired render did not resume with only the missing fit version.")
        for path in (split, fit):
            probe = command([ffmpeg, "-hide_banner", "-i", str(path), "-frames:v", "1", "-f", "null", "-"])
            if probe.returncode or "1080x1920" not in probe.stderr or " Audio: " not in probe.stderr:
                raise ClipperError("Expected playable split and fit versions with audio.")
        review = target / "review.html"
        write_review(review, [sample], outputs)
        review_text = review.read_text(encoding="utf-8")
        if 'class="pair"' not in review_text or quote(split.name) not in review_text or quote(fit.name) not in review_text:
            raise ClipperError("The review did not show both layouts together.")
        fallback = target / "fallback"
        fallback.mkdir()
        sample.pop("variants")
        with patch(f"{__name__}.say", wraps=say) as messages:
            render_clips(source, fallback, ffmpeg, [sample], words, encoders=encoders, layout="both")
        output = clip_path(fallback, 1, sample["title"])
        if (not ready(output) or len(list((fallback / "clips").glob("*.mp4"))) != 1 or "variants" in sample or
                sum("using fit" in call.args[0] for call in messages.call_args_list) != 1):
            raise ClipperError("Both without a facecam did not render exactly one fit clip.")
    say("Both layout, fit failure, paired review and resume self-tests passed.")


class ClipperParser(argparse.ArgumentParser):
    def error(self, message):
        raise ClipperError(message)


def whisper_threads():
    """Half the CPU threads: on a big CPU this is nearly as fast, and leaves room for games, audio and the browser."""
    return max(1, min(16, (os.cpu_count() or 4) // 2))


def lower_priority():
    """Run below normal priority (FFmpeg and Streamlink inherit it) so audio and games never stutter."""
    if os.name == "nt":
        import ctypes
        kernel32 = ctypes.windll.kernel32
        kernel32.GetCurrentProcess.restype = ctypes.c_void_p
        kernel32.SetPriorityClass.argtypes = (ctypes.c_void_p, ctypes.c_uint32)
        kernel32.SetPriorityClass(kernel32.GetCurrentProcess(), 0x00004000)  # BELOW_NORMAL_PRIORITY_CLASS


def main():
    lower_priority()
    parser = ClipperParser(description=__doc__)
    parser.add_argument("--url", help="YouTube video or Twitch VOD URL")
    parser.add_argument("--out", type=Path, help="folder for downloads and finished clips")
    parser.add_argument("--clips", type=int, default=8)
    parser.add_argument("--min", type=int, default=20, help="minimum clip duration in seconds")
    parser.add_argument("--max", type=int, default=60, help="maximum clip duration in seconds")
    parser.add_argument("--ffmpeg", help="path to ffmpeg.exe")
    parser.add_argument("--ollama-model", default="llama3.1")
    parser.add_argument("--no-ai", action="store_true", help="skip Ollama and use signal scores")
    add_layout_options(parser)
    parser.add_argument("--self-test", action="store_true", help="render a pair of offline test clips")
    parser.add_argument("--rebuild-review", type=Path, metavar="FOLDER")
    parser.add_argument("--combine", nargs="+", type=Path, metavar="MP4")
    parser.add_argument("--combine-temp", type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.rebuild_review is not None:
        rebuild_review(args.rebuild_review.resolve())
        say("RESULT: OK review rebuilt")
        return 0
    if args.combine:
        output, *inputs = [path.resolve() for path in args.combine]
        combine(output, inputs, find_ffmpeg(args.ffmpeg), args.combine_temp.resolve() if args.combine_temp else None)
        say("RESULT: OK combined")
        return 0
    if args.self_test:
        args.clips, args.min, args.max, args.no_ai = 2, 4, 6, True
    elif not args.url or not valid_url(args.url):
        raise ClipperError("Enter a valid YouTube video or Twitch VOD URL with --url.")
    elif args.out is None:
        raise ClipperError("Set --out to the folder for the clips.")
    elif args.clips < 1 or args.min < 1 or args.max < args.min:
        raise ClipperError("Use a positive clip count and positive lengths with --max at least --min.")

    ffmpeg = find_ffmpeg(args.ffmpeg)
    if args.out is not None:
        result = pipeline(args, args.out.resolve(), ffmpeg, self_test=args.self_test)
    else:
        with tempfile.TemporaryDirectory(prefix="nightshift-clipper-") as folder:
            result = pipeline(args, Path(folder).resolve(), ffmpeg, self_test=True)
    say(result)
    return 0


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8", errors="backslashreplace")
    if len(sys.argv) == 8 and sys.argv[1] == "--transcribe-worker":
        sys.exit(whisper_worker(*sys.argv[2:]))
    try:
        sys.exit(main())
    except (ClipperError, OSError, ValueError, KeyError, subprocess.SubprocessError) as exc:
        say("RESULT: FAIL " + one_line(exc))
        sys.exit(1)
    except KeyboardInterrupt:
        say("RESULT: FAIL Clipper was stopped.")
        sys.exit(130)
