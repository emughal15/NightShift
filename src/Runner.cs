// Runner.cs - the queue engine: starts jobs one by one, pauses for games and outside run hours, takes GPU breaks,
// retries once, checks finished output, sends alerts and keeps the PC awake.
// It has no window of its own: the main window calls Tick() once a second.
using System;                               // basic .NET types
using System.Collections.Generic;           // List<T>
using System.Diagnostics;                   // starting programs
using System.Drawing;                       // Color, ColorTranslator
using System.IO;                            // files
using System.Linq;                          // Count() and friends
using System.Text;                          // UTF-8
using System.Text.RegularExpressions;       // the progress pattern

namespace NightShift
{
    public enum QueueState { Idle, Running, Paused, WaitingForGame, WaitingForHours, Resting, CoolingDown }    // what the whole queue is doing

    public class Runner
    {
        readonly Config cfg;                                             // settings and jobs
        public QueueState State { get; private set; } = QueueState.Idle; // starts idle
        public Job Current { get; private set; }                         // the job running now (or null)
        public List<string> GamesSeen { get; private set; } = new List<string>();  // games that caused the last pause
        public DateTime RestUntil { get; private set; }                  // when the current GPU break ends
        public List<ProcInfo> LastGpuUsers { get; private set; } = new List<ProcInfo>();  // other GPU users found before the last job
        public TimeSpan RetryDelay = TimeSpan.FromSeconds(15);           // wait before a retry (lets the GPU settle)
        public TimeSpan GameCheckEvery = TimeSpan.FromSeconds(5);        // how often to look for games
        public double TimeScale = 1;                                     // 1 = real minutes; the tests make it tiny so a "20 minute" break takes a second
        public Func<long, List<ProcInfo>> GpuUsersFinder = Gpu.Users;    // finds programs holding GPU memory (the tests swap in their own)
        public event Action<string> Logged;                              // "something happened" messages for the window
        public event Action Changed;                                     // a job or the queue changed (save + redraw)
        public event Action<AlertKind, string, string> Alerted;          // something worth an alert: kind, title, message
        public event Action<string, string> MorningReportReady;      // morning report generated: short text, full HTML

        Process proc;                                                    // the running job's program
        ProcessGroup group;                                              // its process group (for pausing)
        LogTail tail;                                                    // follows its log for progress
        StreamWriter capture;                                            // saves what the job prints
        readonly object captureLock = new object();                      // output arrives on two threads: one at a time
        DateTime runStart;                                               // when this run started
        int baseElapsed;                                                 // seconds from earlier runs of the same job
        Regex progressRx;                                                // the job's progress pattern
        DateTime phaseStart;                                             // when the current "x/y" count started
        int phaseStartCount, phaseTotal = -1;                            // its first number and its total
        DateTime? reportedFinish;                                        // finish time from the job's own "Approx. N min left" line
        static readonly Regex ReportedLeft = new Regex(@"\bApprox\.? (\d{1,5}) min(?:utes)? left\b", RegexOptions.IgnoreCase);
        DateTime? cachedFinish;                                          // last computed finish estimate (stable between updates)
        DateTime lastProgressUpdate = DateTime.MinValue;                 // when progress last advanced (for stable ETA)
        List<double> stepIntervals = new List<double>();                 // recent step times (seconds per step)
        DateTime lastGameCheck = DateTime.MinValue;                      // last look for games
        DateTime gameClosedAt = DateTime.MinValue;                       // when the last game closed
        DateTime retryAt = DateTime.MinValue;                            // don't start anything before this
        DateTime launchAt;                                               // when the next job may start
        Job pending;                                                     // the job about to start
        double workedSeconds;                                            // seconds of jobs in a row since the last break
        bool finishedLiveJob;                                            // let the last live job finish its output check
        DateTime lastWorkTick = DateTime.MinValue;                       // the last second a job was running
        DateTime lowGpuSince = DateTime.MinValue;                        // when the GPU went (almost) idle during this job
        bool idleWarned;                                                 // already warned about it for this job
        DateTime lastLogActivity = DateTime.MinValue;                  // when the job's log last got new lines
        int startupFailures;                                           // quick exits on this job (<= 3 retries)
        bool launchedAfterPause;                                       // current job was launched after Pause/Resume
        bool pauseRequested;                                           // graceful pause: stop when progress advances
        DateTime pauseRequestTime = DateTime.MinValue;                 // when pause was requested (for max wait)
        readonly List<CheckRun> checks = new List<CheckRun>();           // output checks still running

        class CheckRun                                                   // one output check in progress
        {
            public Job Job;                                              // the job it checks
            public Process P;                                            // the check program
            public ProcessGroup Group;                                   // it and anything it starts
            public DateTime Started;                                     // when it started
            public readonly StringBuilder Output = new StringBuilder();  // everything it printed
            public StreamWriter Log;                                     // and a copy in logs\<job> check.log
        }

        /// Collected statistics for one night's session, sent as the morning report.
        public class SessionStats
        {
            public DateTime SessionStart;                                // when Start/Resume was pressed
            public DateTime? SessionEnd;                                 // when the report was sent (null = still running)
            public string MorningReportAt;                               // fixed time from config (empty = off)
            public readonly List<JobRecord> Jobs = new List<JobRecord>(); // each job's final outcome
            public readonly List<PauseRecord> Pauses = new List<PauseRecord>(); // each pause period with reason
            public readonly List<GpuSample> GpuSamples = new List<GpuSample>(); // GPU readings during jobs
            public int IdleGpuWarnings;                                  // count of GPU idle warnings
            public int StallRecoveries;                                  // count of stall kill retries
            public int DiskSpacePauses;                                  // count of disk space guard pauses
            public int ThermalPauses;                                    // count of thermal guard pauses
            public double? PeakTempC;                                    // hottest GPU reading while the queue was working
            public bool ReportSent;                                      // true after the morning report is sent

            public class JobRecord
            {
                public string Name;
                public string Status;                                    // Done, Failed, Waiting (skipped), etc.
                public DateTime StartTime;
                public DateTime EndTime;
                public int DurationSeconds;
                public int Retries;
                public string CheckResult;                               // PASS, FAIL: ..., or empty
                public string Note;                                      // the job's final note
            }

            public class PauseRecord
            {
                public string Reason;                                    // game, run hours, gpu break, thermal, manual, disk space
                public DateTime Start;
                public DateTime End;
                public int DurationSeconds;
            }

            public class GpuSample
            {
                public DateTime Time;
                public double Percent;
            }
        }

        public SessionStats Session { get; private set; }                // statistics for the current session
        public void ResetSession()                                       // start a fresh session (Start pressed, or work starts again after a report)
        {
            Session = new SessionStats { SessionStart = DateTime.Now, MorningReportAt = cfg.MorningReportAt };
            currentPause = null;                                          // a pause from the old session isn't this session's
        }
        void EnsureSession() { if (Session == null || Session.ReportSent) ResetSession(); }  // the last session already reported: begin a new one

        SessionStats.PauseRecord currentPause;                        // the pause currently in progress (null = not paused)

        void BeginPause(string reason)                                // start tracking a pause
        {
            if (Session != null && currentPause == null)
            {
                currentPause = new SessionStats.PauseRecord { Reason = reason, Start = DateTime.Now };
            }
        }

        void EndPause()                                               // end tracking the current pause
        {
            if (Session != null && currentPause != null)
            {
                currentPause.End = DateTime.Now;
                currentPause.DurationSeconds = (int)(currentPause.End - currentPause.Start).TotalSeconds;
                Session.Pauses.Add(currentPause);
                currentPause = null;
            }
        }

        public Runner(Config cfg) { this.cfg = cfg; }                    // the engine works on these settings
        public bool JobRunning { get { return proc != null; } }          // is a program running now?
        public int? JobProcessId { get { try { return proc != null ? proc.Id : (int?)null; } catch { return null; } } }  // its process id (for tests)
        public int ChecksRunning { get { return checks.Count; } }        // how many output checks are still going
        bool Active { get { return State != QueueState.Idle && State != QueueState.Paused; } }  // the queue is working or waiting to work

        /// Where a job's output is captured when it has no log file of its own.
        public string CapturePath(Job job) { return CapturePath(job, ""); }

        string CapturePath(Job job, string suffix)                       // the same, with " check" added for check output
        {
            string safe = new string((job.Name ?? "job").Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == ' ' ? c : '_').ToArray()).Trim();  // a file-safe name
            return Path.Combine(cfg.LogsFolder, (safe == "" ? "job" : safe) + suffix + ".log");
        }

