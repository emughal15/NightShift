// PostSchedule.cs - what is waiting to post, in the posters' order, and when the cap and gap say it can go.
// No UI and no network: the Up next page only reads and moves files.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NightShift
{
    public sealed class PostQueue
    {
        public List<PostPlatform> Platforms { get; } = new();
        public List<PostedClip> Recent { get; } = new();
    }

    public sealed class PostPlatform
    {
        public string Name;
        public string Folder;
        public string Problem;
        public List<QueuedClip> Waiting = new();
        public List<QueuedClip> Held = new();
    }

    public sealed class QueuedClip
    {
        public string FileName;
        public string Title;
        public double Score;
        public bool Scored;
        public string When;
        public string Reason;
        public string HandCheck;                                 // set for a "review" row, which Try again must not clear
        public bool CanTryAgain;
        public string ThumbnailPath;
        public string VideoPath;
        public string StageFolder;
    }

    public sealed class PostedClip
    {
        public string Title;
        public string Platform;
        public string When;
        public DateTimeOffset At;
    }

    public static class PostSchedule
    {
        public const string OrderFileName = "post-order.txt";
        static readonly Regex ScoreInName = new Regex(@"(?:^| - )(\d+\.\d\d) - ", RegexOptions.CultureInvariant);
        static readonly string[] Counted = { "posted", "publishing", "review" };
        static readonly string[] HeldStates = { "rejected", "review" };
        static readonly (string Name, string Folder, string Setup, int Cap, double Gap, string[] Platforms, string[] Busy)[] Specs =
        {
            ("Reels", "to-reels", "metapost.json", 4, 3, new[] { "instagram", "facebook" }, new[] { "uploaded", "publishing" }),
            ("YouTube Shorts", "to-shorts", "youtube.json", 6, 2, new[] { "youtube" }, new[] { "uploading", "uploaded" }),
            ("TikTok drafts", "to-tiktok", "tiktok.json", 3, 3, new[] { "tiktok" }, new[] { "uploading", "uploaded" })
        };

        /// When the clip at this place in line can post. "today", "tomorrow", a clock time, or "waits for tomorrow's cap".
        public static string When(DateTimeOffset now, int dailyCap, double gapHours, IReadOnlyList<DateTimeOffset> posts, int place)
        {
            if (place < 0) place = 0;
            var history = new List<DateTimeOffset>(posts ?? Array.Empty<DateTimeOffset>());
            var slot = now;
            bool blocked = false;
            for (int i = 0; i <= place; i++)
            {
                (slot, blocked) = Next(now, dailyCap, gapHours, history);
                if (i < place) history.Add(slot);
            }
            return Label(now, slot, blocked);
        }

        public static PostQueue Load(string configFolder, DateTimeOffset now)
        {
            var queue = new PostQueue();
            foreach (var spec in Specs)
            {
                string stage = string.IsNullOrEmpty(configFolder) ? spec.Folder : Path.Combine(configFolder, spec.Folder);
                var platform = new PostPlatform { Name = spec.Name, Folder = stage };
                queue.Platforms.Add(platform);
                var (cap, gap) = Limits(string.IsNullOrEmpty(configFolder) ? spec.Setup : Path.Combine(configFolder, spec.Setup), spec.Cap, spec.Gap);
                var rows = ReadLog(Path.Combine(stage, "posted.json"), out platform.Problem);
                var clips = new List<Clip>();
                if (Directory.Exists(stage))
                {
                    foreach (string video in Directory.EnumerateFiles(stage, "*.mp4"))
                    {
                        string name = Path.GetFileName(video);
                        var found = ScoreInName.Match(name);
                        var clip = new Clip
                        {
                            FileName = name, VideoPath = video,
                            Title = Caption(configFolder, stage, name),
                            Scored = found.Success, Score = found.Success ? double.Parse(found.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
                            ThumbnailPath = Thumbnail(video)
                        };
                        foreach (var row in rows)
                            if (string.Equals(row.File, name, StringComparison.OrdinalIgnoreCase)) clip.Rows.Add(row);
                        foreach (var row in clip.Rows)
                            if (Is(row.State, spec.Busy)) clip.Started = true;
                        clips.Add(clip);
                    }
                }
                IReadOnlyList<string> pins = Pins(stage);
                clips.Sort((a, b) =>
                {
                    if (a.Started != b.Started) return b.Started.CompareTo(a.Started);
                    int rank = Rank(pins, a.FileName).CompareTo(Rank(pins, b.FileName));
                    if (rank != 0) return rank;
                    int score = b.Score.CompareTo(a.Score);
                    return score != 0 ? score : string.Compare(a.FileName, b.FileName, StringComparison.Ordinal);
                });

                foreach (string destination in spec.Platforms)
                {
                    var history = new List<DateTimeOffset>();
                    foreach (var row in rows)
                        if (string.Equals(row.Platform, destination, StringComparison.OrdinalIgnoreCase) && Is(row.State, Counted) && row.Time is DateTimeOffset at)
                            history.Add(at);
                    foreach (var clip in clips)
                    {
                        var row = RowFor(clip, destination);
                        string state = row?.State ?? "new";
                        if (state == "posted" || Is(state, HeldStates)) continue;
                        if (Is(state, spec.Busy))
                        {
                            clip.Posting = true;
                            if (state == "uploading" || state == "uploaded") history.Add(now);
                            continue;
                        }
                        var (slot, blocked) = Next(now, cap, gap, history);
                        clip.Offers.Add((slot, blocked));
                        history.Add(slot);
                    }
                }
                foreach (var clip in clips)
                {
                    if (clip.Offers.Count > 0 || clip.Posting)
                    {
                        var view = View(clip, stage);
                        view.When = clip.Posting ? "posting now" : Label(now, Soonest(clip).slot, Soonest(clip).blocked);
                        platform.Waiting.Add(view);
                    }
                    string reason = HeldReason(clip);
                    if (reason.Length > 0)
                    {
                        var held = View(clip, stage);
                        held.Reason = reason;
                        bool review = HasState(clip, "review");
                        held.CanTryAgain = HasState(clip, "rejected") && !review;
                        if (review)
                            held.HandCheck = "Check Instagram/Facebook first, then fix posted.json by hand";
                        platform.Held.Add(held);
                    }
                }
                foreach (var row in rows)
                {
                    if (row.State != "posted" || row.Time is not DateTimeOffset at || at < now.AddDays(-7)) continue;
                    queue.Recent.Add(new PostedClip
                    {
                        Title = Caption(configFolder, stage, row.File ?? ""),
                        Platform = PlatformName(row.Platform),
                        When = at.ToLocalTime().ToString("MMM d, h:mm tt", CultureInfo.CurrentCulture),
                        At = at
                    });
                }
                RememberPostedFiles(queue, configFolder, stage, spec.Name, now, rows);
            }
            queue.Recent.Sort((a, b) => b.At.CompareTo(a.At));
            return queue;
        }

        public static void PostFirst(string stageFolder, string fileName)
        {
            fileName = Bare(fileName);
            if (!File.Exists(Path.Combine(stageFolder, fileName)))
                throw new IOException("That clip is no longer in the folder.");
            var names = ReadNames(Path.Combine(stageFolder, OrderFileName));
            names.RemoveAll(name => name == fileName);
            names.Insert(0, fileName);
            Atomic(Path.Combine(stageFolder, OrderFileName), string.Join("\n", names) + "\n");
        }

        /// Drops "rejected" rows for this clip. A "review" row is left in place: that upload may already be live.
        public static void TryAgain(string stageFolder, string fileName)
        {
            fileName = Bare(fileName);
            string path = Path.Combine(stageFolder, "posted.json");
            if (!File.Exists(path)) return;
            JsonNode root;
            try { root = JsonNode.Parse(File.ReadAllText(path)); }
            catch (JsonException) { throw new IOException("posted.json could not be read. It was left unchanged."); }
            if (root is not JsonArray rows) throw new IOException("posted.json is not a list. It was left unchanged.");
            for (int i = rows.Count - 1; i >= 0; i--)
            {
                if (rows[i] is not JsonObject row) continue;
                string file = row["file"]?.ToString();
                string state = row["state"]?.ToString();
                if (string.Equals(file, fileName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(state, "rejected", StringComparison.OrdinalIgnoreCase))
                    rows.RemoveAt(i);
            }
            Atomic(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }

        /// Moves the clip and its caption back to to-upload. Nothing is deleted.
        public static void ReturnToUpload(string configFolder, string stageFolder, string fileName)
        {
            fileName = Bare(fileName);
            string video = Path.Combine(stageFolder, fileName);
            if (!File.Exists(video)) throw new IOException("That clip is no longer in the folder.");
            string upload = Path.Combine(configFolder, "to-upload");
            Directory.CreateDirectory(upload);
            MoveUnique(video, Path.Combine(upload, fileName));
            string stem = Path.GetFileNameWithoutExtension(fileName);
            foreach (string ext in new[] { ".txt", ".jpg", ".jpeg", ".png" })
            {
                string side = Path.Combine(stageFolder, stem + ext);
                if (File.Exists(side)) MoveUnique(side, Path.Combine(upload, stem + ext));
            }
            string order = Path.Combine(stageFolder, OrderFileName);
            if (File.Exists(order))
            {
                var names = ReadNames(order);
                if (names.RemoveAll(name => name == fileName) > 0)
                    Atomic(order, names.Count == 0 ? "" : string.Join("\n", names) + "\n");
            }
        }

        sealed class Clip
        {
            public string FileName, Title, VideoPath, ThumbnailPath;
            public double Score;
            public bool Scored, Started, Posting;
            public List<LogRow> Rows = new();
            public List<(DateTimeOffset slot, bool blocked)> Offers = new();
        }

        sealed class LogRow
        {
            public string File, Platform, State, Error;
            public DateTimeOffset? Time;
        }

        static (DateTimeOffset slot, bool blockedByCap) Next(DateTimeOffset now, int dailyCap, double gapHours, IReadOnlyList<DateTimeOffset> posts)
        {
            var gap = TimeSpan.FromHours(gapHours < 0 ? 0 : gapHours);
            var earliest = now;
            foreach (var post in posts)
            {
                var after = post.ToOffset(now.Offset) + gap;
                if (after > earliest) earliest = after;
            }
            bool blocked = false;
            for (int guard = 0; guard < 370 && CountOn(posts, earliest) >= dailyCap; guard++)
            {
                blocked = true;
                var midnight = new DateTimeOffset(earliest.Date.AddDays(1), earliest.Offset);
                var hopped = midnight;
                foreach (var post in posts)
                {
                    var after = post.ToOffset(earliest.Offset) + gap;
                    if (after > hopped) hopped = after;
                }
                if (hopped <= earliest) hopped = midnight.AddDays(1);
                earliest = hopped;
            }
            return (earliest, blocked);
        }

        static int CountOn(IReadOnlyList<DateTimeOffset> posts, DateTimeOffset day)
        {
            int count = 0;
            foreach (var post in posts)
                if (post.ToOffset(day.Offset).Date == day.Date) count++;
            return count;
        }

        static string Label(DateTimeOffset now, DateTimeOffset slot, bool blockedByCap)
        {
            slot = slot.ToOffset(now.Offset);
            if (slot.Date == now.Date)
                return slot <= now.AddMinutes(1) ? "today" : slot.ToString("h:mm tt", CultureInfo.InvariantCulture);
            if (slot.Date == now.Date.AddDays(1))
                return blockedByCap ? "waits for tomorrow's cap" : "tomorrow";
            return slot.ToString("MMM d", CultureInfo.InvariantCulture);
        }

        static (DateTimeOffset slot, bool blocked) Soonest(Clip clip)
        {
            var best = clip.Offers[0];
            foreach (var offer in clip.Offers)
                if (offer.slot < best.slot) best = offer;
            return best;
        }

        static QueuedClip View(Clip clip, string stage) => new QueuedClip
        {
            FileName = clip.FileName, Title = clip.Title, Score = clip.Score, Scored = clip.Scored,
            ThumbnailPath = clip.ThumbnailPath, VideoPath = clip.VideoPath, StageFolder = stage
        };

        static bool HasState(Clip clip, string state)
        {
            foreach (var row in clip.Rows)
                if (string.Equals(row.State, state, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string HeldReason(Clip clip)
        {
            var parts = new List<string>();
            foreach (var row in clip.Rows)
            {
                if (!Is(row.State, HeldStates)) continue;
                string why = string.IsNullOrWhiteSpace(row.Error) ? "Held" : row.Error.Trim();
                parts.Add(PlatformName(row.Platform) + ": " + why);
            }
            return string.Join(" ", parts);
        }

        static LogRow RowFor(Clip clip, string platform)
        {
            foreach (var row in clip.Rows)
                if (string.Equals(row.Platform, platform, StringComparison.OrdinalIgnoreCase)) return row;
            return null;
        }

        static void RememberPostedFiles(PostQueue queue, string configFolder, string stage, string platformName, DateTimeOffset now, List<LogRow> rows)
        {
            string archive = Path.Combine(stage, "_posted");
            if (!Directory.Exists(archive)) return;
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
                if (row.State == "posted" && !string.IsNullOrEmpty(row.File)) known.Add(row.File);
            foreach (string video in Directory.EnumerateFiles(archive, "*.mp4", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(video);
                if (known.Contains(name)) continue;
                var at = new DateTimeOffset(File.GetLastWriteTimeUtc(video), TimeSpan.Zero);
                if (at < now.AddDays(-7)) continue;
                queue.Recent.Add(new PostedClip
                {
                    Title = Caption(configFolder, stage, name),
                    Platform = platformName,
                    When = at.ToLocalTime().ToString("MMM d, h:mm tt", CultureInfo.CurrentCulture),
                    At = at
                });
                known.Add(name);
            }
        }

        static (int cap, double gap) Limits(string path, int cap, double gap)
        {
            if (!File.Exists(path)) return (cap, gap);
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return (cap, gap);
                if (doc.RootElement.TryGetProperty("daily_cap", out var daily) && daily.TryGetInt32(out int n) && n >= 1) cap = n;
                if (doc.RootElement.TryGetProperty("gap_hours", out var hours) && hours.TryGetDouble(out double h) && h >= 0 && !double.IsNaN(h) && !double.IsInfinity(h))
                    gap = h;
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException) { }
            return (cap, gap);
        }

        static List<LogRow> ReadLog(string path, out string problem)
        {
            problem = null;
            var rows = new List<LogRow>();
            if (!File.Exists(path)) return rows;
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(path));
                if (root is not JsonArray array)
                {
                    problem = "posted.json is not a list, so held clips here stay hidden until it is fixed.";
                    return rows;
                }
                foreach (var item in array)
                {
                    if (item is not JsonObject row) continue;
                    DateTimeOffset? at = null;
                    if (DateTimeOffset.TryParse(row["time"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                        at = parsed;
                    rows.Add(new LogRow
                    {
                        File = row["file"]?.ToString(), Platform = row["platform"]?.ToString(),
                        State = row["state"]?.ToString() ?? "new", Error = row["error"]?.ToString(), Time = at
                    });
                }
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                problem = "posted.json could not be read, so held clips here stay hidden until it is fixed.";
            }
            return rows;
        }

        static string Caption(string configFolder, string stage, string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            string txt = Path.ChangeExtension(fileName, ".txt");
            foreach (string dir in CaptionDirs(configFolder, stage))
            {
                string path = Path.Combine(dir, txt);
                if (!File.Exists(path)) continue;
                try
                {
                    foreach (string line in File.ReadLines(path))
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length > 0) return trimmed;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            return Path.GetFileNameWithoutExtension(fileName);
        }

        static IEnumerable<string> CaptionDirs(string configFolder, string stage)
        {
            yield return stage;
            if (!string.IsNullOrEmpty(configFolder)) yield return Path.Combine(configFolder, "to-upload");
            string archive = Path.Combine(stage, "_posted");
            if (!Directory.Exists(archive)) yield break;
            yield return archive;
            foreach (string sub in Directory.EnumerateDirectories(archive)) yield return sub;
        }

        static string Thumbnail(string videoPath)
        {
            string dir = Path.GetDirectoryName(videoPath) ?? "";
            string name = Path.GetFileNameWithoutExtension(videoPath);
            foreach (string ext in new[] { ".jpg", ".jpeg", ".png" })
            {
                string beside = Path.Combine(dir, name + ext);
                if (File.Exists(beside)) return beside;
            }
            string cached = Path.Combine(dir, "thumbs", name + ".jpg");
            return File.Exists(cached) ? cached : null;
        }

        static IReadOnlyList<string> Pins(string stage)
        {
            string path = Path.Combine(stage, OrderFileName);
            if (!File.Exists(path)) return null;
            return ReadNames(path);
        }

        static List<string> ReadNames(string path)
        {
            var names = new List<string>();
            if (!File.Exists(path)) return names;
            foreach (string line in File.ReadAllLines(path))
            {
                string name = line.Trim();
                if (name.Length > 0 && !names.Contains(name)) names.Add(name);
            }
            return names;
        }

        static int Rank(IReadOnlyList<string> pins, string fileName)
        {
            if (pins == null) return 0;
            for (int i = 0; i < pins.Count; i++)
                if (pins[i] == fileName) return i;
            return pins.Count;
        }

        static string PlatformName(string platform) => platform switch
        {
            "instagram" => "Instagram",
            "facebook" => "Facebook",
            "youtube" => "YouTube",
            "tiktok" => "TikTok",
            _ => string.IsNullOrWhiteSpace(platform) ? "Posted" : platform
        };

        static bool Is(string state, string[] options)
        {
            foreach (string option in options)
                if (string.Equals(state, option, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string Bare(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || fileName != Path.GetFileName(fileName))
                throw new IOException("That clip is not in the posting folder.");
            return fileName;
        }

        static void MoveUnique(string source, string dest)
        {
            string dir = Path.GetDirectoryName(dest);
            string name = Path.GetFileNameWithoutExtension(dest);
            string ext = Path.GetExtension(dest);
            string target = dest;
            for (int n = 2; File.Exists(target) && n < 1000; n++)
                target = Path.Combine(dir, name + " (" + n + ")" + ext);
            if (File.Exists(target)) throw new IOException(Path.GetFileName(source) + " is already in to-upload.");
            File.Move(source, target);
        }

        static void Atomic(string path, string text)
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, text);
            File.Move(temp, path, true);
        }
    }
}
