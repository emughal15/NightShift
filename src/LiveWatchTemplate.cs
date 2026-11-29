using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using static NightShift.ClipperTemplate;

namespace NightShift
{
    public sealed class LiveWatchTemplate : JobTemplate
    {
        public const string Channel = "Channel";
        const string Before = "Seconds before";
        const string After = "Seconds after";
        const string MinSeconds = "Min clip seconds";               // 61+ for TikTok rewards (needs before + after >= this)
        const string StageScore = "Stage clips scoring";            // copy clips at/above this score to to-upload (blank = off)
        public const string Sensitivity = "Sensitivity";
        const string MaxPerHour = "Max clips per hour";
        const string Hours = "Watch for hours";
        public const string ResultPattern = @"^RESULT: OK (\d+) clips\r?$";
        const string YouTube = "https://www.youtube.com";
        const string VideoId = "[A-Za-z0-9_-]{11}";
        const string HandleSeparators = "._-·";
        readonly Config cfg;

        sealed record ChannelSource(string Token, string Name, string FolderName);

        public LiveWatchTemplate(Config cfg)
        {
            this.cfg = cfg;
            Name = "Live watch";
            Fields.AddRange(new[] { Channel, Before, After, MinSeconds, StageScore, Sensitivity, MaxPerHour, Hours, UseAi, Layout, FacecamBox });
        }

        public string DefaultValue(string field) => field switch
        {
            Before => "40", After => "20", MinSeconds => "30", Sensitivity => "normal", MaxPerHour or Hours => "6", UseAi => "yes", Layout => "fit", _ => ""
        };

        public static string ChannelName(string value) => ParseChannel(value)?.Token;

        static ChannelSource ParseChannel(string value)
        {
            value ??= "";
            var match = Regex.Match(value, @"\A(?:([A-Za-z0-9_]{4,25})|(?i:https://(?:www\.)?twitch\.tv/)([A-Za-z0-9_]{4,25})/?)\z",
                RegexOptions.CultureInvariant);
            if (match.Success)
            {
                string twitch = (match.Groups[1].Value + match.Groups[2].Value).ToLowerInvariant();
                return new ChannelSource(twitch, twitch, twitch);
            }

            var url = Regex.Match(value, @"\A(?i:https://(?<host>(?:www\.)?youtube\.com|youtu\.be))(?<path>/[^?#]*)(?:\?(?<query>[^#]*))?(?:#.*)?\z",
                RegexOptions.CultureInvariant);
            if (!url.Success || Regex.IsMatch(value, """[\s,"\\\x00-\x1f\x7f]""")) return null;

            string path = url.Groups["path"].Value;
            string name;
            if (url.Groups["host"].Value.Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
            {
                name = Regex.Match(path, $@"\A/({VideoId})/?\z").Groups[1].Value;
            }
            else if (path == "/watch" || path == "/watch/")
            {
                string[] ids = url.Groups["query"].Value.Split('&').Where(field => field.StartsWith("v=", StringComparison.Ordinal)).ToArray();
                name = ids.Length == 1 ? ids[0][2..] : "";
            }
            else
            {
                var handle = Regex.Match(path, @"\A/@([^/]+)(?:/live)?/?\z");
                if (handle.Success)
                {
                    name = Uri.UnescapeDataString(handle.Groups[1].Value);
                    if (!ValidHandle(name)) return null;
                    name = name.ToLowerInvariant();
                    return new ChannelSource(YouTube + "/@" + Uri.EscapeDataString(name), name, "youtube-" + name);
                }
                var channel = Regex.Match(path, @"\A/channel/(UC[A-Za-z0-9_-]{22})/live/?\z");
                if (!channel.Success) return null;
                name = channel.Groups[1].Value;
                return new ChannelSource(YouTube + "/channel/" + name + "/live", name, "youtube-" + name);
            }
            return Regex.IsMatch(name, $@"\A{VideoId}\z") ? new ChannelSource(YouTube + "/watch?v=" + name, name, "youtube-" + name) : null;
        }

        static bool ValidHandle(string handle)
        {
            if (handle.Length == 0 || HandleSeparators.Contains(handle[0]) || HandleSeparators.Contains(handle[^1]))
                return false;
            int count = 0;
            bool ascii = true;
            foreach (Rune rune in handle.EnumerateRunes())
            {
                if (!Rune.IsLetter(rune) && !Rune.IsNumber(rune) &&
                    Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark) &&
                    !HandleSeparators.Contains(rune.ToString(), StringComparison.Ordinal))
                    return false;
                ascii &= rune.IsAscii;
                count++;
            }
            return count <= 30 && (!ascii || count >= 3);
        }

        public static IReadOnlyList<string> ChannelNames(string value) => ReadChannels(value).Select(source => source.Token).ToArray();

