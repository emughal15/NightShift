// Native.cs - the Windows parts: keep the PC awake, group a job's processes, find and stop processes.
using System;                                   // basic .NET types
using System.Collections.Generic;               // List<T>
using System.Diagnostics;                       // Process
using System.Management;                        // WMI: program paths and command lines of running processes
using System.Runtime.InteropServices;           // calling Windows functions directly
using System.Text.RegularExpressions;           // pattern matching

namespace NightShift
{
    /// Dark mode title bar support (DwmSetWindowAttribute).
    public static class DarkTitleBar
    {
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        const int DWMWA_BORDER_COLOR = 34, DWMWA_CAPTION_COLOR = 35, DWMWA_TEXT_COLOR = 36;  // Windows 11 only
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// Dark or light title bar. On Windows 11 it also takes the window's own colours, so the bar
        /// blends into the page instead of sitting on top as a white or grey strip.
        public static void Set(IntPtr handle, bool dark)
        {
            int value = dark ? 1 : 0;
            DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
            var p = DesktopStyle.Current;
            int caption = ColorRef(p.Surface), text = ColorRef(p.Ink), border = ColorRef(p.Line);
            DwmSetWindowAttribute(handle, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));  // fails quietly on Windows 10
            DwmSetWindowAttribute(handle, DWMWA_TEXT_COLOR, ref text, sizeof(int));
            DwmSetWindowAttribute(handle, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        }

        static int ColorRef(System.Drawing.Color c) => c.R | c.G << 8 | c.B << 16;    // Windows wants 0x00BBGGRR
    }

    /// Stops the PC going to sleep while jobs run.
    public static class KeepAwake
    {
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);  // the Windows "don't sleep" switch
        const uint ES_CONTINUOUS = 0x80000000;          // keep the setting until changed
        const uint ES_SYSTEM_REQUIRED = 0x00000001;     // the PC must stay on (the screen may still turn off)
        static bool on;                                 // what we last asked for
        public static bool IsOn { get { return on; } }  // for the status bar

