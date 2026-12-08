# NightShift

**NightShift watches Twitch, Kick and YouTube streams live and turns the best moments into ready-to-post vertical clips for YouTube Shorts, TikTok and Reels, all on your own PC.**

Point it at up to three channels in one job and leave it running. NightShift:
- keeps a rolling 10-minute buffer of each stream and reads its chat (anonymously; it never posts);
- clips a moment when chat suddenly speeds up and fills with hype, when the streamer yells, or when a mod (or three viewers) types `!clip`;
- uses local AI (Whisper for captions, Ollama for judgement) to drop spam, trim to clean sentence boundaries and write a title, hook, description and hashtags;
- renders a clip with burned-in captions: a 1080×1920 vertical clip, either a split view with the streamer's facecam on top (found automatically) or the full stream fitted to vertical, or a 1920×1080 horizontal clip for regular YouTube and Twitch highlights;
- punches in on the streamer when they yell and pans the gameplay to follow the action;
- can also make a copy of each clip with captions and post text in another language, such as Spanish or Portuguese;
- writes a credit line with the streamer's link next to every clip, and can copy the best ones (by score) into a `to-upload` folder ready to drag into YouTube Studio or TikTok.

**Top clips** does the same for clips viewers already made: it takes a Twitch or Kick channel's most-viewed clips of the day or week and re-makes them as captioned vertical clips.

NightShift also has a general job queue for long GPU work such as overnight renders. It pauses for games, keeps to set hours, rests a hot GPU, checks each job's output and sends you a morning report. The queue is described [further down](#the-job-queue).

## Example: Bolt Knows

