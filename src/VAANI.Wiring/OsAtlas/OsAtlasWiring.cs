// Composition of the OS atlas inside Vaani (docs/OS_ATLAS.md): the shipped base (embedded, hashed), the learned overlay in
// <data>\osatlas\learned, the hardened executor (secret redaction through VAANI.Security.SecretRedactor), the read-only help probe for discovery,
// the audit adapter (learning rows go into the hash-chained audit log), the learning switch osatlas.learn.enabled and the "osatlas" health probe.
using System.Text.Json.Nodes;
using VAANI.Core.Models;
using VAANI.Diagnostics;
using VAANI.OsAtlas;

namespace VAANI.Wiring.Atlas;

/// <summary>Read-only probe of one command on Windows: Get-Command (exists?) then Get-Help (text = data only), through the hardened builder:
/// the name travels in an environment variable, never in the script text.</summary>
public sealed class WindowsHelpProbe : IHelpProbe
{
    private static readonly AtlasAction ProbeAction = new("atlas.probe.help", "shell", "probe", "probe", new AtlasIntents(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()),
        new[] { new AtlasArg("name", "string", true, @"^[A-Za-z][A-Za-z0-9._-]{0,63}$", null, null, Array.Empty<string>(), false, "a command name", false) },
        null, new Dictionary<string, AtlasVariant>(), Array.Empty<string>(), EntryStatus.Shipped, null, "builtin");

    private static readonly AtlasVariant ProbeVariant = AtlasCatalog.CompileVariant("windows11", new VariantDto
    {
        Method = "cli", Shell = "powershell", Privilege = "user", Risk = "L1", Verified = "VERIFIED_LOCAL", TimeoutS = 45,
        Argv = new() { "Get-Command", "-Name", "{{name}}", "-ErrorAction", "Stop", "|", "Out-Null", ";", "Get-Help", "-Name", "{{name}}", "-ErrorAction", "SilentlyContinue", "|", "Out-String", "-Width", "160" },
    });

    private readonly IAtlasProcessRunner _runner;

    public WindowsHelpProbe(IAtlasProcessRunner runner) => _runner = runner;

    public static BuildResult Plan(string commandName) => CommandBuilder.Build(ProbeAction, ProbeVariant, new Dictionary<string, string> { ["name"] = commandName });

    public async Task<(bool Exists, string Help)> ProbeAsync(string os, string commandName, CancellationToken ct)
    {
        if (!AtlasVocabulary.IsWindows(os)) return (false, "");
        var plan = Plan(commandName);
        if (!plan.Ok) return (false, "");
        try
        {
            var o = await _runner.RunAsync(plan.Plan!, ct).ConfigureAwait(false);
            return (o.ExitCode == 0 && !o.TimedOut, o.StdOut);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return (false, ""); }
    }
}

/// <summary>Learning rows into the hash-chained audit log (fail closed: false when the row was not written).</summary>
public sealed class AuditLogAtlasAudit(VAANI.Security.AuditLogService audit) : IAtlasAudit
{
    public bool Record(AtlasAuditRow row)
    {
        try
        {
            var detail = $"id={row.Id}; from={row.From}; to={row.To}; reason={row.Reason}; evidence={row.Evidence}";
            return Task.Run(() => audit.RecordAsync("os-atlas", row.Event, PermissionTier.Level2Assist, row.To ?? "", detail)).Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception) { return false; }
    }
}

/// <summary>Diagnostics "osatlas": counts (shipped / learned active / quarantined / retired / degraded), the base hash and the health findings.</summary>
public sealed class OsAtlasHealthProbe(OsAtlasService atlas) : IDiagnosticProbe
{
    public string Name => "osatlas";

