// HelpPack.cs - Settings > Get help: one zip a buyer can send to support. It holds the app version and setup checks,
// nightshift.json with every secret hidden, and the newest logs. Sign-in files, the license key and clip videos never go in.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NightShift
{
    public static class HelpPack
    {
        public const int MaxLogs = 20;                                   // the newest log files
        public const long MaxLogBytes = 2 * 1024 * 1024;                 // each cut to its last 2 MB
        public const string Hidden = "***";

        // A setting whose name says it holds a secret. "Hotkey" ends in "key" but is not one.
        static readonly Regex SecretName = new(@"webhook|token|secret|password|topic|apikey|(?<!hot)key$", RegexOptions.IgnoreCase);
        // A web address that carries a secret: a token in the query, or a Discord/Slack webhook path.
        static readonly Regex SecretUrl = new(@"[?&#](?:access_token|token|key|api_key|secret|sig|signature|auth|password|code)=|/api/webhooks/|hooks\.slack\.com",
            RegexOptions.IgnoreCase);
        static readonly Regex Url = new(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase);
        // Sign-ins and the license: never sent, whatever folder they turn up in.
        static readonly string[] NeverNames = { "youtube.json", "tiktok.json", "metapost.json", "license.json", "pro-license.json" };
        static readonly string[] VideoTypes = { ".mp4", ".mkv", ".mov", ".webm", ".ts", ".flv", ".avi", ".m4a", ".wav", ".mp3" };

        /// nightshift.json with secret values replaced by ***. Keeps the layout so support can read the settings.
        public static string Mask(string json)
        {
            JsonNode root;
            try { root = JsonNode.Parse(json); }
            catch (JsonException) { return MaskText(json, Array.Empty<string>()); }    // a broken file: hide what looks secret
            if (root == null) return "";
            MaskNode(root);
            return root.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping   // "Ctrl+Alt+C", not +
            });
        }

        static void MaskNode(JsonNode node)
        {
            if (node is JsonObject obj)
            {
                foreach (var name in obj.Select(pair => pair.Key).ToList())
                {
                    var value = obj[name];
                    if (value is JsonValue scalar && scalar.TryGetValue(out string text))
                    {
                        if (text.Length > 0 && SecretName.IsMatch(name)) obj[name] = Hidden;
                        else if (text.Length > 0) obj[name] = MaskUrls(text);
                    }
                    else if (value != null) MaskNode(value);
                }
            }
            else if (node is JsonArray array)
            {
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue scalar && scalar.TryGetValue(out string text)) array[i] = MaskUrls(text);
                    else if (array[i] != null) MaskNode(array[i]);
                }
            }
        }

        /// Web addresses with a token or webhook in them become ***; other text is kept.
        public static string MaskUrls(string text) =>
            string.IsNullOrEmpty(text) ? text ?? "" : Url.Replace(text, match => SecretUrl.IsMatch(match.Value) ? Hidden : match.Value);

        /// The secret values in nightshift.json, so they can be hidden wherever a log repeats them.
        public static IReadOnlyList<string> Secrets(string json)
        {
            var found = new List<string>();
            void Walk(JsonNode node)
            {
                if (node is JsonObject obj)
                    foreach (var pair in obj)
                    {
                        if (pair.Value is JsonValue scalar && scalar.TryGetValue(out string text))
                        {
                            if (text.Trim().Length >= 6 && SecretName.IsMatch(pair.Key)) found.Add(text.Trim());
                        }
                        else if (pair.Value != null) Walk(pair.Value);
                    }
                else if (node is JsonArray array)
                    foreach (var item in array) if (item != null) Walk(item);
            }
            try { Walk(JsonNode.Parse(json)); }
            catch (JsonException) { }
            return found.Distinct().OrderByDescending(s => s.Length).ToList();
        }

        static string MaskText(string text, IReadOnlyList<string> secrets)
        {
            foreach (string secret in secrets) text = text.Replace(secret, Hidden, StringComparison.Ordinal);
            return MaskUrls(text);
        }

        /// True for a file that must never leave the PC in a help file.
        public static bool Never(string path)
        {
            string name = Path.GetFileName(path) ?? "";
            return NeverNames.Contains(name, StringComparer.OrdinalIgnoreCase)
                || VideoTypes.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
                || name.Contains("license", StringComparison.OrdinalIgnoreCase);
        }

        /// The newest log files, newest first (at most MaxLogs).
        public static IReadOnlyList<FileInfo> RecentLogs(string logsFolder)
        {
            try
            {
                if (string.IsNullOrEmpty(logsFolder) || !Directory.Exists(logsFolder)) return Array.Empty<FileInfo>();
                return new DirectoryInfo(logsFolder).GetFiles("*", SearchOption.TopDirectoryOnly)
                    .Where(file => !Never(file.FullName) && (file.Attributes & FileAttributes.Hidden) == 0)
                    .OrderByDescending(file => file.LastWriteTimeUtc).Take(MaxLogs).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return Array.Empty<FileInfo>(); }
        }

        /// The one line shown before saving: what the zip will hold.
        public static string Describe(Config cfg)
        {
            int logs = RecentLogs(cfg.LogsFolder).Count;
            return "about.txt (version and setup checks), nightshift.json (keys, tokens and webhooks hidden) and " +
                (logs == 1 ? "1 log file" : logs + " log files") + ". No sign-ins, license key or videos.";
        }

        /// Where the zip goes: the Desktop, named by the time.
        public static string DefaultPath(DateTime now)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop)) desktop = Path.GetTempPath();
            return Path.Combine(desktop, "NightShift-help-" + now.ToString("yyyy-MM-dd_HHmm") + ".zip");
        }

        /// Writes the zip. Returns the names inside it.
        public static IReadOnlyList<string> Make(Config cfg, string zipPath, string about)
        {
            var names = new List<string>();
            string json = cfg.FilePath != null && File.Exists(cfg.FilePath) ? ReadShared(cfg.FilePath) : null;
            var secrets = json == null ? Array.Empty<string>() : Secrets(json);
            string temp = zipPath + ".partial";
            File.Delete(temp);
            try
            {
                using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                {
                    void AddText(string name, string text)
                    {
                        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                        writer.Write(text);
                        names.Add(name);
                    }
                    AddText("about.txt", about ?? "");
                    if (json != null) AddText("nightshift.json", Mask(json));
                    foreach (var log in RecentLogs(cfg.LogsFolder))
                    {
                        string text;
                        try { text = ReadTail(log.FullName, MaxLogBytes); }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; }
                        AddText("logs/" + log.Name, MaskText(text, secrets));
                    }
                }
                File.Move(temp, zipPath, true);
            }
            finally { File.Delete(temp); }
            return names;
        }

        /// The last `bytes` of a file (a running job may still be writing it), starting at a whole line.
        public static string ReadTail(string path, long bytes)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bool cut = file.Length > bytes;
            if (cut) file.Seek(-bytes, SeekOrigin.End);
            using var reader = new StreamReader(file, Encoding.UTF8, true);
            string text = reader.ReadToEnd();
            if (cut)
            {
                int line = text.IndexOf('\n');
                text = "(older lines cut)\n" + (line >= 0 && line < 4096 ? text[(line + 1)..] : text);
            }
            return text;
        }

        static string ReadShared(string path)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            return reader.ReadToEnd();
        }

        /// about.txt: what support needs first. The setup checks are the same ones the setup wizard runs.
        public static async Task<string> About(Config cfg, CancellationToken token)
        {
            var sb = new StringBuilder();
            string version = typeof(HelpPack).Assembly.GetName().Version?.ToString(3) ?? "?";
            sb.AppendLine(Edition.Name + " " + version);
            sb.AppendLine("Build: " + (AppInfo.IsPackaged ? "Microsoft Store package" : "portable"));
            sb.AppendLine("Windows: " + System.Runtime.InteropServices.RuntimeInformation.OSDescription + " (" + Environment.OSVersion.Version + ")");
            sb.AppendLine(".NET: " + Environment.Version);
            string gpu = SetupTools.GpuName();
            sb.AppendLine("GPU: " + (gpu.Length > 0 ? gpu : "not reported"));
            sb.AppendLine("Made: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm zzz"));
            sb.AppendLine();
            sb.AppendLine("Setup checks:");
            async Task Line(string name, Func<Task<SetupResult>> check)
            {
                SetupResult result;
                try { result = await check(); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { result = new SetupResult(SetupStatus.Broken, ex.Message); }
                sb.AppendLine("  " + name + ": " + result.Status + " - " + result.Detail);
            }
            await Line("Python", () => SetupTools.CheckPython(cfg, token));
            await Line("FFmpeg", () => SetupTools.CheckFfmpeg(cfg, token));
            await Line("Node.js", () => SetupTools.CheckNode(token));
            await Line("Whisper", () => Task.FromResult(SetupTools.CheckWhisper(SetupTools.WhisperModelFor(gpu))));
            await Line("Ollama", () => SetupTools.CheckOllama(cfg, token));
            return sb.ToString();
        }
    }
}
