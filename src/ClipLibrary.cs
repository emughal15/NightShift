using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NightShift
{
    public enum ClipRunStatus { NotStarted, Running, Failed, Done, Stopped }

    public sealed record ClipVariant(string Layout, string FilePath);

    /// Trigger: what set a live clip off (chat, loud, command for !clip, hotkey). Streamer: whose clip it is, when known.
    /// Made: when the clip file was written (the Clips page date filter).
        public sealed record LibraryClip(int Number, string Title, double Duration, double? Score, string Reason,
        IReadOnlyList<ClipVariant> Variants, string Hook = null, string Trigger = null, string Streamer = null, DateTime Made = default,
        bool TwoPov = false)
    {
        public string FilePath => Variants[0].FilePath;

        /// The card label for a stacked two-POV clip.
        public string PovLabel => TwoPov ? "2 POV" : "";

        /// The trigger as the clip card shows it.
        public string TriggerLabel => Trigger switch
        {
            "command" => "!clip",
            "chat" or "loud" or "hotkey" => Trigger,
            _ => null
        };
    }

    public sealed record ClipRun(string Folder, string Title, string Source, DateTime Date, ClipRunStatus Status, bool Live,
        IReadOnlyList<LibraryClip> Clips, string Streamer = "")
    {
        public bool CanDelete => Status != ClipRunStatus.Running;

        /// Whose clip this is: the clip's own channel (Top clips mixes channels), else the run's.
        public string StreamerOf(LibraryClip clip) => !string.IsNullOrWhiteSpace(clip.Streamer) ? clip.Streamer : Streamer ?? "";
    }

    public static class ClipLibrary
    {
        static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        sealed record Manifest(string Source, bool Live, string Layout, string Channel = null);
        sealed record SourceInfo(string Channel, string Uploader);
        sealed record LiveGroup(string[] Folders, string Pov = null);
        sealed record ClipDetails(double Start, double End, double? Score, string Title, string Reason, bool Deleted, string[] Variants,
            string Hook = null, string Trigger = null, string Channel = null, bool Pov = false);
        const string FitSuffix = " (fit)";

        public static string CombinedFolder(string clipsFolder) => Path.Combine(clipsFolder, "combined");

        public static IReadOnlyList<string> LoadCombined(string clipsFolder) =>
            Read(() => Directory.GetFiles(CombinedFolder(clipsFolder), "*.mp4")
                .Where(path => !Path.GetFileName(path).StartsWith(".partial-", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc).ThenBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray())
                ?? Array.Empty<string>();

        public static IReadOnlyList<ClipRun> Load(string clipsFolder, string runningFolder = null)
        {
            var runs = new List<ClipRun>();
            var active = RunningFolders(runningFolder);
            foreach (string folder in Read(() => Directory.GetDirectories(clipsFolder)) ?? Array.Empty<string>())
            {
                string name = Path.GetFileName(folder);
                if (name.StartsWith('.') || string.Equals(name, "combined", StringComparison.OrdinalIgnoreCase)) continue;
                var run = Read(() => LoadRun(folder, active.Contains(Path.GetFullPath(folder))));
                if (run != null) runs.Add(run);
            }
            return runs.OrderByDescending(run => run.Date).ThenByDescending(run => run.Folder, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static HashSet<string> RunningFolders(string runningFolder)
        {
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(runningFolder)) return active;
            string group = Path.TrimEndingDirectorySeparator(Path.GetFullPath(runningFolder));
            string parent = Path.GetDirectoryName(group);
            if (!string.Equals(Path.GetFileName(parent), ".live-groups", StringComparison.OrdinalIgnoreCase))
            {
                active.Add(group);
                return active;
            }
            string root = Path.GetDirectoryName(parent);
            var manifest = ReadJson<LiveGroup>(Path.Combine(group, "group.json"));
            var listed = new List<string>(manifest?.Folders ?? Array.Empty<string>());
            if (!string.IsNullOrWhiteSpace(manifest?.Pov)) listed.Add(manifest.Pov);
            foreach (string folder in listed)
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                try
                {
                    string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder, root));
                    if (string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase)) active.Add(path);
                }
                catch (ArgumentException) { }
            }
            return active;
        }

        static ClipRun LoadRun(string folder, bool running)
        {
            string manifest = Path.Combine(folder, "clipper-job.json");
            string detailsPath = Path.Combine(folder, "clips.json");
            bool hasDetails = File.Exists(detailsPath);
            bool done = File.Exists(Path.Combine(folder, "result.txt"));
            if (!done && !running && !hasDetails && !File.Exists(manifest)) return null;

            var job = ReadJson<Manifest>(manifest);
            string source = job?.Source ?? "";
            string title = Read(() => ReadText(Path.Combine(folder, "video_title.txt")))?.Trim();
            if (string.IsNullOrWhiteSpace(title)) title = string.IsNullOrWhiteSpace(source) ? Path.GetFileName(folder) : source;
            DateTime date = RunDate(folder);
            bool live = job?.Live == true;
            bool watched = live && (File.Exists(Path.Combine(folder, "chat.log")) || Directory.Exists(Path.Combine(folder, "buffer")));
            bool failed = done && Read(() => ReadText(Path.Combine(folder, "result.txt")))?.StartsWith("RESULT: FAIL", StringComparison.Ordinal) == true;
            var status = running ? ClipRunStatus.Running : failed ? ClipRunStatus.Failed : done ? ClipRunStatus.Done :
                live && (hasDetails || watched) ? ClipRunStatus.Stopped :   // a live watch that was stopped keeps its clips
                hasDetails ? ClipRunStatus.Failed : ClipRunStatus.NotStarted;

            var details = ReadJson<ClipDetails[]>(detailsPath) ?? Array.Empty<ClipDetails>();
            var files = Read(() => Directory.GetFiles(Path.Combine(folder, "clips"), "*.mp4")) ?? Array.Empty<string>();
            var byNumber = new SortedDictionary<int, List<string>>();
            foreach (string file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                int separator = name.IndexOf(" - ", StringComparison.Ordinal);
                if (separator <= 0 || !int.TryParse(name.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture,
                    out int number) || number < 1) continue;
                if (!byNumber.TryGetValue(number, out var group)) byNumber[number] = group = new List<string>();
                group.Add(file);
            }
            var clips = new List<LibraryClip>();
            foreach (var (number, paths) in byNumber)
            {
                var detail = number <= details.Length ? details[number - 1] : null;
                if (detail?.Deleted == true) continue;
                // One file only: a re-cut clip, or a "both" run where no facecam was found
                bool single = detail?.Variants is { Length: 1 } only && only[0] != "split";
                if ((job?.Layout == "both" && !single) || detail?.Variants?.Contains("split") == true)
                    clips.Add(MakeClip(number, detail, PairedVariants(number, paths, detail?.Title)));
                else
                    foreach (string path in paths)
                        clips.Add(MakeClip(number, detail, new[] { new ClipVariant("", path) }));
            }
            string streamer = job?.Channel;                                  // a live run's channel
            if (string.IsNullOrWhiteSpace(streamer) && File.Exists(Path.Combine(folder, "source.json")))
            {
                var info = ReadJson<SourceInfo>(Path.Combine(folder, "source.json"));    // a video link: who uploaded it
                streamer = !string.IsNullOrWhiteSpace(info?.Channel) ? info.Channel : info?.Uploader;
            }
            return new ClipRun(folder, title, source, date, status, live, clips, (streamer ?? "").Trim());
        }

        static LibraryClip MakeClip(int number, ClipDetails detail, IReadOnlyList<ClipVariant> variants)
        {
            var first = variants[0];
            string title = Path.GetFileNameWithoutExtension(first.FilePath);
            title = title[(title.IndexOf(" - ", StringComparison.Ordinal) + 3)..];
            if (first.Layout == "fit") title = title[..^FitSuffix.Length];
            double duration = detail == null ? 0 : detail.End - detail.Start;
            DateTime made = default;
            try { made = File.GetLastWriteTime(first.FilePath); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { }
            return new LibraryClip(number, string.IsNullOrWhiteSpace(detail?.Title) ? title : detail.Title,
                double.IsFinite(duration) && duration > 0 ? duration : 0, detail?.Score, detail?.Reason ?? "", variants,
                detail?.Hook, detail?.Trigger, detail?.Channel, made, detail?.Pov == true);
        }

        static IReadOnlyList<ClipVariant> PairedVariants(int number, List<string> paths, string title)
        {
            string FitName(string stem) => stem + FitSuffix + ".mp4";
            string Stem(string path) => Path.GetFileNameWithoutExtension(path);
            string Named(string name) => paths.FirstOrDefault(path => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
            string split = paths.FirstOrDefault(path => Named(FitName(Stem(path))) != null);
            if (split != null)
                return new[] { new ClipVariant("split", split), new ClipVariant("fit", Named(FitName(Stem(split)))) };

            if (title != null)
            {
                var safe = new StringBuilder();
                int count = 0;
                foreach (var rune in Regex.Replace(title, @"[<>:""/\\|?*\x00-\x1f]", "").Trim(' ', '.').EnumerateRunes())
                {
                    if (count++ == 80) break;
                    safe.Append(rune.ToString());
                }
                string fileTitle = safe.ToString().TrimEnd(' ', '.');
                string stem = number.ToString("D2", CultureInfo.InvariantCulture) + " - " + (fileTitle.Length == 0 ? "Highlight" : fileTitle);
                string fit = Named(FitName(stem));
                if (fit != null) return new[] { new ClipVariant("fit", fit) };
            }
            return new[] { new ClipVariant("split", paths[0]) };
        }

        public static string ThumbnailPath(string folder, int number, ClipVariant variant) => Path.Combine(folder, "thumbs",
            number.ToString("D2", CultureInfo.InvariantCulture) + (variant.Layout == "fit" ? "-fit.jpg" : ".jpg"));

        // The ready-to-post text (description, credit line, hashtags) written next to the clip.
        public static string DescriptionPath(LibraryClip clip)
        {
            var main = clip.Variants.FirstOrDefault(variant => variant.Layout != "fit");  // the file named exactly after the title
            string path = (main ?? clip.Variants[0]).FilePath;
            string name = Path.GetFileNameWithoutExtension(path);
            if (main == null && name.EndsWith(" (fit)", StringComparison.Ordinal)) name = name[..^6];
            return Path.Combine(Path.GetDirectoryName(path) ?? "", name + ".txt");
        }

        public static string ShareText(LibraryClip clip)
        {
            try
            {
                string path = DescriptionPath(clip);
                if (File.Exists(path))
                {
                    string text = File.ReadAllText(path).Trim();
                    if (text.Length > 0) return text;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return clip.Title;
        }

        /// The raw footage kept for re-cutting a live clip (moments\NN.mp4 and the times and words it was cut with).
        static string[] MomentFiles(string folder, int number)
        {
            string stem = Path.Combine(folder, "moments", number.ToString("D2", CultureInfo.InvariantCulture));
            return new[] { stem + ".mp4", stem + ".json" };
        }

        /// The layout a clip was last rendered with: its own (after a re-cut), else the run's. "both" shows as split.
        public static string LayoutOf(string folder, int number)
        {
            var details = ReadJson<ClipDetails[]>(Path.Combine(folder, "clips.json"));
            var own = details != null && number >= 1 && number <= details.Length ? details[number - 1]?.Variants : null;
            string layout = own is { Length: > 0 } ? own[0] : ReadJson<Manifest>(Path.Combine(folder, "clipper-job.json"))?.Layout;
            return layout == "both" ? "split" : string.IsNullOrEmpty(layout) ? "fit" : layout;
        }

        /// A clip can be trimmed or re-laid-out when its original footage is still there.
        public static bool CanRecut(string folder, int number) =>
            MomentFiles(folder, number).All(File.Exists) || File.Exists(Path.Combine(folder, "source.mp4"));

        /// The 1080x1920 cover clipper.py makes next to a clip; a translated copy's is in that language's folder.
        public static string CoverPath(string folder, int number, string language = null) =>
            Path.Combine(folder, "clips", language ?? "", "cover-" + number.ToString("D2", CultureInfo.InvariantCulture) + ".jpg");

        public static void RecycleClipFiles(string folder, LibraryClip clip, Action<string> recycle)
        {
            string description = DescriptionPath(clip);
            if (File.Exists(description)) recycle(description);
            string cover = CoverPath(folder, clip.Number);
            if (File.Exists(cover)) recycle(cover);
            foreach (string moment in MomentFiles(folder, clip.Number))
                if (File.Exists(moment)) recycle(moment);
            foreach (var variant in clip.Variants)
                if (File.Exists(variant.FilePath)) recycle(variant.FilePath);
            var layouts = clip.Variants[0].Layout == "" ? clip.Variants :
                new[] { new ClipVariant("split", ""), new ClipVariant("fit", "") };
            foreach (var variant in layouts)
            {
                string thumb = ThumbnailPath(folder, clip.Number, variant);
                if (File.Exists(thumb)) recycle(thumb);
            }
        }

        static DateTime RunDate(string folder)
        {
            string name = Path.GetFileName(folder);
            if (name.Length >= 21 && DateTime.TryParseExact(name[..21], "yyyy-MM-dd_HHmmss_fff", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date)) return date;
            if (name.Length >= 10 && DateTime.TryParseExact(name[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date)) return date;
            return Directory.GetCreationTime(folder);
        }

        static T ReadJson<T>(string path) where T : class =>
            Read(() => JsonSerializer.Deserialize<T>(ReadText(path), JsonOptions));

        static string ReadText(string path)
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file); // a live worker can replace metadata while the page reads it
            return reader.ReadToEnd();
        }

        internal static void SetDeleted(string folder, int number, bool deleted)
        {
            string path = Path.Combine(folder, "clips.json");
            JsonArray entries;
            try { entries = JsonNode.Parse(ReadText(path)) as JsonArray; }
            catch (Exception ex) when (ex is JsonException || ex is FileNotFoundException)
            {
                throw new IOException("This run's clip metadata could not be read.", ex);
            }
            if (entries == null || number < 1 || number > entries.Count || entries[number - 1] is not JsonObject entry)
                throw new IOException("This clip has no metadata entry to mark as deleted.");
            if (deleted) entry["deleted"] = true;
            else entry.Remove("deleted");
            var options = new JsonSerializerOptions(JsonSerializerOptions.Default) { WriteIndented = true };
            string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".json.tmp");
            try
            {
                File.WriteAllText(temp, entries.ToJsonString(options) + Environment.NewLine);
                File.Replace(temp, path, null);
            }
            finally { File.Delete(temp); }
        }

        static T Read<T>(Func<T> read) where T : class
        {
            try { return read(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                return null; // a run can be incomplete, unreadable or removed during a refresh
            }
        }
    }
}