        public static void Set(bool wantOn)             // turn it on or off (only calls Windows when it changes)
        {
            if (wantOn == on) return;                                                    // nothing to change
            SetThreadExecutionState(wantOn ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);  // ask Windows
            on = wantOn;                                                                 // remember
        }
    }

    /// A Windows "job object": every program a job starts (and everything those start) lands in one group,
    /// so pausing can stop all of them at once, and nothing is left running on the GPU.
    public sealed class ProcessGroup : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attributes, string name);  // make a group
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size);   // set its rules
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);                     // put a program in it
        [DllImport("kernel32.dll")] static extern bool TerminateJobObject(IntPtr job, uint exitCode);                            // stop everything in it
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);                                               // let go of it

        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits                               // the group's basic rules (Windows layout)
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }  // unused, but part of the layout

        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits                            // the full rules block Windows expects
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        const int ExtendedLimitInformation = 9;          // "these are the extended rules"
        const uint KillOnJobClose = 0x2000;              // rule: when NightShift lets go (or crashes), stop everything in the group
        IntPtr handle;                                   // Windows' id for the group

        public ProcessGroup()
        {
            handle = CreateJobObject(IntPtr.Zero, null);                                 // make an unnamed group
            var rules = new ExtendedLimits();                                            // empty rules
            rules.Basic.LimitFlags = KillOnJobClose;                                     // switch on the one rule we want
            int size = Marshal.SizeOf(typeof(ExtendedLimits));                           // how many bytes the rules take
            IntPtr mem = Marshal.AllocHGlobal(size);                                     // memory to pass them in
            try
            {
                Marshal.StructureToPtr(rules, mem, false);                               // copy the rules into it
                SetInformationJobObject(handle, ExtendedLimitInformation, mem, (uint)size);  // give them to Windows
            }
            finally { Marshal.FreeHGlobal(mem); }                                        // free that memory
        }

        [DllImport("kernel32.dll")] static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size, out uint returned);  // ask what's in the group
        const int BasicProcessIdList = 3;                // "give me the list of process ids"

        /// The ids of every process in the group right now (the job and all its helpers).
        public List<int> ProcessIds()
        {
            var ids = new List<int>();                                                   // the answer
            if (handle == IntPtr.Zero) return ids;                                       // no group
            const int max = 4096;                                                        // room for this many processes
            int size = 8 + max * IntPtr.Size;                                            // two counts, then the ids
            IntPtr mem = Marshal.AllocHGlobal(size);                                     // memory for Windows to fill in
            try
            {
                uint got;
                if (!QueryInformationJobObject(handle, BasicProcessIdList, mem, (uint)size, out got)) return ids;  // Windows said no
                int count = Marshal.ReadInt32(mem, 4);                                   // how many ids it wrote
                for (int i = 0; i < count && i < max; i++)
                    ids.Add((int)Marshal.ReadIntPtr(mem, 8 + i * IntPtr.Size).ToInt64()); // read each id
            }
            finally { Marshal.FreeHGlobal(mem); }                                        // free that memory
            return ids;
        }

        public bool Add(Process p) { return handle != IntPtr.Zero && AssignProcessToJobObject(handle, p.Handle); }  // put a started program in the group
        public void KillAll() { if (handle != IntPtr.Zero) TerminateJobObject(handle, 1); }                        // stop the job and all its helpers

        public void Dispose()                                                            // done with the group
        {
            if (handle == IntPtr.Zero) return;                                           // already closed
            CloseHandle(handle);                                                         // close it (stops anything still inside)
            handle = IntPtr.Zero;
        }
    }

    /// Finding and stopping processes by name or path, with * wildcards.
    public static class Procs
    {
        static Regex Wild(string pattern)                                                // turn "Fortnite*" into a pattern matcher
        {
            return new Regex("^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase);
        }

        static string NoExe(string s)                                                    // "app.exe" -> "app"
        {
            return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s.Substring(0, s.Length - 4) : s;
        }

        static bool Usable(string p)                                                     // ignore blank lines and "*" (which would match everything)
        {
            return !string.IsNullOrWhiteSpace(p) && p.Trim().Trim('*', '?', ' ').Length >= 3;
        }

        /// The names of running programs that match any of the patterns (names only; used for games).
        public static List<string> RunningByName(IEnumerable<string> patterns)
        {
            var found = new List<string>();                                              // the matches
            var rx = new List<Regex>();                                                  // one matcher per pattern
            foreach (var p in patterns) if (Usable(p)) rx.Add(Wild(NoExe(p.Trim())));    // build them
            if (rx.Count == 0) return found;                                             // no patterns: nothing to look for
            foreach (var proc in Process.GetProcesses())                                 // every running program
            {
                using (proc)                                                             // free each one after looking
                {
                    string name;
                    try { name = proc.ProcessName; } catch { continue; }                 // it may have just closed
                    foreach (var r in rx)
                        if (r.IsMatch(name) && !found.Contains(name)) found.Add(name);   // remember each match once
                }
            }
            return found;
        }

        /// Stops every process whose name, program path or command line matches a pattern.
        /// Returns how many it stopped. Never touches NightShift itself.
        public static int StopMatching(IEnumerable<string> patterns, Action<string> log)
        {
            var byName = new List<Regex>();                                              // matchers for names ("some-app")
            var byText = new List<Regex>();                                              // matchers for paths and command lines ("D:\SomeApp\*")
            foreach (var p in patterns)
            {
                if (!Usable(p)) continue;                                                // skip blanks and "*"
                byName.Add(Wild(NoExe(p.Trim())));
                byText.Add(Wild(p.Trim()));
            }
            if (byName.Count == 0) return 0;                                             // nothing to stop
            int me = Process.GetCurrentProcess().Id;                                     // NightShift's own id
            int stopped = 0;
            try
            {
                using (var search = new ManagementObjectSearcher("SELECT ProcessId, Name, ExecutablePath, CommandLine FROM Win32_Process"))  // ask Windows for every process
                using (var results = search.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo)
                        {
                            int pid = Convert.ToInt32(mo["ProcessId"]);                  // its id
                            if (pid == me || pid <= 4) continue;                         // never NightShift or Windows' core
                            string name = NoExe(mo["Name"] as string ?? "");             // its name
                            string path = mo["ExecutablePath"] as string ?? "";          // its program file
                            string cmd = mo["CommandLine"] as string ?? "";              // how it was started
                            bool hit = false;
                            for (int i = 0; i < byName.Count && !hit; i++)               // does any pattern match?
                                hit = byName[i].IsMatch(name) || (path != "" && byText[i].IsMatch(path)) || (cmd != "" && byText[i].IsMatch(cmd));
                            if (!hit) continue;
                            try
                            {
                                using (var p = Process.GetProcessById(pid)) p.Kill();    // stop it
                                stopped++;
                                if (log != null) log("Closed " + name + " (process " + pid + ") before the job.");
                            }
                            catch { }                                                    // already gone, or not allowed
                        }
                    }
                }
            }
            catch (Exception ex) { if (log != null) log("Could not list processes: " + ex.Message); }  // WMI broken: carry on
            return stopped;
        }

        /// Name, program path and command line for some process ids (ids that have closed are left out).
        public static List<ProcInfo> Describe(IEnumerable<int> pids)
        {
            var want = new HashSet<int>(pids);                                           // the ids we care about
            var found = new List<ProcInfo>();                                            // the answer
            if (want.Count == 0) return found;                                           // nothing asked
            try
            {
                using (var search = new ManagementObjectSearcher("SELECT ProcessId, Name, ExecutablePath, CommandLine FROM Win32_Process"))  // every process
                using (var results = search.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo)
                        {
                            int pid = Convert.ToInt32(mo["ProcessId"]);                  // its id
                            if (!want.Contains(pid)) continue;                           // not one of ours to describe
                            found.Add(new ProcInfo
                            {
                                Id = pid,
                                Name = NoExe(mo["Name"] as string ?? ""),                // "python"
                                Path = mo["ExecutablePath"] as string ?? "",             // "D:\...\python.exe"
                                CommandLine = mo["CommandLine"] as string ?? "",         // "python wgp.py --listen"
                            });
                        }
                    }
                }
            }
            catch { }                                                                    // WMI broken: describe nothing
            foreach (int pid in want)                                                    // WMI missed some: fall back to the name only
            {
                if (found.Exists(f => f.Id == pid)) continue;
                try { using (var p = Process.GetProcessById(pid)) found.Add(new ProcInfo { Id = pid, Name = p.ProcessName }); } catch { }  // closed already: skip it
            }
            return found;
        }

        /// True if a process matches any of the patterns, by name, program path or command line.
        public static bool Matches(ProcInfo p, IEnumerable<string> patterns)
        {
            foreach (var raw in patterns)                                                // each pattern
            {
                if (!Usable(raw)) continue;                                              // skip blanks and "*"
                string pat = raw.Trim();
                if (Wild(NoExe(pat)).IsMatch(p.Name ?? "")) return true;                 // the name matches
                var text = Wild(pat);                                                    // a matcher for paths and command lines
                if (!string.IsNullOrEmpty(p.Path) && text.IsMatch(p.Path)) return true;  // the program path matches
                if (!string.IsNullOrEmpty(p.CommandLine) && text.IsMatch(p.CommandLine)) return true;  // the command line matches
            }
            return false;
        }

        /// Stops one process (and only that one). Returns true if it worked.
        public static bool Stop(int pid)
        {
            if (pid == Process.GetCurrentProcess().Id || pid <= 4) return false;         // never NightShift or Windows' core
            try { using (var p = Process.GetProcessById(pid)) { p.Kill(); p.WaitForExit(3000); } return true; }  // stop it and wait a moment
            catch { return false; }                                                      // already gone, or not allowed
        }
    }

    /// What we know about one running process.
    public class ProcInfo
    {
        public int Id;                  // process id
        public string Name = "";        // e.g. "python"
        public string Path = "";        // e.g. "D:\pinokio\...\python.exe"
        public string CommandLine = ""; // e.g. "python wgp.py"
        public long GpuBytes;           // dedicated graphics memory it holds (filled in by Gpu)
    }

    /// The "start NightShift when I sign in" switch: a value under HKCU\...\Run (no admin rights needed).
    public static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";         // Windows starts everything listed here at sign-in
        public const string Flag = "--startup";                                          // added to the command, so NightShift knows it was started by Windows

        /// Turns starting with Windows on or off. valueName lets the tests use their own entry.
        public static void Set(bool on, string valueName = "NightShift", string exePath = null)
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))  // open (or make) the Run key
            {
                if (on) key.SetValue(valueName, "\"" + (exePath ?? Environment.ProcessPath) + "\" " + Flag);  // "C:\...\NightShift.exe" --startup
                else if (key.GetValue(valueName) != null) key.DeleteValue(valueName);   // remove our entry if it's there
            }
        }

        /// What is registered now (null = nothing).
        public static string Get(string valueName = "NightShift")
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))   // read-only
                return key?.GetValue(valueName) as string;
        }
    }
}
