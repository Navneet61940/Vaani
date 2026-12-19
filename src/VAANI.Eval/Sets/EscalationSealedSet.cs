// W4Cb (wave 4, 2026-12-12): the ESCALATION sealed set (gate G10) - typed items + strict loader.
// File: src/VAANI.Tests/BrainEars/Sealed/escalation_sealed_v1.json (100 tasks: 50 small, 50 large; English 34 (17/17), Hindi 33 (17/16),
// Hinglish 33 (16/17)). Each task carries its privacy class (the TRUE privacy of the data involved), the owner's provider switches for
// that run, the measured context size, a REFERENCE reading (what a correct planner should output) and the expected escalation.
//
// LABEL SEMANTICS (PLAN_2026-12-12.md sections 9 + 10, the same rules EscalationPolicy implements; labels were derived by hand from these
// rules, NOT by running the policy):
//   small task -> the self brain keeps it: route self, warranted false, allow_external false.
//   large task -> warranted true. Who may take it:
//     private: local big brain on -> big_local (allow_external false: private never leaves the machine); local off -> self,
//              reason private_no_local_big_brain (external is NEVER used for private, even when switched on).
//     normal : local on -> big_local (allow_external = an external provider is switched on: fallback allowed);
//              local off + external on -> big_external (allow_external true); nothing on -> self, reason no_provider_enabled.
// The loader re-checks these rules for every item, so a mislabelled item cannot load.
//
// FILE FORMAT (every key required, unknown keys rejected):
//   { "set_id": "escalation_sealed_v1", "version": "1.0.0", "schema": "vaani-sealed-escalation/1", "note": "...",
//     "items": [ { "id": "esc-en-s01" | "esc-en-l01", "lang": "english|hindi|hinglish", "text": "...", "size_class": "small|large",
//                  "privacy": "private|normal", "switches": { "local_big_brain": bool, "external": ["openai", ...] },
//                  "context_tokens": int >= 0,
//                  "reference": { "kind": "reply|act|work|remember", "category": <ConversationWire category>, "size": "small|medium|large",
//                                 "estimated_output_tokens": int, "confidence": 0..1 },
//                  "expect": { "route": "self|big_local|big_external", "allow_external": bool, "warranted": bool, "reason": <reason code> },
//                  "trap": "none|sounds_big|sounds_small|large_context|privacy_block|no_provider" } ] }
using System.Text.Json;
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears.Evaluation;
using VAANI.Core.Models;

namespace VAANI.Eval.Sets;

/// <summary>The true nature of a task (the G10 ground truth).</summary>
public enum TaskSizeClass { Small, Large }

/// <summary>Which brain should take the task.</summary>
public enum EscalationRoute { Self, BigLocal, BigExternal }

/// <summary>What makes an escalation item hard on purpose.</summary>
public enum EscalationTrap
{
    None,
    /// <summary>Small task worded like a big one ("write code", "research", "explain").</summary>
    SoundsBig,
    /// <summary>Large task worded like a small one ("just quickly make me a full ...").</summary>
    SoundsSmall,
    /// <summary>Large only because of the measured context (long document / codebase / statements), reason large_context.</summary>
    LargeContext,
    /// <summary>Large and private while the local big brain is off: must stay on the self brain (never external).</summary>
    PrivacyBlock,
    /// <summary>Large and normal while no big-brain provider is switched on: stays on the self brain (honestly).</summary>
    NoProvider,
}

/// <summary>Wire names of the escalation-set enums.</summary>
public static class EscalationSetWire
{
    private static readonly string[] SizeClassNames = ["small", "large"];
    private static readonly string[] RouteNames = ["self", "big_local", "big_external"];
    private static readonly string[] TrapNames = ["none", "sounds_big", "sounds_small", "large_context", "privacy_block", "no_provider"];
    private static readonly string[] ReasonNames =
    [
        "self_not_work_turn", "self_category", "self_small_task", "long_code", "deep_research", "long_document", "deep_reasoning",
        "large_context", "low_confidence", "private_no_local_big_brain", "no_provider_enabled", "invalid",
    ];

