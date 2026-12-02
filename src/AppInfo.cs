// AppInfo.cs - packaged (Microsoft Store) or the portable zip. One switch the rest of the app reads.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NightShift
{
    public static class AppInfo
    {
        /// Tests set this to true or false. Null uses the real package check.
        public static bool? PackagedOverride;

        static bool? detected;

        public static bool IsPackaged => PackagedOverride ?? Detect();

        /// Settings, logs and downloaded tools. The install folder is read-only in a Store package.
        public static string DataFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NightShift");

        /// Where a Store install keeps new clips. Portable clips stay next to nightshift.json.
        public static string PackagedClipsFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "NightShift");

        static bool Detect()
        {
            if (detected.HasValue) return detected.Value;
            int length = 0;
            int rc = GetCurrentPackageFullName(ref length, null);   // 15700: not a package. 122: it is, and the buffer was too small.
            detected = rc == 122 || rc == 0;
            return detected.Value;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder packageFullName);

        /// Stop Python writing __pycache__ into the install folder, and tell Clipper where models can be saved.
        public static void PrepareChildProcess(ProcessStartInfo psi)
        {
            if (!IsPackaged || psi == null) return;
            psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            psi.Environment["NIGHTSHIFT_DATA"] = DataFolder;
        }
    }
}
