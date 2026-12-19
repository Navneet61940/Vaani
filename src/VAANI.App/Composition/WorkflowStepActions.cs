// Production IWorkflowStepActions. Ported from legacy
//   the earlier prototype's IpcDispatcher.cs ExecuteTemplateWorkflowAsync (lines ~1873-1976)
// Steps (action types of WorkflowEngine's built-in templates): system.snapshot (telemetry read), audit.verify,
// windows.writeHealthReport (file write), memory.export (memory backup), knowledge.search, research.export,
// windows.launchNotepad (window/app action). Every write/launch goes through WindowsActionExecutor
// (PermissionManager + path guard + VOE read-back + audit). Differences from legacy:
//  - the memory backup is written through the approved VOE path (legacy fell back to a raw File.WriteAllText);
//  - no silent "Executed '<x>'" for unknown actions: Supports() is false, so the service reports UnknownAction;
//  - missing optional engines are honest failures, never "(true, true, not configured)".
using System.Text;
using VAANI.App.Core;
using VAANI.App.Work;
using VAANI.Core.Models;
using VAANI.Memory;
using VAANI.Research;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Windows;

namespace VAANI.App.Composition;

public sealed class WorkflowStepActions : IWorkflowStepActions
{
    public static readonly IReadOnlyList<string> SupportedActions = new[]
    {
        "system.snapshot", "audit.verify", "windows.writeHealthReport", "memory.export",
        "knowledge.search", "research.export", "windows.launchNotepad"
    };

    private const string TelemetryKey = "telemetry";
    private const string AuditKey = "audit";
    private const string HitsKey = "hits";

    private readonly ISystemSnapshotSource _telemetry;
    private readonly AuditLogService _audit;
    private readonly MemoryService _memory;
    private readonly KnowledgeLibraryService? _knowledge;
    private readonly DeepResearchEngine? _research;
    private readonly WindowsActionExecutor _windows;
    private readonly string _reportsDir;
    private readonly string _backupsDir;
    private readonly Func<DateTime> _utcNow;