        /// Where a job's check output is saved.
        public string CheckLogPath(Job job) { return CapturePath(job, " check"); }

        /// The log to show and read progress from: the job's own log file, or its captured output.
        public string LogPathFor(Job job)
        {
            string own = cfg.FullPath(job.LogFile);                       // the job's own log, if set
            return own != "" ? own : CapturePath(job);                    // otherwise what it printed
        }

        public void Start()                                               // the Start (and Resume) button
        {
            if (Active) return;                                           // already going
            finishedLiveJob = false;
            EnsureSession();                                              // new session (also after last night's report)
            EndPause();                                                   // end any pause from previous state
            State = QueueState.Running;                                   // go
            lastGameCheck = DateTime.MinValue;                            // look for games right away
            gameClosedAt = DateTime.MinValue;
            Log("Queue started.");
            Fire();
        }

        public void Resume() { Start(); }                                 // resuming is starting again: paused jobs run first

        public void Pause()                                               // the Pause button
        {
            if (!Active) return;                                          // nothing to pause (idempotent)
            if (proc != null && cfg.GracefulPause)                        // a job is running: request graceful stop
            {
                var job = Current;
                ReadProgress(DateTime.Now);                               // flush any pending log lines to get latest progress
                bool progressAlreadyAdvanced = job.ProgressTotal > 0 && job.ProgressCurrent > 0;  // at least one step finished
                if (!pauseRequested)                                      // first request: start the wait
                {
                    if (progressAlreadyAdvanced)                          // a step already finished: stop immediately
                    {
                        StopCurrent("paused by you (graceful: step complete)");
                        BeginPause("manual");
                        State = QueueState.Paused;
                        KeepAwake.Set(false);
                        Log("Queue paused.");
                        Fire();
                        return;
                    }
                    // No progress yet: stop immediately (nothing to wait for)
                    StopCurrent("paused by you (graceful: no progress yet)");
                    BeginPause("manual");
                    State = QueueState.Paused;
                    KeepAwake.Set(false);
                    Log("Queue paused.");
                    Fire();
                    return;
                }
                // If pause was already requested, keep waiting in Tick() - but also check if progress advanced now
                else
                {
                    if (progressAlreadyAdvanced)                          // step finished since we asked
                    {
                        StopCurrent("paused by you (graceful: step complete)");
                        BeginPause("manual");
                        State = QueueState.Paused;
                        KeepAwake.Set(false);
                        pauseRequested = false;
                        Log("Queue paused.");
                        Fire();
                    }
                }
                return;
            }
            // Immediate pause: no job running, or graceful pause off, or max wait exceeded (handled in Tick)
            StopCurrent("paused by you");                                 // stop the running job (it restarts on Resume)
            BeginPause("manual");
            State = QueueState.Paused;
            KeepAwake.Set(false);                                         // the PC may sleep again
            pauseRequested = false;                                       // clear flag
            Log("Queue paused.");
            Fire();
        }

        public void Shutdown()                                            // NightShift is closing
        {
            StopCurrent("NightShift was closed");                         // stop the job; it resumes next time
            foreach (var c in checks.ToList()) EndCheck(c, false, "NightShift was closed");  // stop unfinished checks
            State = QueueState.Idle;
            KeepAwake.Set(false);
        }

        /// Called once a second: watch the clock and games, watch the job, start the next one.
        public void Tick()
        {
            DateTime now = DateTime.Now;
            bool liveSchedule = Active && BypassesSchedule();
            CheckSchedule(now, liveSchedule);
            if (State == QueueState.Resting && now >= RestUntil)          // the GPU break is over
            {
                EndPause();
                State = QueueState.Running;
                Log("Break over: resuming.");
                Fire();
            }
            // Graceful pause: if a pause was requested and we're still running, check if progress advanced
            if (pauseRequested && proc != null && State == QueueState.Running)
            {
                var job = Current;
                bool progressAdvanced = job.ProgressTotal > 0 && job.ProgressCurrent > 0;  // any progress means a step finished
                bool maxWaitExceeded = cfg.GracefulPauseMaxMinutes > 0 &&
                    (now - pauseRequestTime).TotalMinutes >= cfg.GracefulPauseMaxMinutes;
                bool noProgressRegex = job.ProgressTotal <= 0;            // no way to detect step completion
                if (progressAdvanced || maxWaitExceeded || noProgressRegex)
                {
                    string reason = progressAdvanced ? "progress advanced" :
                                    maxWaitExceeded ? "max wait " + cfg.GracefulPauseMaxMinutes + " min exceeded" :
                                    "no progress pattern";
                    Log("Graceful pause: " + reason + ", stopping " + job.Name + ".");
                    StopCurrent("paused by you (graceful: " + reason + ")");
                    State = QueueState.Paused;
                    KeepAwake.Set(false);
                    pauseRequested = false;
                    Log("Queue paused.");
                    Fire();
                }
                // else: keep waiting, don't run WatchJob this tick to avoid double-processing
            }
            else
            {
                if (proc != null) WatchJob(now);                          // a job is running: follow it
            }
            // Stall recovery: if configured, check if job looks stuck (no log activity + GPU idle)
            if (proc != null && cfg.StallKillMinutes > 0 && lastLogActivity != DateTime.MinValue)
            {
                var job = Current;
                double idleMinutes = (now - lastLogActivity).TotalMinutes / TimeScale;  // scale for tests
                if (idleMinutes >= cfg.StallKillMinutes)
                {
                    // Also check GPU is idle (under threshold)
                    // We'll check this in WatchJob where we have GPU info, but we can also check here
                    // For now, just log and trigger stall recovery in WatchJob
                }
            }
            else
            {
                if (lastWorkTick != DateTime.MinValue && (now - lastWorkTick).TotalSeconds >= RestSeconds())
                    workedSeconds = 0;                                    // the GPU already had a long enough break (game, pause...)
                if (State == QueueState.Running && proc == null)
                {
                    if (liveSchedule && !BypassesSchedule()) CheckSchedule(now, false);  // a live job just ended
                    if (State == QueueState.Running) StartNext(now);
                }
            }
            WatchChecks(now);                                             // finished output checks
            KeepAwake.Set(cfg.KeepAwake && (Active || checks.Count > 0)); // awake while there's work or waiting for it
            CheckMorningReport(now);                                      // check if morning report should be sent
        }

        double RestSeconds() { return Math.Max(1, cfg.RestMinutes) * 60 * TimeScale; }  // how long a GPU break lasts, in seconds

        bool BypassesSchedule() =>
            (Current ?? pending ?? cfg.Jobs.Find(j => JobStatus.CanRun(j.Status)))?.KeepRunningDuringGames ?? finishedLiveJob;

        void CheckSchedule(DateTime now, bool bypass)
        {
            if (bypass)
            {
                lastGameCheck = DateTime.MinValue;
                if (State == QueueState.WaitingForHours || State == QueueState.WaitingForGame || State == QueueState.Resting)
                {
                    EndPause();
                    GamesSeen = new List<string>();
                    State = QueueState.Running;
                    Fire();
                }
                return;
            }
            if (Active) CheckHours(now);                                  // run hours first, then games
            if (State == QueueState.Running || State == QueueState.WaitingForGame) CheckGames(now);
        }

        void CheckHours(DateTime now)                                     // pause outside the run hours, resume inside them
        {
            bool open = cfg.InRunHours(now);
            if (!open && State != QueueState.WaitingForHours)             // the window just closed
            {
                StopCurrent("paused: outside run hours");                 // stop the job; it carries on when the window opens
                BeginPause("run hours");
                State = QueueState.WaitingForHours;
                Log("Outside run hours (" + cfg.RunFrom + "-" + cfg.RunUntil + "): waiting until " + cfg.NextRunStart(now).ToString("ddd HH:mm") + ".");
                Fire();
            }
            else if (open && State == QueueState.WaitingForHours)         // the window just opened
            {
                EndPause();
                State = QueueState.Running;
                lastGameCheck = DateTime.MinValue;                        // look for games right away
                Log("Run hours started: resuming.");
                Fire();
            }
        }

