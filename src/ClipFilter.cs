// ClipFilter.cs - the Clips page's search, filters and sort. Works on the runs ClipLibrary already loaded, in memory,
// so typing in the search box never re-reads the disk. Saved in nightshift.json so the page opens the way it was left.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

namespace NightShift
{
    public sealed record FilteredRun(ClipRun Run, IReadOnlyList<LibraryClip> Clips);

    public sealed record FilterResult(IReadOnlyList<FilteredRun> Runs, int Shown, int Total, IReadOnlyList<string> Streamers);

    public sealed class ClipFilter
    {
        public static readonly string[] Dates = { "All", "Today", "7 days", "30 days" };
        public static readonly string[] Sorts = { "Score high-low", "Newest", "Oldest", "Longest", "Shortest" };
        public const double DefaultMinScore = 2.5;

        public string Search { get; set; } = "";
        public string Streamer { get; set; } = "";           // "" = every streamer
        public string Date { get; set; } = "All";
        public double MinScore { get; set; } = DefaultMinScore;
        public string Sort { get; set; } = "Newest";

        public void Clamp()
        {
            Search = (Search ?? "").Trim();
            Streamer = (Streamer ?? "").Trim();
            if (Array.IndexOf(Dates, Date) < 0) Date = "All";
            if (Array.IndexOf(Sorts, Sort) < 0) Sort = "Newest";
            MinScore = double.IsFinite(MinScore) ? Math.Clamp(Math.Round(MinScore * 2) / 2, 0, 5) : DefaultMinScore;
        }

        public ClipFilter Copy() => (ClipFilter)MemberwiseClone();

        /// True when the search, streamer and date show everything (the score cut-off and sort don't count).
        [JsonIgnore]
        public bool Wide => Search.Length == 0 && Streamer.Length == 0 && Date == "All";

        [JsonIgnore]
        public bool IsDefault => Wide && MinScore == DefaultMinScore && Sort == "Newest";

        /// The earliest day a clip may be from, or null for all dates. 7 days means today and the 6 days before it.
        public DateTime? Since(DateTime now) => Date switch
        {
            "Today" => now.Date,
            "7 days" => now.Date.AddDays(-6),
            "30 days" => now.Date.AddDays(-29),
            _ => null
        };

        public bool Matches(ClipRun run, LibraryClip clip, DateTime now)
        {
            if (clip.Score.HasValue && clip.Score.Value < MinScore) return false;   // a clip with no score is never hidden by score
            if (Streamer.Length > 0 && !string.Equals(Streamer, run.StreamerOf(clip), StringComparison.OrdinalIgnoreCase)) return false;
            var since = Since(now);
            if (since.HasValue && Made(run, clip) < since.Value) return false;
            if (Search.Length == 0) return true;
            return Has(clip.Title) || Has(run.StreamerOf(clip)) || Has(clip.Hook) || Has(run.Title);
        }

        bool Has(string text) => !string.IsNullOrEmpty(text) &&
            CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, Search, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

        static DateTime Made(ClipRun run, LibraryClip clip) => clip.Made != default ? clip.Made : run.Date;

        /// The runs and clips to show, in the chosen order, with the counts for "Showing N of M clips".
        public FilterResult Apply(IReadOnlyList<ClipRun> runs, DateTime now)
        {
            Clamp();
            var shown = new List<FilteredRun>();
            int total = 0, count = 0;
            foreach (var run in runs)
            {
                total += run.Clips.Count;
                var clips = run.Clips.Where(clip => Matches(run, clip, now)).ToList();
                // A run with no clips at all (failed, not started) still shows when nothing narrows the page, so it can be
                // deleted; a running run always shows, for its status and live chat.
                bool keep = clips.Count > 0 || run.Status == ClipRunStatus.Running || (run.Clips.Count == 0 && Wide);
                if (!keep) continue;
                count += clips.Count;
                shown.Add(new FilteredRun(run, Order(clips)));
            }
            var streamers = runs.SelectMany(run => run.Clips.Select(run.StreamerOf).Append(run.Streamer ?? "")).Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
            return new FilterResult(OrderRuns(shown), count, total, streamers);
        }

        /// The clip files a Delete or Combine may touch: only clips on screen, in runs that aren't running.
        public static HashSet<string> Pickable(FilterResult result) => result.Runs
            .Where(item => item.Run.Status is ClipRunStatus.Done or ClipRunStatus.Stopped).SelectMany(item => item.Clips)
            .SelectMany(clip => clip.Variants).Select(variant => variant.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<LibraryClip> Order(List<LibraryClip> clips) => Sort switch
        {
            "Score high-low" => clips.OrderByDescending(clip => clip.Score ?? double.MinValue).ThenBy(clip => clip.Number).ToList(),
            "Longest" => clips.OrderByDescending(clip => clip.Duration).ThenBy(clip => clip.Number).ToList(),
            "Shortest" => clips.OrderBy(clip => clip.Duration <= 0 ? double.MaxValue : clip.Duration).ThenBy(clip => clip.Number).ToList(),
            _ => clips                                                       // Newest and Oldest keep each run's clips in order
        };

        IReadOnlyList<FilteredRun> OrderRuns(List<FilteredRun> runs)
        {
            // Runs are ordered by their best clip for the chosen sort; runs with no clips shown go last, newest first.
            double Best(FilteredRun item) => Sort switch
            {
                "Score high-low" => item.Clips.Count == 0 ? double.MinValue : item.Clips.Max(clip => clip.Score ?? double.MinValue),
                "Longest" => item.Clips.Count == 0 ? double.MinValue : item.Clips.Max(clip => clip.Duration),
                "Shortest" => item.Clips.Count == 0 ? double.MinValue : -item.Clips.Min(clip => clip.Duration <= 0 ? double.MaxValue : clip.Duration),
                _ => 0
            };
            return Sort switch
            {
                "Oldest" => runs.OrderBy(item => item.Run.Date).ThenBy(item => item.Run.Folder, StringComparer.OrdinalIgnoreCase).ToList(),
                "Newest" => runs.OrderByDescending(item => item.Run.Date).ThenBy(item => item.Run.Folder, StringComparer.OrdinalIgnoreCase).ToList(),
                _ => runs.OrderByDescending(Best).ThenByDescending(item => item.Run.Date).ToList()
            };
        }
    }
}
