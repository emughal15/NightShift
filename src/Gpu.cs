// Gpu.cs - reads the graphics card's load, memory and temperature from Windows, and which programs hold GPU memory.
// Uses the same Windows performance counters as Task Manager ("GPU Engine", "GPU Adapter Memory", "GPU Process Memory"),
// so it works on AMD, NVIDIA and Intel cards alike. The temperature comes from the graphics driver and may be missing.
using System;                                   // basic .NET types
using System.Collections.Generic;               // lists and dictionaries
using System.Diagnostics;                       // performance counters
using System.Linq;                              // sums and sorting
using System.Runtime.InteropServices;           // calling Windows functions directly

namespace NightShift
{
    /// One reading of the graphics card.
    public class GpuSample
    {
        public double? Percent;         // how busy the busiest engine is, 0-100 (null = not known yet)
        public long UsedBytes;          // dedicated graphics memory in use
        public long TotalBytes;         // dedicated graphics memory in total (0 = not known)
        public double? TempC;           // temperature in °C (null = the driver doesn't say)
        public string Error;            // why there's no reading, if there isn't one
    }

    /// Takes readings. Keep one Gpu object and call Sample() every few seconds: the load is worked out from the change since the last call.
    public class Gpu
    {
        Dictionary<string, CounterSample> lastEngine = new Dictionary<string, CounterSample>();  // the previous engine readings, by instance name
        readonly Dictionary<string, AdapterInfo> adapters = new Dictionary<string, AdapterInfo>();  // what we learned about each card, by its "luid_..." id

        class AdapterInfo { public long Total; public bool TriedTotal; public bool NoTemp; }      // total memory, and whether the temperature works

        /// One reading of the main graphics card (the one with the most memory).
        public GpuSample Sample()
        {
            var s = new GpuSample();
            try
            {
                var used = new Dictionary<string, long>();                                    // memory in use, per card
                var mem = new PerformanceCounterCategory("GPU Adapter Memory").ReadCategory(); // every card's memory counters
                var ded = mem["dedicated usage"];                                             // the "dedicated" one (the card's own memory)
                if (ded != null)
                    foreach (InstanceData d in ded.Values) used[AdapterId(d.InstanceName)] = d.RawValue;  // bytes in use on each card
                if (used.Count == 0) { s.Error = "no GPU counters"; return s; }               // Windows has no GPU counters here

                foreach (var id in used.Keys)                                                 // learn each card's total memory once
                {
                    if (!adapters.ContainsKey(id)) adapters[id] = new AdapterInfo();
                    var a = adapters[id];
                    if (!a.TriedTotal) { a.Total = Kmt.TotalMemory(id); a.TriedTotal = true; }  // ask the driver
                }
                string main = used.Keys.OrderByDescending(id => adapters[id].Total).ThenByDescending(id => used[id]).First();  // the big card
                s.UsedBytes = used[main];
                s.TotalBytes = adapters[main].Total;

                s.Percent = EnginePercent(main);                                              // how busy it is
                if (!adapters[main].NoTemp)                                                   // the temperature, if the driver gives it
                {
                    s.TempC = Kmt.Temperature(main);
                    if (s.TempC == null) adapters[main].NoTemp = true;                        // it doesn't: stop asking
                }
            }
            catch (Exception ex) { s.Error = ex.Message; }                                    // counters broken: say why
            return s;
        }

        /// The busiest engine type's load (3D, Compute, Copy, Video...) on one card, like Task Manager shows.
        double? EnginePercent(string adapter)
        {
            var data = new PerformanceCounterCategory("GPU Engine").ReadCategory();           // every engine of every process
            var util = data["utilization percentage"];                                        // the load counter
            var now = new Dictionary<string, CounterSample>();                                // this reading, to compare next time
            var byType = new Dictionary<string, double>();                                    // load per engine type
            if (util == null) return null;
            foreach (InstanceData d in util.Values)                                           // each process-engine pair
            {
                now[d.InstanceName] = d.Sample;                                               // remember it
                if (AdapterId(d.InstanceName) != adapter) continue;                           // another card
                CounterSample before;
                if (!lastEngine.TryGetValue(d.InstanceName, out before)) continue;            // new since last time: no change to measure yet
                double pct = CounterSample.Calculate(before, d.Sample);                       // the load since the last reading
                string type = EngineType(d.InstanceName);                                     // "3D", "Compute_0" ...
                byType[type] = (byType.TryGetValue(type, out double sum) ? sum : 0) + pct;    // add up all processes using that engine
            }
            bool first = lastEngine.Count == 0;                                               // the very first reading has nothing to compare with
            lastEngine = now;
            if (first) return null;                                                           // not known yet
            return byType.Count == 0 ? 0 : Math.Min(100, byType.Values.Max());                // the busiest engine type
        }

        /// Programs holding at least minBytes of dedicated GPU memory, biggest first.
        public static List<ProcInfo> Users(long minBytes)
        {
            var bytes = new Dictionary<int, long>();                                          // memory per process id
            var data = new PerformanceCounterCategory("GPU Process Memory").ReadCategory();   // every process's GPU memory
            var ded = data["dedicated usage"];
            if (ded != null)
                foreach (InstanceData d in ded.Values)                                        // "pid_1234_luid_..._phys_0"
                {
                    int pid = PidOf(d.InstanceName);
                    if (pid <= 0) continue;                                                   // not a process entry
                    bytes[pid] = (bytes.TryGetValue(pid, out long b) ? b : 0) + d.RawValue;  // add up its use on every card
                }
            var big = bytes.Where(kv => kv.Value >= minBytes).ToList();                       // only the big users
            var info = Procs.Describe(big.Select(kv => kv.Key));                              // their names and command lines
            foreach (var p in info) p.GpuBytes = bytes[p.Id];                                 // add how much each holds
            return info.OrderByDescending(p => p.GpuBytes).ToList();
        }

