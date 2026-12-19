using System.Diagnostics;
using VAANI.Core.Models;

namespace VAANI.Windows;

/// <summary>
/// Read-only live System Watch telemetry service.
/// Reads real CPU (GetSystemTimes), RAM (GlobalMemoryStatusEx), GPU/VRAM (nvidia-smi),
/// Disk volumes (DriveInfo), and top memory processes. Never kills processes.
/// </summary>
public sealed class SystemWatchService
{
    private readonly HardwareProfileDetector _profileDetector;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    public SystemWatchService(HardwareProfileDetector profileDetector)
    {
        _profileDetector = profileDetector;
        TrySampleCpuPercent();
    }

    public async Task<SystemTelemetrySnapshot> CaptureSnapshotAsync(CancellationToken ct = default)
    {
        var cpuPct = TrySampleCpuPercent();
        var (ramTotalGb, ramUsedGb, ramPct) = HardwareProfileDetector.ReadMemoryStatus();
        var gpu = await _profileDetector.QueryGpuLiveAsync(ct).ConfigureAwait(false);
        var vramPct = gpu.Available && gpu.TotalVramMb > 0
            ? Math.Round((double)gpu.UsedVramMb / gpu.TotalVramMb * 100d, 1)
            : 0d;

        var profile = HardwareProfileDetector.ClassifyProfile(
            Environment.ProcessorCount,
            ramTotalGb,
            gpu.Name,
            gpu.TotalVramMb);

        var drives = ReadDrives();
        var topProcesses = ReadTopProcesses(8);

        return new SystemTelemetrySnapshot(
            CapturedAtUtc: DateTimeOffset.UtcNow,
            CpuUsagePercent: cpuPct,
            RamUsedGb: ramUsedGb,
            RamTotalGb: ramTotalGb,
            RamUsagePercent: ramPct,
            GpuAvailable: gpu.Available,
            GpuName: gpu.Name,
            VramUsedMb: gpu.UsedVramMb,
            VramTotalMb: gpu.TotalVramMb,
            VramUsagePercent: vramPct,
            Drives: drives,
            TopProcesses: topProcesses,
            HardwareProfile: profile);
    }

    private double TrySampleCpuPercent()
    {
        if (!Win32TelemetryNative.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return 0d;
        }

        var idle = idleFt.ToUInt64();
        var kernel = kernelFt.ToUInt64();
        var user = userFt.ToUInt64();

        if (!_hasCpuBaseline)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasCpuBaseline = true;
            return 0d;
        }

        var idleDelta = idle - _prevIdle;
        var kernelDelta = kernel - _prevKernel;
        var userDelta = user - _prevUser;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        var total = kernelDelta + userDelta;
        if (total == 0) return 0d;

        var busy = total >= idleDelta ? total - idleDelta : 0UL;
        return Math.Round(Math.Clamp((double)busy / total * 100d, 0d, 100d), 1);
    }

    private static IReadOnlyList<DriveTelemetry> ReadDrives()
    {
        const double bytesPerGb = 1024d * 1024d * 1024d;
        var list = new List<DriveTelemetry>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady) continue;
                list.Add(new DriveTelemetry(
                    d.Name,
                    Math.Round(d.AvailableFreeSpace / bytesPerGb, 1),
                    Math.Round(d.TotalSize / bytesPerGb, 1)));
            }
        }
        catch
        {
            // Ignore inaccessible drives
        }
        return list;
    }

    private static IReadOnlyList<ProcessTelemetry> ReadTopProcesses(int topN)
    {
        var list = new List<ProcessTelemetry>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var memMb = proc.WorkingSet64 / (1024d * 1024d);
                list.Add(new ProcessTelemetry(proc.Id, proc.ProcessName, Math.Round(memMb, 1)));
            }
            catch
            {
                // Access denied or exited process
            }
            finally
            {
                proc.Dispose();
            }
        }

        return list.OrderByDescending(p => p.MemoryMb).Take(topN).ToList();
    }
}
