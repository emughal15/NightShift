"""Publish approved NightShift clips with Meta Graph API v27.0 (Facebook Login)."""
import argparse
from contextlib import nullcontext
from datetime import datetime, timezone
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import sys
import time
from urllib.parse import urlsplit

import requests
from clipper import ClipperError, lock_output, ready

GRAPH = "https://graph.facebook.com/v27.0/"
PLATFORMS = ("instagram", "facebook")
SETTLE_SECONDS = 30  # a clip dropped in may still be copying


class MetaError(Exception):
    def __init__(self, message, kind="unknown"):
        super().__init__(message)
        self.kind = kind


def api(cfg, method, path, *, fields=None, data=None, video=None, retry=False):
    url = GRAPH + path
    headers = {"Authorization": "Bearer " + cfg["token"]}
    if video:
        if urlsplit(path)[:2] != ("https", "rupload.facebook.com"):
            raise MetaError("Unexpected upload host returned by Meta.")
        url = path
        headers.update(Authorization="OAuth " + cfg["token"], offset="0",
                       file_size=str(video.stat().st_size), **{"Content-Type": "application/octet-stream"})
    for attempt in range(4):
        delay = 2 ** (attempt + 1)
        try:
            with video.open("rb") if video else nullcontext(data) as body:
                r = requests.request(method, url, params={"fields": fields} if fields else None,
                                     data=body, headers=headers, timeout=(15, 180), allow_redirects=False)
            try:
                result = r.json()
            except ValueError:
                result = {}
            if not isinstance(result, dict):
                result = {}
            error = result.get("error") or result.get("debug_info") or {}
            if r.ok and not r.is_redirect and result and not error and result.get("success") is not False:
                return result
            code = error.get("code")
            detail = str(error.get("error_user_msg") or error.get("message") or "Unexpected Meta response")
            detail = detail.replace(cfg["token"], "[redacted]")[:500]
            kind = "rejected"
            if code == 190 or r.status_code == 401:
                kind = "token"
            elif code in (10, 200) or r.status_code == 403:
                kind = "permissions"
            elif r.status_code == 429 or code in (4, 17, 32, 613, 80002):
                kind = "rate limit"
                wait = r.headers.get("Retry-After", "")
                if wait.isdecimal():
                    delay = max(delay, int(wait))
            elif r.status_code >= 500 or error.get("is_transient") or error.get("retriable"):
                kind = "transient"
            elif not error:
                kind = "unknown"
            problem = MetaError(f"{kind}: HTTP {r.status_code}, Meta {code}: {detail}", kind)
        except requests.RequestException as exc:
            problem = MetaError(f"Network failure ({type(exc).__name__})", "transient")
        if not retry or attempt == 3 or problem.kind not in ("transient", "rate limit") or delay > 60:
            raise problem
        print(f"{problem}; retry in {delay}s", flush=True)
        time.sleep(delay)


def caption(text, instagram):
    count = 0

    def tag(match):
        nonlocal count
        if match[0].casefold() == "#shorts":
            return ""
        count += 1
        return match[0] if not instagram or count <= 30 else ""

    value = re.sub(r"(?<!\w)#\w+", tag, text).strip()
    if instagram and len(value) > 2200:
        # Reserve room for attribution even when the description is unusually long.
        lines = value.splitlines()
        credit = next((line for line in lines if "credit:" in line.casefold()), "")
        if credit:
            value = "\n".join(line for line in lines if line != credit)
            value = value[:max(0, 2198 - len(credit))].rstrip() + "\n\n" + credit
        value = value[:2200].rstrip()
    return value


def digest(video):
    h = hashlib.sha256()
    with video.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def now():
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


def score(video):
    """The score in "01 - 4.24 - channel - title" or "channel - 4.24 - title". Unscored clips go last."""
    found = re.search(r"(?:^| - )(\d+\.\d\d) - ", video.name)
    return float(found[1]) if found else 0.0


def settled(video):
    info = video.stat()
    # A copy keeps the source's modified time, so look at when this file was created too.
    created = getattr(info, "st_birthtime", info.st_ctime)
    age = time.time() - max(created, info.st_mtime)
    # A just-written file can look a few ms in the future (file time and clock round differently),
    # so only a time far in the future counts as settled; a small negative age means "still new".
    return age >= SETTLE_SECONDS or age <= -SETTLE_SECONDS


def eligible(records, platform, cfg):
    times = [datetime.fromisoformat(row["time"]) for row in records
             if row["platform"] == platform and row["state"] in ("posted", "publishing", "review")]
    local = datetime.now().astimezone()
    today = sum(t.astimezone().date() == local.date() for t in times)
    return today < cfg["daily_cap"] and all(
        (local - t).total_seconds() >= cfg["gap_hours"] * 3600 for t in times)


