// Port of legacy connectors.list / configure / disconnect (+ the connector-call authorisation path).
// Legacy source (read-only): the earlier prototype's IpcDispatcher.cs lines 979-1014
// (connectors.list 979-987, configure 989-1003, disconnect 1005-1014); authorisation logic mirrors
// VAANI.Connectors.AccountConnectorsAndSchedulerService.ExecuteConnectorActionAsync
// (unconfigured -> Blocked; telephony/email = Level 4 needs explicit confirmation + PIN; others Level 3).
// Secrets go to the DPAPI secret store via the imported service and are never returned: only CredentialsConfigured.
// Honest note: the imported ExecuteConnectorActionAsync reports Succeeded "Authorized & dispatched" although no
// network transport exists. ExecuteAsync here performs the same checks and then returns TransportNotImplemented
// instead of pretending something was sent.
using VAANI.Connectors;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.App.Work;

public sealed record ConnectorView(
    string ConnectorId, string DisplayName, string Category, string AccountLabel, string Endpoint,
    bool CredentialsConfigured, bool Enabled);

public sealed class ConnectorService
{
    private readonly AccountConnectorsAndSchedulerService _inner;
    private readonly WorkGate _gate;

    public ConnectorService(AccountConnectorsAndSchedulerService inner, PermissionManager permissions, NonDestructiveGuard guard, AuditLogService? audit = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _gate = new WorkGate(permissions, guard, audit);
    }

    public async Task<WorkResult<IReadOnlyList<ConnectorView>>> ListAsync(ConnectorCallContext ctx, CancellationToken ct = default)
    {
        var refusal = await _gate.CheckAsync(ctx, "connectors.list", "connectors.list", PermissionTier.Level1Read, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);
        return new(WorkResultCode.Ok, "Listed connectors.", await ViewsAsync(ct).ConfigureAwait(false));
    }

    public async Task<WorkResult<ConnectorView>> ConfigureAsync(
        ConnectorCallContext ctx, string connectorId, string accountLabel, string? endpointOrHandle, string? secret, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(connectorId)) return new(WorkResultCode.InvalidInput, "connectorId is required.");
        if (secret is not null && (secret.Length > 4096 || secret.Any(char.IsControl)))
            return new(WorkResultCode.InvalidInput, "Secret has an invalid shape (not echoed).");
        if (endpointOrHandle is not null && endpointOrHandle.Any(char.IsControl))
            return new(WorkResultCode.InvalidInput, "Endpoint has control characters.");

        var refusal = await _gate.CheckAsync(ctx, "connectors.configure", $"connectors.configure '{connectorId.Trim()}'", PermissionTier.Level2Assist, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);

        var dto = await _inner.ConfigureConnectorAsync(connectorId, accountLabel ?? "", endpointOrHandle, secret, enabled: true, ct).ConfigureAwait(false);
        if (dto is null) return new(WorkResultCode.NotFound, $"Unknown connector '{connectorId.Trim()}'.");
        return new(WorkResultCode.Ok, $"Saved connector '{dto.DisplayName}' (secret stored in the secret store).", ToView(dto));
    }

    public async Task<WorkResult<string>> DisconnectAsync(ConnectorCallContext ctx, string connectorId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(connectorId)) return new(WorkResultCode.InvalidInput, "connectorId is required.");
        var refusal = await _gate.CheckAsync(ctx, "connectors.disconnect", $"connectors.disconnect '{connectorId.Trim()}'", PermissionTier.Level3Execute, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);
        var found = (await _inner.ListConnectorsAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(c => string.Equals(c.ConnectorId, connectorId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (found is null) return new(WorkResultCode.NotFound, $"Unknown connector '{connectorId.Trim()}'.");
        await _inner.DisconnectConnectorAsync(found.ConnectorId, ct).ConfigureAwait(false);
        return new(WorkResultCode.Ok, $"Disconnected '{found.DisplayName}'.", found.ConnectorId);
    }

    /// <summary>A connector call (send / post / call). Authorised or refused; never claims delivery.</summary>
    public async Task<WorkResult<string>> ExecuteAsync(ConnectorCallContext ctx, string connectorId, string actionType, string payloadSummary, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(connectorId) || string.IsNullOrWhiteSpace(actionType))
            return new(WorkResultCode.InvalidInput, "connectorId and actionType are required.");
        var conn = (await _inner.ListConnectorsAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(c => string.Equals(c.ConnectorId, connectorId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (conn is null) return new(WorkResultCode.NotFound, $"Unknown connector '{connectorId.Trim()}'.");

        var tier = conn.Category is "telephony" or "email" ? PermissionTier.Level4Sensitive : PermissionTier.Level3Execute;
        var refusal = await _gate.CheckAsync(ctx, $"connector.{actionType.Trim()}",
            $"{actionType.Trim()} on {conn.DisplayName} ({payloadSummary})", tier, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);

        if (!conn.IsEnabled || !conn.HasCredentials)
        {
            var reason = $"Connector '{conn.ConnectorId}' is not configured/enabled with stored credentials.";
            await _gate.AuditAsync(ctx, $"connector.{actionType.Trim()}", tier, "Blocked", reason, ct).ConfigureAwait(false);
            return new(WorkResultCode.NotConfigured, reason);
        }

        const string detail = "Authorised, but this build has no network transport for connector actions; nothing was sent.";
        await _gate.AuditAsync(ctx, $"connector.{actionType.Trim()}", tier, "NotDispatched", detail, ct).ConfigureAwait(false);
        return new(WorkResultCode.TransportNotImplemented, detail);
    }

    private async Task<IReadOnlyList<ConnectorView>> ViewsAsync(CancellationToken ct)
        => (await _inner.ListConnectorsAsync(ct).ConfigureAwait(false)).Select(ToView).ToList();

    private static ConnectorView ToView(AccountConnectorDto d)
        => new(d.ConnectorId, d.DisplayName, d.Category, d.AccountLabel, d.EndpointOrHandle, d.HasCredentials, d.IsEnabled);
}
