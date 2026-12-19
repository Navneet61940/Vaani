// Ported from legacy IpcDispatcher.cs "system.refresh" (lines 294-297) and telemetry in HandleInitAsync (1494).
// SystemWatchService (VAANI.Windows) is a concrete class reading live OS state; it is wrapped behind
// ISystemSnapshotSource so the service is testable without touching the real machine.
// Improved: typed errors, sanity validation of the sample (negative / NaN / >100 % values are DataInvalid).
using VAANI.Core.Models;
using VAANI.Windows;

namespace VAANI.App.Core;

public interface ISystemSnapshotSource
{
    Task<SystemTelemetrySnapshot> CaptureAsync(CancellationToken ct);
}

/// <summary>Real source: legacy SystemWatchService (read-only CPU/RAM/GPU/disk/process telemetry).</summary>
public sealed class SystemWatchSnapshotSource : ISystemSnapshotSource
{
    private readonly SystemWatchService _watch;
    public SystemWatchSnapshotSource(SystemWatchService watch) => _watch = watch ?? throw new ArgumentNullException(nameof(watch));
    public Task<SystemTelemetrySnapshot> CaptureAsync(CancellationToken ct) => _watch.CaptureSnapshotAsync(ct);
}

public sealed class SystemSnapshotService
{
    private readonly ISystemSnapshotSource _source;

    public SystemSnapshotService(ISystemSnapshotSource source) => _source = source ?? throw new ArgumentNullException(nameof(source));

    public async Task<A1aOutcome<SystemTelemetrySnapshot>> RefreshAsync(CancellationToken ct = default)
    {
        SystemTelemetrySnapshot snap;
        try
        {
            snap = await _source.CaptureAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return A1aOutcome<SystemTelemetrySnapshot>.Fail(A1aErrorCode.Cancelled, "Cancelled.");
        }
        catch (Exception ex)
        {
            return A1aOutcome<SystemTelemetrySnapshot>.Fail(A1aErrorCode.SourceFailed, $"System snapshot failed: {ex.Message}");
        }

        if (snap is null)
            return A1aOutcome<SystemTelemetrySnapshot>.Fail(A1aErrorCode.DataInvalid, "System source returned no snapshot.");
        var problem = Validate(snap);
        return problem is null
            ? A1aOutcome<SystemTelemetrySnapshot>.Success(snap)
            : A1aOutcome<SystemTelemetrySnapshot>.Fail(A1aErrorCode.DataInvalid, problem);
    }

    private static string? Validate(SystemTelemetrySnapshot s)
    {
        static bool BadPct(double v) => double.IsNaN(v) || v < 0 || v > 100;
        if (BadPct(s.CpuUsagePercent)) return $"CPU percent out of range: {s.CpuUsagePercent}.";
        if (BadPct(s.RamUsagePercent)) return $"RAM percent out of range: {s.RamUsagePercent}.";
        if (BadPct(s.VramUsagePercent)) return $"VRAM percent out of range: {s.VramUsagePercent}.";
        if (double.IsNaN(s.RamTotalGb) || s.RamTotalGb < 0 || double.IsNaN(s.RamUsedGb) || s.RamUsedGb < 0) return "RAM figures are negative or NaN.";
        if (s.VramTotalMb < 0 || s.VramUsedMb < 0) return "VRAM figures are negative.";
        if (s.Drives is null || s.TopProcesses is null) return "Drive or process list missing.";
        return null;
    }
}
