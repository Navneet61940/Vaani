// OS ATLAS actions of the catalogue (docs/OS_ATLAS.md, owner 2026-12-14: "a list of all OS actions instead of taking OS actions from the model").
//   os_find          Level1Read   "how do I ..." for ANY OS: the best atlas entry explained in plain words (command / link / GUI steps, admin need,
//                                 risk, undo, check). Never runs anything except the read-only discovery probe for a command the atlas lacks.
//   os_do            Level1Read base, RISES PER REQUEST from the atlas (never from the model's words): L1 = Level1Read (runs at once),
//                                 L2 = Level2Assist (runs at once, says what it did), L3 = Level3Execute + asks EVERY time with the exact command
//                                 in plain words. Other OS / GUI-only / admin / not_available = EXPLAIN only, nothing runs. The description the
//                                 PermissionManager + NonDestructiveGuard inspect contains the exact command, so the guard keeps its veto
//                                 (it refuses shutdown, recursive delete, registry, Defender changes even after a yes).
//   os_troubleshoot  Level1Read; the FIRST run of a session asks once ("I will run read-only checks"); then the playbook's read-only diagnose
//                                 steps run, and the fixes come back as numbered proposals (each one is a later os_do with its own tier + yes).
// The planner never sees the atlas: VaaniRuntimeFactory puts a <= 600-character shortlist for the sentence into the situation ("os_atlas").
using System.Text;
using System.Text.RegularExpressions;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.OsAtlas;

namespace VAANI.Wiring.Actions;

/// <summary>Shared wording of the atlas handlers (English / Hindi / Hinglish, female first person).</summary>
internal static class AtlasText
{
    public const int OutputMax = 1500;

    public static string L(LanguageCode l, string en, string hi, string hg) => l switch
    {
        LanguageCode.English => en,
        LanguageCode.Hindi => hi,
        _ => hg,
    };

    public static PermissionTier TierOf(AtlasRisk r) => r switch
    {
        AtlasRisk.L1 => PermissionTier.Level1Read,
        AtlasRisk.L2 => PermissionTier.Level2Assist,
        _ => PermissionTier.Level3Execute,
    };

    public static string Confirm(AtlasConfirm? c, LanguageCode l, string display) => L(l,
        $"I would run: {display}. {c?.En ?? "Shall I do it?"}",
        $"मैं यह चलाऊँगी: {display}। {c?.Hi ?? "क्या कर दूँ?"}",
        $"Main yeh chalaungi: {display}. {c?.Hinglish ?? "Kar doon?"}");

    /// <summary>OA decision B: the question before an administrator command. Windows draws its own permission window; the person clicks Yes there
    /// (Vaani never answers it). When Vaani already runs as administrator she says Windows may not ask again, and still runs only after this yes.</summary>
    public static string ConfirmElevated(AtlasConfirm? c, LanguageCode l, string display, bool alreadyElevated) => L(l,
        $"I would run this as administrator: {display}. Windows will show a permission window, please click Yes there.{(alreadyElevated ? " (I already run as administrator, so Windows may not ask again.)" : "")} {c?.En ?? "Shall I start it?"}",
        $"मैं इसे एडमिन के रूप में चलाऊँगी: {display}। Windows एक अनुमति की विंडो दिखाएगा, वहाँ Yes दबाइए।{(alreadyElevated ? " (मैं पहले से एडमिन के रूप में चल रही हूँ, इसलिए Windows शायद दोबारा न पूछे।)" : "")} {c?.Hi ?? "शुरू कर दूँ?"}",
        $"Main ise administrator ke roop mein chalaungi: {display}. Windows ek permission window dikhayega, wahan Yes dabaiye.{(alreadyElevated ? " (Main pehle se administrator ke roop mein chal rahi hoon, isliye Windows shayad dobara na pooche.)" : "")} {c?.Hinglish ?? "Shuru kar doon?"}");

    public static string Clip(string s, int max) => s.Length <= max ? s : s[..max] + " ...";

    public static IReadOnlyDictionary<string, string> Args(ActionRequest r) => r.Args ?? new Dictionary<string, string>();
}

