// FootageCleanup.cs - Settings > Storage. The footage kept so a clip can be trimmed or re-laid-out later (a video
// link's source.mp4, a live clip's moments\NN.mp4) is most of the clips folder. Once it is older than the days set it can
// go to the Recycle Bin. Finished clips, covers and post text are never touched, nor a run that is running or that has a
// clip waiting in a to-upload / to-reels / to-shorts / to-tiktok folder.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace NightShift
{
    public sealed record FootageFile(string FilePath, long Bytes, DateTime Modified);

    public sealed record StorageUse(long ClipBytes, long FootageBytes);

    public static class FootageCleanup
    {
        public static readonly string[] StageFolders = { "to-upload", "to-reels", "to-shorts", "to-tiktok" };
        static readonly string[] Finished = { "_posted", "_done" };   // already posted or put away: their footage can go
        // A staged copy is "<channel> - <score> - <clip title>.mp4", maybe with " (2)" when the name was taken.
        static readonly Regex StagedName = new(@"^.+? - \d+(?:\.\d+)? - (?<title>.+)$", RegexOptions.CultureInvariant);
        static readonly Regex Taken = new(@" \(\d+\)$", RegexOptions.CultureInvariant);

        /// The clip titles waiting in the staging folders (not the posted or done ones).
        public static HashSet<string> StagedTitles(string configFolder)
        {
            var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(configFolder)) return titles;
            foreach (string stage in StageFolders)
            {
                string root = Path.Combine(configFolder, stage);
                if (!Directory.Exists(root)) continue;
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(root, "*.mp4", SearchOption.AllDirectories).ToList(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; }
                foreach (string file in files)
                {
                    string relative = Path.GetRelativePath(root, file);
                    if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        .Any(part => Finished.Contains(part, StringComparer.OrdinalIgnoreCase))) continue;
                    var match = StagedName.Match(Path.GetFileNameWithoutExtension(file));
                    if (!match.Success) continue;
                    string title = match.Groups["title"].Value.Trim();
                    titles.Add(title);
                    titles.Add(Taken.Replace(title, ""));                  // "Title (2)" was "Title" when the name was taken
                }
            }
            return titles;
        }

        /// The run folders under the clips folder (not combined videos or hidden folders like .live-groups).
        static IEnumerable<string> Runs(string clipsFolder)
        {
            if (string.IsNullOrWhiteSpace(clipsFolder) || !Directory.Exists(clipsFolder)) return Array.Empty<string>();
            try
            {
                return Directory.GetDirectories(clipsFolder).Where(folder =>
                {
                    string name = Path.GetFileName(folder);
                    return !name.StartsWith('.') && !string.Equals(name, "combined", StringComparison.OrdinalIgnoreCase) &&
                        (File.Exists(Path.Combine(folder, "clipper-job.json")) || File.Exists(Path.Combine(folder, "clips.json")));
                }).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        /// The footage in one run: source.mp4 and moments\*.mp4. Nothing else is ever a candidate.
        static IEnumerable<string> Footage(string run)
        {
            string source = Path.Combine(run, "source.mp4");
            if (File.Exists(source)) yield return source;
            string moments = Path.Combine(run, "moments");
            if (!Directory.Exists(moments)) yield break;
            string[] files;
            try { files = Directory.GetFiles(moments, "*.mp4", SearchOption.TopDirectoryOnly); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { yield break; }
            foreach (string file in files) yield return file;
        }

        /// True when one of this run's clips is waiting in a staging folder.
        static bool HasStaged(string run, ISet<string> stagedTitles)
        {
            if (stagedTitles == null || stagedTitles.Count == 0) return false;
            string clips = Path.Combine(run, "clips");
            if (!Directory.Exists(clips)) return false;
            string[] files;
            try { files = Directory.GetFiles(clips, "*.mp4", SearchOption.TopDirectoryOnly); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return true; }   // can't tell: keep it
            foreach (string file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                int separator = name.IndexOf(" - ", StringComparison.Ordinal);
                if (separator <= 0) continue;
                string title = name[(separator + 3)..];
                if (title.EndsWith(" (fit)", StringComparison.Ordinal)) title = title[..^6];
                if (stagedTitles.Contains(title)) return true;
            }
            return false;
        }

        /// What "Delete re-cut footage older than N days" would move to the Recycle Bin now, oldest first.
        public static List<FootageFile> Plan(string clipsFolder, int days, DateTime now, ISet<string> runningFolders, ISet<string> stagedTitles)
        {
            var cutoff = now.AddDays(-Math.Clamp(days, 1, 3650));
            var plan = new List<FootageFile>();
            foreach (string run in Runs(clipsFolder))
            {
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(run));
                if (runningFolders != null && runningFolders.Contains(full)) continue;
                if (HasStaged(run, stagedTitles)) continue;
                foreach (string file in Footage(run))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.Exists && info.LastWriteTime < cutoff) plan.Add(new FootageFile(info.FullName, info.Length, info.LastWriteTime));
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                }
            }
            return KeepPairs(plan).OrderBy(file => file.Modified).ToList();
        }

        /// A two-POV moment is two files. One side staying means both stay.
        static List<FootageFile> KeepPairs(List<FootageFile> plan)
        {
            var drop = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FootageFile file in plan)
            {
                string name = Path.GetFileName(file.FilePath);
                if (name.Length < 6 || !name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) continue;
                char side = name[^5];
                if (side != 'a' && side != 'b') continue;
                if (name[^6] != '-') continue;
                string partner = name[..^5] + (side == 'a' ? "b" : "a") + ".mp4";
                string partnerPath = Path.Combine(Path.GetDirectoryName(file.FilePath) ?? "", partner);
                bool partnerLeaving = plan.Any(item => string.Equals(item.FilePath, partnerPath, StringComparison.OrdinalIgnoreCase));
                if (!partnerLeaving && File.Exists(partnerPath)) drop.Add(file.FilePath);
            }
            return plan.Where(file => !drop.Contains(file.FilePath)).ToList();
        }

        /// The space the clips folder uses: finished clips (and everything else) against re-cut footage.
        public static StorageUse Measure(string clipsFolder)
        {
            long total = 0, footage = 0;
            if (string.IsNullOrWhiteSpace(clipsFolder) || !Directory.Exists(clipsFolder)) return new StorageUse(0, 0);
            try
            {
                foreach (string file in Directory.EnumerateFiles(clipsFolder, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            foreach (string run in Runs(clipsFolder))
                foreach (string file in Footage(run))
                {
                    try { footage += new FileInfo(file).Length; }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                }
            return new StorageUse(Math.Max(0, total - footage), footage);
        }

        /// Moves the planned files to the Recycle Bin (recycle does that; the tests pass their own). Re-checks each file
        /// first, so one that changed since the plan stays. Returns the bytes freed and the files that could not go.
        public static (long Freed, List<string> Failed) Run(IEnumerable<FootageFile> plan, Action<string> recycle)
        {
            long freed = 0;
            var failed = new List<string>();
            foreach (var item in plan)
            {
                try
                {
                    var info = new FileInfo(item.FilePath);
                    if (!info.Exists || info.LastWriteTime != item.Modified) continue;
                    recycle(item.FilePath);
                    freed += item.Bytes;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is OperationCanceledException)
                {
                    failed.Add(Path.GetFileName(item.FilePath) + ": " + ex.Message);
                }
            }
            return (freed, failed);
        }

        public static string Size(long bytes) => bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0") + " GB"
            : bytes >= 1L << 20 ? (bytes / (double)(1L << 20)).ToString("0") + " MB" : Math.Max(0, bytes / 1024).ToString("0") + " KB";

        /// The Recycle Bin without any window: background cleanups must never pop up a dialog. Windows deletes a file for
        /// good, without asking, when the bin can't take it (too big, bin turned off, not a local drive), so those stay put.
        public static void RecycleQuietly(string path)
        {
            string full = Path.GetFullPath(path);
            string blocked = RecycleBlocker(full, new FileInfo(full).Length);
            if (blocked != null) throw new IOException(blocked);
            var op = new ShFileOp
            {
                wFunc = FO_DELETE,
                pFrom = full + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT
            };
            int result = SHFileOperation(ref op);
            if (result != 0 || op.fAnyOperationsAborted) throw new IOException("Windows could not move it to the Recycle Bin (" + result + ").");
        }

        /// Why the Recycle Bin can't take this file (so Windows would delete it for good), or null when it can.
        public static string RecycleBlocker(string fullPath, long bytes)
        {
            string root = Path.GetPathRoot(fullPath);
            if (root == null || root.Length != 3 || root[1] != ':') return "it's not on a local drive, so it can't go to the Recycle Bin";
            try
            {
                var drive = new DriveInfo(root);
                if (drive.DriveType != DriveType.Fixed) return "it's not on a local drive, so it can't go to the Recycle Bin";
                long capacity = drive.TotalSize / 20;                                    // Windows' usual size: 5% of the drive
                var volume = new System.Text.StringBuilder(64);
                if (GetVolumeNameForVolumeMountPoint(root, volume, volume.Capacity))
                {
                    int open = volume.ToString().IndexOf('{'), close = volume.ToString().IndexOf('}');
                    if (open >= 0 && close > open)
                    {
                        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                            @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + volume.ToString()[open..(close + 1)]);
                        if (key?.GetValue("NukeOnDelete") is int nuke && nuke != 0) return "the Recycle Bin is turned off for drive " + root[0] + ":";
                        if (key?.GetValue("MaxCapacity") is int megabytes && megabytes > 0) capacity = megabytes * (1L << 20);
                    }
                }
                if (bytes > capacity) return "it's bigger than the Recycle Bin on drive " + root[0] + ": (" + Size(capacity) + ")";
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is System.Security.SecurityException)
            {
                return "Windows couldn't say whether the Recycle Bin can take it";
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetVolumeNameForVolumeMountPointW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, System.Text.StringBuilder volumeName, int length);

        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShFileOp
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref ShFileOp op);
    }
}
