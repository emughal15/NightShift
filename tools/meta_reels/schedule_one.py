"""Reserve a Meta slot after a render, or publish queued Instagram Reels."""

import argparse
from collections import Counter
from contextlib import closing, nullcontext
from datetime import datetime, timedelta
import json
import os
from pathlib import Path
import re
import shutil
import sqlite3
import subprocess
import sys
from tempfile import NamedTemporaryFile
import time
from zoneinfo import ZoneInfo, ZoneInfoNotFoundError

import post_meta as meta


SLOT_HOURS = (14, 19)
IG_GAP = 4 * 3600
FB_LEAD = 15 * 60  # Leave time for the upload before Meta's 10-minute cutoff.
IG_LOOKAHEAD = 16 * 60  # Start a worker before the next 15-minute Task Scheduler tick.
IG_LATE_MINUTES = 45
ACTIVE = {"submitting", "scheduled", "posted"}
CONFIRMED = {"scheduled", "posted"}
POSTER = Path(__file__).with_name("post_meta.py")


def read_rows(path):
    rows = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(rows, list) or not all(isinstance(row, dict) for row in rows):
        raise meta.Problem(f"{path.name} must contain an array of objects")
    return rows


def save_rows(path, rows):
    # Readers see either the previous reservation list or the complete new one.
    with NamedTemporaryFile(mode="w", encoding="utf-8", dir=path.parent, delete=False) as handle:
        temp = Path(handle.name)
        try:
            json.dump(rows, handle, indent=2, ensure_ascii=False)
            handle.write("\n")
            handle.flush()
            os.fsync(handle.fileno())
        except BaseException:
            handle.close()
            temp.unlink(missing_ok=True)
            raise
    try:
        for attempt in range(5):
            try:
                temp.replace(path)
                break
            except PermissionError:
                if attempt == 4:
                    raise
                time.sleep(0.1)
    finally:
        temp.unlink(missing_ok=True)


def iso(stamp, eastern):
    return datetime.fromtimestamp(stamp, eastern).isoformat(timespec="minutes")


def file_key(value):
    if not isinstance(value, str) or not value or Path(value).name != value or Path(value).suffix.lower() != ".mp4":
        raise meta.Problem("Use an MP4 filename from the video folder, including the .mp4 extension")
    return value.casefold()


def load_batches(root, extra, now, eastern):
    paths = sorted(root.glob("meta-batch-*.json"))
    if extra:
        extra = extra.resolve()
        paths = [path for path in paths if path != extra] + [extra]
    sources, bookings = {}, set()
    for path in paths:
        dated = re.search(r"(\d{4})-\d{2}-\d{2}$", path.stem)
        year = int(dated[1]) if dated else datetime.fromtimestamp(now, eastern).year
        for row in read_rows(path):
            try:
                key = file_key(row["file"])
                if not isinstance(row["caption"], str) or not row["caption"].strip():
                    raise meta.Problem("caption must be nonempty text")
                fb = meta.eastern_time(row["fb"], year, eastern)
                ig = meta.eastern_time(row["ig"], year, eastern)
            except (KeyError, meta.Problem) as error:
                raise meta.Problem(f"{path.name}: invalid Meta batch row ({error})") from None
            sources[key] = row
            bookings.add((fb, ig, key))
    return sources, bookings


def upload_caption(path):
    if not path.is_file():
        raise meta.Problem(f"No caption in a Meta batch and no {path.name} sidecar")
    lines = path.read_text(encoding="utf-8-sig").strip().splitlines()
    output = []
    section = None
    for line in lines:
        heading = re.sub(r"^#{1,6}\s+", "", line.strip())
        if re.fullmatch(r"TAGS(?:\s*[:(].*)?", heading, re.IGNORECASE):
            break
        if section is None and not output and re.fullmatch(r"TITLE\s*:?", heading, re.IGNORECASE):
            section = "title"
            continue
        if section != "description" and (section != "title" or output) and re.fullmatch(
                r"DESCRIPTION\s*:?", heading, re.IGNORECASE):
            section = "description"
            continue
        output.append(line)
    return "\n".join(output).strip()


