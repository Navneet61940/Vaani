// Glue between the runtime and VAANI.Diagnostics: the gateway attempt log sink and the registration of the probes that need app services.
using VAANI.Brain.Gateway;
using VAANI.Diagnostics;
using VAANI.Wiring.Assembly;

namespace VAANI.Wiring.Diagnostics;

/// <summary>Logs every gateway attempt as <c>gateway.attempt</c>: provider, kind, called, success, error code, latency, token counts. Never text.</summary>
public sealed class GatewayAttemptLogSink : IGatewayAttemptSink
{
    private readonly object _gate = new();
    private readonly HashSet<string> _skipsLogged = new(StringComparer.Ordinal);

    public void Record(GatewayAttempt a)
    {
        try
        {
            if (!a.Called && a.ErrorCode == GatewayErrorCode.MissingKey)
            {
                // a provider without its key is skipped without a call: said ONCE per turn (gateway.skip), not once per model call
                var turn = VaaniLog.CurrentTurn?.TurnId;
                if (!string.IsNullOrEmpty(turn))
                {
                    lock (_gate)
                    {
                        if (_skipsLogged.Count > 256) _skipsLogged.Clear();
                        if (!_skipsLogged.Add(turn + "|" + a.ProviderId)) return;
                    }
                }
                VaaniLog.Info("gateway.skip", new { request_id = a.RequestId, provider = a.ProviderId, kind = a.Kind?.ToString(), reason = "missing_key", category = a.Category.ToString() });
                return;
            }
            VaaniLog.Info("gateway.attempt", new
            {
                request_id = a.RequestId, index = a.Index, provider = a.ProviderId, kind = a.Kind?.ToString(), model = a.Model, external = a.IsExternal,
                called = a.Called, success = a.Success, error = a.ErrorCode?.ToString(), latency_ms = a.LatencyMs,
                tokens_in = a.TokensIn, tokens_out = a.TokensOut, estimated = a.UsageEstimated, category = a.Category.ToString(),
            });
        }
        catch (Exception) { /* logging never throws */ }
    }
}

public static class DiagnosticsWiring
{
    /// <summary>Adds audio, speech, voices, settings and audit probes backed by the running runtime. Existing probes of the same name are replaced.</summary>
    public static void RegisterRuntimeProbes(DiagnosticsRegistry registry, VaaniRuntimeParts parts)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(parts);
        var graph = parts.Graph;
        var snapshot = new VAANI.Wiring.Voice.SettingsSnapshot(async token =>
        {
            var all = await graph.Settings.GetAllAsync(token).ConfigureAwait(false);
            return all.Ok ? all.Value : null;
        });
        string? Setting(string key) => snapshot.Get(key);
        _ = snapshot.RefreshAsync();

        registry.Add(new AudioProbe(deviceIndex: () => int.TryParse(Setting(VaaniRuntimeFactory.InputDeviceSettingKey), out var i) && i >= 0 ? i : -1,
            levelSkipReason: () => parts.Runtime.VoiceStatus is { } vs && vs is VAANI.Wiring.Assembly.VoiceLoopChannel ch && ch.IsMicrophoneInUse ? "Vaani is listening on the microphone right now" : null));
        registry.Add(new SpeechProbe(Setting));
        registry.Add(new VoiceMicHealthProbe(Setting, () => (parts.Runtime as VaaniRuntime)?.SttEngines?.VoiceMic));
        registry.Add(new VoicesProbe());
        registry.Add(new SettingsProbe(async t => { var all = await graph.Settings.GetAllAsync(t).ConfigureAwait(false); return all.Ok ? all.Value : null; },
            () => VAANI.Wiring.Secrets.SecretNames.All, n => parts.Secrets.Has(n)));
        registry.Add(new AuditProbe(async t =>
        {
            var snap = await graph.Audit.GetSnapshotAsync(1, t).ConfigureAwait(false);
            return new AuditChainResult(snap.ChainIntact, snap.TotalEntries);
        }));
    }

    /// <summary>Probes for a process WITHOUT a running runtime (the CLI export): the settings are read read-only from the database when it exists,
    /// the audit chain is verified read-only, and the runtime-only parts say honestly that they were skipped.</summary>
    public static void RegisterOfflineProbes(DiagnosticsRegistry registry, string databasePath)
    {
        ArgumentNullException.ThrowIfNull(registry);
        async Task<IReadOnlyDictionary<string, string>?> Load(CancellationToken ct)
        {
            if (!File.Exists(databasePath)) return new Dictionary<string, string>();   // first run: no settings yet
            var repo = new VAANI.Storage.SettingsRepository(new VAANI.Storage.VaaniDatabase(databasePath));
            return await repo.GetAllAsync(ct).ConfigureAwait(false);
        }
        var cache = new Dictionary<string, string>();
        try { foreach (var kv in Task.Run(() => Load(CancellationToken.None)).GetAwaiter().GetResult() ?? cache) cache[kv.Key] = kv.Value; } catch (Exception) { /* the probe reports it */ }
        string? Setting(string key) => cache.TryGetValue(key, out var v) ? v : null;

        registry.Add(new AudioProbe(deviceIndex: () => int.TryParse(Setting(VaaniRuntimeFactory.InputDeviceSettingKey), out var i) && i >= 0 ? i : -1));
        registry.Add(new SpeechProbe(Setting));
        registry.Add(new VoiceMicHealthProbe(Setting));
        registry.Add(new VoicesProbe());
        registry.Add(new SettingsProbe(Load));
        registry.Add(new AuditProbe(async t =>
        {
            if (!File.Exists(databasePath)) return new AuditChainResult(true, 0);
            var db = new VAANI.Storage.VaaniDatabase(databasePath);
            var snap = await new VAANI.Security.AuditLogService(db.ConnectionString).GetSnapshotAsync(1, t).ConfigureAwait(false);
            return new AuditChainResult(snap.ChainIntact, snap.TotalEntries);
        }));
    }

    private sealed class NoSecrets : ISecretProvider
    {
        public static readonly NoSecrets Instance = new();
        public bool TryGetSecret(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SecretValue? value) { value = null; return false; }
    }
}
