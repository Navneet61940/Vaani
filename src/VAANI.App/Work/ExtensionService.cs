// Port of legacy extensions.list / toggle / delete / match.
// Legacy source (read-only): the earlier prototype's IpcDispatcher.cs lines 861-979
// (extensions.list 861-868, importZips 870-920 [import is NOT part of this task], toggle 922-936,
//  delete 938-953, match 955-979). Backed by VAANI.Agents.PluginAndSkillRegistryService.
// Fixes vs legacy (real bugs found):
//  * delete passed any id to the registry, which then Directory.Delete()d whatever InstallPath the DB row held,
//    recursively - a poisoned row or id could delete outside the extensions root. Now: the id must be a plain token
//    and the install path must resolve strictly inside the extensions root, else PathTraversal (nothing is touched).
//  * the registry swallows directory-delete failures; we re-check and report Failed instead of claiming success.
// Match: the registry's SelectBestForPromptAsync is lexical token scoring (not language understanding). Here the
// primary path is a model call (IRuntimeProvider) returning a closed, validated selection; the lexical scorer is kept
// ONLY as a clearly labelled degraded fallback (By = "rules", Degraded = true) used when no model is available or its
// answer is invalid. It only suggests extensions; it never acts.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VAANI.Agents;
using VAANI.AI;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.App.Work;

public sealed record ExtensionView(string Id, string Kind, string Name, string Version, string Description, bool Enabled, int FileCount);

public sealed record ExtensionMatchView(ExtensionView Extension, double Score, string Reason);

/// <summary>By = "llm" (model understood the request) or "rules" (degraded lexical fallback; Degraded = true).</summary>
public sealed record ExtensionMatchSet(string By, bool Degraded, IReadOnlyList<ExtensionMatchView> Matches);

