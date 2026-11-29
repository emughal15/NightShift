"""Schedule Facebook Page Reels and publish Instagram Reels using Meta Graph API."""

import argparse
from contextlib import ExitStack, closing, contextmanager
from dataclasses import dataclass
from datetime import datetime, timezone
from email.utils import parsedate_to_datetime
import hashlib
from http.client import HTTPException
import json
import logging
import os
from pathlib import Path
import re
import shutil
import sqlite3
import subprocess
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode, urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
from uuid import uuid4
from zoneinfo import ZoneInfo, ZoneInfoNotFoundError


DEFAULT_VIDEOS = r"D:\moneyPrinterTURBO\videoAIvdieoAI"
LOCAL_FFMPEG = Path(r"D:\moneyPrinterTURBO\lib\ffmpeg\ffmpeg-7.0-essentials_build\ffmpeg.exe")
DEFAULT_HOME = Path(os.environ.get("LOCALAPPDATA", Path.home())) / "MetaReels"
FB_MIN_LEAD = 600
FB_MAX_LEAD = 29 * 86400
IG_PREPARE = 600
LOG = logging.getLogger("post_meta")
PLATFORMS = ("fb", "ig")


class Problem(Exception):
    pass


class MetaError(Problem):
    def __init__(self, message, *, retry=False, rejected=False, delay=0):
        super().__init__(message)
        self.retry = retry
        self.rejected = rejected
        self.delay = delay