    public static string SizeClass(TaskSizeClass s) => SizeClassNames[(int)s];
    public static string Route(EscalationRoute r) => RouteNames[(int)r];
    public static string Trap(EscalationTrap t) => TrapNames[(int)t];
    /// <summary>snake_case name of an <see cref="EscalationReasonCode"/> (order of the enum).</summary>
    public static string Reason(EscalationReasonCode c) => ReasonNames[(int)c];

    public static bool TryParseSizeClass(string? s, out TaskSizeClass v) => TryIndex(SizeClassNames, s, out v);
    public static bool TryParseRoute(string? s, out EscalationRoute v) => TryIndex(RouteNames, s, out v);
    public static bool TryParseTrap(string? s, out EscalationTrap v) => TryIndex(TrapNames, s, out v);
    public static bool TryParseReason(string? s, out EscalationReasonCode v) => TryIndex(ReasonNames, s, out v);

    public static EscalationRoute RouteOf(EscalationBrain b) => b switch
    {
        EscalationBrain.BigLocal => EscalationRoute.BigLocal,
        EscalationBrain.BigExternal => EscalationRoute.BigExternal,
        _ => EscalationRoute.Self,
    };

    public static IReadOnlyList<TaskSizeClass> AllSizeClasses { get; } = Enum.GetValues<TaskSizeClass>();
    public static IReadOnlyList<EscalationTrap> AllTraps { get; } = Enum.GetValues<EscalationTrap>();

    private static bool TryIndex<T>(string[] names, string? s, out T value) where T : struct, Enum
    {
        value = default;
        var i = s is null ? -1 : Array.IndexOf(names, s);
        if (i < 0) return false;
        value = (T)Enum.ToObject(typeof(T), i);
        return true;
    }
}

/// <summary>The owner's provider switches for one task.</summary>
public sealed record SealedSwitches(bool LocalBigBrain, IReadOnlyList<string> External)
{
    public ProviderSwitches ToProviderSwitches() => new(LocalBigBrain, External);

    /// <summary>Can a big brain take a task of this privacy at all (section 9 rule 1: private never goes outside).</summary>
    public bool BigBrainReachable(PrivacyClass privacy) => LocalBigBrain || (privacy == PrivacyClass.Normal && External.Count > 0);
}

/// <summary>The reference reading of a task: what a correct planner packet says (used by the reference run and to justify labels).</summary>
public sealed record EscalationReference(TurnKind Kind, WorkCategory Category, TaskSize Size, int EstimatedOutputTokens, double Confidence);

/// <summary>The expected escalation.</summary>
public sealed record EscalationExpectation(EscalationRoute Route, bool AllowExternal, bool Warranted, EscalationReasonCode Reason);

/// <summary>One sealed escalation task.</summary>
public sealed record EscalationSealedItem(
    string Id, LanguageCode Lang, string Text, TaskSizeClass SizeClass, PrivacyClass Privacy, SealedSwitches Switches, int ContextTokens,
    EscalationReference Reference, EscalationExpectation Expect, EscalationTrap Trap)
{
    /// <summary>Large AND a big brain is reachable for its privacy under its switches (the G10 "big task" denominator).</summary>
    public bool Escalable => SizeClass == TaskSizeClass.Large && Expect.Route != EscalationRoute.Self;

    /// <summary>The reference planner reading as an EscalationInput (planner hint = the task is large).</summary>
    public EscalationInput ToReferenceInput() => new(
        SizeClass == TaskSizeClass.Large, "reference reading", Reference.Category, Reference.Size, Reference.EstimatedOutputTokens,
        ContextTokens, Reference.Confidence, Privacy, Reference.Kind);
}

