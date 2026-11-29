using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NightShift
{
    /// Runs metapost.py beside the queue. It isn't a job: an upload needs no GPU, and a check with nothing to post isn't news.
    public class ReelsPoster
    {
        static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(15);
        static readonly TimeSpan GameRecheck = TimeSpan.FromMinutes(1);

        public event Action<string> Logged;                              // for the events tab
        public event Action<string> Failed;                              // worth an alert: the first failure since the last good pass

        readonly Config cfg;
        readonly string script;
        Process proc;
        ProcessGroup group;
        Task<string> output, errors;
        DateTime nextCheck;
        bool failing, saidNoSetup;

        public ReelsPoster(Config cfg, string script = null)
        {
            this.cfg = cfg;
            this.script = script ?? Path.Combine(AppContext.BaseDirectory, "tools", "clipper", "metapost.py");
        }

        public bool Running => proc != null;

        /// Called once a second, whatever the queue is doing.
        public void Tick(DateTime now)
        {
            if (!cfg.AutoPostReels)
            {
                Stop();
                nextCheck = DateTime.MinValue;
                failing = saidNoSetup = false;
                return;
            }
            if (proc != null)
            {
                if (proc.HasExited) Finish();
                return;
            }
            if (now < nextCheck) return;
            nextCheck = now + CheckEvery;
            try
            {
                string folder = Path.Combine(cfg.Folder, "to-reels");     // only clips you put here; staging never writes to it
                Directory.CreateDirectory(folder);
                if (!Directory.EnumerateFiles(folder, "*.mp4").Any()) return;
                if (!File.Exists(Path.Combine(cfg.Folder, "metapost.json")))
                {
                    if (!saidNoSetup) Logged?.Invoke("Auto-post needs metapost.json in " + cfg.Folder);
                    saidNoSetup = true;
                    return;
                }
                saidNoSetup = false;
                if (Procs.RunningByName(cfg.Games).Count > 0) { nextCheck = now + GameRecheck; return; }  // don't upload while you play
                Launch(folder);
            }
            catch (Exception ex) { Stop(); Fail(ex.Message); }
        }

        void Launch(string folder)
        {
            var psi = new ProcessStartInfo(ClipperTemplate.PythonFor(cfg))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = cfg.Folder,
            };
            foreach (string arg in new[] { "-u", script, "--once", "--stage-dir", folder }) psi.ArgumentList.Add(arg);
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            proc = Process.Start(psi);
            group = new ProcessGroup();                                   // closing NightShift stops the upload too
            group.Add(proc);
            output = proc.StandardOutput.ReadToEndAsync();
            errors = proc.StandardError.ReadToEndAsync();
        }

        void Finish()
        {
            int code = proc.ExitCode;
            bool read = Task.WaitAll(new Task[] { output, errors }, 2000);
            string said = read ? output.Result : "", wrong = read ? errors.Result : "";
            Stop();
            try
            {
                if ((said + wrong).Trim() != "")
                {
                    Directory.CreateDirectory(cfg.LogsFolder);
                    File.AppendAllText(Path.Combine(cfg.LogsFolder, "reels-autopost.log"),
                        "=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine + said + wrong);
                }
            }
            catch (Exception ex) { Logged?.Invoke("Could not write the auto-post log: " + ex.Message); }

            var lines = Lines(said);
            foreach (string line in lines.Where(l => l.StartsWith("Posted "))) Logged?.Invoke("Auto-post: " + line);
            if (code == 0) { failing = false; return; }
            Fail(Lines(wrong).LastOrDefault()
                ?? lines.LastOrDefault(l => !l.StartsWith("Posted ") && !l.StartsWith("Held "))
                ?? "exit code " + code);
        }

        static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        void Fail(string reason)
        {
            Logged?.Invoke("Auto-post failed: " + reason);
            if (!failing) Failed?.Invoke(reason);
            failing = true;
        }

        /// Stops an upload in progress. A post already sent is never sent again (posted.json records it first).
        public void Stop()
        {
            if (group != null) { group.KillAll(); group.Dispose(); group = null; }
            if (proc != null) { proc.Dispose(); proc = null; }
        }
    }
}
