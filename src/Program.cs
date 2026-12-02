// Program.cs - where NightShift starts.
using System;                       // basic .NET types
using System.IO;                    // file operations
using System.Threading;             // Mutex (stops a second copy opening)
using System.Windows.Forms;         // windows and buttons

namespace NightShift
{
    static class Program
    {
        static MainForm _mainForm;                    // for crash handler to access runner/cfg
        static bool _crashHandling;                   // re-entry guard
        public static bool _crashShutdown;            // true during crash-induced shutdown - suppresses "job running" prompt

        [STAThread]                                                                  // windows need this mode
        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--self-check") return PortableCheck.Run();
            ApplicationConfiguration.Initialize();  // MUST be first - before any IWin32Window is created

            // BUG 2: Global exception handlers - log crashes instead of dying silently
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => HandleCrash(e.Exception, "UI thread");
            AppDomain.CurrentDomain.UnhandledException += (s, e) => HandleCrash(e.ExceptionObject as Exception, "non-UI thread");

            // --crash-test[=seconds]: throw on UI thread after N seconds (default 30) for manual verification
            int crashTestDelay = 0;
            foreach (var a in args)
            {
                if (a.StartsWith("--crash-test", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = a.Split('=', 2);
                    if (parts.Length == 2 && int.TryParse(parts[1], out int d)) crashTestDelay = d;
                    else crashTestDelay = 30;
                    break;
                }
            }

            bool byWindows = Array.Exists(args, a => string.Equals(a, Startup.Flag, StringComparison.OrdinalIgnoreCase));  // started at sign-in?
            bool first;                                                              // true if no other NightShift is open
#if PREVIEW
            const string instanceName = @"Local\NightShift-preview";                // a design-preview build can open beside the real one
#else
            const string instanceName = @"Local\NightShift-single-instance";
#endif
            using (var one = new Mutex(true, instanceName, out first))               // a name only one copy can hold
            {
                if (!first)                                                          // another copy holds it
                {
                    if (byWindows) return 0;                                         // at sign-in, just quietly do nothing
                    try { DesktopStyle.SetTheme(Config.Load(Config.FindPath()).Theme); } catch (Exception) { }  // the user's theme, if the settings read
                    DesktopMessage.Show("NightShift is already open.", "NightShift"); // say so
                    return 0;                                                        // and quit (two queues would fight over the GPU)
                }
                _mainForm = new MainForm(byWindows);

                if (crashTestDelay > 0)
                {
                    var timer = new System.Windows.Forms.Timer { Interval = crashTestDelay * 1000 };
                    timer.Tick += (s, e) => { timer.Stop(); timer.Dispose(); throw new InvalidOperationException($"CRASH TEST: simulated UI thread exception via --crash-test={crashTestDelay}"); };
                    timer.Start();
                }

                Application.Run(_mainForm);                                          // open the main window (minimized if Windows started it) and wait until it closes
            }
            return 0;
        }

        static void HandleCrash(Exception ex, string threadKind)
        {
            if (ex == null || _crashHandling) return;  // re-entry guard
            _crashHandling = true;

            try
            {
                string msg = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] CRASH on {threadKind}: {ex}";

                // Best-effort log write (shared for both paths)
                try
                {
                    var cfg = Config.Load(Config.FindPath());  // loads or creates default
                    string logDir = cfg.LogsFolder;
                    Directory.CreateDirectory(logDir);
                    string logPath = Path.Combine(logDir, "nightshift-events.log");
                    File.AppendAllText(logPath, msg + Environment.NewLine);
                }
                catch { /* best effort */ }

                if (threadKind == "UI thread" && _mainForm != null && _mainForm.InvokeRequired == false)
                {
                    // UI thread: show crash dialog FIRST, then save state through normal shutdown path
                    MessageBox.Show("NightShift encountered an unexpected error and must close.\n\n" +
                        "Details have been written to the events log.\n\n" + ex.Message,
                        "NightShift Crash", MessageBoxButtons.OK, MessageBoxIcon.Error);

                    _crashShutdown = true;  // suppress "job running" prompt in OnFormClosing
                    try
                    {
                        _mainForm.Close();  // triggers OnFormClosing -> runner.Shutdown() + cfg.Save()
                    }
                    catch
                    {
                        // If Close fails, force save directly
                        try
                        {
                            var cfg = Config.Load(Config.FindPath());
                            if (cfg != null) cfg.Save();
                        }
                        catch { }
                    }
                    Application.Exit();  // let the message loop exit normally
                    return;
                }

                // Non-UI thread or UI thread with no form: best-effort save, then hard exit
                try
                {
                    var cfg = Config.Load(Config.FindPath());
                    if (cfg != null) cfg.Save();
                }
                catch { /* best effort */ }

                MessageBox.Show("NightShift encountered an unexpected error and must close.\n\n" +
                    "Details have been written to the events log.\n\n" + ex.Message,
                    "NightShift Crash", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.Exit(1);
            }
            finally
            {
                _crashHandling = false;
            }
        }
    }
}
