// Config.cs - the settings and the job list, saved in nightshift.json.
using System;                               // basic .NET types
using System.Collections.Generic;           // List<T>
using System.IO;                            // files and folders
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NightShift
{
    /// One thing to run, e.g. one video render.
    public class Job
    {
        public string Name { get; set; } = "New job";            // shown in the list
        public string Type { get; set; } = JobType.PowerShell;   // "PowerShell" = run a .ps1 script, "Command" = run a program
        public string Run { get; set; } = "";                    // the script or program to run
        public string Arguments { get; set; } = "";              // extra words passed to it
        public string WorkingFolder { get; set; } = "";          // folder it runs in (empty = the script's own folder)
        public string LogFile { get; set; } = "";                // log file to show (empty = whatever the job prints)
        public string ProgressRegex { get; set; } = "";          // pattern with two numbers, e.g. Prompt (\d+)/(\d+)
        public string ProgressLabel { get; set; } = "";          // word shown before the numbers, e.g. "clip"
        public string DoneIfExists { get; set; } = "";           // if this file exists, the job counts as done and is skipped
        public int EstimateMinutes { get; set; }                 // rough length, for the finish-time guess (0 = unknown)
        public bool PauseAfter { get; set; }                     // pause the whole queue when this job ends (right-click menu)
        public string CheckCommand { get; set; } = "";           // command run after the job succeeds, to check its output (empty = no check)
        public string CheckPassPattern { get; set; } = "";       // the check passes only if its output matches this regex (empty = exit code 0 is enough)
        public string PreflightCommand { get; set; } = "";       // command run before the job starts (empty = no preflight)
        public string ClipReview { get; set; } = "";              // Clipper's local review page
        public bool KeepRunningDuringGames { get; set; }          // live jobs run through games, run hours and GPU breaks
        public string Status { get; set; } = JobStatus.Waiting;  // Waiting, Running, Paused, Done or Failed
        public int ElapsedSeconds { get; set; }                  // time spent running so far, over all tries
        public string Note { get; set; } = "";                   // the last thing that happened, e.g. "exit code 1"

        public int ProgressCurrent;               // e.g. 10 in "10/19" (not saved to the file)
        public int ProgressTotal;                 // e.g. 19 in "10/19" (not saved)
        public int Failures;                      // failed runs since NightShift opened (for the one retry)

        public Job Copy() { return (Job)MemberwiseClone(); }    // a copy, so the edit window can be cancelled

        public string LaunchArguments() => string.IsNullOrWhiteSpace(ClipReview)
            ? Environment.ExpandEnvironmentVariables(Arguments ?? "")
            : Arguments ?? "";                                  // keep URL escapes and literal paths intact
    }

    /// The two kinds of job.
    public static class JobType
    {
        public const string PowerShell = "PowerShell";           // a .ps1 script, run with the PowerShell setting
        public const string Command = "Command";                 // any program, e.g. python.exe
    }

    /// The five job states, kept as words so the JSON file stays readable.
    public static class JobStatus
    {
        public const string Waiting = "Waiting";                 // not started yet
        public const string Running = "Running";                 // running now
        public const string Paused = "Paused";                   // stopped part way; starts again later
        public const string Done = "Done";                       // finished fine
        public const string Failed = "Failed";                   // failed (after the retry, if retry is on)
        public static bool CanRun(string s) { return s == Waiting || s == Paused; }  // jobs the queue still has to do
    }

    /// Logo, text watermark and end card for one channel. Everything empty means branding is off.
    public sealed class ChannelBrand
    {
        public static readonly string[] Corners = { "top-left", "top-right", "bottom-left", "bottom-right" };
        public string Logo { get; set; } = "";
        public string Corner { get; set; } = "top-right";
        public int Size { get; set; } = 12;          // percent of the frame width, 5-25
        public int Opacity { get; set; } = 80;       // percent, 20-100
        public string Watermark { get; set; } = "";  // such as @myhandle
        public string EndCard { get; set; } = "";    // short line on the 1.5s card; empty leaves the card off

        public bool On => !string.IsNullOrWhiteSpace(Logo) || !string.IsNullOrWhiteSpace(Watermark) || !string.IsNullOrWhiteSpace(EndCard);

        public void Clamp()
        {
            Logo = (Logo ?? "").Trim();
            Watermark = (Watermark ?? "").Trim();
            EndCard = (EndCard ?? "").Trim();
            Corner = Array.IndexOf(Corners, Corner) >= 0 ? Corner : "top-right";
            Size = Math.Clamp(Size, 5, 25);
            Opacity = Math.Clamp(Opacity, 20, 100);
        }
    }

    /// Everything in nightshift.json.
    public class Config
    {
        public bool AutoPostReels { get; set; }
        public bool AutoPostShorts { get; set; }                     // Pro: post clips in to-shorts to YouTube
        public bool AutoPostTikTok { get; set; }                     // Pro: send clips in to-tiktok to TikTok as drafts
        static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        public string PowerShell { get; set; } = "powershell.exe";   // runs .ps1 jobs (pwsh.exe = PowerShell 7)
        public List<string> Games { get; set; } = new List<string> { "FortniteClient-Win64-Shipping" };  // pause while any of these runs
        public List<string> CloseBeforeJob { get; set; } = new List<string>();  // stop these before each job starts
        public int ResumeDelaySeconds { get; set; } = 30;            // wait this long after the last game closes
        public bool KeepAwake { get; set; } = true;                  // stop the PC sleeping while jobs run
        public bool RetryOnce { get; set; } = true;                  // run a failed job one more time
        public ThemeMode Theme { get; set; } = ThemeMode.System;     // System / Light / Dark

        // Run hours and GPU breaks
        public bool RunHoursOn { get; set; }                         // only run jobs between RunFrom and RunUntil
        public string RunFrom { get; set; } = "23:00";               // the run window opens at this time (24-hour clock)
        public string RunUntil { get; set; } = "09:00";              // and closes at this time (may be the next morning)
        public double RestAfterHours { get; set; }                   // after this many hours of jobs in a row, take a break (0 = never)
        public int RestMinutes { get; set; } = 20;                   // how long that break lasts

        // Alerts
        public bool AlertPopup { get; set; } = true;                 // show a Windows notification
        public string DiscordWebhook { get; set; } = "";             // a Discord webhook URL to post to (empty = off)
        public string NtfyTopic { get; set; } = "";                  // an ntfy topic to post to (empty = off)
        public string NtfyServer { get; set; } = "https://ntfy.sh";  // the ntfy server (change it if you host your own)
        public bool AlertOnJobDone { get; set; } = true;             // alert when a job finishes
        public bool AlertOnJobFailed { get; set; } = true;           // alert when a job fails, its check fails, or the GPU looks stuck
        public bool AlertOnQueueDone { get; set; } = true;           // alert when the whole queue is finished
        public bool AlertMorningReport { get; set; } = true;         // alert with a summary when the night run ends
        public string MorningReportAt { get; set; } = "";            // fixed time to send the report (e.g. "08:00", empty = off)
        public bool? AlertOnClips { get; set; }                      // a good new clip (null = on once Discord or ntfy is set)
        public double ClipAlertMinScore { get; set; } = 3.0;         // ...scoring at least this (2.0-5.0)
        [JsonIgnore] public bool ClipAlertsOn => AlertOnClips ?? (!string.IsNullOrWhiteSpace(DiscordWebhook) || !string.IsNullOrWhiteSpace(NtfyTopic));

        // The graphics card
        public bool WarnGpuUsers { get; set; } = true;               // before each job, list other programs holding GPU memory
        public int GpuUserMinMB { get; set; } = 1000;                // only programs holding at least this much count
        public List<string> CloseGpuUsers { get; set; } = new List<string>();  // close GPU users that match these (name, path or command-line wildcard)
        public int GpuIdleWarnMinutes { get; set; } = 10;            // warn if the GPU stays almost idle this long while a job runs (0 = off)
        public int GpuIdlePercent { get; set; } = 5;                 // "almost idle" means under this percent

        // Stall recovery and disk space
        public int StallKillMinutes { get; set; } = 0;               // if a job logs nothing for this long while GPU is idle, kill and retry it (0 = off)
        public double MinFreeGB { get; set; } = 0;                   // pause queue if job's working folder has less free space (0 = off)

        // Thermal guard
        public bool ThermalGuardOn { get; set; }                     // pause the queue while the GPU is too hot
        public int ThermalPauseC { get; set; } = 85;                 // pause at or above this temperature (°C)...
        public int ThermalResumeC { get; set; } = 70;                // ...and carry on once it is back down to this
        public int ThermalHotSeconds { get; set; } = 60;             // it must stay hot this long first, so short spikes are ignored

        // Graceful pause
        public bool GracefulPause { get; set; } = true;              // Pause() lets the current step finish before stopping
        public int GracefulPauseMaxMinutes { get; set; } = 30;       // max wait for progress advance before forcing stop (0 = wait forever)

        // Starting with Windows
        public bool StartWithWindows { get; set; }                   // open NightShift (minimized) when you sign in
        public bool ResumeOnStartup { get; set; }                    // and start the queue a minute later

        // FFmpeg
        public string FfmpegPath { get; set; } = "";                 // empty uses bundled FFmpeg or PATH
        public const string DefaultPython = "python";
        public const string DefaultOllamaModel = "llama3.1";
        public string PythonPath { get; set; } = DefaultPython;     // Python used by Clipper
        public string OllamaModel { get; set; } = DefaultOllamaModel;
        public bool OllamaNoticeShown { get; set; }
        public bool SetupDone { get; set; }
        public string ClipsPath { get; set; } = "";          // empty keeps the usual clips folder
        public bool CheckForUpdates { get; set; } = true;   // check for app updates
        public bool TrialThreeDayShown { get; set; }         // the "3 days left" reminder has been shown
        public bool TrialEndedShown { get; set; }            // the "trial ended" reminder has been shown

        // Clip captions (Clipper and Live watch)
        public static readonly string[] CaptionStyles = { "bold", "yellow", "boxed", "clean", "off" };
        public static readonly string[] CaptionPositions = { "auto", "top", "middle", "bottom" };
        public string CaptionStyle { get; set; } = "bold";          // the look of burned-in captions
        public string CaptionPosition { get; set; } = "auto";       // auto = each layout's own spot
        public string CaptionKeywords { get; set; } = "";           // comma-separated words coloured when said
        public bool HookBanner { get; set; } = true;                // large hook line at the start of each clip
        public static readonly string[] TranslateLanguages = { "off", "Spanish", "Portuguese", "French", "German", "Italian", "Dutch", "Polish", "Turkish", "Indonesian" };
        public string TranslateTo { get; set; } = "off";            // also make each clip with captions in this language (needs AI)
        public bool KeepLiveFootage { get; set; } = true;           // keep each live clip's raw moment so it can be re-cut
        public bool ZoomOnYells { get; set; } = true;               // live clips punch in when the streamer yells
        public bool FollowAction { get; set; } = true;              // the split layout's gameplay half pans to the action
        public bool TwoPov { get; set; }                            // a stacked clip when channels in one Live watch react together
        public string ClipHotkey { get; set; } = LiveHotkey.Default; // "Clip that" while Live watch runs ("" = off)
        public bool MakeCovers { get; set; } = true;                // cover-NN.jpg beside each clip, used as the upload thumbnail
        public ClipFilter ClipsFilter { get; set; } = new ClipFilter();   // the Clips page's last search, filters and sort
        public bool CleanFootage { get; set; }                      // move re-cut footage older than CleanFootageDays to the Recycle Bin
        public int CleanFootageDays { get; set; } = 14;             // 3-90
        public DateTime LastFootageClean { get; set; }              // the last automatic cleanup (once a day)
        public Dictionary<string, string> FacecamBoxes { get; set; } = new Dictionary<string, string>();  // live channel -> its facecam box, filled into Live watch next time
        public Dictionary<string, ChannelBrand> Branding { get; set; } = new Dictionary<string, ChannelBrand>();  // channel -> logo, watermark and end card (off until set)

        /// The branding saved for this channel, or null when that channel has none. The match ignores case.
        public ChannelBrand BrandFor(string channel)
        {
            if (string.IsNullOrWhiteSpace(channel) || Branding == null) return null;
            foreach (var pair in Branding)
                if (pair.Value != null && pair.Value.On &&
                    string.Equals(pair.Key, channel.Trim(), StringComparison.OrdinalIgnoreCase))
                    return pair.Value;
            return null;
        }

        public static string BundledFfmpeg => Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        public string FfmpegFor() => !string.IsNullOrWhiteSpace(FfmpegPath) ? ProgramPath(FfmpegPath)
            : File.Exists(BundledFfmpeg) ? BundledFfmpeg : "";

        public List<JobTemplate> Templates { get; set; } = new List<JobTemplate>();  // ready-made job sets for "Add from template"
        public List<Job> Jobs { get; set; } = new List<Job>();       // the queue, in order

        public string FilePath;                       // where this file lives (not saved inside it)
        [JsonIgnore] public string Folder { get { return Path.GetDirectoryName(FilePath); } }        // its folder
        [JsonIgnore] public string LogsFolder { get { return Path.Combine(Folder, "logs"); } }      // where job output is saved
        [JsonIgnore] public string ClipsFolder => !string.IsNullOrWhiteSpace(ClipsPath) ? ClipsPath
            : AppInfo.IsPackaged ? AppInfo.PackagedClipsFolder : Path.Combine(Folder ?? "", "clips");

        /// Picks where nightshift.json lives: next to the exe if possible, else in %APPDATA%\NightShift.
        /// A Store package always uses %LOCALAPPDATA%\NightShift, because the install folder is read-only.
        public static string FindPath()
        {
            if (AppInfo.IsPackaged)
                return Path.Combine(AppInfo.DataFolder, "nightshift.json");
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;                       // the exe's folder
            string local = Path.Combine(exeDir, "nightshift.json");                      // file next to the exe
            string roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NightShift", "nightshift.json");  // file in AppData
            if (File.Exists(local)) return local;                                        // use an existing one next to the exe
            if (File.Exists(roaming)) return roaming;                                    // or an existing one in AppData
            return CanWrite(exeDir) ? local : roaming;                                   // new file: next to the exe unless that folder is read-only
        }

        /// Returns the folder where nightshift.json lives (or will live).
        public static string FindPathFolder()
        {
            return Path.GetDirectoryName(FindPath());
        }

        static bool CanWrite(string dir)                                                 // can we create files in this folder?
        {
            try
            {
                string test = Path.Combine(dir, ".nightshift-write-test");               // a throwaway file name
                File.WriteAllText(test, "");                                             // try to create it
                File.Delete(test);                                                       // and remove it again
                return true;                                                             // it worked
            }
            catch { return false; }                                                      // no permission (e.g. Program Files)
        }

        /// Reads the file (or makes a fresh one). Throws if the file isn't valid JSON.
        public static Config Load(string path)
        {
            bool exists = File.Exists(path);
            string json = exists ? File.ReadAllText(path) : "";
            Config c;
            try
            {
                if (json.IndexOf('\0') >= 0) throw new JsonException("file is zero bytes (crash during save)");
                c = string.IsNullOrWhiteSpace(json)
                    ? new Config()
                    : JsonSerializer.Deserialize<Config>(json, JsonOptions) ?? new Config();
            }
            catch (JsonException) when (File.Exists(path + ".prev"))                    // broken by a crash: use the last good copy
            {
                File.Copy(path, path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true);
                c = JsonSerializer.Deserialize<Config>(File.ReadAllText(path + ".prev"), JsonOptions) ?? new Config();
            }
            if (c.Games == null) c.Games = new List<string>();                           // fill in lists the file left out
            if (c.CloseBeforeJob == null) c.CloseBeforeJob = new List<string>();
            if (c.Jobs == null) c.Jobs = new List<Job>();
            if (c.CloseGpuUsers == null) c.CloseGpuUsers = new List<string>();
            if (c.Templates == null) c.Templates = new List<JobTemplate>();
            if (string.IsNullOrWhiteSpace(c.PythonPath)) c.PythonPath = DefaultPython;
            if (string.IsNullOrWhiteSpace(c.OllamaModel)) c.OllamaModel = DefaultOllamaModel;
            c.Templates.RemoveAll(t => t == null);                                       // ignore empty templates
            foreach (var t in c.Templates)                                               // fill in a template's missing lists
            {
                if (t.Fields == null) t.Fields = new List<string>();
                if (t.Jobs == null) t.Jobs = new List<Job>();
                t.Jobs.RemoveAll(j => j == null);
            }
            if (!ThermalLimitsOk(c.ThermalPauseC, c.ThermalResumeC))                     // hand-edited nonsense: back to the safe defaults
            {
                c.ThermalPauseC = 85;
                c.ThermalResumeC = 70;
            }
            c.ThermalHotSeconds = Math.Max(0, Math.Min(3600, c.ThermalHotSeconds));       // 0 s to 1 h
            c.ClipsFilter ??= new ClipFilter();
            c.ClipsFilter.Clamp();
            c.CleanFootageDays = Math.Clamp(c.CleanFootageDays, 3, 90);
            c.ClipAlertMinScore = double.IsFinite(c.ClipAlertMinScore) ? Math.Clamp(c.ClipAlertMinScore, 2.0, 5.0) : 3.0;
            c.ClipHotkey = LiveHotkey.Normalize(c.ClipHotkey ?? "") ?? LiveHotkey.Default;   // hand-edited nonsense: the default
            c.Jobs.RemoveAll(j => j == null);                                            // ignore empty entries
            foreach (var j in c.Jobs)                                                    // tidy each job
            {
                if (j.Status == JobStatus.Running) j.Status = JobStatus.Paused;          // was running when NightShift closed: it resumes later
                if (j.Status != JobStatus.Waiting && j.Status != JobStatus.Paused && j.Status != JobStatus.Done && j.Status != JobStatus.Failed)
                    j.Status = JobStatus.Waiting;                                        // unknown status word: treat it as waiting
                if (j.Type != JobType.Command) j.Type = JobType.PowerShell;              // anything else means a PowerShell script
            }
            c.FilePath = Path.GetFullPath(path);                                         // remember where it lives
            if (!exists) c.Save();                                            // first run: write the defaults out
            return c;
        }

        /// Writes the file. Uses a temporary file first, so a crash never leaves half a file.
        public void Save()
        {
            Directory.CreateDirectory(Folder);                                           // make the folder if needed
            string json = JsonSerializer.Serialize(this, JsonOptions);
            string tmp = FilePath + ".tmp";                                              // temporary file next to it
            // Flush(true) forces the bytes onto the disk before the swap. Without it a power loss or
            // hard crash right after a save left nightshift.json as all zero bytes (2026-11-29).
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
            {
                w.Write(json + Environment.NewLine);                                     // write the temporary file
                w.Flush();
                fs.Flush(true);                                                          // and make sure it is really on disk
            }
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".prev");  // swap it in, keeping the last good copy
            else File.Move(tmp, FilePath);                                               // or just rename it if there was none
        }

        /// A path from the settings, made full: %VARS% filled in, relative paths taken from nightshift.json's folder.
        public string FullPath(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";                                 // nothing set
            try
            {
                p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));          // fill in %TEMP% etc. and drop quotes
                return Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(Folder, p));  // relative: next to nightshift.json
            }
            catch { return p; }                                                          // odd characters: use it as typed
        }

        /// Like FullPath, but a bare program name (python.exe) is left alone so Windows finds it on the PATH.
        public string ProgramPath(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";                                 // nothing set
            string expanded = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"')); // fill in %VARS%, drop quotes
            if (Path.IsPathRooted(expanded)) return expanded;                            // already a full path
            string local = FullPath(expanded);                                           // try next to nightshift.json
            return File.Exists(local) ? local : expanded;                                // found there, or let Windows search the PATH
        }

        public List<JobTemplate> TemplatesForPicker()
        {
            var templates = new List<JobTemplate>(Templates);                           // keep the built-in out of nightshift.json
#if PRO
            var builtIns = new JobTemplate[] { new ClipperTemplate(this), new LiveWatchTemplate(this), new TopClipsTemplate(this) };   // Live watch and Top clips are NightShift Pro features
#else
            var builtIns = new JobTemplate[] { new ClipperTemplate(this) };
#endif
            foreach (var builtIn in builtIns)
            {
                while (templates.Exists(t => string.Equals(t.Name, builtIn.Name, StringComparison.OrdinalIgnoreCase)))
                    builtIn.Name += " (built-in)";
                templates.Add(builtIn);
            }
            return templates;
        }

        public static string PythonPathProblem(string value, string folder)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;               // use the default command
            value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            if (value.Length == 0 || value.IndexOfAny(new[] { '"', '<', '>', '|', '*', '?', '\r', '\n', '\t', '\0' }) >= 0)
                return "Enter a Python executable path or a command such as python.";
            if (value.IndexOfAny(new[] { '\\', '/', ':' }) < 0)
                return System.Text.RegularExpressions.Regex.IsMatch(value, @"^[\w.-]+$") && value != "." && value != ".."
                    ? null : "Enter a Python command without arguments, or the path to python.exe.";
            if (!string.Equals(Path.GetExtension(value), ".exe", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(Path.IsPathRooted(value) ? value : Path.Combine(folder, value)))
                return "The Python executable path must point to an existing .exe file.";
            return null;
        }

        /// Reads "23:00" (or "7:30") as a time of day. Returns null if it isn't one.
        /// Sensible thermal guard limits: both 40-110 °C, and resuming below the pause point.
        public static bool ThermalLimitsOk(int pauseC, int resumeC)
        {
            return pauseC >= 40 && pauseC <= 110 && resumeC >= 40 && resumeC <= 110 && resumeC < pauseC;
        }

        public static TimeSpan? ParseClock(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;                               // nothing typed
            var parts = s.Trim().Split(':');                                             // "23:00" -> "23", "00"
            int h, m = 0;
            if (parts.Length < 1 || parts.Length > 2 || !int.TryParse(parts[0], out h)) return null;  // not hours (and minutes)
            if (parts.Length == 2 && !int.TryParse(parts[1], out m)) return null;        // minutes aren't a number
            if (h < 0 || h > 23 || m < 0 || m > 59) return null;                         // out of range
            return new TimeSpan(h, m, 0);
        }

        /// True if jobs may run at this moment (always true when run hours are off or not set properly).
        public bool InRunHours(DateTime now)
        {
            if (!RunHoursOn) return true;                                                // no limit set
            var from = ParseClock(RunFrom);                                              // window opens
            var until = ParseClock(RunUntil);                                            // window closes
            if (from == null || until == null || from == until) return true;             // unclear or zero-length window: don't block anything
            var t = now.TimeOfDay;                                                       // the time right now
            return from < until ? (t >= from && t < until)                               // same-day window, e.g. 09:00-17:00
                                : (t >= from || t < until);                              // overnight window, e.g. 23:00-09:00
        }

        /// When the run window next opens (now, if it is open already).
        public DateTime NextRunStart(DateTime now)
        {
            if (InRunHours(now)) return now;                                             // open now
            var from = ParseClock(RunFrom).Value;                                        // InRunHours only says no when both times are valid
            var start = now.Date + from;                                                 // today at the opening time
            return start > now ? start : start.AddDays(1);                               // or tomorrow, if today's has passed
        }
    }

    /// A ready-made set of jobs. "Add from template" asks for the Fields and puts them into {Field} placeholders.
    public class JobTemplate
    {
        public string Name { get; set; } = "Template";                       // shown in the template list
        public List<string> Fields { get; set; } = new List<string>();       // what to ask for, e.g. "Number", "Title"
        public List<Job> Jobs { get; set; } = new List<Job>();               // the jobs to add, with {Number}, {Title}, {Title:safe} in them

        /// Makes real jobs from the template. {Field} becomes the typed value; {Field:safe} becomes a file-safe version of it.
        public virtual List<Job> Make(IDictionary<string, string> values)
        {
            var made = new List<Job>();                                       // the new jobs
            foreach (var t in Jobs)                                           // each job in the template
            {
                var j = t.Copy();                                             // start from a copy
                j.Name = Fill(j.Name, values);                                // fill every text setting
                j.Run = Fill(j.Run, values);
                j.Arguments = Fill(j.Arguments, values);
                j.WorkingFolder = Fill(j.WorkingFolder, values);
                j.LogFile = Fill(j.LogFile, values);
                j.ProgressRegex = Fill(j.ProgressRegex, values);
                j.ProgressLabel = Fill(j.ProgressLabel, values);
                j.DoneIfExists = Fill(j.DoneIfExists, values);
                j.CheckCommand = Fill(j.CheckCommand, values);
                j.CheckPassPattern = Fill(j.CheckPassPattern, values);
                j.ClipReview = Fill(j.ClipReview, values);
                j.Status = JobStatus.Waiting;                                 // a fresh job
                j.ElapsedSeconds = 0;
                j.Note = "";
                j.Failures = 0;
                made.Add(j);
            }
            return made;
        }

        static string Fill(string text, IDictionary<string, string> values)  // put the values into one piece of text
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";                // nothing to fill
            foreach (var kv in values)                                        // each field
            {
                string v = kv.Value ?? "";                                    // what was typed
                text = text.Replace("{" + kv.Key + ":safe}", SafeName(v), StringComparison.OrdinalIgnoreCase);  // the file-safe version
                text = text.Replace("{" + kv.Key + "}", v, StringComparison.OrdinalIgnoreCase);                 // the plain version
            }
            return text;
        }

        /// "Too Broke to Fly... So He Mailed Himself" -> "Too_Broke_to_Fly_So_He_Mailed_Himself"
        public static string SafeName(string s)
        {
            string kept = System.Text.RegularExpressions.Regex.Replace(s ?? "", @"[^\w ]", "").Trim();  // keep letters, digits, _ and spaces
            return System.Text.RegularExpressions.Regex.Replace(kept, " +", "_");                      // spaces become underscores
        }
    }
}