[**Bolt Knows**](https://www.youtube.com/@BoltKnows) ([@BoltKnows](https://www.youtube.com/@BoltKnows)) is a YouTube Shorts channel where Bolt, a little orange robot, explains things. Its Shorts are rendered overnight in NightShift's job queue: each video is one queued job, and the morning report shows which ones finished.

## Free and Pro

NightShift is open core. This repository is the free edition (MIT): the job queue, the Tonight dashboard, Clipper for YouTube videos and Twitch VODs, the Clips page, alerts, the morning report and everything else below.

**Try everything free for 14 days.** The NightShift Pro download (`NightShift-Portable-Pro-<version>.zip`) unlocks every feature from the first run, with no key, account or card. After 14 days the free edition keeps working as before, and the Pro features need a key.

**NightShift Pro** adds **Live watch** (live Twitch, Kick and YouTube clipping, with live chat beside each run), **Top clips** (viewers' most-viewed Twitch and Kick clips, re-made vertical) and **auto-post** (Reels, YouTube Shorts and TikTok drafts). After the trial it is $19.99 a year; enter the Gumroad license key under **Settings → NightShift Pro**. One key works on up to three PCs, and a checked key keeps working offline for 14 days. Sections marked Pro are part of the trial.

## Download

The portable zips are `NightShift-Portable-Free-<version>.zip` and `NightShift-Portable-Pro-<version>.zip`.

NightShift isn't code-signed yet, so Windows may show "Windows protected your PC". Click More info, then Run anyway. This shows once per version.

![Windows showing More info and Run anyway](docs/run-anyway.png)

## Live clipping: quick start

*Live watch is part of NightShift Pro, free for your first 14 days.*

1. Set up Clipper's Python environment and FFmpeg ([Clipper setup](tools/clipper/README.md#windows-setup)), install Streamlink with the command below, and run [Ollama](https://ollama.com) with a chat model such as `gemma4:12b`.

   ```powershell
   .\tools\clipper\.venv\Scripts\python.exe -m pip install -r .\tools\clipper\requirements.txt
   ```
2. Open **Clips → Live watch** (or **From template → Live watch**) and fill in the form:

   | Field | Example | What it does |
   |---|---|---|
   | Channel | `kaicenat, kick.com/xqc` | 1–3 Twitch names, or Twitch, Kick or YouTube Live links, mixed in one job |
   | Seconds before / after | `25` / `15` | Video kept around each moment (up to 540 s in total). Short windows make 20–40 second clips |
   | Min clip seconds | `20` | Shortest clip to keep. Use 61 or more (with a longer window, such as 60 before and 30 after) for TikTok's over-a-minute rewards; it can't be more than before + after |
   | Stage clips scoring | `3.5` | Copy clips at or above this score, with their post text, into `to-upload` beside `nightshift.json`. Leave blank to turn off |
   | Sensitivity | `high` | How big a chat spike has to be (low, normal or high) |
   | Max clips per hour | `6` | Hourly cap. A spike that beats every clip made in the last hour still gets through after the cap is full |
   | Watch for hours | `6` | How long to watch |
   | Use AI | `yes` | Let Ollama review, trim and title each moment |
   | Layout | `split` | `split` (facecam on top), `fit` (whole stream), `both`, or `horizontal` (1920×1080, 16:9) |
   | Facecam box | `0,40,20,20; 15,68,13,32` | Facecam position as left, top, width and height in % of the frame, one box per channel separated by `;`. Leave blank to find it automatically. NightShift remembers each channel's box and fills it in next time; **Check facecam** records a few seconds and shows the split layout before you add the job |
3. Start the queue. Clips show up on the **Clips** page as they render. Each one gets a score, the AI's reason, a `.txt` post with title, description, credit and hashtags, and a review page.

A live job ignores game pauses, run hours and GPU breaks; manual Pause and the thermal guard still apply. Restarting keeps the saved clips and the original deadline, with a fresh video buffer. Only clip channels that allow it or whose clipping program you're in, and always credit the streamer.

## The job queue

NightShift runs PowerShell scripts and Windows programs in order, usually long GPU jobs such as overnight video renders. It pauses the queue when a configured game starts and resumes after the game closes. It can also limit jobs to set hours, rest the GPU, alert you when jobs finish, warn about other programs holding GPU memory, check each job's output, and track progress from a job's log.

## Build and open

Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) on Windows. Open the project folder in VS Code with C# Dev Kit, or run these commands in PowerShell from the project folder.

```powershell
.\build.ps1
.\bin\Release\NightShift.exe
```

The build copies the examples next to the executable. NightShift reads existing `nightshift.json` files beside the executable, with `%APPDATA%\NightShift` as the fallback. Use **Open folder** in the sidebar to locate the active settings and logs. **Settings** opens the queue preferences, and **Save settings** applies your changes.

## Package NightShift Portable

On the packaging PC, install the .NET 10 SDK, PowerShell 7.4 or later, 64-bit
Python 3.13, and Visual Studio Build Tools with **Desktop development with C++**.
Open the x64 Developer PowerShell with PowerShell 7 and run this from the repo.

~~~powershell
.\package.ps1 -Version 1.0.0
~~~

The script needs internet access to fetch the Windows runtimes and pinned Python
packages. It builds PyAV 17.1.0 against the LGPL FFmpeg DLLs and tests an offline
copy of the result from a path with spaces and a stripped PATH. It writes the
folder and ZIP under dist. The audit checks the Git-configured email. Add
-OwnerEmail if there is another email to screen for.

Edit the placeholder in tools/portable/EULA.txt before packaging for sale.
For a separate package check, run tests/Test-Portable.ps1 against the extracted
folder.

## Try the demo

1. Select **Add job** and choose **PowerShell script (.ps1)**. Give the job a name and select `examples\demo-job.ps1` beside the executable.
2. Set the arguments to `-Name first-demo -Steps 10 -Seconds 3` and the progress pattern to `Step (\d+)/(\d+)`.
3. Select **Start**, then **Pause** after the first few steps. Select **Resume** to restart the script. It skips steps recorded under `%TEMP%\nightshift-demo\first-demo`. Use a new demo name to start from step one again.

Pausing a job stops its process and restarts it on resume. Each script or program is responsible for saving any progress it needs to pick up later. Settings can also enable one retry, keep the PC awake while the queue is active, and specify programs to stop before jobs start.

## Features

### Pause after a job
Right-click a job and choose **Pause the queue after this one** (also a checkbox in the job window). When that job ends, whether it finished, failed or was skipped, the queue pauses and the job shows `(then pause)` until then. The mark is used once: **Resume** carries on normally.

### Select, remove and undo
Shift+click or Ctrl+click jobs in the Queue to remove or reset several at once. A removal shows an **Undo** bar for 10 seconds; click it or press Ctrl+Z to put the jobs back where they were. Only the last removal can be undone.

### Run hours and GPU breaks
In **Settings > Run hours and GPU breaks**:
- **Only run during set hours**, e.g. `23:00` until `09:00` (24-hour times; a window that crosses midnight runs overnight). Outside the window a running job is paused, and the queue carries on by itself when the window opens again.
- **GPU break**: after *X* hours of jobs in a row, rest for *Y* minutes. The break happens between jobs, so a job is never cut off part way. 0 hours means never. A pause or game break that already lasted as long as a rest counts as one.

### Thermal guard
In **Settings > Run hours and GPU breaks**, **Thermal guard** (off by default) pauses the queue while the GPU is too hot:
- When the GPU stays at or above **Pause at** (default 85 °C) for **Ignore short spikes** seconds (default 60), the running job is stopped and the queue shows `Cooling down`. The job restarts from the beginning afterwards, as after a game pause, so your script should skip work it has already saved.
- When the GPU is back down to **resume at** (default 70 °C), the queue carries on by itself. A cool-down counts as a GPU break.
- You get one "GPU too hot" alert and one "GPU cooled down" alert (under **something fails**), at most once every 30 minutes, so a GPU hovering near the limit doesn't flood you.
- Pressing **Pause** during a cool-down keeps the queue paused until you press **Resume**.
- It needs a graphics driver that reports temperature (the GPU panel shows `temperature n/a` if not). Without one the guard does nothing and says so once in the events tab. If the reading disappears during a cool-down, the queue resumes after 5 minutes rather than waiting forever.
- The morning report shows the peak GPU temperature and how many thermal pauses there were.

### Alerts
In **Settings > Alerts**, choose which events alert you: a job finishes (with its check result, if it has a check), something fails (a job, its check, or an idle GPU), and the queue finishes or pauses after a marked job. Alerts can go to:
- **Windows notifications**: a pop-up. Click it to bring NightShift to the front.
- **Discord**: paste a channel webhook URL (Server settings > Integrations > Webhooks). Treat it like a password: anyone with it can post to the channel. It is hidden in previews and logs.
- **When a good clip is made**: Live watch, Top clips or a clip job made a clip scoring at least the score you set (3.0 by default). Three or more within a minute arrive as one message. Discord also gets the clip's cover picture, never the video, and clicking the Windows pop-up opens the clip. It's on once Discord or ntfy is set up, and a clip is never announced twice, even after a restart or a re-cut.
- **ntfy**: type a topic name and install the ntfy app on your phone, subscribed to that topic. Anyone who knows the topic can read the alerts, so pick a long, hard-to-guess name. The server defaults to `https://ntfy.sh`; change it if you run your own.

Leave the Discord and ntfy boxes empty to turn them off. Nothing is hard-coded. **Test alerts** shows a test pop-up, then shows exactly what would be posted and asks before sending it.

### Morning report
In **Settings > Alerts**, **Morning report** (on by default) sends one summary of each night's run. The report includes:
- Jobs done / failed / skipped, total work time and paused time, average GPU load
- Per-job table with status, duration, retries, check result and notes (a run stopped by a pause shows as `Interrupted`)
- Pause reasons and durations
- GPU load samples (downsampled to ~50 rows)

The report is sent once per session, when the first of these happens:
1. **Fixed time**: the first **At** time (24-hour, e.g. `08:00`) after the session began, if at least one job ran
2. **Queue finished**: all jobs are done, failed or skipped, and their output checks have finished
3. **Run hours end**: the run-hours window closes with jobs left
4. **Manual pause**: you paused and nothing is left to run

A session starts when you press **Start** or when jobs start again after a report, so a NightShift left open sends one report each night. The short summary goes out as an alert (Windows pop-up, Discord, ntfy). The full HTML report is saved as `logs
eport-YYYY-MM-DD-HHmm.html`; click the pop-up or **Last report** in the status bar to open it. A report is not kept if NightShift closes before it is sent.

### Other programs using the GPU
Before each job, NightShift reads how much graphics memory each program holds, using the same Windows counters as Task Manager:
- **Warn about other GPU users** lists programs holding at least **Counts as a GPU user from (MB)** (default 1000) in the events tab. An example is a second copy of your render app left open in a browser tab.
- **Close these GPU users** closes the ones that also match a line in the list (a process name, program path or command-line wildcard, e.g. `*wgp.py*`). A program that matches a line but holds no GPU memory is left alone.
- NightShift never closes itself, its running job or its output checks.

### GPU panel
Above the progress bar: GPU load (the busiest engine, as in Task Manager), dedicated memory used and total, and temperature when the graphics driver reports it. It works on AMD, NVIDIA and Intel cards. If a job is running but the GPU stays under 5% for **Idle GPU warning (minutes)** (default 10; 0 = off), NightShift warns once in the events tab, the job's note and an alert. The job may be stuck, or still loading a model.

### Check the finished output
In the job window, set a **Check command**: any command line, run in the job's folder after the job succeeds, e.g. `"C:\VideoProject\.venv\Scripts\python.exe" check_video.py video1`. The check runs in the background while the next job starts. The job's note then says `check PASS` or `check FAIL: <last line of output>`, and the output is saved in `logs\<job> check.log`.
- With **Check passes if output has** empty, exit code 0 means PASS.
- With a regex there, e.g. `RESULT: OK`, the output must also match it. This suits check scripts that always exit 0 and print a verdict.
- A check that runs for more than 60 minutes counts as FAIL. The queue's "finished" alert waits for the last check.

### Start with Windows
**Settings > Starting with Windows**. **Start with Windows** adds NightShift to `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (no admin rights needed), so it opens minimized when you sign in. **Resume the queue at startup** starts the queue one minute later if jobs are left. Turning the switch off removes the entry.

### Job templates
**From template** adds a set of jobs after asking only for a few fields. Templates live in `nightshift.json` under `Templates`:

```json
"Templates": [
  {
    "Name": "Short video",
    "Fields": ["Number", "Title", "Music style"],
    "Jobs": [
      { "Name": "video{Number} music", "Type": "Command", "Run": "C:\\VideoProject\\.venv\\Scripts\\python.exe",
        "Arguments": "make-music.py video{Number} \"{Music style}\"", "WorkingFolder": "C:\\VideoProject" },
      { "Name": "video{Number} render", "Run": "C:\\VideoProject\\render.ps1",
        "Arguments": "-Name video{Number} -Title \"{Title}\"",
        "DoneIfExists": "C:\\VideoProject\\finished\\{Title:safe}.mp4" }
    ]
  }
]
```

`{Field}` becomes what you type. `{Field:safe}` becomes a file-name version of it (`Too Broke to Fly... So He Mailed Himself` becomes `Too_Broke_to_Fly_So_He_Mailed_Himself`). Any job setting can use them.

### Clipper

Clipper turns a YouTube video or Twitch VOD into 1080×1920 clips for Shorts, TikTok, and Reels. It scores audio peaks and chat replay when available, burns in timed captions, and normalizes the audio. Local Ollama can rank highlights, trim to sentence boundaries, and write titles.

1. Install Python 3.10 or later and FFmpeg. The easiest setup is Clipper's own environment in `tools\clipper\.venv` (see [Clipper setup](tools/clipper/README.md#windows-setup)): with **Settings → Clipper → Python path** left at `python`, NightShift finds and uses it automatically. Configure **FFmpeg path** if FFmpeg is outside `PATH`. For AI, run Ollama locally; if the configured model isn't installed, Clipper uses another installed chat model. Works on NVIDIA, AMD and Intel GPUs: video encoding uses NVENC, AMF or the CPU, and transcription uses CUDA on NVIDIA or the CPU otherwise.
2. Choose **From template → Clipper**. Paste the link, set the clip count and the shortest and longest lengths, and choose **Use AI**. Defaults are eight clips, 20–60 seconds each, with AI enabled. Start the queue when ready.
3. When the job finishes, right-click it and choose **Open clip review** or **Open Output Folder**. Each job gets a dated folder under `clips` beside `nightshift.json`. The review page shows each video, score, source range, and reason for selection. The morning report shows how many clips the job made.

Clipper resumes from its saved results after a pause or retry. Only clip content you have permission to use, such as your own videos or VODs covered by a streamer's official clipping program.

#### Clips page

Open **Clips** on the sidebar to browse runs, newest first. Each finished video has a preview thumbnail, length, score, selection reason and, for a live clip, what set it off. Use **Play**, **Folder** or **Copy** (the title) on any card. Search by title, streamer or hook, and filter by streamer, date (today, last 7 or 30 days) and minimum score. Sort by score, date or length. The page opens the way you left it, and the **Clear** link next to the filters resets them.

On each card:
- **Trim / re-layout** re-cuts a clip: move its start or end, switch between split and fit, fix the facecam box or change the hook banner. A two-POV clip can also swap which channel is on top and nudge the sync.
- **Edit captions** fixes words Whisper got wrong. The fix stays when you re-cut.
- **Cover** picks another frame for the clip's cover picture.

Shift+click, Ctrl+click or Shift+arrow keys select several clips. **Delete (N)** removes them, and **Combine (N)** joins them into one video. **New clip job** opens the Clipper template, **Live watch** and **Top clips** (Pro) open theirs, and **Open clips folder** opens the output directory. The page updates when you open it or when a Clipper job finishes. Use **Refresh** to pick up changes made outside NightShift.

**Settings → Make covers** (on by default) saves a 1080×1920 cover next to each new clip: its sharpest, most expressive frame with the hook written big across the top. Auto-post uses it as the YouTube Shorts thumbnail.

### Live watch (Pro)

See [Live clipping: quick start](#live-clipping-quick-start) for setup and every field. Twitch chat is read anonymously over TLS, Kick chat as a signed-out guest, and both are logged locally in each run's `chat.log`. Besides chat spikes, Live watch also clips when the streamer suddenly gets much louder than usual (yelling, screaming, a big laugh), and when someone types `!clip` in chat: one moderator or the streamer clips right away (even past the hourly limit), or three different viewers within 20 seconds. A `!clip` clip centres 15 seconds before the command, since people type it after the moment. Without Ollama, a chat spike gets a simple title and keeps its whole captured window. The defaults are 40 seconds before and 20 after a spike, clips of at least 30 seconds, and up to six clips per hour for six hours.

When the streamer yells, the clip punches in on them for a moment (**Settings → Zoom in when the streamer yells**). In the split, crop and both layouts, the gameplay part pans to follow the action instead of staying centred (**Settings → Follow the action**). Both are on by default.

**Clip hotkey** (Settings, `Ctrl+Alt+C` by default): while Live watch runs, press it anywhere, even inside a game, to clip the last moments whatever chat is doing. A hotkey clip is always made, even when the hourly limit is full or the AI would skip it. Two presses within 10 seconds make one clip. Click the box in Settings and press new keys to change it, or **Clear** to turn it off.

**Settings → Make two-POV clips** is off by default. With it on, a Live watch of two or three channels can also make one stacked vertical clip when they react to the same moment, such as a duo, a raid or the same match:
- **When:** both channels have a trigger within 20 seconds of each other, or a `!clip`, a moderator or the hotkey on one while the other spikes or gets loud.
- **Lining up:** each platform's stream delay is different, so NightShift lines the two streams up by matching their audio (a shared game or voice chat), not by when the video arrived. This happens once per trigger, only after both channels have recorded past it. If the audio doesn't clearly match, there's no stacked clip, and each channel's log says why.
- **Who goes on top:** the AI reads what both streamers said and puts the one who caused the moment on top. It can also decide it isn't the same moment and skip it. Without AI, the channel that triggered first goes on top.
- **The clip:** two 1080×960 halves, each with its facecam, follow-the-action and yell zoom-in, plus a name label. You hear the top streamer, switching to the other while they're clearly the one talking, and the captions follow whoever you hear. The post text credits both streamers.
- **Limits:** at most 3 stacked clips an hour, kept apart from each channel's own hourly limit. Each channel's own clips are still made as usual.
- **Where it goes:** the clip is saved beside the channel folders as `clips\<job>_live_pov` and shows a **2 POV** label on the Clips page. With **Keep live footage for edits** on, re-cut can move the start and end, swap the halves or nudge the sync by 0.1 seconds. Captions and zoom-ins move with the clip.
- **Translated copy:** with **Also make a copy in** set to a language, the stacked clip gets a translated copy too.

One-channel jobs are unchanged.

### Top clips (Pro)

Open **Clips → Top clips** (or **From template → Top clips**), type up to five Twitch names or Kick links, and pick today or this week. NightShift takes each channel's most-viewed clips that viewers made, writes an AI title, hook and post text, adds captions and makes them vertical (split with the streamer's facecam by default). Clips longer than 45 seconds are trimmed to the best part. Each post text credits the streamer (and on Kick, the viewer who clipped it). The score comes from views: about 3 for 100 views, 5 for 10,000. Clips already made are listed in `clips\top-clips-seen.json` and skipped next time. YouTube has no public clip list, so it isn't supported.

### Auto-post Reels (Pro)

Off by default. Turn on **Auto-post Reels** in Settings to post clips to Facebook and Instagram Reels beside the queue. It isn't a job and uses no GPU.

- Every 15 minutes NightShift looks in the `to-reels` folder beside `nightshift.json`. It posts only clips you put there yourself; Clipper and Live watch never write to it.
- It needs `metapost.json` (your Meta app and page details) in the same folder. Until that file exists, the events log says so once and nothing is posted.
- Setup, including how to get the Meta tokens, is in [Auto-post approved clips to Reels](tools/clipper/README.md#auto-post-approved-clips-to-reels). Both `to-reels` and `metapost.json` are git-ignored.

### YouTube Shorts and TikTok drafts (Pro)

Both are off by default and work like Reels: every 15 minutes, beside the queue, one clip at a time, best score first, never while a game runs, and only clips you copy in yourself.

- **Post to YouTube Shorts** uploads clips from `to-shorts` to your channel. The first line of the clip's `.txt` is the title, the rest is the description, and its hashtags become tags. A vertical clip under three minutes shows up as a Short. Uploads are public unless `youtube.json` says `"privacy": "unlisted"` or `"private"`. An interrupted upload resumes where it stopped.
- **Send to TikTok drafts** sends clips from `to-tiktok` to your TikTok inbox. TikTok drafts carry no caption: open TikTok, add one and post. TikTok holds up to 5 waiting drafts per day.
- Each needs your own developer app: a Google Cloud OAuth client in `youtube.json`, a TikTok app in `tiktok.json`. Press **Connect** in Settings and sign in on Google's or TikTok's own page in your browser. NightShift never sees your password and keeps only the refresh token, in that file beside `nightshift.json`.
- Google signs out apps left in "Testing" after 7 days. Publish your Google app (in its OAuth consent screen) to stay connected.
- Step-by-step app setup is in `docs/autopost-setup.md` in the Pro download. `to-shorts`, `to-tiktok`, `youtube.json` and `tiktok.json` are git-ignored and kept through updates.

### Storage
**Settings → Storage** shows what the clips folder holds. The footage kept so a clip can be trimmed or re-laid-out later (a video's `source.mp4`, a live clip's `moments`) is most of it. **Delete old re-cut footage** (off by default) moves that footage to the Recycle Bin once it's older than the days you set (14 by default, 3–90). It runs at startup and once a day. **Clean up now** shows what would go and asks first. Finished clips, covers and post text are never touched. Neither is a running job, a clip waiting in `to-upload`, `to-reels`, `to-shorts` or `to-tiktok`, or one half of a two-POV clip without the other. Once a clip's footage is gone, its **Trim / re-layout** stops working.

### Get help
**Settings → Get help → Make a help file** saves one zip on your Desktop to send to support. It holds the NightShift version and setup checks, your settings with every key, token and webhook hidden, and the newest logs. Sign-in files, your license key and clip videos are never included. **Email support** opens a new email for you to attach it to.

### Crash-safe settings

The queue and settings in `nightshift.json` survive a power cut or a PC crash:
- each save writes a temporary file, forces it onto the disk, then swaps it in;
- the copy it replaces is kept as `nightshift.json.prev`;
- if NightShift opens and finds `nightshift.json` broken (for example all zero bytes after a crash), it loads `nightshift.json.prev` instead and keeps the broken file as `nightshift.json.broken-<date>`.

## Settings reference (`nightshift.json`)

| Setting | Default | Meaning |
|---|---|---|
| `RunHoursOn`, `RunFrom`, `RunUntil` | off, `23:00`, `09:00` | Only run jobs inside this window |
| `RestAfterHours`, `RestMinutes` | `0` (off), `20` | GPU break between jobs after this many hours of jobs |
| `ThermalGuardOn`, `ThermalPauseC`, `ThermalResumeC`, `ThermalHotSeconds` | off, `85`, `70`, `60` | Pause while the GPU is at or above the pause temperature for this many seconds; resume at the lower one |
| `AlertPopup` | on | Windows notification for alerts |
| `AlertOnJobDone`, `AlertOnJobFailed`, `AlertOnQueueDone` | on | Which events alert you |
| `AlertMorningReport` | on | Send a morning report (alert + HTML file) once per session |
| `MorningReportAt` | empty (off) | Also send the report at this time (24-hour, e.g. `08:00`) |
| `DiscordWebhook` | empty (off) | Discord webhook URL |
| `NtfyTopic`, `NtfyServer` | empty (off), `https://ntfy.sh` | ntfy topic and server |
| `AlertOnClips`, `ClipAlertMinScore` | on once Discord or ntfy is set, `3.0` | Alert when a new clip scores at least this (2.0–5.0) |
| `WarnGpuUsers`, `GpuUserMinMB` | on, `1000` | List other programs holding this much GPU memory before each job |
| `CloseGpuUsers` | empty | Close GPU users matching these wildcards before each job |
| `GpuIdleWarnMinutes`, `GpuIdlePercent` | `10`, `5` | Warn when a running job leaves the GPU under this % this long |
| `StartWithWindows`, `ResumeOnStartup` | off, off | Open at sign-in; start the queue a minute later |
| `Templates` | empty | Job templates for **From template** |
| `PythonPath`, `OllamaModel` | `python`, `llama3.1` | Python executable and optional local AI model used by Clipper |
| `FfmpegPath` | empty | ffmpeg.exe to use; empty uses the bundled copy (portable package) or `PATH` |
| `CaptionStyle`, `CaptionPosition`, `CaptionKeywords` | `bold`, `auto`, empty | Caption look (`bold`, `yellow`, `boxed`, `clean`, `off`), where captions sit (`auto`, `top`, `middle`, `bottom`), and comma-separated words to colour |
| `TranslateTo` | `off` | Also make a copy of each new clip with its captions, hook, title and post text in Spanish, Portuguese, French, German, Italian, Dutch, Polish, Turkish or Indonesian, saved in `clips\<Language>` inside the run folder. Needs Use AI. A re-cut removes the old copy |
| `AutoPostReels` | off | Post clips from `to-reels` to Facebook and Instagram Reels (see [Auto-post Reels](#auto-post-reels-pro)) |
| `AutoPostShorts`, `AutoPostTikTok` | off, off | Upload clips from `to-shorts` to YouTube, and send clips from `to-tiktok` to TikTok drafts (see [YouTube Shorts and TikTok drafts](#youtube-shorts-and-tiktok-drafts-pro)) |
| `HookBanner` | on | A short AI-written hook across the top of each clip for its first 2.5 seconds |
| `KeepLiveFootage` | on | Pro: keep each live clip's raw footage so the Clips page can trim or re-layout it |
| `ZoomOnYells`, `FollowAction` | on, on | Pro: punch in on the streamer when they yell; pan the gameplay part of split, crop and both clips to the action |
| `FacecamBoxes` | empty | Pro: each live channel's facecam box, filled in automatically and used next time |
| `ClipHotkey` | `Ctrl+Alt+C` | Pro: the key that clips the last moments while Live watch runs (empty = off) |
| `TwoPov` | off | Pro: also make a stacked two-POV clip when channels in one Live watch react to the same moment |
| `MakeCovers` | on | A 1080×1920 cover picture beside each new clip, used as the Shorts thumbnail |
| `CleanFootage`, `CleanFootageDays` | off, `14` | Move re-cut footage older than this many days to the Recycle Bin |
| `ClipsFilter` | all clips, newest first | The Clips page's last search, filters and sort |
| Per job: `PauseAfter` | off | Pause the queue when this job ends |
| Per job: `CheckCommand`, `CheckPassPattern` | empty | Output check after success, and the regex its output must match |

## Example queue

`examples\video-queue.json` shows a video project set up with all the features: a music job and a render job per video, a check script with a `RESULT: OK` pass pattern, and a "Short video" template. Its paths (`C:\VideoProject\...`) are placeholders: change them to your own scripts.

To load an example, use **Open folder** to locate `nightshift.json`, then close NightShift. Back up your current settings and copy the example into that folder as `nightshift.json`. Reopen NightShift and review the paths and settings before starting the queue.

Keep your own, personal queue files in `private\` in the project folder: git ignores that folder.

## Run the engine checks

Run this command in PowerShell from the project folder. It uses the demo script and named test processes in a temporary folder and needs no network or GPU work. It checks:
- settings load and save correctly, including the example file;
- manual pause and resume, automatic game pause and resume, the one-time retry and skipping finished jobs;
- every feature above. For alerts it shows a test Windows pop-up and prints the Discord and ntfy messages without sending them. For start with Windows it adds and removes a separate test entry.

```powershell
dotnet run --project .\tests\EngineTest.csproj -- .\examples\demo-job.ps1
```

With the NightShift Pro checkout in `.\pro`, the same command builds and tests Pro too. Its Python tests cover Live watch's AI clip picks, YouTube and Kick Live links and chat, the `!clip`, loud-streamer and moderator checks, Top clips, zoom on yells, follow the action, two-POV audio alignment, translated copies and the Reels poster. They need no network and use the Clipper's own Python (set `NIGHTSHIFT_FFMPEG` to ffmpeg.exe if FFmpeg isn't on `PATH`, so the render tests run too):

```powershell
.\tools\clipper\.venv\Scripts\python.exe -m unittest discover -s .\pro\tests -p "test_*.py"
```