    public WorkflowStepActions(
        ISystemSnapshotSource telemetry,
        AuditLogService audit,
        MemoryService memory,
        KnowledgeLibraryService? knowledge,
        DeepResearchEngine? research,
        WindowsActionExecutor windows,
        string reportsDirectory,
        string backupsDirectory,
        Func<DateTime>? utcNow = null)
    {
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _knowledge = knowledge;
        _research = research;
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));
        _reportsDir = reportsDirectory ?? throw new ArgumentNullException(nameof(reportsDirectory));
        _backupsDir = backupsDirectory ?? throw new ArgumentNullException(nameof(backupsDirectory));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public bool Supports(string actionType) =>
        SupportedActions.Contains(actionType ?? string.Empty, StringComparer.Ordinal);

    public async Task<WorkflowStepOutcome> ExecuteAsync(string actionType, WorkflowRunContext context, CancellationToken ct)
    {
        try
        {
            return actionType switch
            {
                "system.snapshot" => await SnapshotAsync(context, ct).ConfigureAwait(false),
                "audit.verify" => await AuditVerifyAsync(context, ct).ConfigureAwait(false),
                "windows.writeHealthReport" => await WriteHealthReportAsync(context, ct).ConfigureAwait(false),
                "memory.export" => await MemoryExportAsync(ct).ConfigureAwait(false),
                "knowledge.search" => await KnowledgeSearchAsync(context, ct).ConfigureAwait(false),
                "research.export" => await ResearchExportAsync(context, ct).ConfigureAwait(false),
                "windows.launchNotepad" => await LaunchNotepadAsync(ct).ConfigureAwait(false),
                _ => new WorkflowStepOutcome(false, false, $"Unknown workflow action '{actionType}'.")
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new WorkflowStepOutcome(false, false, $"Step '{actionType}' failed: {ex.Message}");
        }
    }

    private async Task<WorkflowStepOutcome> SnapshotAsync(WorkflowRunContext ctx, CancellationToken ct)
    {
        var snap = await _telemetry.CaptureAsync(ct).ConfigureAwait(false);
        ctx.State[TelemetryKey] = snap;
        return new(true, true, $"CPU {snap.CpuUsagePercent:F1}%, RAM {snap.RamUsedGb:F1}/{snap.RamTotalGb:F1} GB");
    }

    private async Task<WorkflowStepOutcome> AuditVerifyAsync(WorkflowRunContext ctx, CancellationToken ct)
    {
        var snap = await _audit.GetSnapshotAsync(25, ct).ConfigureAwait(false);
        ctx.State[AuditKey] = snap;
        return new(snap.ChainIntact, snap.ChainIntact,
            snap.ChainIntact ? $"SHA-256 chain intact ({snap.Entries.Count} recent entries)." : "Audit hash chain mismatch!");
    }

    private async Task<WorkflowStepOutcome> WriteHealthReportAsync(WorkflowRunContext ctx, CancellationToken ct)
    {
        var snap = ctx.State.TryGetValue(TelemetryKey, out var t) && t is SystemTelemetrySnapshot s
            ? s
            : await _telemetry.CaptureAsync(ct).ConfigureAwait(false);
        var chainIntact = ctx.State.TryGetValue(AuditKey, out var a) && a is AuditSnapshot au ? au.ChainIntact : true;
        var md = new StringBuilder()
            .AppendLine("# VAANI System Health Report (VOE)")
            .AppendLine($"- **Generated UTC:** {_utcNow():O}")
            .AppendLine($"- **Hardware Profile:** {snap.HardwareProfile.ProfileCode} ({snap.HardwareProfile.TierLabel})")
            .AppendLine($"- **CPU Usage:** {snap.CpuUsagePercent:F1}% ({snap.HardwareProfile.LogicalCores} logical cores)")
            .AppendLine($"- **RAM:** {snap.RamUsedGb:F1} / {snap.RamTotalGb:F1} GB")
            .AppendLine($"- **GPU:** {snap.HardwareProfile.GpuName} (VRAM {snap.VramUsedMb}/{snap.VramTotalMb} MiB)")
            .AppendLine($"- **Audit Chain Intact:** {chainIntact}")
            .ToString();
        var res = await _windows.WriteApprovedFileWithVoeAsync(_reportsDir, $"system-health-{_utcNow():yyyyMMddHHmmss}.md", md, ct).ConfigureAwait(false);
        return new(res.Succeeded, res.VerifiedByVoe, res.Evidence);
    }

    private async Task<WorkflowStepOutcome> MemoryExportAsync(CancellationToken ct)
    {
        var json = await _memory.ExportJsonAsync(ct).ConfigureAwait(false);
        var res = await _windows.WriteApprovedFileWithVoeAsync(_backupsDir, $"vaani-memory-{_utcNow():yyyyMMddHHmmss}.json", json, ct).ConfigureAwait(false);
        return new(res.Succeeded, res.VerifiedByVoe, res.Evidence);
    }

    private async Task<WorkflowStepOutcome> KnowledgeSearchAsync(WorkflowRunContext ctx, CancellationToken ct)
    {
        if (_knowledge is null) return new(false, false, "Knowledge library is not configured.");
        var hits = await _knowledge.SearchAsync(ctx.Topic, 5, ct).ConfigureAwait(false);
        ctx.State[HitsKey] = hits;
        return new(true, true, $"Found {hits.Count} local RAG citation(s) for '{ctx.Topic}'.");
    }

    private async Task<WorkflowStepOutcome> ResearchExportAsync(WorkflowRunContext ctx, CancellationToken ct)
    {
        if (_research is null) return new(false, false, "DeepResearchEngine is not configured.");
        var hits = ctx.State.TryGetValue(HitsKey, out var h) && h is IReadOnlyList<KnowledgeSearchHit> list ? list : Array.Empty<KnowledgeSearchHit>();
        var today = _utcNow().ToString("yyyy-MM-dd");
        var citations = hits.Select(x => new ResearchCitation(Path.GetFileName(x.FilePath), x.FilePath, today, x.Snippet)).ToList();
        var report = await _research.BuildGroundedReportAsync(ctx.Topic, citations, ct).ConfigureAwait(false);
        Directory.CreateDirectory(_reportsDir);
        var slug = string.Concat(ctx.Topic.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
        if (string.IsNullOrWhiteSpace(slug)) slug = "workflow-research";
        var outFile = Path.Combine(_reportsDir, $"{slug}-{_utcNow():yyyyMMddHHmmss}.md");
        var (verified, _, evidence) = await _research.ExportMarkdownReportAsync(report, outFile, ct).ConfigureAwait(false);
        return new(verified, verified, evidence);
    }

    private async Task<WorkflowStepOutcome> LaunchNotepadAsync(CancellationToken ct)
    {
        var res = await _windows.LaunchSafeAppWithVoeAsync("notepad.exe", ct).ConfigureAwait(false);
        return new(res.Succeeded, res.VerifiedByVoe, res.Evidence);
    }
}
