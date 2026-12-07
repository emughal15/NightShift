// ClipAlerts.cs - "Tell me about clips scoring at least 3.0". Every so often the main window scans the clips folder; a
// new clip at or over the score is held up to a minute so a burst (3 or more) goes out as one message. The IDs of the
// clips already seen are kept in clip-alerts.json next to nightshift.json, so a restart or a re-cut never repeats one.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace NightShift
{
    /// One alert to send. Folder and Number say which clip clicking the Windows pop-up opens (the best one in a batch).
    public sealed record ClipAlertMessage(string Title, string Text, string Thumbnail, string Folder, int Number, int Count);

    public sealed class ClipAlerts
    {
        public const string FileName = "clip-alerts.json";
        public const int BatchSize = 3;                                 // this many or more within the hold: one message
        public const long MaxAttachmentBytes = 8L * 1024 * 1024;        // Discord's upload limit without Nitro
        public static readonly TimeSpan Hold = TimeSpan.FromSeconds(60);
        const int MaxListed = 10;

        sealed record Waiting(string Id, ClipRun Run, LibraryClip Clip, DateTime Found);

        readonly string path;
        readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        readonly List<Waiting> waiting = new();
        readonly List<Waiting> sending = new();                    // handed to the caller, not confirmed sent yet

        public ClipAlerts(string configFolder)
        {
            path = Path.Combine(configFolder ?? "", FileName);
            try
            {
                if (File.Exists(path))
                    foreach (string id in JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? Array.Empty<string>())
                        if (!string.IsNullOrWhiteSpace(id)) seen.Add(id);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { }
        }

        /// A clip's ID: its run folder's name and its number. A re-cut keeps both, so it never alerts twice.
        public static string IdOf(ClipRun run, LibraryClip clip) =>
            Path.GetFileName(Path.TrimEndingDirectorySeparator(run.Folder)) + "#" + clip.Number.ToString(CultureInfo.InvariantCulture);

        public bool Seen(string id) => seen.Contains(id);

        public int WaitingCount => waiting.Count;

        /// Looks at every scored clip once. Clips under the score, or made before alerts were on (since), are only
        /// remembered; the rest wait in the hold. A clip with no score yet is left for a later scan.
        public void Scan(IReadOnlyList<ClipRun> runs, double minScore, DateTime since, DateTime now)
        {
            bool changed = false;
            foreach (var run in runs ?? Array.Empty<ClipRun>())
                foreach (var clip in run.Clips)
                {
                    if (!clip.Score.HasValue) continue;
                    string id = IdOf(run, clip);
                    if (seen.Contains(id) || waiting.Any(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)) ||
                        sending.Any(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))) continue;
                    if (clip.Score.Value < minScore || clip.Made < since)
                    {
                        changed |= seen.Add(id);
                        continue;
                    }
                    waiting.Add(new Waiting(id, run, clip, now));
                }
            if (changed) Save();
        }

        /// The messages to send now: nothing until the first held clip has waited a minute, then one message for a burst of
        /// three or more, else one each. The clips stay held until Sent() confirms they went out, so a failed or crashed
        /// send never loses them (the next scan can send them again).
        public List<ClipAlertMessage> Due(DateTime now)
        {
            var messages = new List<ClipAlertMessage>();
            if (sending.Count > 0) return messages;                    // the last batch is still being sent
            if (waiting.Count == 0 || now - waiting.Min(item => item.Found) < Hold) return messages;
            var items = waiting.OrderByDescending(item => item.Clip.Score ?? 0).ThenBy(item => item.Found).ToList();
            waiting.Clear();
            sending.AddRange(items);
            if (items.Count >= BatchSize) messages.Add(Batch(items));
            else messages.AddRange(items.Select(Single));
            return messages;
        }

        /// The caller sent the batch: remember its clips so they never alert again.
        public void Sent()
        {
            if (sending.Count == 0) return;
            foreach (var item in sending) seen.Add(item.Id);
            sending.Clear();
            Save();
        }

        /// Sending failed: put the clips back and wait another hold before retrying, so a webhook that is down is not
        /// hammered every scan.
        public void Failed(DateTime now)
        {
            if (sending.Count == 0) return;
            foreach (var item in sending) waiting.Add(item with { Found = now });
            sending.Clear();
        }

        static ClipAlertMessage Single(Waiting item)
        {
            var parts = new List<string> { "Score " + Score(item.Clip) };
            string streamer = item.Run.StreamerOf(item.Clip);
            if (!string.IsNullOrWhiteSpace(streamer)) parts.Add(streamer);
            string trigger = TriggerWords(item.Clip.Trigger);
            if (trigger != null) parts.Add(trigger);
            return new ClipAlertMessage("Good clip: " + item.Clip.Title, string.Join("  ·  ", parts), Thumbnail(item.Run, item.Clip),
                item.Run.Folder, item.Clip.Number, 1);
        }

        static ClipAlertMessage Batch(List<Waiting> items)
        {
            var text = new StringBuilder();
            foreach (var item in items.Take(MaxListed))
            {
                string streamer = item.Run.StreamerOf(item.Clip);
                string trigger = TriggerWords(item.Clip.Trigger);
                text.Append(Score(item.Clip)).Append("  ").Append(item.Clip.Title);
                if (!string.IsNullOrWhiteSpace(streamer)) text.Append("  ·  ").Append(streamer);
                if (trigger != null) text.Append("  ·  ").Append(trigger);
                text.Append('\n');
            }
            if (items.Count > MaxListed) text.Append("and ").Append(items.Count - MaxListed).Append(" more\n");
            var best = items[0];
            return new ClipAlertMessage(items.Count + " good clips", text.ToString().TrimEnd(), Thumbnail(best.Run, best.Clip),
                best.Run.Folder, best.Clip.Number, items.Count);
        }

        static string Score(LibraryClip clip) => (clip.Score ?? 0).ToString("0.0", CultureInfo.InvariantCulture);

        /// What set the clip off, in words.
        public static string TriggerWords(string trigger) => trigger switch
        {
            "chat" => "chat went off",
            "loud" => "loud moment",
            "command" => "!clip in chat",
            "hotkey" => "your hotkey",
            _ => null
        };

        /// The picture to attach: the clip's cover, else the Clips page's thumbnail. Null if neither is there or it is
        /// too big for Discord. Never the video.
        public static string Thumbnail(ClipRun run, LibraryClip clip)
        {
            var candidates = new List<string> { ClipLibrary.CoverPath(run.Folder, clip.Number) };
            candidates.AddRange(clip.Variants.Select(variant => ClipLibrary.ThumbnailPath(run.Folder, clip.Number, variant)));
            foreach (string file in candidates)
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.Exists && info.Length > 0 && info.Length < MaxAttachmentBytes) return info.FullName;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { }
            }
            return null;
        }

        void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
                string temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(seen.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray()));
                File.Move(temp, path, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }   // the next scan saves again
        }
    }
}