/// <summary>os_do: run ONE atlas action on this computer (see the file header for the tiers).</summary>
public sealed class OsDoHandler : ILocalizedActionHandler, IRequestRiskHandler
{
    private readonly OsAtlasService? _atlas;

    public OsDoHandler(OsAtlasService? atlas) => _atlas = atlas;

    /// <summary>Finds Vaani's own catalogue handler by action name (set once the runtime's handler list is known); null = atlas entries that point at a Vaani action are only explained.</summary>
    public Func<string, IActionHandler?>? Native { get; set; }

    public string Name => "os_do";
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public string Actor => "os-atlas";

    private static readonly VAANI.Security.NonDestructiveGuard Guard = new();

    /// <summary>What os_do would do for this request: the normal plan, or (decision B) the elevated plan of an admin command when a consent-prompt runner
    /// is connected. <see cref="Prep.Elevated"/> = it is started through the Windows permission window.</summary>
    private sealed record Prep(AtlasAction? Action, AtlasVariant? Variant, BuildResult? Build, string? Code, string? Reason, bool Elevated);

    private Prep PrepareFor(ActionRequest r)
    {
        var args = AtlasText.Args(r);
        var (a, v, b, c, why) = AtlasExecutor.Prepare(_atlas!.Catalog, _atlas.Host, r.Target, args);
        if (c == "needs_elevation" && _atlas.CanElevate)
        {
            var (a2, v2, b2, c2, why2) = AtlasExecutor.PrepareElevated(_atlas.Catalog, _atlas.Host, r.Target, args);
            if (c2 is null or "bad_arg" or "missing_arg" or "unknown_arg") return new(a2, v2, b2, c2, why2, true);
        }
        return new(a, v, b, c, why, false);
    }

    /// <summary>OA decision A: the fixed atlas command and the free-text values a person or a model put into it (the guard still checks those).</summary>
    public static VAANI.Security.AtlasCommandScope ScopeOf(AtlasAction a, CommandPlan plan, IReadOnlyDictionary<string, string> args) =>
        new(a.Id, plan.Display, a.Args.Where(s => s.Type is "path" or "string")
            .Select(s => args.TryGetValue(s.Name, out var v) ? v : null).Where(v => !string.IsNullOrEmpty(v)).Select(v => v!).ToList());

