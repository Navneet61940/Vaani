// SK 2026-12-14 (owner: "Vaani uses the uploaded skills / plugins when a request needs them"). The runtime side of VAANI.Skills:
//   - UseSkillHandler: the catalogue action use_skill (Level 1, read only): loads the chosen skill's guidance for this turn; it runs NOTHING of the pack
//   - SkillUseScope: hands the loaded guidance from the handler back to VaaniRuntime, which plans the SAME sentence once more with the guidance as
//     lower-authority data (and holds every act of that pass for the person's yes)
//   - SkillsWiring.Create: the library in <profile>\skills with its audit rows in the hash-chained audit log
//   - SkillsHealthProbe: the "skills" line of the health check (a pack that turned itself off, an unreadable list)
using System.Text.Json.Nodes;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Core.Skills;
using VAANI.Diagnostics;
using VAANI.Diagnostics.Probes;
using VAANI.Wiring.Actions;

namespace VAANI.Wiring.Skills;

/// <summary>Per-turn holder: the runtime opens it around the executor call, <see cref="UseSkillHandler"/> fills it. Flows down the async call only.</summary>
public static class SkillUseScope
{
    public sealed class Holder { public SkillGuidance? Loaded { get; set; } }

    private static readonly AsyncLocal<Holder?> Current = new();

    public static Holder? Active => Current.Value;

    public static IDisposable Begin(out Holder holder)
    {
        var h = new Holder();
        var prev = Current.Value;
        Current.Value = h;
        holder = h;
        return new Restore(prev);
    }

    private sealed class Restore(Holder? prev) : IDisposable
    {
        public void Dispose() => Current.Value = prev;
    }
}

public sealed class UseSkillHandler(ISkillSelectorPort? skills) : ILocalizedActionHandler
{
    /// <summary>Characters of a skill's text the planner gets (the work agents get <see cref="WorkGuidanceChars"/>).</summary>
    public const int PlannerGuidanceChars = 3500, WorkGuidanceChars = 6000;

    public string Name => "use_skill";
    public PermissionTier Tier => VAANI.Brain.Actions.ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public string Actor => "skills";

    public string Describe(ActionRequest request) => $"load the method of the imported skill \"{Clip(request.Target)}\" (read only; nothing of the pack is run)";

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, LanguageCode.English, ct);

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (skills is null)
            return Task.FromResult(new ActionHandlerResult(false, "the skill library is not connected", L(language,
                "My skill library is not connected, so I cannot use that skill.", "मेरी स्किल लाइब्रेरी जुड़ी नहीं है, इसलिए मैं वह स्किल इस्तेमाल नहीं कर सकती।",
                "Meri skill library judi nahi hai, isliye main woh skill use nahi kar sakti.")));
        SkillGuidance? g;
        try { g = skills.LoadGuidance(request.Target?.Trim() ?? "", PlannerGuidanceChars); }
        catch (Exception) { g = null; }
        if (g is null)
            return Task.FromResult(new ActionHandlerResult(false, "no enabled skill with that id", L(language,
                $"I have no skill \"{Clip(request.Target)}\" that is switched on, so I did not use one.",
                $"मेरे पास \"{Clip(request.Target)}\" नाम की कोई चालू स्किल नहीं है, इसलिए मैंने कोई स्किल इस्तेमाल नहीं की।",
                $"Mere paas \"{Clip(request.Target)}\" naam ki koi chalu skill nahi hai, isliye maine koi skill use nahi ki.")));
        if (SkillUseScope.Active is { } h) h.Loaded = g;
        VaaniLog.Info("skills.use", new { skill = g.SkillId, pack = g.PackId, chars = g.Text.Length, clipped = g.Clipped, scripts = g.Scripts.Count });
        return Task.FromResult(new ActionHandlerResult(true, "skill loaded: " + g.SkillId, L(language,
            $"I'll follow the {g.Name} skill for this.", $"इसके लिए मैं {g.Name} स्किल का तरीका अपनाऊँगी।", $"Iske liye main {g.Name} skill ka tareeka apnaungi.")));
    }

    private static string Clip(string? s) => string.IsNullOrEmpty(s) ? "?" : s.Length <= 60 ? s : s[..60];

    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.English => en, LanguageCode.Hindi => hi, _ => hg };
}

public static class SkillsWiring
{
    /// <summary>The library in &lt;profileRoot&gt;\skills; its import / enable / trust / remove / use rows go to the hash-chained audit log.</summary>
    public static VAANI.Skills.SkillLibrary Create(string profileRoot, VAANI.Security.AuditLogService? audit, Func<LanguageCode> language, TimeProvider? time = null)
    {
        return new VAANI.Skills.SkillLibrary(new VAANI.Skills.SkillLibraryOptions
        {
            Root = Path.Combine(profileRoot, "skills"),
            Language = language,
            Time = time ?? TimeProvider.System,
            Audit = audit is null ? null : e =>
            {
                var tier = e.Action is "skills.use" ? PermissionTier.Level1Read : PermissionTier.Level2Assist;
                _ = Task.Run(async () =>
                {
                    try { await audit.RecordAsync("skills", e.Action, tier, e.Outcome, "subject=" + e.Subject + (e.Detail.Length > 0 ? "; " + e.Detail : "")).ConfigureAwait(false); }
                    catch (Exception) { VaaniLog.Warn("skills.audit_failed", new { action = e.Action }); }
                });
            },
        });
    }
}

/// <summary>Health check: how many packs / skills are on, the size against the cap, and any pack that turned itself off (Amber).</summary>
public sealed class SkillsHealthProbe(ISkillLibraryPort library, ISkillLibraryDetails details) : ProbeBase
{
    public override string Name => "skills";

    protected override Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var packs = library.Packs();
        var (used, cap) = details.Usage();
        var problems = details.Problems();
        var root = new JsonObject
        {
            ["packs"] = packs.Count,
            ["packs_on"] = packs.Count(p => p.Enabled),
            ["skills"] = packs.Sum(p => p.Skills + p.Commands + p.Agents),
            ["blocked"] = packs.Count(p => p.Trust == SkillTrust.Blocked),
            ["used_mb"] = used / (1024 * 1024),
            ["cap_mb"] = cap / (1024 * 1024),
            ["problems"] = new JsonArray(problems.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
        };
        var ok = problems.Count == 0 && used <= cap;
        var item = new HealthItem("skills", ok ? HealthStatus.Green : HealthStatus.Amber, "health.skills.title",
            ok ? $"{packs.Count(p => p.Enabled)} of {packs.Count} packs on, {used / (1024 * 1024)} MB of {cap / (1024 * 1024)} MB"
               : string.Join("; ", problems.Take(3)), ok ? null : "health.skills.fix");
        return Task.FromResult(new ProbeOutcome(root, new[] { item }, null));
    }
}
