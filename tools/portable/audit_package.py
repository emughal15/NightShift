"""Generate dependency notices and check the portable payload before publishing it."""

import importlib.metadata as metadata
import json
import os
from pathlib import Path
import re
import shutil
import stat
import sys


DEFAULT_CONFIG = {"PythonPath": "", "FfmpegPath": "", "OllamaModel": "gemma4:12b", "Jobs": []}
FORBIDDEN_NAMES = {                                              # never in a package, anywhere
    ".env", ".git", ".venv", "__pycache__", "private",
    "metapost.json", "youtube.json", "tiktok.json",               # sign-ins and tokens
}
USER_DATA_NAMES = {                                              # your data: never in NightShift's own folders
    "clips", "logs", "models", "to-upload", "to-reels", "to-shorts", "to-tiktok",
}                                                                # (python\ is third-party code: ctranslate2 has a "models" package)
ROOT_DIRS = {"docs", "en", "ffmpeg", "licenses", "node", "python", "runtimes", "tools"}  # docs: the Pro setup guides
TOKEN = re.compile(
    rb"\b(?:EAA(?=[A-Za-z0-9]*[a-z])[A-Za-z0-9]{40,}|hf_[A-Za-z0-9]{30,}|"  # Meta tokens mix case; a hex hash doesn't
    rb"gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{45,}|"
    rb"sk-(?:proj-)?[A-Za-z0-9_-]{25,}|AKIA[A-Z0-9]{16})\b"
    rb"|(?:discord(?:app)?\.com/api/webhooks/\d+/[A-Za-z0-9_-]{30,})"
    rb"|-----BEGIN (?:[A-Z]+ )?PRIVATE KEY-----\r?\n[A-Za-z0-9+/]{30,}"
)
TOKEN_FIELD = re.compile(
    rb"""(?im)(?:^|[,{]\s*)["']?(?:access[_-]?token|page[_-]?token|bearer[_-]?token|"""
    rb"""app[_-]?secret|api[_-]?key|token|client[_-]?secret|password)["']?\s*[:=]\s*["'][^"'\s]{8,}["']"""
)
DRIVE_PATH = re.compile(rb"(?i)(?<![A-Z])[A-Z]:[\\/]+[A-Z0-9_]")


def package_key(name):
    return re.sub(r"[-_.]+", "-", name).lower()


def write_notices(root, lock):
    site = root / "python" / "Lib" / "site-packages"
    expected = {
        package_key(name): version
        for name, version in (line.split("==") for line in lock.read_text().splitlines()
                              if line and not line.startswith("#"))
    }
    packages = sorted(metadata.distributions(path=[str(site)]), key=lambda d: d.metadata["Name"].lower())
    installed = {package_key(d.metadata["Name"]): d.version for d in packages}
    if installed != expected:
        bad = {key for key in installed.keys() | expected.keys() if installed.get(key) != expected.get(key)}
        raise ValueError("Installed dependencies differ from the lock: " + ", ".join(sorted(bad)))
    if (site / "av.libs").exists():
        raise ValueError("Found a PyAV wheel with its own FFmpeg DLLs. Build against the LGPL DLLs.")

    dest = root / "LICENSES" / "Python-packages"
    dest.mkdir(parents=True, exist_ok=True)
    summary = []
    for dist in packages:
        name = dist.metadata["Name"]
        license_name = dist.metadata.get("License-Expression") or dist.metadata.get("License", "").strip()
        classifiers = [item for item in dist.metadata.get_all("Classifier", []) if item.startswith("License ::")]
        summary.append(f"{name} {dist.version}: {license_name or ', '.join(classifiers) or 'See package metadata'}")
        has_notice = False
        for entry in dist.files or ():
            # Only copy notices from the wheel metadata. The installed wheel also retains these files.
            if (not entry.parts[0].endswith(".dist-info") or
                    not (entry.name.upper().startswith(("LICENSE", "COPYING", "NOTICE", "AUTHORS")) or
                         "licenses" in entry.parts)):
                continue
            source = Path(dist.locate_file(entry))
            if source.is_file() and source.suffix != ".pyc":
                relative = Path(*entry.parts[1:])
                target = dest / package_key(name) / relative
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(source, target)
                has_notice = True
        if not has_notice:
            target = dest / package_key(name) / "METADATA.txt"
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(dist.read_text("METADATA") or "", encoding="utf-8")
    (dest / "INDEX.txt").write_text("\n".join(summary) + "\n", encoding="utf-8")


def reparse_point(path):
    return path.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT


def audit(root, private_values):
    if reparse_point(root):
        raise ValueError("Package root is a link.")
    if json.loads((root / "nightshift.json").read_text(encoding="utf-8-sig")) != DEFAULT_CONFIG:
        raise ValueError("The package does not contain the clean default nightshift.json.")
    known = {}                                                    # encoded form -> which private value (never printed)
    for number, value in enumerate(private_values, 1):
        if value and len(value) < 5:
            raise ValueError(f"Private value {number} is only {len(value)} characters: the caller split a value apart.")
        if value:
            for form in (value, value.replace("\\", "/"), value.replace("\\", "\\\\")):
                for encoding in ("utf-8", "utf-16-le"):
                    known[form.lower().encode(encoding)] = f"private value {number} ({encoding})"

    problems = []
    for base, dirs, files in os.walk(root):
        for name in dirs + files:
            path = Path(base) / name
            relative = path.relative_to(root)
            key = name.lower()
            user_data = key in USER_DATA_NAMES and relative.parts[0].lower() != "python"
            if reparse_point(path) or key in FORBIDDEN_NAMES or user_data or key.startswith(".env.") or path.suffix.lower() in {
                    ".log", ".mp4", ".pfx", ".pdb", ".pyc"}:
                raise ValueError(f"Unexpected private or generated item: {relative}")
            if len(relative.parts) == 1 and name in dirs and key not in ROOT_DIRS:
                raise ValueError(f"Unexpected top-level folder: {relative}")
            if name in dirs:
                continue
            raw = path.read_bytes()
            lower = raw.lower()
            path_bytes = str(relative).lower().encode("utf-8")
            for value, label in known.items():
                if value in lower or value in path_bytes:
                    problems.append(f"Owner email or local path in {relative}: {label}")
            first_party = len(relative.parts) == 1 or relative.parts[0].lower() in ("tools", "docs")
            # Secret patterns only fit our own files. Bundled runtimes (python, node, ffmpeg) ship their own
            # test keys and binary noise; anything of ours that leaked there is still caught by the check above.
            secret = first_party and (TOKEN.search(raw) or TOKEN_FIELD.search(raw))
            if secret:
                problems.append(f"Possible secret in {relative}: {secret.group(0)[:40]!r}")
            if relative.parts[0].lower() == "tools" and DRIVE_PATH.search(raw):
                problems.append(f"Hardcoded drive path in {relative}")
    if problems:
        raise ValueError("\n".join(problems))


def main():
    action, folder, *values = sys.argv[1:]
    root = Path(folder).absolute()
    if action == "notices":
        write_notices(root, Path(values[0]))
    else:
        audit(root, values)
        print("Portable payload audit passed.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError) as exc:
        sys.exit(str(exc))
