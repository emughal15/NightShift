// NightShift.Updater - waits for NightShift to exit, swaps files, preserves user data, rolls back on failure.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace NightShift.Updater
{
    sealed class Program
    {
        // Paths to preserve (user data). Top-level folders kept whole:
        static readonly string[] PreserveFolders =
        {
            "clips",
            "to-upload",
            "to-reels",
            "to-shorts",
            "to-tiktok",
            "logs",
            "previous"
        };
        // Folders kept inside app folders that updates do replace (tools\clipper gets new scripts, its .venv stays)
        static readonly string[] PreserveNestedPaths =
        {
            @"tools\clipper\.venv",
            @"models\whisper"
        };
        static readonly string[] PreserveFiles =
        {
            "nightshift.json",
            "metapost.json",
            "youtube.json",                                            // YouTube and TikTok sign-ins: losing them means connecting again
            "tiktok.json"
        };

        static int Main(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("Usage: NightShift.Updater.exe <zipPath> <appFolder> [pid]");
                return 1;
            }

            string zipPath = args[0];
            string appFolder = args[1];
            int? targetPid = null;
            if (args.Length >= 3 && int.TryParse(args[2], out int parsedPid))
            {
                targetPid = parsedPid;
            }

            if (!File.Exists(zipPath))
            {
                Console.Error.WriteLine("Update zip not found: " + zipPath);
                return 1;
            }

            if (!Directory.Exists(appFolder))
            {
                Console.Error.WriteLine("App folder not found: " + appFolder);
                return 1;
            }

            try
            {
                return RunUpdater(zipPath, appFolder, targetPid);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Updater failed: " + ex.Message);
                return 1;
            }
        }

        static int RunUpdater(string zipPath, string appFolder, int? targetPid)
        {
            // Wait for NightShift to exit (max 30 seconds)
            // If targetPid is provided, wait only for that process.
            // Otherwise, wait only for NightShift processes whose exe is inside appFolder.
            var nsProcesses = Process.GetProcessesByName("NightShift");
            foreach (var p in nsProcesses)
            {
                if (p.HasExited) continue;

                bool shouldWait = false;
                if (targetPid.HasValue)
                {
                    shouldWait = p.Id == targetPid.Value;
                }
                else
                {
                    try
                    {
                        string exePath = p.MainModule?.FileName ?? "";
                        if (!string.IsNullOrEmpty(exePath))
                        {
                            string fullAppFolder = Path.GetFullPath(appFolder);
                            string fullExePath = Path.GetFullPath(exePath);
                            shouldWait = fullExePath.StartsWith(fullAppFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                                      || fullExePath.Equals(fullAppFolder + Path.DirectorySeparatorChar + "NightShift.exe", StringComparison.OrdinalIgnoreCase);
                        }
                    }
                    catch { }
                }

                if (shouldWait)
                {
                    Console.WriteLine("Waiting for NightShift (PID " + p.Id + ") to exit...");
                    if (!p.WaitForExit(30000))
                    {
                        Console.Error.WriteLine("NightShift did not exit in time. Forcing exit.");
                        try { p.Kill(); } catch { }
                    }
                }
            }

            // Small delay to ensure file handles are released
            Thread.Sleep(500);

            // Backup folder
            string backupFolder = Path.Combine(appFolder, "previous");
            string tempExtractFolder = Path.Combine(Path.GetTempPath(), "NightShift-Update-" + Guid.NewGuid().ToString("N"));
            string tempBackupFolder = Path.Combine(Path.GetTempPath(), "NightShift-Backup-" + Guid.NewGuid().ToString("N"));

            try
            {
                // Create backup of current version (excluding user data) - FAIL-FAST: copy to temp first, validate, then move
                Console.WriteLine("Backing up current version to previous/...");
                if (Directory.Exists(backupFolder))
                {
                    Directory.Delete(backupFolder, true);
                }

                // First, copy to temp backup folder
                Directory.CreateDirectory(tempBackupFolder);
                bool anyBackupFailed = false;
                // Back up the app files only: user data (including tools\clipper\.venv and models\whisper)
                // and previous\ itself are skipped at any depth.
                try
                {
                    CopyAppFiles(appFolder, tempBackupFolder, "", replaceFolders: false);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Failed to back up the current version: " + ex.Message);
                    anyBackupFailed = true;
                }

                // Fail-fast: if any backup failed, don't proceed with update
                if (anyBackupFailed)
                {
                    throw new Exception("Backup failed - cannot safely update. See errors above.");
                }

                // Copy temp backup to final backup folder (Move fails across volumes)
                CopyDirectory(tempBackupFolder, backupFolder);

                // Extract new version to temp folder
                Console.WriteLine("Extracting update...");
                Directory.CreateDirectory(tempExtractFolder);
                ZipFile.ExtractToDirectory(zipPath, tempExtractFolder, true);

                // If the zip contains a single folder, use its contents as the update root
                // (common when zipping a folder with CreateFromDirectory)
                var extractedEntries = new DirectoryInfo(tempExtractFolder).GetFileSystemInfos();
                string updateRoot = tempExtractFolder;
                if (extractedEntries.Length == 1 && extractedEntries[0] is DirectoryInfo)
                {
                    updateRoot = extractedEntries[0].FullName;
                    Console.WriteLine("Update zip contains a single folder, using its contents: " + Path.GetFileName(updateRoot));
                }

                // Copy new files over, preserving user data
                Console.WriteLine("Installing update...");
                // Any copy failure throws, and the catch below rolls back
                CopyAppFiles(updateRoot, appFolder, "", replaceFolders: true);

                // Verify the new executable exists
                string newExe = Path.Combine(appFolder, "NightShift.exe");
                if (!File.Exists(newExe))
                {
                    throw new Exception("NightShift.exe not found after update");
                }

                // Start NightShift
                Console.WriteLine("Starting updated NightShift...");
                var psi = new ProcessStartInfo
                {
                    FileName = newExe,
                    WorkingDirectory = appFolder,
                    UseShellExecute = true
                };
                var started = Process.Start(psi);

                // Wait a moment, then check that the copy we just started is still running
                // (other NightShift copies on this PC don't count)
                Thread.Sleep(3000);
                if (started == null || started.HasExited)
                {
                    Console.Error.WriteLine("NightShift failed to start. Rolling back...");
                    Rollback(backupFolder, appFolder);
                    return 1;
                }

                Console.WriteLine("Update successful!");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Update failed: " + ex.Message);
                if (Directory.Exists(backupFolder))
                {
                    Console.WriteLine("Rolling back...");
                    Rollback(backupFolder, appFolder);
                }
                return 1;
            }
            finally
            {
                // Clean up temp folders
                try { if (Directory.Exists(tempExtractFolder)) Directory.Delete(tempExtractFolder, true); } catch { }
                try { if (Directory.Exists(tempBackupFolder)) Directory.Delete(tempBackupFolder, true); } catch { }
            }
        }

        static void Rollback(string backupFolder, string appFolder)
        {
            try
            {
                // Same rules as the install, so user data (tools\clipper\.venv included) survives a rollback
                // Best effort: one file that can't be restored must not stop the rest
                CopyAppFiles(backupFolder, appFolder, "", replaceFolders: true, bestEffort: true);

                // Try to start the rolled-back version
                string oldExe = Path.Combine(appFolder, "NightShift.exe");
                if (File.Exists(oldExe))
                {
                    try
                    {
                        var psi = new ProcessStartInfo { FileName = oldExe, WorkingDirectory = appFolder, UseShellExecute = true };
                        Process.Start(psi);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Rollback failed: " + ex.Message);
            }
        }

        static void CopyDirectory(string source, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (var file in Directory.GetFiles(source))
            {
                File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), true);
            }
            foreach (var dir in Directory.GetDirectories(source))
            {
                CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
            }
        }

        // True for user data at any depth: a kept top-level folder, a kept top-level file,
        // or anything at or under a kept nested path such as tools\clipper\.venv.
        static bool IsUserData(string relativePath)
        {
            string topName = relativePath.Split(Path.DirectorySeparatorChar)[0];
            foreach (var pf in PreserveFolders)
                if (topName.Equals(pf, StringComparison.OrdinalIgnoreCase))
                    return true;
            foreach (var pf in PreserveFiles)
                if (relativePath.Equals(pf, StringComparison.OrdinalIgnoreCase))
                    return true;
            foreach (var np in PreserveNestedPaths)
                if (relativePath.Equals(np, StringComparison.OrdinalIgnoreCase) ||
                    relativePath.StartsWith(np + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        // True when a kept nested path lies somewhere inside this folder (e.g. "tools" or "tools\clipper").
        static bool ContainsUserData(string relativePath)
        {
            foreach (var np in PreserveNestedPaths)
                if (np.StartsWith(relativePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        // Copies app files from source to dest, never touching user data on either side.
        // replaceFolders: an app folder in dest that holds no user data is deleted first, so stale files go.
        // A folder that holds user data is merged file by file instead.
        // Any failure throws, unless bestEffort (rollback), which logs it and carries on.
        static void CopyAppFiles(string sourceRoot, string destRoot, string relativeDir, bool replaceFolders, bool bestEffort = false)
        {
            string source = relativeDir.Length == 0 ? sourceRoot : Path.Combine(sourceRoot, relativeDir);
            string dest = relativeDir.Length == 0 ? destRoot : Path.Combine(destRoot, relativeDir);

            // Created only when something is copied, so a folder holding nothing but user data
            // (like models\ with only whisper\ in it) doesn't leave an empty copy behind
            void Step(string rel, Action action)
            {
                try { Directory.CreateDirectory(dest); action(); }
                catch (Exception ex) when (bestEffort)
                {
                    Console.Error.WriteLine("Could not restore " + rel + ": " + ex.Message);
                }
            }

            foreach (var file in Directory.GetFiles(source))
            {
                string rel = relativeDir.Length == 0 ? Path.GetFileName(file) : Path.Combine(relativeDir, Path.GetFileName(file));
                if (IsUserData(rel)) continue;
                Step(rel, () => File.Copy(file, Path.Combine(destRoot, rel), true));
            }

            foreach (var dir in Directory.GetDirectories(source))
            {
                string rel = relativeDir.Length == 0 ? Path.GetFileName(dir) : Path.Combine(relativeDir, Path.GetFileName(dir));
                if (IsUserData(rel))
                {
                    Console.WriteLine("Keeping user data: " + rel);
                    continue;
                }
                if (ContainsUserData(rel))
                {
                    CopyAppFiles(sourceRoot, destRoot, rel, replaceFolders, bestEffort);
                }
                else
                {
                    string destDir = Path.Combine(destRoot, rel);
                    Step(rel, () =>
                    {
                        if (replaceFolders && Directory.Exists(destDir)) Directory.Delete(destDir, true);
                        CopyDirectory(dir, destDir);
                    });
                }
            }
        }
    }
}