def fit_caption(caption):
    if not caption.strip():
        raise meta.Problem("Caption is empty")
    tags = list(re.finditer(r"(?<!\w)#\w+", caption))
    for tag in reversed(tags[5:]):
        caption = caption[:tag.start()] + caption[tag.end():]
    if len(tags) > 5:
        print("Using the first five hashtags for Meta.", flush=True)
    if len(caption) > 2200:
        print("Shortening caption to Instagram's 2,200-character limit.", flush=True)
        caption = caption[:2200].rsplit(maxsplit=1)[0] if re.search(r"\s", caption[:2200]) else caption[:2200]
    return caption.strip()


def saved_posts(folder):
    path = folder / "post_meta.sqlite3"
    if not path.is_file():
        return {}
    with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as db:
        rows = db.execute("SELECT platform, target, digest, stage, publish_time FROM posts").fetchall()
    return {(platform, target, digest): (stage, stamp) for platform, target, digest, stage, stamp in rows}


def configuration(args, live):
    values = meta.read_env(args.env)
    keys = {"fb": "META_PAGE_ID", "ig": "META_IG_USER_ID"}
    targets = {platform: meta.account(values, platform)[0] if live else values.get(key, "")
               for platform, key in keys.items()}
    root = Path(args.video_dir or values.get("META_VIDEO_DIR", meta.DEFAULT_VIDEOS)).resolve()
    ffmpeg = values.get("META_FFMPEG") or shutil.which("ffmpeg") or str(meta.LOCAL_FFMPEG)
    return targets, root, ffmpeg


def next_slot(now, eastern, key, bookings, posted, targets, preferred=None):
    start = datetime.fromtimestamp(now, eastern).date()
    remote_fb = Counter()
    remote_ig = set()
    for (platform, account, _), (stage, stamp) in posted.items():
        if stage not in ACTIVE or targets[platform] and account != targets[platform]:
            continue
        if platform == "fb":
            remote_fb[stamp] += 1
        else:
            remote_ig.add(stamp)
    available = []
    for offset in range(30):
        day = start + timedelta(days=offset)
        for hour in SLOT_HOURS:
            fb = int(datetime(day.year, day.month, day.day, hour, tzinfo=eastern).timestamp())
            ig = fb + IG_GAP
            if not FB_LEAD <= fb - now < meta.FB_MAX_LEAD:
                continue
            others = [(fb_at, ig_at) for fb_at, ig_at, owner in bookings if (fb_at, ig_at, owner) != (fb, ig, key)]
            counts = Counter(fb_at for fb_at, _ in others) | remote_fb
            if counts[fb] or ig in remote_ig or any(ig_at == ig for _, ig_at in others):
                continue
            if sum(count for stamp, count in counts.items() if datetime.fromtimestamp(stamp, eastern).date() == day) < 2:
                if preferred is None or fb == preferred:
                    return fb, ig
                available.append((fb, ig))
    if available:
        return available[0]
    raise meta.Problem("Both daily Meta slots are booked within Facebook's 29-day scheduling window")


def call_poster(args, root, platform, rows):
    # post_meta reads every row's fb/ig fields even in single-platform mode.
    with NamedTemporaryFile(mode="w", encoding="utf-8", dir=args.state_dir, suffix=".json", delete=False) as handle:
        temp = Path(handle.name)
        try:
            json.dump(rows, handle, ensure_ascii=False)
        except BaseException:
            handle.close()
            temp.unlink(missing_ok=True)
            raise
    mode = ["--once"] if platform == "fb" else ["--ig-late-minutes", str(IG_LATE_MINUTES)]
    try:
        return subprocess.run([sys.executable, "-B", "-X", "utf8", str(POSTER), str(temp), "--platform", platform,
                               "--state-dir", str(args.state_dir), "--env", str(args.env),
                               "--video-dir", str(root), *mode]).returncode
    finally:
        temp.unlink(missing_ok=True)