        static string AdapterId(string instance)                                              // "pid_1_luid_0x0_0x1393_phys_0_eng_0..." -> "luid_0x0_0x1393_phys_0"
        {
            int i = instance.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);            // where the card id starts
            if (i < 0) return instance;
            int e = instance.IndexOf("_eng_", i, StringComparison.OrdinalIgnoreCase);         // and where it ends (engines have more after it)
            return e < 0 ? instance.Substring(i) : instance.Substring(i, e - i);
        }

        static string EngineType(string instance)                                             // "..._engtype_3D" -> "3D"
        {
            int i = instance.LastIndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
            return i < 0 ? "?" : instance.Substring(i + 8);
        }

        static int PidOf(string instance)                                                     // "pid_1234_luid..." -> 1234
        {
            if (!instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return -1;
            int e = instance.IndexOf('_', 4);                                                 // the "_" after the number
            return e > 4 && int.TryParse(instance.Substring(4, e - 4), out int pid) ? pid : -1;
        }

        public static string GB(long bytes) { return (bytes / 1073741824.0).ToString("0.0"); }  // bytes -> "17.2"
    }

    /// Asks the graphics driver directly (the "D3DKMT" functions Task Manager uses) for total memory and temperature.
    static class Kmt
    {
        [StructLayout(LayoutKind.Sequential)] struct OpenFromLuid { public uint LowPart; public int HighPart; public uint Adapter; }       // "open this card"
        [StructLayout(LayoutKind.Sequential)] struct Query { public uint Adapter; public int Type; public IntPtr Data; public uint DataSize; }  // "tell me X about it"
        [StructLayout(LayoutKind.Sequential)] struct Close { public uint Adapter; }                                                         // "done with it"
        [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(ref OpenFromLuid o);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref Query q);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref Close c);
        const int SegmentSize = 3;        // question type: memory sizes
        const int AdapterPerfData = 62;   // question type: clocks, fan, power and temperature (Windows 10 1803 and later)

        /// Dedicated memory of a card, e.g. 20 GB. 0 if the driver won't say.
        public static long TotalMemory(string adapterId)
        {
            byte[] answer = Ask(adapterId, SegmentSize, 0, 24);                                // three 8-byte numbers; the first is the card's own memory
            return answer == null ? 0 : BitConverter.ToInt64(answer, 0);
        }

        /// The card's temperature in °C, or null if the driver doesn't report it.
        public static double? Temperature(string adapterId)
        {
            foreach (int size in new[] { 72, 64 })                                             // the answer's size differs between Windows versions
            {
                byte[] answer = Ask(adapterId, AdapterPerfData, 0, size);
                if (answer == null) continue;                                                  // wrong size or not supported: try the next
                uint deci = BitConverter.ToUInt32(answer, 48);                                 // tenths of a degree, after the clock and fan numbers
                if (deci == 0 || deci > 1500) return null;                                     // 0 = not reported; over 150 °C = nonsense
                return deci / 10.0;
            }
            return null;
        }

        /// Opens the card, asks one question, closes it. Returns the answer bytes, or null if anything failed.
        static byte[] Ask(string adapterId, int type, int firstInt, int size)
        {
            uint low; int high;
            if (!ParseLuid(adapterId, out low, out high)) return null;                         // not a card id we understand
            var open = new OpenFromLuid { LowPart = low, HighPart = high };
            try { if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return null; }                 // couldn't open it
            catch { return null; }                                                             // the function is missing (very old Windows)
            IntPtr mem = Marshal.AllocHGlobal(size);                                           // room for the answer
            try
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(mem, i, 0);                   // start from zeros
                Marshal.WriteInt32(mem, 0, firstInt);                                          // the first number is an input (which physical card)
                var q = new Query { Adapter = open.Adapter, Type = type, Data = mem, DataSize = (uint)size };
                if (D3DKMTQueryAdapterInfo(ref q) != 0) return null;                           // the driver said no
                var bytes = new byte[size];
                Marshal.Copy(mem, bytes, 0, size);                                             // copy the answer out
                return bytes;
            }
            catch { return null; }
            finally
            {
                Marshal.FreeHGlobal(mem);                                                      // free the memory
                var c = new Close { Adapter = open.Adapter };
                try { D3DKMTCloseAdapter(ref c); } catch { }                                   // and let go of the card
            }
        }

        static bool ParseLuid(string id, out uint low, out int high)                           // "luid_0x00000000_0x00013939_phys_0" -> high 0, low 0x13939
        {
            low = 0; high = 0;
            var parts = id.Split('_');                                                         // "luid", "0x00000000", "0x00013939", "phys", "0"
            if (parts.Length < 3) return false;
            try
            {
                high = Convert.ToInt32(parts[1], 16);                                          // the high half
                low = Convert.ToUInt32(parts[2], 16);                                          // the low half
                return true;
            }
            catch { return false; }
        }
    }
}
