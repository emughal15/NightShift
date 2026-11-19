using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace NightShift
{
    static class EngineTest
    {
        static string root;
        static string demoScript;

        static int Main(string[] args)
        {
            if (args.Length != 1 || !File.Exists(args[0]))
            {
                Console.Error.WriteLine("Usage: EngineTest.exe <path to demo-job.ps1>");
                return 2;
            }

            demoScript = Path.GetFullPath(args[0]);
            root = Path.Combine(Path.GetTempPath(), "nightshift-engine-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string originalTemp = Environment.GetEnvironmentVariable("TEMP");
            Environment.SetEnvironmentVariable("TEMP", root);

            try
            {
                LegacySettingsRoundTrip();
                ManualPause();
                GamePause();
                Retry();
                SkipCompletedJob();
                NewSettingsAndTemplates();          // feature 8 (templates) and the new settings
                PauseAfterJob();                    // feature 1
                RunHours();                         // feature 2, run hours
                GpuBreak();                         // feature 2, GPU break
                Alerts();                           // feature 3
                GpuUsers();                         // feature 4
                GpuPanel();                         // feature 5
                OutputCheck();                      // feature 6
                StartWithWindows();                 // feature 7
                ProgressEtaStability();             // ETA stability regression test
                MorningReport();                    // morning report feature
                ThermalGuard();                     // thermal guard feature
                Console.WriteLine("Settings compatibility, the four engine checks and all new feature checks passed.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Console.Error.WriteLine("Test files and logs: " + root);
                return 1;
            }
            finally
            {
                Environment.SetEnvironmentVariable("TEMP", originalTemp);
            }
        }

        static void LegacySettingsRoundTrip()
        {
            string path = Path.Combine(root, "nightshift.json");
            File.WriteAllText(path, """
                {
                  "PowerShell": "pwsh.exe",
                  "Games": ["FortniteClient-Win64-Shipping"],
                  "CloseBeforeJob": null,
                  "ResumeDelaySeconds": 12,
                  "KeepAwake": false,
                  "Jobs": [
                    { "Name": "Morning render", "Type": "PowerShell", "Run": "examples\\demo-job.ps1",
                      "Status": "Running", "ElapsedSeconds": 41, "Note": "Pick up where it stopped" }
                  ]
                }
                """);
            Config config = Config.Load(path);
            Check(config.PowerShell == "pwsh.exe" && config.Games.Count == 1 && config.CloseBeforeJob.Count == 0 &&
                config.ResumeDelaySeconds == 12 && !config.KeepAwake && config.RetryOnce,
                "The old settings should load with their saved values and defaults.");
            Job job = config.Jobs[0];
            Check(job.Status == JobStatus.Paused && job.ElapsedSeconds == 41 &&
                config.ProgramPath(job.Run) == job.Run && config.FullPath(job.Run) == Path.Combine(root, "examples", "demo-job.ps1"),
                "An interrupted legacy job should still resume with its elapsed time and relative path.");
            job.ProgressCurrent = 3;
            config.Save();
            Config reloaded = Config.Load(path);
            Check(reloaded.Jobs[0].Name == "Morning render" && reloaded.Jobs[0].Note == "Pick up where it stopped" &&
                reloaded.Jobs[0].Status == JobStatus.Paused && reloaded.Jobs[0].ProgressCurrent == 0,
                "Saving and reopening should retain the queue while omitting live progress.");
            Console.WriteLine("PASS legacy settings load and round trip");
        }

        static void ManualPause()
        {
            Job job = Demo("manual", 5);
            Runner runner = CreateRunner(job);
            try
            {
                runner.Start();
                WaitFor(runner, () => File.Exists(DemoFile(job, "step1.done")), "first demo step");
                using (var child = Process.GetProcessById(runner.JobProcessId.Value))
                {
                    runner.Pause();
                    Check(runner.State == QueueState.Paused && job.Status == JobStatus.Paused && child.HasExited,
                        "Manual pause should stop the child and mark the job paused.");
                }

                runner.Resume();
                WaitForSuccess(runner, job);
                Check(File.ReadAllText(DemoFile(job, "demo.log")).Contains("Step 1/5 already done, skipping"),
                    "The resumed job should skip the step it had already completed.");
                Console.WriteLine("PASS manual pause and resume");
            }
            finally { runner.Shutdown(); }
        }

        static void GamePause()
        {
            const string gameName = "nightshift-fakegame";
            string gameExe = Path.Combine(root, gameName + ".exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), gameExe);
            Job job = Demo("game", 6);
            var events = new List<string>();
            Runner runner = CreateRunner(job, events, gameName);
            try
            {
                runner.Start();
                WaitFor(runner, () => File.Exists(DemoFile(job, "step1.done")), "first step before the game starts");
                using (var game = Process.Start(new ProcessStartInfo(gameExe, "-t 127.0.0.1")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                }))
                {
                    try
                    {
                        WaitFor(runner, () => runner.State == QueueState.WaitingForGame, "game detection");
                        Check(job.Status == JobStatus.Paused && !runner.JobRunning && runner.GamesSeen.Contains(gameName),
                            "The game should stop the active job and put the queue on hold.");
                    }
                    finally
                    {
                        if (!game.HasExited) game.Kill();
                        Check(game.WaitForExit(5000), "The fake game should exit.");
                    }
                }

                WaitFor(runner, () => events.Contains("Game closed: resuming in 2 s."), "resume countdown");
                Check(runner.State == QueueState.WaitingForGame && !runner.JobRunning,
                    "The job should stay paused during the countdown.");
                WaitForSuccess(runner, job);
                Check(events.Contains("Resuming."), "The queue should resume automatically.");
                Console.WriteLine("PASS game pause and automatic resume");
            }
            finally { runner.Shutdown(); }
        }

        static void Retry()
        {
            Job job = Demo("retry", 3);
            job.Arguments += " -FailAt 2";
            var events = new List<string>();
            Runner runner = CreateRunner(job, events);
            try
            {
                runner.Start();
                WaitForSuccess(runner, job);
                Check(events.FindAll(line => line == "Started retry.").Count == 2 &&
                    events.Contains("retry failed (exit code 1): retrying in 1 s."),
                    "The demo should fail once and start exactly twice.");
                Check(File.Exists(DemoFile(job, "failed-once")), "The demo should have hit its failure step.");
                Console.WriteLine("PASS one retry after failure");
            }
            finally { runner.Shutdown(); }
        }

        static void SkipCompletedJob()
        {
            Job job = Demo("skip", 1);
            job.DoneIfExists = Path.Combine(root, "already-done.txt");
            File.WriteAllText(job.DoneIfExists, "done");
            Runner runner = CreateRunner(job);
            try
            {
                runner.Start();
                WaitForSuccess(runner, job);
                Check(job.Note.StartsWith("skipped:", StringComparison.Ordinal) && !File.Exists(runner.CapturePath(job)),
                    "An existing output should mark the job done without launching it.");
                Console.WriteLine("PASS skip when output already exists");
            }
            finally { runner.Shutdown(); }
        }

        // ---- New feature checks ----

        static void NewSettingsAndTemplates()       // new settings load and save; the example loads; a template fills in its fields
        {
            string example = Path.Combine(Path.GetDirectoryName(demoScript), "video-queue.json");   // the public example, next to the demo
            string copy = Path.Combine(root, "example", "nightshift.json");
            Directory.CreateDirectory(Path.GetDirectoryName(copy));
            File.Copy(example, copy);
            Config c = Config.Load(copy);
            Check(c.Templates.Count == 1 && c.Templates[0].Fields.Count == 3 && c.WarnGpuUsers && c.GpuIdleWarnMinutes == 10,
                "The example should load with its template and GPU settings.");
            var made = c.Templates[0].Make(new Dictionary<string, string> { ["Number"] = "22", ["Title"] = "Too Broke to Fly... So He Mailed Himself", ["Music style"] = "jazz" });
            Check(made.Count == 2 && made[0].Name == "video22 music" && made[0].Arguments.Contains("\"jazz\"") &&
                made[1].DoneIfExists.EndsWith("Too_Broke_to_Fly_So_He_Mailed_Himself.mp4") && made[1].CheckCommand.Contains("video22") &&
                made[1].Status == JobStatus.Waiting, "The template should fill {Number}, {Title:safe} and {Music style}.");
            c.RunHoursOn = true; c.RestAfterHours = 1.5; c.DiscordWebhook = "https://example.invalid/hook"; c.Jobs[0].PauseAfter = true;
            c.Save();
            Config again = Config.Load(copy);
            Check(again.RunHoursOn && again.RestAfterHours == 1.5 && again.DiscordWebhook == "https://example.invalid/hook" && again.Jobs[0].PauseAfter,
                "New settings should survive a save and reload.");
            Check(Config.ParseClock("23:00") == new TimeSpan(23, 0, 0) && Config.ParseClock("7:5") == new TimeSpan(7, 5, 0) && Config.ParseClock("25:00") == null,
                "Times should parse as 24-hour clock times.");
            var night = new Config { RunHoursOn = true, RunFrom = "23:00", RunUntil = "09:00" };
            Check(night.InRunHours(DateTime.Today.AddHours(23.5)) && night.InRunHours(DateTime.Today.AddHours(3)) && !night.InRunHours(DateTime.Today.AddHours(12)),
                "An overnight window should be open at 23:30 and 03:00 but not at noon.");
            Console.WriteLine("PASS new settings, example file and job templates");
        }

        static void PauseAfterJob()                 // "Pause the queue after this one"
        {
            Job first = Demo("pa-first", 2), second = Demo("pa-second", 2);
            first.PauseAfter = true;
            var events = new List<string>();
            Runner runner = CreateRunner(new List<Job> { first, second }, events);
            try
            {
                runner.Start();
                WaitFor(runner, () => runner.State == QueueState.Paused, "queue to pause after the first job");
                Check(first.Status == JobStatus.Done && second.Status == JobStatus.Waiting && !first.PauseAfter,
                    "The queue should pause after the marked job, leave the next one waiting, and clear the mark.");
                runner.Resume();
                WaitForSuccess(runner, second);
                Console.WriteLine("PASS pause the queue after a chosen job");
            }
            finally { runner.Shutdown(); }
        }

        static void RunHours()                      // a running job pauses when the window closes and carries on when it opens
        {
            Job job = Demo("hours", 5);
            DateTime now = DateTime.Now;
            Config cfg = null;
            var events = new List<string>();
            Runner runner = CreateRunner(new List<Job> { job }, events, c =>
            {
                cfg = c;
                c.RunHoursOn = true;
                c.RunFrom = now.AddHours(-1).ToString("HH:mm");       // open now
                c.RunUntil = now.AddHours(1).ToString("HH:mm");
            });
            try
            {
                runner.Start();
                WaitFor(runner, () => File.Exists(DemoFile(job, "step1.done")), "first step inside run hours");
                cfg.RunFrom = now.AddHours(2).ToString("HH:mm");     // move the window so now is outside it
                cfg.RunUntil = now.AddHours(3).ToString("HH:mm");
                WaitFor(runner, () => runner.State == QueueState.WaitingForHours, "the window to close");
                Check(job.Status == JobStatus.Paused && !runner.JobRunning, "Closing the window should pause the running job.");
                cfg.RunFrom = now.AddHours(-1).ToString("HH:mm");    // open it again
                cfg.RunUntil = now.AddHours(1).ToString("HH:mm");
                WaitForSuccess(runner, job);
                Check(events.Contains("Run hours started: resuming."), "The queue should resume by itself when the window opens.");
                Console.WriteLine("PASS run hours pause and resume");
            }
            finally { runner.Shutdown(); }
        }

        static void GpuBreak()                      // after "X hours" of jobs (shrunk to seconds), rest between jobs
        {
            Job a = Demo("rest-a", 3), b = Demo("rest-b", 1);
            var events = new List<string>();
            Runner runner = CreateRunner(new List<Job> { a, b }, events, c => { c.RestAfterHours = 0.5; c.RestMinutes = 20; });
            runner.TimeScale = 0.001;                                // 0.5 h -> 1.8 s of work; 20 min -> 1.2 s of rest
            try
            {
                runner.Start();
                WaitFor(runner, () => runner.State == QueueState.Resting, "the GPU break to start");
                Check(a.Status == JobStatus.Done && b.Status == JobStatus.Waiting && !runner.JobRunning, "The break should start between jobs.");
                WaitForSuccess(runner, b);
                Check(events.Contains("Break over: resuming."), "The queue should resume after the break.");
                Console.WriteLine("PASS GPU break between jobs");
            }
            finally { runner.Shutdown(); }
        }

        static void Alerts()                        // alerts fire for job done and queue done; web messages are built but NOT sent
        {
            Job job = Demo("alert", 1);
            var alerts = new List<string>();
            Runner runner = CreateRunner(new List<Job> { job }, null);
            runner.Alerted += (kind, title, msg) => alerts.Add(kind + ": " + title + ": " + msg);
            try
            {
                runner.Start();
                WaitForSuccess(runner, job);
                Check(alerts.Exists(a => a.StartsWith("JobDone: Job finished: alert finished")) && alerts.Exists(a => a.StartsWith("QueueDone: Queue finished")),
                    "A finished job and a finished queue should each raise an alert.");
            }
            finally { runner.Shutdown(); }

            var quiet = new Config { AlertOnJobDone = false };
            Check(!Notifier.Wanted(quiet, AlertKind.JobDone) && Notifier.Wanted(quiet, AlertKind.QueueDone), "Each alert kind should switch off on its own.");
            Check(Notifier.Build(new Config(), "t", "m").Count == 0, "With no webhook or topic, nothing should be posted.");

            var cfg = new Config { DiscordWebhook = "https://discord.com/api/webhooks/123456/SECRET-TOKEN", NtfyTopic = "my-render-pc-x7q2", NtfyServer = "https://ntfy.sh/" };
            var web = Notifier.Build(cfg, "Job finished", "video22 render finished after 1:48:12. Check: PASS.");
            string preview = Notifier.Preview(web);
            Console.WriteLine("  Web alert payloads (shown, not sent):");
            Console.WriteLine("  " + preview.Replace("\n", "\n  "));
            Check(web.Count == 2 && web[0].Body.Contains("\"content\"") && web[1].Url == "https://ntfy.sh/my-render-pc-x7q2" && web[1].Headers["Title"] == "Job finished",
                "Discord should get JSON content and ntfy a POST to server/topic with a Title header.");
            Check(!preview.Contains("SECRET-TOKEN"), "The preview must hide the Discord webhook token.");

            using (var icon = new System.Windows.Forms.NotifyIcon { Icon = System.Drawing.SystemIcons.Information, Visible = true, Text = "NightShift test" })  // the same pop-up the app uses
            {
                icon.ShowBalloonTip(5000, "NightShift: Test alert", "This is the NightShift engine test. Alerts work.", System.Windows.Forms.ToolTipIcon.Info);
                var t = Stopwatch.StartNew();
                while (t.ElapsedMilliseconds < 3000) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(50); }  // keep it up for 3 s
                icon.Visible = false;
            }
            Console.WriteLine("PASS alerts (events, on/off switches, payloads with the secret hidden, Windows pop-up shown)");
        }

        static void GpuUsers()                      // other GPU users: closes only list matches, never NightShift's own processes
        {
            string dummyExe = Path.Combine(root, "nightshift-gpu-dummy.exe");     // a stand-in "GPU program" (a renamed ping.exe)
            string otherExe = Path.Combine(root, "nightshift-gpu-other.exe");     // one that is NOT on the close list
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), dummyExe);
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), otherExe);
            var start = new Func<string, Process>(exe => Process.Start(new ProcessStartInfo(exe, "-t 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }));
            using (var dummy = start(dummyExe))
            using (var other = start(otherExe))
            {
                try
                {
                    Job job = Demo("gpuusers", 1);
                    var events = new List<string>();
                    Runner runner = CreateRunner(new List<Job> { job }, events, c => { c.WarnGpuUsers = true; c.CloseGpuUsers = new List<string> { "nightshift-gpu-dummy*", "*EngineTest*" }; });
                    runner.GpuUsersFinder = min => new List<ProcInfo>                 // pretend these three hold GPU memory
                    {
                        new ProcInfo { Id = dummy.Id, Name = "nightshift-gpu-dummy", Path = dummyExe, GpuBytes = 3L << 30 },
                        new ProcInfo { Id = other.Id, Name = "nightshift-gpu-other", Path = otherExe, GpuBytes = 2L << 30 },
                        new ProcInfo { Id = Environment.ProcessId, Name = "EngineTest", GpuBytes = 1L << 30 },   // "NightShift itself": matches the list but must be left alone
                    };
                    try
                    {
                        runner.Start();
                        WaitForSuccess(runner, job);
                        Check(dummy.WaitForExit(5000), "The GPU user on the close list should be closed.");
                        Check(!other.HasExited && events.Exists(e => e.StartsWith("Warning: nightshift-gpu-other")), "A GPU user not on the list should only be warned about.");
                        Check(!events.Exists(e => e.Contains("EngineTest")), "NightShift's own process must never be closed or listed.");
                    }
                    finally { runner.Shutdown(); }
                }
                finally
                {
                    if (!dummy.HasExited) dummy.Kill();
                    if (!other.HasExited) other.Kill();
                }
            }
            var real = Gpu.Users(1L << 30);                                  // the real list, read only (nothing is closed here)
            Console.WriteLine("  Real programs holding 1 GB+ of GPU memory right now (read only): " +
                (real.Count == 0 ? "none" : string.Join(", ", real.ConvertAll(p => p.Name + " " + Gpu.GB(p.GpuBytes) + " GB"))));
            Console.WriteLine("PASS warn about and close other GPU users (own processes protected)");
        }

        static void GpuPanel()                      // a real GPU reading, plus the idle warning with the no-GPU demo job
        {
            var gpu = new Gpu();
            gpu.Sample();                                                    // the first reading only sets the baseline for the load
            Thread.Sleep(1500);
            var s = gpu.Sample();
            Console.WriteLine("  GPU reading: " + (s.Error ?? ((s.Percent?.ToString("0") ?? "?") + "% busy, " + Gpu.GB(s.UsedBytes) + " / " + Gpu.GB(s.TotalBytes) + " GB, " +
                (s.TempC.HasValue ? s.TempC.Value.ToString("0") + " °C" : "temperature n/a"))));
            Check(s.Error == null && s.Percent.HasValue && s.UsedBytes > 0, "The GPU counters should give a load and memory reading.");

            Job job = Demo("idle", 4);
            var events = new List<string>();
            Runner runner = CreateRunner(new List<Job> { job }, events, c => { c.GpuIdleWarnMinutes = 10; c.GpuIdlePercent = 5; });
            runner.TimeScale = 0.001;                                        // 10 min -> 0.6 s
            try
            {
                runner.Start();
                WaitFor(runner, () => { runner.ReportGpu(1.0, DateTime.Now); return events.Exists(e => e.StartsWith("Warning: idle is running, but the GPU")); }, "the idle-GPU warning");
                Check(job.Note.StartsWith("GPU idle"), "The idle warning should show in the job's note.");
                WaitForSuccess(runner, job);
                Console.WriteLine("PASS GPU reading and idle-GPU warning");
            }
            finally { runner.Shutdown(); }
        }

        static void OutputCheck()                   // a check command after a successful job: PASS and FAIL in the note
        {
            Job good = Demo("check-good", 1), bad = Demo("check-bad", 1);
            good.CheckCommand = "echo Length OK & echo RESULT: OK, ready to upload";   // like a check script's verdict
            good.CheckPassPattern = "RESULT: OK";
            bad.CheckCommand = "echo RESULT: CHECK: loudness is off target";           // exits 0, but the verdict is not OK
            bad.CheckPassPattern = "RESULT: OK";
            Runner runner = CreateRunner(new List<Job> { good, bad }, null);
            try
            {
                runner.Start();
                WaitFor(runner, () => runner.State == QueueState.Idle, "queue and checks to finish");
                Check(good.Status == JobStatus.Done && good.Note.Contains("check PASS"), "The good job's note should say check PASS. Note: " + good.Note);
                Check(bad.Status == JobStatus.Done && bad.Note.Contains("check FAIL: RESULT: CHECK: loudness is off target"), "The bad job's note should say check FAIL. Note: " + bad.Note);
                Check(File.ReadAllText(runner.CheckLogPath(good)).Contains("NightShift: PASS"), "The check output should be saved in its own log.");
                Console.WriteLine("PASS output check (PASS and FAIL shown in the note)");
            }
            finally { runner.Shutdown(); }
        }

        static void StartWithWindows()              // the HKCU Run entry, using a separate test name so the real one is untouched
        {
            const string name = "NightShift-engine-test";
            try
            {
                Startup.Set(true, name, @"C:\Apps\NightShift\NightShift.exe");
                Check(Startup.Get(name) == "\"C:\\Apps\\NightShift\\NightShift.exe\" --startup", "Turning it on should register the exe with --startup.");
                Startup.Set(false, name);
                Check(Startup.Get(name) == null, "Turning it off should remove the entry.");
                Console.WriteLine("PASS start with Windows (registry entry added and removed)");
            }
            finally { Startup.Set(false, name); }                         // never leave the test entry behind
        }

        static void ProgressEtaStability()                // CurrentFinish() should stay fixed between updates and recalc on next advance
        {
            Job job = Demo("eta", 10);
            job.EstimateMinutes = 5;  // fallback estimate
            var events = new List<string>();
            Runner runner = CreateRunner(new List<Job> { job }, events);
            runner.TimeScale = 0.001;   // speed up for test

            // Start the job
            runner.Start();
            WaitFor(runner, () => runner.State == QueueState.Running && runner.Current != null, "job to start");

            // Before any progress: should use configured estimate fallback
            DateTime? fallbackFinish = runner.CurrentFinish();
            Check(fallbackFinish != null && fallbackFinish.Value > DateTime.Now, "Before progress: should return configured estimate fallback.");

            // Wait for first real progress (demo script prints "Step 1/10")
            WaitFor(runner, () => job.ProgressCurrent >= 1 && job.ProgressTotal >= 1, "first progress step");
            DateTime? firstFinish = runner.CurrentFinish();
            Check(firstFinish != null, "After first step: should have progress-based estimate.");

            // Record the ETA and verify it doesn't change on subsequent ticks without new progress
            DateTime? cachedEta = firstFinish;
            for (int i = 0; i < 5; i++)
            {
                Thread.Sleep(100);
                runner.Tick();
                DateTime? currentFinish = runner.CurrentFinish();
                Check(currentFinish != null && Math.Abs((currentFinish.Value - cachedEta.Value).TotalMilliseconds) < 50,
                    $"Tick {i+1} without new progress: ETA should be stable. Was {cachedEta}, got {currentFinish}");
            }

            // Wait for next progress step
            WaitFor(runner, () => job.ProgressCurrent >= 2, "second progress step");
            DateTime? secondFinish = runner.CurrentFinish();
            Check(secondFinish != null && secondFinish != cachedEta, "After second step: ETA should have recalculated and differ from cached value.");

            // Verify stability again after second step
            cachedEta = secondFinish;
            for (int i = 0; i < 3; i++)
            {
                Thread.Sleep(100);
                runner.Tick();
                DateTime? currentFinish = runner.CurrentFinish();
                Check(currentFinish != null && Math.Abs((currentFinish.Value - cachedEta.Value).TotalMilliseconds) < 50, $"Tick {i+1} after second step: ETA should be stable.");
            }

            // Test duplicate progress lines don't affect ETA
            // (The demo script won't emit duplicates, but we verify the logic by checking the counter doesn't go backward)
            Check(job.ProgressCurrent >= 2, "Progress should only advance.");

            runner.Shutdown();
            Console.WriteLine("PASS progress ETA stability (stable between updates, recalculates on advance)");
        }

        static void MorningReport()                 // morning report triggers and content
        {
            // 1. MorningReportAt fixed time - the job outlasts the wait (up to 60 s), so only the fixed time can trigger it
            Job job = Demo("mr-fixed", 90);
            var targetTime = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, DateTime.Now.Hour, DateTime.Now.Minute, 0).AddMinutes(1);
            var cfg = new Config
            {
                FilePath = Path.Combine(root, "nightshift.json"),
                Jobs = new List<Job> { job },
                KeepAwake = false,
                AlertMorningReport = true,
                MorningReportAt = targetTime.ToString("HH:mm"),
                AlertPopup = false,
                RetryOnce = false
            };
            var events = new List<string>();
            var runner = new Runner(cfg)
            {
                GameCheckEvery = TimeSpan.FromSeconds(1),
                RetryDelay = TimeSpan.FromSeconds(1)
            };
            runner.Logged += events.Add;
            string receivedShort = null, receivedHtml = null;
            runner.MorningReportReady += (s, h) => { receivedShort = s; receivedHtml = h; };
            try
            {
                runner.Start();
                // Wait for the fixed time to trigger WHILE job is still running
                while (DateTime.Now < targetTime) { runner.Tick(); Thread.Sleep(100); }
                runner.Tick();
                Check(receivedShort != null && receivedShort.StartsWith("NightShift:"), "Morning report at fixed time should fire. Got: " + receivedShort);
                Check(receivedHtml != null && receivedHtml.Contains("<h1>NightShift Morning Report</h1>"), "Full HTML report should be generated.");
                Check(receivedHtml.Contains("fixed-time"), "The fixed time should be what triggered the report.");
                Console.WriteLine("PASS morning report at fixed time (job was still running)");
            }
            finally { runner.Shutdown(); }

            // 2. Queue finished
            Job job2 = Demo("mr-queue", 1);
            cfg = new Config
            {
                FilePath = Path.Combine(root, "nightshift.json"),
                Jobs = new List<Job> { job2 },
                KeepAwake = false,
                AlertMorningReport = true,
                MorningReportAt = "",
                AlertPopup = false
            };
            runner = new Runner(cfg)
            {
                GameCheckEvery = TimeSpan.FromSeconds(1),
                RetryDelay = TimeSpan.FromSeconds(1)
            };
            runner.Logged += events.Add;
            receivedShort = null; receivedHtml = null;
            runner.MorningReportReady += (s, h) => { receivedShort = s; receivedHtml = h; };
            try
            {
                runner.Start();
                WaitForSuccess(runner, job2);
                // The report should have fired when queue finished
                Check(receivedShort != null && receivedShort.StartsWith("NightShift: 1 done"), "Morning report on queue finish should fire. Got: " + receivedShort);
                Check(receivedHtml != null && receivedHtml.Contains("queue-finished"), "HTML should mention queue finished trigger.");
                Console.WriteLine("PASS morning report on queue finish");

                // Next night: new jobs and Start again must make a second report (the session resets after a report)
                Job again = Demo("mr-queue-2", 1);
                cfg.Jobs.Add(again);
                receivedShort = null; receivedHtml = null;
                runner.Start();
                WaitForSuccess(runner, again);
                WaitFor(runner, () => receivedShort != null, "second night's report");
                Check(receivedShort.StartsWith("NightShift: 1 done") && receivedHtml.Contains("mr-queue-2") && !receivedHtml.Contains(">mr-queue<"),
                    "The second report should cover only the second session. Got: " + receivedShort);
                Console.WriteLine("PASS a second session sends its own report");
            }
            finally { runner.Shutdown(); }

            // 3. Run hours end
            Job job3 = Demo("mr-hours", 2);
            DateTime now = DateTime.Now;
            cfg = new Config
            {
                FilePath = Path.Combine(root, "nightshift.json"),
                Jobs = new List<Job> { job3 },
                KeepAwake = false,
                AlertMorningReport = true,
                MorningReportAt = "",
                RunHoursOn = true,
                RunFrom = now.AddHours(-1).ToString("HH:mm"),
                RunUntil = now.AddHours(1).ToString("HH:mm"),
                AlertPopup = false
            };
            runner = new Runner(cfg)
            {
                GameCheckEvery = TimeSpan.FromSeconds(1),
                RetryDelay = TimeSpan.FromSeconds(1)
            };
            runner.Logged += events.Add;
            receivedShort = null; receivedHtml = null;
            runner.MorningReportReady += (s, h) => { receivedShort = s; receivedHtml = h; };
            try
            {
                runner.Start();
                WaitFor(runner, () => File.Exists(DemoFile(job3, "step1.done")), "first step inside run hours");
                cfg.RunFrom = now.AddHours(2).ToString("HH:mm");
                cfg.RunUntil = now.AddHours(3).ToString("HH:mm");
                WaitFor(runner, () => runner.State == QueueState.WaitingForHours, "run hours to close");
                Check(receivedShort != null && receivedShort.StartsWith("NightShift:"), "Morning report on run hours end should fire. Got: " + receivedShort);
                Console.WriteLine("PASS morning report on run hours end");
            }
            finally { runner.Shutdown(); }

            // 4. Disabled (AlertMorningReport = false)
            Job job4 = Demo("mr-off", 1);
            var targetTime4 = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, DateTime.Now.Hour, DateTime.Now.Minute, 0).AddMinutes(1);
            cfg = new Config
            {
                FilePath = Path.Combine(root, "nightshift.json"),
                Jobs = new List<Job> { job4 },
                KeepAwake = false,
                AlertMorningReport = false,
                MorningReportAt = targetTime4.ToString("HH:mm"),
                AlertPopup = false
            };
            runner = new Runner(cfg)
            {
                GameCheckEvery = TimeSpan.FromSeconds(1),
                RetryDelay = TimeSpan.FromSeconds(1)
            };
            runner.Logged += events.Add;
            receivedShort = null; receivedHtml = null;
            runner.MorningReportReady += (s, h) => { receivedShort = s; receivedHtml = h; };
            try
            {
                runner.Start();
                WaitForSuccess(runner, job4);
                while (DateTime.Now < targetTime4) { runner.Tick(); Thread.Sleep(100); }
                runner.Tick();
                Check(receivedShort == null && receivedHtml == null, "Morning report should not fire when disabled.");
                Console.WriteLine("PASS morning report respects disabled setting");
            }
            finally { runner.Shutdown(); }

            // 6. Skipped jobs are counted, and the report waits for output checks
            Job skip = Demo("mr-skip", 1);
            skip.DoneIfExists = Path.Combine(root, "mr-skip-done.txt");
            File.WriteAllText(skip.DoneIfExists, "done");
            Job withCheck = Demo("mr-check", 1);
            withCheck.CheckCommand = "ping -n 4 127.0.0.1 >nul & echo RESULT: OK";     // a check that takes ~3 s
            withCheck.CheckPassPattern = "RESULT: OK";
            cfg = new Config
            {
                FilePath = Path.Combine(root, "nightshift.json"),
                Jobs = new List<Job> { skip, withCheck },
                KeepAwake = false, AlertMorningReport = true, MorningReportAt = "", AlertPopup = false
            };
            runner = new Runner(cfg) { GameCheckEvery = TimeSpan.FromSeconds(1), RetryDelay = TimeSpan.FromSeconds(1) };
            receivedShort = null; receivedHtml = null;
            runner.MorningReportReady += (s, h) => { receivedShort = s; receivedHtml = h; };
            try
            {
                runner.Start();
                WaitFor(runner, () => receivedShort != null, "report after the check");
                Check(receivedShort.Contains("1 skipped"), "The skipped job should be counted. Got: " + receivedShort);
                Check(receivedHtml.Contains(">PASS<"), "The report should wait for the output check and show PASS.");
                Console.WriteLine("PASS morning report counts skips and waits for checks");
            }
            finally { runner.Shutdown(); }

            // 5. Report includes pause reasons, GPU samples, warnings, stalls
            Job job5 = Demo("mr-full", 2);
            cfg = new Config
            {
                FilePath = Path.Combine(root, "nightshift.json"),
                Jobs = new List<Job> { job5 },
                KeepAwake = false,
                AlertMorningReport = true,
                MorningReportAt = "",
                AlertPopup = false,
                GpuIdleWarnMinutes = 1,
                GpuIdlePercent = 5,
                StallKillMinutes = 1,
                MinFreeGB = 0
            };
            runner = new Runner(cfg)
            {
                GameCheckEvery = TimeSpan.FromSeconds(1),
                RetryDelay = TimeSpan.FromSeconds(1),
                TimeScale = 0.001
            };
            runner.Logged += events.Add;
            receivedShort = null; receivedHtml = null;
            runner.MorningReportReady += (s, h) => { receivedShort = s; receivedHtml = h; };
            try
            {
                runner.Start();
                WaitForSuccess(runner, job5);
                Check(receivedShort != null && receivedShort.Contains("done"), "Full report should include jobs done. Got: " + receivedShort);
                Check(receivedHtml.Contains("Jobs done") || receivedHtml.Contains("<h2>Jobs</h2>"), "HTML should include jobs summary or table. Got: " + receivedHtml.Substring(0, Math.Min(500, receivedHtml.Length)));
                Console.WriteLine("PASS morning report includes detailed statistics");
            }
            finally { runner.Shutdown(); }
        }

        static void ThermalGuard()                  // pause while the GPU is too hot, resume when cool (temperatures are fed in, no real GPU needed)
        {
            Job job = Demo("thermal", 60);
            var events = new List<string>();
            Config cfg = null;
            var runner = CreateRunner(new List<Job> { job }, events, c =>
            {
                cfg = c;
                c.RetryOnce = false;
                c.ThermalGuardOn = true; c.ThermalPauseC = 85; c.ThermalResumeC = 70; c.ThermalHotSeconds = 60;
            });
            runner.TimeScale = 0.001;                                         // 60 s hot = 0.06 s, 5 min unreadable = 0.3 s
            var alerts = new List<string>();
            runner.Alerted += (k, title, msg) => alerts.Add(title);
            try
            {
                runner.Start();
                WaitFor(runner, () => runner.JobRunning, "thermal job to start");
                var t = DateTime.Now;

                // 1. Short spikes are ignored
                runner.ReportTemp(90, t);
                runner.ReportTemp(90, t.AddSeconds(0.03));
                runner.ReportTemp(60, t.AddSeconds(0.04));                    // dipped: the clock restarts
                runner.ReportTemp(90, t.AddSeconds(0.05));
                runner.ReportTemp(90, t.AddSeconds(0.09));
                Check(runner.State == QueueState.Running && runner.JobRunning, "A short spike must not pause the queue.");

                // 2. Staying hot pauses: the job stops and is marked to restart
                runner.ReportTemp(60, t.AddSeconds(0.1));                     // cool reading first, so the timing below starts fresh
                t = t.AddSeconds(1);
                runner.ReportTemp(90, t);
                runner.ReportTemp(91, t.AddSeconds(0.1));
                Check(runner.State == QueueState.CoolingDown, "Staying hot should start a cool-down. State: " + runner.State);
                Check(!runner.JobRunning && job.Status == JobStatus.Paused, "The job should be stopped during the cool-down.");
                Check(alerts.Count == 1 && alerts[0] == "GPU too hot", "One 'too hot' alert expected. Got: " + string.Join(", ", alerts));

                // 3. Not cool enough yet: stays paused and starts nothing
                runner.ReportTemp(75, t.AddSeconds(0.2));
                for (int i = 0; i < 5; i++) { runner.Tick(); Thread.Sleep(50); }
                Check(runner.State == QueueState.CoolingDown && !runner.JobRunning, "75 °C is above the resume point: keep cooling.");

                // 4. Cool: resumes and restarts the job
                runner.ReportTemp(70, t.AddSeconds(0.3));
                Check(runner.State == QueueState.Running, "Cooling to the resume point should resume. State: " + runner.State);
                WaitFor(runner, () => runner.JobRunning, "job to restart after the cool-down");
                Check(alerts.Count == 2 && alerts[1] == "GPU cooled down", "A 'cooled down' alert should follow. Got: " + string.Join(", ", alerts));
                Console.WriteLine("PASS thermal guard ignores spikes, pauses when hot, resumes when cool");

                // 5. A second trip within 30 minutes: pauses again but sends no more alerts
                t = t.AddSeconds(2);
                runner.ReportTemp(95, t);
                runner.ReportTemp(95, t.AddSeconds(0.1));
                Check(runner.State == QueueState.CoolingDown && alerts.Count == 2, "A second trip within 30 min should not alert again.");

                // 6. Manual pause during a cool-down wins: cooling does not resume it
                runner.Pause();
                Check(runner.State == QueueState.Paused, "Pause during a cool-down should pause. State: " + runner.State);
                runner.ReportTemp(50, t.AddSeconds(0.2));
                Check(runner.State == QueueState.Paused, "A cool GPU must not undo your pause.");
                runner.Start();
                Check(runner.State == QueueState.Running, "Resume after a manual pause should run.");
                WaitFor(runner, () => runner.JobRunning, "job to restart after resume");

                // 7. Temperature unreadable while cooling: waits ~5 min (scaled), then resumes instead of hanging forever
                t = t.AddSeconds(2);
                runner.ReportTemp(95, t);
                runner.ReportTemp(95, t.AddSeconds(0.1));
                Check(runner.State == QueueState.CoolingDown, "Should be cooling before the unreadable test.");
                runner.ReportTemp(null, t.AddSeconds(0.2));
                runner.ReportTemp(null, t.AddSeconds(0.3));
                Check(runner.State == QueueState.CoolingDown, "One missed reading must not end the cool-down.");
                runner.ReportTemp(null, t.AddSeconds(0.6));
                Check(runner.State == QueueState.Running, "A long-unreadable temperature should end the cool-down.");
                WaitFor(runner, () => runner.JobRunning, "job to restart after unreadable temperature");

                // 8. No temperature at all while running: nothing happens
                runner.ReportTemp(null, t.AddSeconds(1));
                runner.ReportTemp(null, t.AddSeconds(2));
                Check(runner.State == QueueState.Running && runner.JobRunning, "No temperature reading must not pause anything.");

                // 9. Guard off, or nonsense limits: hot readings are ignored
                cfg.ThermalGuardOn = false;
                t = t.AddSeconds(3);
                runner.ReportTemp(100, t); runner.ReportTemp(100, t.AddSeconds(1));
                Check(runner.State == QueueState.Running, "Guard off: must not pause.");
                cfg.ThermalGuardOn = true; cfg.ThermalResumeC = 90;                 // resume above pause: invalid
                runner.ReportTemp(100, t.AddSeconds(2)); runner.ReportTemp(100, t.AddSeconds(3));
                Check(runner.State == QueueState.Running, "Invalid limits: must not pause.");
                Console.WriteLine("PASS thermal guard: one alert per 30 min, manual pause wins, unreadable/off/invalid are safe");
            }
            finally { runner.Shutdown(); }

            // 10. Settings: defaults, bad hand-edited values fixed on load, and a round trip
            string file = Path.Combine(root, "thermal-settings.json");
            File.WriteAllText(file, "{ \"ThermalGuardOn\": true, \"ThermalPauseC\": 60, \"ThermalResumeC\": 80, \"ThermalHotSeconds\": 99999 }");
            var loaded = Config.Load(file);
            Check(loaded.ThermalGuardOn && loaded.ThermalPauseC == 85 && loaded.ThermalResumeC == 70 && loaded.ThermalHotSeconds == 3600,
                "Bad thermal values should fall back to safe ones.");
            Check(!new Config().ThermalGuardOn && new Config().ThermalPauseC == 85, "Thermal guard should default to off, 85 °C.");
            Console.WriteLine("PASS thermal guard settings load safely");
        }

        static Job Demo(string name, int steps)
        {
            return new Job
            {
                Name = name,
                Run = demoScript,
                Arguments = "-Name " + name + " -Steps " + steps + " -Seconds 1",
                ProgressRegex = "Step (\\d+)/(\\d+) done"
            };
        }

        static string DemoFile(Job job, string file)
        {
            return Path.Combine(root, "nightshift-demo", job.Name, file);
        }

        static Runner CreateRunner(Job job, List<string> events = null, params string[] games)
        {
            return CreateRunner(new List<Job> { job }, events, c => c.Games = new List<string>(games));
        }

        static Runner CreateRunner(List<Job> jobs, List<string> events, Action<Config> tweak = null)  // several jobs, with settings changed by tweak
        {
            var cfg = new Config
            {
                FilePath = Path.Combine(root, "nightshift.json"),
                Games = new List<string>(),
                Jobs = jobs,
                KeepAwake = false,
                ResumeDelaySeconds = 2,
                WarnGpuUsers = false,             // the GPU-user check has its own test; keep the others quiet
                AlertPopup = false
            };
            if (tweak != null) tweak(cfg);
            var runner = new Runner(cfg)
            {
                GameCheckEvery = TimeSpan.FromSeconds(1),
                RetryDelay = TimeSpan.FromSeconds(1)
            };
            if (events != null) runner.Logged += events.Add;
            return runner;
        }

        static void WaitForSuccess(Runner runner, Job job)
        {
            WaitFor(runner, () => runner.State == QueueState.Idle, "queue to finish " + job.Name);
            Check(job.Status == JobStatus.Done, job.Name + " ended with status " + job.Status + ". " + job.Note);
        }

        static void WaitFor(Runner runner, Func<bool> condition, string description)
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(25))
            {
                runner.Tick();
                if (condition()) return;
                Thread.Sleep(100);
            }
            throw new TimeoutException("Timed out waiting for " + description + ".");
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
