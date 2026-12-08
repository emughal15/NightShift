using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NightShift
{
    /// Handles checking for updates, downloading, and verifying.
    public static class UpdateChecker
    {
        // The manifest URL - always the latest release's update.json
        const string ManifestUrl = "https://github.com/emughal15/NightShift/releases/latest/download/update.json";

        // How often to check (once a day)
        static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);

        // Startup delay before first check
        static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

        static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        static DateTime? lastCheck;
        static UpdateCheckResult lastResult;
        static bool checking;

        // The owner build (pro\owner-unlock) never updates itself: release zips are built without the owner
        // unlock, so installing one would turn your own copy into a trial build. Rebuild it from source instead.
#if PRO_OWNER
        public static readonly bool IsOwnerBuild = true;
#else
        public static readonly bool IsOwnerBuild = false;
#endif
        public const string OwnerBuildMessage = "Updates are off in your own build. Rebuild it from source instead.";

        static string LastCheckPath => Path.Combine(Config.FindPathFolder(), "last-update-check.json");

        /// Called at startup to schedule the first check.
        public static void ScheduleStartupCheck(Config cfg)
        {
            if (IsOwnerBuild || AppInfo.IsPackaged || !cfg.CheckForUpdates) return;
            Task.Delay(StartupDelay).ContinueWith(_ => CheckAsync(cfg, manual: false));
        }

        /// Called when the user clicks "Check now" in Settings.
        public static async Task<UpdateCheckResult> CheckNowAsync(Config cfg)
        {
            return await CheckAsync(cfg, manual: true);
        }

        /// Core check logic.
        static async Task<UpdateCheckResult> CheckAsync(Config cfg, bool manual)
        {
            if (AppInfo.IsPackaged) return new UpdateCheckResult { Error = "disabled", CheckedAt = DateTime.UtcNow };
            if (IsOwnerBuild) return new UpdateCheckResult { Error = OwnerBuildMessage, CheckedAt = DateTime.UtcNow };
            if (checking) return lastResult ?? new UpdateCheckResult { Error = "Check already in progress" };
            if (!cfg.CheckForUpdates && !manual) return new UpdateCheckResult { Error = "Auto-check disabled" };

            // Don't check while a job is running (metered check removed - not reliable via COM/UWP)
            if (!manual && JobDialog.QueueIsActive?.Invoke() == true)
            {
                return new UpdateCheckResult { Error = "Job running, check skipped" };
            }

            checking = true;
            try
            {
                // Respect the daily interval unless manual
                if (!manual && lastCheck.HasValue && DateTime.UtcNow - lastCheck.Value < CheckInterval)
                {
                    return lastResult ?? new UpdateCheckResult { Error = "Checked recently" };
                }

                lastCheck = DateTime.UtcNow;
                SaveLastCheck();

                var json = await Http.GetStringAsync(ManifestUrl);
                var manifest = UpdateManifest.Parse(json);

                var currentVersion = GetCurrentVersion();
                var result = new UpdateCheckResult
                {
                    UpdateAvailable = manifest.IsNewerThan(currentVersion),
                    Manifest = manifest,
                    CheckedAt = DateTime.UtcNow
                };

                lastResult = result;
                SaveLastCheck();
                return result;
            }
            catch (Exception ex)
            {
                var error = new UpdateCheckResult { Error = ex.Message, CheckedAt = DateTime.UtcNow };
                lastResult = error;
                SaveLastCheck();
                return error;
            }
            finally
            {
                checking = false;
            }
        }

        /// Returns the last check result (for UI).
        public static UpdateCheckResult GetLastResult() => lastResult ?? LoadLastCheck();

        /// Downloads the update zip to a temp folder and verifies SHA-256.
        /// Returns the path to the verified zip, or null on failure.
        public static async Task<string> DownloadAndVerifyAsync(UpdateAsset asset, IProgress<(long bytes, long total)> progress, Action<string> log)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "NightShift-Updates", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var zipPath = Path.Combine(tempDir, "update.zip");

            try
            {
                log($"Downloading {asset.Url}");
                using var response = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();

                var total = response.Content.Headers.ContentLength ?? -1;
                using var stream = await response.Content.ReadAsStreamAsync();
                using var file = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true);

                var buffer = new byte[8192];
                long read = 0;
                int bytesRead;
                while ((bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    await file.WriteAsync(buffer, 0, bytesRead);
                    read += bytesRead;
                    if (total > 0) progress?.Report((read, total));
                }

                log($"Verifying SHA-256...");
                var hash = ComputeSha256(zipPath);
                if (!hash.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    log($"SHA-256 mismatch: expected {asset.Sha256}, got {hash}");
                    File.Delete(zipPath);
                    return null;
                }

                log("SHA-256 verified");
                return zipPath;
            }
            catch (Exception ex)
            {
                log($"Download failed: {ex.Message}");
                if (File.Exists(zipPath)) File.Delete(zipPath);
                return null;
            }
        }

        /// Initiates the update install: downloads, verifies, and launches the updater.
        public static async void RequestInstall(UpdateAsset asset, IWin32Window owner)
        {
            if (IsOwnerBuild)
            {
                DesktopMessage.Show(owner, OwnerBuildMessage, "NightShift");
                return;
            }
            var form = owner as Form;
            var progress = new UpdateProgressForm("Downloading update...");
            if (form != null) progress.Show(form);
            else progress.Show();

            string zipPath = null;
            try
            {
                zipPath = await DownloadAndVerifyAsync(asset,
                    new Progress<(long bytes, long total)>(p =>
                    {
                        if (p.total > 0)
                        {
                            var pct = (int)(p.bytes * 100 / p.total);
                            progress.SetProgress(pct, $"{p.bytes / 1024 / 1024} MB / {p.total / 1024 / 1024} MB");
                        }
                    }),
                    msg => progress.SetStatus(msg));

                if (zipPath == null)
                {
                    progress.Close();
                    DesktopMessage.Show(owner, "Download or verification failed. See NightShift events for details.", "NightShift");
                    return;
                }

                progress.SetStatus("Preparing update...");
                progress.SetProgress(100, "Launching updater...");

                // Launch the separate updater process
                var updaterPath = Path.Combine(AppContext.BaseDirectory, "NightShift.Updater.exe");
                if (!File.Exists(updaterPath))
                {
                    // Fallback: the updater might be in the same folder as the exe
                    updaterPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "NightShift.Updater.exe");
                }

                if (!File.Exists(updaterPath))
                {
                    progress.Close();
                    DesktopMessage.Show(owner, "Updater not found. Please re-download NightShift.", "NightShift");
                    return;
                }

                // Run the updater from a temp copy, so the update can replace NightShift.Updater.exe too
                string updaterRun = Path.Combine(Path.GetTempPath(), "NightShift-Updater-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(updaterPath, updaterRun, true);

                // Pass the zip path, the app folder, and our PID to the updater.
                // BaseDirectory ends in a backslash, and \" would escape the closing quote, so trim it.
                string appFolder = AppContext.BaseDirectory.TrimEnd('\\', '/');
                var args = $"\"{zipPath}\" \"{appFolder}\" {Environment.ProcessId}";
                var psi = new ProcessStartInfo
                {
                    FileName = updaterRun,
                    Arguments = args,
                    UseShellExecute = true
                };

                Process.Start(psi);

                // Close NightShift so the updater can swap files
                Application.Exit();
            }
            catch (Exception ex)
            {
                progress.Close();
                DesktopMessage.Show(owner, "Failed to start update: " + ex.Message, "NightShift");
            }
        }

        /// Simple progress form for update download
        sealed class UpdateProgressForm : Form
        {
            readonly Label status = new Label { AutoSize = true };
            readonly DesktopProgress bar = new DesktopProgress { Maximum = 100, Dock = DockStyle.Fill };   // the Windows bar stays light in dark mode
            readonly Label detail = new Label { AutoSize = true };

            public UpdateProgressForm(string title)
            {
                var p = DesktopStyle.Current;
                Text = title;
                Font = new Font("Segoe UI", 10f);
                BackColor = p.Surface;
                ForeColor = p.Ink;
                detail.ForeColor = p.Muted;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                StartPosition = FormStartPosition.CenterParent;
                MaximizeBox = false;
                MinimizeBox = false;
                ShowInTaskbar = false;
                DesktopStyle.Dress(this);                                        // themed title bar
                float k = DeviceDpi / 96f;
                ClientSize = new Size((int)(420 * k), (int)(130 * k));

                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding((int)(20 * k)), RowCount = 3, ColumnCount = 1, BackColor = p.Surface };
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, (int)(30 * k)));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.Controls.Add(status, 0, 0);
                layout.Controls.Add(bar, 0, 1);
                layout.Controls.Add(detail, 0, 2);
                Controls.Add(layout);

                status.Text = "Starting...";
                detail.Text = "";
            }

            public void SetStatus(string msg) => Ui.Post(this, new Action(() => status.Text = msg));
            public void SetProgress(int pct, string detailText)
            {
                Ui.Post(this, new Action(() =>
                {
                    bar.Value = Math.Clamp(pct, 0, 100);
                    detail.Text = detailText;
                }));
            }
        }

        static string ComputeSha256(string file)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(file);
            var hash = sha.ComputeHash(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        static string GetCurrentVersion()
        {
            return System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        }

        static void SaveLastCheck()
        {
            try
            {
                var data = new { LastCheck = lastCheck, Result = lastResult };
                File.WriteAllText(LastCheckPath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        static UpdateCheckResult LoadLastCheck()
        {
            try
            {
                if (File.Exists(LastCheckPath))
                {
                    var json = File.ReadAllText(LastCheckPath);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("Result", out var r))
                    {
                        return JsonSerializer.Deserialize<UpdateCheckResult>(r.GetRawText());
                    }
                }
            }
            catch { }
            return new UpdateCheckResult();
        }
    }
}