        void CheckGames(DateTime now)
        {
            if (now - lastGameCheck < GameCheckEvery) return;             // not time to look yet
            lastGameCheck = now;
            var games = Procs.RunningByName(cfg.Games);                   // which games are open?
            if (games.Count > 0)                                          // at least one
            {
                GamesSeen = games;
                gameClosedAt = DateTime.MinValue;                         // restart the "closed" countdown
                if (State == QueueState.Running)                          // we were working: step aside
                {
                    StopCurrent("paused for " + string.Join(", ", games));
                    BeginPause("game");
                    State = QueueState.WaitingForGame;
                    Log(string.Join(", ", games) + " is running: paused until it closes.");
                    Fire();
                }
            }
            else if (State == QueueState.WaitingForGame)                  // the games are all closed
            {
                if (gameClosedAt == DateTime.MinValue)                    // just now
                {
                    gameClosedAt = now;
                    Log("Game closed: resuming in " + cfg.ResumeDelaySeconds + " s.");
                    Fire();
                }
                if ((now - gameClosedAt).TotalSeconds >= cfg.ResumeDelaySeconds)  // waited long enough for the GPU to free up
                {
                    EndPause();
                    State = QueueState.Running;
                    GamesSeen = new List<string>();
                    Log("Resuming.");
                    Fire();
                }
            }
        }

        void StartNext(DateTime now)
        {
            if (now < retryAt) return;                                    // waiting a moment before a retry
            if (pending == null)                                          // pick the next job
            {
                Job next = null;
                foreach (var j in cfg.Jobs)                               // in list order
                {
                    if (!JobStatus.CanRun(j.Status)) continue;            // done or failed: skip
                    string done = cfg.FullPath(j.DoneIfExists);           // its "already done" file
                    if (done != "" && File.Exists(done))                  // that file exists: nothing to do
                    {
                        j.Status = JobStatus.Done;
                        j.Note = "skipped: " + Path.GetFileName(done) + " exists";
                        EnsureSession();
                        Session.Jobs.Add(new SessionStats.JobRecord { Name = j.Name, Status = "Skipped", StartTime = now, EndTime = now, Note = j.Note });  // for the morning report
                        Log(j.Name + " is already done (" + done + " exists).");
                        Fire();
                        if (PauseIfAsked(j)) return;                      // "pause after this one" counts for skipped jobs too
                        if (j.KeepRunningDuringGames)
                        {
                            finishedLiveJob = true;
                            return;                                      // recheck the schedule for the next job
                        }
                        continue;
                    }
#if PRO
                    if (ProLicense.NeedsPro(j) && !ProLicense.Allowed)    // Live watch or Top clips after the trial, without a key
                    {
                        const string needs = "Needs Pro: trial ended";
                        if (j.Status != JobStatus.Paused || j.Note != needs)
                        {
                            j.Status = JobStatus.Paused;
                            j.Note = needs;
                            Log(j.Name + " is paused. " + needs + ".");
                            Fire();
                        }
                        continue;
                    }
#endif
                    next = j;                                             // this one runs
                    break;
                }
                if (next == null)                                         // no jobs left
                {
                    if (checks.Count > 0) return;                         // wait for the last output checks first
                    int failed = cfg.Jobs.Count(j => j.Status == JobStatus.Failed);
                    State = QueueState.Idle;
                    EndPause();                                           // end any pause when queue finishes
                    string msg = failed == 0 ? "Queue finished." : "Queue finished (" + failed + " failed).";
                    Log(msg);
                    Alert(AlertKind.QueueDone, "Queue finished", msg);
                    Fire();
                    return;
                }
                if (!next.KeepRunningDuringGames && cfg.RestAfterHours > 0 && workedSeconds >= cfg.RestAfterHours * 3600 * TimeScale)
                {
                    workedSeconds = 0;
                    lastWorkTick = DateTime.MinValue;
                    RestUntil = now.AddSeconds(RestSeconds());
                    BeginPause("gpu break");
                    State = QueueState.Resting;
                    Log("GPU break: " + cfg.RestMinutes + " min after " + cfg.RestAfterHours + " h of jobs. Resuming at " + RestUntil.ToString("HH:mm") + ".");
                    Fire();
                    return;
                }
                pending = next;
                int closed = Procs.StopMatching(cfg.CloseBeforeJob, Log);   // close the programs that hog the GPU
                closed += CheckGpuUsers();                                  // warn about (or close) other programs holding GPU memory
                int settle = closed > 0 ? 3 : 0;                            // 3 s if we closed GPU users
                if (next.Status == JobStatus.Paused) settle = Math.Max(settle, 5);  // 5 s settle for a paused job (don't double-count)
                launchAt = now.AddSeconds(settle);
            }
            if (now < launchAt) return;                                   // still waiting those 3 s
            Job job = pending;
            pending = null;
            // Disk space guard: check free space before starting
            if (cfg.MinFreeGB > 0)
            {
                string workDir = WorkFolder(job);
                try
                {
                    DriveInfo drive = new DriveInfo(Path.GetPathRoot(workDir));
                    double freeGB = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    if (freeGB < cfg.MinFreeGB)
                    {
                        string msg = "not enough disk space: " + freeGB.ToString("0.0") + " GB free, need " + cfg.MinFreeGB + " GB";
                        job.Note = msg;
                        Log(job.Name + ": " + msg);
                        Alert(AlertKind.JobFailed, "Disk space low", job.Name + ": " + msg);
                        BeginPause("disk space");
                        if (Session != null) Session.DiskSpacePauses++;
                        State = QueueState.Paused;
                        KeepAwake.Set(false);
                        Fire();
                        return;  // don't launch, queue is paused
                    }
                }
                catch (Exception ex)
                {
                    Log("Could not check disk space for " + job.Name + ": " + ex.Message);
                }
            }
            // Preflight command: run before launch
            if (!string.IsNullOrWhiteSpace(job.PreflightCommand))
            {
                string preflightLog = CapturePath(job, " preflight");
                int exitCode = RunPreflight(job, preflightLog, now);
                if (exitCode != 0)
                {
                    string lastLine = LastLine(File.ReadAllText(preflightLog));
                    job.Note = "preflight failed: " + lastLine;
                    Log(job.Name + " preflight failed: " + lastLine);
                    Alert(AlertKind.JobFailed, "Preflight failed", job.Name + ": " + lastLine);
                    State = QueueState.Paused;
                    KeepAwake.Set(false);
                    Fire();
                    return;  // don't launch, queue is paused (preflight failure doesn't count against retry budget)
                }
                Log(job.Name + " preflight passed.");
            }
            launchedAfterPause = (job.Status == JobStatus.Paused);  // only true for pause/resume
            Launch(job, now);
        }