    public async Task<ProbeResult> RunAsync(ProbeContext context, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var cat = atlas.Catalog;
            var findings = atlas.Learned is { } store
                ? await AtlasHealth.CheckAsync(store, atlas.ShippedIds, atlas.Host, null, ct).ConfigureAwait(false)
                : Array.Empty<HealthFinding>();
            var data = new JsonObject
            {
                ["os"] = atlas.Host.Os,
                ["build"] = atlas.Host.Build,
                ["base_hash"] = atlas.Shipped.BaseHash,
                ["shipped_actions"] = atlas.Shipped.Actions.Count,
                ["playbooks"] = atlas.Shipped.Playbooks.Count,
                ["base_issues"] = atlas.Shipped.Issues.Count,
                ["learned_active"] = atlas.Learned?.CountWith("active") ?? 0,
                ["learned_quarantined"] = atlas.Learned?.CountWith("quarantined") ?? 0,
                ["learned_retired"] = atlas.Learned?.CountWith("retired") ?? 0,
                ["degraded"] = atlas.Learned?.Degraded.Count ?? 0,
                ["learning_on"] = atlas.Learned?.Policy.IsOn ?? false,
                ["findings"] = new JsonArray(findings.Select(f => (JsonNode)new JsonObject { ["id"] = f.Id, ["detail"] = f.Detail }).ToArray()),
            };
            var items = new List<HealthItem>();
            if (atlas.Shipped.Issues.Count > 0)
                items.Add(new HealthItem("osatlas", HealthStatus.Red, "health.osatlas.title", $"{atlas.Shipped.Issues.Count} problem(s) in the built-in list", "health.osatlas.fix_base"));
            else if (findings.Count > 0)
                items.Add(new HealthItem("osatlas", HealthStatus.Amber, "health.osatlas.title", $"{cat.Actions.Count} actions; {findings.Count} learned-list finding(s)", "health.osatlas.fix_learned"));
            else
                items.Add(new HealthItem("osatlas", HealthStatus.Green, "health.osatlas.title", $"{cat.Actions.Count} actions, {cat.Playbooks.Count} guides for {atlas.Host.Os}"));
            return new ProbeResult("osatlas.json", data, items, sw.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ProbeResult("osatlas.json", new JsonObject(), new[] { new HealthItem("osatlas", HealthStatus.Amber, "health.osatlas.title", "check failed: " + ex.GetType().Name, "health.osatlas.fix_learned") },
                sw.ElapsedMilliseconds, ex.GetType().Name);
        }
    }
}

public static class OsAtlasWiring
{
    /// <summary>The atlas service for this process. <paramref name="dataRoot"/> = Vaani's data folder (the learned overlay lives in osatlas\learned).
    /// <paramref name="learnSetting"/> reads osatlas.learn.enabled (null = on for read-only probes). Never throws: a broken overlay = the shipped base.</summary>
    public static OsAtlasService Create(string? dataRoot, IAtlasAudit? audit, Func<string?>? learnSetting, TimeProvider? time = null)
    {
        var runner = new SystemProcessRunner();
        // OA decision B (owner 2026-12-14): admin commands are started through the Windows consent prompt (UAC) after the person's yes in Vaani
        var executor = new AtlasExecutor(runner, VAANI.Security.SecretRedactor.Redact, new ElevatedProcessRunner());
        LearnedStore? store = null;
        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            var policy = new LearningPolicy(() => ParseOn(learnSetting?.Invoke()));
            store = new LearnedStore(Path.Combine(dataRoot, "osatlas", "learned"), audit, time, policy, VAANI.Security.SecretRedactor.Redact);
        }
        var host = OsDetector.Current();
        return new OsAtlasService(AtlasCatalog.Shipped, host, executor, store, new WindowsHelpProbe(runner), time);
    }

    /// <summary>"on" / "true" / "1" = on, "off" / "false" / "0" = off, anything else = null (default on).</summary>
    public static bool? ParseOn(string? v) => (v ?? "").Trim().ToLowerInvariant() switch
    {
        "on" or "true" or "1" or "yes" => true,
        "off" or "false" or "0" or "no" => false,
        _ => null,
    };

    /// <summary>The planner shortlist for a sentence (empty = no atlas line in the situation). Never throws.</summary>
    public static string? Shortlist(OsAtlasService atlas, string text)
    {
        try { var s = atlas.Shortlist(text); return s.Length == 0 ? null : s; }
        catch (Exception) { return null; }
    }

    /// <summary>The offline rung: a sure read-only atlas match becomes an os_do act (null = none).</summary>
    public static VAANI.Brain.Conversation.ActionRequest? Reflex(OsAtlasService atlas, string text)
    {
        try
        {
            return atlas.Reflex(text) is { } hit
                ? new VAANI.Brain.Conversation.ActionRequest("os_do", hit.Id, new Dictionary<string, string>())
                : null;
        }
        catch (Exception) { return null; }
    }
}
