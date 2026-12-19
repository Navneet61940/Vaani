using System.Diagnostics;
using System.Runtime.InteropServices;
using VAANI.Core.Models;

namespace VAANI.Windows;

internal static class Win32TelemetryNative
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    internal struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetSystemTimes(out FileTime lpIdleTime, out FileTime lpKernelTime, out FileTime lpUserTime);
}

public sealed record GpuSample(bool Available, string? Name, int UsedVramMb, int TotalVramMb);

public sealed class HardwareProfileDetector
{
    public async Task<GpuSample> QueryGpuLiveAsync(CancellationToken ct = default)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "nvidia-smi",
                    Arguments = "--query-gpu=name,memory.used,memory.total --format=csv,noheader,nounits",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            if (!proc.Start())
            {
                return new GpuSample(false, null, 0, 0);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
            var output = await proc.StandardOutput.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            var line = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(line))
            {
                return new GpuSample(false, null, 0, 0);
            }

            var parts = line.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length >= 3 &&
                int.TryParse(parts[1], out var usedMb) &&
                int.TryParse(parts[2], out var totalMb))
            {
                return new GpuSample(true, parts[0], usedMb, totalMb);
            }
        }
        catch
        {
            // Graceful fallback when nvidia-smi is unavailable or no NVIDIA GPU exists
        }

        return new GpuSample(false, null, 0, 0);
    }

    public static (double TotalGb, double UsedGb, double UsagePercent) ReadMemoryStatus()
    {
        var mem = new Win32TelemetryNative.MemoryStatusEx
        {
            dwLength = (uint)Marshal.SizeOf<Win32TelemetryNative.MemoryStatusEx>()
        };

        if (!Win32TelemetryNative.GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
        {
            return (0, 0, 0);
        }

        const double bytesPerGb = 1024d * 1024d * 1024d;
        var totalGb = mem.ullTotalPhys / bytesPerGb;
        var usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / bytesPerGb;
        var pct = (usedGb / totalGb) * 100d;
        return (Math.Round(totalGb, 2), Math.Round(usedGb, 2), Math.Round(pct, 1));
    }

    public async Task<HardwareProfile> DetectAsync(CancellationToken ct = default)
    {
        var (totalRamGb, _, _) = ReadMemoryStatus();
        var gpu = await QueryGpuLiveAsync(ct).ConfigureAwait(false);
        return ClassifyProfile(Environment.ProcessorCount, totalRamGb, gpu.Name, gpu.TotalVramMb);
    }

    public static HardwareProfile ClassifyProfile(int logicalCores, double ramTotalGb, string? gpuName, int totalVramMb)
    {
        // Profile B: Workstation / High-VRAM (>= 12 GB VRAM)
        if (totalVramMb >= 12_000)
        {
            return new HardwareProfile(
                ProfileCode: "Profile B",
                TierLabel: "Workstation / High-VRAM",
                LogicalCores: logicalCores,
                RamTotalGb: Math.Round(ramTotalGb, 1),
                GpuName: gpuName,
                TotalVramMb: totalVramMb,
                MaxConcurrentLocalModels: ramTotalGb >= 48 ? 3 : 2,
                EnableStrictVramGuard: false);
        }

        // Profile A: Mid-Range / Low-VRAM (e.g., 4–8 GB VRAM or CPU-only)
        return new HardwareProfile(
            ProfileCode: "Profile A",
            TierLabel: "Mid-Range / Low-VRAM Guard",
            LogicalCores: logicalCores,
            RamTotalGb: Math.Round(ramTotalGb, 1),
            GpuName: gpuName,
            TotalVramMb: totalVramMb,
            MaxConcurrentLocalModels: 1,
            EnableStrictVramGuard: true);
    }
}