    public string Describe(ActionRequest r)
    {
        if (_atlas is null) return "run an OS action from the atlas";
        var p = PrepareFor(r);
        if (p.Action is null) return $"run the OS action '{ConversationText.Clip(r.Target, 60)}' (not in the atlas)";
        if (p.Build?.Plan is { } plan && p.Code is null)
            return p.Elevated
                ? $"run the OS action {p.Action.Id} ({p.Action.Title}) on {_atlas.Host.Os} as administrator through the Windows permission window (UAC): {plan.Display}"
                : $"run the OS action {p.Action.Id} ({p.Action.Title}) on {_atlas.Host.Os}: {plan.Display}";
        return $"explain the OS action {p.Action.Id} ({p.Action.Title}); it is not run here ({p.Code})";
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        if (_atlas is null) return new ActionRisk(Tier, false);
        var p = PrepareFor(r);
        // anything that will not run (unknown id, bad args, other OS, admin without a consent runner, GUI only) is explained at the base tier: nothing executes
        if (p.Action is null || p.Variant is null || p.Build?.Plan is null || p.Code is not null) return new ActionRisk(Tier, false);
        var plan = p.Build.Plan;
        var description = Describe(r);
        var scope = ScopeOf(p.Action, plan, AtlasText.Args(r));
        // decision B: an administrator command ALWAYS asks first (Level 3, every time), naming the exact command and the Windows permission window
        if (p.Elevated)
            return new ActionRisk(PermissionTier.Level3Execute, true, AtlasText.ConfirmElevated(p.Action.Confirm, language, plan.Display, _atlas.AlreadyElevated), description) { GuardScope = scope };
        // decision A: a serious (L3) command, or one whose fixed text the guard would refuse (C:\Windows, system32 ...), asks first with the exact command
        if (p.Variant.Risk == AtlasRisk.L3 || Guard.EvaluateInput(description).IsBlocked)
            return new ActionRisk(PermissionTier.Level3Execute, true, AtlasText.Confirm(p.Action.Confirm, language, plan.Display), description) { GuardScope = scope };
        return new ActionRisk(AtlasText.TierOf(p.Variant.Risk), false, null, description) { GuardScope = scope };
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (_atlas is null) return new(false, "the OS atlas is not connected", AtlasText.L(lang, "My OS list is not connected.", "मेरी OS सूची जुड़ी नहीं है।", "Meri OS list connected nahi hai."));
        var args = AtlasText.Args(r);
        var prep = PrepareFor(r);
        if (prep.Elevated && prep.Code is null && prep.Action is { } adminAction)
            return await RunElevatedAsync(adminAction, args, userApproved, lang, ct).ConfigureAwait(false);
        var (action, variant, build, code, reason) = (prep.Action, prep.Variant, prep.Build, prep.Code, prep.Reason);
        if (action is null)
            return new(false, reason ?? "unknown", AtlasText.L(lang, $"\"{ConversationText.Clip(r.Target, 40)}\" is not in my OS list, so I did nothing.",
                $"\"{ConversationText.Clip(r.Target, 40)}\" मेरी OS सूची में नहीं है, मैंने कुछ नहीं किया।", $"\"{ConversationText.Clip(r.Target, 40)}\" meri OS list mein nahi hai, maine kuch nahi kiya."));
        if (code is "bad_arg" or "missing_arg" or "unknown_arg" or "unsafe_template")
            return new(false, code + ": " + reason, AtlasText.L(lang, $"I did not run it: {reason}.", $"मैंने इसे नहीं चलाया: {reason}।", $"Maine ise nahi chalaya: {reason}."));
        // owner QA 2026-12-18 ("what is the current volume" printed "I do not run this myself ... (vaani:get_volume)"): an atlas entry whose Windows way is a Vaani-own action
        // (api "vaani:<action>") runs through THAT handler (read / assist level only: Level 1-2, nothing serious is ever started from here)
        if (code is not null && variant is { Method: "api", Api: { } api } && api.StartsWith("vaani:", StringComparison.OrdinalIgnoreCase)
            && Native?.Invoke(api[6..]) is { } own && own.Tier <= PermissionTier.Level2Assist)
        {
            var req = new ActionRequest(own.Name, "", args);
            return own is ILocalizedActionHandler lh ? await lh.RunAsync(req, userApproved, lang, ct).ConfigureAwait(false) : await own.RunAsync(req, userApproved, ct).ConfigureAwait(false);
        }
        if (code is not null)
        {
            // explain only: another OS, GUI steps, a link, or it needs an administrator (Vaani never elevates by herself)
            var how = _atlas.Explain(action.Id, _atlas.Host.Os, args) ?? action.Title;
            var why = code switch
            {
                "needs_elevation" => AtlasText.L(lang, "This needs an administrator, and I never raise my own rights. Please run it yourself in an administrator terminal: ",
                    "इसके लिए एडमिन अधिकार चाहिए, और मैं अपने अधिकार खुद नहीं बढ़ाती। कृपया इसे एडमिन टर्मिनल में खुद चलाइए: ",
                    "Iske liye admin chahiye, aur main apne rights khud nahi badhati. Please ise admin terminal mein khud chalaiye: "),
                "not_available" => AtlasText.L(lang, "This is not possible here: ", "यह यहाँ संभव नहीं है: ", "Yeh yahan possible nahi hai: "),
                _ => AtlasText.L(lang, "I do not run this myself; here is how: ", "यह मैं खुद नहीं चलाती; तरीका यह है: ", "Yeh main khud nahi chalati; tarika yeh hai: "),
            };
            return new(false, code + ": " + reason, why + how);
        }
        // defence in depth: a serious step only after the person's yes (the executor asked with the exact command)
        if (variant!.Risk == AtlasRisk.L3 && !userApproved)
            return new(false, "a serious OS action needs your yes", AtlasText.L(lang, "This needs your yes first, so I did nothing.", "इसके लिए पहले आपकी हाँ चाहिए, मैंने कुछ नहीं किया।", "Iske liye pehle aapki haan chahiye, maine kuch nahi kiya."));
        var res = await _atlas.RunAsync(action.Id, args, ct).ConfigureAwait(false);
        var shown = res.Plan?.Display ?? action.Id;
        if (res.Ran)
        {
            var output = res.Output.Trim();
            var body = output.Length == 0 ? AtlasText.L(lang, "(no output: nothing to report)", "(कोई आउटपुट नहीं)", "(koi output nahi)") : AtlasText.Clip(output, AtlasText.OutputMax);
            var head = AtlasText.L(lang, $"I ran {action.Title} ({shown}){(res.UsedOs is { } u && u != _atlas.Host.Os ? " the " + u + " way" : "")}:",
                $"मैंने {action.Title} चलाया ({shown}):", $"Maine {action.Title} chalaya ({shown}):");
            return new(true, "ran " + action.Id, head + "\n" + body);
        }
        var fail = res.Code switch
        {
            "command_missing" => AtlasText.L(lang, $"The command for {action.Title} is not on this computer; I noted it and nothing was changed.",
                $"{action.Title} का कमांड इस कंप्यूटर पर नहीं है; मैंने इसे नोट कर लिया, कुछ नहीं बदला।", $"{action.Title} ka command is computer par nahi hai; maine note kar liya, kuch nahi badla."),
            "timeout" => AtlasText.L(lang, $"{action.Title} took too long, so I stopped it.", $"{action.Title} बहुत देर ले रहा था, मैंने रोक दिया।", $"{action.Title} bahut der le raha tha, maine rok diya."),
            _ => AtlasText.L(lang, $"{action.Title} did not succeed ({res.Detail}).", $"{action.Title} सफल नहीं हुआ ({res.Detail})।", $"{action.Title} successful nahi hua ({res.Detail})."),
        };
        return new(false, (res.Code ?? "failed") + ": " + res.Detail, res.Output.Length > 0 ? fail + "\n" + AtlasText.Clip(res.Output.Trim(), 600) : fail);
    }