class NoRedirects(HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def retry_after(value):
    try:
        return max(0, int(value))
    except ValueError:
        try:
            return max(0, parsedate_to_datetime(value).timestamp() - time.time())
        except (TypeError, ValueError, OverflowError):
            return 0


class Graph:
    def __init__(self, version, token):
        self.base = f"https://graph.facebook.com/{version}/"
        self.token = token
        self.http = build_opener(NoRedirects())

    def request(self, method, url, *, body=None, headers=None, retry_safe=False):
        for attempt in range(5):
            if hasattr(body, "seek"):
                body.seek(0)
            problem = None
            try:
                with self.http.open(Request(url, body, headers or {}, method=method), timeout=90) as response:
                    status, response_headers, raw = response.status, response.headers, response.read(1_000_001)
            except HTTPError as error:
                with error:
                    status, response_headers = error.code, error.headers
                    try:
                        raw = error.read(1_000_001)
                    except (OSError, HTTPException):
                        raw = b""
            except (URLError, OSError, HTTPException) as error:
                problem = MetaError(f"Meta connection failed ({type(error).__name__})", retry=True)
            if problem is None:
                try:
                    result = json.loads(raw)
                except (ValueError, UnicodeError):
                    result = None
                if isinstance(result, dict):
                    error_data = result.get("error") or result.get("debug_info") or {}
                else:
                    error_data = {}
                if not isinstance(error_data, dict):
                    error_data = {}
                if 200 <= status < 300 and isinstance(result, dict) and not error_data:
                    if result.get("success") is not False and "error" not in result:
                        return result
                code = str(error_data.get("code", "-"))
                subcode = str(error_data.get("error_subcode", "-"))
                trace = str(error_data.get("fbtrace_id", "-"))
                diagnostic = " / ".join(re.sub(r"[^a-zA-Z0-9_-]", "", value)[:64]
                                        for value in (code, subcode, trace))
                throttled = status == 429 or code in {"4", "17", "32", "613", "80001", "80002"}
                explicit = bool(error_data.get("code")) and 400 <= status < 500
                transient = status >= 500 or bool(error_data.get("is_transient") or error_data.get("retriable"))
                problem = MetaError(
                    f"Meta HTTP {status} (code / subcode / trace {diagnostic})",
                    retry=throttled or transient,
                    rejected=(throttled and 400 <= status < 500) or (explicit and not transient),
                    delay=retry_after(response_headers.get("Retry-After", "")),
                )
            eligible = retry_safe or problem.rejected
            delay = max(problem.delay, 2 ** (attempt + 1))
            if not eligible or not problem.retry or attempt == 4 or delay > 60:
                if problem.delay > 60:
                    LOG.warning("Meta asked for a %.0f-second retry delay.", problem.delay)
                raise problem
            LOG.warning("%s. Retrying in %.0f seconds.", problem, delay)
            time.sleep(delay)

    def call(self, path, *, fields=None, data=None, image=None, safe=False):
        headers = {"Authorization": "Bearer " + self.token}
        url = self.base + path
        if data is None:
            query = "?" + urlencode({"fields": fields}) if fields else ""
            return self.request("GET", url + query, headers=headers, retry_safe=True)
        body = urlencode(data).encode("ascii")
        headers["Content-Type"] = "application/x-www-form-urlencoded"
        if image:
            boundary = uuid4().hex
            headers["Content-Type"] = f"multipart/form-data; boundary={boundary}"
            body = (
                f'--{boundary}\r\nContent-Disposition: form-data; name="is_preferred"\r\n\r\ntrue\r\n'
                f'--{boundary}\r\nContent-Disposition: form-data; name="source"; filename="cover.png"\r\n'
                'Content-Type: image/png\r\n\r\n'
            ).encode("ascii") + image.read_bytes() + f"\r\n--{boundary}--\r\n".encode("ascii")
        return self.request("POST", url, body=body, headers=headers, retry_safe=safe)

    def upload(self, uri, file, platform):
        u = urlsplit(uri)
        prefix = "/video-upload/" if platform == "fb" else "/ig-api-upload/"
        if u.scheme != "https" or u.netloc != "rupload.facebook.com" or not u.path.startswith(prefix):
            raise Problem("Meta returned an unexpected upload URL")
        size = file.stat().st_size
        headers = {"Authorization": "OAuth " + self.token, "offset": "0", "file_size": str(size),
                   "Content-Length": str(size), "Content-Type": "application/octet-stream"}
        with file.open("rb") as stream:
            return self.request("POST", uri, body=stream, headers=headers)


@dataclass(frozen=True)
class Job:
    platform: str
    target: str
    when: int
    file: Path
    key: str
    caption: str
    thumbnail: Path | None
    file_stamp: tuple[int, int]
    video_url: str | None = None
    cover_url: str | None = None
    offset: int = 0

    @property
    def label(self):
        return f"{self.platform.upper()} | {self.file.name}"


def read_env(path):
    values = {}
    if path.exists():
        for i, line in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            key, separator, value = line.partition("=")
            if not separator or not re.fullmatch(r"[A-Z_][A-Z0-9_]*", key.strip()):
                raise Problem(f"Invalid .env entry on line {i}")
            value = value.strip()
            if len(value) >= 2 and value[0] == value[-1] and value[0] in "\"'":
                value = value[1:-1]
            values[key.strip()] = value
    return values


def account(values, platform):
    id_key, token_key = ("META_PAGE_ID", "META_PAGE_TOKEN") if platform == "fb" else (
        "META_IG_USER_ID", "META_IG_TOKEN")
    target, token = values.get(id_key, ""), values.get(token_key, "")
    if not target.isascii() or not target.isdecimal() or not re.fullmatch(r"[A-Za-z0-9_.|\-]+", token):
        raise Problem(f"Set {id_key} and {token_key} in .env")
    return target, token


def eastern_time(value, year, eastern):
    if not isinstance(value, str):
        raise Problem("Post time must be a string")
    try:
        naive = datetime.strptime(f"{year:04d} {value}", "%Y %b %d, %I:%M %p")
    except ValueError:
        try:
            naive = datetime.fromisoformat(value)
        except ValueError:
            raise Problem("Use 'Nov 24, 2:00 PM' or an ISO date/time") from None
        if not re.search(r"[T ]\d{2}:\d{2}", value):
            raise Problem("Include the time of day in the ISO date/time")
    if naive.tzinfo is not None:
        return int(naive.timestamp())
    first = naive.replace(tzinfo=eastern, fold=0)
    second = naive.replace(tzinfo=eastern, fold=1)
    if first.utcoffset() != second.utcoffset():
        raise Problem("Eastern time is ambiguous or nonexistent at a DST change. Use an ISO time with offset.")
    return int(first.timestamp())


def video_path(root, name):
    if not isinstance(name, str) or Path(name).name != name or Path(name).suffix.lower() != ".mp4":
        raise Problem("Video must be an MP4 filename inside the video directory")
    file = (root / name).resolve()
    if not file.is_relative_to(root) or not file.is_file() or not file.stat().st_size:
        raise Problem(f"Missing or empty MP4: {name}")
    return file


def inspect_video(file, ffmpeg):
    before = file_stamp(file)
    run = subprocess.run([ffmpeg, "-hide_banner", "-nostdin", "-i", str(file)], capture_output=True,
                         encoding="utf-8", errors="replace", timeout=30)
    duration = re.search(r"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)", run.stderr)
    stream = re.search(r"Stream #.*?Video: (\w+)[^\r\n]*", run.stderr)
    dimensions = re.search(r"(?:,\s*)(\d+)x(\d+)\b", stream[0]) if stream else None
    fps = re.search(r"(\d+(?:\.\d+)?) fps\b", stream[0]) if stream else None
    if not (duration and stream and dimensions and fps and "Input #0, mov,mp4," in run.stderr):
        raise Problem("FFmpeg could not read this MP4's duration, dimensions, codec and frame rate")
    seconds = int(duration[1]) * 3600 + int(duration[2]) * 60 + float(duration[3])
    key = hashlib.sha256()
    with file.open("rb") as handle:
        for block in iter(lambda: handle.read(1024 * 1024), b""):
            key.update(block)
    if before != file_stamp(file):
        raise Problem("MP4 changed during validation. Rerun after the file is finished.")
    return seconds, int(dimensions[1]), int(dimensions[2]), float(fps[1]), stream[1], key.hexdigest(), before


def file_stamp(file):
    info = file.stat()
    return info.st_size, info.st_mtime_ns


def public_url(value):
    if value is None:
        return None
    if not isinstance(value, str):
        raise Problem("Hosted media URLs must be HTTPS URLs")
    url = urlsplit(value)
    if url.scheme != "https" or not url.hostname or url.username or url.password or url.fragment:
        raise Problem("Hosted media URLs must be direct HTTPS URLs without credentials or a fragment")
    return value


def check_public_asset(url, cover=False):
    try:
        request = Request(url, headers={} if cover else {"Range": "bytes=0-63"})
        with build_opener(NoRedirects()).open(request, timeout=15) as response:
            raw = response.read(8_000_001 if cover else 64)
        valid = (raw.startswith(b"\xff\xd8\xff") and len(raw) <= 8_000_000) if cover else raw[4:8] == b"ftyp"
        if not valid:
            raise Problem("Hosted cover must be a JPEG up to 8 MB" if cover else "Hosted video is not a direct MP4")
    except (HTTPError, URLError, OSError, ValueError):
        raise Problem("Hosted media is unreachable as a direct anonymous HTTPS download") from None


def make_job(row, platform, stamp, root, target, ffmpeg, cache):
    name = row.get("fb_file", row["file"]) if platform == "fb" else row["file"]
    file = video_path(root, name)
    if file not in cache:
        cache[file] = inspect_video(file, ffmpeg)
    duration, width, height, fps, codec, digest, stamp_on_disk = cache[file]
    caption = row["caption"]
    if not isinstance(caption, str):
        raise Problem("caption must be text")
    thumbnail = file.with_name(file.stem + "-thumbnail.png")
    if platform == "fb":
        if duration > 90:
            raise Problem(f"{duration:.2f}s exceeds Facebook's 90s limit. Supply a trimmed fb_file.")
        if not (duration >= 3 and 24 <= fps <= 60 and width >= 540 and width * 16 == height * 9
                and codec in {"h264", "hevc", "vp9", "av1"}):
            raise Problem("Facebook Reel must meet the 9:16, resolution, codec, frame rate and duration requirements")
        if not thumbnail.is_file() and "fb_file" in row:
            original = video_path(root, row["file"])
            thumbnail = original.with_name(original.stem + "-thumbnail.png")
        if thumbnail.is_file():
            with thumbnail.open("rb") as handle:
                if thumbnail.stat().st_size > 10_000_000 or handle.read(8) != b"\x89PNG\r\n\x1a\n":
                    raise Problem("Facebook thumbnail must be a PNG up to 10 MB")
        return Job(platform, target, stamp, file, digest, caption, thumbnail if thumbnail.is_file() else None,
                   stamp_on_disk)

    if not (3 <= duration <= 900 and 23 <= fps <= 60 and width <= 1920 and 0.01 <= width / height <= 10
            and codec in {"h264", "hevc"} and file.stat().st_size <= 300_000_000):
        raise Problem("Instagram Reel must meet the resolution, codec, frame rate, duration and 300 MB limit")
    if len(caption) > 2200 or len(re.findall(r"(?<!\w)#\w+", caption)) > 5:
        raise Problem("Instagram captions are limited here to 2,200 characters and 5 hashtags")
    cover = public_url(row.get("ig_cover_url"))
    video_url = public_url(row.get("ig_video_url"))
    offset = row.get("ig_thumb_offset_ms", 0)
    if type(offset) is not int or not 0 <= offset < duration * 1000:
        raise Problem("ig_thumb_offset_ms must be an integer within the video")
    return Job(platform, target, stamp, file, digest, caption, None, stamp_on_disk, video_url, cover, offset)


@contextmanager
def state_lock(path):
    with path.open("a+b") as handle:
        handle.seek(0)
        try:
            if os.name == "nt":
                import msvcrt
                msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            raise Problem("Another post_meta.py process is using this state directory") from None
        yield


class State:
    def __init__(self, file, dry):
        self.db = None
        if dry and file.exists():
            self.db = sqlite3.connect(file.as_uri() + "?mode=ro", uri=True)
        elif not dry:
            self.db = sqlite3.connect(file)
            with self.db:
                self.db.execute("""CREATE TABLE IF NOT EXISTS posts (
                    platform TEXT, target TEXT, digest TEXT, stage TEXT, remote TEXT,
                    publish_time INTEGER, cover_done INTEGER, created INTEGER,
                    PRIMARY KEY (platform,target,digest))""")

    def close(self):
        if self.db is not None:
            self.db.close()

    def get(self, job):
        if self.db is None:
            return "new", "", job.when, False, 0
        result = self.db.execute("""SELECT stage, remote, publish_time, cover_done, created FROM posts
            WHERE platform=? AND target=? AND digest=?""", (job.platform, job.target, job.key)).fetchone()
        return result or ("new", "", job.when, False, 0)

    def save(self, job, stage, remote="", cover_done=False, created=None):
        with self.db:
            self.db.execute("INSERT OR REPLACE INTO posts VALUES (?,?,?,?,?,?,?,?)",
                            (job.platform, job.target, job.key, stage, remote, job.when, cover_done,
                             int(time.time()) if created is None else created))


def remote_id(value):
    value = str(value)
    if not re.fullmatch(r"[0-9]+", value):
        raise Problem("Meta did not return a numeric object ID")
    return value


def preflight(job):
    if job.cover_url:
        check_public_asset(job.cover_url, cover=True)
    if job.video_url:
        check_public_asset(job.video_url)


def transfer(graph, job, edge):
    if job.file_stamp != file_stamp(job.file):
        raise Problem("MP4 changed after validation. Rerun with the final file.")
    if job.platform == "fb":
        data = {"upload_phase": "start"}
        id_field, uri_field = "video_id", "upload_url"
    else:
        preflight(job)
        data = {"media_type": "REELS", "caption": job.caption, "share_to_feed": "true"}
        if job.cover_url:
            data["cover_url"] = job.cover_url
        else:
            data["thumb_offset"] = job.offset
        data.update({"video_url": job.video_url} if job.video_url else {"upload_type": "resumable"})
        id_field, uri_field = "id", "uri"
    for attempt in range(3):
        session = graph.call(edge, data=data, safe=True)
        remote = remote_id(session.get(id_field))
        if job.video_url:
            return remote
        uri = session.get(uri_field)
        if not isinstance(uri, str):
            raise Problem("Meta did not return a resumable upload URL")
        try:
            reply = graph.upload(uri, job.file, job.platform)
            if job.file_stamp != file_stamp(job.file):
                raise Problem("MP4 changed during upload. Rerun with the final file.")
            if reply.get("success") is True:
                return remote
            raise MetaError("Meta upload acknowledgement missing", retry=True)
        except MetaError as error:
            delay = max(2 ** (attempt + 1), error.delay)
            if not error.retry or attempt == 2 or delay > 60:
                raise
            LOG.warning("%s | Upload interrupted. Trying a fresh session in %.0fs.", job.label, delay)
            time.sleep(delay)


def publish_intent(graph, state, job, remote, edge, payload):
    state.save(job, "submitting", remote)
    try:
        return graph.call(edge, data=payload)
    except MetaError as error:
        if error.rejected:
            state.save(job, "uploaded", remote)
        raise


def facebook(graph, state, job, stage, remote, cover_done):
    edge = job.target + "/video_reels"
    if stage in {"new", "uploaded"}:
        if job.when - time.time() <= FB_MIN_LEAD:
            raise Problem("Facebook needs more than 10 minutes of lead time. Update fb and rerun.")
        if stage == "new":
            remote = transfer(graph, job, edge)
            state.save(job, "uploaded", remote)
        if job.when - time.time() <= FB_MIN_LEAD:
            raise Problem("Facebook upload finished too close to the scheduled time. Update fb and rerun.")
        reply = publish_intent(graph, state, job, remote, edge, {
            "upload_phase": "finish", "video_id": remote, "video_state": "SCHEDULED",
            "scheduled_publish_time": job.when, "description": job.caption,
        })
        if reply.get("success") is not True:
            LOG.warning("%s | Scheduling response was unclear. Checking Reel %s.", job.label, remote)

    if stage != "scheduled":
        for i in range(7):
            status = graph.call(remote, fields="status").get("status", {})
            phase = status.get("publishing_phase", {})
            if phase.get("publish_status") in {"scheduled", "published"}:
                if str(phase.get("publish_time", job.when)) != str(job.when) and phase["publish_status"] == "scheduled":
                    raise Problem(f"Facebook Reel {remote} shows a different schedule. Verify it in Business Suite.")
                state.save(job, "scheduled", remote)
                LOG.info("%s | Facebook confirmed %s (%s).", job.label, phase["publish_status"], remote)
                break
            phases = (status.get(name, {}) for name in ("uploading_phase", "processing_phase", "publishing_phase"))
            if phase.get("publish_status") == "error" or any(p.get("status") == "error" or p.get("error")
                                                               or p.get("errors") for p in phases):
                raise Problem(f"Facebook reported a Reel processing or scheduling error. Check Reel {remote}.")
            if i < 6:
                time.sleep(10)
        else:
            raise Problem(f"Facebook schedule not yet confirmed for Reel {remote}. Rerun to check its status.")

    if job.thumbnail and not cover_done:
        if graph.call(remote + "/thumbnails", data={}, image=job.thumbnail).get("success") is not True:
            raise Problem(f"Facebook did not confirm the cover for Reel {remote}")
        state.save(job, "scheduled", remote, cover_done=True)
        LOG.info("%s | Requested preferred Facebook thumbnail.", job.label)


def quota(graph, target, *, required=True):
    try:
        edge = target + "/content_publishing_limit"
        try:
            result = graph.call(edge, fields="quota_usage,config")
        except MetaError as error:
            if not error.rejected or error.retry:
                raise
            result = graph.call(edge)
        rows = result.get("data", [])
        row = rows[0] if rows else {}
        used, total = row.get("quota_usage"), row.get("config", {}).get("quota_total")
        if isinstance(used, int) and isinstance(total, int):
            LOG.info("Instagram publishing quota: %s / %s used.", used, total)
            if used >= total:
                raise Problem("Instagram publishing quota is exhausted")
        elif isinstance(used, int):
            LOG.info("Instagram published %s item(s) in the last 24 hours. Meta did not return the account cap.", used)
        else:
            LOG.warning("Meta did not return Instagram quota usage.")
    except MetaError:
        if required:
            raise
        LOG.warning("Instagram quota could not be read. Meta will enforce its limit at publish time.")


def instagram(graph, state, job, stage, remote, created, late):
    edge = job.target + "/media"
    if stage == "submitting":
        status = graph.call(remote, fields="status_code").get("status_code")
        if status == "PUBLISHED":
            state.save(job, "posted", remote)
            LOG.info("%s | Recovered Instagram publication from container %s.", job.label, remote)
            return None
        raise Problem(f"Instagram publish outcome needs review (container {remote}, {status}). No repeat publish sent.")
    if time.time() - job.when > late:
        raise Problem("Instagram time is outside the late window. Update ig or use --ig-late-minutes.")
    if stage == "new" or time.time() - created >= 23 * 3600:
        remote = transfer(graph, job, edge)
        state.save(job, "uploaded", remote)
    status = graph.call(remote, fields="status_code").get("status_code")
    if status == "PUBLISHED":
        state.save(job, "posted", remote)
        return None
    if status in {"ERROR", "EXPIRED"}:
        state.save(job, "new")
        raise Problem(f"Instagram container {remote} is {status}. Rerun to prepare a fresh container.")
    if status != "FINISHED":
        LOG.info("%s | Instagram is still processing container %s (%s).", job.label, remote, status)
        return time.time() + 60
    if time.time() < job.when:
        LOG.info("%s | Instagram container %s is ready.", job.label, remote)
        return job.when
    if time.time() - job.when > late:
        raise Problem("Instagram processing finished after the late window")
    quota(graph, job.target, required=False)
    if time.time() - job.when > late:
        raise Problem("Instagram quota check finished after the late window")
    reply = publish_intent(graph, state, job, remote, job.target + "/media_publish", {"creation_id": remote})
    media = remote_id(reply.get("id"))
    state.save(job, "posted", media)
    LOG.info("%s | Instagram published (%s).", job.label, media)
    return None


def log_setup(folder, dry):
    handlers = [logging.StreamHandler(sys.stdout)]
    if not dry:
        folder.mkdir(parents=True, exist_ok=True)
        handlers.append(logging.FileHandler(folder / "post_meta.log", encoding="utf-8"))
    logging.basicConfig(handlers=handlers, level=logging.INFO,
                        format="%(asctime)s %(levelname)s %(message)s", force=True)


def run(args, state, config, eastern):
    selected = PLATFORMS if args.platform == "both" else (args.platform,)
    year = args.year or datetime.now(eastern).year
    data = json.loads(args.batch.read_text(encoding="utf-8-sig"))
    if not isinstance(data, list) or not data:
        raise Problem("Batch JSON must be a nonempty array")
    ffmpeg = config.get("META_FFMPEG") or shutil.which("ffmpeg") or str(LOCAL_FFMPEG)
    root = Path(args.video_dir or config.get("META_VIDEO_DIR", DEFAULT_VIDEOS)).resolve()
    version = config.get("META_GRAPH_VERSION", "v27.0")
    if not re.fullmatch(r"v\d+\.\d+", version):
        raise Problem("META_GRAPH_VERSION must look like v27.0")
    jobs, clients, targets, cache, seen = [], {}, {}, {}, set()
    errors = 0
    for platform in selected:
        targets[platform] = "0"
        try:
            target, token = account(config, platform)
            targets[platform] = target
            graph = Graph(version, token)
            if platform == "fb":
                if str(graph.call("me", fields="id").get("id")) != target:
                    raise Problem("META_PAGE_TOKEN does not identify META_PAGE_ID")
            else:
                if str(graph.call(target, fields="id,username").get("id")) != target:
                    raise Problem("META_IG_TOKEN cannot read META_IG_USER_ID")
                if args.dry_run:
                    quota(graph, target)
            clients[platform], targets[platform] = graph, target
        except Problem as error:
            LOG.error("%s account | %s", platform.upper(), error)
            errors += 1

    for i, row in enumerate(data, 1):
        if not isinstance(row, dict) or not {"file", "caption", "fb", "ig"}.issubset(row):
            LOG.error("Row %s needs file, caption, fb and ig.", i)
            errors += 1
            continue
        try:
            times = {p: eastern_time(row[p], year, eastern) for p in PLATFORMS}
            if times["ig"] - times["fb"] != 4 * 3600:
                LOG.warning("Row %s | Instagram is not four elapsed hours after Facebook. Using both explicit times.", i)
        except Problem as error:
            LOG.error("Row %s | %s", i, error)
            errors += 1
            continue
        for platform in selected if args.dry_run else clients:
            try:
                job = make_job(row, platform, times[platform], root, targets[platform], ffmpeg, cache)
                pair = platform, job.key
                if pair in seen:
                    raise Problem("Same video content appears twice for this platform")
                seen.add(pair)
                if args.dry_run:
                    preflight(job)
                jobs.append(job)
            except (Problem, ValueError, OSError, subprocess.SubprocessError) as error:
                LOG.error("Row %s %s | %s", i, platform.upper(), error)
                errors += 1

    queue = []
    late = args.ig_late_minutes * 60
    for job in jobs:
        stage, remote, recorded, cover_done, _ = state.get(job)
        if stage in {"submitting", "scheduled", "posted"} and recorded != job.when:
            LOG.error("%s | Time differs from saved %s record (%s). Verify it in Meta.", job.label, stage, remote)
            errors += 1
            continue
        if stage == "posted" or stage == "scheduled" and (cover_done or not job.thumbnail):
            LOG.info("%s | Already %s (%s).", job.label, stage, remote)
            continue
        if stage in {"submitting", "scheduled"}:
            due = 0
        elif job.platform == "fb":
            if job.when - time.time() <= FB_MIN_LEAD:
                LOG.error("%s | Facebook needs more than 10 minutes of lead time.", job.label)
                errors += 1
                continue
            due = job.when - FB_MAX_LEAD + 1
        else:
            if time.time() - job.when > late:
                LOG.error("%s | Instagram time is outside its late window.", job.label)
                errors += 1
                continue
            due = job.when - IG_PREPARE
        when = datetime.fromtimestamp(job.when, timezone.utc).astimezone(eastern)
        cover = "PNG" if job.thumbnail else "JPEG URL" if job.cover_url else f"frame {job.offset} ms" if job.platform == "ig" else "automatic"
        LOG.info("%s | %s | %s | cover %s%s", job.label, when.isoformat(timespec="minutes"), stage, cover,
                 " | outside Facebook scheduling window for now" if job.platform == "fb" and due > time.time() else "")
        queue.append((due, job))

    if args.dry_run:
        return int(bool(errors))
    while queue:
        queue.sort(key=lambda item: (item[0], item[1].when))
        due, job = queue[0]
        if due > time.time():
            if args.once:
                LOG.info("%s remaining item(s) deferred to a later run.", len(queue))
                break
            LOG.info("Waiting until %s Eastern for the next operation.",
                     datetime.fromtimestamp(due, eastern).strftime("%b %d %I:%M:%S %p"))
            while due > time.time():
                time.sleep(max(0, min(60, due - time.time())))
        queue.pop(0)
        stage, remote, _, cover_done, created = state.get(job)
        graph = clients[job.platform]
        try:
            if job.platform == "fb":
                facebook(graph, state, job, stage, remote, cover_done)
            else:
                next_due = instagram(graph, state, job, stage, remote, created, late)
                if next_due is not None and not args.once:
                    queue.append((next_due, job))
        except (Problem, OSError) as error:
            LOG.error("%s | %s", job.label, error)
            errors += 1
    return int(bool(errors))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("batch", type=Path)
    parser.add_argument("--env", type=Path, default=DEFAULT_HOME / ".env")
    parser.add_argument("--state-dir", type=Path, default=DEFAULT_HOME)
    parser.add_argument("--video-dir")
    parser.add_argument("--platform", choices=("both", *PLATFORMS), default="both")
    parser.add_argument("--year", type=int, help="Year for month/day times (default: current Eastern year)")
    parser.add_argument("--ig-late-minutes", type=int, default=15)
    parser.add_argument("--once", action="store_true", help="Process currently eligible work without waiting for future times")
    parser.add_argument("--dry-run", action="store_true", help="Validate local inputs and make read-only Meta checks")
    args = parser.parse_args()
    if not 0 <= args.ig_late_minutes <= 1440 or args.year is not None and not 1 <= args.year <= 9999:
        parser.error("Invalid year or late window (0–1440 minutes)")
    try:
        log_setup(args.state_dir, args.dry_run)
        eastern = ZoneInfo("America/New_York")
        config = read_env(args.env)
        db = args.state_dir.resolve() / "post_meta.sqlite3"
        if args.dry_run:
            with closing(State(db, dry=True)) as state:
                return run(args, state, config, eastern)
        with ExitStack() as locks:
            for platform in PLATFORMS if args.platform == "both" else (args.platform,):
                locks.enter_context(state_lock(db.with_suffix(f".{platform}.lock")))
            with closing(State(db, dry=False)) as state:
                return run(args, state, config, eastern)
    except ZoneInfoNotFoundError:
        LOG.error("Eastern time-zone data is missing. Install it with: python -m pip install tzdata")
    except (Problem, OSError, ValueError, sqlite3.Error) as error:
        LOG.error("%s", error)
    except KeyboardInterrupt:
        LOG.info("Stopped. Saved activity will be reconciled on the next run.")
        return 130
    return 1


if __name__ == "__main__":
    sys.exit(main())
