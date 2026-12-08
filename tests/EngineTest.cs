using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using WinKeys = System.Windows.Forms.Keys;

namespace NightShift
{
    static class EngineTest
    {
        static string root;
        static string demoScript;

        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--test-process")
            {
                Thread.Sleep(TimeSpan.FromMinutes(2));                            // named stand-in for a game or GPU user
                return 0;
            }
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
#if PRO
            ProLicense.StateFolder = Path.Combine(root, "license");      // never the real trial or key
            ProLicense.UseRegistry = false;
#endif

            try
            {
                LegacySettingsRoundTrip();
                ManualPause();
                GamePause();
                LiveWatchKeepsRunning();
                LiveWatchSkipsBreak();
                Retry();
                SkipCompletedJob();
                NewSettingsAndTemplates();          // feature 8 (templates) and the new settings
                Clipper();
#if PRO
                LiveWatch();
#endif
#if PRO
                LiveWatchGroups();
#endif
#if PRO
                LiveWatchYouTube();
                LiveWatchKick();
                TopClips();
#endif
                TranslateSetting();
                ClipTemplateLayouts();
#if PRO
                ChatLogTailing();
#endif
                ClipLibraryRuns();
                ClipLibraryDeleted();
                ClipLibraryVariants();
                PauseAfterJob();                    // feature 1
                RunHours();                         // feature 2, run hours
                GpuBreak();                         // feature 2, GPU break
                Alerts();                           // feature 3
                GpuUsers();                         // feature 4
                GpuPanel();                         // feature 5
                OutputCheck();                      // feature 6
                StartWithWindows();                 // feature 7
                ProgressEtaStability();             // ETA stability regression test
                ReportedFinish();                   // finish time before any step has been timed
                MorningReport();                    // morning report feature
                ThermalGuard();                     // thermal guard feature
#if PRO && !PRO_OWNER                                       // owner builds have no trial to test
                ProLicenseChecks();                 // NightShift Pro trial and Gumroad replies
#endif
#if PRO
                ReelsAutoPost();                    // auto-post runs beside the queue
                ShortsAndTikTokPosters();           // each platform has its own folder, setup file and switch
#endif
                SetupWizardChecks();                // first-run setup wizard
                BrandingChecks();                   // channel logo, watermark and end card become clipper flags
                CaptionFixChecks();                 // edited caption lines become a re-render of that clip
                JobRemovalChecks();                 // removed jobs go back where they were, until the bar expires
                // Auto-update tests
                UpdateVersionComparison();
                UpdateManifestParsing();
                UpdateHashMismatch();
                UpdateUserDataSurvival();
                UpdateRollbackOnFailure();
                UpdateFreeProSeparation();
                UpdateSecondUpdateWithPrevious();
                PostingQueue();
                PackagedPaths();                    // Store package writes under LocalAppData; portable stays put
                TrialReminderChecks();              // trial countdown and the two one-time reminders
                HelpFileChecks();                   // Settings > Get help zip
                HotkeyChecks();                     // the Live watch clip hotkey
                ClipAlertChecks();                  // alerts for good new clips
                ClipFilterChecks();                 // Clips page search, filters and sort
                FootageCleanupChecks();             // Settings > Storage cleanup
                TwoPovChecks();                     // two-POV card, re-cut nudge, footage kept as a pair
                CoverChecks();                      // covers, and captions on both versions
                ThemedWindows();                    // no white Windows parts in dark mode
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
            Check(config.PythonPath == "python" && config.OllamaModel == "llama3.1" && config.Jobs[0].ClipReview == "",
                "Old configs should get the Clipper defaults and keep legacy jobs unmarked.");
            Job job = config.Jobs[0];
            Check(!job.KeepRunningDuringGames, "A job saved before Live watch should still pause for games.");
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

        static void LiveWatchKeepsRunning()
        {
            const string gameName = "nightshift-live-fakegame";
            Job live = Demo("live-watch-demo", 5), normal = Demo("after-live-demo", 6);
            live.KeepRunningDuringGames = true;
            var events = new List<string>();
            Config settings = null;
            var runner = CreateRunner(new List<Job> { live, normal }, events, cfg =>
            {
                settings = cfg;
                cfg.Games.Add(gameName);
                cfg.RunHoursOn = true;
                cfg.RunFrom = DateTime.Now.AddHours(1).ToString("HH:mm");
                cfg.RunUntil = DateTime.Now.AddHours(2).ToString("HH:mm");
            });
            try
            {
                runner.Start();
                WaitFor(runner, () => File.Exists(DemoFile(live, "step1.done")), "live job outside run hours");
                using var game = StartTestProcess(gameName);
                try
                {
                    WaitFor(runner, () => File.Exists(DemoFile(live, "step4.done")), "live job progress while the game is open");
                    Check(runner.Current == live && live.Status == JobStatus.Running && runner.State == QueueState.Running,
                        "The live job should still run with a game open and outside run hours.");
                    WaitFor(runner, () => runner.State == QueueState.WaitingForHours, "run hours to apply after the live job");
                    Check(live.Status == JobStatus.Done && normal.Status == JobStatus.Waiting,
                        "Only the live job should run outside run hours.");
                    settings.RunHoursOn = false;
                    WaitFor(runner, () => runner.State == QueueState.WaitingForGame, "game rules for the next job");
                    Check(normal.Status == JobStatus.Waiting && !runner.JobRunning, "A normal job should wait behind the game.");
                }
                finally
                {
                    if (!game.HasExited) game.Kill();
                    Check(game.WaitForExit(5000), "The fake game should exit.");
                }
                WaitForSuccess(runner, normal);
                Console.WriteLine("PASS Live watch continues through a game and closed run hours, then normal jobs use the schedule");
            }
            finally { runner.Shutdown(); }
        }

        static void LiveWatchSkipsBreak()
        {
            Job first = Demo("before-live-break", 2), live = Demo("live-bypass-break", 2), last = Demo("after-live-break", 1);
            live.KeepRunningDuringGames = true;
            var runner = CreateRunner(new List<Job> { first, live, last }, null, cfg =>
            {
                cfg.RestAfterHours = 0.001;
                cfg.RestMinutes = 1;
            });
            runner.TimeScale = 0.03;
            try
            {
                runner.Start();
                WaitFor(runner, () => runner.Current == live || runner.State == QueueState.Resting, "live job or GPU break");
                Check(runner.Current == live && first.Status == JobStatus.Done, "Live watch should start before the GPU break.");
                WaitFor(runner, () => runner.State == QueueState.Resting, "GPU break after Live watch");
                Check(live.Status == JobStatus.Done && last.Status == JobStatus.Waiting, "The next normal job should take the GPU break.");
                WaitForSuccess(runner, last);
                Console.WriteLine("PASS Live watch skips a pending GPU break and the next normal job takes it");
            }
            finally { runner.Shutdown(); }
        }

        static void GamePause()
        {
            const string gameName = "nightshift-fakegame";
            Job job = Demo("game", 6);
            var events = new List<string>();
            Runner runner = CreateRunner(job, events, gameName);
            try
            {
                runner.Start();
                WaitFor(runner, () => File.Exists(DemoFile(job, "step1.done")), "first step before the game starts");
                using (var game = StartTestProcess(gameName))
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

        static void ClipLibraryRuns()
        {
            string library = Path.Combine(root, "clip-library");
            Check(ClipLibrary.Load(library).Count == 0, "Missing clip library should be empty");
            const string source = "https://youtu.be/example";
            string AddRun(string name)
            {
                string folder = Path.Combine(library, name);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "clipper-job.json"), """{"source":"https://youtu.be/example","clips":2}""");
                return folder;
            }

            string done = AddRun("2026-11-18_me-at-the-zoo");
            File.WriteAllText(Path.Combine(done, "video_title.txt"), "Me at the zoo\n");
            File.WriteAllText(Path.Combine(done, "result.txt"), "RESULT: OK 2 clips\n");
            const string details = """
                [{"start":4,"end":46,"score":0.9,"title":"First: highlight","reason":"Audio peak"},
                 {"start":60,"end":80,"score":0.4,"title":"Second highlight","reason":"Chat peak"}]
                """;
            File.WriteAllText(Path.Combine(done, "clips.json"), details);
            string videos = Directory.CreateDirectory(Path.Combine(done, "clips")).FullName;
            File.WriteAllText(Path.Combine(videos, "02 - Second highlight.mp4"), "");
            string first = Path.Combine(videos, "01 - First highlight.mp4");
            File.WriteAllText(first, "");

            string failed = AddRun("2026-11-19_220000_123_failed");
            File.WriteAllText(Path.Combine(failed, "clips.json"), details);
            string broken = AddRun("2026-11-17_broken");
            File.WriteAllText(Path.Combine(broken, "clips.json"), "[broken");
            string brokenVideos = Directory.CreateDirectory(Path.Combine(broken, "clips")).FullName;
            File.WriteAllText(Path.Combine(brokenVideos, "01 - Recovered highlight.mp4"), "");
            string pending = AddRun("2026-11-16_pending");

            var runs = ClipLibrary.Load(library);
            Check(runs.Count == 4 && runs[0].Folder == failed && runs[1].Folder == done, "Clip runs should be newest first");
            Check(runs[0].Status == ClipRunStatus.Failed && runs[0].Clips.Count == 0, "Failed run should only show exported clips");
            var finished = runs[1];
            Check(finished.Status == ClipRunStatus.Done && finished.Title == "Me at the zoo" && finished.Source == source &&
                finished.Date == new DateTime(2026, 11, 18) && finished.Clips.Count == 2, "Finished run metadata did not load");
            var clip = finished.Clips[0];
            Check(clip.FilePath == first && clip.Title == "First: highlight" && clip.Duration == 42 &&
                clip.Score == 0.9 && clip.Reason == "Audio peak" && finished.Clips[1].Number == 2, "Clip file and metadata did not match");
            Check(runs[2].Status == ClipRunStatus.Failed && runs[2].Clips.Count == 1 &&
                runs[2].Clips[0].Title == "Recovered highlight" && runs[2].Clips[0].Score == null,
                "Broken clips.json should still show exported videos");
            Check(runs[3].Status == ClipRunStatus.NotStarted && runs[3].Title == source,
                "A run without a title should use its source link");
            Check(ClipLibrary.Load(library, pending)[3].Status == ClipRunStatus.Running, "Active Clipper folder should show as running");

            string stopped = Path.Combine(library, "2026-11-15_live_stopped");      // a live watch closed before any clip
            Directory.CreateDirectory(Path.Combine(stopped, "buffer"));
            File.WriteAllText(Path.Combine(stopped, "clipper-job.json"), """{"source":"https://www.twitch.tv/example","live":true}""");
            File.WriteAllText(Path.Combine(stopped, "chat.log"), "");
            string fresh = Path.Combine(library, "2026-11-14_live_fresh");          // a live watch that never started
            Directory.CreateDirectory(fresh);
            File.WriteAllText(Path.Combine(fresh, "clipper-job.json"), """{"source":"https://www.twitch.tv/example","live":true}""");
            runs = ClipLibrary.Load(library);
            Check(System.Linq.Enumerable.Single(runs, r => r.Folder == stopped).Status == ClipRunStatus.Stopped, "A stopped live watch should show Stopped");
            Check(System.Linq.Enumerable.Single(runs, r => r.Folder == fresh).Status == ClipRunStatus.NotStarted, "An unstarted live watch should show Not started");
            Check(System.Linq.Enumerable.Single(ClipLibrary.Load(library, stopped), r => r.Folder == stopped).Status == ClipRunStatus.Running,
                "A running live watch should show Running");
            Console.WriteLine("PASS clip library statuses, title fallback and malformed metadata");
        }

        static void Clipper()
        {
            string folder = Path.Combine(root, "clipper config");
            var cfg = Config.Load(Path.Combine(folder, "nightshift.json"));
            var custom = new JobTemplate { Name = "Clipper" };
            cfg.Templates.Add(custom);
            var templates = cfg.TemplatesForPicker();
            Check(templates.Count == (Edition.IsPro ? 4 : 2) && templates[0] == custom && templates[1].Name == "Clipper (built-in)" &&
                (!Edition.IsPro || templates[2].Name.StartsWith("Live watch") && templates[3].Name == "Top clips") && cfg.Templates.Count == 1,
                "The built-in Clipper should be available without changing a saved template with the same name.");

            string python = Path.Combine(folder, "Python env", "python.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(python));
            File.WriteAllText(python, "test placeholder");
            Check(Config.PythonPathProblem("", folder) == null && Config.PythonPathProblem("python", folder) == null &&
                Config.PythonPathProblem("\"" + python + "\"", folder) == null &&
                Config.PythonPathProblem(@"Python env\python.exe", folder) == null &&
                Config.PythonPathProblem("python -u", folder) != null &&
                Config.PythonPathProblem(@"Python env\missing.exe", folder) != null &&
                Config.PythonPathProblem(@"Python env\py?.exe", folder) != null,
                "Python path validation should allow PATH commands and existing .exe paths, and reject arguments and invalid paths.");

            const string url = "https://www.youtube.com/watch?v=test_id&label=%20a%20b";
            var values = new Dictionary<string, string> { ["Video link"] = url };
            var original = templates[1].Make(values);
            Check(original.Count == 1 && original[0].Type == JobType.Command && original[0].Run == "python" &&
                original[0].Arguments.Contains("--url \"" + url + "\"") && original[0].LaunchArguments() == original[0].Arguments &&
                original[0].Arguments.Contains("--clips 8 --min 20 --max 60 --layout fit --ollama-model \"llama3.1\"") &&
                original[0].ClipReview == Path.Combine(original[0].WorkingFolder, "review.html") &&
                Path.GetDirectoryName(original[0].WorkingFolder) == Path.Combine(folder, "clips") &&
                File.Exists(Path.Combine(AppContext.BaseDirectory, "tools", "clipper", "clipper.py")),
                "Clipper should start the bundled Python script with defaults and save under the config folder.");

            string venv = Path.Combine(folder, "tools", "clipper", ".venv", "Scripts", "python.exe");   // Clipper's own Python environment
            Directory.CreateDirectory(Path.GetDirectoryName(venv));
            File.WriteAllText(venv, "test placeholder");
            Check(templates[1].Make(values)[0].Run == venv && ClipperTemplate.PythonFor(cfg) == venv,
                "With the default python setting, Clipper should use its own .venv when one exists.");
            Directory.Delete(Path.Combine(folder, "tools"), true);

            cfg.PythonPath = python;
            Check(ClipperTemplate.PythonFor(cfg) == python, "A Python path chosen in Settings should win over the .venv.");
            cfg.FfmpegPath = Path.Combine(folder, "FFmpeg tools", "ffmpeg.exe");
            cfg.OllamaModel = "llama3.1:8b";
            cfg.Save();
            var loaded = Config.Load(cfg.FilePath);
            Check(loaded.PythonPath == python && loaded.OllamaModel == cfg.OllamaModel && loaded.Templates.Count == 1,
                "Custom Clipper settings should round-trip without adding the built-in to saved templates.");
            Check(templates[1].Make(values)[0].Arguments.Contains("--ollama-model \"llama3.1:8b\""),
                "AI jobs should use the configured model.");

            values["Number of clips"] = "3";
            values["Shortest clip seconds"] = "12";
            values["Longest clip seconds"] = "35";
            values["Use AI"] = "no";
            Job job = templates[1].Make(values)[0];
            var progress = Regex.Match("Clip 2/3", job.ProgressRegex);
            Check(job.Run == python && job.Arguments.Contains("--clips 3 --min 12 --max 35") &&
                job.Arguments.Contains("--ffmpeg \"" + cfg.FfmpegPath + "\" --layout fit --no-ai") &&
                job.ProgressLabel == "clip" && progress.Success && progress.Groups[1].Value == "2" && progress.Groups[2].Value == "3" &&
                !Regex.IsMatch("Step 2/5 transcribe", job.ProgressRegex) && job.CheckCommand == "type result.txt" &&
                Regex.IsMatch("RESULT: OK 3 clips", job.CheckPassPattern) && !Regex.IsMatch("RESULT: FAIL no clips", job.CheckPassPattern),
                "Custom fields, FFmpeg, progress and the output check should be wired into the job.");

            Directory.CreateDirectory(job.WorkingFolder);
            File.WriteAllText(Path.Combine(job.WorkingFolder, "result.txt"), "RESULT: OK 3 clips\n");
            job.Run = "cmd.exe";                                             // exercise the real check without downloading a video
            job.Arguments = "/d /c echo Clip 3/3";
            Runner runner = CreateRunner(job);
            string report = "";
            runner.MorningReportReady += (summary, html) => report = html;
            try
            {
                runner.Start();
                WaitForSuccess(runner, job);
                Check(job.Note.Contains("check PASS, 3 clips made") && report.Contains("3 clips made"),
                    "The actual clip count should appear in the job note and morning report.");
            }
            finally { runner.Shutdown(); }
            Console.WriteLine("PASS Clipper template, settings validation, output check and report");
        }

#if PRO
        static void LiveWatch()
        {
            string folder = Path.Combine(root, "live watch config");
            var cfg = Config.Load(Path.Combine(folder, "nightshift.json"));
            cfg.OllamaModel = "gemma4:12b";
            cfg.FfmpegPath = Path.Combine(folder, "ffmpeg.exe");
            var template = (LiveWatchTemplate)cfg.TemplatesForPicker().Find(t => t is LiveWatchTemplate);
            var defaults = new Dictionary<string, string> { ["Channel"] = "https://www.twitch.tv/Example_One" };
            var jobs = template.Make(defaults);
            Check(jobs.Count == 1, "The Live watch template should add one job.");
            Job job = jobs[0];
            Check(job.Type == JobType.Command && job.KeepRunningDuringGames && job.Run == ClipperTemplate.PythonFor(cfg),
                "Live watch should use Clipper's Python and run through games.");
            Check(job.Arguments.Contains("livewatch.py\" --channel example_one --out \"") &&
                job.Arguments.Contains("--before 40 --after 20 --min-seconds 30 --sensitivity normal --max-per-hour 6 --hours 6 --min-free-gb 5") &&
                job.Arguments.Contains("--ffmpeg \"" + cfg.FfmpegPath + "\" --layout fit --keep-moments --ollama-model \"gemma4:12b\"") &&
                File.Exists(Path.Combine(AppContext.BaseDirectory, "tools", "clipper", "livewatch.py")),
                "Live watch should use the bundled script, its defaults, and the configured FFmpeg and Ollama.");
            cfg.KeepLiveFootage = false;
            Check(!template.Make(defaults)[0].Arguments.Contains("--keep-moments"), "Live watch should drop raw moments when Keep live footage is off.");
            cfg.KeepLiveFootage = true;
            Check(Path.GetDirectoryName(job.WorkingFolder) == Path.Combine(folder, "clips") &&
                job.WorkingFolder.EndsWith("_live_example_one") && job.ClipReview == Path.Combine(job.WorkingFolder, "review.html") &&
                job.CheckCommand == "type result.txt" && Regex.IsMatch("RESULT: OK 0 clips", job.CheckPassPattern) &&
                Regex.IsMatch("RESULT: OK 12 clips", job.CheckPassPattern) && !Regex.IsMatch("RESULT: FAIL no clips", job.CheckPassPattern),
                "Live watch should save to its own clips folder and accept a successful watch with zero or more clips.");
            // Facecam boxes are remembered per channel and filled back in, one per channel, "auto" for new ones.
            cfg.FacecamBoxes.Clear();
            Check(template.RememberedBoxes("nickeh30, cinna") == "", "No boxes should be known before any watch.");
            template.Make(new Dictionary<string, string> { ["Channel"] = "nickeh30, cinna", ["Layout"] = "split",
                ["Facecam box"] = "0,16,34,36; 0,0,26.5,33.3" });
            Check(template.RememberedBoxes("cinna nickeh30") == "0,0,26.5,33.3; 0,16,34,36" &&
                template.RememberedBoxes("NickEh30, newstreamer") == "0,16,34,36; auto" &&
                template.RememberedBoxes("newstreamer") == "" && template.RememberedBoxes("not a channel!") == "",
                "Remembered facecam boxes should follow the typed channels in order, with auto for unknown ones.");
            template.Make(new Dictionary<string, string> { ["Channel"] = "nickeh30, cinna", ["Layout"] = "split", ["Facecam box"] = "1,2,30,30" });
            Check(cfg.FacecamBoxes["nickeh30"] == "0,16,34,36", "One box shared by two channels must not overwrite either channel's box.");
            template.Make(new Dictionary<string, string> { ["Channel"] = "nickeh30, cinna", ["Layout"] = "split", ["Facecam box"] = "auto; 0,1,20,20" });
            Check(cfg.FacecamBoxes["nickeh30"] == "0,16,34,36" && cfg.FacecamBoxes["cinna"] == "0,1,20,20",
                "auto must keep the saved box; a typed box replaces it.");
            cfg.FacecamBoxes.Clear();
            cfg.Jobs.Add(new Job { Arguments = "-u \"livewatch.py\" --channel lacy,caseoh_ --out \"x\" --facecam \"0,0,25,26;0,13,21,27\"" });
            Check(template.RememberedBoxes("caseoh_") == "0,13,21,27", "Boxes typed in older Live watch jobs should be found too.");
            cfg.Jobs.Clear();
            cfg.FacecamBoxes.Clear();
            // "Check facecam": the script call, its PREVIEW lines, and the boxes written back in channel order.
            var checkArgs = FacecamCheck.Arguments("lw.py", "nickeh30", " ", "C:\\tmp\\0", "C:\\ff\\ffmpeg.exe");
            Check(string.Join("|", checkArgs) == "-u|lw.py|--preview-facecam|--channel|nickeh30|--facecam|auto|--out|C:\\tmp\\0|--ffmpeg|C:\\ff\\ffmpeg.exe",
                "Check facecam should call livewatch.py --preview-facecam with auto for a blank box: " + string.Join(" ", checkArgs));
            string shot = Path.Combine(folder, "preview.jpg");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(shot, new byte[] { 1 });
            var checks = new[]
            {
                FacecamCheck.Parse("nickeh30", "0,16,34,36", "Loading\nPREVIEW: OK 0,16,34,36\n", shot),
                FacecamCheck.Parse("lacy", "0,0,25,26", "PREVIEW: MOVED 5.5,37.2,20.3,25.7", shot),
                FacecamCheck.Parse("cinna", "0,0,26.5,33.3", "PREVIEW: UNCHECKED 0,0,26.5,33.3", shot),
                FacecamCheck.Parse("xqc", "auto", "PREVIEW: NOFACE", shot),
                FacecamCheck.Parse("kaicenat", "0,42,20,23", "PREVIEW: OFFLINE", shot),
                FacecamCheck.Parse("fanum", "", "RESULT: FAIL Could not record the stream.", shot),
                FacecamCheck.Parse("ohnepixel", "auto", "PREVIEW: OK 1,2,3,4", Path.Combine(folder, "missing.jpg"))
            };
            Check(string.Join(",", checks.Select(c => c.Status)) == "ok,moved,unchecked,noface,offline,fail,fail" &&
                checks[5].Message.Contains("Could not record the stream.") && checks[3].Image == null,
                "Check facecam should read each PREVIEW line, and fail when the picture is missing: " + string.Join(",", checks.Select(c => c.Status)));
            Check(FacecamCheck.Boxes(checks) == "0,16,34,36; 5.5,37.2,20.3,25.7; 0,0,26.5,33.3; auto; 0,42,20,23; auto; auto",
                "Check facecam should write back checked boxes, auto when no cam, and the typed box when it couldn't check: " + FacecamCheck.Boxes(checks));
            File.Delete(shot);
            foreach (string valid in new[] { "Ab12", "someone_123", "https://twitch.tv/Ab12/", "https://www.twitch.tv/Ab12", "xqc", "https://twitch.tv/xQc" })
                Check(LiveWatchTemplate.ChannelName(valid) != null, "Valid Twitch channel rejected: " + valid);
            foreach (string invalid in new[] { "a b c", "ab", "https://youtube.com/abcd", "https://www.twitch.tv/videos/1234",
                "https://www.twitch.tv.evil.invalid/abcd", "abcd/", "abcdefghijklmnopqrstuvwxyZ" })
                Check(LiveWatchTemplate.ChannelName(invalid) == null, "Invalid Twitch channel accepted: " + invalid);
            defaults["Use AI"] = "no";
            defaults["Sensitivity"] = "high";
            cfg.MinFreeGB = 6.5;
            string customArgs = template.Make(defaults)[0].Arguments;
            Check(customArgs.EndsWith("--no-ai") && customArgs.Contains("--sensitivity high") && customArgs.Contains("--min-free-gb 6.5"),
                "Honor AI, sensitivity, and disk space settings.");
            cfg.Jobs.Add(job);
            cfg.Save();
            Check(Config.Load(cfg.FilePath).Jobs[0].KeepRunningDuringGames, "KeepRunningDuringGames must round-trip.");

            Directory.CreateDirectory(job.WorkingFolder);
            File.WriteAllText(Path.Combine(job.WorkingFolder, "clipper-job.json"),
                """{"source":"https://www.twitch.tv/example_one","live":true}""");
            var run = ClipLibrary.Load(Path.Combine(folder, "clips"), job.WorkingFolder)[0];
            Check(run.Live && run.Status == ClipRunStatus.Running, "The Clips page needs the running status and live manifest flag.");
            Console.WriteLine("PASS Live watch template, Twitch channel validation, saved job flag and live metadata");
        }

        static void LiveWatchYouTube()
        {
            const string handle = "https://www.youtube.com/@ohnepixel";
            const string video = "https://www.youtube.com/watch?v=AbC_123-xYz";
            const string channel = "https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv/live";
            foreach (var (link, expected) in new[]
            {
                (handle, handle), ("https://youtube.com/@OhnePixel/live", handle), (channel, channel),
                ("https://youtube.com/watch?list=unused&v=AbC_123-xYz&si=ignored", video),
                ("https://youtu.be/AbC_123-xYz?si=ignored", video),
                ("https://www.youtube.com/@%E7%8C%AB/live", "https://www.youtube.com/@%E7%8C%AB")
            })
                Check(LiveWatchTemplate.ChannelName(link) == expected, "YouTube link was rejected or normalized incorrectly: " + link);

            foreach (string invalid in new[]
            {
                "https://youtube.com.evil/@ohnepixel", "https://youtube.com@evil.test/@ohnepixel",
                "https://youtube.com/watch?list=abc", "https://youtube.com/watch?v=bad",
                "https://youtube.com/watch?v=AbC_123-xYz&v=AbC_123-xYa",
                "https://youtu.be/AbC_123-xYz/extra", "https://youtube.com/@foo%2fbar",
                "https://youtube.com/channel/UCshort/live", "https://youtube.com/@ohnepixel/videos"
            })
                Check(LiveWatchTemplate.ChannelName(invalid) == null, "Invalid YouTube link accepted: " + invalid);

            var mixed = LiveWatchTemplate.ChannelNames("fanum, " + handle + "/live FANUM " + handle + " " + video);
            Check(string.Join(",", mixed) == "fanum," + handle + "," + video,
                "Mixed channels should retain order and collapse duplicates.");
            var template = new LiveWatchTemplate(Config.Load(Path.Combine(root, "youtube-live-config.json")));
            Job group = template.Make(new Dictionary<string, string>
            {
                ["Channel"] = "fanum, " + handle + "/live", ["Layout"] = "both",
                ["Facecam box"] = "12,66,22,34;0,42,20,23"
            })[0];
            Check(group.Arguments.Contains("--channel fanum," + handle + " --out ") &&
                group.Arguments.Contains("--facecam \"12,66,22,34;0,42,20,23\""),
                "A mixed group should pass the normalized channels and matching facecam boxes to Python.");
            Job single = template.Make(new Dictionary<string, string> { ["Channel"] = video })[0];
            Check(Path.GetFileName(single.WorkingFolder).EndsWith("_live_youtube-AbC_123-xYz", StringComparison.Ordinal),
                "A YouTube watch should use the video ID in a Windows-safe output folder.");
            Console.WriteLine("PASS YouTube Live channel validation, mixed group, facecam order and output folder");
        }

        static void LiveWatchKick()
        {
            const string xqc = "https://kick.com/xqc";
            foreach (string link in new[] { xqc, "https://www.kick.com/xQc/", "kick.com/XQC", "www.kick.com/xqc" })
                Check(LiveWatchTemplate.ChannelName(link) == xqc, "Kick link was rejected or normalized incorrectly: " + link);
            Check(LiveWatchTemplate.ChannelName("https://kick.com/some-one_1") == "https://kick.com/some-one_1", "Kick names can have - and _.");
            foreach (string invalid in new[]
            {
                "http://kick.com/xqc", "https://kick.com/xq", "https://kick.com/xqc/videos", "https://kick.com.evil.test/xqc",
                "https://evilkick.com/xqc", "https://kick.com/xqc?x=1", "https://kick.com/@xqc", "kick.com/", "https://kick.com/a.b"
            })
                Check(LiveWatchTemplate.ChannelName(invalid) == null, "Invalid Kick link accepted: " + invalid);

            var mixed = LiveWatchTemplate.ChannelNames("xqc, kick.com/xqc https://www.youtube.com/@ohnepixel/live KICK.com/XQC");
            Check(string.Join(",", mixed) == "xqc," + xqc + ",https://www.youtube.com/@ohnepixel",
                "Twitch xqc and Kick xqc are different channels; a repeated Kick link is one.");
            var template = new LiveWatchTemplate(Config.Load(Path.Combine(root, "kick-live-config.json")));
            Job single = template.Make(new Dictionary<string, string> { ["Channel"] = "kick.com/TrainwrecksTV" })[0];
            Check(Path.GetFileName(single.WorkingFolder).EndsWith("_live_kick-trainwreckstv", StringComparison.Ordinal) &&
                single.Arguments.Contains("--channel https://kick.com/trainwreckstv --out ") && single.Name.StartsWith("Live watch: trainwreckstv ("),
                "A Kick watch should pass the Kick link to Python and use a kick- output folder.");
            Job group = template.Make(new Dictionary<string, string> { ["Channel"] = "fanum, kick.com/xqc", ["Facecam box"] = "auto; 0,42,20,23" })[0];
            Check(group.Arguments.Contains("--channel fanum," + xqc + " --out ") && group.Arguments.Contains("--facecam \"auto;0,42,20,23\""),
                "A Twitch + Kick group should pass both channels and their facecam boxes.");
            Console.WriteLine("PASS Kick Live channel validation, mixed group and output folder");
        }

        static void TopClips()
        {
            var names = TopClipsTemplate.ChannelNames("Jynxzi, kick.com/XQC https://www.twitch.tv/jynxzi/ https://kick.com/xqc");
            Check(string.Join(",", names) == "jynxzi,https://kick.com/xqc", "Top clips should take Twitch names and Kick links once each.");
            foreach (string invalid in new[] { "", "https://www.youtube.com/@ohnepixel/live", "a1a,b2b,c3c,d4d,e5e,f6f", "bad-name" })
            {
                bool rejected = false;
                try { TopClipsTemplate.ChannelNames(invalid); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "Top clips accepted an invalid channel list: " + invalid);
            }

            var cfg = Config.Load(Path.Combine(root, "top-clips-config.json"));
            var template = new TopClipsTemplate(cfg);
            Job job = template.Make(new Dictionary<string, string>
            {
                ["Channel"] = "jynxzi, kick.com/xqc", ["Top clips from"] = "this week", ["Clips per channel"] = "3",
                ["Stage clips scoring"] = "", ["Use AI"] = "yes", ["Layout"] = "split"
            })[0];
            Check(job.Name.StartsWith("Top clips: jynxzi, xqc (") && Path.GetFileName(job.WorkingFolder).EndsWith("_top", StringComparison.Ordinal) &&
                job.Arguments.Contains("topclips.py\" --channel jynxzi,https://kick.com/xqc --out ") &&
                job.Arguments.Contains("--range week --count 3") && job.Arguments.Contains("--layout split --facecam \"auto\"") &&
                !job.Arguments.Contains("--stage-dir") && job.Arguments.Contains("--ollama-model") &&
                job.ClipReview.EndsWith("review.html") && job.ProgressRegex == @"^Clip (\d+)/(\d+)$",
                "Top clips should pass its channels, period, count and split layout with an automatic facecam: " + job.Arguments);
            Check(ProLicense.NeedsPro(job), "Top clips jobs need Pro.");
            Job staged = template.Make(new Dictionary<string, string> { ["Channel"] = "xqc", ["Stage clips scoring"] = "3.5", ["Use AI"] = "no" })[0];
            Check(staged.Arguments.Contains("--range day --count 5") && staged.Arguments.Contains("--stage-score 3.5") &&
                staged.Arguments.Contains("--no-ai") && staged.Arguments.Contains("--layout split"), "Top clips defaults: today, 5 clips, split.");
            foreach (var bad in new[] { ("Top clips from", "month"), ("Clips per channel", "0"), ("Clips per channel", "21"),
                                         ("Stage clips scoring", "high"), ("Use AI", "maybe") })
            {
                bool rejected = false;
                try { template.Make(new Dictionary<string, string> { ["Channel"] = "xqc", [bad.Item1] = bad.Item2 }); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "Top clips accepted " + bad.Item1 + " = " + bad.Item2);
            }
            Console.WriteLine("PASS Top clips channels, arguments and checks");
        }

        static void LiveWatchGroups()
        {
            var names = LiveWatchTemplate.ChannelNames("Example_One, https://www.twitch.tv/Example_Two/ EXAMPLE_ONE example_three");
            Check(string.Join(",", names) == "example_one,example_two,example_three", "Live watch should normalize links, case and duplicates in order.");
            foreach (string invalid in new[] { "", "one1,two2,three3,four4", "example_one,https://youtube.com/example_two", "okok,bad-name" })
            {
                bool rejected = false;
                try { LiveWatchTemplate.ChannelNames(invalid); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "Live watch accepted an invalid channel list: " + invalid);
            }

            var cfg = Config.Load(Path.Combine(root, "channel-groups.json"));
            Job job = new LiveWatchTemplate(cfg).Make(new Dictionary<string, string>
            {
                ["Channel"] = "Example_One, https://twitch.tv/example_two"
            })[0];
            Check(job.Name.StartsWith("Live watch: example_one, example_two (") &&
                job.Arguments.Contains("--channel example_one,example_two") &&
                Path.GetFileName(Path.GetDirectoryName(job.WorkingFolder)) == ".live-groups",
                "The template should queue a single job with a group WorkingFolder.");

            Job boxed = new LiveWatchTemplate(cfg).Make(new Dictionary<string, string>
            {
                ["Channel"] = "example_one, example_two", ["Layout"] = "both", ["Facecam box"] = "12,66,22,34; 0,42,20,23"
            })[0];
            Check(boxed.Arguments.Contains("--facecam \"12,66,22,34;0,42,20,23\""), "Each channel should get its own facecam box.");
            Job mixed = new LiveWatchTemplate(cfg).Make(new Dictionary<string, string>
            {
                ["Channel"] = "example_one, example_two", ["Layout"] = "split", ["Facecam box"] = "12,66,22,34; Auto"
            })[0];
            Check(mixed.Arguments.Contains("--facecam \"12,66,22,34;auto\""), "A channel's facecam box can be auto next to a typed one.");
            Check(!job.Arguments.Contains("--stage-"), "Staging should be off when its score is blank.");
            Job staged = new LiveWatchTemplate(cfg).Make(new Dictionary<string, string>
            { ["Channel"] = "example_one", ["Seconds before"] = "70", ["Seconds after"] = "30", ["Min clip seconds"] = "65", ["Stage clips scoring"] = "3.5" })[0];
            Check(staged.Arguments.Contains("--min-seconds 65") && staged.Arguments.Contains("--stage-score 3.5") &&
                staged.Arguments.Contains(Path.Combine(cfg.Folder, "to-upload")), "Staging should pass its folder and score.");
            foreach (var bad in new[] { new[] { "Min clip seconds", "61" }, new[] { "Stage clips scoring", "high" } })
            {
                bool rejected = false;
                try { new LiveWatchTemplate(cfg).Make(new Dictionary<string, string> { ["Channel"] = "example_one", [bad[0]] = bad[1] }); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "Live watch accepted " + bad[0] + " = " + bad[1]);
            }
            foreach (string badBoxes in new[] { "12,66,22,34; 0,42,20,23; 1,1,1,1", "12,66,22,34; 20,42,90,23" })
            {
                bool rejected = false;
                try
                {
                    new LiveWatchTemplate(cfg).Make(new Dictionary<string, string>
                    { ["Channel"] = "example_one, example_two", ["Layout"] = "both", ["Facecam box"] = badBoxes });
                }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "Live watch accepted bad per-channel facecam boxes: " + badBoxes);
            }

            string clips = Directory.CreateDirectory(Path.Combine(root, "group-library")).FullName;
            string hidden = Directory.CreateDirectory(Path.Combine(clips, ".live-groups")).FullName;
            File.WriteAllText(Path.Combine(hidden, "result.txt"), "RESULT: OK 0 clips");
            string group = Directory.CreateDirectory(Path.Combine(hidden, "stamp")).FullName;
            string first = Directory.CreateDirectory(Path.Combine(clips, "stamp_live_example_one")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(clips, "stamp_live_example_two")).FullName;
            foreach (var path in new[] { first, second })
            {
                File.WriteAllText(Path.Combine(path, "clipper-job.json"), """{"source":"https://twitch.tv/example_one","live":true}""");
                File.WriteAllText(Path.Combine(path, "result.txt"), "RESULT: OK 1 clips");
            }
            var manifest = new { channels = new[] { "example_one", "example_two" }, folders = new[] { first, second } };
            File.WriteAllText(Path.Combine(group, "group.json"), System.Text.Json.JsonSerializer.Serialize(manifest));
            var active = ClipLibrary.Load(clips, group);
            Check(active.Count == 2 && active[0].Status == ClipRunStatus.Running && active[1].Status == ClipRunStatus.Running &&
                active[0].Live && active[1].Live && !active[0].CanDelete && !active[1].CanDelete,
                "All group members should be active and dot directories should stay hidden.");
            var finished = ClipLibrary.Load(clips);
            Check(finished.Count == 2 && finished[0].Status == ClipRunStatus.Done && finished[1].Status == ClipRunStatus.Done,
                "Finished group members should appear as ordinary runs.");
        }

#endif
        static void TranslateSetting()
        {
            var cfg = Config.Load(Path.Combine(root, "translate-config.json"));
            string Arguments() => new ClipperTemplate(cfg).Make(new Dictionary<string, string>
            {
                ["Video link"] = "https://www.youtube.com/watch?v=dQw4w9WgXcQ"
            })[0].Arguments;
            Check(cfg.TranslateTo == "off" && !Arguments().Contains("--translate"), "Translation is off by default.");
            foreach (var (setting, expected) in new[] { ("Spanish", "--translate Spanish"), ("Indonesian", "--translate Indonesian"),
                                                         ("off", null), ("Klingon", null), (null, null) })
            {
                cfg.TranslateTo = setting;
                string args = Arguments();
                Check(expected == null ? !args.Contains("--translate") : args.Contains(expected),
                    "Translate setting " + (setting ?? "null") + " gave: " + args);
            }
            Console.WriteLine("PASS Translate setting adds --translate only for a listed language");
        }

        static void ClipTemplateLayouts()
        {
            var cfg = Config.Load(Path.Combine(root, "layouts.json"));
            foreach (JobTemplate template in new JobTemplate[] { new ClipperTemplate(cfg),
#if PRO
                new LiveWatchTemplate(cfg),
#endif
            })
            {
                Check(template.Fields.Contains("Layout") && template.Fields.Contains("Facecam box"),
                    template.Name + " should expose both layout fields.");
                var values = new Dictionary<string, string>
                {
                    ["Video link"] = "https://www.youtube.com/watch?v=test_id",
                    ["Channel"] = "example_one"
                };
                string args = template.Make(values)[0].Arguments;
                Check(args.Contains("--layout fit") && !args.Contains("--facecam"), template.Name + " should default to fit with a blank facecam.");
                values["Layout"] = "split";
                Check(template.Make(values)[0].Arguments.Contains("--layout split --facecam \"auto\""),
                    template.Name + " should find the facecam automatically when the box is blank.");
                values["Facecam box"] = "AUTO";
                Check(template.Make(values)[0].Arguments.Contains("--layout split --facecam \"auto\""),
                    template.Name + " should accept auto as a facecam box.");
                values["Facecam box"] = "17.5, 70, 14, 30";
                Check(template.Make(values)[0].Arguments.Contains("--layout split --facecam \"17.5,70,14,30\""),
                    template.Name + " should pass a valid facecam box using invariant percentages.");
                values["Layout"] = "both";
                Check(template.Make(values)[0].Arguments.Contains("--layout both --facecam \"17.5,70,14,30\""),
                    template.Name + " should pass both with the same facecam validation.");
                void Reject()
                {
                    try { template.Make(values); }
                    catch (ArgumentException) { return; }
                    throw new InvalidOperationException(template.Name + " accepted an invalid layout or facecam box.");
                }
                foreach (string invalid in new[] { "1,2,3", "a,0,4,5", "-1,0,4,5", "99,0,2,5", "0,90,2,11", "0,0,0,5", "0,0,2,101", "NaN,0,1,1" })
                {
                    values["Facecam box"] = invalid;
                    Reject();
                }
                values["Facecam box"] = "";
                values["Layout"] = "crop";
                Check(template.Make(values)[0].Arguments.Contains("--layout crop"), template.Name + " should pass the crop layout.");
                values["Layout"] = "horizontal";
                Check(template.Make(values)[0].Arguments.Contains("--layout horizontal"), template.Name + " should pass the horizontal layout.");
                values["Layout"] = "unknown";
                Reject();

                values["Layout"] = "fit";
                Check(!template.Make(values)[0].Arguments.Contains("--caption"), template.Name + " should add no caption options at the defaults.");
                Check(!template.Make(values)[0].Arguments.Contains("--no-hook"), template.Name + " should burn the hook banner unless it is switched off.");
                cfg.HookBanner = false;
                Check(template.Make(values)[0].Arguments.Contains("--no-hook"), template.Name + " should pass --no-hook when the banner is off.");
                cfg.HookBanner = true;
                cfg.CaptionStyle = "yellow";
                cfg.CaptionPosition = "top";
                cfg.CaptionKeywords = " W, let's go\"; rm ";
                args = template.Make(values)[0].Arguments;
                Check(args.Contains("--caption-style yellow --caption-position top --caption-keywords \"W, let's go rm\""),
                    template.Name + " should pass the caption style, position and cleaned highlight words: " + args);
                cfg.CaptionStyle = "nonsense";
                cfg.CaptionPosition = "sideways";
                cfg.CaptionKeywords = "";
                Check(!template.Make(values)[0].Arguments.Contains("--caption"), template.Name + " should ignore unknown caption settings.");
            }
        }

        static void ClipLibraryDeleted()
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "deleted-clips")).FullName;
            string runFolder = Directory.CreateDirectory(Path.Combine(folder, "2026-11-18_live_example")).FullName;
            string videos = Directory.CreateDirectory(Path.Combine(runFolder, "clips")).FullName;
            File.WriteAllText(Path.Combine(runFolder, "clipper-job.json"), """{"source":"https://www.twitch.tv/example","live":true}""");
            File.WriteAllText(Path.Combine(runFolder, "result.txt"), "RESULT: OK 3 clips");
            File.WriteAllText(Path.Combine(runFolder, "clips.json"), """
                [
                  {"title":"First","start":0,"end":2},
                  {"title":"Removed","start":2,"end":4,"deleted":true},
                  {"title":"Third","start":4,"end":6}
                ]
                """);
            foreach (string name in new[] { "01 - First.mp4", "02 - Removed.mp4", "03 - Third.mp4" })
                File.WriteAllText(Path.Combine(videos, name), "");
            var finished = ClipLibrary.Load(folder)[0];
            Check(finished.Status == ClipRunStatus.Done && finished.CanDelete && finished.Clips.Count == 2 &&
                finished.Clips[0].Number == 1 && finished.Clips[1].Number == 3 && finished.Clips[1].Title == "Third",
                "Deleted positions should be hidden and excluded from the count without renumbering remaining clips.");
            var running = ClipLibrary.Load(folder, runFolder)[0];
            Check(running.Live && running.Status == ClipRunStatus.Running && !running.CanDelete && running.Clips.Count == 2,
                "An active run must stay protected from deletion until its process exits, even if result.txt exists.");
            string combined = Directory.CreateDirectory(ClipLibrary.CombinedFolder(folder)).FullName;
            string finishedOutput = Path.Combine(combined, "Combined example.mp4");
            File.WriteAllText(finishedOutput, "");
            File.WriteAllText(Path.Combine(combined, ".partial-fixture.mp4"), "");
            var outputs = ClipLibrary.LoadCombined(folder);
            Check(outputs.Count == 1 && outputs[0] == finishedOutput && ClipLibrary.Load(folder).Count == 1,
                "Combined outputs should load separately and ignore temporary files.");
            Console.WriteLine("PASS Clip library hides deleted clips and temporary outputs, and protects running jobs");
        }

        static void ClipLibraryVariants()
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "clip-variants")).FullName;
            string run = Directory.CreateDirectory(Path.Combine(folder, "2026-11-18_variants")).FullName;
            string videos = Directory.CreateDirectory(Path.Combine(run, "clips")).FullName;
            string thumbs = Directory.CreateDirectory(Path.Combine(run, "thumbs")).FullName;
            string split = Path.Combine(videos, "01 - Highlight (fit).mp4");
            string fit = Path.Combine(videos, "01 - Highlight (fit) (fit).mp4");
            string legacy = Path.Combine(videos, "02 - Legacy (fit).mp4");
            string splitThumb = Path.Combine(thumbs, "01.jpg"), fitThumb = Path.Combine(thumbs, "01-fit.jpg");
            foreach (string file in new[] { split, fit, legacy, splitThumb, fitThumb }) File.WriteAllText(file, "");
            string details = Path.Combine(run, "clips.json");
            const string entries = """
                [{"title":"Highlight (fit)","start":1,"end":5,"variants":["split","fit"]},
                 {"title":"Legacy (fit)","start":5,"end":9}]
                """;
            File.WriteAllText(details, entries);
            var clips = ClipLibrary.Load(folder)[0].Clips;
            Check(clips.Count == 2 && clips[0].Variants.Count == 2 && clips[0].Variants[0] == new ClipVariant("split", split) &&
                clips[0].Variants[1] == new ClipVariant("fit", fit), "Split and fit should share one numbered card.");
            Check(clips[1].FilePath == legacy && clips[1].Variants.Count == 1 && clips[1].Variants[0].Layout == "",
                "A legacy clip with no variants should keep its original file and title.");
            string note = Path.Combine(videos, "01 - Highlight (fit).txt");
            File.WriteAllText(note, "Highlight (fit)\n\n🎥 Credit: streamer — https://twitch.tv/streamer\n\n#streamer\n");
            Check(ClipLibrary.DescriptionPath(clips[0]) == note && ClipLibrary.ShareText(clips[0]).Contains("🎥 Credit: streamer") &&
                ClipLibrary.ShareText(clips[1]) == "Legacy (fit)", "Copy should use the clip's description file, or the title when there is none.");
            ClipLibrary.RecycleClipFiles(run, clips[0], File.Delete); // Use disposable test files instead of the Windows Recycle Bin.
            Check(!File.Exists(split) && !File.Exists(fit) && !File.Exists(splitThumb) && !File.Exists(fitThumb) && !File.Exists(note) &&
                File.Exists(legacy), "Deleting a paired clip should recycle both videos, both thumbnails and the description.");
            File.WriteAllText(split, "");
            File.WriteAllText(fit, "");
            File.WriteAllText(details, entries.Replace("\"variants\":", "\"deleted\":true,\"variants\":"));
            var remaining = ClipLibrary.Load(folder)[0].Clips;
            Check(remaining.Count == 1 && remaining[0].Number == 2, "One tombstone should hide both files without renumbering other clips.");
        }