        static List<ChannelSource> ReadChannels(string value)
        {
            var channels = new List<ChannelSource>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string item in Regex.Split(value ?? "", @"[,\s]+"))
            {
                if (item.Length == 0) continue;
                var channel = ParseChannel(item);
                if (channel == null)
                    throw new ArgumentException("Invalid live channel: " + item + ". Use a Twitch name or a Twitch or YouTube Live link.");
                if (seen.Add(channel.Token)) channels.Add(channel);
            }
            if (channels.Count is < 1 or > 3)
                throw new ArgumentException("Enter 1 to 3 different Twitch or YouTube channels, separated by commas or spaces.");
            return channels;
        }

        public override List<Job> Make(IDictionary<string, string> values)
        {
            string Value(string field) => values.TryGetValue(field, out var value) ? value?.Trim() ?? "" : DefaultValue(field);
            int Whole(string field, int low, int high)
            {
                if (!int.TryParse(Value(field), NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < low || number > high)
                    throw new ArgumentException(field + " must be a whole number from " + low + " to " + high + ".");
                return number;
            }

            var channels = ReadChannels(Value(Channel));
            string sensitivity = Value(Sensitivity).ToLowerInvariant();
            if (sensitivity != "normal" && sensitivity != "low" && sensitivity != "high")
                throw new ArgumentException("Sensitivity must be normal, low or high.");
            string ai = Value(UseAi).ToLowerInvariant();
            if (ai != "yes" && ai != "no") throw new ArgumentException("Use AI must be yes or no.");
            if (!double.TryParse(Value(Hours), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double hours) ||
                !double.IsFinite(hours) || hours <= 0 || hours > 168)
                throw new ArgumentException("Watch for hours must be greater than 0 and at most 168.");
            int before = Whole(Before, 0, 540), after = Whole(After, 0, 540);
            if (before + after < 1 || before + after > 540)
                throw new ArgumentException("Seconds before and after must total 1 to 540.");
            int minSeconds = Whole(MinSeconds, 1, 540);
            if (minSeconds > before + after)
                throw new ArgumentException("Min clip seconds can't be more than seconds before + after (" + (before + after) + "). For 61-second TikTok clips try 60 before and 30 after.");

            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss_fff", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N")[..6];
            string clipsFolder = Path.Combine(cfg.Folder, "clips");
            string output = channels.Count == 1 ? Path.Combine(clipsFolder, stamp + "_live_" + channels[0].FolderName)
                : Path.Combine(clipsFolder, ".live-groups", stamp);
            string script = Path.Combine(AppContext.BaseDirectory, "tools", "clipper", "livewatch.py");
            var args = new List<string>
            {
                "-u", Quote(script), "--channel", string.Join(",", channels.Select(source => source.Token)), "--out", Quote(output),
                "--before", before.ToString(CultureInfo.InvariantCulture), "--after", after.ToString(CultureInfo.InvariantCulture),
                "--min-seconds", minSeconds.ToString(CultureInfo.InvariantCulture),
                "--sensitivity", sensitivity, "--max-per-hour", Whole(MaxPerHour, 1, int.MaxValue).ToString(CultureInfo.InvariantCulture),
                "--hours", hours.ToString(CultureInfo.InvariantCulture)
            };
            args.AddRange(new[] { "--min-free-gb", (cfg.MinFreeGB > 0 ? cfg.MinFreeGB : 5).ToString(CultureInfo.InvariantCulture) });
            AddFfmpegArgument(cfg, args);
            AddLayoutArguments(args, Value(Layout), Value(FacecamBox), channels.Count);
            string stage = Value(StageScore);
            if (stage.Length > 0)
            {
                if (!double.TryParse(stage, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double score) ||
                    !double.IsFinite(score) || score < 0 || score > 100)
                    throw new ArgumentException("Stage clips scoring must be blank (off) or a score such as 3.5.");
                args.AddRange(new[] { "--stage-dir", Quote(Path.Combine(cfg.Folder, "to-upload")),
                    "--stage-score", score.ToString(CultureInfo.InvariantCulture) });
            }
            if (ai == "yes") args.AddRange(new[] { "--ollama-model", Quote(cfg.OllamaModel) });
            else args.Add("--no-ai");

            return new List<Job>
            {
                new Job
                {
                    Name = "Live watch: " + string.Join(", ", channels.Select(source => source.Name)) + " (" + stamp + ")",
                    Type = JobType.Command,
                    Run = PythonFor(cfg),
                    Arguments = string.Join(" ", args),
                    WorkingFolder = output,
                    KeepRunningDuringGames = true,
                    ClipReview = Path.Combine(output, "review.html"),
                    CheckCommand = "type result.txt",
                    CheckPassPattern = ResultPattern
                }
            };
        }
    }
}
