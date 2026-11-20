# Clipper

Clipper downloads a YouTube video or Twitch VOD and finds highlights using chat replay when available, audio peaks, and an optional pass over the transcript with local Ollama. Each clip is a center-cropped 1080×1920 MP4 with timed captions and normalized audio.

## Windows setup

1. Install Python 3.10 or later. Python 3.12 is a good choice for a fresh environment. From the NightShift project folder, run:

   ```powershell
   python -m venv .\tools\clipper\.venv
   .\tools\clipper\.venv\Scripts\python.exe -m pip install -r .\tools\clipper\requirements.txt
   ```

   With **Settings → Clipper → Python path** left at `python`, NightShift uses this `.venv` automatically. To use a different Python, enter its `python.exe` there, and install the packages with that same interpreter.
2. Get a [full FFmpeg build](https://ffmpeg.org/download.html) with `libass`, `libx264`, and `ffprobe`. Put `ffmpeg.exe` and `ffprobe.exe` on `PATH`, or set **Settings → FFmpeg path** to `ffmpeg.exe`. The command line also accepts `--ffmpeg`.
3. For YouTube, install a [JavaScript runtime supported by yt-dlp](https://github.com/yt-dlp/yt-dlp/wiki/EJS). Clipper enables Node when it finds it on `PATH`. yt-dlp can also use Deno.
4. For NVIDIA transcription, install up-to-date NVIDIA drivers and the [CUDA libraries supported by faster-whisper](https://github.com/SYSTRAN/faster-whisper#gpu) and put their DLL folders on `PATH`. Current CTranslate2 builds use CUDA 12 cuBLAS and cuDNN 9. Whisper downloads its model on first use. Clipper tries `large-v3` on CUDA, then `medium` on CUDA, then `medium` on CPU (using all but one core).
   **AMD and Intel GPUs:** Whisper runs on the CPU (faster-whisper's GPU mode is NVIDIA-only). A multi-hour VOD still finishes overnight. Video encoding uses the GPU on every brand: Clipper tries NVIDIA NVENC, then AMD AMF, then the CPU (libx264).
5. For optional AI titles and sentence trims, install [Ollama](https://ollama.com/download), pull any chat model (for example `ollama pull gemma3`), and leave Ollama running locally. Set **Ollama model** to pick one; if that model isn't installed, Clipper uses the best general model you do have. Clipper sends the candidate transcripts to `localhost:11434` and uses signal scores when Ollama is unavailable or AI is disabled.

## Run

In NightShift, use **From template → Clipper**. Enter a video link, clip count and length range, and choose whether to use AI. Start the queue and open **Open clip review** from the finished job's right-click menu.

```powershell
.\.venv\Scripts\python.exe .\tools\clipper\clipper.py --url "https://www.youtube.com/watch?v=VIDEO_ID" --out ".\private\clipper-output" --clips 8 --min 20 --max 60 --ollama-model llama3.1
```

Use `--no-ai` to skip Ollama. Use a new output folder when you change the link, clip count, clip lengths, or AI settings. With the same arguments and output folder, restarting reuses the downloaded source, available chat replay, transcript, clip plan, completed renders and review page. A source that cannot fit the requested number of non-overlapping clips produces as many as fit. Chat replay availability depends on the VOD and what yt-dlp can retrieve.

Open `review.html` in a browser and keep it beside the `clips` subfolder so its video players can find the MP4s. `result.txt` records the finished clip count for NightShift.

Only clip content you have permission to use, such as your own videos or VODs covered by a streamer's official clipping program.

## Offline self-test

This uses FFmpeg and Python to generate a test pattern, sine audio, and a fake transcript, then verifies two playable vertical clips and the review page.

```powershell
python .\tools\clipper\clipper.py --self-test
```

Add `--ffmpeg "C:\path\to\ffmpeg.exe"` if needed and `--out ".\private\clipper-test"` to keep the test files.
