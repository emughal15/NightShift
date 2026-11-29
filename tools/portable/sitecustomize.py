"""Initialize the private Python runtime shipped with NightShift."""

import os
from pathlib import Path
import sys


# Keep the handle alive so PyAV can load the bundled shared libraries.
ffmpeg_dlls = os.add_dll_directory(Path(sys.base_prefix).parent / "ffmpeg")

# The embeddable runtime ignores PYTHONIOENCODING in ._pth isolation mode.
for stream in (sys.stdout, sys.stderr):
    if stream is not None:
        stream.reconfigure(encoding="utf-8", errors=stream.errors)