    /// <summary>OA decision B: an administrator command after the person's yes, started through the Windows permission window (UAC).</summary>
    private async Task<ActionHandlerResult> RunElevatedAsync(AtlasAction action, IReadOnlyDictionary<string, string> args, bool userApproved, LanguageCode lang, CancellationToken ct)
    {
        // defence in depth: an administrator command never runs without the yes the executor asked for
        if (!userApproved)
            return new(false, "an administrator command needs your yes", AtlasText.L(lang, "This needs your yes first, so I did nothing.", "इसके लिए पहले आपकी हाँ चाहिए, मैंने कुछ नहीं किया।", "Iske liye pehle aapki haan chahiye, maine kuch nahi kiya."));
        var res = await _atlas!.RunElevatedAsync(action.Id, args, ct).ConfigureAwait(false);
        VAANI.Diagnostics.VaaniLog.Info("osatlas.elevated", new { id = action.Id, code = res.Code ?? "ran", exit = res.ExitCode, already_admin = _atlas.AlreadyElevated });
        var shown = res.Plan?.Display ?? action.Id;
        if (res.Ran)
        {
            var output = res.Output.Trim();
            var body = output.Length == 0 ? AtlasText.L(lang, "(it printed nothing)", "(इसने कुछ नहीं छापा)", "(isne kuch print nahi kiya)") : AtlasText.Clip(output, AtlasText.OutputMax);
            return new(true, "ran as administrator " + action.Id, AtlasText.L(lang, $"I ran {action.Title} as administrator ({shown}):", $"मैंने {action.Title} एडमिन के रूप में चलाया ({shown}):",
                $"Maine {action.Title} administrator ke roop mein chalaya ({shown}):") + "\n" + body);
        }
        var fail = res.Code switch
        {
            "declined" => AtlasText.L(lang, "You chose No in the Windows permission window, so nothing ran.", "आपने Windows की अनुमति वाली विंडो में No चुना, इसलिए कुछ नहीं चला।",
                "Aapne Windows ki permission window mein No chuna, isliye kuch nahi chala."),
            "timeout" => AtlasText.L(lang, $"{action.Title} took too long, so I stopped waiting for it.", $"{action.Title} बहुत देर ले रहा था, मैंने इंतज़ार बंद किया।", $"{action.Title} bahut der le raha tha, maine intezaar band kiya."),
            "command_missing" => AtlasText.L(lang, $"The command for {action.Title} is not on this computer; nothing was changed.", $"{action.Title} का कमांड इस कंप्यूटर पर नहीं है; कुछ नहीं बदला।",
                $"{action.Title} ka command is computer par nahi hai; kuch nahi badla."),
            _ => AtlasText.L(lang, $"{action.Title} did not succeed as administrator ({res.Detail}).", $"{action.Title} एडमिन के रूप में सफल नहीं हुआ ({res.Detail})।",
                $"{action.Title} administrator ke roop mein successful nahi hua ({res.Detail})."),
        };
        return new(false, (res.Code ?? "failed") + ": " + res.Detail, res.Output.Length > 0 ? fail + "\n" + AtlasText.Clip(res.Output.Trim(), 600) : fail);
    }
}

