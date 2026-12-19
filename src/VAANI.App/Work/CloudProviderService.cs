// Port of legacy cloud.list / cloud.configure.
// Legacy source (read-only): the earlier prototype's IpcDispatcher.cs lines 817-861
// (cloud.list 817-825, cloud.configure 827-840; cloud.setActive/clearKey 842-861 are covered by ConfigureAsync/ClearKeyAsync).
// Keys are stored by VAANI.Connectors.CloudApiProviderManager through the DPAPI secret store (VAANI.Security).
// This service NEVER returns, logs or audits a key: results carry only a boolean "ApiKeyConfigured".
// Fixes vs legacy: providerId no longer silently defaults to "openrouter" (that was a silent substitution);
// every call passes NonDestructiveGuard + PermissionManager.
using VAANI.Connectors;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.App.Work;

public sealed record CloudProviderView(
    string ProviderId, string DisplayName, string Endpoint, string ModelId,
    bool ApiKeyConfigured, bool Enabled, bool Active);

public sealed class CloudProviderService
{
    private const int MaxKeyLength = 1024;
    private readonly CloudApiProviderManager _manager;
    private readonly WorkGate _gate;

    public CloudProviderService(CloudApiProviderManager manager, PermissionManager permissions, NonDestructiveGuard guard, AuditLogService? audit = null)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _gate = new WorkGate(permissions, guard, audit);
    }

    public async Task<WorkResult<IReadOnlyList<CloudProviderView>>> ListAsync(ConnectorCallContext ctx, CancellationToken ct = default)
    {
        var refusal = await _gate.CheckAsync(ctx, "cloud.list", "cloud.list providers", PermissionTier.Level1Read, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);
        return new(WorkResultCode.Ok, "Listed cloud providers.", await ViewsAsync(ct).ConfigureAwait(false));
    }

    public async Task<WorkResult<CloudProviderView>> ConfigureAsync(
        ConnectorCallContext ctx, string providerId, string? apiKey, string? modelId, bool setAsActive, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(providerId))
            return new(WorkResultCode.InvalidInput, "providerId is required.");
        if (apiKey is not null && (apiKey.Length > MaxKeyLength || apiKey.Any(char.IsControl)))
            return new(WorkResultCode.InvalidInput, "API key has an invalid shape (not echoed).");

        // Description deliberately excludes the key.
        var refusal = await _gate.CheckAsync(ctx, "cloud.configure", $"cloud.configure provider '{providerId.Trim()}'", PermissionTier.Level2Assist, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);

        var dto = await _manager.ConfigureProviderAsync(providerId, apiKey, modelId, enabled: true, setAsActive, ct).ConfigureAwait(false);
        if (dto is null) return new(WorkResultCode.UnknownProvider, $"Unknown cloud provider '{providerId.Trim()}'.");
        return new(WorkResultCode.Ok, $"Saved {dto.DisplayName} configuration (key stored in the secret store).", ToView(dto));
    }

    public async Task<WorkResult<CloudProviderView>> ClearKeyAsync(ConnectorCallContext ctx, string providerId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(providerId)) return new(WorkResultCode.InvalidInput, "providerId is required.");
        var refusal = await _gate.CheckAsync(ctx, "cloud.clearKey", $"cloud.clearKey provider '{providerId.Trim()}'", PermissionTier.Level2Assist, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);
        var before = (await ViewsAsync(ct).ConfigureAwait(false)).ToList();
        var id = providerId.Trim().ToLowerInvariant();
        var match = before.FirstOrDefault(v => v.ProviderId == id) ?? before.FirstOrDefault(v => string.Equals(v.ProviderId, Normalize(id), StringComparison.Ordinal));
        if (match is null) return new(WorkResultCode.UnknownProvider, $"Unknown cloud provider '{providerId.Trim()}'.");
        await _manager.ClearProviderKeyAsync(match.ProviderId, ct).ConfigureAwait(false);
        var after = (await ViewsAsync(ct).ConfigureAwait(false)).First(v => v.ProviderId == match.ProviderId);
        return new(WorkResultCode.Ok, $"Cleared the stored key for {after.DisplayName}.", after);
    }

    private static string Normalize(string id) => id switch
    {
        "anthropic" => "claude", "google" => "gemini", "gpt" or "chatgpt" => "openai", _ => id
    };

    private async Task<IReadOnlyList<CloudProviderView>> ViewsAsync(CancellationToken ct)
        => (await _manager.ListConfigsAsync(ct).ConfigureAwait(false)).Select(ToView).ToList();

    private static CloudProviderView ToView(CloudProviderConfigDto d)
        => new(d.ProviderId, d.DisplayName, d.Endpoint, d.ModelId, d.HasApiKey, d.IsEnabled, d.IsActivePreferred);
}