        /// Runs the job's preflight command in its working folder. Returns exit code (0 = success).
        /// Writes output to the given log path. Times out after 120 seconds.
        int RunPreflight(Job job, string logPath, DateTime now)
        {
            string cmd = Environment.ExpandEnvironmentVariables(job.PreflightCommand.Trim());
            string escaped = EscapeForCmd(cmd);
            var psi = new ProcessStartInfo("cmd.exe", "/d /s /c \"" + escaped + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = WorkFolder(job),
            };
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            AppInfo.PrepareChildProcess(psi);

            Directory.CreateDirectory(cfg.LogsFolder);
            using (var log = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true })
            {
                log.WriteLine("=== " + now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + cmd);
                var proc = new Process { StartInfo = psi };
                var output = new StringBuilder();
                DataReceivedEventHandler grab = (s, e) =>
                {
                    if (e.Data == null) return;
                    lock (output) { output.AppendLine(e.Data); try { log.WriteLine(e.Data); } catch { } }
                };
                proc.OutputDataReceived += grab;
                proc.ErrorDataReceived += grab;
                try
                {
                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    if (!proc.WaitForExit(120000))  // 120 second timeout
                    {
                        try { proc.Kill(); } catch { }
                        log.WriteLine("NightShift: TIMEOUT after 120 s");
                        return -1;
                    }
                    log.WriteLine("NightShift: exit code " + proc.ExitCode);
                    return proc.ExitCode;
                }
                catch (Exception ex)
                {
                    log.WriteLine("NightShift: could not start preflight: " + ex.Message);
                    return -1;
                }
            }
        }

        /// Before a job: lists other programs holding GPU memory, and closes those matching CloseGpuUsers.
        /// Never touches NightShift, its jobs or its checks. Returns how many it closed.
        int CheckGpuUsers()
        {
            if (!cfg.WarnGpuUsers && cfg.CloseGpuUsers.Count == 0) return 0;              // both off
            List<ProcInfo> users;
            try { users = GpuUsersFinder((long)Math.Max(0, cfg.GpuUserMinMB) * 1048576); }  // programs over the size limit
            catch (Exception ex) { Log("Could not read GPU memory per program: " + ex.Message); return 0; }
            var ours = new HashSet<int> { Environment.ProcessId };                         // NightShift itself
            if (group != null) foreach (int id in group.ProcessIds()) ours.Add(id);       // the job's processes (none yet, normally)
            foreach (var c in checks) foreach (int id in c.Group.ProcessIds()) ours.Add(id);  // running checks
            int closed = 0;
            var others = new List<ProcInfo>();
            foreach (var p in users)
            {
                if (ours.Contains(p.Id)) continue;                                         // ours: leave it alone
                string what = p.Name + " (process " + p.Id + ", " + Gpu.GB(p.GpuBytes) + " GB)";  // e.g. "python (process 1234, 11.8 GB)"
                if (Procs.Matches(p, cfg.CloseGpuUsers))                                   // on the close list
                {
                    if (Procs.Stop(p.Id)) { closed++; Log("Closed " + what + ": it was using the GPU."); }
                    else Log("Could not close " + what + ".");
                    continue;
                }
                others.Add(p);
                if (cfg.WarnGpuUsers)
                    Log("Warning: " + what + " is also using GPU memory" + (p.CommandLine != "" ? ": " + Short(p.CommandLine, 140) : "") + ".");
            }
            LastGpuUsers = others;
            return closed;
        }

        void Launch(Job job, DateTime now)
        {
            var psi = new ProcessStartInfo                                // how to start the program
            {
                UseShellExecute = false,                                  // start it directly
                CreateNoWindow = true,                                    // no black window
                RedirectStandardOutput = true,                            // catch what it prints
                RedirectStandardError = true,                             // and its errors
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            string run = cfg.ProgramPath(job.Run);                        // the script or program, with a full path
            string args = job.LaunchArguments();
            if (job.Type == JobType.Command)                              // a program
            {
                psi.FileName = run;
                psi.Arguments = args;
            }
            else                                                          // a PowerShell script
            {
                psi.FileName = cfg.ProgramPath(cfg.PowerShell);
                psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + run + "\" " + args;
            }
            psi.WorkingDirectory = WorkFolder(job);                       // where it runs
            if (!string.IsNullOrWhiteSpace(job.ClipReview)) psi.Environment["PYTHONIOENCODING"] = "utf-8";
            AppInfo.PrepareChildProcess(psi);

            Directory.CreateDirectory(cfg.LogsFolder);                    // make the logs folder
            capture = new StreamWriter(new FileStream(CapturePath(job), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };  // open the capture file
            WriteCapture("=== " + now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + psi.FileName + " " + psi.Arguments);  // say what started
            tail = new LogTail(LogPathFor(job), 0);                       // progress only counts lines from now on
            progressRx = MakeRegex(job);                                  // the job's progress pattern
            phaseTotal = -1;
            phaseStartCount = 0;
            phaseStart = DateTime.MinValue;
            cachedFinish = null;
            reportedFinish = null;
            lastProgressUpdate = DateTime.MinValue;
            stepIntervals.Clear();
            job.ProgressCurrent = job.ProgressTotal = 0;                  // no progress yet

            // Track job start for morning report
            EnsureSession();                                              // e.g. run hours reopened the next night after a report
            if (Session != null)
            {
                var earlier = Session.Jobs.Find(r => r.Name == job.Name && r.Status == JobStatus.Running);
                if (earlier != null)                                      // an earlier run of this job was stopped (pause, game, run hours)
                {
                    earlier.Status = "Interrupted";
                    earlier.EndTime = now;
                    earlier.DurationSeconds = (int)(now - earlier.StartTime).TotalSeconds;
                }
                var record = new SessionStats.JobRecord
                {
                    Name = job.Name,
                    Status = JobStatus.Running,
                    StartTime = now,
                    Retries = job.Failures,
                };
                Session.Jobs.Add(record);
            }

            proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (s, e) => WriteCapture(e.Data);    // save each printed line
            proc.ErrorDataReceived += (s, e) => WriteCapture(e.Data);     // and each error line
            try { proc.Start(); }                                         // start it
            catch (Exception ex)                                          // e.g. the file doesn't exist
            {
                WriteCapture("NightShift could not start it: " + ex.Message);
                proc.Dispose();
                proc = null;
                CloseCapture();
                tail = null;
                Finish(job, -1, "could not start: " + ex.Message);
                return;
            }
            group = new ProcessGroup();                                   // a group for it and its helpers
            if (!group.Add(proc)) Log("Note: could not group " + job.Name + "'s processes; pausing may leave helpers running.");
            proc.BeginOutputReadLine();                                   // start catching output
            proc.BeginErrorReadLine();
            Current = job;
            runStart = now;
            baseElapsed = job.ElapsedSeconds;                             // keep counting from earlier runs
            lowGpuSince = DateTime.MinValue;                              // a fresh start for the GPU idle warning
            idleWarned = false;
            job.Status = JobStatus.Running;
            job.Note = "";
            Log("Started " + job.Name + ".");
            Fire();
        }

        string WorkFolder(Job job)                                        // the folder a job (and its check) runs in
        {
            string wd = cfg.FullPath(job.WorkingFolder);                  // the job's own setting
            if (wd == "") { try { wd = Path.GetDirectoryName(cfg.ProgramPath(job.Run)); } catch { wd = ""; } }  // default: the script's folder
            if (string.IsNullOrEmpty(wd) || !Directory.Exists(wd)) wd = cfg.Folder;   // fallback: nightshift.json's folder
            return wd;
        }

        void WatchJob(DateTime now)
        {
            var job = Current;
            job.ElapsedSeconds = baseElapsed + (int)(now - runStart).TotalSeconds;  // update the time
            if (lastWorkTick != DateTime.MinValue) workedSeconds += Math.Min(5, (now - lastWorkTick).TotalSeconds);  // add to the "jobs in a row" time
            lastWorkTick = now;
            ReadProgress(now);                                            // new log lines -> progress
            // Stall recovery: if configured, check if job looks stuck (no log activity + GPU idle)
            if (cfg.StallKillMinutes > 0 && lastLogActivity != DateTime.MinValue)
            {
                double idleMinutes = (now - lastLogActivity).TotalMinutes / TimeScale;  // scale for tests
                if (idleMinutes >= cfg.StallKillMinutes)
                {
                    // Check GPU is also idle (under threshold) - we need the GPU percent
                    // We'll check this in ReportGpu where we have the GPU info, but we can also check here
                    // For now, trigger stall if log is quiet long enough; GPU check adds safety
                }
            }
            if (!proc.HasExited) return;                                  // still running
            int code = proc.ExitCode;                                     // 0 = it worked
            bool quickFail = launchedAfterPause && code != 0 && (now - runStart).TotalSeconds < 3;  // startup race only after pause/resume
            Cleanup();
            Finish(job, code, quickFail ? "could not start (exit code " + code + " in " + (int)(now - runStart).TotalSeconds + " s)" : null);
        }

        void Finish(Job job, int code, string why)                        // a run ended by itself
        {
            finishedLiveJob = job.KeepRunningDuringGames;
            if (code == 0)                                                // success
            {
                job.Status = JobStatus.Done;
                job.Failures = 0;
                startupFailures = 0;                                      // reset startup failures on success
                launchedAfterPause = false;                               // clear pause-resume flag
                job.Note = "finished " + DateTime.Now.ToString("ddd h:mm tt");
                Log(job.Name + " finished.");
                if (!string.IsNullOrWhiteSpace(job.CheckCommand)) StartCheck(job);   // check the output; its alert comes when the check ends
                else Alert(AlertKind.JobDone, "Job finished", job.Name + " finished after " + Clock(job.ElapsedSeconds) + ".");
            }
            else                                                          // it failed
            {
                bool startupFail = why != null && why.StartsWith("could not start");  // quick non-zero exit = startup race
                string reason = why ?? "exit code " + code;
                if (startupFail)                                          // startup race: own retry budget (max 3)
                {
                    startupFailures++;
                    if (startupFailures <= 3)
                    {
                        job.Status = JobStatus.Waiting;
                        job.Note = reason + ", retrying (startup " + startupFailures + "/3)";
                        retryAt = DateTime.Now + RetryDelay;
                        Log(job.Name + " " + reason + ": retrying in " + (int)RetryDelay.TotalSeconds + " s.");
                        Fire();
                        return;
                    }
                    // exceeded 3 startup retries: treat as real failure
                    job.Failures++;
                    startupFailures = 0;
                    launchedAfterPause = false;                           // clear flag after exhausting startup retries
                }
                else                                                      // real failure: existing retry-once
                {
                    startupFailures = 0;                                  // reset startup counter on real failure
                    launchedAfterPause = false;                           // clear flag on real failure
                    job.Failures++;
                    if (cfg.RetryOnce && job.Failures == 1)
                    {
                        job.Status = JobStatus.Waiting;
                        job.Note = reason + ", retrying";
                        retryAt = DateTime.Now + RetryDelay;
                        Log(job.Name + " failed (" + reason + "): retrying in " + (int)RetryDelay.TotalSeconds + " s.");
                        Fire();
                        return;
                    }
                }
                job.Status = JobStatus.Failed;                            // give up on it; the queue goes on
                job.Note = reason;
                Log(job.Name + " failed (" + reason + ").");
                Alert(AlertKind.JobFailed, "Job failed", job.Name + " failed: " + reason + ".");
            }
            // Record job completion for morning report
            if (Session != null)
            {
                var record = Session.Jobs.Find(j => j.Name == job.Name && j.Status == JobStatus.Running);
                if (record != null)
                {
                    record.Status = job.Status;
                    record.EndTime = DateTime.Now;
                    record.DurationSeconds = (int)(record.EndTime - record.StartTime).TotalSeconds;
                    record.Retries = job.Failures;
                    record.Note = job.Note ?? "";
                }
            }
            PauseIfAsked(job);                                            // "pause the queue after this one"
            Fire();
        }

        bool PauseIfAsked(Job job)                                        // the job ended: pause the queue if it was marked for that
        {
            if (!job.PauseAfter || !Active) return false;                 // not marked (or the queue is stopping anyway)
            job.PauseAfter = false;                                       // one time only: Resume carries on normally
            pending = null;
            State = QueueState.Paused;
            KeepAwake.Set(false);
            string msg = "Queue paused after " + job.Name + ", as you asked. Press Resume to carry on.";
            Log(msg);
            Alert(AlertKind.QueueDone, "Queue paused", msg);
            Fire();
            return true;
        }

        void StartCheck(Job job)                                          // run the job's check command in the background
        {
            string cmd = Environment.ExpandEnvironmentVariables(job.CheckCommand.Trim());   // %VARS% filled in
            var psi = new ProcessStartInfo("cmd.exe", "/d /s /c \"" + cmd + "\"")          // cmd runs any command line as typed
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = WorkFolder(job),                       // same folder as the job
            };
            psi.Environment["PYTHONIOENCODING"] = "utf-8";                // Python checks print UTF-8 (so names with accents survive)
            AppInfo.PrepareChildProcess(psi);
            var c = new CheckRun { Job = job, Started = DateTime.Now, P = new Process { StartInfo = psi }, Group = new ProcessGroup() };
            try
            {
                Directory.CreateDirectory(cfg.LogsFolder);
                c.Log = new StreamWriter(new FileStream(CheckLogPath(job), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };
                c.Log.WriteLine("=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + cmd);
                DataReceivedEventHandler grab = (s, e) =>                 // each printed line: keep it and save it
                {
                    if (e.Data == null) return;
                    lock (c.Output) { c.Output.AppendLine(e.Data); try { c.Log?.WriteLine(e.Data); } catch { } }
                };
                c.P.OutputDataReceived += grab;
                c.P.ErrorDataReceived += grab;
                c.P.Start();
                c.Group.Add(c.P);
                c.P.BeginOutputReadLine();
                c.P.BeginErrorReadLine();
                checks.Add(c);
                job.Note += ", checking...";
                Log("Checking " + job.Name + "'s output: " + Short(cmd, 140));
            }
            catch (Exception ex)                                          // the check couldn't even start
            {
                checks.Add(c);
                EndCheck(c, false, "check could not start: " + ex.Message);
            }
        }

        void WatchChecks(DateTime now)                                    // look at running checks once a second
        {
            foreach (var c in checks.ToList())
            {
                bool exited;
                try { exited = c.P.HasExited; } catch { exited = true; }  // it never started: treat it as ended
                if (exited)
                {
                    int code;
                    try { c.P.WaitForExit(); code = c.P.ExitCode; } catch { code = -1; }  // let the last output lines arrive
                    string output; lock (c.Output) output = c.Output.ToString();
                    bool pass = code == 0;                                // the exit code must say OK...
                    string pattern = (c.Job.CheckPassPattern ?? "").Trim();
                    if (pass && pattern != "")                            // ...and the output must match the pass pattern, if there is one
                    {
                        try { pass = Regex.IsMatch(output, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline); }
                        catch (ArgumentException) { pass = false; output += "\n(the pass pattern isn't a valid regex)"; }
                    }
                    EndCheck(c, pass, code != 0 ? "exit code " + code + ": " + LastLine(output) : LastLine(output));
                }
                else if ((now - c.Started).TotalMinutes > 60 * TimeScale)  // stuck for an hour: give up
                    EndCheck(c, false, "timed out after 60 min");
            }
        }

        void EndCheck(CheckRun c, bool pass, string detail)               // a check ended: write PASS/FAIL into the job's note and alert
        {
            checks.Remove(c);
            try { c.Group.KillAll(); } catch { }                          // stop anything it left running
            try { c.Group.Dispose(); } catch { }
            try { c.P.Dispose(); } catch { }
            try { c.Log?.WriteLine(pass ? "NightShift: PASS" : "NightShift: FAIL (" + detail + ")"); c.Log?.Dispose(); } catch { }
            var job = c.Job;
            string baseNote = (job.Note ?? "").Replace(", checking...", "");  // the note without "checking..."
            job.Note = baseNote + (pass ? ", check PASS" : ", check FAIL: " + Short(detail, 160));
            if (pass && !string.IsNullOrWhiteSpace(job.ClipReview))
            {
                #if PRO
                var result = Regex.Match(detail, job.KeepRunningDuringGames ? LiveWatchTemplate.ResultPattern : ClipperTemplate.ResultPattern);
#else
                var result = Regex.Match(detail, ClipperTemplate.ResultPattern);
#endif
                if (result.Success) job.Note += ", " + result.Groups[1].Value + " clips made";  // also shown in the morning report
            }
            // Record check result for morning report
            if (Session != null)
            {
                var record = Session.Jobs.Find(j => j.Name == job.Name && j.Status == JobStatus.Done);
                if (record != null)
                {
                    record.CheckResult = pass ? "PASS" : "FAIL: " + Short(detail, 160);
                    record.Note = job.Note ?? "";
                }
            }
            Log(job.Name + " check " + (pass ? "PASS" : "FAIL: " + detail) + ".");
            if (pass) Alert(AlertKind.JobDone, "Job finished", job.Name + " finished after " + Clock(job.ElapsedSeconds) + ". Check: PASS.");
            else Alert(AlertKind.JobFailed, "Check failed", job.Name + " finished, but its check failed: " + Short(detail, 300));
            Fire();
        }

        /// The main window reports the GPU load every few seconds; this warns if a running job leaves the GPU idle for too long.
        // Thermal guard: pause while the GPU is too hot, carry on once it has cooled
        DateTime hotSince = DateTime.MinValue;                           // when the GPU first read at or over the limit (MinValue = it isn't)
        DateTime noTempSince = DateTime.MinValue;                        // while cooling: when the temperature stopped being readable
        DateTime lastThermalAlert = DateTime.MinValue;                   // at most one "too hot" alert per 30 minutes
        bool thermalAlerted;                                             // this cool-down sent an alert, so its "cooled" alert goes too
        bool noTempLogged;                                               // said once that the driver gives no temperature
        public double? LastTempC { get; private set; }                   // the latest reading (for the window)

        /// The window passes each GPU temperature reading here (null = the driver doesn't report one).
        public void ReportTemp(double? tempC, DateTime now)
        {
            LastTempC = tempC;
            if (tempC.HasValue && Session != null && Active && (Session.PeakTempC == null || tempC.Value > Session.PeakTempC.Value))
                Session.PeakTempC = tempC.Value;                          // for the morning report
            bool on = cfg.ThermalGuardOn && Config.ThermalLimitsOk(cfg.ThermalPauseC, cfg.ThermalResumeC);

            if (State == QueueState.CoolingDown)                          // waiting for the GPU to cool
            {
                if (!on) { EndCoolDown("Thermal guard turned off: resuming."); return; }
                if (tempC == null)                                        // a missed reading: wait a while before giving up
                {
                    if (noTempSince == DateTime.MinValue) noTempSince = now;
                    if ((now - noTempSince).TotalSeconds >= 300 * TimeScale)
                        EndCoolDown("Thermal guard: the GPU temperature can't be read any more, resuming.");
                    return;
                }
                noTempSince = DateTime.MinValue;
                if (tempC.Value <= cfg.ThermalResumeC)
                    EndCoolDown("GPU cooled to " + tempC.Value.ToString("0") + " °C: resuming.");
                return;
            }

            if (!on) { hotSince = DateTime.MinValue; return; }
            if (tempC == null)                                            // nothing to go on
            {
                hotSince = DateTime.MinValue;
                if (!noTempLogged) { noTempLogged = true; Log("Thermal guard is on, but the graphics driver doesn't report a temperature, so it can't watch the GPU."); }
                return;
            }
            if (State != QueueState.Running || tempC.Value < cfg.ThermalPauseC) { hotSince = DateTime.MinValue; return; }  // only a working queue, only when hot
            if (hotSince == DateTime.MinValue) hotSince = now;            // just got hot: start timing
            if ((now - hotSince).TotalSeconds < cfg.ThermalHotSeconds * TimeScale) return;  // a short spike: ignore it

            // Hot for long enough: stop the job (it restarts after the cool-down, like a game pause)
            hotSince = DateTime.MinValue;
            noTempSince = DateTime.MinValue;
            string msg = "GPU at " + tempC.Value.ToString("0") + " °C for " + cfg.ThermalHotSeconds + " s: pausing until it cools to " + cfg.ThermalResumeC + " °C.";
            StopCurrent("paused: GPU too hot (" + tempC.Value.ToString("0") + " °C)");
            BeginPause("thermal");
            if (Session != null) Session.ThermalPauses++;
            State = QueueState.CoolingDown;
            Log(msg);
            thermalAlerted = lastThermalAlert == DateTime.MinValue || (now - lastThermalAlert).TotalMinutes >= 30;  // don't flood if it flaps
            if (thermalAlerted) { lastThermalAlert = now; Alert(AlertKind.JobFailed, "GPU too hot", msg); }
            Fire();
        }

        void EndCoolDown(string msg)                                      // back to work after a cool-down
        {
            hotSince = DateTime.MinValue;
            noTempSince = DateTime.MinValue;
            EndPause();
            State = QueueState.Running;
            lastGameCheck = DateTime.MinValue;                            // look for games right away
            Log(msg);
            if (thermalAlerted) Alert(AlertKind.JobFailed, "GPU cooled down", msg);
            thermalAlerted = false;
            Fire();
        }

        public void ReportGpu(double? percent, DateTime now)
        {
            if (proc == null || percent == null) { lowGpuSince = DateTime.MinValue; return; }  // nothing to watch

            // Record GPU sample for morning report
            if (Session != null)
            {
                Session.GpuSamples.Add(new SessionStats.GpuSample { Time = now, Percent = percent.Value });
            }
            var job = Current;
            if (percent.Value >= cfg.GpuIdlePercent)                          // GPU is working again
            {
                lowGpuSince = DateTime.MinValue;
                idleWarned = false;
                if (job != null && job.Note != null && job.Note.StartsWith("GPU idle")) job.Note = "";  // clear the stuck note
            }
            else
            {
                if (lowGpuSince == DateTime.MinValue) lowGpuSince = now;      // it just went quiet
                // log activity = liveness: if the log grew recently, the job is not stuck
                if (lastLogActivity != DateTime.MinValue && (now - lastLogActivity).TotalSeconds < 60 * TimeScale)
                {
                    lowGpuSince = now;                                        // reset the idle timer, don't warn
                }
                else
                {
                    // Idle GPU warning (original feature)
                    if (cfg.GpuIdleWarnMinutes > 0 && !idleWarned && (now - lowGpuSince).TotalSeconds >= cfg.GpuIdleWarnMinutes * 60 * TimeScale)
                    {
                        idleWarned = true;                                    // warn once per quiet spell
                        if (Session != null) Session.IdleGpuWarnings++;
                        string msg = job.Name + " is running, but the GPU has been under " + cfg.GpuIdlePercent + "% for " + cfg.GpuIdleWarnMinutes + " min. It may be stuck, or still loading.";
                        job.Note = "GPU idle " + cfg.GpuIdleWarnMinutes + "+ min: stuck or loading?";
                        Log("Warning: " + msg);
                        Alert(AlertKind.JobFailed, "GPU looks idle", msg);
                        Fire();
                    }
                    // Stall recovery: if configured, check if job looks stuck (no log activity + GPU idle)
                    if (cfg.StallKillMinutes > 0 && lastLogActivity != DateTime.MinValue)
                    {
                        double idleMinutes = (now - lastLogActivity).TotalMinutes / TimeScale;  // scale for tests
                        if (idleMinutes >= cfg.StallKillMinutes)
                        {
                            // GPU is already under threshold (we're in the else branch where percent < GpuIdlePercent)
                            // Kill the job and retry using startup-race retry budget
                            if (Session != null) Session.StallRecoveries++;
                            Log(job.Name + " looked stuck: no output for " + cfg.StallKillMinutes + " min, GPU under " + cfg.GpuIdlePercent + "%, retrying.");
                            job.Note = "looked stuck: no output for " + cfg.StallKillMinutes + " min, retrying";
                            // Use the existing Cleanup path, then Finish with a "could not start" reason to trigger startup retry
                            StopCurrent("stalled: no output for " + cfg.StallKillMinutes + " min, GPU idle");
                            // Set up for retry using startupFailures budget (max 3)
                            startupFailures = 0;  // reset so it gets full 3 retries
                            launchedAfterPause = true;  // treat as if launched after pause to use startup retry budget
                            retryAt = DateTime.Now + RetryDelay;
                            job.Status = JobStatus.Waiting;
                            Fire();
                            return;
                        }
                    }
                }
            }
        }

        void StopCurrent(string note)                                     // pause the running job (by you, a game, run hours, or closing)
        {
            pending = null;                                               // forget a job that was about to start
            if (proc == null) return;                                     // nothing running
            var job = Current;
            job.ElapsedSeconds = baseElapsed + (int)(DateTime.Now - runStart).TotalSeconds;
            Cleanup();                                                    // stop it and all its helpers
            job.Status = JobStatus.Paused;
            job.Note = note;
            Log("Stopped " + job.Name + " (" + note + "). It starts again when the queue resumes.");
        }

        void Cleanup()                                                    // stop the job's processes and close its files
        {
            try { if (group != null) group.KillAll(); } catch { }         // stop the job and anything it left behind
            DateTime killStart = DateTime.Now;                              // wait for the whole tree to actually exit
            while (group != null)
            {
                var ids = group.ProcessIds();
                if (ids.Count == 0) break;                                  // all gone
                if ((DateTime.Now - killStart).TotalSeconds > 3) break;     // 3 s cap (TerminateJobObject is near-instant)
                System.Threading.Thread.Sleep(100);                         // poll every 100 ms
            }
            if (group != null) { group.Dispose(); group = null; }
            if (proc != null) { proc.Dispose(); proc = null; }
            CloseCapture();
            tail = null;
            Current = null;
        }

        void ReadProgress(DateTime now)                                   // look for "x/y" in new log lines
        {
            if (tail == null) return;
            var lines = tail.ReadNew();
            if (lines.Count > 0) lastLogActivity = now;                   // log is growing: job is alive
            foreach (string line in lines)
            {
                var left = ReportedLeft.Match(line);
                if (left.Success) reportedFinish = now.AddMinutes(int.Parse(left.Groups[1].Value));
            }
            if (progressRx == null) return;                               // no pattern set
            var job = Current;
            foreach (string line in lines)
            {
                var m = progressRx.Match(line);
                int cur, total;
                if (!m.Success || m.Groups.Count < 3) continue;           // no match on this line
                if (!int.TryParse(m.Groups[1].Value, out cur) || !int.TryParse(m.Groups[2].Value, out total) || total <= 0) continue;
                if (total != phaseTotal || cur < job.ProgressCurrent)     // a new count started (e.g. pictures, then clips)
                {
                    phaseTotal = total;
                    phaseStart = now;
                    phaseStartCount = cur;
                    lastProgressUpdate = DateTime.MinValue;
                    stepIntervals.Clear();
                    cachedFinish = null;
                }
                if (cur > job.ProgressCurrent)                            // counter strictly advanced
                {
                    if (lastProgressUpdate != DateTime.MinValue)
                    {
                        double interval = (now - lastProgressUpdate).TotalSeconds / (cur - job.ProgressCurrent);
                        if (interval > 0)
                        {
                            stepIntervals.Add(interval);
                            if (stepIntervals.Count > 5) stepIntervals.RemoveAt(0);  // keep last 5 intervals
                        }
                    }
                    lastProgressUpdate = now;
                    cachedFinish = null;  // invalidate cache on new progress
                }
                // Ignore duplicate lines (cur == job.ProgressCurrent) and rollbacks (cur < job.ProgressCurrent, handled above)
                job.ProgressCurrent = cur;
                job.ProgressTotal = total;
            }
        }

        /// Best guess of when the running job finishes, or null if there's no way to tell.
        public DateTime? CurrentFinish()
        {
            var job = Current;
            if (job == null) return null;
            DateTime? byProgress = null, byEstimate = null;
            if (phaseTotal > 0 && job.ProgressCurrent > phaseStartCount && stepIntervals.Count > 0 && lastProgressUpdate != DateTime.MinValue)  // at least one step timed
            {
                double avgPerStep = stepIntervals.Average();  // use smoothed average
                byProgress = lastProgressUpdate.AddSeconds(avgPerStep * (job.ProgressTotal - job.ProgressCurrent));  // anchored to last progress timestamp
            }
            if (byProgress == null)                                       // not enough steps timed yet
            {
                if (reportedFinish != null) return reportedFinish;        // the job's own guess is fresher than a fixed length
                if (job.EstimateMinutes > 0)
                    byEstimate = runStart.AddSeconds(Math.Max(60, job.EstimateMinutes * 60));  // anchored to job start, not DateTime.Now
                else if (FinishedAlikeSeconds(job) is int typical)
                    byEstimate = runStart.AddSeconds(Math.Max(60, typical - baseElapsed));
            }
            if (byProgress != null)
            {
                cachedFinish = byProgress;
                return byProgress;
            }
            if (cachedFinish != null) return cachedFinish;  // return stable estimate (progress or fallback) between updates
            if (byEstimate != null)
            {
                cachedFinish = byEstimate;
                return byEstimate;
            }
            return null;  // Still estimating
        }

        /// Expected total length of a queued job in seconds, or 0 if there's no way to tell.
        public int EstimatedSeconds(Job job)
        {
            if (job.EstimateMinutes > 0) return job.EstimateMinutes * 60;
            if (FinishedAlikeSeconds(job) is int typical) return typical;
            if (Current != null && Alike(job, Current) && CurrentFinish() is DateTime end)
                return baseElapsed + (int)(end - runStart).TotalSeconds;  // same render as the running one
            return 0;
        }

        // The same script with the same progress pattern: one kind of render with different arguments.
        static bool Alike(Job a, Job b) => !string.IsNullOrWhiteSpace(a.ProgressRegex) && a.Run == b.Run && a.ProgressRegex == b.ProgressRegex;

        int? FinishedAlikeSeconds(Job job)                                // average of finished ones; under a minute means it had nothing to do
        {
            var times = cfg.Jobs.Where(j => j.Status == JobStatus.Done && j.ElapsedSeconds >= 60 && Alike(j, job)).Select(j => j.ElapsedSeconds).ToList();
            return times.Count > 0 ? (int)times.Average() : (int?)null;
        }

        Regex MakeRegex(Job job)
        {
            if (string.IsNullOrWhiteSpace(job.ProgressRegex)) return null;
            try { return new Regex(job.ProgressRegex, RegexOptions.IgnoreCase); }
            catch (ArgumentException) { Log(job.Name + ": the progress pattern isn't valid, so progress is off."); return null; }
        }

        void WriteCapture(string line)                                    // add one line to the capture file
        {
            if (line == null) return;                                     // end of output
            lock (captureLock)
            {
                if (capture == null) return;                              // already closed
                try { capture.WriteLine(line); } catch { }
            }
        }

        void CloseCapture()
        {
            lock (captureLock)
            {
                if (capture == null) return;
                try { capture.Dispose(); } catch { }
                capture = null;
            }
        }

        static string LastLine(string output)                             // the last line that says something (usually the verdict)
        {
            var lines = (output ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            return lines.Count == 0 ? "no output" : lines[lines.Count - 1];
        }

        static string Short(string s, int max) { s = s ?? ""; return s.Length <= max ? s : s.Substring(0, max - 3) + "..."; }  // cut long text
        static string Clock(int seconds) { var t = TimeSpan.FromSeconds(seconds); return (int)t.TotalHours + t.ToString(@"\:mm\:ss"); }  // 1:02:11

        /// Escapes a string for safe use inside cmd.exe /c "...".
        /// Handles ", ^, &, |, <, >, %, and ! characters.
        static string EscapeForCmd(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 16);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '^': sb.Append("^^"); break;
                    case '&': sb.Append("^&"); break;
                    case '|': sb.Append("^|"); break;
                    case '<': sb.Append("^<"); break;
                    case '>': sb.Append("^>"); break;
                    case '%': sb.Append("^%"); break;
                    case '!': sb.Append("^!"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        void Alert(AlertKind kind, string title, string msg)              // pass an alert to the window (it decides how to show and send it)
        {
            if (!Notifier.Wanted(cfg, kind)) return;                      // that kind is switched off
            var h = Alerted; if (h != null) h(kind, title, msg);
        }

        /// Sends the morning report if configured and not already sent.
        public void CheckMorningReport(DateTime now)
        {
            if (Session == null) return;
            if (Session.ReportSent) return;                               // already sent
            if (!cfg.AlertMorningReport) return;                          // disabled

            bool send = false;
            string trigger = "";
            // 1. Fixed time (MorningReportAt) - fire when the time arrives
            if (!string.IsNullOrWhiteSpace(cfg.MorningReportAt))
            {
                var at = Config.ParseClock(cfg.MorningReportAt);
                if (at.HasValue)
                {
                    var due = Session.SessionStart.Date + at.Value;       // the first report time after the session began
                    if (due <= Session.SessionStart) due = due.AddDays(1);
                    if (now >= due)                                       // that time has arrived
                    {
                        if (Session.Jobs.Count == 0) { ResetSession(); return; }  // nothing ran: no report, wait for the next one
                        send = true;
                        trigger = "fixed-time";
                    }
                }
            }
            // 2. Queue finished (all jobs done/failed/skipped)
            if (!send)
            {
                bool allDone = true;
                foreach (var j in cfg.Jobs)
                {
                    // Job is still active if it's Waiting, Paused, or Running
                    if (j.Status == JobStatus.Waiting || j.Status == JobStatus.Paused || j.Status == JobStatus.Running)
                    {
                        allDone = false;
                        break;
                    }
                }
                if (allDone && Session.Jobs.Count > 0 && checks.Count == 0)  // wait for output checks so their results are in the report
                {
                    send = true;
                    trigger = "queue-finished";
                }
            }
            // 3. Run hours ended (outside run hours and queue was active)
            if (!send && cfg.RunHoursOn && !cfg.InRunHours(now))
            {
                if (State == QueueState.WaitingForHours && Session.Jobs.Count > 0)
                {
                    send = true;
                    trigger = "run-hours";
                }
            }
            // 4. Manual pause (user pressed Pause and queue is idle)
            if (!send && State == QueueState.Paused && Session.Jobs.Count > 0 && checks.Count == 0)
            {
                // Check if there's nothing left to run
                bool anyLeft = false;
                foreach (var j in cfg.Jobs)
                    if (j.Status == JobStatus.Waiting || j.Status == JobStatus.Paused || j.Status == JobStatus.Running)
                    {
                        anyLeft = true;
                        break;
                    }
                if (!anyLeft)
                {
                    send = true;
                    trigger = "manual-pause";
                }
            }

            if (send) SendMorningReport(now, trigger);
        }

        void SendMorningReport(DateTime now, string trigger = "")
        {
            if (Session == null) return;
            Session.SessionEnd = now;
            Session.ReportSent = true;

            // Build short alert text
            int done = Session.Jobs.Count(j => j.Status == JobStatus.Done);
            int failed = Session.Jobs.Count(j => j.Status == JobStatus.Failed);
            int skipped = Session.Jobs.Count(j => j.Status == "Skipped");
            TimeSpan work = new TimeSpan(0, 0, Session.Jobs.Sum(j => j.DurationSeconds));
            TimeSpan paused = new TimeSpan(0, 0, Session.Pauses.Sum(p => p.DurationSeconds));
            double avgGpu = Session.GpuSamples.Count > 0 ? Session.GpuSamples.Average(g => g.Percent) : 0;

            string shortText = "NightShift: " + done + " done";
            if (failed > 0) shortText += ", " + failed + " failed";
            if (skipped > 0) shortText += ", " + skipped + " skipped";
            shortText += " in " + Clock((int)work.TotalSeconds) + " (paused " + Clock((int)paused.TotalSeconds) + ")";
            if (avgGpu > 0) shortText += ", avg GPU " + avgGpu.ToString("0") + "%";
            if (Session.PeakTempC.HasValue) shortText += ", peak " + Session.PeakTempC.Value.ToString("0") + " °C";
            if (Session.ThermalPauses > 0) shortText += ", " + Session.ThermalPauses + " thermal pause(s)";

            // Build full HTML report
            var p = DesktopStyle.Current;
            string bg = ColorTranslator.ToHtml(p.Surface);
            string text = ColorTranslator.ToHtml(p.Ink);
            string muted = ColorTranslator.ToHtml(p.Muted);
            string accent = ColorTranslator.ToHtml(p.PrimaryFill);
            string runningC = ColorTranslator.ToHtml(p.StatusRunning);
            string doneC = ColorTranslator.ToHtml(p.StatusDone);
            string failedC = ColorTranslator.ToHtml(p.StatusFailed);
            string pausedC = ColorTranslator.ToHtml(p.StatusPaused);
            string line = ColorTranslator.ToHtml(p.Line);

            var sb = new System.Text.StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta charset='utf-8'><title>NightShift Morning Report</title>");
            sb.Append("<style>");
            sb.Append("body{font-family:Segoe UI,Arial,sans-serif;background:" + bg + ";color:" + text + ";margin:0;padding:24px;line-height:1.5}");
            sb.Append("h1{font-size:22px;margin:0 0 8px}h2{font-size:16px;margin:24px 0 8px;border-bottom:1px solid " + line + ";padding-bottom:4px}");
            sb.Append(".meta{color:" + muted + ";font-size:13px;margin-bottom:16px}");
            sb.Append("table{border-collapse:collapse;width:100%;margin-top:8px;font-size:13px}");
            sb.Append("th,td{border:1px solid " + line + ";padding:6px 8px;text-align:left}");
            sb.Append("th{background:" + ColorTranslator.ToHtml(p.Rail) + ";font-weight:600}");
            sb.Append("tr:nth-child(even) td{background:" + ColorTranslator.ToHtml(p.Rail) + "}");
            sb.Append(".status-done{color:" + doneC + "}.status-failed{color:" + failedC + "}.status-running{color:" + runningC + "}.status-paused{color:" + pausedC + "}");
            sb.Append(".num{text-align:right;font-variant-numeric:tabular-nums}");
            sb.Append(".section{margin-bottom:16px}");
            sb.Append(".stat{display:inline-block;min-width:160px;margin-right:16px;margin-bottom:8px}");
            sb.Append(".stat-label{color:" + muted + ";font-size:12px}");
            sb.Append(".stat-value{font-size:18px;font-weight:600;color:" + accent + "}");
            sb.Append("</style></head><body>");

            // Header
            sb.Append("<h1>NightShift Morning Report</h1>");
            sb.Append("<div class='meta'>Session started: " + Session.SessionStart.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.Append(" &bull; Report sent: " + now.ToString("yyyy-MM-dd HH:mm:ss") + "</div>");
            if (!string.IsNullOrEmpty(trigger))
            {
                sb.Append("<div class='meta'>Trigger: " + System.Web.HttpUtility.HtmlEncode(trigger) + "</div>");
            }

            // Summary stats
            sb.Append("<div class='section'>");
            sb.Append("<div class='stat'><div class='stat-label'>Jobs done</div><div class='stat-value'>" + done + "</div></div>");
            sb.Append("<div class='stat'><div class='stat-label'>Jobs failed</div><div class='stat-value'>" + failed + "</div></div>");
            sb.Append("<div class='stat'><div class='stat-label'>Jobs skipped</div><div class='stat-value'>" + skipped + "</div></div>");
            sb.Append("<div class='stat'><div class='stat-label'>Total work time</div><div class='stat-value'>" + Clock((int)work.TotalSeconds) + "</div></div>");
            sb.Append("<div class='stat'><div class='stat-label'>Total paused</div><div class='stat-value'>" + Clock((int)paused.TotalSeconds) + "</div></div>");
            sb.Append("<div class='stat'><div class='stat-label'>Avg GPU load</div><div class='stat-value'>" + avgGpu.ToString("0") + "%</div></div>");
            sb.Append("<div class='stat'><div class='stat-label'>GPU idle warnings</div><div class='stat-value'>" + Session.IdleGpuWarnings + "</div></div>");
            sb.Append("<div class='stat'><div class='stat-label'>Stall recoveries</div><div class='stat-value'>" + Session.StallRecoveries + "</div></div>");
            sb.Append("<div class='stat'><div class='stat-label'>Disk space pauses</div><div class='stat-value'>" + Session.DiskSpacePauses + "</div></div>");
            sb.Append("<div class='stat'><div class='stat-label'>Peak GPU temperature</div><div class='stat-value'>" + (Session.PeakTempC.HasValue ? Session.PeakTempC.Value.ToString("0") + " °C" : "n/a") + "</div></div>");
            sb.Append("<div class='stat'><div class='stat-label'>Thermal pauses</div><div class='stat-value'>" + Session.ThermalPauses + "</div></div>");
            sb.Append("</div>");

            // Jobs table
            sb.Append("<h2>Jobs</h2>");
            sb.Append("<table><thead><tr><th>#</th><th>Name</th><th>Status</th><th>Duration</th><th>Retries</th><th>Check</th><th>Note</th></tr></thead><tbody>");
            for (int i = 0; i < Session.Jobs.Count; i++)
            {
                var j = Session.Jobs[i];
                string statusClass = j.Status == JobStatus.Done ? "status-done" :
                    j.Status == JobStatus.Failed ? "status-failed" :
                    j.Status == JobStatus.Running ? "status-running" : "status-paused";
                sb.Append("<tr>");
                sb.Append("<td class='num'>" + (i + 1) + "</td>");
                sb.Append("<td>" + System.Web.HttpUtility.HtmlEncode(j.Name) + "</td>");
                sb.Append("<td class='" + statusClass + "'>" + j.Status + "</td>");
                sb.Append("<td class='num'>" + Clock(j.DurationSeconds) + "</td>");
                sb.Append("<td class='num'>" + j.Retries + "</td>");
                sb.Append("<td>" + (string.IsNullOrEmpty(j.CheckResult) ? "—" : System.Web.HttpUtility.HtmlEncode(j.CheckResult)) + "</td>");
                sb.Append("<td>" + System.Web.HttpUtility.HtmlEncode(j.Note ?? "") + "</td>");
                sb.Append("</tr>");
            }
            sb.Append("</tbody></table>");

            // Pauses table
            if (Session.Pauses.Count > 0)
            {
                sb.Append("<h2>Pauses</h2>");
                sb.Append("<table><thead><tr><th>Reason</th><th>Start</th><th>End</th><th>Duration</th></tr></thead><tbody>");
                foreach (var p_ in Session.Pauses)
                {
                    sb.Append("<tr>");
                    sb.Append("<td>" + System.Web.HttpUtility.HtmlEncode(p_.Reason) + "</td>");
                    sb.Append("<td>" + p_.Start.ToString("HH:mm:ss") + "</td>");
                    sb.Append("<td>" + p_.End.ToString("HH:mm:ss") + "</td>");
                    sb.Append("<td class='num'>" + Clock(p_.DurationSeconds) + "</td>");
                    sb.Append("</tr>");
                }
                sb.Append("</tbody></table>");
            }

            // GPU samples (summarized)
            if (Session.GpuSamples.Count > 0)
            {
                sb.Append("<h2>GPU Load (samples)</h2>");
                sb.Append("<table><thead><tr><th>Time</th><th>Load %</th></tr></thead><tbody>");
                for (int i = 0; i < Session.GpuSamples.Count; i += Math.Max(1, Session.GpuSamples.Count / 50))
                {
                    var g = Session.GpuSamples[i];
                    sb.Append("<tr><td>" + g.Time.ToString("HH:mm:ss") + "</td><td class='num'>" + g.Percent.ToString("0") + "</td></tr>");
                }
                sb.Append("</tbody></table>");
            }

            sb.Append("</body></html>");

            string html = sb.ToString();

            var h = MorningReportReady;
            if (h != null) h(shortText, html);

            // Also send alerts (Discord/ntfy)
            Alert(AlertKind.MorningReport, "Morning report", shortText);
        }

        void Log(string msg) { var h = Logged; if (h != null) h(msg); }   // pass a message to the window
        void Fire() { var h = Changed; if (h != null) h(); }               // tell the window to save and redraw
    }
}
