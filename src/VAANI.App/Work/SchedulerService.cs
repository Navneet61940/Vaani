// Port of legacy scheduler.create / scheduler.delete.
// Legacy source (read-only): the earlier prototype's IpcDispatcher.cs lines 1014-1053
// (scheduler.create 1014-1033, scheduler.delete 1035-1043; runDue 1045-1053 is out of scope).
// Backed by VAANI.Connectors.AccountConnectorsAndSchedulerService (SQLite scheduled_automations).
// Fixes vs legacy: missing connector/action no longer default silently to "youtube_studio"/"publish_update";
// an unrecognised schedule expression is refused instead of silently becoming "in 1 hour";
// scheduling on a connector with no stored credentials is refused (it could never run).
using System.Text.RegularExpressions;
using VAANI.Connectors;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.App.Work;

public sealed record ScheduleView(
    string Id, string Title, string ConnectorId, string ActionType, string PayloadSummary,
    string ScheduleExpression, DateTimeOffset NextRunAtUtc, bool Enabled);

public sealed partial class SchedulerService
{
    private readonly AccountConnectorsAndSchedulerService _inner;
    private readonly WorkGate _gate;

    [GeneratedRegex(@"^\s*(every\s+\d+\s*[mh]|daily\b.*|weekly\b.*)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex KnownExpr();

    public SchedulerService(AccountConnectorsAndSchedulerService inner, PermissionManager permissions, NonDestructiveGuard guard, AuditLogService? audit = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _gate = new WorkGate(permissions, guard, audit);
    }

    public async Task<WorkResult<IReadOnlyList<ScheduleView>>> ListAsync(ConnectorCallContext ctx, CancellationToken ct = default)
    {
        var refusal = await _gate.CheckAsync(ctx, "scheduler.list", "scheduler.list", PermissionTier.Level1Read, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);
        return new(WorkResultCode.Ok, "Listed schedules.", (await _inner.ListSchedulesAsync(ct).ConfigureAwait(false)).Select(ToView).ToList());
    }

    public async Task<WorkResult<ScheduleView>> CreateAsync(
        ConnectorCallContext ctx, string title, string connectorId, string actionType, string payloadSummary,
        string scheduleExpression, DateTimeOffset? nowUtc = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(connectorId) || string.IsNullOrWhiteSpace(actionType))
            return new(WorkResultCode.InvalidInput, "title, connectorId and actionType are required.");
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        if (!ExpressionOk(scheduleExpression, now))
            return new(WorkResultCode.InvalidInput, "Schedule must be 'Every N m|h', 'Daily ...', 'Weekly ...' or a future date/time.");

        var refusal = await _gate.CheckAsync(ctx, "schedule.create",
            $"scheduler.create '{title.Trim()}' {actionType.Trim()} on {connectorId.Trim()} ({payloadSummary})", PermissionTier.Level3Execute, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);

        var conn = (await _inner.ListConnectorsAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(c => string.Equals(c.ConnectorId, connectorId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (conn is null) return new(WorkResultCode.NotFound, $"Unknown connector '{connectorId.Trim()}'.");
        if (!conn.IsEnabled || !conn.HasCredentials)
        {
            var reason = $"Connector '{conn.ConnectorId}' is not configured/enabled with stored credentials; nothing scheduled.";
            await _gate.AuditAsync(ctx, "schedule.create", PermissionTier.Level3Execute, "Blocked", reason, ct).ConfigureAwait(false);
            return new(WorkResultCode.NotConfigured, reason);
        }

        var rec = await _inner.CreateScheduleAsync(title, conn.ConnectorId, actionType, payloadSummary ?? "", scheduleExpression, now, ct).ConfigureAwait(false);
        return new(WorkResultCode.Ok, $"Scheduled '{rec.Title}' ({rec.ScheduleExpression}) on {conn.DisplayName}.", ToView(rec));
    }

    public async Task<WorkResult<string>> DeleteAsync(ConnectorCallContext ctx, string id, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var g)) return new(WorkResultCode.InvalidInput, "Schedule id must be a GUID.");
        var canon = g.ToString("D");
        var refusal = await _gate.CheckAsync(ctx, "schedule.delete", $"scheduler.delete {canon}", PermissionTier.Level3Execute, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);
        if ((await _inner.ListSchedulesAsync(ct).ConfigureAwait(false)).All(s => !string.Equals(s.Id, canon, StringComparison.OrdinalIgnoreCase)))
            return new(WorkResultCode.NotFound, $"No schedule '{canon}'.");
        await _inner.DeleteScheduleAsync(canon, ct).ConfigureAwait(false);
        return new(WorkResultCode.Ok, "Schedule removed.", canon);
    }

    private static bool ExpressionOk(string? expr, DateTimeOffset now)
        => !string.IsNullOrWhiteSpace(expr)
           && (KnownExpr().IsMatch(expr) || (DateTimeOffset.TryParse(expr, out var p) && p > now));

    private static ScheduleView ToView(ScheduledAutomationRecord s)
        => new(s.Id, s.Title, s.ConnectorId, s.ActionType, s.PayloadSummary, s.ScheduleExpression, s.NextRunAtUtc, s.IsEnabled);
}