def publish(cfg, video, text, row, save):
    ig = row["platform"] == "instagram"
    target = cfg["ig_user_id"] if ig else cfg["page_id"]
    edge = target + ("/media" if ig else "/video_reels")
    if row["state"] == "new":
        data = dict(media_type="REELS", upload_type="resumable", caption=text) if ig else dict(upload_phase="start")
        for attempt in range(3):
            session = api(cfg, "POST", edge, data=data, retry=True)
            remote = str(session["id" if ig else "video_id"])
            try:
                upload = api(cfg, "POST", session["uri" if ig else "upload_url"], video=video)
                break
            except MetaError as exc:
                if exc.kind != "transient" or attempt == 2:
                    raise
                # No publish call yet. Restart the interrupted transfer with a fresh upload session.
                print(f"Upload interrupted. Opening a new session in {2 ** (attempt + 1)}s.")
                time.sleep(2 ** (attempt + 1))
        if upload.get("success") is not True:
            raise MetaError("Upload acknowledgement missing.")
        row.update(state="uploaded", remote_id=remote)
        save()

    remote = row["remote_id"]
    if ig:
        for attempt in range(6):
            status = api(cfg, "GET", remote, fields="status_code,status", retry=True)
            code = status["status_code"]
            if code == "FINISHED" and row["state"] == "uploaded":
                break
            if code in ("ERROR", "EXPIRED"):
                raise MetaError(str(status.get("status") or code), "rejected")
            if row["state"] == "publishing":
                message = f"Verify IG container {remote} ({code}) in Instagram before reconciling posted.json."
                row.update(state="review", error=message)
                save()
                raise MetaError(message)
            if attempt == 5:
                print(f"Instagram container {remote} is still {code}; checking next pass.")
                return
            time.sleep(60)

    if row["state"] == "uploaded":
        # Write intent first. A lost publish response must never cause an automatic second POST.
        row.update(state="publishing", time=now())
        save()
        try:
            if ig:
                result = api(cfg, "POST", target + "/media_publish", data={"creation_id": remote})
                media_id = str(result["id"])
            else:
                result = api(cfg, "POST", edge, data=dict(upload_phase="finish", video_id=remote,
                                                         video_state="PUBLISHED", description=text))
                if result.get("success") is not True:
                    raise MetaError("Facebook finish acknowledgement missing.")
        except MetaError as exc:
            if exc.kind in ("token", "permissions", "rate limit"):
                row["state"] = "uploaded"  # Meta explicitly declined this request
                save()
            raise
    if not ig:
        status = api(cfg, "GET", remote, fields="status", retry=True)["status"]
        phase = status.get("publishing_phase", {})
        for part in ("uploading_phase", "processing_phase", "publishing_phase"):
            info = status.get(part, {})
            if info.get("error") or info.get("errors") or info.get("status") == "error":
                raise MetaError(f"Facebook {part}: {info}", "rejected")
        if status.get("video_status") in ("error", "expired", "upload_failed"):
            raise MetaError(f"Facebook video {remote}: {status['video_status']}", "rejected")
        if phase.get("publish_status") != "published" and phase.get("status") not in ("complete", "completed"):
            age = datetime.now(timezone.utc) - datetime.fromisoformat(row["time"])
            if age.total_seconds() > 86400:
                message = f"Verify Facebook video {remote}: no publish confirmation after 24 hours."
                row.update(state="review", error=message)
                save()
                raise MetaError(message)
            print(f"Facebook video {remote} awaiting publish confirmation.")
            return
        if phase.get("publish_status") not in (None, "published"):
            raise MetaError(f"Facebook video {remote}: {phase['publish_status']}")
        media_id = remote
    row.update(state="posted", media_id=media_id, time=now())
    save()
    print(f"Posted {video.name} to {row['platform']} ({media_id}).")


def archive(video, folder, key):
    # Move the sidecar first. The remaining mp4 lets the next pass finish a partial move.
    dest = folder / "_posted"
    suffix = 0
    while (dest / video.name).exists():
        suffix += 1
        dest = folder / "_posted" / f"{key[:12]}-{suffix}"
    dest.mkdir(parents=True, exist_ok=True)
    side = video.with_suffix(".txt")
    saved = dest / side.name
    if side.exists():
        if saved.exists():
            raise ValueError(f"Archive sidecar already exists: {saved}")
        side.rename(saved)
    if saved.is_file():
        video.rename(dest / video.name)


