NightShift Portable

NightShift isn't code-signed yet, so Windows may show "Windows protected your PC".
Click More info, then Run anyway. This shows once per version.

1. Extract the entire NightShift-Portable folder to a folder you can write to.
   Pick its location before adding jobs, since saved jobs can contain
   absolute paths. Open NightShift.exe from the extracted folder.
2. On the Queue page, choose Add from template, then Clipper for a VOD or
   Live watch for a live stream. Add a link or channel and start the queue.
3. On first transcription, NightShift downloads a Whisper model into
   models\whisper. Keep a few GB free and stay online until it finishes.
   The job's output panel shows download progress. Later jobs reuse the model.
4. For optional AI titles and clip selection, install and start Ollama from
   https://ollama.com/ and run ollama pull gemma4:12b in PowerShell.
   You can set Use AI to no in the job template to use local scoring and titles.

Windows 11 or Windows 10 22H2 x64 with Media Foundation is required.
On a Windows N edition, install the Media Feature Pack from Optional Features.
.NET, Python, FFmpeg and Node.js are included.
Custom jobs still need any programs and project files referenced by those jobs.
Auto-posting to Reels is optional and requires your own Meta setup.

Keep the whole folder together. NightShift saves its settings, clips and logs
in the extracted folder. See LICENSES for third-party notices and FFmpeg source.
