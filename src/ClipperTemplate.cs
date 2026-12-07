using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NightShift
{
    public sealed class ClipperTemplate : JobTemplate
    {
        const string VideoLink = "Video link";
        const string ClipCount = "Number of clips";
        const string MinSeconds = "Shortest clip seconds";
        const string MaxSeconds = "Longest clip seconds";
        public const string UseAi = "Use AI";
        public const string Layout = "Layout";
        public const string FacecamBox = "Facecam box";
        public const string ResultPattern = @"^RESULT: OK ([1-9]\d*) clips\r?$";
        readonly Config cfg;

        public ClipperTemplate(Config cfg)
        {
            this.cfg = cfg;
            Name = "Clipper";
            Fields.AddRange(new[] { VideoLink, ClipCount, MinSeconds, MaxSeconds, UseAi, Layout, FacecamBox });
        }

        public string DefaultValue(string field) => field switch
        {
            ClipCount => "8",
            MinSeconds => "20",
            MaxSeconds => "60",
            UseAi => "yes",
            Layout => "fit",
            _ => ""
        };

        public override List<Job> Make(IDictionary<string, string> values)
        {
            string Value(string field) => values.TryGetValue(field, out var value) ? value?.Trim() ?? "" : DefaultValue(field);

            string url = Value(VideoLink);
            if (!ValidLink(url)) throw new ArgumentException("Enter a YouTube video or Twitch VOD link.");
            if (!int.TryParse(Value(ClipCount), out int count) || count < 1)
                throw new ArgumentException("Number of clips must be a positive whole number.");
            if (!int.TryParse(Value(MinSeconds), out int min) || !int.TryParse(Value(MaxSeconds), out int max) || min < 1 || max < min)
                throw new ArgumentException("Use positive whole seconds and make the longest clip at least as long as the shortest.");
            string ai = Value(UseAi);
            bool useAi = string.Equals(ai, "yes", StringComparison.OrdinalIgnoreCase);
            if (!useAi && !string.Equals(ai, "no", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use AI must be yes or no.");

            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss_fff", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N")[..6];
            string output = Path.Combine(cfg.ClipsFolder, stamp);
            string script = Path.Combine(AppContext.BaseDirectory, "tools", "clipper", "clipper.py");
            var args = new List<string>
            {
                "-u", Quote(script), "--url", Quote(url), "--out", Quote(output),
                "--clips", count.ToString(CultureInfo.InvariantCulture),
                "--min", min.ToString(CultureInfo.InvariantCulture),
                "--max", max.ToString(CultureInfo.InvariantCulture)
            };
            AddFfmpegArgument(cfg, args);
            AddLayoutArguments(args, Value(Layout), Value(FacecamBox));
            AddCaptionArguments(cfg, args);
            AddBrandMap(cfg, args);
            if (useAi) args.AddRange(new[] { "--ollama-model", Quote(cfg.OllamaModel) });
            else args.Add("--no-ai");

            return new List<Job>
            {
                new Job
                {
                    Name = "Clipper " + stamp,
                    Type = JobType.Command,
                    Run = PythonFor(cfg),
                    Arguments = string.Join(" ", args),
                    WorkingFolder = output,
                    ProgressRegex = @"^Clip (\d+)/(\d+)$",
                    ProgressLabel = "clip",
                    ClipReview = Path.Combine(output, "review.html"),
                    CheckCommand = "type result.txt",
                    CheckPassPattern = ResultPattern
                }
            };
        }

        /// Caption look from Settings. The defaults add nothing, so jobs read the same as before.
        /// quote: true for a job's command line, false for ProcessStartInfo.ArgumentList.
        internal static void AddCaptionArguments(Config cfg, List<string> args, bool quote = true)
        {
            string style = Array.IndexOf(Config.CaptionStyles, cfg.CaptionStyle) >= 0 ? cfg.CaptionStyle : "bold";
            string position = Array.IndexOf(Config.CaptionPositions, cfg.CaptionPosition) >= 0 ? cfg.CaptionPosition : "auto";
            if (style != "bold") args.AddRange(new[] { "--caption-style", style });
            if (position != "auto") args.AddRange(new[] { "--caption-position", position });
            string keywords = Regex.Replace(cfg.CaptionKeywords ?? "", @"[^\p{L}\p{N}'\- ,]", "").Trim(' ', ',');
            if (keywords.Length > 0) args.AddRange(new[] { "--caption-keywords", quote ? Quote(keywords) : keywords });
            if (!cfg.HookBanner) args.Add("--no-hook");
            if (!cfg.MakeCovers) args.Add("--no-covers");
            int language = Array.IndexOf(Config.TranslateLanguages, cfg.TranslateTo);
            if (language > 0) args.AddRange(new[] { "--translate", Config.TranslateLanguages[language] });   // 0 is "off"
        }

        /// Branding for one channel. Adds nothing when that channel has none, so old jobs stay the same.
        internal static void AddBrandingArguments(Config cfg, List<string> args, string channel, bool quote = true)
        {
            AddBrandingArguments(cfg?.BrandFor(channel), args, quote);
        }

        internal static void AddBrandingArguments(ChannelBrand brand, List<string> args, bool quote = true)
        {
            if (brand == null || !brand.On) return;
            brand.Clamp();
            string Text(string value) => quote ? Quote(value) : value;
            if (brand.Logo.Length > 0 || brand.Watermark.Length > 0)
            {
                if (brand.Logo.Length > 0) args.AddRange(new[] { "--logo", Text(brand.Logo) });
                args.AddRange(new[]
                {
                    "--logo-corner", brand.Corner,
                    "--logo-size", brand.Size.ToString(CultureInfo.InvariantCulture),
                    "--logo-opacity", brand.Opacity.ToString(CultureInfo.InvariantCulture)
                });
            }
            if (brand.Watermark.Length > 0) args.AddRange(new[] { "--watermark-text", Text(brand.Watermark) });
            if (brand.EndCard.Length > 0) args.AddRange(new[] { "--end-card-text", Text(brand.EndCard) });
        }

        /// Every saved channel, so a video-link run can pick the streamer after the download.
        internal static void AddBrandMap(Config cfg, List<string> args, bool quote = true)
        {
            if (cfg?.Branding == null) return;
            var map = new Dictionary<string, Dictionary<string, object>>();
            foreach (var pair in cfg.Branding)
            {
                if (pair.Value == null || !pair.Value.On || string.IsNullOrWhiteSpace(pair.Key)) continue;
                pair.Value.Clamp();
                map[pair.Key.Trim()] = new Dictionary<string, object>
                {
                    ["logo"] = pair.Value.Logo, ["corner"] = pair.Value.Corner, ["size"] = pair.Value.Size,
                    ["opacity"] = pair.Value.Opacity, ["watermark"] = pair.Value.Watermark, ["end"] = pair.Value.EndCard
                };
            }
            if (map.Count == 0) return;
            string json = JsonSerializer.Serialize(map);
            args.AddRange(new[] { "--brand-map", quote ? Quote(json) : json });
        }

        /// One facecam box ("x,y,w,h" or "auto"), checked and tidied. Throws ArgumentException with a message to show.
        internal static string CheckFacecam(string box) => NormalizeBox((box ?? "").Trim().Length == 0 ? "auto" : box.Trim());

        internal static void AddFfmpegArgument(Config cfg, List<string> args)
        {
            string ffmpeg = cfg.FfmpegFor();
            if (ffmpeg.Length > 0) args.AddRange(new[] { "--ffmpeg", Quote(ffmpeg) });
        }

        /// Settings override the bundled Python. Development builds can use Clipper's source venv.
        public static string PythonFor(Config cfg)
        {
            if (!string.Equals((cfg.PythonPath ?? "").Trim(), Config.DefaultPython, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(cfg.PythonPath))
                return cfg.ProgramPath(cfg.PythonPath);                          // the user chose one
            string exeDir = AppContext.BaseDirectory;
            string bundled = Path.Combine(exeDir, "python", "python.exe");
            if (File.Exists(bundled)) return bundled;
            foreach (var root in new[] { exeDir, Path.Combine(exeDir, "..", ".."), cfg.Folder })   // bin\Release -> the project folder
            {
                if (string.IsNullOrEmpty(root)) continue;
                string venv = Path.GetFullPath(Path.Combine(root, "tools", "clipper", ".venv", "Scripts", "python.exe"));
                if (File.Exists(venv)) return venv;
            }
            return cfg.ProgramPath(Config.DefaultPython);                        // plain "python" from PATH
        }

        static bool ValidLink(string link)
        {
            if (Regex.IsMatch(link, "[\\s\"\\\\]") || !Uri.TryCreate(link, UriKind.Absolute, out var url) ||
                (url.Scheme != "https" && url.Scheme != "http") || url.UserInfo != "") return false;
            string host = url.IdnHost.ToLowerInvariant();
            if (host == "youtu.be") return Regex.IsMatch(url.AbsolutePath, @"^/[\w-]+/?$");
            if (host == "youtube.com" || host.EndsWith(".youtube.com", StringComparison.Ordinal))
                return (url.AbsolutePath == "/watch" && Regex.IsMatch(url.Query, @"[?&]v=[\w-]+")) ||
                    Regex.IsMatch(url.AbsolutePath, @"^/(live|shorts|embed)/[\w-]+/?$");
            return (host == "twitch.tv" || host.EndsWith(".twitch.tv", StringComparison.Ordinal)) &&
                Regex.IsMatch(url.AbsolutePath, @"^/videos/\d+/?$");
        }

        public static bool ValidModel(string model) => Regex.IsMatch(model, @"\A[a-zA-Z0-9][a-zA-Z0-9._:/-]*\z");

        /// facecam: one box "x,y,w,h", or (for a multi-channel live watch) one box per channel separated by ";".
        internal static void AddLayoutArguments(List<string> args, string layout, string facecam, int channels = 1)
        {
            layout = layout.ToLowerInvariant();
            if (layout != "fit" && layout != "split" && layout != "crop" && layout != "both" && layout != "horizontal")
                throw new ArgumentException("Layout must be fit, split, crop, both, or horizontal.");
            args.AddRange(new[] { "--layout", layout });
            if (facecam.Length == 0)
            {
                // Blank: split and both find the facecam from the video (the script falls back to fit if there isn't one)
                if (layout == "split" || layout == "both") args.AddRange(new[] { "--facecam", Quote("auto") });
                return;
            }

            string[] boxes = facecam.Split(';');
            if (boxes.Length > 1 && boxes.Length != channels)
                throw new ArgumentException(channels > 1
                    ? "Enter one facecam box for all channels, or one per channel in the same order, separated by ; (e.g. 12,66,22,34; 0,42,20,23)."
                    : "Enter one facecam box, such as 17,70,14,30.");
            for (int b = 0; b < boxes.Length; b++) boxes[b] = NormalizeBox(boxes[b].Trim());
            args.AddRange(new[] { "--facecam", Quote(string.Join(";", boxes)) });
        }

        internal static string NormalizeBox(string facecam)
        {
            if (string.Equals(facecam, "auto", StringComparison.OrdinalIgnoreCase)) return "auto";
            string[] fields = facecam.Split(',');
            var box = new double[4];
            const string problem = "Enter four facecam percentages from 0 to 100, such as 17,70,14,30. The box must have a positive size and fit inside the frame.";
            if (fields.Length != box.Length) throw new ArgumentException(problem);
            for (int i = 0; i < box.Length; i++)
            {
                if (!double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out box[i]) ||
                    !double.IsFinite(box[i]) || box[i] < 0 || box[i] > 100)
                    throw new ArgumentException(problem);
                fields[i] = box[i] == 0 ? "0" : box[i].ToString("R", CultureInfo.InvariantCulture);
            }
            if (box[2] <= 0 || box[3] <= 0 || box[0] + box[2] > 100 || box[1] + box[3] > 100)
                throw new ArgumentException(problem);
            return string.Join(",", fields);
        }

        internal static string Quote(string value) => "\"" + Regex.Replace(value, "(\\\\*)(\"|$)",
            m => m.Groups[1].Value + m.Groups[1].Value + (m.Groups[2].Value == "\"" ? "\\\"" : "")) + "\"";
    }
}