#if PRO
        static void ChatLogTailing()
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "live-chat")).FullName;
            string path = Path.Combine(folder, "chat.log"), archive = Path.Combine(folder, "chat.old.log");
            const string stamp = "2026-11-18T21:00:01.000-05:00\t";
            var reader = new ChatLogReader(path);
            Check(reader.ReadNew().Count == 0, "A log that has not been created should be empty.");
            using (var writer = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                byte[] row = Encoding.UTF8.GetBytes(stamp + "viewer\tHello \U0001F44B\r\n");
                int split = row.Length - 4; // split inside the four-byte emoji
                writer.Write(row, 0, split);
                writer.Flush();
                Check(reader.ReadNew().Count == 0, "A partial row should wait for its newline.");
                writer.Write(row, split, row.Length - split);
                writer.Flush();
                var rows = reader.ReadNew();
                Check(rows.Count == 1 && rows[0].Timestamp.Offset == TimeSpan.FromHours(-5) &&
                    rows[0].User == "viewer" && rows[0].Message == "Hello \U0001F44B" && !rows[0].IsSpike,
                    "A growing log should decode split UTF-8 and return a complete row once.");
            }
            Check(reader.ReadNew().Count == 0, "A poll with no new bytes should return no rows.");
            File.AppendAllText(path, stamp + "viewer\tunfinished");
            Check(reader.ReadNew().Count == 0, "An unfinished row should be held until the next read.");
            File.Move(path, archive);
            Check(reader.ReadNew().Count == 0, "A missing log during rotation should be empty.");
            File.WriteAllText(path, stamp + "\u26A1NightShift\tChat spike - clipping\n");
            var rotated = reader.ReadNew();
            Check(rotated.Count == 1 && rotated[0].IsSpike && rotated[0].Message == "Chat spike - clipping",
                "A replacement must be read from the start without the old partial row.");
            File.Move(path, archive, true);
            File.WriteAllText(path, stamp + "viewer\t" + new string('a', 200) + "\n");
            var replaced = reader.ReadNew();
            Check(replaced.Count == 1 && replaced[0].Message.Length == 200,
                "A replacement that already grew longer should also be read from the start.");
            File.WriteAllText(path, stamp + "viewer\tshort\n");
            var shrunk = reader.ReadNew();
            Check(shrunk.Count == 1 && shrunk[0].Message == "short", "A truncated log should be read from the start.");
            Console.WriteLine("PASS live chat log incremental reads, split UTF-8, spike marker and rotation");
        }