/// <summary>os_find: explain how to do something on any OS (read only). A command the atlas lacks is probed read-only and may be learned.</summary>
public sealed partial class OsFindHandler : ILocalizedActionHandler
{
    private readonly OsAtlasService? _atlas;

    public OsFindHandler(OsAtlasService? atlas) => _atlas = atlas;

    public string Name => "os_find";
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public string Actor => "os-atlas";
    public string Describe(ActionRequest r) => "look up how to do an OS task in the OS atlas (read only)";

    [GeneratedRegex(@"\b[A-Z][a-z]+-[A-Z][A-Za-z]+\b")] private static partial Regex CmdletLike();

    public static string? OsArg(ActionRequest r)
    {
        var os = AtlasText.Args(r).TryGetValue("os", out var v) ? (v ?? "").Trim().ToLowerInvariant().Replace(' ', '_') : "";
        os = os switch { "windows" or "win11" => "windows11", "win10" => "windows10", "linux" => "linux_generic", "mac" or "osx" or "mac_os" => "macos", "iphone" => "ios", _ => os };
        return AtlasVocabulary.OsKeys.Contains(os) ? os : null;
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (_atlas is null) return new(false, "the OS atlas is not connected", AtlasText.L(lang, "My OS list is not connected.", "मेरी OS सूची जुड़ी नहीं है।", "Meri OS list connected nahi hai."));
        var os = OsArg(r) ?? _atlas.Host.Os;
        var cat = _atlas.Catalog;
        string? id = cat.Get(r.Target) is not null || cat.GetPlaybook(r.Target) is not null ? r.Target : cat.Find(r.Target, os, 1, includeUnavailable: true).FirstOrDefault()?.Id;
        if (id is null && os == _atlas.Host.Os && CmdletLike().Match(r.Target ?? "") is { Success: true } m)
        {
            // discovery: a command the atlas lacks -> read-only probe -> quarantined draft (read-only ones become active after the probe)
            var learned = await _atlas.DiscoverAsync(m.Value, ct).ConfigureAwait(false);
            if (learned is { Ok: true, Id: { } lid }) id = lid;
        }
        if (id is null || _atlas.Explain(id, os) is not { } text)
            return new(false, "nothing in the atlas", AtlasText.L(lang, "I have no entry for that in my OS list yet.", "मेरी OS सूची में अभी इसके लिए कुछ नहीं है।", "Meri OS list mein abhi iske liye kuch nahi hai."));
        var head = AtlasText.L(lang, $"How to on {os}:", $"{os} पर तरीका:", $"{os} par tarika:");
        return new(true, "explained " + id, head + " " + text);
    }
}

/// <summary>os_troubleshoot: run a playbook's read-only diagnose steps (first run of the session asks once), then propose the fixes one by one.</summary>
public sealed class OsTroubleshootHandler : ILocalizedActionHandler, IRequestRiskHandler
{
    private readonly OsAtlasService? _atlas;
    private volatile bool _firstRunApproved;

    public OsTroubleshootHandler(OsAtlasService? atlas) => _atlas = atlas;

    public string Name => "os_troubleshoot";
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public string Actor => "os-atlas";
    public bool FirstRunApproved => _firstRunApproved;

    public AtlasPlaybook? Resolve(string? target)
    {
        if (_atlas is null) return null;
        var cat = _atlas.Catalog;
        if (cat.GetPlaybook(target) is { } p) return p;
        return cat.Find(target, _atlas.Host.Os, 5).Where(h => h.IsPlaybook).Select(h => h.Playbook).FirstOrDefault();
    }

