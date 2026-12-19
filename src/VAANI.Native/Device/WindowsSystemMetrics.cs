// QA 2026-12-18 HARD-06: the real Windows implementation of ISystemMetrics. Read only. CPU is MEASURED (GetSystemTimes before / after a 500 ms sample, and each
// program's processor time over the same window), RAM from GlobalMemoryStatusEx, disks from DriveInfo (fixed, ready drives), programs from the process
// list grouped by exe name. Only names and numbers leave this class: never a path, a command line or a window title.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using VAANI.Brain.Actions;

namespace VAANI.Native.Device;

public sealed class WindowsSystemMetrics : ISystemMetrics
{
    public const int SampleMs = 500;
    public const int Top = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { public uint Low, High; public ulong Value => ((ulong)High << 32) | Low; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    public SystemMetrics? Read()
    {
        try
        {
            var procBefore = Snapshot();
            var haveTimes0 = GetSystemTimes(out var i0, out var k0, out var u0);
            var sw = Stopwatch.StartNew();
            Thread.Sleep(SampleMs);
            var haveTimes1 = GetSystemTimes(out var i1, out var k1, out var u1);
            var elapsed = sw.Elapsed;
            var procAfter = Snapshot();

            double? cpu = null;
            if (haveTimes0 && haveTimes1)
            {
                var total = (double)((k1.Value - k0.Value) + (u1.Value - u0.Value));   // kernel time includes idle time
                var idle = (double)(i1.Value - i0.Value);
                if (total > 0) cpu = Math.Clamp((total - idle) / total * 100.0, 0, 100);
            }

            long? ramTotal = null, ramUsed = null;
            var ms = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref ms)) { ramTotal = (long)ms.TotalPhys; ramUsed = (long)(ms.TotalPhys - ms.AvailPhys); }

            var disks = new List<DiskUsage>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try { if (d.DriveType == DriveType.Fixed && d.IsReady) disks.Add(new DiskUsage(d.Name.TrimEnd('\\'), d.TotalSize, d.AvailableFreeSpace)); }
                    catch (Exception) { /* a drive that cannot be read is left out */ }
                }
            }
            catch (Exception) { }

            var cores = Math.Max(1, Environment.ProcessorCount);
            var groups = new Dictionary<string, (int Count, long Mem, double Cpu, bool CpuKnown)>(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, p) in procAfter)
            {
                (int Count, long Mem, double Cpu, bool CpuKnown) g = groups.TryGetValue(p.Name, out var e) ? e : (0, 0L, 0.0, false);
                g.Count++; g.Mem += p.Mem;
                if (p.CpuMs is { } c1 && procBefore.TryGetValue(id, out var b) && b.CpuMs is { } c0 && b.Name == p.Name && elapsed.TotalMilliseconds > 0)
                { g.Cpu += Math.Max(0, c1 - c0) / (elapsed.TotalMilliseconds * cores) * 100.0; g.CpuKnown = true; }
                groups[p.Name] = g;
            }
            var all = groups.Select(kv => new ProcessUsage(kv.Key, kv.Value.Count, kv.Value.Mem, kv.Value.CpuKnown ? Math.Round(Math.Clamp(kv.Value.Cpu, 0, 100), 1) : null)).ToList();
            var byMem = all.OrderByDescending(p => p.WorkingSetBytes).Take(Top).ToList();
            var byCpu = all.Where(p => p.CpuPercent is > 0.4).OrderByDescending(p => p.CpuPercent).Take(3).ToList();

            if (cpu is null && ramTotal is null && disks.Count == 0 && byMem.Count == 0) return null;
            return new SystemMetrics(cpu is null ? null : Math.Round(cpu.Value, 0), ramTotal, ramUsed, disks, byMem, byCpu, TimeSpan.FromMilliseconds(Environment.TickCount64));
        }
        catch (Exception) { return null; }
    }

    private static Dictionary<int, (string Name, long Mem, double? CpuMs)> Snapshot()
    {
        var map = new Dictionary<int, (string, long, double?)>();
        Process[] list;
        try { list = Process.GetProcesses(); } catch (Exception) { return map; }
        foreach (var p in list)
        {
            try
            {
                if (p.Id == 0 || p.Id == 4) continue;   // Idle / System: not programs
                double? cpu = null;
                try { cpu = p.TotalProcessorTime.TotalMilliseconds; } catch (Exception) { /* access denied: the CPU share stays unknown */ }
                map[p.Id] = (p.ProcessName, p.WorkingSet64, cpu);
            }
            catch (Exception) { /* the process ended meanwhile */ }
            finally { p.Dispose(); }
        }
        return map;
    }
}