def schedule(args, queue_file, eastern):
    name = file_key(args.video)
    targets, root, ffmpeg = configuration(args, live=False)
    video = root / args.video
    if not video.is_file() or not video.with_name(video.stem + "-thumbnail.png").is_file():
        print(f"Skipped {args.video}: MP4 or matching thumbnail is missing.")
        return 0

    now = int(time.time())
    rows = read_rows(queue_file) if queue_file.exists() else []
    posted = saved_posts(args.state_dir)
    sources, bookings = load_batches(root, args.batch, now, eastern)
    source = sources.get(name)
    fb_file = meta.video_path(root, source.get("fb_file", args.video) if source else args.video)
    cache = {fb_file: meta.inspect_video(fb_file, ffmpeg)}
    fb_digest = cache[fb_file][-2]
    fb_records = [(stage, stamp) for (platform, target, digest), (stage, stamp) in posted.items()
                  if digest == fb_digest and platform == "fb" and (not targets["fb"] or target == targets["fb"])]
    if any(stage in CONFIRMED for stage, _ in fb_records):
        print(f"Skipped {args.video}: Facebook already confirmed this video.")
        return 0

    if source is not None:
        caption = source["caption"]
        print("Using caption from a Meta batch.")
    else:
        caption = upload_caption(video.with_name(video.stem + "-upload.txt"))
        print("Using caption from the upload sidecar.")
    row = {"file": args.video, "caption": fit_caption(caption)}
    for option in ("fb_file", "ig_video_url", "ig_cover_url", "ig_thumb_offset_ms"):
        if source is not None and option in source:
            row[option] = source[option]

    for platform in meta.PLATFORMS:
        job = meta.make_job(row, platform, now, root, targets[platform], ffmpeg, cache)
        row[f"{platform}_digest"] = job.key
        row[f"{platform}_target"] = job.target

    prior = next((item for item in rows if (not targets["fb"] or item["fb_target"] == targets["fb"])
                  and (file_key(item["file"]) == name or item["ig_digest"] == row["ig_digest"])), None)
    if prior and (prior["fb_digest"] != row["fb_digest"] or prior["ig_digest"] != row["ig_digest"]):
        raise meta.Problem("The video changed after reserving a slot. Check the saved reservation before rescheduling.")
    if prior and (targets["ig"] and targets["ig"] != prior["ig_target"]):
        raise meta.Problem("The Instagram account changed after reserving this slot")
    uncertain = [stamp for stage, stamp in fb_records if stage == "submitting"]
    if uncertain and (not prior or uncertain != [meta.eastern_time(prior["fb"], 1, eastern)]):
        raise meta.Problem("An earlier Facebook submission needs reconciliation in post_meta.py")

    for item in rows:
        if not targets["fb"] or item["fb_target"] == targets["fb"]:
            bookings.add((meta.eastern_time(item["fb"], 1, eastern), meta.eastern_time(item["ig"], 1, eastern),
                          file_key(item["file"])))
    if uncertain:
        # Reuse the stored caption and times after a failed or interrupted submission.
        row = prior
    else:
        preferred = meta.eastern_time(prior["fb"], 1, eastern) if prior else None
        fb, ig = next_slot(now, eastern, name, bookings, posted, targets, preferred)
        if fb == preferred:
            row = prior
        else:
            row.update(fb=iso(fb, eastern), ig=iso(ig, eastern))

    print(f"{row['file']} | Facebook {row['fb']} | Instagram {row['ig']}", flush=True)
    if args.dry_run:
        print("Dry run. No slot reserved and no requests sent to Meta.")
        return 0

    targets, _, _ = configuration(args, live=True)
    if any(row[f"{p}_target"] != targets[p] for p in meta.PLATFORMS):
        raise meta.Problem("Meta accounts changed while preparing this reservation")
    if row is not prior:
        if prior:
            rows.remove(prior)
        rows.append(row)
        save_rows(queue_file, rows)
    code = call_poster(args, root, "fb", [row])
    if code:
        return code
    state, stamp = saved_posts(args.state_dir).get(("fb", row["fb_target"], row["fb_digest"]), ("new", 0))
    if state not in CONFIRMED or stamp != meta.eastern_time(row["fb"], 1, eastern):
        raise meta.Problem("Facebook did not confirm this reservation. The same slot is held for retry.")
    print("Facebook confirmed. Instagram is queued for the separate worker.")
    return 0