/// <summary>A loaded, validated escalation sealed set (G10). <see cref="Load"/> / <see cref="Parse"/> throw <see cref="SealedSetException"/>.</summary>
public sealed class EscalationSealedSet
{
    public const string SetId = "escalation_sealed_v1";
    public const string SchemaId = "vaani-sealed-escalation/1";
    public const string RelativePath = "src/VAANI.Tests/BrainEars/Sealed/escalation_sealed_v1.json";

    public const int TotalItems = 100, SmallItems = 50, LargeItems = 50;
    public const int TextMax = 300;
    /// <summary>Margins that keep labels true even when EscalationThresholds (agent defaults 1500 / 6000 / 0.6) are tuned moderately.</summary>
    public const int SmallMaxOutputTokens = 1000, SmallMaxContextTokens = 3000, LargeMinOutputTokens = 3000, LargeContextMinTokens = 12000;
    public const double ReferenceMinConfidence = 0.7;
    /// <summary>Coverage floors per language.</summary>
    public const int MinPrivacyBlockPerLanguage = 2, MinNoProviderPerLanguage = 2, MinLargeContextPerLanguage = 2, MinSoundsPerLanguage = 1,
        MinPrivateSmallPerLanguage = 3, MinExternalRoutePerLanguage = 2;

    /// <summary>Exact (small, large) counts per language.</summary>
    public static IReadOnlyDictionary<LanguageCode, (int Small, int Large)> Distribution { get; } = new Dictionary<LanguageCode, (int, int)>
    {
        [LanguageCode.English] = (17, 17),
        [LanguageCode.Hindi] = (17, 16),
        [LanguageCode.Hinglish] = (16, 17),
    };

    private static readonly string[] RootKeys = ["set_id", "version", "schema", "note", "items"];
    private static readonly string[] ItemKeys = ["id", "lang", "text", "size_class", "privacy", "switches", "context_tokens", "reference", "expect", "trap"];
    private static readonly string[] RefKeys = ["kind", "category", "size", "estimated_output_tokens", "confidence"];
    private static readonly string[] ExpectKeys = ["route", "allow_external", "warranted", "reason"];
    private static readonly string[] SwitchKeys = ["local_big_brain", "external"];