def scan(folder, cfg, dry):
    if not folder.is_dir():
        print(f"No folder to post from: {folder}")
        return True
    path = folder / "posted.json"
    with nullcontext() if dry else lock_output(folder):
        records = json.loads(path.read_text("utf-8")) if path.exists() else []
        if not isinstance(records, list):
            raise ValueError("Invalid posted.json; restore your log before publishing.")
        def save():
            temporary = path.with_suffix(".json.tmp")
            with temporary.open("w", encoding="utf-8") as stream:
                json.dump(records, stream, ensure_ascii=False, indent=2)
                stream.flush()
                os.fsync(stream.fileno())
            temporary.replace(path)

        ok = True
        attempted = set()
        index = {(r["sha256"], r["platform"]): r for r in records}
        def order(item):
            video, key = item
            started = any(index.get((key, p), {}).get("state") in ("uploaded", "publishing") for p in PLATFORMS)
            # Finish a started upload first: Instagram containers expire after 24 hours.
            return not started, -score(video), video.name

        clips = [(video, digest(video)) for video in folder.glob("*.mp4") if ready(video) and settled(video)]
        for video, key in sorted(clips, key=order):
            rows = [index.get((key, platform), {}) for platform in PLATFORMS]
            if all(row.get("state") == "posted" for row in rows):
                if not dry:
                    archive(video, folder, key)
                continue
            side = source = video.with_suffix(".txt")
            if not ready(side):
                source = folder.parent / "to-upload" / side.name
                if not ready(source):
                    print(f"No caption for {video.name}: copy its .txt into {folder.name} too.")
                    ok = False
                    continue
                if not dry:
                    shutil.copyfile(source, side)
            raw = source.read_text("utf-8-sig")
            for platform, row in zip(PLATFORMS, rows):
                state = row.get("state", "new")
                if state in ("posted", "rejected", "review"):
                    if state != "posted":
                        print(f"Held {video.name} on {platform}: {row.get('error')}")
                    continue
                if platform in attempted:
                    continue
                if state != "publishing" and not eligible(records, platform, cfg):
                    if dry:
                        print(f"[dry-run] {platform}: {video.name} deferred by daily cap or minimum gap.")
                    continue
                value = caption(raw, platform == "instagram")
                if not value:
                    print(f"Empty caption: {side.name}")
                    ok = False
                    continue
                attempted.add(platform)
                if dry:
                    print(f"[dry-run] {platform}: {video.name} ({state})\n{value}")
                    continue
                if not row:
                    row.update(file=video.name, platform=platform, sha256=key, state="new")
                    records.append(row)
                    index[key, platform] = row
                try:
                    publish(cfg, video, value, row, save)
                except MetaError as exc:
                    print(f"{platform} / {video.name}: {exc}", flush=True)
                    ok = False
                    if exc.kind == "rejected":
                        row.update(state="rejected", error=str(exc))
                        save()
                    if exc.kind == "token":
                        return False
            if not dry and all(row.get("state") == "posted" for row in rows):
                archive(video, folder, key)
        return ok


def main():
    here = Path(__file__).resolve().parents[2]
    default = here if here.parent.name.lower() == "bin" else here / "bin" / "Release"
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--stage-dir", type=Path, default=default / "to-reels",
                        help="Folder of approved clips. Default: to-reels")
    parser.add_argument("--config", type=Path, help="Default: metapost.json beside the staging folder")
    parser.add_argument("--once", action="store_true", help="One scan, at most one eligible clip per platform")
    parser.add_argument("--dry-run", action="store_true", help="Preview one scan without writes or network")
    args = parser.parse_args()
    path = args.config or args.stage_dir.parent / "metapost.json"
    while True:
        cfg = {} if args.dry_run and not path.exists() else json.loads(path.read_text("utf-8-sig"))
        cfg.setdefault("daily_cap", 4)
        cfg.setdefault("gap_hours", 3)
        if type(cfg["daily_cap"]) is not int or cfg["daily_cap"] < 1:
            raise ValueError("daily_cap must be a positive integer")
        gap = cfg["gap_hours"]
        if type(gap) not in (int, float) or not math.isfinite(gap) or gap < 0:
            raise ValueError("gap_hours must be a nonnegative number")
        if not args.dry_run:
            if any(not re.fullmatch(r"[0-9]+", str(cfg.get(k, ""))) for k in ("page_id", "ig_user_id")):
                raise ValueError("Set page_id and ig_user_id in metapost.json")
            for k in ("page_id", "ig_user_id"):
                cfg[k] = str(cfg[k])
            if not isinstance(cfg.get("token"), str) or not cfg["token"].strip():
                raise ValueError("Set the Page token in metapost.json")
        ok = scan(args.stage_dir, cfg, args.dry_run)
        if args.once or args.dry_run:
            return 0 if ok else 1
        time.sleep(900)


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8", errors="backslashreplace")
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError, ClipperError) as exc:
        sys.exit(f"Metapost: {exc}")
