# NightShift

NightShift runs PowerShell scripts and Windows programs in order, usually long GPU jobs such as overnight video renders. It pauses the queue when a configured game starts and resumes after the game closes. It can also limit jobs to set hours, rest the GPU, alert you when jobs finish, warn about other programs holding GPU memory, check each job's output, and track progress from a job's log.

## Build and open

Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) on Windows. Open the project folder in VS Code with C# Dev Kit, or run these commands in PowerShell from the project folder.

```powershell
.\build.ps1
.\bin\Release\NightShift.exe
```

The build copies the examples next to the executable. NightShift reads existing `nightshift.json` files beside the executable, with `%APPDATA%\NightShift` as the fallback. Use **Open folder** in the sidebar to locate the active settings and logs. **Settings** opens the queue preferences, and **Save settings** applies your changes.

## Try the demo

1. Select **Add job** and choose **PowerShell script (.ps1)**. Give the job a name and select `examples\demo-job.ps1` beside the executable.
2. Set the arguments to `-Name first-demo -Steps 10 -Seconds 3` and the progress pattern to `Step (\d+)/(\d+)`.
3. Select **Start**, then **Pause** after the first few steps. Select **Resume** to restart the script. It skips steps recorded under `%TEMP%\nightshift-demo\first-demo`. Use a new demo name to start from step one again.

Pausing a job stops its process and restarts it on resume. Each script or program is responsible for saving any progress it needs to pick up later. Settings can also enable one retry, keep the PC awake while the queue is active, and specify programs to stop before jobs start.

## Features

### Pause after a job
Right-click a job and choose **Pause the queue after this one** (also a checkbox in the job window). When that job ends, whether it finished, failed or was skipped, the queue pauses and the job shows `(then pause)` until then. The mark is used once: **Resume** carries on normally.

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
| `WarnGpuUsers`, `GpuUserMinMB` | on, `1000` | List other programs holding this much GPU memory before each job |
| `CloseGpuUsers` | empty | Close GPU users matching these wildcards before each job |
| `GpuIdleWarnMinutes`, `GpuIdlePercent` | `10`, `5` | Warn when a running job leaves the GPU under this % this long |
| `StartWithWindows`, `ResumeOnStartup` | off, off | Open at sign-in; start the queue a minute later |
| `Templates` | empty | Job templates for **From template** |
| Per job: `PauseAfter` | off | Pause the queue when this job ends |
| Per job: `CheckCommand`, `CheckPassPattern` | empty | Output check after success, and the regex its output must match |

## Example queue

`examples\video-queue.json` shows a video project set up with all the features: a music job and a render job per video, a check script with a `RESULT: OK` pass pattern, and a "Short video" template. Its paths (`C:\VideoProject\...`) are placeholders: change them to your own scripts.

To load an example, use **Open folder** to locate `nightshift.json`, then close NightShift. Back up your current settings and copy the example into that folder as `nightshift.json`. Reopen NightShift and review the paths and settings before starting the queue.

Keep your own, personal queue files in `private\` in the project folder: git ignores that folder.

## Run the engine checks

Run this command in PowerShell from the project folder. It uses the demo script and renamed copies of `ping.exe`, needs no GPU work, and changes nothing outside a temporary folder. It checks:
- settings load and save correctly, including the example file;
- manual pause and resume, automatic game pause and resume, the one-time retry and skipping finished jobs;
- every feature above. For alerts it shows a test Windows pop-up and prints the Discord and ntfy messages without sending them. For start with Windows it adds and removes a separate test entry.

```powershell
dotnet run --project .\tests\EngineTest.csproj -- .\examples\demo-job.ps1
```