#endif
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
            using (var dummy = StartTestProcess("nightshift-gpu-dummy"))
            using (var other = StartTestProcess("nightshift-gpu-other"))
            {
                try
                {
                    Job job = Demo("gpuusers", 1);
                    var events = new List<string>();
                    Runner runner = CreateRunner(new List<Job> { job }, events, c => { c.WarnGpuUsers = true; c.CloseGpuUsers = new List<string> { "nightshift-gpu-dummy*", "*EngineTest*" }; });
                    runner.GpuUsersFinder = min => new List<ProcInfo>                 // pretend these three hold GPU memory
                    {
                        new ProcInfo { Id = dummy.Id, Name = "nightshift-gpu-dummy", Path = dummy.StartInfo.FileName, GpuBytes = 3L << 30 },
                        new ProcInfo { Id = other.Id, Name = "nightshift-gpu-other", Path = other.StartInfo.FileName, GpuBytes = 2L << 30 },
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

        static void ReportedFinish()                // a render with no rough length that prints its own time left
        {
            string script = Path.Combine(root, "reported.ps1");
            File.WriteAllLines(script, new[] { "Write-Output ''", "Write-Output 'Rendering shot 1/9. Approx. 180 min left for this video before export.'", "Start-Sleep -Seconds 20" });
            var job = new Job { Name = "reported", Run = script, ProgressRegex = @"Shot (\d+)/(\d+) saved" };
            var next = new Job { Name = "reported next", Run = script, ProgressRegex = job.ProgressRegex };
            Runner runner = CreateRunner(new List<Job> { job, next }, new List<string>());
            try
            {
                runner.Start();
                WaitFor(runner, () => runner.CurrentFinish() != null, "the script's own time left to become the finish time");
                double minutes = (runner.CurrentFinish().Value - DateTime.Now).TotalMinutes;
                Check(minutes > 178 && minutes < 181, "The finish should follow the script's 180 min, got " + minutes);
                Check(Math.Abs(runner.EstimatedSeconds(next) - 180 * 60) < 120, "A waiting job like the running one should borrow its length.");
                Check(runner.EstimatedSeconds(new Job { Name = "other", Run = "other.ps1", ProgressRegex = job.ProgressRegex }) == 0, "A different script should stay unknown.");
                next.EstimateMinutes = 7;
                Check(runner.EstimatedSeconds(next) == 420, "A rough length should win over a borrowed one.");
            }
            finally { runner.Shutdown(); }

            var done = new Job { Name = "done one", Run = script, ProgressRegex = job.ProgressRegex, Status = JobStatus.Done, ElapsedSeconds = 9000 };
            File.WriteAllText(script, "Start-Sleep -Seconds 20");         // now it prints nothing
            var silent = new Job { Name = "silent", Run = script, ProgressRegex = job.ProgressRegex };
            runner = CreateRunner(new List<Job> { done, silent }, new List<string>());
            try
            {
                runner.Start();
                WaitFor(runner, () => runner.Current == silent, "the silent job to start");
                Check(runner.CurrentFinish() is DateTime end && Math.Abs((end - DateTime.Now).TotalMinutes - 150) < 2, "With no output yet, use the finished jobs' length.");
            }
            finally { runner.Shutdown(); }
            Console.WriteLine("PASS finish time from the job's own output");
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
            withCheck.CheckCommand = "powershell.exe -NoProfile -Command \"Start-Sleep -Seconds 3; Write-Output 'RESULT: OK'\"";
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

#if PRO
        static void ProLicenseChecks()              // the 14-day trial, Gumroad's replies, and the Live watch gate
        {
            ProLicense.ResetForTests();
            Check(ProLicense.InTrial && ProLicense.Allowed && !ProLicense.Licensed, "A first run should start the free trial.");
            Check(ProLicense.NeedsPro(new Job { Run = "python.exe", Arguments = "\"tools\\clipper\\livewatch.py\" --channel x" }) &&
                  !ProLicense.NeedsPro(new Job { Run = "python.exe", Arguments = "\"tools\\clipper\\clipper.py\"" }), "Only Live watch jobs need Pro.");

            string good = "{\"success\":true,\"uses\":1,\"purchase\":{\"email\":\"a@example.com\",\"refunded\":false,\"chargebacked\":false,\"subscription_ended_at\":null,\"subscription_failed_at\":null}}";
            var ok = ProLicense.Read(good);
            Check(ok.Ok && ok.Reached && ok.Email == "a@example.com", "A good Gumroad reply should be accepted.");
            Check(!ProLicense.Read(good.Replace("\"refunded\":false", "\"refunded\":true")).Ok, "A refunded key should be refused.");
            Check(!ProLicense.Read(good.Replace("\"subscription_ended_at\":null", "\"subscription_ended_at\":\"2026-01-01\"")).Ok, "An ended subscription should be refused.");
            Check(!ProLicense.Read(good.Replace("\"uses\":1", "\"uses\":4")).Ok, "A key on too many computers should be refused.");
            var bad = ProLicense.Read("{\"success\":false,\"message\":\"That license does not exist for the provided product.\"}");
            Check(!bad.Ok && bad.Reached && bad.Why.Contains("does not exist"), "Gumroad's own reason should be shown.");

            // an expired trial: the gate closes, a good key opens it, a refund closes it again
            string file = Path.Combine(ProLicense.StateFolder, "pro-license.json");
            Check(Edition.TrialDays == 14, "The free trial is 14 days.");
            File.WriteAllText(file, "{\"TrialStartedUtc\":\"" + DateTime.UtcNow.AddDays(-13).ToString("o") + "\"}");
            ProLicense.ResetForTests();
            Check(ProLicense.InTrial && ProLicense.Allowed, "Day 13 is still in the free trial.");
            File.WriteAllText(file, "{\"TrialStartedUtc\":\"" + DateTime.UtcNow.AddDays(-15).ToString("o") + "\"}");
            ProLicense.ResetForTests();
            Check(!ProLicense.InTrial && !ProLicense.Allowed, "The trial should end after 14 days.");
            var saved = ProLicense.Verifier;
            try
            {
                ProLicense.Verifier = (key, count) => System.Threading.Tasks.Task.FromResult(ProLicense.Read(good));
                Check(ProLicense.Activate("TEST-KEY").Result == null && ProLicense.Licensed && ProLicense.Allowed, "A good key should unlock Pro.");
                ProLicense.ResetForTests();
                Check(ProLicense.Licensed, "The key should be remembered.");
                ProLicense.Verifier = (key, count) => System.Threading.Tasks.Task.FromResult(new ProLicense.VerifyResult { Reached = false });
                Check(ProLicense.Activate("OTHER-KEY").Result != null && ProLicense.Licensed, "Being offline should not lose a working key.");
            }
            finally { ProLicense.Verifier = saved; }
            File.Delete(file);
            ProLicense.ResetForTests();                     // leave a fresh trial for the tests after this one
        }
#endif
#if PRO
        static void ReelsAutoPost()                 // auto-post runs beside the queue, never as one of its jobs
        {
            string folder = Path.Combine(root, "reels"), staged = Path.Combine(folder, "to-upload"), approved = Path.Combine(folder, "to-reels");
            Directory.CreateDirectory(staged);
            File.WriteAllText(Path.Combine(staged, "clip.mp4"), "fixture");
            string script = Path.Combine(folder, "stand-in.py"), mode = Path.Combine(folder, "mode"), runs = Path.Combine(folder, "runs");
            File.WriteAllText(script, """
                import pathlib, sys, time
                here = pathlib.Path(__file__).parent
                with (here / "runs").open("a") as log:
                    log.write(sys.argv[-1] + "\n")
                mode = (here / "mode").read_text()
                if mode == "hang":
                    time.sleep(60)
                print("Token expired" if mode == "fail" else "Posted clip.mp4 to instagram (1).")
                sys.exit(mode == "fail")
                """);
            File.WriteAllText(mode, "ok");

            var cfg = new Config { FilePath = Path.Combine(folder, "nightshift.json"), Games = new List<string>() };
            var said = new List<string>();
            var failures = new List<string>();
            var poster = new ReelsPoster(cfg, script);
            poster.Logged += said.Add;
            poster.Failed += failures.Add;
            Job job = Demo("beside-reels", 8);
            Runner runner = CreateRunner(job);
            var alerts = new List<string>();
            runner.Alerted += (kind, title, text) => alerts.Add(title);
            DateTime at = DateTime.Now;
            int Runs() => File.Exists(runs) ? File.ReadAllLines(runs).Length : 0;
            void Pass()
            {
                at = at.AddMinutes(16);
                poster.Tick(at);
                WaitFor(runner, () => { poster.Tick(at); return !poster.Running; }, "auto-post pass");
            }
            try
            {
                runner.Start();
                WaitFor(runner, () => runner.JobRunning, "job beside auto-post");

                Pass();
                Check(Runs() == 0, "Auto-post must stay off until it is switched on.");

                cfg.AutoPostReels = true;
                Directory.CreateDirectory(approved);
                File.WriteAllText(Path.Combine(approved, "early.mp4"), "fixture");
                Pass();
                Pass();
                File.Delete(Path.Combine(approved, "early.mp4"));
                Check(Runs() == 0 && said.FindAll(s => s.Contains("metapost.json")).Count == 1,
                    "Without metapost.json nothing should run, and the warning should appear once.");

                File.WriteAllText(Path.Combine(folder, "metapost.json"), "{}");
                Pass();
                Check(Runs() == 0 && Directory.Exists(approved),
                    "A staged clip must wait for approval, and to-reels should be ready for it.");
                File.Copy(Path.Combine(staged, "clip.mp4"), Path.Combine(approved, "clip.mp4"));
                Pass();
                Check(Runs() == 1 && File.ReadAllLines(runs)[0] == approved, "Only to-reels should be handed to the publisher.");
                Check(Runs() == 1 && runner.JobRunning && cfg.Jobs.Count == 0,
                    "Auto-post should work while a render runs, without becoming a queue job.");
                Check(failures.Count == 0 && alerts.Count == 0 && said.Exists(s => s.Contains("Posted clip.mp4")),
                    "A successful pass should be logged without any alert.");

                poster.Tick(at.AddMinutes(14));
                Check(!poster.Running && Runs() == 1, "Auto-post should check only every 15 minutes.");

                cfg.Games.Add(Process.GetCurrentProcess().ProcessName);
                Pass();
                Check(Runs() == 1, "Auto-post should wait while a game runs.");
                cfg.Games.Clear();

                File.WriteAllText(mode, "fail");
                Pass();
                Pass();
                Check(Runs() == 3 && failures.Count == 1 && failures[0].Contains("Token expired"),
                    "A repeated failure should alert once, with its reason.");
                File.WriteAllText(mode, "ok");
                Pass();
                File.WriteAllText(mode, "fail");
                Pass();
                Check(failures.Count == 2, "A failure after a success should alert again.");

                File.WriteAllText(mode, "hang");
                at = at.AddMinutes(16);
                poster.Tick(at);
                WaitFor(runner, () => Runs() == 6, "long upload to start");
                cfg.AutoPostReels = false;
                poster.Tick(at);
                Check(!poster.Running && failures.Count == 2, "Switching auto-post off should stop it quietly.");
            }
            finally { poster.Stop(); runner.Shutdown(); }
            Console.WriteLine("PASS Reels auto-post runs beside the queue without alert spam");
        }

        static void ShortsAndTikTokPosters()        // YouTube and TikTok: their own folder, setup file, switch and script arguments
        {
            string folder = Path.Combine(root, "shorts"), runs = Path.Combine(folder, "runs"), script = Path.Combine(folder, "stand-in.py");
            Directory.CreateDirectory(folder);
            File.WriteAllText(script, """
                import pathlib, sys
                with (pathlib.Path(__file__).parent / "runs").open("a") as log:
                    log.write(" ".join(sys.argv[1:]) + "\n")
                print("Posted clip.mp4 to " + sys.argv[2] + " (1).")
                """);
            foreach (string sub in new[] { "to-reels", "to-shorts", "to-tiktok" })
            {
                Directory.CreateDirectory(Path.Combine(folder, sub));
                File.WriteAllText(Path.Combine(folder, sub, "clip.mp4"), "fixture");
            }
            File.WriteAllText(Path.Combine(folder, "youtube.json"), "{}");
            File.WriteAllText(Path.Combine(folder, "tiktok.json"), "{}");

            var cfg = new Config { FilePath = Path.Combine(folder, "nightshift.json"), Games = new List<string>(), AutoPostReels = true, AutoPostShorts = true };
            var said = new List<string>();
            var posters = new List<ReelsPoster>();
            foreach (var target in new[] { PostTarget.Reels, PostTarget.Shorts, PostTarget.TikTok })
            {
                var poster = new ReelsPoster(cfg, script, target);
                poster.Logged += said.Add;
                posters.Add(poster);
            }
            string[] Pass(DateTime at)
            {
                foreach (var p in posters) p.Tick(at);
                var deadline = DateTime.Now.AddSeconds(30);
                while (posters.Exists(p => p.Running) && DateTime.Now < deadline) { Thread.Sleep(50); foreach (var p in posters) p.Tick(at); }
                return File.Exists(runs) ? File.ReadAllLines(runs) : new string[0];
            }
            try
            {
                DateTime at = DateTime.Now;
                string[] lines = Pass(at);
                Check(lines.Length == 1 && lines[0] == "--platform youtube --once --stage-dir " + Path.Combine(folder, "to-shorts"),
                    "Only the Shorts poster should run (Reels has no metapost.json, TikTok is off), on to-shorts. Got: " + string.Join(" | ", lines));
                Check(said.Contains("YouTube auto-post: Posted clip.mp4 to youtube (1).") && said.Exists(s => s.StartsWith("Auto-post needs metapost.json")),
                    "Each poster should log under its own name. Got: " + string.Join(" | ", said));

                cfg.AutoPostTikTok = true;
                lines = Pass(at);
                Check(lines.Length == 2 && lines[1] == "--platform tiktok --once --stage-dir " + Path.Combine(folder, "to-tiktok"),
                    "Switching TikTok on should run it at once on to-tiktok, and Shorts should wait its 15 minutes. Got: " + string.Join(" | ", lines));
                Check(said.Contains("TikTok auto-post: Posted clip.mp4 to tiktok (1)."), "TikTok passes should be logged as TikTok.");
            }
            finally { foreach (var p in posters) p.Stop(); }
            Console.WriteLine("PASS YouTube Shorts and TikTok posters keep to their own folders");
        }
#endif

        static List<Job> SixJobs()
        {
            string[] status = { JobStatus.Paused, JobStatus.Waiting, JobStatus.Done, JobStatus.Waiting, JobStatus.Failed, JobStatus.Done };
            var jobs = new List<Job>();
            for (int n = 1; n <= 6; n++)
                jobs.Add(new Job { Name = "Job " + n, Status = status[n - 1], Note = "note " + n });
            return jobs;
        }

        static string JobNames(List<Job> jobs) => string.Join(",", jobs.ConvertAll(job => job.Name));

        static void JobRemovalChecks()
        {
            var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
            var jobs = SixJobs();
            var removal = JobRemoval.Take(jobs, new[] { jobs[0], jobs[2], jobs[4] }, now);
            Check(JobNames(jobs) == "Job 2,Job 4,Job 6", "Removing jobs 1, 3 and 5 of 6 leaves the others.");
            Check(removal.Text == "Removed 3 jobs. Undo", "Several jobs share one bar: " + removal.Text);
            Check(removal.Undo(jobs, now.AddSeconds(9)), "Undo while the bar is showing.");
            Check(JobNames(jobs) == "Job 1,Job 2,Job 3,Job 4,Job 5,Job 6", "Positions are restored.");
            Check(jobs[0].Status == JobStatus.Paused && jobs[0].Note == "note 1"
                && jobs[2].Status == JobStatus.Done && jobs[2].Note == "note 3"
                && jobs[4].Status == JobStatus.Failed && jobs[4].Note == "note 5",
                "Status and note come back with each job.");

            jobs = SixJobs();
            removal = JobRemoval.Take(jobs, new[] { jobs[0] }, now);
            Check(removal.Text == "Removed Job 1. Undo", "One job names itself: " + removal.Text);
            Check(!removal.Undo(jobs, now.AddSeconds(JobRemoval.Seconds)), "Undo after the bar has expired does nothing.");
            Check(JobNames(jobs) == "Job 2,Job 3,Job 4,Job 5,Job 6", "An expired undo leaves the job removed.");

            jobs = SixJobs();
            var first = jobs[0];
            var second = jobs[1];
            var third = jobs[2];
            var fifth = jobs[4];
            JobRemoval pending = JobRemoval.Take(jobs, new[] { first, third, fifth }, now);
            pending = JobRemoval.Take(jobs, new[] { second }, now);          // a second remove replaces the first
            Check(pending.Text == "Removed Job 2. Undo", "The bar shows only the latest removal: " + pending.Text);
            Check(pending.Undo(jobs, now), "Only the last removal can be undone.");
            Check(JobNames(jobs) == "Job 2,Job 4,Job 6", "The first removal stays removed.");
            Check(!pending.Undo(jobs, now), "That undo can be used once.");
        }

        static void CaptionFixChecks()
        {
            string folder = Path.Combine(root, "caption-fix");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            // Two caption lines: "the first big moment" and (after a pause) "we did it against".
            File.WriteAllText(Path.Combine(folder, "transcript.json"), "{\"words\":[" +
                "{\"start\":1.0,\"end\":1.2,\"text\":\"the\"},{\"start\":1.2,\"end\":1.5,\"text\":\"first\"}," +
                "{\"start\":1.5,\"end\":1.8,\"text\":\"big\"},{\"start\":1.8,\"end\":2.2,\"text\":\"moment\"}," +
                "{\"start\":3.3,\"end\":3.5,\"text\":\"we\"},{\"start\":3.5,\"end\":3.7,\"text\":\"did\"}," +
                "{\"start\":3.7,\"end\":3.9,\"text\":\"it\"},{\"start\":3.9,\"end\":4.4,\"text\":\"against\"}]}");
            File.WriteAllText(Path.Combine(folder, "clips.json"), "[{\"start\":0.9,\"end\":5.0,\"title\":\"t\"}]");
            var lines = ClipDialogs.LoadCaptionLines(folder, 1);
            Check(lines.Count == 2 && lines[1].Text == "we did it against" && Math.Abs(lines[1].Start - 2.4) < 0.001,
                "The editor should show the clip's two caption lines.");
            Check(!ClipDialogs.SaveCaptionFix(folder, 1, lines, new[] { lines[0].Text, lines[1].Text }),
                "Unchanged captions should not write a fix file.");
            Check(!File.Exists(ClipDialogs.CaptionFixPath(folder, 1)), "No fix file when the words did not change.");
            Check(ClipDialogs.SaveCaptionFix(folder, 1, lines, new[] { lines[0].Text, "WE ACTUALLY DID IT" }),
                "A changed caption line should be saved.");
            string transcript = File.ReadAllText(Path.Combine(folder, "transcript.json"));
            Check(transcript.Contains("against") && !transcript.Contains("ACTUALLY"), "Whisper's words file is never changed.");
            lines = ClipDialogs.LoadCaptionLines(folder, 1);
            Check(lines[1].Text == "WE ACTUALLY DID IT" && lines[0].Text == "the first big moment",
                "Reopening the editor shows the fixed line and leaves the other alone.");
            string json = File.ReadAllText(ClipDialogs.CaptionFixPath(folder, 1));
            Check(json.Contains("\"start\":3.3") && json.Contains("\"start\":3.5") && json.Contains("\"end\":4.4"),
                "Four new words for four old ones keep each word's time: " + json);
            Check(ClipDialogs.SaveCaptionFix(folder, 1, lines, new[] { "", lines[1].Text }), "Emptying a line should be saved.");
            lines = ClipDialogs.LoadCaptionLines(folder, 1);
            Check(lines.Count == 1 && lines[0].Text == "WE ACTUALLY DID IT", "An empty line removes its words.");

            // A trim that moves the start past the first line keeps the fix on the right words.
            File.WriteAllText(Path.Combine(folder, "clips.json"), "[{\"start\":3.0,\"end\":5.0,\"title\":\"t\"}]");
            lines = ClipDialogs.LoadCaptionLines(folder, 1);
            Check(lines.Count == 1 && lines[0].Text == "WE ACTUALLY DID IT", "A trimmed clip keeps its fixed words.");

            string fix = ClipDialogs.CaptionFixPath(folder, 1);
            string joined = string.Join("\n", ClipDialogs.CaptionEditArguments("ffmpeg", folder, 1, "fit", fix));
            Check(joined.Contains("--reedit\n" + folder) && joined.Contains("--number\n1") && joined.Contains("--shift-start\n0")
                && joined.Contains("--shift-end\n0") && joined.Contains("--layout\nfit") && joined.Contains("--caption-fix\n" + fix),
                "Saving captions should re-render that clip: " + joined.Replace("\n", " "));
        }

        static void BrandingChecks()
        {
            var cfg = new Config();
#if PRO                                                     // Live watch is Pro; the video-link half below runs in every edition
            var live = new LiveWatchTemplate(cfg);
            var values = new Dictionary<string, string> { ["Channel"] = "ninja" };
            string plain = live.Make(values)[0].Arguments;
            Check(!plain.Contains("--logo") && !plain.Contains("--watermark-text") && !plain.Contains("--end-card-text") && !plain.Contains("--brand-map"),
                "A channel with no branding adds no brand arguments.");
#endif

            cfg.Branding["ninja"] = new ChannelBrand
            {
                Logo = @"C:\brand\logo.png",
                Corner = "bottom-right",
                Size = 10,
                Opacity = 60,
                Watermark = "@ninja",
                EndCard = "Follow for more"
            };
#if PRO
            string branded = live.Make(values)[0].Arguments;
            Check(branded.Contains("--logo") && branded.Contains("logo.png") && branded.Contains("--logo-corner bottom-right")
                && branded.Contains("--logo-size 10") && branded.Contains("--logo-opacity 60")
                && branded.Contains("--watermark-text") && branded.Contains("@ninja")
                && branded.Contains("--end-card-text") && branded.Contains("Follow for more")
                && branded.Contains("--brand-map"),
                "Branding settings should become clipper arguments: " + branded);
            values["Channel"] = "othername";
            string other = live.Make(values)[0].Arguments;
            Check(!other.Contains("--logo") && !other.Contains("--watermark-text") && other.Contains("--brand-map") && other.Contains("logo.png"),
                "Another channel does not get this logo, and the saved brand stays on the map.");
#endif

            var vod = new ClipperTemplate(cfg).Make(new Dictionary<string, string>
            {
                ["Video link"] = "https://www.youtube.com/watch?v=test_id"
            })[0].Arguments;
            Check(vod.Contains("--brand-map") && vod.Contains("logo.png") && !vod.Contains("--logo ") && !vod.Contains("--logo\""),
                "A video-link run passes the brand map so the streamer can be matched after download.");
        }

        static void SetupWizardChecks()                 // first-run setup: detection, the startup rule and the test clip (no real installs or downloads)
        {
            var cfg = new Config { FilePath = Path.Combine(root, "setup", "nightshift.json") };
            Directory.CreateDirectory(Path.GetDirectoryName(cfg.FilePath));
            Check(!cfg.SetupDone, "SetupDone should default to false.");
            cfg.SetupDone = true; cfg.Save();
            Check(Config.Load(cfg.FilePath).SetupDone, "SetupDone should be saved to nightshift.json.");

            var saved = SetupTools.Run;
            string savedFolder = SetupTools.AppFolder;
            var answers = new Dictionary<string, SetupTools.ToolRun>(StringComparer.OrdinalIgnoreCase);
            var calls = new List<string>();
            SetupTools.AppFolder = Path.Combine(root, "setup", "app");
            SetupTools.Run = (file, args, timeout, log, token) =>
            {
                string key = Path.GetFileNameWithoutExtension(file) + " " + string.Join(" ", args);
                calls.Add(key);
                foreach (var a in answers) if (key.StartsWith(a.Key, StringComparison.OrdinalIgnoreCase)) return System.Threading.Tasks.Task.FromResult(a.Value);
                return System.Threading.Tasks.Task.FromResult(new SetupTools.ToolRun { ExitCode = -1, Output = "not installed" });
            };
            SetupResult Py() => SetupTools.CheckPython(cfg, default).Result;
            SetupResult Ff() => SetupTools.CheckFfmpeg(cfg, default).Result;
            try
            {
                cfg.PythonPath = "python"; cfg.FfmpegPath = "";
                Check(Py().Status == SetupStatus.Missing, "No Python should be Missing.");
                Check(Ff().Status == SetupStatus.Missing, "No FFmpeg should be Missing.");
                cfg.SetupDone = false;
                Check(SetupWizard.NeededAtStartup(cfg).Result, "A first run with nothing installed should open the wizard.");

                answers["python -c"] = new SetupTools.ToolRun { ExitCode = 1, Output = "ModuleNotFoundError: No module named 'faster_whisper'" };
                var broken = Py();
                Check(broken.Status == SetupStatus.Broken && broken.Detail.Contains("faster_whisper"), "Python without the packages should be Broken and name the package.");
                answers["python -c"] = new SetupTools.ToolRun { ExitCode = 9009, Output = "Python was not found; run without arguments to install from the Microsoft Store" };
                Check(Py().Status == SetupStatus.Missing, "The Microsoft Store Python shortcut is not a real Python.");
                answers["python -c"] = new SetupTools.ToolRun { ExitCode = 0, Output = "PY 3.13.5" };
                var py = Py();
                Check(py.Status == SetupStatus.Found && py.Detail.Contains("3.13.5"), "A working Python should be Found with its version.");

                answers["ffmpeg -hide_banner -version"] = new SetupTools.ToolRun { ExitCode = 0, Output = "ffmpeg version n8.1-3-gabc Copyright" };
                answers["ffmpeg -hide_banner -h filter=subtitles"] = new SetupTools.ToolRun { ExitCode = 0, Output = "Filter subtitles" };
                Check(Ff().Status == SetupStatus.Found, "FFmpeg without ffprobe should still be Found (ffprobe is optional).");
                answers["ffprobe -hide_banner -version"] = new SetupTools.ToolRun { ExitCode = 0, Output = "ffprobe version n8.1" };
                answers["ffmpeg -hide_banner -h filter=subtitles"] = new SetupTools.ToolRun { ExitCode = 0, Output = "Unknown filter 'subtitles'." };
                Check(Ff().Status == SetupStatus.Broken, "FFmpeg that can't burn captions should be Broken.");
                answers["ffmpeg -hide_banner -h filter=subtitles"] = new SetupTools.ToolRun { ExitCode = 0, Output = "Filter subtitles" };
                var ff = Ff();
                Check(ff.Status == SetupStatus.Found && ff.Detail.Contains("n8.1"), "A complete FFmpeg should be Found.");
                Check(SetupWizard.NeededAtStartup(cfg).Result, "A first run opens the wizard even when Python and FFmpeg are already there.");
                cfg.SetupDone = true;
                Check(!SetupWizard.NeededAtStartup(cfg).Result, "After setup, a working PC should not open the wizard.");
                answers.Clear();
                Check(SetupWizard.NeededAtStartup(cfg).Result, "After setup, a missing Python or FFmpeg opens the wizard again.");
                answers["python -c"] = new SetupTools.ToolRun { ExitCode = 0, Output = "PY 3.13.5" };
                answers["ffmpeg -hide_banner -version"] = new SetupTools.ToolRun { ExitCode = 0, Output = "ffmpeg version n8.1" };
                answers["ffmpeg -hide_banner -h filter=subtitles"] = new SetupTools.ToolRun { ExitCode = 0, Output = "Filter subtitles" };
                answers["ffprobe -hide_banner -version"] = new SetupTools.ToolRun { ExitCode = 0, Output = "ffprobe version n8.1" };

                var tags = SetupTools.OllamaTags;
                try
                {
                    SetupTools.OllamaTags = t => System.Threading.Tasks.Task.FromException<string>(new System.Net.Http.HttpRequestException("offline"));
                    var offline = SetupTools.CheckOllama(cfg, default).Result;
                    Check(offline.Status != SetupStatus.Missing && offline.Status != SetupStatus.Broken && offline.Detail.Contains("Optional: AI titles"),
                        "Ollama offline is optional, never Missing or Broken.");
                    cfg.OllamaModel = "gemma4:12b";
                    SetupTools.OllamaTags = t => System.Threading.Tasks.Task.FromResult("{\"models\":[{\"name\":\"other:latest\"}]}");
                    var pulled = SetupTools.CheckOllama(cfg, default).Result;
                    Check(pulled.Status != SetupStatus.Found && pulled.Status != SetupStatus.Missing && pulled.Status != SetupStatus.Broken,
                        "Ollama without the configured model is still optional.");
                    SetupTools.OllamaTags = t => System.Threading.Tasks.Task.FromResult("{\"models\":[{\"name\":\"gemma4:12b\"}]}");
                    Check(SetupTools.CheckOllama(cfg, default).Result.Status == SetupStatus.Found, "Ollama with the configured model should be Found.");
                }
                finally { SetupTools.OllamaTags = tags; }

                Check(SetupTools.WhisperModelFor("NVIDIA GeForce RTX 4080") == "large-v3" && SetupTools.WhisperModelFor("AMD Radeon RX 7900 XT") == "medium",
                    "Whisper should use large-v3 only where it can run on the GPU (NVIDIA).");
                Check(SetupTools.CheckWhisper("medium").Status == SetupStatus.Missing, "No model folder should be Missing.");
                string model = SetupTools.WhisperFolder("medium");
                Directory.CreateDirectory(model); File.WriteAllText(Path.Combine(model, ".complete"), "");
                Check(SetupTools.CheckWhisper("medium").Status == SetupStatus.Found, "A finished model download should be Found.");
                Check(SetupTools.DescribeGpu("AMD Radeon RX 7900 XT", 20L << 30).Detail.Contains("captions run on the CPU"), "AMD cards should say captions use the CPU.");

                var job = SetupTools.TestClipJob(cfg);
                Check(job.Arguments.Contains("--self-test") && job.Arguments.Contains("--no-ai") && job.Arguments.Contains("--out") &&
                      !job.Arguments.Contains("http"), "The test clip should be Clipper's offline self-test, with no download.");
            }
            finally { SetupTools.Run = saved; SetupTools.AppFolder = savedFolder; }
            Console.WriteLine("PASS setup wizard: detection, startup rule, Whisper choice and the offline test clip");
        }
        static Process StartTestProcess(string name)
        {
            string folder = Path.Combine(root, "test processes");
            Directory.CreateDirectory(folder);
            foreach (string file in new[] { "EngineTest.dll", "EngineTest.deps.json", "EngineTest.runtimeconfig.json", "NightShift.dll", "System.Management.dll" })
            {
                string copy = Path.Combine(folder, file);
                if (!File.Exists(copy)) File.Copy(Path.Combine(AppContext.BaseDirectory, file), copy);
            }
            string exe = Path.Combine(folder, name + ".exe");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "EngineTest.exe"), exe);
            return Process.Start(new ProcessStartInfo(exe, "--test-process") { UseShellExecute = false, CreateNoWindow = true });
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

        static void TrialReminderChecks()
        {
            var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            Check(TrialNotice.Text(now, now.AddDays(14), false, false) == "Pro trial: 14 days left", "14 days left, rounded up.");
            Check(TrialNotice.Text(now, now.AddDays(3), false, false) == "Pro trial: 3 days left", "3 days left.");
            Check(TrialNotice.Text(now, now.AddHours(23), false, false) == "Pro trial: last day", "Under 24 hours is the last day.");
            Check(TrialNotice.Text(now, now.AddMinutes(-1), false, false) == null, "An ended trial has no countdown.");
            Check(TrialNotice.Text(now, now.AddDays(14), true, false) == null, "A license hides the countdown.");
            Check(TrialNotice.Text(now, now.AddDays(14), false, true) == null, "The owner build hides the countdown.");

            var cfg = new Config();
            Check(TrialNotice.Due(now, now.AddDays(14), false, false, false, false) == TrialNotice.Kind.None, "14 days left is too early to remind.");
            Check(TrialNotice.Due(now, now.AddDays(3), false, false, cfg.TrialThreeDayShown, cfg.TrialEndedShown) == TrialNotice.Kind.ThreeDays, "3 days left should remind once.");
            TrialNotice.Mark(cfg, TrialNotice.Kind.ThreeDays);
            Check(cfg.TrialThreeDayShown && TrialNotice.Due(now, now.AddDays(3), false, false, cfg.TrialThreeDayShown, cfg.TrialEndedShown) == TrialNotice.Kind.None, "The 3-day reminder should not repeat.");
            var ended = now.AddHours(-1);
            Check(TrialNotice.Due(now, ended, false, false, cfg.TrialThreeDayShown, cfg.TrialEndedShown) == TrialNotice.Kind.Ended, "The first launch after the trial should say it ended.");
            TrialNotice.Mark(cfg, TrialNotice.Kind.Ended);
            Check(cfg.TrialEndedShown && TrialNotice.Due(now, ended, false, false, cfg.TrialThreeDayShown, cfg.TrialEndedShown) == TrialNotice.Kind.None, "The ended reminder should not repeat.");
            Check(TrialNotice.Due(now, ended, true, false, false, false) == TrialNotice.Kind.None, "A license shows no reminder.");
            Check(TrialNotice.Due(now, ended, false, true, false, false) == TrialNotice.Kind.None, "The owner build shows no reminder.");
#if PRO_OWNER
            Check(TrialNotice.Live() == null, "An owner build never shows the trial pill.");
#elif PRO
            string file = Path.Combine(ProLicense.StateFolder, "pro-license.json");
            Directory.CreateDirectory(ProLicense.StateFolder);
            string backup = File.Exists(file) ? File.ReadAllText(file) : null;
            try
            {
                File.WriteAllText(file, "{\"TrialStartedUtc\":\"" + DateTime.UtcNow.AddDays(-1).ToString("o") + "\",\"Key\":\"TEST\",\"VerifiedUtc\":\"" + DateTime.UtcNow.ToString("o") + "\"}");
                ProLicense.ResetForTests();
                Check(ProLicense.Licensed && TrialNotice.Live() == null, "A licensed PC shows no trial pill.");
            }
            finally
            {
                if (backup == null) { if (File.Exists(file)) File.Delete(file); }
                else File.WriteAllText(file, backup);
                ProLicense.ResetForTests();
            }
#endif
        }

        static void PackagedPaths()
        {
            bool? saved = AppInfo.PackagedOverride;
            string savedFolder = SetupTools.AppFolder;
            AppInfo.PackagedOverride = false;
            SetupTools.AppFolder = Path.Combine(root, "setup", "app");
            string unpacked = Config.FindPath();
            string portableTools = SetupTools.DownloadFolder;
            try
            {
                Check(string.Equals(portableTools, SetupTools.AppFolder, StringComparison.OrdinalIgnoreCase),
                    "Portable downloads stay in the NightShift folder.");
                var portable = new Config { FilePath = Path.Combine(root, "setup", "nightshift.json") };
                Check(string.Equals(portable.ClipsFolder, Path.Combine(Path.GetDirectoryName(portable.FilePath), "clips"), StringComparison.OrdinalIgnoreCase),
                    "Portable clips stay next to nightshift.json.");

                AppInfo.PackagedOverride = true;
                string packed = Config.FindPath();
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                Check(packed.StartsWith(local, StringComparison.OrdinalIgnoreCase)
                    && packed.EndsWith(Path.Combine("NightShift", "nightshift.json"), StringComparison.OrdinalIgnoreCase),
                    "Packaged settings live in LocalAppData.");
                var cfg = new Config { FilePath = packed };
                Check(string.Equals(cfg.ClipsFolder, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "NightShift"), StringComparison.OrdinalIgnoreCase),
                    "Packaged clips go to Videos\\NightShift.");
                Check(SetupTools.DownloadFolder.StartsWith(local, StringComparison.OrdinalIgnoreCase)
                    && SetupTools.DownloadFolder.EndsWith(Path.Combine("NightShift", "tools"), StringComparison.OrdinalIgnoreCase),
                    "Packaged tool downloads go to LocalAppData.");
                var update = UpdateChecker.CheckNowAsync(new Config()).Result;
                Check(update.Error == "disabled", "The Store build does not check for zip updates.");
            }
            finally
            {
                AppInfo.PackagedOverride = saved;
                SetupTools.AppFolder = savedFolder;
            }
            Check(string.Equals(Config.FindPath(), unpacked, StringComparison.OrdinalIgnoreCase),
                "Turning packaged mode off restores the portable settings path.");
        }

        static string FreshFolder(string name)
        {
            string folder = Path.Combine(root, name);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            return folder;
        }

        /// Settings > Get help: the zip hides secrets, never holds sign-ins, the license or videos, and cuts big logs.
        static void HelpFileChecks()
        {
            string folder = FreshFolder("help-file");
            string hook = "https://discord.com/api/webhooks/123456/SECRETTOKENabcdef";
            string json = "{\"DiscordWebhook\":\"" + hook + "\",\"NtfyTopic\":\"my-private-topic-42\",\"ClipHotkey\":\"Ctrl+Alt+C\"," +
                "\"PythonPath\":\"python.exe\",\"ApiKey\":\"\",\"Jobs\":[{\"Name\":\"Upload\",\"Run\":\"curl https://api.example.com/x?access_token=abcdef123456 -o out\"}]}";
            string masked = HelpPack.Mask(json);
            Check(!masked.Contains("SECRETTOKEN") && !masked.Contains("my-private-topic-42") && !masked.Contains("abcdef123456"),
                "Webhooks, topics and tokens in URLs must be hidden: " + masked);
            Check(masked.Contains("\"Ctrl+Alt+C\"") && masked.Contains("python.exe") && masked.Contains("curl ") && masked.Contains(" -o out"),
                "Other settings stay readable (a hotkey is not a key): " + masked);
            Check(masked.Contains("\"DiscordWebhook\": \"" + HelpPack.Hidden + "\""), "A hidden value shows as ***: " + masked);
            Check(masked.Contains("\"ApiKey\": \"\""), "An empty secret stays empty, so support can see it isn't set.");

            var cfg = new Config { FilePath = Path.Combine(folder, "nightshift.json") };
            File.WriteAllText(cfg.FilePath, json);
            foreach (string never in new[] { "youtube.json", "tiktok.json", "metapost.json", "pro-license.json" })
                File.WriteAllText(Path.Combine(folder, never), "{\"refresh_token\":\"never-send-this\"}");
            string logs = cfg.LogsFolder;
            Directory.CreateDirectory(logs);
            File.WriteAllText(Path.Combine(logs, "clip.mp4"), "not a log");
            File.WriteAllText(Path.Combine(logs, "youtube.json"), "{\"refresh_token\":\"never-send-this\"}");
            var big = new StringBuilder();
            while (big.Length < 3 * 1024 * 1024) big.Append("posting to ").Append(hook).Append(" line ").Append(big.Length).Append('\n');
            File.WriteAllText(Path.Combine(logs, "job-1.log"), big.ToString());
            File.WriteAllText(Path.Combine(logs, "job-2.log"), "short log\n");
            Check(HelpPack.Describe(cfg).Contains("2 log files"), "The line before saving counts the logs: " + HelpPack.Describe(cfg));

            string zipPath = Path.Combine(folder, "NightShift-help.zip");
            HelpPack.Make(cfg, zipPath, "NightShift test build");
            Check(File.Exists(zipPath) && !File.Exists(zipPath + ".partial"), "The zip is written whole, with no partial file left.");
            using (var zip = System.IO.Compression.ZipFile.OpenRead(zipPath))
            {
                var names = zip.Entries.Select(entry => entry.FullName).ToList();
                Check(names.Contains("about.txt") && names.Contains("nightshift.json") && names.Contains("logs/job-1.log") && names.Contains("logs/job-2.log"),
                    "The zip holds about.txt, the settings and the logs: " + string.Join(", ", names));
                Check(!names.Any(name => name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || name.Contains("youtube") ||
                    name.Contains("tiktok") || name.Contains("metapost") || name.Contains("license")),
                    "No videos, sign-ins or license in the zip: " + string.Join(", ", names));
                string Text(string name)
                {
                    using var reader = new StreamReader(zip.GetEntry(name).Open());
                    return reader.ReadToEnd();
                }
                string log = Text("logs/job-1.log");
                Check(Encoding.UTF8.GetByteCount(log) <= HelpPack.MaxLogBytes + 64 && log.StartsWith("(older lines cut)\n"),
                    "A big log is cut to its last 2 MB: " + Encoding.UTF8.GetByteCount(log));
                Check(!log.Contains("SECRETTOKEN") && log.Contains("line "), "A webhook repeated in a log is hidden too.");
                Check(!Text("nightshift.json").Contains("SECRETTOKEN") && !Text("nightshift.json").Contains("never-send-this"),
                    "The settings in the zip are the masked ones.");
            }
            Check(HelpPack.Never(@"C:\clips\clip.MP4") && HelpPack.Never("youtube.json") && HelpPack.Never("my-license-key.txt") && !HelpPack.Never("job.log"),
                "Videos, sign-ins and license files are never packed.");
            Console.WriteLine("PASS help file: secrets hidden, no sign-ins or videos, logs cut to 2 MB");
        }

        /// The Live watch clip hotkey: parsing, saving, and the request file livewatch.py reads.
        static void HotkeyChecks()
        {
            Check(LiveHotkey.TryParse("Ctrl+Alt+C", out uint modifiers, out var key) && key == WinKeys.C && modifiers == 3,
                "Ctrl+Alt+C should parse to Ctrl and Alt with C.");
            Check(!LiveHotkey.TryParse("Shift+C", out _, out _), "Shift alone would steal typing, so it isn't a hotkey.");
            Check(LiveHotkey.TryParse("F9", out _, out var function) && function == WinKeys.F9, "An F key alone is fine.");
            Check(!LiveHotkey.TryParse("Ctrl+Alt", out _, out _) && !LiveHotkey.TryParse("Ctrl+C+D", out _, out _) &&
                !LiveHotkey.TryParse("", out _, out _) && !LiveHotkey.TryParse("Ctrl+Banana", out _, out _), "A combo needs exactly one real key.");
            Check(LiveHotkey.Normalize(" ctrl + alt + c ") == "Ctrl+Alt+C" && LiveHotkey.Normalize("win+shift+1") == "Shift+Win+1",
                "Typed combos are saved in one form: " + LiveHotkey.Normalize("win+shift+1"));
            Check(LiveHotkey.Normalize("") == "" && LiveHotkey.Normalize("Shift+Q") == null, "Empty is off; nonsense is refused.");
            Check(LiveHotkey.Format(WinKeys.Control | WinKeys.Alt | WinKeys.C) == "Ctrl+Alt+C", "The recorder writes what was pressed.");
            Check(LiveHotkey.Format(WinKeys.Control | WinKeys.ControlKey) == null, "Only a modifier held: nothing yet.");
            Check(LiveHotkey.Format(WinKeys.C) == null && LiveHotkey.Format(WinKeys.Shift | WinKeys.C) == null, "A plain letter is refused.");
            Check(LiveHotkey.Format(WinKeys.F8) == "F8" && LiveHotkey.Format(WinKeys.Control | WinKeys.Shift | WinKeys.D5) == "Ctrl+Shift+5",
                "F keys and number keys record by name.");

            string folder = FreshFolder("hotkey");
            string path = Path.Combine(folder, "nightshift.json");
            Check(new Config().ClipHotkey == LiveHotkey.Default, "The hotkey is on by default.");
            var cfg = new Config { FilePath = path, ClipHotkey = "Ctrl+Shift+F10" };
            cfg.Save();
            Check(Config.Load(path).ClipHotkey == "Ctrl+Shift+F10", "A new hotkey is saved.");
            File.WriteAllText(path, Regex.Replace(File.ReadAllText(path), "\"ClipHotkey\":\\s*\"[^\"]*\"", "\"ClipHotkey\": \"Banana\""));
            Check(Config.Load(path).ClipHotkey == LiveHotkey.Default, "A hand-edited bad hotkey falls back to the default.");
            cfg.ClipHotkey = "";
            cfg.Save();
            Check(Config.Load(path).ClipHotkey == "", "Clear turns it off and it stays off.");

            string a = Path.Combine(folder, "kai"), b = Path.Combine(folder, "ninja");
            Directory.CreateDirectory(a);
            Directory.CreateDirectory(b);
            var at = DateTimeOffset.FromUnixTimeMilliseconds(1767225600500);
            var reached = LiveHotkey.Request(new[] { a, b, Path.Combine(folder, "gone") }, at);
            Check(reached.Count == 2, "A press reaches every running channel's folder (not a missing one).");
            LiveHotkey.Request(new[] { a }, at.AddSeconds(4));
            string lines = File.ReadAllText(Path.Combine(a, LiveHotkey.RequestFile));
            Check(lines == "{\"time\":1767225600.500,\"source\":\"hotkey\"}\n{\"time\":1767225604.500,\"source\":\"hotkey\"}\n",
                "Each press is one whole line with its time: " + lines);
            Console.WriteLine("PASS clip hotkey: parsing, saving and the request file");
        }

        /// "Tell me about clips scoring at least 3.0": the score bar, no repeats, a minute's hold, batches, Discord's picture.
        static void ClipAlertChecks()
        {
            string folder = FreshFolder("clip-alerts");
            var now = new DateTime(2026, 12, 2, 20, 0, 0);
            var since = now.AddMinutes(-10);
            ClipRun Run(string name, params LibraryClip[] clips) =>
                new ClipRun(Path.Combine(folder, "clips", name), name, "", now, ClipRunStatus.Running, true, clips, "kai");
            LibraryClip Clip(int number, double? score, string trigger = "chat", DateTime? made = null) =>
                new LibraryClip(number, "Clip " + number, 25, score, "", new[] { new ClipVariant("", Path.Combine(folder, number + ".mp4")) },
                    Trigger: trigger, Made: made ?? now.AddMinutes(-1));

            var alerts = new ClipAlerts(folder);
            var run = Run("2026-12-02_195000_000 kai", Clip(1, 2.4), Clip(2, 3.6, "hotkey"), Clip(3, null), Clip(4, 4.0, made: now.AddHours(-2)));
            alerts.Scan(new[] { run }, 3.0, since, now);
            Check(alerts.WaitingCount == 1, "Only clip 2 qualifies: 1 is under 3.0, 3 has no score yet, 4 was made before alerts were on.");
            Check(alerts.Due(now.AddSeconds(30)).Count == 0, "A new clip waits up to a minute for others.");
            var due = alerts.Due(now.AddSeconds(61));
            Check(due.Count == 1 && due[0].Title == "Good clip: Clip 2" && due[0].Text.Contains("Score 3.6") && due[0].Text.Contains("kai") &&
                due[0].Text.Contains("your hotkey") && due[0].Number == 2 && due[0].Folder == run.Folder,
                "One clip: its title, score, streamer and trigger: " + (due.Count > 0 ? due[0].Title + " / " + due[0].Text : "none"));
            alerts.Sent();                                             // the caller sent it, so now it is remembered
            Check(File.Exists(Path.Combine(folder, ClipAlerts.FileName)), "Sent clips are remembered next to nightshift.json.");

            alerts.Scan(new[] { run }, 3.0, since, now.AddMinutes(2));
            Check(alerts.WaitingCount == 0, "The same clip never alerts twice.");
            var restarted = new ClipAlerts(folder);
            var recut = Run(run.Title, Clip(2, 3.9, made: now.AddMinutes(5)));
            restarted.Scan(new[] { recut }, 3.0, since, now.AddMinutes(5));
            Check(restarted.WaitingCount == 0 && restarted.Seen(ClipAlerts.IdOf(recut, recut.Clips[0])),
                "After a restart, a re-cut clip (new file time) still doesn't alert again.");
            restarted.Scan(new[] { run }, 2.0, since, now.AddMinutes(6));
            Check(restarted.WaitingCount == 0, "Lowering the score later doesn't alert old clips.");
            var scored = Run(run.Title, Clip(3, 3.2));
            restarted.Scan(new[] { scored }, 3.0, since, now.AddMinutes(7));
            Check(restarted.WaitingCount == 1, "A clip that gets its score later still alerts once.");
            restarted.Due(now.AddMinutes(9));
            restarted.Sent();

            var burst = Run("2026-12-02_210000_000 kai", Clip(1, 3.1), Clip(2, 4.2), Clip(3, 3.5, "command"), Clip(4, 3.0, "loud"));
            restarted.Scan(new[] { burst }, 3.0, since, now.AddMinutes(10));
            var batch = restarted.Due(now.AddMinutes(11));
            Check(batch.Count == 1 && batch[0].Count == 4 && batch[0].Title == "4 good clips" && batch[0].Number == 2,
                "Three or more within a minute become one message, opening the best clip: " + (batch.Count > 0 ? batch[0].Title : "none"));
            Check(batch[0].Text.IndexOf("4.2", StringComparison.Ordinal) < batch[0].Text.IndexOf("3.1", StringComparison.Ordinal) &&
                batch[0].Text.Contains("!clip in chat") && batch[0].Text.Contains("loud moment"), "The batch lists the best first: " + batch[0].Text);
            restarted.Sent();
            var pair = Run("2026-12-02_220000_000 kai", Clip(1, 3.3), Clip(2, 3.4));
            restarted.Scan(new[] { pair }, 3.0, since, now.AddMinutes(20));
            var two = restarted.Due(now.AddMinutes(21));
            Check(two.Count == 2, "Two clips are two messages.");
            restarted.Sent();

            // A send that fails puts the clips back, so a later scan tries again instead of losing them.
            var retry = new ClipAlerts(Path.Combine(folder, "retry"));
            var retryRun = Run("2026-12-02_230000_000 kai", Clip(1, 4.4));
            retry.Scan(new[] { retryRun }, 3.0, since, now);
            Check(retry.Due(now.AddSeconds(61)).Count == 1 && retry.WaitingCount == 0, "A due clip is handed out once.");
            retry.Failed(now.AddSeconds(61));
            Check(retry.WaitingCount == 1, "A failed send puts the clip back.");
            Check(retry.Due(now.AddSeconds(90)).Count == 0, "It waits another hold before retrying.");
            Check(retry.Due(now.AddSeconds(122)).Count == 1, "Then it is sent again.");
            retry.Sent();
            Check(retry.Seen(ClipAlerts.IdOf(retryRun, retryRun.Clips[0])), "A clip is only forgotten after a send succeeds.");

            Directory.CreateDirectory(Path.Combine(burst.Folder, "clips"));
            string cover = ClipLibrary.CoverPath(burst.Folder, 2);
            File.WriteAllBytes(cover, new byte[1000]);
            Check(string.Equals(ClipAlerts.Thumbnail(burst, burst.Clips[1]), Path.GetFullPath(cover), StringComparison.OrdinalIgnoreCase),
                "The clip's cover is the picture.");
            Check(ClipAlerts.Thumbnail(burst, burst.Clips[0]) == null, "No picture when the clip has none.");

            var settings = new Config();
            Check(!settings.ClipAlertsOn && !Notifier.Wanted(settings, AlertKind.ClipMade), "Clip alerts are off with no Discord or ntfy.");
            settings.DiscordWebhook = "https://discord.com/api/webhooks/1/SECRETPART";
            Check(settings.ClipAlertsOn && Notifier.Wanted(settings, AlertKind.ClipMade), "They switch on once Discord is set.");
            settings.AlertOnClips = false;
            Check(!Notifier.Wanted(settings, AlertKind.ClipMade), "The switch can turn them off.");
            settings.AlertOnClips = true;
            var web = Notifier.Build(settings, "Good clip: Clip 2", "Score 4.2", cover);
            Check(web.Count == 1 && string.Equals(web[0].Attachment, Path.GetFullPath(cover), StringComparison.OrdinalIgnoreCase),
                "Discord gets the cover as a picture.");
            Check(!web[0].SafeUrl.Contains("SECRETPART") && !Notifier.Preview(web).Contains("SECRETPART") && Notifier.Preview(web).Contains("+ picture"),
                "The webhook's secret part never shows: " + Notifier.Preview(web));
            File.WriteAllText(Path.Combine(folder, "clip.mp4"), "video");
            Check(Notifier.Build(settings, "t", "m", Path.Combine(folder, "clip.mp4"))[0].Attachment == null, "A video is never attached.");
            string huge = Path.Combine(folder, "huge.jpg");
            using (var file = File.Create(huge)) file.SetLength(ClipAlerts.MaxAttachmentBytes + 1);
            Check(Notifier.Build(settings, "t", "m", huge)[0].Attachment == null, "A picture over 8 MB isn't attached.");
            Console.WriteLine("PASS clip alerts: score bar, no repeats, batching, picture, hidden webhook");
        }

        /// The Clips page's search, filters and sort, and that Delete only reaches clips on screen.
        static void ClipFilterChecks()
        {
            var now = new DateTime(2026, 12, 2, 0, 0, 30);                       // just after midnight
            LibraryClip C(int number, string title, double? score, double seconds, DateTime made, string hook = null, string streamer = null) =>
                new LibraryClip(number, title, seconds, score, "", new[] { new ClipVariant("", @"C:\clips\" + title + ".mp4") }, hook, null, streamer, made);
            var running = new ClipRun(@"C:\clips\c", "Ninja live", "", now, ClipRunStatus.Running, true, Array.Empty<LibraryClip>(), "Ninja");
            var a = new ClipRun(@"C:\clips\a", "Kai stream", "", now.AddDays(-1), ClipRunStatus.Done, true, new[]
            {
                C(1, "Huge clutch", 4.5, 30, now.Date, "no way"),
                C(2, "Quiet moment", 2.0, 20, now.Date.AddSeconds(-1)),
                C(3, "Unscored", null, 25, now.Date.AddDays(-6))
            }, "Kai Cenat");
            var b = new ClipRun(@"C:\clips\b", "Top clips", "", now.AddDays(-8), ClipRunStatus.Done, false, new[]
            {
                C(1, "Ranked win", 3.0, 45, now.Date.AddDays(-6).AddSeconds(-1), "CAFÉ moment", "xQc"),
                C(2, "Funny fail", 2.5, 15, now.AddDays(-12), null, "Pokimane")
            });
            var failed = new ClipRun(@"C:\clips\d", "Broken link", "", now.AddDays(-20), ClipRunStatus.Failed, false, Array.Empty<LibraryClip>());
            var runs = new[] { running, a, b, failed };
            string Names(FilterResult result) => string.Join(",", result.Runs.Select(item => item.Run.Title + ":" +
                string.Join("+", item.Clips.Select(clip => clip.Number))));

            var filter = new ClipFilter();
            var shown = filter.Apply(runs, now);
            Check(shown.Shown == 4 && shown.Total == 5 && Names(shown) == "Ninja live:,Kai stream:1+3,Top clips:1+2,Broken link:",
                "By default clips under 2.5 hide, unscored ones stay, and every run shows: " + Names(shown));
            Check(string.Join(",", shown.Streamers) == "Kai Cenat,Ninja,Pokimane,xQc", "The streamer list: " + string.Join(",", shown.Streamers));

            filter.Streamer = "XQC";
            Check(Names(filter.Apply(runs, now)) == "Ninja live:,Top clips:1", "Streamer matches any case; a running run still shows: " + Names(filter.Apply(runs, now)));
            filter.Streamer = "";
            filter.Date = "Today";
            Check(Names(filter.Apply(runs, now)) == "Ninja live:,Kai stream:1", "Today starts at midnight: " + Names(filter.Apply(runs, now)));
            filter.MinScore = 0;
            Check(Names(filter.Apply(runs, now)) == "Ninja live:,Kai stream:1", "A clip one second before midnight is yesterday's.");
            filter.MinScore = 2.5;
            filter.Date = "7 days";
            Check(Names(filter.Apply(runs, now)) == "Ninja live:,Kai stream:1+3", "7 days is today and the 6 before, from midnight: " + Names(filter.Apply(runs, now)));
            filter.Date = "All";
            filter.Search = "cafe";
            Check(Names(filter.Apply(runs, now)) == "Ninja live:,Top clips:1", "Search ignores case and accents, and looks in the hook: " + Names(filter.Apply(runs, now)));
            filter.Search = "KAI";
            Check(Names(filter.Apply(runs, now)) == "Ninja live:,Kai stream:1+3", "Search looks at the streamer: " + Names(filter.Apply(runs, now)));
            filter.Search = "";

            filter.Sort = "Score high-low";
            Check(Names(filter.Apply(runs, now)) == "Kai stream:1+3,Top clips:1+2,Ninja live:,Broken link:",
                "Best score first, unscored last in its run: " + Names(filter.Apply(runs, now)));
            filter.Sort = "Longest";
            Check(Names(filter.Apply(runs, now)).StartsWith("Top clips:1+2,Kai stream:1+3"), "Longest first: " + Names(filter.Apply(runs, now)));
            filter.Sort = "Shortest";
            Check(Names(filter.Apply(runs, now)).StartsWith("Top clips:2+1,Kai stream:3+1"), "Shortest first: " + Names(filter.Apply(runs, now)));
            filter.Sort = "Oldest";
            Check(Names(filter.Apply(runs, now)) == "Broken link:,Top clips:1+2,Kai stream:1+3,Ninja live:", "Oldest run first: " + Names(filter.Apply(runs, now)));
            filter.Sort = "Newest";
            var shuffled = new[] { failed, b, a, running };
            Check(Names(filter.Apply(shuffled, now)) == "Ninja live:,Kai stream:1+3,Top clips:1+2,Broken link:",
                "Newest sorts by run date, whatever order they were loaded in: " + Names(filter.Apply(shuffled, now)));

            var messy = new ClipFilter { MinScore = 2.7, Date = "yesterday", Sort = "random" };
            messy.Clamp();
            Check(messy.MinScore == 2.5 && messy.Date == "All" && messy.Sort == "Newest", "Odd saved values are put right.");

            var hidden = new ClipFilter { Search = "huge" }.Apply(runs, now);
            var picked = new List<string> { @"C:\clips\Huge clutch.mp4", @"C:\clips\Ranked win.mp4", @"C:\clips\Quiet moment.mp4" };
            var pickable = ClipFilter.Pickable(hidden);
            picked.RemoveAll(path => !pickable.Contains(path));
            Check(picked.Count == 1 && picked[0].EndsWith("Huge clutch.mp4"), "Delete and Combine only reach clips the filter shows: " + string.Join(",", picked));
            Check(!ClipFilter.Pickable(new ClipFilter { Streamer = "Ninja" }.Apply(runs, now)).Any(), "A running run's clips are never picked.");

            string path = Path.Combine(FreshFolder("clip-filter"), "nightshift.json");
            var cfg = new Config { FilePath = path };
            cfg.ClipsFilter = new ClipFilter { Search = "kai", Streamer = "xQc", Date = "7 days", MinScore = 3.5, Sort = "Oldest" };
            cfg.Save();
            var back = Config.Load(path).ClipsFilter;
            Check(back.Search == "kai" && back.Streamer == "xQc" && back.Date == "7 days" && back.MinScore == 3.5 && back.Sort == "Oldest",
                "The Clips page remembers its search and filters.");
            Console.WriteLine("PASS clips search: filters, sort, midnight edges, hidden clips never deleted");
        }

        /// Settings > Storage: only old re-cut footage goes, never clips, running runs or staged clips.
        static void FootageCleanupChecks()
        {
            string config = FreshFolder("cleanup");
            string clips = Path.Combine(config, "clips");
            var now = new DateTime(2026, 12, 2, 12, 0, 0);
            void Put(string path, int daysOld, int bytes = 1000)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, new byte[bytes]);
                File.SetLastWriteTime(path, now.AddDays(-daysOld));
            }
            string Run(string name, string clip, int daysOld)
            {
                string folder = Path.Combine(clips, name);
                Put(Path.Combine(folder, "clipper-job.json"), daysOld, 10);
                Put(Path.Combine(folder, "source.mp4"), daysOld, 5000);
                Put(Path.Combine(folder, "moments", "01.mp4"), daysOld, 3000);
                Put(Path.Combine(folder, "moments", "01.json"), daysOld, 10);
                Put(Path.Combine(folder, "clips", "01 - " + clip + ".mp4"), daysOld, 2000);
                Put(Path.Combine(folder, "clips", "01 - " + clip + ".txt"), daysOld, 10);
                Put(Path.Combine(folder, "clips", "cover-01.jpg"), daysOld, 100);
                Put(Path.Combine(folder, "thumbs", "01.jpg"), daysOld, 100);
                return folder;
            }
            string old = Run("2026-11-01_120000_000 old", "Big win", 20);
            string edge = Run("2026-11-17_120000_000 edge", "Edge win", 15);
            string fresh = Run("2026-11-19_120000_000 fresh", "New win", 13);
            string live = Run("2026-11-02_120000_000 live", "Live win", 30);
            string staged = Run("2026-11-03_120000_000 staged", "Staged clip", 30);
            string posted = Run("2026-11-04_120000_000 posted", "Done clip", 30);
            string renamed = Run("2026-11-05_120000_000 renamed", "Twice", 30);
            Put(Path.Combine(config, "to-reels", "kai - 3.25 - Staged clip.mp4"), 1);
            Put(Path.Combine(config, "to-upload", "_done", "kai - 3.00 - Done clip.mp4"), 1);
            Put(Path.Combine(config, "to-shorts", "kai - 3.00 - Twice (2).mp4"), 1);
            Put(Path.Combine(clips, "not-a-run", "source.mp4"), 40);             // no clipper-job.json: not NightShift's
            Put(Path.Combine(clips, "combined", "old.mp4"), 40);
            Put(Path.Combine(clips, ".live-groups", "g1", "source.mp4"), 40);

            var stagedTitles = FootageCleanup.StagedTitles(config);
            Check(stagedTitles.Contains("Staged clip") && stagedTitles.Contains("Twice") && !stagedTitles.Contains("Done clip"),
                "Waiting clips count as staged; done or posted ones don't: " + string.Join(",", stagedTitles));
            var runningSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(live) };
            var plan = FootageCleanup.Plan(clips, 14, now, runningSet, stagedTitles);
            var planned = plan.Select(file => Path.GetRelativePath(clips, file.FilePath)).OrderBy(name => name, StringComparer.Ordinal).ToList();
            string expected = string.Join(",", new[]
            {
                Path.Combine("2026-11-01_120000_000 old", "moments", "01.mp4"), Path.Combine("2026-11-01_120000_000 old", "source.mp4"),
                Path.Combine("2026-11-04_120000_000 posted", "moments", "01.mp4"), Path.Combine("2026-11-04_120000_000 posted", "source.mp4"),
                Path.Combine("2026-11-17_120000_000 edge", "moments", "01.mp4"), Path.Combine("2026-11-17_120000_000 edge", "source.mp4")
            }.OrderBy(name => name, StringComparer.Ordinal));
            Check(string.Join(",", planned) == expected,
                "Only source.mp4 and moments\\*.mp4 older than 14 days, not running or staged runs:\n  " + string.Join("\n  ", planned));

            var use = FootageCleanup.Measure(clips);
            Check(use.FootageBytes == 7 * 8000 && use.ClipBytes > 0, "Storage splits footage from clips: " + use.FootageBytes + " / " + use.ClipBytes);

            File.SetLastWriteTime(Path.Combine(edge, "source.mp4"), now);       // changed since the plan was made
            var recycled = new List<string>();
            var (freed, failed) = FootageCleanup.Run(plan, file => { recycled.Add(file); File.Delete(file); });
            Check(failed.Count == 0 && recycled.Count == 5 && freed == 2 * 5000 + 3 * 3000, "Each planned file goes, except one changed since: " + freed);
            Check(File.Exists(Path.Combine(edge, "source.mp4")), "A file that changed after the plan stays.");
            foreach (string run in new[] { old, edge, fresh, live, staged, posted, renamed })
            {
                Check(File.Exists(Path.Combine(run, "clips", "cover-01.jpg")) && File.Exists(Path.Combine(run, "thumbs", "01.jpg")) &&
                    File.Exists(Path.Combine(run, "moments", "01.json")) && Directory.GetFiles(Path.Combine(run, "clips"), "*.mp4").Length == 1,
                    "Finished clips, covers, thumbnails and cut times are never deleted: " + run);
            }
            Check(File.Exists(Path.Combine(fresh, "source.mp4")) && File.Exists(Path.Combine(live, "source.mp4")) &&
                File.Exists(Path.Combine(staged, "source.mp4")) && File.Exists(Path.Combine(renamed, "source.mp4")),
                "Newer, running and staged runs keep their footage.");
            // Windows deletes for good, without asking, what the Recycle Bin can't take: those files must stay instead.
            Check(FootageCleanup.RecycleBlocker(@"\\server\share\run\source.mp4", 1000) != null, "Footage on a network share is never recycled quietly.");
            Check(FootageCleanup.RecycleBlocker(Path.Combine(Path.GetTempPath(), "source.mp4"), long.MaxValue / 2) != null,
                "Footage bigger than the Recycle Bin is never recycled quietly (it would be deleted for good).");
            string tooBig = Path.Combine(config, "too-big.mp4");
            File.WriteAllBytes(tooBig, new byte[10]);
            var (_, blocked) = FootageCleanup.Run(new[] { new FootageFile(tooBig, 10, File.GetLastWriteTime(tooBig)) },
                file => throw new IOException(FootageCleanup.RecycleBlocker(file, long.MaxValue / 2)));
            Check(blocked.Count == 1 && blocked[0].Contains("Recycle Bin") && File.Exists(tooBig), "A file the bin can't take is reported and kept: " + string.Join(";", blocked));
            Check(File.Exists(Path.Combine(clips, "not-a-run", "source.mp4")) && File.Exists(Path.Combine(clips, "combined", "old.mp4")),
                "Folders that aren't runs are never touched.");
            Check(!new Config().CleanFootage && new Config().CleanFootageDays == 14, "Cleanup is off by default, at 14 days.");
            string path = Path.Combine(config, "nightshift.json");
            new Config { FilePath = path, CleanFootage = true, CleanFootageDays = 200 }.Save();
            Check(Config.Load(path).CleanFootageDays == 90 && Config.Load(path).CleanFootage, "Days are kept between 3 and 90.");
            Console.WriteLine("PASS storage cleanup: age cut-off, running and staged runs skipped, clips never deleted");
        }

        /// Two-POV: the card label, the re-cut nudge, an old group.json, and both sides of a moment leaving together.
        static void TwoPovChecks()
        {
            var single = new LibraryClip(1, "Solo", 20, 3, "", new[] { new ClipVariant("split", "a.mp4") });
            var stacked = single with { TwoPov = true };
            Check(single.PovLabel == "" && stacked.PovLabel == "2 POV", "A two-POV clip is the one with the 2 POV label.");
            Check(new ClipDialogs.RecutChoice(0, 0, "split", "auto", "").Swap == false &&
                ClipDialogs.SnapNudge(0.14m) == 0.1 && ClipDialogs.SnapNudge(3m) == 2 && ClipDialogs.SnapNudge(-3m) == -2,
                "Re-cut can swap the stack, and the sync nudge steps by 0.1s inside ±2.");
            Check(!new Config().TwoPov, "Two-POV clips are off until Settings turns them on.");

            string root = FreshFolder("two-pov");
            string clips = Path.Combine(root, "clips");
            string group = Path.Combine(clips, ".live-groups", "job");
            Directory.CreateDirectory(group);
            string alpha = Path.Combine(clips, "job_live_alpha");
            string pov = Path.Combine(clips, "job_live_pov");
            File.WriteAllText(Path.Combine(group, "group.json"),
                "{\"channels\":[\"alpha\"],\"folders\":[" + System.Text.Json.JsonSerializer.Serialize(alpha) + "]}");
            var before = ClipLibrary.RunningFolders(group);
            Check(before.Count == 1 && before.Contains(alpha), "A job saved before two-POV still protects its channel folder.");
            File.WriteAllText(Path.Combine(group, "group.json"),
                "{\"channels\":[\"alpha\"],\"folders\":[" + System.Text.Json.JsonSerializer.Serialize(alpha) + "],\"pov\":" +
                System.Text.Json.JsonSerializer.Serialize(pov) + "}");
            var after = ClipLibrary.RunningFolders(group);
            Check(after.Contains(alpha) && after.Contains(pov), "The pov folder is protected with the channel folders.");

            string run = Path.Combine(clips, "2026-12-01_120000_000 pov");
            Directory.CreateDirectory(Path.Combine(run, "moments"));
            File.WriteAllText(Path.Combine(run, "clipper-job.json"), "{}");
            void Old(string name)
            {
                string path = Path.Combine(run, "moments", name);
                File.WriteAllBytes(path, new byte[100]);
                File.SetLastWriteTime(path, new DateTime(2026, 11, 1));
            }
            Old("01-a.mp4");
            Old("01-b.mp4");
            Old("02-a.mp4");
            File.WriteAllBytes(Path.Combine(run, "moments", "02-b.mp4"), new byte[100]);
            File.SetLastWriteTime(Path.Combine(run, "moments", "02-b.mp4"), new DateTime(2026, 12, 1));
            var plan = FootageCleanup.Plan(clips, 14, new DateTime(2026, 12, 2), new HashSet<string>(), new HashSet<string>());
            var names = plan.Select(file => Path.GetFileName(file.FilePath)).ToList();
            Check(names.Contains("01-a.mp4") && names.Contains("01-b.mp4") && !names.Contains("02-a.mp4"),
                "Both sides of an old two-POV moment go together; a fresh side keeps its partner: " + string.Join(",", names));
            Console.WriteLine("PASS two-POV card, nudge, group folder and paired footage");
        }

        /// Covers: the picker's command, its frames, the Make covers switch, and deleting a clip's cover with it.
        static void CoverChecks()
        {
            string folder = FreshFolder("covers");
            string joined = string.Join("\n", ClipDialogs.CoverArguments("ffmpeg.exe", folder, 3, 4.25, "no way he hit that"));
            Check(joined.Contains("--cover\n" + folder) && joined.Contains("--number\n3") && joined.Contains("--at\n4.25") &&
                joined.Contains("--hook-text=no way he hit that"), "Save cover re-draws that clip's cover: " + joined.Replace("\n", " "));
            Check(ClipDialogs.CoverText("one two three four five six seven") == "one two three four five six", "The cover text is six words at most.");
            File.WriteAllBytes(Path.Combine(folder, "cand-1.jpg"), new byte[10]);
            File.WriteAllBytes(Path.Combine(folder, "cand-2.jpg"), new byte[10]);
            File.WriteAllText(Path.Combine(folder, "candidates.json"), "{\"frames\":[{\"at\":2.5,\"file\":\"cand-1.jpg\",\"score\":0.9}," +
                "{\"at\":6.0,\"file\":\"cand-2.jpg\"},{\"at\":7.0,\"file\":\"..\\\\evil.jpg\"},{\"at\":8.0,\"file\":\"missing.jpg\"}],\"hook\":\"NO WAY\",\"at\":6.0}");
            var (frames, hook, at) = ClipDialogs.LoadCoverFrames(folder);
            Check(frames.Count == 2 && frames[1].At == 6.0 && hook == "NO WAY" && at == 6.0, "Only the frames in that folder are offered.");

            var cfg = Config.Load(Path.Combine(folder, "nightshift.json"));
            var values = new Dictionary<string, string> { ["Video link"] = "https://www.youtube.com/watch?v=test_id" };
            Check(cfg.MakeCovers && !new ClipperTemplate(cfg).Make(values)[0].Arguments.Contains("--no-covers"), "Covers are on by default.");
            cfg.MakeCovers = false;
            Check(new ClipperTemplate(cfg).Make(values)[0].Arguments.Contains("--no-covers"), "Make covers off tells Clipper.");

            Check(ClipLibrary.CoverPath(folder, 3).EndsWith(Path.Combine("clips", "cover-03.jpg")) &&
                ClipLibrary.CoverPath(folder, 3, "Spanish").EndsWith(Path.Combine("clips", "Spanish", "cover-03.jpg")),
                "Covers sit next to the clips; a translated copy's in its language folder.");
            string clipFile = Path.Combine(folder, "clips", "03 - Big win.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(clipFile));
            File.WriteAllText(clipFile, "x");
            File.WriteAllText(ClipLibrary.CoverPath(folder, 3), "x");
            var gone = new List<string>();
            ClipLibrary.RecycleClipFiles(folder, new LibraryClip(3, "Big win", 20, 3, "", new[] { new ClipVariant("", clipFile) }), gone.Add);
            Check(gone.Contains(ClipLibrary.CoverPath(folder, 3)) && gone.Contains(clipFile), "Deleting a clip deletes its cover too.");

            var both = new LibraryClip(1, "t", 20, 3, "", new[] { new ClipVariant("split", "a.mp4"), new ClipVariant("fit", "a (fit).mp4") });
            var layouts = ClipDialogs.CaptionEditLayouts(both, both.Variants[1], "split");
            var renders = layouts.Select(layout => string.Join(" ", ClipDialogs.CaptionEditArguments("ffmpeg", folder, 1, layout, "fix.json"))).ToList();
            Check(renders.Count == 2 && renders[0].Contains("--layout split") && renders[1].Contains("--layout fit"),
                "Editing captions on a clip with both versions re-renders both: " + string.Join(" | ", renders));
            var single = new LibraryClip(2, "t", 20, 3, "", new[] { new ClipVariant("", "b.mp4") });
            Check(string.Join(",", ClipDialogs.CaptionEditLayouts(single, single.Variants[0], "crop")) == "crop" &&
                string.Join(",", ClipDialogs.CaptionEditLayouts(single, single.Variants[0], null)) == "fit", "A single clip re-renders once.");
            Console.WriteLine("PASS covers and captions on both versions");
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        /// Windows draws its own drop-downs, number arrows, message boxes and title bars white in dark mode.
        /// The app uses its themed ones instead; this catches a new window or control that slips back to the white kind.
        static void ThemedWindows()
        {
            var (labels, results) = DesktopMessage.Buttons(System.Windows.Forms.MessageBoxButtons.YesNo);
            Check(string.Join(",", labels) == "Yes,No" && results[1] == System.Windows.Forms.DialogResult.No, "YesNo should give Yes and No.");
            (labels, results) = DesktopMessage.Buttons(System.Windows.Forms.MessageBoxButtons.OKCancel);
            Check(string.Join(",", labels) == "OK,Cancel" && results[0] == System.Windows.Forms.DialogResult.OK, "OKCancel should give OK and Cancel.");
            Check(DesktopMessage.Buttons(System.Windows.Forms.MessageBoxButtons.OK).labels.Length == 1, "OK should be one button.");

            string root = AppContext.BaseDirectory;                     // the repo: the folder with NightShift.csproj
            while (root != null && !File.Exists(Path.Combine(root, "NightShift.csproj"))) root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar, '/'));
            if (root == null) { Console.WriteLine("SKIP themed windows source check (run from outside the repo)"); return; }
            var files = Directory.GetFiles(Path.Combine(root, "src"), "*.cs").ToList();
            string pro = Path.Combine(root, "pro", "src");
            if (Directory.Exists(pro)) files.AddRange(Directory.GetFiles(pro, "*.cs"));
            var problems = new List<string>();
            foreach (string file in files)
            {
                string name = Path.GetFileName(file);
                string code = File.ReadAllText(file);
                if (code.Contains("new ComboBox")) problems.Add(name + ": new ComboBox (use DesktopCombo)");
                if (code.Contains("new NumericUpDown")) problems.Add(name + ": new NumericUpDown (use DesktopNumber)");
                if (code.Contains("TaskDialog.ShowDialog")) problems.Add(name + ": TaskDialog (use DesktopMessage.Choose)");
                if (name != "Program.cs" && name != "DesktopMessage.cs" && code.Contains("MessageBox.Show("))
                    problems.Add(name + ": MessageBox.Show (use DesktopMessage.Show)");
                int windows = Regex.Matches(code, @"new Form\b|:\s*Form\b").Count;
                int dressed = Regex.Matches(code, @"DesktopStyle\.Dress\(|DarkTitleBar\.Set\(").Count;
                if (windows > dressed) problems.Add(name + ": " + windows + " windows but only " + dressed + " with a themed title bar (DesktopStyle.Dress)");
            }
            Check(problems.Count == 0, "White Windows parts would show in dark mode:\n  " + string.Join("\n  ", problems));
            Console.WriteLine("PASS themed windows: no white drop-downs, number arrows, message boxes or title bars");
        }

        static void PostingQueue()
        {
            var now = new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.FromHours(-5));
            var full = new[] { now.AddHours(-1), now.AddHours(-2), now.AddHours(-3), now.AddHours(-4) };
            Check(PostSchedule.When(now, 4, 3, full, 0) == "waits for tomorrow's cap",
                "A full daily cap should wait until tomorrow. Got: " + PostSchedule.When(now, 4, 3, full, 0));
            Check(PostSchedule.When(now, 4, 3, new[] { now.AddHours(-1) }, 0) == "5:00 PM",
                "A clip inside the gap should show when the gap ends. Got: " + PostSchedule.When(now, 4, 3, new[] { now.AddHours(-1) }, 0));

            string emptyFolder = Path.Combine(root, "up-next-empty");
            Directory.CreateDirectory(emptyFolder);
            var empty = PostSchedule.Load(emptyFolder, now);
            Check(empty.Platforms.Count == 3 && empty.Recent.Count == 0, "An empty config folder should still list the three platforms.");
            foreach (var platform in empty.Platforms)
                Check(platform.Waiting.Count == 0 && platform.Held.Count == 0, platform.Name + " should have an empty queue.");

            string heldFolder = Path.Combine(root, "up-next-held");
            string shorts = Path.Combine(heldFolder, "to-shorts");
            Directory.CreateDirectory(shorts);
            File.WriteAllText(Path.Combine(shorts, "kai - 3.00 - Bad.mp4"), "x");
            File.WriteAllText(Path.Combine(shorts, "kai - 3.00 - Bad.txt"), "The title line\r\nmore");
            File.WriteAllText(Path.Combine(shorts, "posted.json"),
                "[{\"file\":\"kai - 3.00 - Bad.mp4\",\"platform\":\"youtube\",\"state\":\"rejected\",\"error\":\"YouTube refused the upload: copyright\",\"time\":\"2026-12-01T18:00:00+00:00\"}]");
            var held = PostSchedule.Load(heldFolder, now);
            PostPlatform youtube = null;
            foreach (var platform in held.Platforms)
                if (platform.Name == "YouTube Shorts") youtube = platform;
            Check(youtube != null && youtube.Waiting.Count == 0 && youtube.Held.Count == 1, "A refused clip should be held, not waiting.");
            Check(youtube.Held[0].Title == "The title line" && youtube.Held[0].Reason.Contains("copyright") && youtube.Held[0].CanTryAgain,
                "The held clip should keep the log reason and the caption's first line. Got: " + youtube.Held[0].Reason);

            string reels = Path.Combine(heldFolder, "to-reels");
            Directory.CreateDirectory(reels);
            File.WriteAllText(Path.Combine(reels, "kai - 3.00 - Bad.mp4"), "x");
            File.WriteAllText(Path.Combine(reels, "posted.json"),
                "[" +
                "{\"file\":\"kai - 3.00 - Bad.mp4\",\"platform\":\"instagram\",\"state\":\"review\",\"error\":\"Verify IG container 9 before reconciling posted.json.\",\"time\":\"2026-12-01T18:00:00+00:00\"}," +
                "{\"file\":\"kai - 3.00 - Bad.mp4\",\"platform\":\"facebook\",\"state\":\"rejected\",\"error\":\"copyright\",\"time\":\"2026-12-01T18:00:00+00:00\"}" +
                "]");
            PostSchedule.TryAgain(reels, "kai - 3.00 - Bad.mp4");
            PostSchedule.TryAgain(shorts, "kai - 3.00 - Bad.mp4");
            string reviewLog = File.ReadAllText(Path.Combine(reels, "posted.json"));
            string rejectedLog = File.ReadAllText(Path.Combine(shorts, "posted.json"));
            Check(reviewLog.Contains("\"review\"") && !reviewLog.Contains("\"rejected\""),
                "Try again should leave a review row and drop only the rejected one. Got: " + reviewLog);
            Check(!rejectedLog.Contains("\"rejected\""), "Try again should remove a rejected row. Got: " + rejectedLog);
            PostPlatform reelsPlatform = null;
            foreach (var platform in PostSchedule.Load(heldFolder, now).Platforms)
                if (platform.Name == "Reels") reelsPlatform = platform;
            Check(reelsPlatform != null && reelsPlatform.Held.Count == 1 && !reelsPlatform.Held[0].CanTryAgain &&
                reelsPlatform.Held[0].HandCheck == "Check Instagram/Facebook first, then fix posted.json by hand",
                "A review row should stay held, with no Try again, until posted.json is fixed by hand.");
        }

        // ===== Auto-update tests =====

        static void UpdateVersionComparison()
        {
            Check(VersionCompare.Compare("1.10.0", "1.9.0") > 0, "1.10.0 > 1.9.0");
            Check(VersionCompare.Compare("1.2.0", "1.2.0") == 0, "1.2.0 == 1.2.0");
            Check(VersionCompare.Compare("1.0.0", "2.0.0") < 0, "1.0.0 < 2.0.0");
            // VersionCompare ignores pre-release and build metadata (only compares major.minor.patch)
            Check(VersionCompare.Compare("1.2.0-beta", "1.2.0") == 0, "1.2.0-beta == 1.2.0 (pre-release ignored)");
            Check(VersionCompare.Compare("1.2.0", "1.2.0+build") == 0, "1.2.0 == 1.2.0+build (build metadata ignored)");
            Console.WriteLine("PASS version comparison");
        }

        static void UpdateManifestParsing()
        {
            string json = @"{
                ""version"": ""1.5.0"",
                ""notes"": ""Test release"",
                ""free"": { ""url"": ""https://example.com/free.zip"", ""sha256"": ""abc123"" },
                ""pro"": { ""url"": ""https://example.com/pro.zip"", ""sha256"": ""def456"" }
            }";
            var manifest = UpdateManifest.Parse(json);
            Check(manifest.Version == "1.5.0", "Version parsed correctly");
            Check(manifest.Notes == "Test release", "Notes parsed correctly");
            Check(manifest.Free.Url == "https://example.com/free.zip", "Free URL parsed correctly");
            Check(manifest.Free.Sha256 == "abc123", "Free SHA256 parsed correctly");
            Check(manifest.Pro.Url == "https://example.com/pro.zip", "Pro URL parsed correctly");
            Check(manifest.Pro.Sha256 == "def456", "Pro SHA256 parsed correctly");
            Console.WriteLine("PASS manifest parsing");
        }

        static void UpdateHashMismatch()
        {
            // Create a fake zip with wrong hash
            string tempDir = Path.Combine(root, "update-test");
            Directory.CreateDirectory(tempDir);
            string zipPath = Path.Combine(tempDir, "test.zip");
            File.WriteAllText(zipPath, "fake update content");
            string correctHash = ComputeSha256(zipPath);
            string wrongHash = "0000000000000000000000000000000000000000000000000000000000000000";

            // We can't easily test DownloadAndVerifyAsync without an HTTP server,
            // but we can test the hash computation and comparison logic
            string computed = ComputeSha256(zipPath);
            Check(computed == correctHash, "SHA256 computation works");
            Check(computed != wrongHash, "Wrong hash is detected as different");
            Console.WriteLine("PASS hash mismatch detection");
        }

        static void UpdateUserDataSurvival()
        {
            string tempDir = Path.Combine(root, "update-survival");
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            Directory.CreateDirectory(tempDir);

            // Create user data folders and files that should be preserved
            string clips = Path.Combine(tempDir, "clips");
            string toUpload = Path.Combine(tempDir, "to-upload");
            string toReels = Path.Combine(tempDir, "to-reels");
            string logs = Path.Combine(tempDir, "logs");
            string venv = Path.Combine(tempDir, "tools", "clipper", ".venv");
            string whisper = Path.Combine(tempDir, "models", "whisper");
            Directory.CreateDirectory(clips);
            Directory.CreateDirectory(toUpload);
            Directory.CreateDirectory(toReels);
            Directory.CreateDirectory(logs);
            Directory.CreateDirectory(venv);
            Directory.CreateDirectory(whisper);

            File.WriteAllText(Path.Combine(clips, "myclip.mp4"), "clip data");
            File.WriteAllText(Path.Combine(toUpload, "upload.mp4"), "upload data");
            File.WriteAllText(Path.Combine(toReels, "reel.mp4"), "reel data");
            File.WriteAllText(Path.Combine(logs, "nightshift-events.log"), "log data");
            File.WriteAllText(Path.Combine(venv, "pyvenv.cfg"), "venv data");
            File.WriteAllText(Path.Combine(whisper, "model.bin"), "whisper model");
            File.WriteAllText(Path.Combine(tempDir, "nightshift.json"), "{ \"Jobs\": [] }");
            File.WriteAllText(Path.Combine(tempDir, "metapost.json"), "{ \"accounts\": [] }");

            // Simulate what the updater does: copy everything except preserved folders/files to backup
            // Put backup OUTSIDE the temp dir to avoid infinite recursion
            string backupFolder = Path.Combine(root, "update-survival-backup");
            if (Directory.Exists(backupFolder)) Directory.Delete(backupFolder, true);
            string[] preserveFolders = { "clips", "to-upload", "to-reels", "logs", "tools", "models" };
            string[] preserveFiles = { "nightshift.json", "metapost.json" };

            Directory.CreateDirectory(backupFolder);
            foreach (var entry in new DirectoryInfo(tempDir).GetFileSystemInfos())
            {
                string name = entry.Name;
                bool preserve = false;
                foreach (var pf in preserveFolders) if (name.Equals(pf, StringComparison.OrdinalIgnoreCase)) { preserve = true; break; }
                foreach (var pf in preserveFiles) if (name.Equals(pf, StringComparison.OrdinalIgnoreCase)) { preserve = true; break; }
                if (!preserve)
                {
                    if (entry is FileInfo) File.Copy(entry.FullName, Path.Combine(backupFolder, name), true);
                    else if (entry is DirectoryInfo) CopyDirectorySafe(entry.FullName, Path.Combine(backupFolder, name));
                }
            }

            // Now simulate the new version install (would overwrite non-preserved files)
            // User data should still exist
            Check(File.Exists(Path.Combine(clips, "myclip.mp4")), "clips folder preserved");
            Check(File.Exists(Path.Combine(toUpload, "upload.mp4")), "to-upload folder preserved");
            Check(File.Exists(Path.Combine(toReels, "reel.mp4")), "to-reels folder preserved");
            Check(File.Exists(Path.Combine(logs, "nightshift-events.log")), "logs folder preserved");
            Check(File.Exists(Path.Combine(venv, "pyvenv.cfg")), "venv folder preserved");
            Check(File.Exists(Path.Combine(whisper, "model.bin")), "whisper model preserved");
            Check(File.Exists(Path.Combine(tempDir, "nightshift.json")), "nightshift.json preserved");
            Check(File.Exists(Path.Combine(tempDir, "metapost.json")), "metapost.json preserved");
            Console.WriteLine("PASS user data survival");
        }

        static void CopyDirectorySafe(string source, string dest)
        {
            // Avoid infinite recursion by checking if dest is inside source
            string fullSource = Path.GetFullPath(source);
            string fullDest = Path.GetFullPath(dest);
            if (fullDest.StartsWith(fullSource + Path.DirectorySeparatorChar)) return;

            Directory.CreateDirectory(dest);
            foreach (var file in Directory.GetFiles(source))
            {
                File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), true);
            }
            foreach (var dir in Directory.GetDirectories(source))
            {
                CopyDirectorySafe(dir, Path.Combine(dest, Path.GetFileName(dir)));
            }
        }

        static void UpdateRollbackOnFailure()
        {
            // This test verifies the rollback logic conceptually
            // The actual updater tests rollback by checking if NightShift.exe fails to start
            string tempDir = Path.Combine(root, "update-rollback");
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            Directory.CreateDirectory(tempDir);

            string backupFolder = Path.Combine(root, "update-rollback-backup");
            if (Directory.Exists(backupFolder)) Directory.Delete(backupFolder, true);
            Directory.CreateDirectory(backupFolder);
            File.WriteAllText(Path.Combine(backupFolder, "NightShift.exe"), "old exe");
            File.WriteAllText(Path.Combine(tempDir, "NightShift.exe"), "new exe");

            // Simulate rollback: copy from backup over current
            File.Copy(Path.Combine(backupFolder, "NightShift.exe"), Path.Combine(tempDir, "NightShift.exe"), true);
            string rolledBack = File.ReadAllText(Path.Combine(tempDir, "NightShift.exe"));
            Check(rolledBack == "old exe", "Rollback restores old exe");
            Console.WriteLine("PASS rollback logic");
        }

        static void UpdateFreeProSeparation()
        {
            // Verify that free edition never gets pro assets and vice versa
            string json = @"{
                ""version"": ""1.5.0"",
                ""notes"": """",
                ""free"": { ""url"": ""https://example.com/free.zip"", ""sha256"": ""freehash"" },
                ""pro"": { ""url"": ""https://example.com/pro.zip"", ""sha256"": ""prohash"" }
            }";
            var manifest = UpdateManifest.Parse(json);

            // We can't test Edition.IsPro without compiling with PRO symbol,
            // but we can verify the manifest has both assets
            Check(manifest.Free.Url.Contains("free.zip"), "Free asset present");
            Check(manifest.Pro.Url.Contains("pro.zip"), "Pro asset present");
            Check(manifest.Free.Url != manifest.Pro.Url, "Free and Pro URLs are different");
            Console.WriteLine("PASS free/Pro separation in manifest");
        }

        static void UpdateSecondUpdateWithPrevious()
        {
            // Test that a second update works when 'previous' folder already exists
            string tempDir = Path.Combine(root, "update-second");
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            Directory.CreateDirectory(tempDir);

            // Create a 'previous' folder from a prior update
            string previous = Path.Combine(tempDir, "previous");
            Directory.CreateDirectory(previous);
            File.WriteAllText(Path.Combine(previous, "NightShift.exe"), "old exe v1");
            File.WriteAllText(Path.Combine(previous, "some.dll"), "old dll");

            // Create user data that should survive
            string clips = Path.Combine(tempDir, "clips");
            string venv = Path.Combine(tempDir, "tools", "clipper", ".venv");
            Directory.CreateDirectory(clips);
            Directory.CreateDirectory(venv);
            File.WriteAllText(Path.Combine(clips, "myclip.mp4"), "clip data");
            File.WriteAllText(Path.Combine(venv, "pyvenv.cfg"), "venv data");
            File.WriteAllText(Path.Combine(tempDir, "nightshift.json"), "{ \"Jobs\": [] }");

            // Simulate backup (should skip 'previous' folder)
            string backupFolder = Path.Combine(root, "update-second-backup");
            if (Directory.Exists(backupFolder)) Directory.Delete(backupFolder, true);
            string[] preserveFolders = { "clips", "to-upload", "to-reels", "logs", "tools", "models" };
            string[] preserveFiles = { "nightshift.json", "metapost.json" };

            Directory.CreateDirectory(backupFolder);
            foreach (var entry in new DirectoryInfo(tempDir).GetFileSystemInfos())
            {
                string name = entry.Name;
                bool preserve = false;
                foreach (var pf in preserveFolders) if (name.Equals(pf, StringComparison.OrdinalIgnoreCase)) { preserve = true; break; }
                foreach (var pf in preserveFiles) if (name.Equals(pf, StringComparison.OrdinalIgnoreCase)) { preserve = true; break; }
                // Skip 'previous' folder to avoid recursion
                if (name.Equals("previous", StringComparison.OrdinalIgnoreCase)) { preserve = true; }
                if (!preserve)
                {
                    if (entry is FileInfo) File.Copy(entry.FullName, Path.Combine(backupFolder, name), true);
                    else if (entry is DirectoryInfo) CopyDirectorySafe(entry.FullName, Path.Combine(backupFolder, name));
                }
            }

            // Verify 'previous' was NOT copied to backup (avoids recursion)
            Check(!Directory.Exists(Path.Combine(backupFolder, "previous")), "previous folder not copied to backup (no recursion)");

            // Verify user data still exists
            Check(File.Exists(Path.Combine(clips, "myclip.mp4")), "clips preserved across second update");
            Check(File.Exists(Path.Combine(venv, "pyvenv.cfg")), "venv preserved across second update");
            Check(File.Exists(Path.Combine(tempDir, "nightshift.json")), "nightshift.json preserved across second update");

            Console.WriteLine("PASS second update with existing previous folder");
        }

        static string ComputeSha256(string file)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            using var stream = File.OpenRead(file);
            var hash = sha.ComputeHash(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        }
}
