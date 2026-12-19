// settings.json: every settings key. A secret-like key (token, jwt, cookie, secret, password, key ...) and every DPAPI secret name show only
// <set> or <empty>; the value of a secret is never read into the output. audit.json: only the result of the hash-chain verification.
using System.Text.Json.Nodes;
using VAANI.Diagnostics;
using VAANI.Diagnostics.Probes;

namespace VAANI.Wiring.Diagnostics;

public sealed class SettingsProbe : ProbeBase
{
    public override string Name => "settings";
    public const int MaxValueChars = 240;

    private readonly Func<CancellationToken, Task<IReadOnlyDictionary<string, string>?>> _load;
    private readonly Func<IEnumerable<string>> _secretNames;
    private readonly Func<string, bool> _secretIsSet;

    /// <param name="load">Reads all settings (null = the store could not be read).</param>
    /// <param name="secretNames">Names of the DPAPI secrets (openai_key, claude_key ...).</param>
    /// <param name="secretIsSet">True when a secret of that name is stored (the value is never read here).</param>
    public SettingsProbe(Func<CancellationToken, Task<IReadOnlyDictionary<string, string>?>> load, Func<IEnumerable<string>>? secretNames = null, Func<string, bool>? secretIsSet = null)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _secretNames = secretNames ?? (() => VAANI.Wiring.Secrets.SecretNames.All);
        _secretIsSet = secretIsSet ?? (_ => false);
    }

    protected override async Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var root = new JsonObject();
        var all = await _load(ct).ConfigureAwait(false);
        if (all is null)
        {
            root["settings_error"] = "the settings store could not be read";
        }
        else
        {
            var values = new JsonObject();
            foreach (var kv in all.OrderBy(k => k.Key, StringComparer.Ordinal)) values[kv.Key] = Present(kv.Key, kv.Value);
            root["count"] = all.Count; root["settings"] = values;
        }
        var secrets = new JsonObject();
        foreach (var n in _secretNames())
        {
            try { secrets[n] = _secretIsSet(n) ? "<set>" : "<empty>"; } catch (Exception) { secrets[n] = "<unknown>"; }
        }
        root["dpapi_secrets"] = secrets;
        return new ProbeOutcome(root, Array.Empty<HealthItem>(), all is null ? "the settings store could not be read" : null);
    }

    /// <summary>Pure rule (tested): the shown value of one setting.</summary>
    public static string Present(string key, string? value)
    {
        if (LogRedaction.IsSecretName(key)) return LogRedaction.MaskSecret(value);
        var v = value ?? "";
        v = v.Length > MaxValueChars ? v[..MaxValueChars] + "...(+" + (v.Length - MaxValueChars) + " chars)" : v;
        return LogRedaction.Apply(v);
    }
}

public sealed record AuditChainResult(bool Intact, int Rows, long? FirstBrokenRowId = null);

public sealed class AuditProbe : ProbeBase
{
    public override string Name => "audit";
    private readonly Func<CancellationToken, Task<AuditChainResult>> _verify;
    public AuditProbe(Func<CancellationToken, Task<AuditChainResult>> verify) => _verify = verify ?? throw new ArgumentNullException(nameof(verify));

    protected override async Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var r = await _verify(ct).ConfigureAwait(false);
        var root = new JsonObject { ["chain_intact"] = r.Intact, ["rows_checked"] = r.Rows, ["first_broken_row_id"] = r.FirstBrokenRowId };
        var health = new[]
        {
            r.Intact ? new HealthItem("audit", HealthStatus.Green, "health.audit.title", $"audit chain intact ({r.Rows} rows)")
                     : new HealthItem("audit", HealthStatus.Red, "health.audit.title", "audit chain is BROKEN" + (r.FirstBrokenRowId is { } id ? " at row " + id : ""), "health.audit.fix"),
        };
        return new ProbeOutcome(root, health);
    }
}

/// <summary>A probe that was not run because its source is not available in this process (the CLI export has no running runtime).
/// It writes an honest "skipped" entry instead of faking data.</summary>
public sealed class SkippedProbe : ProbeBase
{
    private readonly string _name; private readonly string _why;
    public SkippedProbe(string name, string why) { _name = name; _why = why; }
    public override string Name => _name;
    protected override Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct) =>
        Task.FromResult(new ProbeOutcome(new JsonObject { ["skipped"] = true, ["reason"] = _why }, Array.Empty<HealthItem>()));
}
