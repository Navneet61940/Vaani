// A2c shared types for CloudProviderService / ExtensionService / ConnectorService / SchedulerService.
// Legacy source (read-only): the earlier prototype's IpcDispatcher.cs lines ~817-1053
// (cloud.*, extensions.*, connectors.*, scheduler.*). The legacy handlers posted JSON events to a web page;
// here every operation returns a typed record. Legacy called the registry/connector libs directly with no
// permission check on most paths; the owner's brief requires PermissionManager + NonDestructiveGuard on all.
using VAANI.AI;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.App.Work;

/// <summary>Closed outcome codes. UI/voice layers localise from the code; Detail is English diagnostic text and never holds a secret.</summary>
public enum WorkResultCode
{
    Ok,
    PermissionDenied,      // PermissionManager said no (kill-switch, PIN, ...)
    ConfirmationRequired,  // Level 4 action without explicit user confirmation
    DestructiveBlocked,    // NonDestructiveGuard blocked the user's words / action text
    NotConfigured,         // connector has no enabled credentials
    PathTraversal,         // id or install path escapes the extensions root
    NotFound,
    InvalidInput,
    UnknownProvider,
    TransportNotImplemented, // connector action authorised, but no network transport exists in this build
    Failed
}

/// <summary>Typed service result. <see cref="Value"/> is only set when <see cref="Succeeded"/>.</summary>
public sealed record WorkResult<T>(WorkResultCode Code, string Detail, T? Value = default)
{
    public bool Succeeded => Code == WorkResultCode.Ok;
}

/// <summary>Who is asking and in which words. UserRequestText is screened by the guard (EN / Hindi / Hinglish rules).</summary>
public sealed record ConnectorCallContext(
    string Actor = "user",
    string? UserRequestText = null,
    bool ExplicitUserConfirmed = false,
    string? SecondaryPin = null,
    bool IsVoiceInput = false,
    double? AsrConfidence = null);

/// <summary>Shared gate: guard on the user's words first (typed DestructiveBlocked), then PermissionManager.</summary>
internal sealed class WorkGate
{
    private readonly PermissionManager _permissions;
    private readonly NonDestructiveGuard _guard;
    private readonly AuditLogService? _audit;

    public WorkGate(PermissionManager permissions, NonDestructiveGuard guard, AuditLogService? audit)
    {
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _audit = audit;
    }

    /// <summary>Returns null when allowed; otherwise a refusal (code, detail). Never receives secrets in actionDescription.</summary>
    public async Task<(WorkResultCode Code, string Detail)?> CheckAsync(
        ConnectorCallContext ctx, string action, string actionDescription, PermissionTier tier, CancellationToken ct)
    {
        ctx ??= new ConnectorCallContext();
        foreach (var text in new[] { ctx.UserRequestText, actionDescription })
        {
            var g = _guard.EvaluateInput(text, ctx.IsVoiceInput, ctx.AsrConfidence);
            if (g.IsBlocked)
            {
                var detail = $"[{g.RuleId}] {g.Reason}";
                await AuditAsync(ctx, action, tier, "Blocked", detail, ct).ConfigureAwait(false);
                return (WorkResultCode.DestructiveBlocked, detail);
            }
        }

        var d = _permissions.Authorize(ctx.Actor, actionDescription, tier, ctx.ExplicitUserConfirmed,
            ctx.IsVoiceInput, ctx.AsrConfidence, ctx.SecondaryPin);
        if (!d.Allowed)
        {
            await AuditAsync(ctx, action, tier, "Blocked", d.Reason, ct).ConfigureAwait(false);
            return (d.RequiresExplicitConfirmation ? WorkResultCode.ConfirmationRequired : WorkResultCode.PermissionDenied, d.Reason);
        }
        return null;
    }

    public Task AuditAsync(ConnectorCallContext ctx, string action, PermissionTier tier, string outcome, string detail, CancellationToken ct)
        => _audit is null ? Task.CompletedTask : _audit.RecordAsync(ctx?.Actor ?? "user", action, tier, outcome, detail, ct);
}