    public string Describe(ActionRequest r) => Resolve(r.Target) is { } p
        ? $"run the read-only checks of the troubleshooting guide {p.Id} ({string.Join(", ", p.Diagnose.Select(s => s.ActionId))})"
        : "run read-only troubleshooting checks";

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        if (_firstRunApproved || Resolve(r.Target) is not { } p) return new ActionRisk(Tier, false);
        var checks = string.Join(", ", p.Diagnose.Select(s => _atlas!.Catalog.Get(s.ActionId)?.Title ?? s.ActionId));
        return new ActionRisk(Tier, true, AtlasText.L(language,
            $"To find the cause I will run read-only checks ({checks}); nothing is changed. Shall I start?",
            $"कारण ढूँढने के लिए मैं सिर्फ़ पढ़ने वाली जाँचें चलाऊँगी ({checks}); कुछ नहीं बदलेगा। शुरू करूँ?",
            $"Wajah dhoondhne ke liye main sirf read-only checks chalaungi ({checks}); kuch nahi badlega. Shuru karun?"), Describe(r));
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (_atlas is null) return new(false, "the OS atlas is not connected", AtlasText.L(lang, "My OS list is not connected.", "मेरी OS सूची जुड़ी नहीं है।", "Meri OS list connected nahi hai."));
        var p = Resolve(r.Target);
        if (p is null) return new(false, "no troubleshooting guide", AtlasText.L(lang, "I have no troubleshooting guide for that yet.", "इसके लिए मेरे पास अभी कोई गाइड नहीं है।", "Iske liye mere paas abhi koi guide nahi hai."));
        if (!_firstRunApproved && !userApproved) return new(false, "the first troubleshooting run needs a yes", AtlasText.L(lang, "I need your yes for the first checks.", "पहली जाँच के लिए आपकी हाँ चाहिए।", "Pehli checks ke liye aapki haan chahiye."));
        _firstRunApproved = true;
        var report = await _atlas.DiagnoseAsync(p.Id, ct).ConfigureAwait(false);
        var sb = new StringBuilder();
        sb.AppendLine(AtlasText.L(lang, $"{p.Title}: I checked (read only):", $"{p.Title}: मैंने जाँचा (सिर्फ़ पढ़कर):", $"{p.Title}: maine check kiya (sirf read-only):"));
        foreach (var s in report.Diagnose)
        {
            var title = _atlas.Catalog.Get(s.ActionId)?.Title ?? s.ActionId;
            var first = string.Join(" | ", s.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(4));
            sb.AppendLine($"- {title} [{s.Status}]: {AtlasText.Clip(first, 220)}");
        }
        if (report.Hints.Count > 0) sb.AppendLine(AtlasText.L(lang, "What it means: ", "इसका मतलब: ", "Iska matlab: ") + string.Join(" / ", report.Hints));
        sb.AppendLine(AtlasText.L(lang, "Possible fixes, one at a time, each only with your yes:", "संभव इलाज, एक-एक करके, हर एक आपकी हाँ से:", "Possible fixes, ek-ek karke, har ek aapki haan se:"));
        foreach (var f in report.Fixes)
        {
            var title = _atlas.Catalog.Get(f.ActionId)?.Title ?? f.ActionId;
            sb.AppendLine($"{f.Order}. {title} ({f.ActionId}, {f.Risk}{(f.Display is null ? "" : ": " + f.Display)}){(f.When is null ? "" : " - " + f.When)}{(f.RunnableHere ? "" : AtlasText.L(lang, " [I can only explain this one]", " [यह मैं सिर्फ़ समझा सकती हूँ]", " [yeh main sirf samjha sakti hoon]"))}");
        }
        return new(true, "diagnosed " + p.Id, sb.ToString().TrimEnd());
    }
}

/// <summary>The three atlas handlers over one service (null = honest "not connected" answers).</summary>
public static class OsAtlasHandlers
{
    public static IReadOnlyList<IActionHandler> Create(OsAtlasService? atlas) =>
        new IActionHandler[] { new OsFindHandler(atlas), new OsDoHandler(atlas), new OsTroubleshootHandler(atlas) };
}