def publish_due(args, queue_file, eastern):
    if not queue_file.is_file():
        return 0
    rows = read_rows(queue_file)
    posted = saved_posts(args.state_dir)
    now = int(time.time())
    due = []
    for row in rows:
        fb, stamp = posted.get(("fb", row["fb_target"], row["fb_digest"]), ("new", 0))
        if fb not in CONFIRMED or stamp != meta.eastern_time(row["fb"], 1, eastern):
            continue
        ig, _ = posted.get(("ig", row["ig_target"], row["ig_digest"]), ("new", 0))
        when = meta.eastern_time(row["ig"], 1, eastern)
        if ig == "submitting" or (ig != "posted" and now - IG_LATE_MINUTES * 60 <= when <= now + IG_LOOKAHEAD):
            due.append(row)
    if not due:
        return 0
    targets, root, ffmpeg = configuration(args, live=not args.dry_run)
    cache = {}
    valid = []
    for row in due:
        if targets["ig"] and row["ig_target"] != targets["ig"]:
            print(f"Instagram account changed for {row['file']}. Verify its reservation.", file=sys.stderr)
            continue
        try:
            # A rerender with different bytes must not be sent into a confirmed slot.
            job = meta.make_job(row, "ig", now, root, row["ig_target"], ffmpeg, cache)
            if job.key != row["ig_digest"]:
                raise meta.Problem("MP4 changed since reserving the slot")
            valid.append(row)
            print(f"Instagram worker | {row['file']} | {row['ig']}", flush=True)
        except (meta.Problem, OSError, subprocess.SubprocessError) as error:
            print(f"{row['file']}: {error}", file=sys.stderr)
    if args.dry_run:
        print("Dry run. No requests sent to Meta.")
    elif valid:
        code = call_poster(args, root, "ig", valid)
        if code:
            return code
    return int(len(valid) != len(due))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("video", nargs="?", help="Exact rendered MP4 filename")
    parser.add_argument("--publish-due", action="store_true", help="Pick up upcoming Instagram reservations")
    parser.add_argument("--dry-run", action="store_true", help="Preview locally without Meta requests or reservations")
    parser.add_argument("--batch", type=Path, help="Additional caption and reservation batch")
    parser.add_argument("--video-dir")
    parser.add_argument("--state-dir", type=Path, default=meta.DEFAULT_HOME)
    parser.add_argument("--env", type=Path, default=meta.DEFAULT_HOME / ".env")
    args = parser.parse_args()
    if bool(args.video) == args.publish_due:
        parser.error("Pass one video filename or --publish-due")
    try:
        eastern = ZoneInfo("America/New_York")
        args.state_dir = args.state_dir.resolve()
        queue_file = args.state_dir / "schedule-slots.json"
        if args.publish_due:
            return publish_due(args, queue_file, eastern)
        if not args.dry_run:
            args.state_dir.mkdir(parents=True, exist_ok=True)
        lock = nullcontext() if args.dry_run else meta.state_lock(queue_file.with_suffix(".lock"))
        with lock:
            return schedule(args, queue_file, eastern)
    except ZoneInfoNotFoundError:
        print("Install Eastern time-zone data with: python -m pip install tzdata", file=sys.stderr)
    except (meta.Problem, OSError, ValueError, KeyError, sqlite3.Error, subprocess.SubprocessError) as error:
        print(f"Meta scheduling failed: {error}", file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main())