public sealed partial class ExtensionService
{
    private const double MinLlmConfidence = 0.5;
    private readonly PluginAndSkillRegistryService _registry;
    private readonly string _root;
    private readonly WorkGate _gate;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_\-]{0,127}$")]
    private static partial Regex IdRegex();

    public ExtensionService(PluginAndSkillRegistryService registry, string extensionsRoot, PermissionManager permissions, NonDestructiveGuard guard, AuditLogService? audit = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        if (string.IsNullOrWhiteSpace(extensionsRoot)) throw new ArgumentException("extensionsRoot is required.", nameof(extensionsRoot));
        _root = Path.GetFullPath(extensionsRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _gate = new WorkGate(permissions, guard, audit);
    }

    public async Task<WorkResult<IReadOnlyList<ExtensionView>>> ListAsync(ConnectorCallContext ctx, string? kind = null, CancellationToken ct = default)
    {
        if (!KindOk(kind)) return new(WorkResultCode.InvalidInput, "kind must be 'plugin' or 'skill'.");
        var refusal = await _gate.CheckAsync(ctx, "extensions.list", "extensions.list", PermissionTier.Level1Read, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);
        var items = (await _registry.ListAsync(kind, ct).ConfigureAwait(false)).Select(ToView).ToList();
        return new(WorkResultCode.Ok, $"{items.Count} extension(s).", items);
    }

    public async Task<WorkResult<ExtensionView>> ToggleAsync(ConnectorCallContext ctx, string id, bool enabled, CancellationToken ct = default)
    {
        if (!IdRegex().IsMatch(id ?? "")) return new(WorkResultCode.PathTraversal, "Extension id is not a plain token; refused.");
        var refusal = await _gate.CheckAsync(ctx, "extensions.toggle", $"extensions.toggle {id} enabled={enabled}", PermissionTier.Level2Assist, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);
        if (await FindAsync(id!, ct).ConfigureAwait(false) is null) return new(WorkResultCode.NotFound, $"No extension '{id}'.");
        await _registry.SetEnabledAsync(id!, enabled, ct).ConfigureAwait(false);
        var after = ToView((await FindAsync(id!, ct).ConfigureAwait(false))!);
        return new(WorkResultCode.Ok, enabled ? "Extension enabled." : "Extension disabled.", after);
    }

    public async Task<WorkResult<string>> DeleteAsync(ConnectorCallContext ctx, string id, CancellationToken ct = default)
    {
        // Path-traversal screen first: nothing below touches the file system for a bad id.
        if (!IdRegex().IsMatch(id ?? ""))
            return new(WorkResultCode.PathTraversal, "Extension id is not a plain token; refused.");

        var refusal = await _gate.CheckAsync(ctx, "extensions.delete", $"extensions.delete {id}", PermissionTier.Level3Execute, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);

        var rec = await FindAsync(id!, ct).ConfigureAwait(false);
        if (rec is null) return new(WorkResultCode.NotFound, $"No extension '{id}'.");

        if (!IsInsideRoot(rec.InstallPath))
        {
            await _gate.AuditAsync(ctx, "extensions.delete", PermissionTier.Level3Execute, "Blocked",
                $"Install path of '{id}' resolves outside the extensions root; nothing deleted.", ct).ConfigureAwait(false);
            return new(WorkResultCode.PathTraversal, "Install path resolves outside the extensions root; refused, nothing deleted.");
        }

        await _registry.DeleteAsync(id!, ct).ConfigureAwait(false);
        if (Directory.Exists(rec.InstallPath))
            return new(WorkResultCode.Failed, "Registry row removed but the extension folder could not be deleted.");
        return new(WorkResultCode.Ok, $"Removed {rec.Kind} '{rec.Name}'.", rec.Id);
    }

    public async Task<WorkResult<ExtensionMatchSet>> MatchAsync(ConnectorCallContext ctx, string prompt, IRuntimeProvider? llm, int max = 5, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return new(WorkResultCode.InvalidInput, "prompt is required.");
        // The prompt itself is screened too (it is part of the action description), in addition to ctx.UserRequestText.
        var refusal = await _gate.CheckAsync(ctx, "extensions.match", "extensions.match: " + Trim(prompt, 400), PermissionTier.Level1Read, ct).ConfigureAwait(false);
        if (refusal is { } r) return new(r.Code, r.Detail);

        max = Math.Clamp(max, 1, 20);
        var enabled = (await _registry.ListAsync(null, ct).ConfigureAwait(false)).Where(x => x.IsEnabled).ToList();
        if (enabled.Count == 0) return new(WorkResultCode.Ok, "No enabled extensions installed.", new ExtensionMatchSet(llm is null ? "rules" : "llm", llm is null, []));

        if (llm is not null)
        {
            var viaLlm = await TryLlmAsync(llm, prompt, enabled, max, ct).ConfigureAwait(false);
            if (viaLlm is not null)
                return new(WorkResultCode.Ok, $"{viaLlm.Count} extension(s) selected by the model.", new ExtensionMatchSet("llm", false, viaLlm));
        }

        // DEGRADED FALLBACK (By = "rules"): lexical scoring from the imported registry. Suggestion only.
        var rules = await _registry.SelectBestForPromptAsync(prompt, max, ct).ConfigureAwait(false);
        var views = rules.Select(m => new ExtensionMatchView(ToView(m.Extension), m.MatchScore, m.MatchedReason)).ToList();
        var why = llm is null ? "no model available" : "model answer invalid or unavailable";
        return new(WorkResultCode.Ok, $"Degraded rules fallback used ({why}); {views.Count} suggestion(s).", new ExtensionMatchSet("rules", true, views));
    }

    private static async Task<List<ExtensionMatchView>?> TryLlmAsync(IRuntimeProvider llm, string userPrompt, List<InstalledExtensionRecord> enabled, int max, CancellationToken ct)
    {
        var sys = new StringBuilder();
        sys.AppendLine("You choose which installed plugins/skills (if any) genuinely help with the user's request. The request may be English, Hindi (Devanagari) or Hinglish; judge meaning, not words.");
        sys.AppendLine("Reply with ONLY this JSON: {\"selected\":[{\"id\":\"<id from the list>\",\"confidence\":0.0-1.0}]}. Use an empty list when nothing fits, or when the user is only asking a question about a plugin or reporting what someone else said.");
        sys.AppendLine("Installed:");
        foreach (var e in enabled) sys.AppendLine($"- id={e.Id} | {e.Kind} | {e.Name} | {Trim(e.Description, 160)}");

        ChatCompletionResponse resp;
        try
        {
            resp = await llm.GenerateAsync(new ChatCompletionRequest(userPrompt, sys.ToString(), "auto", ModelRole.Reasoning, null, 400, 0.0), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
        if (!resp.Succeeded || string.IsNullOrWhiteSpace(resp.Content)) return null;

        try
        {
            var text = resp.Content.Trim();
            var s = text.IndexOf('{'); var e2 = text.LastIndexOf('}');
            if (s < 0 || e2 <= s) return null;
            using var doc = JsonDocument.Parse(text[s..(e2 + 1)]);
            if (!doc.RootElement.TryGetProperty("selected", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            var byId = enabled.ToDictionary(x => x.Id, StringComparer.Ordinal);
            var picked = new List<ExtensionMatchView>();
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return null;
                if (!item.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String) return null;
                if (!item.TryGetProperty("confidence", out var cEl) || !cEl.TryGetDouble(out var conf)) return null;
                if (conf < 0 || conf > 1) return null;
                // closed set: ids the model invented are dropped, never trusted
                if (conf >= MinLlmConfidence && byId.TryGetValue(idEl.GetString() ?? "", out var rec) && picked.All(p => p.Extension.Id != rec.Id))
                    picked.Add(new ExtensionMatchView(ToView(rec), conf, "Selected by the language model."));
            }
            return picked.OrderByDescending(p => p.Score).Take(max).ToList();
        }
        catch (JsonException) { return null; }
    }

    private async Task<InstalledExtensionRecord?> FindAsync(string id, CancellationToken ct)
        => (await _registry.ListAsync(null, ct).ConfigureAwait(false)).FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));

    private bool IsInsideRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full;
        try { full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return false; }
        return full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool KindOk(string? kind) => string.IsNullOrWhiteSpace(kind)
        || kind.Equals("plugin", StringComparison.OrdinalIgnoreCase) || kind.Equals("skill", StringComparison.OrdinalIgnoreCase);

    private static string Trim(string? s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s[..n]);

    private static ExtensionView ToView(InstalledExtensionRecord r)
        => new(r.Id, r.Kind, r.Name, r.Version, r.Description, r.IsEnabled, r.FileCount);
}
