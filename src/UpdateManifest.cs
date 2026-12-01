using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NightShift
{
    /// The public update manifest, hosted as a GitHub Release asset.
    public class UpdateManifest
    {
        /// The version string, e.g. "1.2.0"
        public string Version { get; set; } = "";

        /// Release notes (Markdown or plain text)
        public string Notes { get; set; } = "";

        /// Free edition download info
        public UpdateAsset Free { get; set; } = new();

        /// Pro edition download info
        public UpdateAsset Pro { get; set; } = new();

        /// Parses the manifest from JSON text.
        public static UpdateManifest Parse(string json)
        {
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                AllowTrailingCommas = true
            };
            return JsonSerializer.Deserialize<UpdateManifest>(json, options) ?? new UpdateManifest();
        }

        /// Returns the asset for the current edition.
        public UpdateAsset ForCurrentEdition() => Edition.IsPro ? Pro : Free;

        /// Returns true if the manifest contains a newer version than the one running.
        public bool IsNewerThan(string currentVersion) => VersionCompare.Compare(currentVersion, Version) < 0;
    }

    /// A downloadable asset (the portable zip).
    public class UpdateAsset
    {
        /// HTTPS download URL
        public string Url { get; set; } = "";

        /// SHA-256 hex string (64 chars)
        public string Sha256 { get; set; } = "";
    }

    /// Result of an update check.
    public class UpdateCheckResult
    {
        public bool UpdateAvailable { get; set; }
        public UpdateManifest Manifest { get; set; } = new();
        public string Error { get; set; } = "";
        public DateTime CheckedAt { get; set; } = DateTime.UtcNow;
    }

    /// Handles version comparison (semver-like, but simpler: major.minor.patch).
    public static class VersionCompare
    {
        /// Returns -1 if a < b, 0 if equal, 1 if a > b.
        /// Handles versions like "1.2.0", "1.10.0", "1.2.0-beta", etc.
        public static int Compare(string a, string b)
        {
            var av = Parse(a);
            var bv = Parse(b);
            for (int i = 0; i < 3; i++)
            {
                if (av[i] != bv[i]) return av[i] < bv[i] ? -1 : 1;
            }
            return 0;
        }

        static int[] Parse(string v)
        {
            var parts = (v ?? "").Split(new[] { '.', '-', '+' }, StringSplitOptions.RemoveEmptyEntries);
            var nums = new int[3];
            for (int i = 0; i < Math.Min(3, parts.Length); i++)
            {
                int.TryParse(parts[i], out nums[i]);
            }
            return nums;
        }
    }

    /// Extension for UpdateManifest to use the static method.
    public static class VersionCompareExtensions
    {
        public static int CompareTo(this string a, string b) => VersionCompare.Compare(a, b);
    }
}