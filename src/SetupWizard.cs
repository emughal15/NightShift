// SetupWizard.cs - the first-run setup: checks what Clipper needs, fixes what's missing, then makes a test clip.
// The checks and fixes are in SetupTools (no UI, testable); SetupWizard is the window on top of them.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NightShift
{
    public enum SetupStatus { Checking, Found, Missing, Broken, Skipped, Working }

    public sealed class SetupResult
    {
        public SetupStatus Status;
        public string Detail = "";
        public SetupResult(SetupStatus status, string detail) { Status = status; Detail = detail ?? ""; }
    }

    /// Finds and installs what Clipper needs. Everything installs per-user inside the NightShift folder; nothing needs admin.
    public static class SetupTools
    {
        public sealed class ToolRun
        {
            public int ExitCode;          // -1: the program could not be started (not installed)
            public string Output = "";    // stdout and stderr together
        }

        /// Runs a program and collects its output while it runs (so a chatty program can't fill the pipe and hang).
        /// Tests swap this out for a fake.
        public static Func<string, IReadOnlyList<string>, TimeSpan, Action<string>, CancellationToken, Task<ToolRun>> Run = RunProcess;

        /// Where NightShift is installed (tests point this at a temporary folder).
        public static string AppFolder = AppContext.BaseDirectory;

        public const string PythonModules = "faster_whisper, yt_dlp, numpy, requests, streamlink";
        public const string NodeVersion = "22.22.3";                    // the same pinned build package.ps1 bundles
        public const string NodeSha256 = "6c8d54f635feff4df76c2ca80f45332eb2ff57d25226edce36592e51a177ee33";
        const string FfmpegRelease = "https://api.github.com/repos/FFmpeg-Builds/FFmpeg-Builds/releases/tags/latest";
        const string FfmpegAsset = "ffmpeg-n8.1-latest-win64-lgpl-shared-8.1.zip";   // the LGPL build package.ps1 bundles

        static string ClipperFolder => Path.Combine(AppFolder, "tools", "clipper");
        public static string VenvPython => Path.Combine(ClipperFolder, ".venv", "Scripts", "python.exe");
        public static string BundledNode => Path.Combine(AppFolder, "node", "node.exe");
        public static string WhisperFolder(string model) => Path.Combine(AppFolder, "models", "whisper", model);

        static async Task<ToolRun> RunProcess(string file, IReadOnlyList<string> args, TimeSpan timeout, Action<string> log, CancellationToken token)
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = AppFolder,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            var all = new StringBuilder();
            void Line(string text)
            {
                if (text == null) return;
                lock (all) all.AppendLine(text);
                log?.Invoke(text);
            }
            Process proc;
            try { proc = Process.Start(psi); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
            {
                return new ToolRun { ExitCode = -1, Output = ex.Message };
            }
            if (proc == null) return new ToolRun { ExitCode = -1, Output = "Could not start " + file };
            using (proc)
            {
                proc.OutputDataReceived += (s, e) => Line(e.Data);
                proc.ErrorDataReceived += (s, e) => Line(e.Data);
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(timeout);
                try { await proc.WaitForExitAsync(limit.Token); }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(true); } catch (InvalidOperationException) { }
                    token.ThrowIfCancellationRequested();
                    return new ToolRun { ExitCode = -2, Output = all + "\nStopped after " + (int)timeout.TotalMinutes + " minutes." };
                }
                proc.WaitForExit();                                       // let the last output lines arrive
                lock (all) return new ToolRun { ExitCode = proc.ExitCode, Output = all.ToString() };
            }
        }

        static string LastLine(string text) =>
            (text ?? "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";

        // ---------- checks ----------

        public static async Task<SetupResult> CheckPython(Config cfg, CancellationToken token)
        {
            string python = ClipperTemplate.PythonFor(cfg);
            var r = await Run(python, new[] { "-c", "import sys; import " + PythonModules + "; print('PY', sys.version.split()[0])" },
                TimeSpan.FromMinutes(2), null, token);
            if (r.ExitCode == -1) return new SetupResult(SetupStatus.Missing, "No Python found. Fix installs Python 3.13 for you and the Clipper packages.");
            if (r.ExitCode == 0 && r.Output.Contains("PY "))
                return new SetupResult(SetupStatus.Found, "Python " + LastLine(r.Output).Replace("PY ", "") + " with the Clipper packages (" + python + ")");
            var missing = System.Text.RegularExpressions.Regex.Match(r.Output, "No module named '([^']+)'");
            if (missing.Success)
                return new SetupResult(SetupStatus.Broken, "Python is there, but the Clipper packages aren't (missing " + missing.Groups[1].Value + "). Fix installs them.");
            if (r.ExitCode == 9009 || r.Output.Contains("Microsoft Store"))
                return new SetupResult(SetupStatus.Missing, "Only the Microsoft Store shortcut for Python was found. Fix installs Python 3.13 for you.");
            return new SetupResult(SetupStatus.Broken, "Python didn't start properly: " + LastLine(r.Output));
        }

        public static async Task<SetupResult> CheckFfmpeg(Config cfg, CancellationToken token)
        {
            string ffmpeg = cfg.FfmpegFor();
            if (ffmpeg.Length == 0) ffmpeg = "ffmpeg";                    // Clipper falls back to PATH too
            var r = await Run(ffmpeg, new[] { "-hide_banner", "-version" }, TimeSpan.FromSeconds(30), null, token);
            if (r.ExitCode == -1) return new SetupResult(SetupStatus.Missing, "FFmpeg isn't installed. Fix downloads the build NightShift is tested with.");
            if (r.ExitCode != 0) return new SetupResult(SetupStatus.Broken, "FFmpeg didn't start: " + LastLine(r.Output));
            var caps = await Run(ffmpeg, new[] { "-hide_banner", "-h", "filter=subtitles" }, TimeSpan.FromSeconds(30), null, token);
            if (caps.ExitCode != 0 || caps.Output.Contains("Unknown filter"))
                return new SetupResult(SetupStatus.Broken, "This FFmpeg can't burn in captions (no subtitles filter). Fix downloads one that can.");
            string probe = Path.IsPathRooted(ffmpeg) ? Path.Combine(Path.GetDirectoryName(ffmpeg), "ffprobe.exe") : "ffprobe";
            var p = await Run(probe, new[] { "-hide_banner", "-version" }, TimeSpan.FromSeconds(30), null, token);
            if (p.ExitCode != 0) return new SetupResult(SetupStatus.Broken, "ffprobe is missing next to FFmpeg. Fix downloads a complete FFmpeg.");
            string version = LastLine(r.Output.Split('\n')[0]).Replace("ffmpeg version ", "");
            return new SetupResult(SetupStatus.Found, "FFmpeg " + version.Split(' ')[0] + " with ffprobe and captions");
        }

        public static async Task<SetupResult> CheckNode(CancellationToken token)
        {
            string node = File.Exists(BundledNode) ? BundledNode : "node";
            var r = await Run(node, new[] { "--version" }, TimeSpan.FromSeconds(30), null, token);
            if (r.ExitCode == 0) return new SetupResult(SetupStatus.Found, "Node.js " + LastLine(r.Output) + " (YouTube downloads need it)");
            return new SetupResult(SetupStatus.Missing, "YouTube downloads need Node.js. Fix puts a copy inside the NightShift folder. Twitch works without it.");
        }

        /// Whisper uses the GPU only on NVIDIA; that decides which model Clipper will want.
        public static string WhisperModelFor(string gpuName) =>
            (gpuName ?? "").IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 ? "large-v3" : "medium";

        public static SetupResult CheckWhisper(string model)
        {
            string folder = WhisperFolder(model);
            if (File.Exists(Path.Combine(folder, ".complete")))
                return new SetupResult(SetupStatus.Found, "Whisper " + model + " model is downloaded");
            return new SetupResult(SetupStatus.Missing, "The Whisper " + model + " caption model (about " + (model == "large-v3" ? "3" : "1.5") +
                " GB) downloads on your first clip. Fix downloads it now so that clip starts straight away.");
        }

        public static async Task<SetupResult> CheckOllama(Config cfg, CancellationToken token)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                using var doc = JsonDocument.Parse(await http.GetStringAsync("http://localhost:11434/api/tags", token));
                var names = doc.RootElement.GetProperty("models").EnumerateArray()
                    .Select(m => m.GetProperty("name").GetString() ?? "").Where(n => n != "").ToList();
                if (names.Count == 0) return new SetupResult(SetupStatus.Missing, "Ollama is running but has no models. Fix downloads " + cfg.OllamaModel + ".");
                string want = cfg.OllamaModel ?? "";
                bool have = names.Any(n => n == want || n.StartsWith(want + ":", StringComparison.OrdinalIgnoreCase));
                return new SetupResult(SetupStatus.Found, have
                    ? "Ollama is running with " + want
                    : "Ollama is running (" + names.Count + " models). " + want + " isn't one of them, so Clipper uses your best one.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                return new SetupResult(SetupStatus.Missing, "Optional. Ollama isn't running. Without it, clips are picked by chat and audio scores and get simple titles.");
            }
        }

        public static string GpuName()
        {
            try
            {
                using var search = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
                var names = search.Get().Cast<System.Management.ManagementObject>().Select(o => (string)o["Name"]).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
                return names.FirstOrDefault(n => n.Contains("NVIDIA") || n.Contains("Radeon") || n.Contains("Arc")) ?? names.FirstOrDefault() ?? "";
            }
            catch (Exception ex) when (ex is System.Management.ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                return "";
            }
        }

        public static SetupResult DescribeGpu(string name, long totalBytes)
        {
            if (string.IsNullOrEmpty(name)) return new SetupResult(SetupStatus.Broken, "Windows didn't report a graphics card. Clips still work, just slower.");
            string memory = totalBytes > 0 ? ", " + Math.Round(totalBytes / 1073741824.0) + " GB" : "";
            bool nvidia = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
            return new SetupResult(SetupStatus.Found, name + memory + ". " + (nvidia
                ? "Captions and video encoding both use the GPU."
                : "Video encoding uses the GPU; captions run on the CPU (Whisper's GPU mode is NVIDIA-only)."));
        }

        // ---------- fixes ----------

        /// Makes tools\clipper\.venv with the Clipper packages, installing Python 3.13 per-user first if there is none.
        public static async Task<string> FixPython(Config cfg, Action<string> log, CancellationToken token)
        {
            string basePython = await FindBasePython(token);
            if (basePython == null)
            {
                log("No Python 3.10 or later found. Installing Python 3.13 for this Windows user with winget...");
                var w = await Run("winget", new[] { "install", "--exact", "--id", "Python.Python.3.13", "--scope", "user", "--silent",
                    "--accept-package-agreements", "--accept-source-agreements" }, TimeSpan.FromMinutes(15), log, token);
                if (w.ExitCode == -1) return "winget isn't available on this PC. Install Python 3.13 from python.org (tick \"Add to PATH\"), then press Recheck.";
                basePython = await FindBasePython(token);
                if (basePython == null) return "Python didn't install: " + LastLine(w.Output) + ". Install Python 3.13 from python.org, then press Recheck.";
            }
            log("Using " + basePython);
            if (!File.Exists(VenvPython))
            {
                log("Creating tools\\clipper\\.venv ...");
                var v = await Run(basePython, new[] { "-m", "venv", Path.Combine(ClipperFolder, ".venv") }, TimeSpan.FromMinutes(5), log, token);
                if (v.ExitCode != 0) return "Couldn't create the Python environment: " + LastLine(v.Output);
            }
            string requirements = Path.Combine(ClipperFolder, "requirements.txt");
            if (!File.Exists(requirements)) return "tools\\clipper\\requirements.txt is missing. Reinstall NightShift.";
            log("Installing the Clipper packages (a few minutes)...");
            var pip = await Run(VenvPython, new[] { "-m", "pip", "install", "--disable-pip-version-check", "-r", requirements },
                TimeSpan.FromMinutes(30), log, token);
            if (pip.ExitCode != 0) return "Installing the packages failed: " + LastLine(pip.Output);
            if (!string.Equals((cfg.PythonPath ?? "").Trim(), Config.DefaultPython, StringComparison.OrdinalIgnoreCase))
            {
                log("Settings > Python path pointed at " + cfg.PythonPath + "; switching it back to automatic so the new environment is used.");
                cfg.PythonPath = Config.DefaultPython;
            }
            return null;
        }

        static async Task<string> FindBasePython(CancellationToken token)
        {
            const string probe = "import sys; print(sys.executable if sys.version_info >= (3, 10) else '')";
            foreach (var (file, args) in new[] { ("py", new[] { "-3", "-c", probe }), ("python", new[] { "-c", probe }) })
            {
                var r = await Run(file, args, TimeSpan.FromSeconds(30), null, token);
                string exe = LastLine(r.Output);
                if (r.ExitCode == 0 && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !exe.Contains("WindowsApps")) return exe;
            }
            string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python", "Python313", "python.exe");
            return File.Exists(local) ? local : null;
        }

        static async Task Download(string url, string file, string sha256, Action<string> log, CancellationToken token)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NightShift-setup");
            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? 0;
                using var src = await response.Content.ReadAsStreamAsync(token);
                using var dst = File.Create(file);
                var buffer = new byte[1 << 16];
                long got = 0; int lastPercent = -10, n;
                while ((n = await src.ReadAsync(buffer, token)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), token);
                    got += n;
                    int percent = total > 0 ? (int)(got * 100 / total) : 0;
                    if (percent >= lastPercent + 10) { lastPercent = percent; log("Downloaded " + percent + "% of " + (total / 1048576) + " MB"); }
                }
            }
            using var check = File.OpenRead(file);
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(check, token));
            if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download didn't match its SHA-256 checksum, so it wasn't used.");
            log("Checksum OK.");
        }

        /// The same FFmpeg 8.1 LGPL build package.ps1 bundles, checked against GitHub's SHA-256, unpacked whole into .\ffmpeg.
        public static async Task<string> FixFfmpeg(Config cfg, Action<string> log, CancellationToken token)
        {
            string work = Path.Combine(Path.GetTempPath(), "nightshift-ffmpeg-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                Directory.CreateDirectory(work);
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("NightShift-setup");
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                using var release = JsonDocument.Parse(await http.GetStringAsync(FfmpegRelease, token));
                var asset = release.RootElement.GetProperty("assets").EnumerateArray()
                    .FirstOrDefault(a => a.GetProperty("name").GetString() == FfmpegAsset);
                if (asset.ValueKind != JsonValueKind.Object) return "GitHub doesn't list " + FfmpegAsset + " right now. Try again later.";
                string digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
                if (!System.Text.RegularExpressions.Regex.IsMatch(digest, "^sha256:[0-9a-fA-F]{64}$")) return "GitHub didn't give a checksum for FFmpeg, so it wasn't downloaded.";
                string zip = Path.Combine(work, "ffmpeg.zip");
                log("Downloading FFmpeg 8.1...");
                await Download(asset.GetProperty("browser_download_url").GetString(), zip, digest[7..], log, token);
                log("Unpacking...");
                ZipFile.ExtractToDirectory(zip, Path.Combine(work, "x"));
                string bin = Directory.GetFiles(Path.Combine(work, "x"), "ffmpeg.exe", SearchOption.AllDirectories)
                    .Select(Path.GetDirectoryName).FirstOrDefault(b => File.Exists(Path.Combine(b, "ffprobe.exe")));
                if (bin == null) return "The FFmpeg download didn't contain ffmpeg.exe and ffprobe.exe.";
                string target = Path.GetDirectoryName(Config.BundledFfmpeg);
                Directory.CreateDirectory(target);
                foreach (string file in Directory.GetFiles(bin))                 // the exes and every DLL they need
                    File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
                cfg.FfmpegPath = "";                                              // use the bundled copy
                log("FFmpeg is in " + target);
                return null;
            }
            finally { try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        public static async Task<string> FixNode(Action<string> log, CancellationToken token)
        {
            string work = Path.Combine(Path.GetTempPath(), "nightshift-node-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                Directory.CreateDirectory(work);
                string zip = Path.Combine(work, "node.zip");
                log("Downloading Node.js " + NodeVersion + "...");
                await Download("https://nodejs.org/dist/v" + NodeVersion + "/node-v" + NodeVersion + "-win-x64.zip", zip, NodeSha256, log, token);
                using (var archive = ZipFile.OpenRead(zip))
                {
                    var exe = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("/node.exe", StringComparison.OrdinalIgnoreCase));
                    if (exe == null) return "The Node.js download didn't contain node.exe.";
                    Directory.CreateDirectory(Path.GetDirectoryName(BundledNode));
                    exe.ExtractToFile(BundledNode, true);
                }
                log("Node.js is in " + Path.GetDirectoryName(BundledNode));
                return null;
            }
            finally { try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        /// Asks Clipper itself to fetch the model, into the same folder it reads from.
        public static async Task<string> FixWhisper(Config cfg, string model, Action<string> log, CancellationToken token)
        {
            string code = "import sys; sys.path.insert(0, r'" + ClipperFolder + "'); import clipper; clipper.whisper_model_path('" + model + "')";
            var r = await Run(ClipperTemplate.PythonFor(cfg), new[] { "-c", code }, TimeSpan.FromMinutes(60), log, token);
            if (r.ExitCode != 0) return "The model didn't download: " + LastLine(r.Output);
            return File.Exists(Path.Combine(WhisperFolder(model), ".complete")) ? null
                : "Clipper keeps this model in its own cache on this PC, so it will load from there.";
        }

        public static async Task<string> FixOllama(Config cfg, Action<string> log, CancellationToken token)
        {
            var version = await Run("ollama", new[] { "--version" }, TimeSpan.FromSeconds(30), null, token);
            if (version.ExitCode == -1)
            {
                try { Process.Start(new ProcessStartInfo("https://ollama.com/download") { UseShellExecute = true })?.Dispose(); }
                catch (System.ComponentModel.Win32Exception) { }
                return "Ollama isn't installed. The download page is open: install it, start it, then press Recheck.";
            }
            log("Downloading the " + cfg.OllamaModel + " model (several GB)...");
            var pull = await Run("ollama", new[] { "pull", cfg.OllamaModel }, TimeSpan.FromMinutes(90), log, token);
            return pull.ExitCode == 0 ? null : "ollama pull failed: " + LastLine(pull.Output);
        }

        /// A Clipper self-test job: it makes two real clips from a built-in test video, with no download and no AI.
        public static Job TestClipJob(Config cfg)
        {
            string output = Path.Combine(cfg.Folder ?? AppFolder, "clips", "setup-test-" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss"));
            var args = new List<string> { "-u", ClipperTemplate.Quote(Path.Combine(ClipperFolder, "clipper.py")), "--self-test", "--no-ai", "--out", ClipperTemplate.Quote(output) };
            ClipperTemplate.AddFfmpegArgument(cfg, args);
            return new Job
            {
                Name = "Test clip (setup)",
                Type = JobType.Command,
                Run = ClipperTemplate.PythonFor(cfg),
                Arguments = string.Join(" ", args),
                WorkingFolder = output,
                ProgressRegex = @"^Clip (\d+)/(\d+)$",
                ProgressLabel = "clip",
                ClipReview = Path.Combine(output, "review.html"),
                CheckCommand = "type result.txt",
                CheckPassPattern = ClipperTemplate.ResultPattern,
            };
        }
    }

    /// The setup window: one card per part, a log of what's happening, and Fix everything / Recheck / Finish.
    public sealed class SetupWizard : Form
    {
        sealed class Step
        {
            public string Title, Why;
            public bool Optional;
            public SetupResult Result = new SetupResult(SetupStatus.Checking, "Checking...");
            public Func<CancellationToken, Task<SetupResult>> Check;
            public Func<Action<string>, CancellationToken, Task<string>> Fix;   // returns null when it worked, else why not
            public CardPanel Card;
            public Label Status, Detail;
            public DesktopButton FixButton, SkipButton;
        }

        readonly Config cfg;
        readonly Func<int, int> S;
        readonly List<Step> steps = new List<Step>();
        readonly CancellationTokenSource closing = new CancellationTokenSource();
        CancellationTokenSource working;
        readonly TextBox log = new TextBox();
        readonly DesktopButton fixAll = new DesktopButton { Text = "Fix everything", Style = ButtonStyle.Primary };
        readonly DesktopButton recheck = new DesktopButton { Text = "Recheck" };
        readonly DesktopButton testClip = new DesktopButton { Text = "Make a test clip" };
        readonly DesktopButton finish = new DesktopButton { Text = "Finish" };
        readonly DesktopButton copy = new DesktopButton { Text = "Copy details" };
        readonly Label summary = new Label { AutoSize = true };
        string gpuName = "";

        public event EventHandler<SetupCompleteEventArgs> SetupComplete;

        /// Should the wizard open by itself at startup? Only the first time, and only if something Clipper needs is missing.
        public static async Task<bool> NeededAtStartup(Config cfg)
        {
            if (cfg.SetupDone) return false;
            var token = CancellationToken.None;
            return (await SetupTools.CheckPython(cfg, token)).Status != SetupStatus.Found ||
                   (await SetupTools.CheckFfmpeg(cfg, token)).Status != SetupStatus.Found;
        }

        public SetupWizard(Config cfg, Func<int, int> scale)
        {
            this.cfg = cfg;
            S = scale;
            var p = DesktopStyle.Current;
            Text = "NightShift setup";
            Font = new Font("Segoe UI", 9.5f);
            BackColor = p.Surface;
            ForeColor = p.Ink;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ClientSize = new Size(S(760), Math.Min(S(720), Screen.PrimaryScreen.WorkingArea.Height - S(60)));
            MinimumSize = new Size(S(620), S(560));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (ArgumentException) { }

            AddStep("Python and the Clipper packages", "Runs Clipper: downloads, captions, scoring" + (Edition.IsPro ? " and Live watch (Streamlink)." : "."), false,
                t => SetupTools.CheckPython(cfg, t), (l, t) => SetupTools.FixPython(cfg, l, t));
            AddStep("FFmpeg", "Cuts, captions and encodes every clip.", false,
                t => SetupTools.CheckFfmpeg(cfg, t), (l, t) => SetupTools.FixFfmpeg(cfg, l, t));
            AddStep("Node.js", "Needed to download YouTube videos.", true,
                SetupTools.CheckNode, SetupTools.FixNode);
            AddStep("Whisper caption model", "Turns speech into captions. Big one-time download.", true,
                t => Task.FromResult(SetupTools.CheckWhisper(SetupTools.WhisperModelFor(gpuName))),
                (l, t) => SetupTools.FixWhisper(cfg, SetupTools.WhisperModelFor(gpuName), l, t));
            AddStep("Ollama", "Local AI that picks the best moments and writes titles.", true,
                t => SetupTools.CheckOllama(cfg, t), (l, t) => SetupTools.FixOllama(cfg, l, t));
            AddStep("Graphics card", "Shown for information. NightShift shares it with your games.", true,
                async t =>
                {
                    gpuName = await Task.Run(SetupTools.GpuName, t);
                    long total = await Task.Run(() => { try { return new Gpu().Sample().TotalBytes; } catch (InvalidOperationException) { return 0L; } }, t);
                    return SetupTools.DescribeGpu(gpuName, total);
                }, null);

            BuildLayout();
            Shown += async (s, e) => { ActiveControl = finish; await CheckAll(); };   // focus a button, not the log
            FormClosing += (s, e) =>
            {
                if (working != null && MessageBox.Show(this, "Setup is still working. Stop it and close?", "NightShift setup",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
                working?.Cancel();
                closing.Cancel();
            };
            DesktopStyle.ThemeChanged += Recolor;
            HandleCreated += (s, e) => DarkTitleBar.Set(Handle, DesktopStyle.Current.Surface.GetBrightness() < 0.5f);
        }

        void AddStep(string title, string why, bool optional, Func<CancellationToken, Task<SetupResult>> check, Func<Action<string>, CancellationToken, Task<string>> fix) =>
            steps.Add(new Step { Title = title, Why = why, Optional = optional, Check = check, Fix = fix });

        void BuildLayout()
        {
            var p = DesktopStyle.Current;
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(S(22), S(18), S(22), S(16)) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(130)));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            var head = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, S(10)) };
            head.Controls.Add(new Label { Text = "Let's get NightShift ready", AutoSize = true, Font = new Font("Segoe UI Semibold", 16f), Margin = Padding.Empty });
            summary.Margin = new Padding(0, S(4), 0, 0);
            summary.ForeColor = p.Muted;
            head.Controls.Add(summary);
            root.Controls.Add(head, 0, 0);

            var list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Margin = Padding.Empty };
            foreach (var step in steps) list.Controls.Add(BuildCard(step));
            list.Resize += (s, e) => { foreach (Control c in list.Controls) c.Width = list.ClientSize.Width - S(4); };
            root.Controls.Add(list, 0, 1);
            DesktopStyle.FollowThemeNatively(list);                         // dark scrollbars in dark mode

            log.Multiline = true; log.ReadOnly = true; log.TabStop = false; log.ScrollBars = ScrollBars.Vertical; log.Dock = DockStyle.Fill;
            log.BorderStyle = BorderStyle.None; log.Font = new Font("Cascadia Mono", 8.5f);
            log.Margin = new Padding(0, S(12), 0, S(10));
            log.PlaceholderText = "What each fix is doing shows here.";
            root.Controls.Add(log, 0, 2);
            DesktopStyle.FollowThemeNatively(log);

            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
            foreach (var b in new[] { finish, testClip, fixAll, recheck, copy })
            {
                b.Size = new Size(S(b == fixAll || b == testClip ? 132 : 104), S(34));
                b.Margin = new Padding(S(8), 0, 0, 0);
                buttons.Controls.Add(b);
            }
            root.Controls.Add(buttons, 0, 3);

            fixAll.Click += async (s, e) => await FixAll();
            recheck.Click += async (s, e) => await CheckAll();
            copy.Click += (s, e) => { try { Clipboard.SetText(DetailsText()); Say("Copied the details to the clipboard."); } catch (System.Runtime.InteropServices.ExternalException) { } };
            testClip.Click += (s, e) => MakeTestClip();
            finish.Click += (s, e) => { cfg.SetupDone = true; cfg.Save(); SetupComplete?.Invoke(this, new SetupCompleteEventArgs()); Close(); };
            Recolor();
        }

        Control BuildCard(Step step)
        {
            var card = new CardPanel { Height = S(78), Margin = new Padding(0, 0, 0, S(8)), Padding = new Padding(S(14), S(10), S(12), S(10)) };
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, BackColor = Color.Transparent };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(96)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            step.Status = new Label { AutoSize = false, Anchor = AnchorStyles.Left, Size = new Size(S(84), S(30)), TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI Semibold", 8.5f), Margin = new Padding(0, S(6), S(12), S(6)) };
            grid.Controls.Add(step.Status, 0, 0);
            grid.SetRowSpan(step.Status, 2);
            grid.Controls.Add(new Label { Text = step.Title, AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Margin = Padding.Empty, BackColor = Color.Transparent }, 1, 0);
            step.Detail = new Label { BackColor = Color.Transparent, AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, Margin = new Padding(0, S(2), 0, 0) };
            grid.Controls.Add(step.Detail, 1, 1);
            step.FixButton = new DesktopButton { Text = "Fix", Size = new Size(S(70), S(30)), Anchor = AnchorStyles.Right, Margin = new Padding(S(8), 0, 0, 0), Visible = false };
            step.SkipButton = new DesktopButton { Text = "Skip", Size = new Size(S(64), S(30)), Anchor = AnchorStyles.Right, Margin = new Padding(S(6), 0, 0, 0), Visible = false };
            grid.Controls.Add(step.FixButton, 2, 0); grid.SetRowSpan(step.FixButton, 2);
            grid.Controls.Add(step.SkipButton, 3, 0); grid.SetRowSpan(step.SkipButton, 2);
            step.FixButton.Click += async (s, e) => await Busy(t => FixOne(step, t));
            step.SkipButton.Click += (s, e) => { step.Result = new SetupResult(SetupStatus.Skipped, "Skipped. " + step.Why); Show(step); Refresh(); };
            var tip = new ToolTip();
            step.Detail.MouseEnter += (s, e) => tip.SetToolTip(step.Detail, step.Result.Detail);
            card.Controls.Add(grid);
            step.Card = card;
            Show(step);
            return card;
        }

        void Show(Step step)
        {
            var p = DesktopStyle.Current;
            var r = step.Result;
            (string text, Color color) = r.Status switch
            {
                SetupStatus.Found => ("Found", p.StatusDone),
                SetupStatus.Skipped => ("Skipped", p.Muted),
                SetupStatus.Missing when step.Optional => ("Optional", p.Muted),
                SetupStatus.Missing => ("Missing", p.StatusFailed),
                SetupStatus.Broken => ("Broken", p.StatusFailed),
                SetupStatus.Working => ("Working...", p.AccentLight),
                _ => ("Checking...", p.Muted),
            };
            step.Status.Text = text;
            step.Status.ForeColor = color;
            step.Status.BackColor = Color.FromArgb(40, color);
            step.Detail.Text = r.Detail;
            // The card fades 6 shades top to bottom; its middle shade lets the buttons' rounded corners blend in, with no visible band.
            step.Card.Controls[0].BackColor = DesktopStyle.Lighten(p.Card, DesktopStyle.CurrentMode == ThemeMode.Dark ? 3 : 0);
            step.Detail.ForeColor = r.Status is SetupStatus.Broken or SetupStatus.Missing && !step.Optional ? p.Ink : p.Muted;
            bool idle = working == null;
            step.FixButton.Visible = step.Fix != null && r.Status is SetupStatus.Missing or SetupStatus.Broken;
            step.FixButton.Enabled = idle;
            step.SkipButton.Visible = step.Optional && r.Status is SetupStatus.Missing or SetupStatus.Broken;
            step.SkipButton.Enabled = idle;
        }

        bool RequiredReady => steps.Where(s => !s.Optional).All(s => s.Result.Status == SetupStatus.Found);

        new void Refresh()
        {
            foreach (var s in steps) Show(s);
            bool idle = working == null;
            int missing = steps.Count(s => !s.Optional && s.Result.Status != SetupStatus.Found);
            summary.Text = working != null ? "Working... you can watch the details below."
                : RequiredReady ? "Everything NightShift needs is here. Make a test clip, or press Finish."
                : missing + " required part" + (missing == 1 ? " is" : "s are") + " missing. Fix everything installs them for you (no admin needed).";
            fixAll.Enabled = idle && steps.Any(s => s.Fix != null && s.Result.Status is SetupStatus.Missing or SetupStatus.Broken && !s.Optional);
            recheck.Enabled = idle;
            testClip.Enabled = idle && RequiredReady;
            finish.Enabled = idle;
            finish.Text = RequiredReady ? "Finish" : "Finish later";
            finish.Style = RequiredReady ? ButtonStyle.Primary : ButtonStyle.Secondary;
            fixAll.Style = RequiredReady ? ButtonStyle.Secondary : ButtonStyle.Primary;
            foreach (var b in new[] { fixAll, recheck, testClip, finish }) b.Invalidate();
        }

        void Say(string line)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action<string>(Say), line); return; }
            log.AppendText(line + Environment.NewLine);
        }

        async Task Busy(Func<CancellationToken, Task> work)
        {
            if (working != null) return;
            working = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
            Refresh();
            try { await work(working.Token); }
            catch (OperationCanceledException) { Say("Stopped."); }
            finally { working.Dispose(); working = null; if (!IsDisposed) Refresh(); }
        }

        async Task CheckAll() => await Busy(async t =>
        {
            foreach (var step in steps.OrderBy(s => s.Title == "Graphics card" ? 0 : 1))   // the card decides which Whisper model
            {
                step.Result = new SetupResult(SetupStatus.Checking, "Checking...");
                Show(step);
                await CheckOne(step, t);
            }
        });

        async Task CheckOne(Step step, CancellationToken t)
        {
            try { step.Result = await step.Check(t); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                step.Result = new SetupResult(SetupStatus.Broken, "The check failed: " + ex.Message);
            }
            Show(step);
        }

        async Task FixOne(Step step, CancellationToken t)
        {
            step.Result = new SetupResult(SetupStatus.Working, "Working... see the details below.");
            Show(step);
            Say("== " + step.Title);
            string problem;
            try { problem = await step.Fix(Say, t); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                problem = ex is UnauthorizedAccessException
                    ? "NightShift's folder is read-only, so nothing could be installed there. Move NightShift to a folder you own (for example Documents) and try again."
                    : ex.Message;
            }
            if (problem != null) Say("Not fixed: " + problem);
            cfg.Save();
            await CheckOne(step, t);
            if (problem != null && step.Result.Status != SetupStatus.Found) step.Result = new SetupResult(SetupStatus.Broken, problem);
            Show(step);
        }

        async Task FixAll() => await Busy(async t =>
        {
            foreach (var step in steps.Where(s => !s.Optional && s.Fix != null && s.Result.Status is SetupStatus.Missing or SetupStatus.Broken).ToList())
                await FixOne(step, t);
        });

        void MakeTestClip()
        {
            var job = SetupTools.TestClipJob(cfg);
            cfg.Jobs.Add(job);
            cfg.SetupDone = true;
            cfg.Save();
            Say("Added \"" + job.Name + "\" to the queue. Start the queue to make it.");
            SetupComplete?.Invoke(this, new SetupCompleteEventArgs { MadeTestClip = true });
            Close();
        }

        string DetailsText()
        {
            var sb = new StringBuilder("NightShift " + (Edition.IsPro ? "Pro " : "") + "setup details\r\n");
            foreach (var s in steps) sb.AppendLine(s.Title + ": " + s.Result.Status + " - " + s.Result.Detail);
            sb.AppendLine().Append(log.Text);
            return sb.ToString();
        }

        void Recolor()
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action(Recolor)); return; }
            var p = DesktopStyle.Current;
            BackColor = p.Surface;
            ForeColor = p.Ink;
            log.BackColor = p.Card;
            log.ForeColor = p.Muted;
            summary.ForeColor = p.Muted;
            if (IsHandleCreated) DarkTitleBar.Set(Handle, p.Surface.GetBrightness() < 0.5f);
            foreach (var s in steps)
            {
                if (s.Card == null) continue;
                s.Card.Invalidate();
                Show(s);
            }
            Invalidate(true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { DesktopStyle.ThemeChanged -= Recolor; closing.Dispose(); }
            base.Dispose(disposing);
        }
    }

    public class SetupCompleteEventArgs : EventArgs
    {
        public bool MadeTestClip { get; set; }
    }
}