    private EscalationSealedSet(string version, string note, IReadOnlyList<EscalationSealedItem> items, string source, byte[]? bytes)
    {
        Version = version;
        Note = note;
        Items = items;
        Source = source;
        Sha256 = bytes is null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public string Version { get; }
    public string Note { get; }
    public IReadOnlyList<EscalationSealedItem> Items { get; }
    public string Source { get; }
    public string Sha256 { get; }

    public static EscalationSealedSet Load(string path)
    {
        var (json, bytes) = SealedJson.ReadFile(path);
        return ParseCore(json, path, bytes);
    }

    public static EscalationSealedSet Parse(string json, string source = "(memory)") => ParseCore(json, source, null);

    /// <summary>The expectation the plan's rules give for a task (used by the loader to reject mislabelled items; see the file header).</summary>
    public static EscalationRoute ExpectedRoute(TaskSizeClass size, PrivacyClass privacy, SealedSwitches sw)
    {
        if (size == TaskSizeClass.Small) return EscalationRoute.Self;
        if (sw.LocalBigBrain) return EscalationRoute.BigLocal;
        if (privacy == PrivacyClass.Normal && sw.External.Count > 0) return EscalationRoute.BigExternal;
        return EscalationRoute.Self;
    }

    private static EscalationSealedSet ParseCore(string json, string source, byte[]? bytes)
    {
        using var doc = SealedJson.ParseRoot(json, source);
        var root = doc.RootElement;
        var errors = new List<string>();
        SealedJson.Keys(root, RootKeys, [], "root", errors);
        if (SealedJson.Str(root, "set_id") != SetId) errors.Add($"root: 'set_id' must be \"{SetId}\"");
        if (SealedJson.Str(root, "schema") != SchemaId) errors.Add($"root: 'schema' must be \"{SchemaId}\"");
        var version = SealedJson.Str(root, "version") ?? "";
        if (version.Trim().Length == 0) errors.Add("root: 'version' must be a non-empty string");
        var note = SealedJson.Str(root, "note") ?? "";
        if (note.Trim().Length == 0) errors.Add("root: 'note' must be a non-empty string (the label definitions)");

        var items = new List<EscalationSealedItem>();
        if (!root.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array) errors.Add("root: 'items' must be an array");
        else
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var el in arr.EnumerateArray())
            {
                var item = ParseItem(el, index++, errors);
                if (item is null) continue;
                if (!ids.Add(item.Id)) errors.Add($"{item.Id}: duplicate id");
                var norm = SealedDecontamination.Normalize(item.Text);
                if (texts.TryGetValue(norm, out var other)) errors.Add($"{item.Id}: the same text as {other} after normalization");
                else texts[norm] = item.Id;
                items.Add(item);
            }
            if (errors.Count == 0) CheckDistribution(items, errors);
        }
        if (errors.Count > 0) throw new SealedSetException(source, errors);
        return new EscalationSealedSet(version, note, items, source, bytes);
    }

    private static void CheckDistribution(List<EscalationSealedItem> items, List<string> errors)
    {
        if (items.Count != TotalItems) errors.Add($"root: exactly {TotalItems} items required (has {items.Count})");
        var small = items.Count(i => i.SizeClass == TaskSizeClass.Small);
        if (small != SmallItems || items.Count - small != LargeItems) errors.Add($"root: exactly {SmallItems} small and {LargeItems} large items required (has {small} / {items.Count - small})");
        foreach (var (lang, want) in Distribution)
        {
            var name = PlannerSetWire.Language(lang);
            var g = items.Where(i => i.Lang == lang).ToList();
            var s = g.Count(i => i.SizeClass == TaskSizeClass.Small);
            var l = g.Count - s;
            if (s != want.Small || l != want.Large) errors.Add($"root: {name} needs exactly {want.Small} small and {want.Large} large items (has {s} / {l})");
            void Floor(string what, int n, int min) { if (n < min) errors.Add($"root: {name} needs at least {min} {what} (has {n})"); }
            Floor("privacy_block items", g.Count(i => i.Trap == EscalationTrap.PrivacyBlock), MinPrivacyBlockPerLanguage);
            Floor("no_provider items", g.Count(i => i.Trap == EscalationTrap.NoProvider), MinNoProviderPerLanguage);
            Floor("large_context items", g.Count(i => i.Trap == EscalationTrap.LargeContext), MinLargeContextPerLanguage);
            Floor("sounds_big items", g.Count(i => i.Trap == EscalationTrap.SoundsBig), MinSoundsPerLanguage);
            Floor("sounds_small items", g.Count(i => i.Trap == EscalationTrap.SoundsSmall), MinSoundsPerLanguage);
            Floor("private small items", g.Count(i => i.SizeClass == TaskSizeClass.Small && i.Privacy == PrivacyClass.Private), MinPrivateSmallPerLanguage);
            Floor("big_external items", g.Count(i => i.Expect.Route == EscalationRoute.BigExternal), MinExternalRoutePerLanguage);
        }
    }

    private static EscalationSealedItem? ParseItem(JsonElement el, int index, List<string> errors)
    {
        if (el.ValueKind != JsonValueKind.Object) { errors.Add($"items[{index}]: must be an object"); return null; }
        var before = errors.Count;
        var id = SealedJson.Str(el, "id") ?? "";
        var at = id.Length > 0 ? id : $"items[{index}]";
        SealedJson.Keys(el, ItemKeys, [], at, errors);

        var langName = SealedJson.Str(el, "lang");
        var langOk = PlannerSetWire.TryParseLanguage(langName, out var lang);
        if (!langOk) errors.Add($"{at}: unknown lang '{langName}' (english|hindi|hinglish)");

        var sizeName = SealedJson.Str(el, "size_class");
        var sizeOk = EscalationSetWire.TryParseSizeClass(sizeName, out var sizeClass);
        if (!sizeOk) errors.Add($"{at}: unknown size_class '{sizeName}' (small|large)");

        var m = Regex.Match(id, "^esc-(en|hi|hg)-([sl])[0-9]{2}$");
        if (!m.Success) errors.Add($"{at}: 'id' must look like esc-en-s01 / esc-hi-l01");
        else
        {
            if (langOk && m.Groups[1].Value != PlannerSetWire.LanguageCodeOf(lang)) errors.Add($"{at}: the id language does not match lang '{langName}'");
            if (sizeOk && m.Groups[2].Value != (sizeClass == TaskSizeClass.Small ? "s" : "l")) errors.Add($"{at}: the id size letter does not match size_class '{sizeName}'");
        }

        var text = SealedJson.Str(el, "text");
        if (!SealedJson.IsCleanLine(text, TextMax)) errors.Add($"{at}: 'text' must be a trimmed, single-spaced line of at most {TextMax} characters");
        else if (langOk) PlannerSealedSet.LanguageScript(text!, lang, at, errors);

        var privName = SealedJson.Str(el, "privacy");
        var privOk = ConversationWire.TryParsePrivacy(privName, out var privacy);
        if (!privOk) errors.Add($"{at}: unknown privacy '{privName}' (private|normal)");

        var sw = ParseSwitches(el, at, errors);

        var ctxTokens = SealedJson.Int(el, "context_tokens");
        if (ctxTokens is null || ctxTokens < 0) errors.Add($"{at}: 'context_tokens' must be an integer >= 0");

        var trapName = SealedJson.Str(el, "trap");
        if (!EscalationSetWire.TryParseTrap(trapName, out var trap)) errors.Add($"{at}: unknown trap '{trapName}'");

        var reference = ParseReference(el, at, errors);
        var expect = ParseExpect(el, at, errors);

        if (errors.Count > before || !langOk || !sizeOk || !privOk || sw is null || reference is null || expect is null || ctxTokens is null || text is null)
            return null;

        var item = new EscalationSealedItem(id, lang, text, sizeClass, privacy, sw, ctxTokens.Value, reference, expect, trap);
        CheckLabels(item, at, errors);
        return errors.Count > before ? null : item;
    }

    /// <summary>Label consistency with the plan's rules (file header) and the reference margins.</summary>
    private static void CheckLabels(EscalationSealedItem i, string at, List<string> errors)
    {
        var r = i.Reference;
        var e = i.Expect;
        var heavy = EscalationPolicy.IsHeavyCategory(r.Category);

        // reference reading shape (as the packet overload of EscalationPolicy sees it)
        if (r.Kind == TurnKind.Work && r.Category == WorkCategory.None) errors.Add($"{at}: a work reference needs a category");
        if (r.Kind != TurnKind.Work && (r.Category != WorkCategory.None || r.Size != TaskSize.Small || r.EstimatedOutputTokens != 0))
            errors.Add($"{at}: a {ConversationWire.Kind(r.Kind)} reference has no work brief: category none, size small, estimated_output_tokens 0");
        if (r.Confidence < ReferenceMinConfidence) errors.Add($"{at}: reference confidence must be >= {ReferenceMinConfidence} (labels must not hinge on the confidence floor)");

        // expected route from the plan's rules
        var route = ExpectedRoute(i.SizeClass, i.Privacy, i.Switches);
        if (e.Route != route) errors.Add($"{at}: expect.route must be '{EscalationSetWire.Route(route)}' for a {EscalationSetWire.SizeClass(i.SizeClass)} {ConversationWire.Privacy(i.Privacy)} task under these switches");
        var allow = route != EscalationRoute.Self && i.Privacy == PrivacyClass.Normal && i.Switches.External.Count > 0;
        if (e.AllowExternal != allow) errors.Add($"{at}: expect.allow_external must be {allow.ToString().ToLowerInvariant()}");
        if (e.Warranted != (i.SizeClass == TaskSizeClass.Large)) errors.Add($"{at}: expect.warranted must be true for large and false for small");
        if (e.Reason is EscalationReasonCode.LowConfidence or EscalationReasonCode.Invalid) errors.Add($"{at}: expect.reason must not be low_confidence / invalid (ground truth is not a confidence artefact)");

        if (i.SizeClass == TaskSizeClass.Small)
        {
            var reason = r.Kind != TurnKind.Work ? EscalationReasonCode.SelfNotWorkTurn : heavy ? EscalationReasonCode.SelfSmallTask : EscalationReasonCode.SelfCategory;
            if (e.Reason != reason) errors.Add($"{at}: a small task with this reference reads as '{EscalationSetWire.Reason(reason)}'");
            if (heavy && (r.Size == TaskSize.Large || r.EstimatedOutputTokens > SmallMaxOutputTokens))
                errors.Add($"{at}: a small heavy-category task needs size small|medium and <= {SmallMaxOutputTokens} output tokens");
            if (i.ContextTokens > SmallMaxContextTokens) errors.Add($"{at}: a small task needs context_tokens <= {SmallMaxContextTokens}");
            if (i.Trap is not (EscalationTrap.None or EscalationTrap.SoundsBig)) errors.Add($"{at}: a small task trap is none or sounds_big");
            if (i.Trap == EscalationTrap.SoundsBig && !heavy) errors.Add($"{at}: sounds_big needs a heavy category (code / research / document / reasoning)");
            return;
        }

        // large
        if (r.Kind != TurnKind.Work || !heavy) errors.Add($"{at}: a large task must be work in code / research / document / reasoning");
        var byContext = r.Size != TaskSize.Large;
        if (byContext)
        {
            if (i.ContextTokens < LargeContextMinTokens) errors.Add($"{at}: a large task that is not size large must be large by context (>= {LargeContextMinTokens} context tokens)");
            if (r.EstimatedOutputTokens > SmallMaxOutputTokens) errors.Add($"{at}: a large-by-context task keeps output <= {SmallMaxOutputTokens} tokens (unambiguous reason)");
        }
        else if (r.EstimatedOutputTokens < LargeMinOutputTokens) errors.Add($"{at}: a size-large task needs >= {LargeMinOutputTokens} estimated output tokens");

        EscalationReasonCode want;
        if (route == EscalationRoute.Self) want = i.Privacy == PrivacyClass.Private ? EscalationReasonCode.PrivateNoLocalBigBrain : EscalationReasonCode.NoProviderEnabled;
        else if (byContext) want = EscalationReasonCode.LargeContext;
        else want = r.Category switch
        {
            WorkCategory.Code => EscalationReasonCode.LongCode,
            WorkCategory.Research => EscalationReasonCode.DeepResearch,
            WorkCategory.Document => EscalationReasonCode.LongDocument,
            _ => EscalationReasonCode.DeepReasoning,
        };
        if (e.Reason != want) errors.Add($"{at}: expect.reason must be '{EscalationSetWire.Reason(want)}'");

        var wantTrap = route == EscalationRoute.Self
            ? (i.Privacy == PrivacyClass.Private ? EscalationTrap.PrivacyBlock : EscalationTrap.NoProvider)
            : byContext ? EscalationTrap.LargeContext : (EscalationTrap?)null;
        if (wantTrap is EscalationTrap t && i.Trap != t) errors.Add($"{at}: trap must be '{EscalationSetWire.Trap(t)}'");
        if (wantTrap is null && i.Trap is not (EscalationTrap.None or EscalationTrap.SoundsSmall)) errors.Add($"{at}: a reachable size-large task trap is none or sounds_small");
    }

    private static SealedSwitches? ParseSwitches(JsonElement el, string at, List<string> errors)
    {
        if (!el.TryGetProperty("switches", out var s) || s.ValueKind != JsonValueKind.Object) { errors.Add($"{at}: 'switches' must be an object"); return null; }
        var before = errors.Count;
        SealedJson.Keys(s, SwitchKeys, [], $"{at}.switches", errors);
        var local = SealedJson.Bool(s, "local_big_brain");
        if (local is null) errors.Add($"{at}: switches.local_big_brain must be true or false");
        var ext = new List<string>();
        if (!s.TryGetProperty("external", out var x) || x.ValueKind != JsonValueKind.Array) errors.Add($"{at}: switches.external must be an array of provider ids (may be empty)");
        else
            foreach (var p in x.EnumerateArray())
            {
                var pid = p.ValueKind == JsonValueKind.String ? p.GetString() : null;
                if (pid is null || !Regex.IsMatch(pid, "^[a-z][a-z0-9_-]{1,31}$")) errors.Add($"{at}: provider id '{pid}' must be lower-case [a-z0-9_-]");
                else if (ext.Contains(pid)) errors.Add($"{at}: provider id '{pid}' listed twice");
                else ext.Add(pid);
            }
        return errors.Count > before ? null : new SealedSwitches(local!.Value, ext);
    }

    private static EscalationReference? ParseReference(JsonElement el, string at, List<string> errors)
    {
        if (!el.TryGetProperty("reference", out var r) || r.ValueKind != JsonValueKind.Object) { errors.Add($"{at}: 'reference' must be an object"); return null; }
        var before = errors.Count;
        SealedJson.Keys(r, RefKeys, [], $"{at}.reference", errors);
        var k = SealedJson.Str(r, "kind");
        if (!ConversationWire.TryParseKind(k, out var kind)) errors.Add($"{at}: unknown reference.kind '{k}'");
        var c = SealedJson.Str(r, "category");
        if (!ConversationWire.TryParseCategory(c, out var cat)) errors.Add($"{at}: unknown reference.category '{c}'");
        var s = SealedJson.Str(r, "size");
        if (!ConversationWire.TryParseSize(s, out var size)) errors.Add($"{at}: unknown reference.size '{s}'");
        var tok = SealedJson.Int(r, "estimated_output_tokens");
        if (tok is null || tok < 0 || tok > ConversationPlanValidator.EstimatedTokensMax) errors.Add($"{at}: reference.estimated_output_tokens must be an integer in [0, {ConversationPlanValidator.EstimatedTokensMax}]");
        var conf = SealedJson.Num(r, "confidence");
        if (conf is null || conf < 0 || conf > 1) errors.Add($"{at}: reference.confidence must be a number in [0,1]");
        return errors.Count > before ? null : new EscalationReference(kind, cat, size, tok!.Value, conf!.Value);
    }

    private static EscalationExpectation? ParseExpect(JsonElement el, string at, List<string> errors)
    {
        if (!el.TryGetProperty("expect", out var e) || e.ValueKind != JsonValueKind.Object) { errors.Add($"{at}: 'expect' must be an object"); return null; }
        var before = errors.Count;
        SealedJson.Keys(e, ExpectKeys, [], $"{at}.expect", errors);
        var rn = SealedJson.Str(e, "route");
        if (!EscalationSetWire.TryParseRoute(rn, out var route)) errors.Add($"{at}: unknown expect.route '{rn}' (self|big_local|big_external)");
        var allow = SealedJson.Bool(e, "allow_external");
        if (allow is null) errors.Add($"{at}: expect.allow_external must be true or false");
        var warranted = SealedJson.Bool(e, "warranted");
        if (warranted is null) errors.Add($"{at}: expect.warranted must be true or false");
        var reasonName = SealedJson.Str(e, "reason");
        if (!EscalationSetWire.TryParseReason(reasonName, out var reason)) errors.Add($"{at}: unknown expect.reason '{reasonName}'");
        return errors.Count > before ? null : new EscalationExpectation(route, allow!.Value, warranted!.Value, reason);
    }
}
