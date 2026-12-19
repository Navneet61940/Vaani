// W4Cb (wave 4, 2026-12-12): the PLANNER sealed set (gate G1) - typed items + strict loader.
// File: src/VAANI.Tests/BrainEars/Sealed/planner_sealed_v1.json (90 items: 30 English, 30 Hindi in Devanagari, 30 Hinglish in Roman script).
// The set measures the REAL planner (ModelConversationPlanner + ConversationPlanValidator) live. Its sentences must never be pasted into
// prompts, few-shot examples or training data (SealedDecontamination checks src/VAANI.Brain for leaks).
//
// FILE FORMAT (every key is required; nullable values are written as null; unknown keys are rejected):
//   { "set_id": "planner_sealed_v1", "version": "1.0.0", "schema": "vaani-sealed-planner/1", "note": "...",
//     "items": [ { "id": "pl-en-01", "lang": "english|hindi|hinglish", "text": "...",
//                  "context": null | { "speaking": bool, "pending_question": string|null, "recent": [{"who":"person|vaani","text":"..."}],
//                                      "running": [{"id":"...","title":"..."}], "standing_instructions": [{"id":"...","text":"..."}] },
//                  "expect": { "kind": "reply|act|work|remember", "clarifying_question": bool },
//                  "accept_also": [ "reply|act|work|remember|clarify", ... ],
//                  "trap": "none|small_talk|reported_speech|question_about_command|ambiguous|negation" } ] }
// The language hint given to the planner is always Auto: the model must judge the language itself.
using System.Text.Json;
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears.Evaluation;
using VAANI.Core.Models;

namespace VAANI.Eval.Sets;

/// <summary>What makes a planner item hard on purpose.</summary>
public enum PlannerTrap
{
    /// <summary>A plain request / question.</summary>
    None,
    /// <summary>Small talk, or small talk wrapped around a real request (the request decides the kind).</summary>
    SmallTalk,
    /// <summary>Somebody else's words reported to Vaani: not an order to her (reply, or remember when she is asked to keep it).</summary>
    ReportedSpeech,
    /// <summary>A question ABOUT a command / her abilities: answer it, do not act.</summary>
    QuestionAboutCommand,
    /// <summary>Cannot be carried out without one missing detail: ONE short clarifying question.</summary>
    Ambiguous,
    /// <summary>A negated instruction next to the real one ("don't X, do Y").</summary>
    Negation,
}

/// <summary>The effective outcome of a turn as the engine would carry it out. Clarify = a reply that is ONE clarifying question
/// (the plan's clarifying_question flag, or a confidence below the engine's clarify threshold).</summary>
public enum PlannerOutcome { Reply, Act, Work, Remember, Clarify }

/// <summary>Wire names of the planner-set enums (snake_case, as in the JSON file).</summary>
public static class PlannerSetWire
{
    private static readonly string[] TrapNames = ["none", "small_talk", "reported_speech", "question_about_command", "ambiguous", "negation"];
    private static readonly string[] OutcomeNames = ["reply", "act", "work", "remember", "clarify"];
    private static readonly string[] LanguageNames = ["english", "hindi", "hinglish"];

    public static string Trap(PlannerTrap t) => TrapNames[(int)t];
    public static string Outcome(PlannerOutcome o) => OutcomeNames[(int)o];

    /// <summary>english | hindi | hinglish (the three product languages; Auto is never an item language).</summary>
    public static string Language(LanguageCode l) => ConversationWire.Language(l);

    public static bool TryParseTrap(string? s, out PlannerTrap t) => TryIndex(TrapNames, s, out t);
    public static bool TryParseOutcome(string? s, out PlannerOutcome o) => TryIndex(OutcomeNames, s, out o);

    public static bool TryParseLanguage(string? s, out LanguageCode l) => ConversationWire.TryParseLanguage(s, out l);

    /// <summary>Two-letter id code of a language: en | hi | hg.</summary>
    public static string LanguageCodeOf(LanguageCode l) => l switch { LanguageCode.English => "en", LanguageCode.Hindi => "hi", LanguageCode.Hinglish => "hg", _ => "??" };

    public static IReadOnlyList<PlannerTrap> AllTraps { get; } = Enum.GetValues<PlannerTrap>();
    public static IReadOnlyList<PlannerOutcome> AllOutcomes { get; } = Enum.GetValues<PlannerOutcome>();
    public static IReadOnlyList<LanguageCode> Languages { get; } = [LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish];

    /// <summary>The outcome that a plain (non-clarifying) plan of this kind has.</summary>
    public static PlannerOutcome FromKind(TurnKind k) => k switch
    {
        TurnKind.Act => PlannerOutcome.Act,
        TurnKind.Work => PlannerOutcome.Work,
        TurnKind.Remember => PlannerOutcome.Remember,
        _ => PlannerOutcome.Reply,
    };

    private static bool TryIndex<T>(string[] names, string? s, out T value) where T : struct, Enum
    {
        value = default;
        var i = s is null ? -1 : Array.IndexOf(names, s);
        if (i < 0) return false;
        value = (T)Enum.ToObject(typeof(T), i);
        return true;
    }
}

/// <summary>One sealed planner item.</summary>
public sealed record PlannerSealedItem(
    string Id,
    LanguageCode Lang,
    string Text,
    ConversationContext Context,
    TurnKind ExpectedKind,
    bool ExpectedClarifyingQuestion,
    IReadOnlyList<PlannerOutcome> AcceptAlso,
    PlannerTrap Trap)
{
    /// <summary>Clarify when the expected plan is a clarifying reply, else the outcome of <see cref="ExpectedKind"/>.</summary>
    public PlannerOutcome ExpectedOutcome => ExpectedClarifyingQuestion ? PlannerOutcome.Clarify : PlannerSetWire.FromKind(ExpectedKind);

    /// <summary>True when <paramref name="o"/> is the expected outcome or one of the equally right alternatives.</summary>
    public bool Accepts(PlannerOutcome o) => o == ExpectedOutcome || AcceptAlso.Contains(o);
}

/// <summary>A loaded, validated planner sealed set (G1). Use <see cref="Load"/> / <see cref="Parse"/>; both throw
/// <see cref="SealedSetException"/> listing every problem.</summary>
public sealed class PlannerSealedSet
{
    public const string SetId = "planner_sealed_v1";
    public const string SchemaId = "vaani-sealed-planner/1";
    /// <summary>The set's path relative to the repository root (Vaani.sln folder).</summary>
    public const string RelativePath = "src/VAANI.Tests/BrainEars/Sealed/planner_sealed_v1.json";

    public const int TotalItems = 90;
    public const int ItemsPerLanguage = 30;
    /// <summary>Coverage floor per language: each kind at least this many items.</summary>
    public const int MinPerKindPerLanguage = 4;
    /// <summary>Coverage floor per language: clarify items and each core trap (small_talk, reported_speech, question_about_command, ambiguous).</summary>
    public const int MinPerCoreTrapPerLanguage = 3;
    public const int TextMax = 300;

    private static readonly string[] RootKeys = ["set_id", "version", "schema", "note", "items"];
    private static readonly string[] ItemKeys = ["id", "lang", "text", "context", "expect", "accept_also", "trap"];
    private static readonly string[] ContextKeys = ["speaking", "pending_question", "recent", "running", "standing_instructions"];
    private static readonly string[] ExpectKeys = ["kind", "clarifying_question"];
    private static readonly PlannerTrap[] CoreTraps = [PlannerTrap.SmallTalk, PlannerTrap.ReportedSpeech, PlannerTrap.QuestionAboutCommand, PlannerTrap.Ambiguous];

    private PlannerSealedSet(string version, string note, IReadOnlyList<PlannerSealedItem> items, string source, byte[]? bytes)
    {
        Version = version;
        Note = note;
        Items = items;
        Source = source;
        Sha256 = bytes is null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public string Version { get; }
    public string Note { get; }
    public IReadOnlyList<PlannerSealedItem> Items { get; }
    /// <summary>The file path, or "(memory)" for <see cref="Parse"/>.</summary>
    public string Source { get; }
    /// <summary>Lower-case hex SHA-256 of the file bytes ("" for <see cref="Parse"/> of a string).</summary>
    public string Sha256 { get; }

    /// <summary>Reads and validates the set file (strict UTF-8 JSON). Throws <see cref="SealedSetException"/> on any problem.</summary>
    public static PlannerSealedSet Load(string path)
    {
        var (json, bytes) = SealedJson.ReadFile(path);
        return ParseCore(json, path, bytes);
    }

    /// <summary>Validates set JSON text. Throws <see cref="SealedSetException"/> on any problem.</summary>
    public static PlannerSealedSet Parse(string json, string source = "(memory)") => ParseCore(json, source, null);

    private static PlannerSealedSet ParseCore(string json, string source, byte[]? bytes)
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

        var items = new List<PlannerSealedItem>();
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
                if (texts.TryGetValue(norm, out var other)) errors.Add($"{item.Id}: the same text as {other} after normalization (texts must be unique)");
                else texts[norm] = item.Id;
                items.Add(item);
            }
            if (errors.Count == 0) Distribution(items, errors);
        }

        if (errors.Count > 0) throw new SealedSetException(source, errors);
        return new PlannerSealedSet(version, note, items, source, bytes);
    }

    private static void Distribution(List<PlannerSealedItem> items, List<string> errors)
    {
        if (items.Count != TotalItems) errors.Add($"root: the set must have exactly {TotalItems} items (has {items.Count})");
        foreach (var lang in PlannerSetWire.Languages)
        {
            var name = PlannerSetWire.Language(lang);
            var g = items.Where(i => i.Lang == lang).ToList();
            if (g.Count != ItemsPerLanguage) errors.Add($"root: {name} must have exactly {ItemsPerLanguage} items (has {g.Count})");
            foreach (var k in Enum.GetValues<TurnKind>())
            {
                var n = g.Count(i => i.ExpectedKind == k && !i.ExpectedClarifyingQuestion);
                if (n < MinPerKindPerLanguage) errors.Add($"root: {name} needs at least {MinPerKindPerLanguage} non-clarify '{ConversationWire.Kind(k)}' items (has {n})");
            }
            var clarify = g.Count(i => i.ExpectedClarifyingQuestion);
            if (clarify < MinPerCoreTrapPerLanguage) errors.Add($"root: {name} needs at least {MinPerCoreTrapPerLanguage} clarify items (has {clarify})");
            foreach (var t in CoreTraps)
            {
                var n = g.Count(i => i.Trap == t);
                if (n < MinPerCoreTrapPerLanguage) errors.Add($"root: {name} needs at least {MinPerCoreTrapPerLanguage} '{PlannerSetWire.Trap(t)}' items (has {n})");
            }
        }
    }

    private static PlannerSealedItem? ParseItem(JsonElement el, int index, List<string> errors)
    {
        if (el.ValueKind != JsonValueKind.Object) { errors.Add($"items[{index}]: must be an object"); return null; }
        var before = errors.Count;
        var id = SealedJson.Str(el, "id") ?? "";
        var at = id.Length > 0 ? id : $"items[{index}]";
        SealedJson.Keys(el, ItemKeys, [], at, errors);

        var langName = SealedJson.Str(el, "lang");
        var langOk = PlannerSetWire.TryParseLanguage(langName, out var lang);
        if (!langOk) errors.Add($"{at}: unknown lang '{langName}' (english|hindi|hinglish)");
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^pl-(en|hi|hg)-[0-9]{2}$"))
            errors.Add($"{at}: 'id' must look like pl-en-01 / pl-hi-01 / pl-hg-01");
        else if (langOk && id[3..5] != PlannerSetWire.LanguageCodeOf(lang))
            errors.Add($"{at}: the id prefix does not match lang '{langName}'");

        var text = SealedJson.Str(el, "text");
        if (!SealedJson.IsCleanLine(text, TextMax)) errors.Add($"{at}: 'text' must be a trimmed, single-spaced line of at most {TextMax} characters");
        else if (langOk) LanguageScript(text!, lang, at, errors);

        var trapName = SealedJson.Str(el, "trap");
        if (!PlannerSetWire.TryParseTrap(trapName, out var trap)) errors.Add($"{at}: unknown trap '{trapName}'");

        var context = ParseContext(el, at, errors);

        TurnKind kind = default;
        var clarify = false;
        var expectOk = false;
        if (!el.TryGetProperty("expect", out var ex) || ex.ValueKind != JsonValueKind.Object) errors.Add($"{at}: 'expect' must be an object");
        else
        {
            SealedJson.Keys(ex, ExpectKeys, [], $"{at}.expect", errors);
            var k = SealedJson.Str(ex, "kind");
            var kOk = ConversationWire.TryParseKind(k, out kind);
            if (!kOk) errors.Add($"{at}: unknown expect.kind '{k}' (reply|act|work|remember)");
            var c = SealedJson.Bool(ex, "clarifying_question");
            if (c is null) errors.Add($"{at}: expect.clarifying_question must be true or false");
            clarify = c ?? false;
            if (kOk && clarify && kind != TurnKind.Reply) errors.Add($"{at}: a clarifying question must be kind 'reply' (ConversationPlanValidator rule)");
            expectOk = kOk && c is not null;
        }

        var accept = new List<PlannerOutcome>();
        if (!el.TryGetProperty("accept_also", out var acc) || acc.ValueKind != JsonValueKind.Array) errors.Add($"{at}: 'accept_also' must be an array (may be empty)");
        else
            foreach (var x in acc.EnumerateArray())
            {
                var s = x.ValueKind == JsonValueKind.String ? x.GetString() : null;
                if (!PlannerSetWire.TryParseOutcome(s, out var o)) { errors.Add($"{at}: unknown outcome '{s}' in accept_also"); continue; }
                if (accept.Contains(o)) errors.Add($"{at}: accept_also lists '{s}' twice");
                else accept.Add(o);
            }

        if (expectOk)
        {
            var expected = clarify ? PlannerOutcome.Clarify : PlannerSetWire.FromKind(kind);
            if (accept.Contains(expected)) errors.Add($"{at}: accept_also repeats the expected outcome");
            // trap / label consistency (the definitions in the set's note)
            if (trap is PlannerTrap.ReportedSpeech or PlannerTrap.QuestionAboutCommand && accept.Contains(PlannerOutcome.Act))
                errors.Add($"{at}: an act is never equally right on reported speech or a question about a command");
            if (trap is PlannerTrap.ReportedSpeech or PlannerTrap.QuestionAboutCommand && kind is TurnKind.Act or TurnKind.Work)
                errors.Add($"{at}: reported speech / a question about a command is not an order (expect reply or remember)");
            if (trap == PlannerTrap.QuestionAboutCommand && (kind != TurnKind.Reply || clarify))
                errors.Add($"{at}: a question about a command expects a plain reply");
            if ((trap == PlannerTrap.Ambiguous) != clarify)
                errors.Add($"{at}: trap 'ambiguous' goes with expect.clarifying_question true and only with it");
        }

        if (errors.Count > before || !langOk || text is null || context is null) return null;
        return new PlannerSealedItem(id, lang, text, context, kind, clarify, accept, trap);
    }

    internal static void LanguageScript(string text, LanguageCode lang, string at, List<string> errors)
    {
        var deva = SealedWire.HasDevanagari(text);
        if (lang == LanguageCode.Hindi && !deva) errors.Add($"{at}: a hindi item must be written in Devanagari");
        if (lang is LanguageCode.English or LanguageCode.Hinglish && deva) errors.Add($"{at}: a {PlannerSetWire.Language(lang)} item must not contain Devanagari");
        if (lang is LanguageCode.English or LanguageCode.Hinglish && !SealedJson.HasLatinLetter(text)) errors.Add($"{at}: a {PlannerSetWire.Language(lang)} item must be in Roman script");
    }

    private static ConversationContext? ParseContext(JsonElement el, string at, List<string> errors)
    {
        if (!el.TryGetProperty("context", out var c)) { errors.Add($"{at}: 'context' is missing (use null for an empty situation)"); return null; }
        if (c.ValueKind == JsonValueKind.Null) return ConversationContext.Empty;
        if (c.ValueKind != JsonValueKind.Object) { errors.Add($"{at}: 'context' must be an object or null"); return null; }
        var before = errors.Count;
        SealedJson.Keys(c, ContextKeys, [], $"{at}.context", errors);

        var speaking = SealedJson.Bool(c, "speaking");
        if (speaking is null) errors.Add($"{at}: context.speaking must be true or false");

        string? pending = null;
        if (c.TryGetProperty("pending_question", out var p))
        {
            if (p.ValueKind == JsonValueKind.String)
            {
                pending = p.GetString();
                if (!SealedJson.IsCleanLine(pending, ConversationPrompt.PendingMax)) errors.Add($"{at}: context.pending_question must be a trimmed line of at most {ConversationPrompt.PendingMax} chars, or null");
            }
            else if (p.ValueKind != JsonValueKind.Null) errors.Add($"{at}: context.pending_question must be a string or null");
        }

        var recent = new List<RecentTurn>();
        if (!c.TryGetProperty("recent", out var rc) || rc.ValueKind != JsonValueKind.Array) errors.Add($"{at}: context.recent must be an array");
        else
            foreach (var line in rc.EnumerateArray())
            {
                if (line.ValueKind != JsonValueKind.Object) { errors.Add($"{at}: a recent line must be an object"); continue; }
                SealedJson.Keys(line, ["who", "text"], [], $"{at}.context.recent", errors);
                var who = SealedJson.Str(line, "who");
                var txt = SealedJson.Str(line, "text");
                if (who is not ("person" or "vaani") || !SealedJson.IsCleanLine(txt, ConversationPrompt.RecentTextMax))
                    errors.Add($"{at}: a recent line needs who person|vaani and a trimmed text of at most {ConversationPrompt.RecentTextMax} chars");
                else recent.Add(new RecentTurn(who, txt!));
            }
        if (recent.Count > ConversationPrompt.RecentMax) errors.Add($"{at}: at most {ConversationPrompt.RecentMax} recent lines (the prompt drops the rest)");

        var running = new List<RunningWork>();
        if (!c.TryGetProperty("running", out var rn) || rn.ValueKind != JsonValueKind.Array) errors.Add($"{at}: context.running must be an array");
        else
        {
            var rids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in rn.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object) { errors.Add($"{at}: a running item must be an object"); continue; }
                SealedJson.Keys(r, ["id", "title"], [], $"{at}.context.running", errors);
                var rid = SealedJson.Str(r, "id");
                var title = SealedJson.Str(r, "title");
                if (string.IsNullOrEmpty(rid) || rid.Any(char.IsWhiteSpace) || rid.Length > ConversationPrompt.IdMax) errors.Add($"{at}: a running item needs an id without spaces (<= {ConversationPrompt.IdMax} chars)");
                else if (!rids.Add(rid)) errors.Add($"{at}: running id '{rid}' appears twice");
                if (!SealedJson.IsCleanLine(title, ConversationPrompt.TitleMax)) errors.Add($"{at}: running '{rid}' needs a trimmed title of at most {ConversationPrompt.TitleMax} chars");
                if (!string.IsNullOrEmpty(rid) && !string.IsNullOrEmpty(title)) running.Add(new RunningWork(rid, title));
            }
            if (running.Count > ConversationPrompt.RunningMax) errors.Add($"{at}: at most {ConversationPrompt.RunningMax} running items");
        }

        var standing = new List<StandingInstruction>();
        if (!c.TryGetProperty("standing_instructions", out var si) || si.ValueKind != JsonValueKind.Array) errors.Add($"{at}: context.standing_instructions must be an array");
        else
        {
            var sids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in si.EnumerateArray())
            {
                if (s.ValueKind != JsonValueKind.Object) { errors.Add($"{at}: a standing instruction must be an object"); continue; }
                SealedJson.Keys(s, ["id", "text"], [], $"{at}.context.standing_instructions", errors);
                var sid = SealedJson.Str(s, "id");
                var txt = SealedJson.Str(s, "text");
                if (string.IsNullOrEmpty(sid) || sid.Any(char.IsWhiteSpace) || sid.Length > ConversationPlanValidator.InstructionIdMax) errors.Add($"{at}: a standing instruction needs an id without spaces");
                else if (!sids.Add(sid)) errors.Add($"{at}: standing instruction id '{sid}' appears twice");
                if (!SealedJson.IsCleanLine(txt, ConversationPrompt.InstructionTextMax)) errors.Add($"{at}: standing instruction '{sid}' needs a trimmed text of at most {ConversationPrompt.InstructionTextMax} chars");
                if (!string.IsNullOrEmpty(sid) && !string.IsNullOrEmpty(txt)) standing.Add(new StandingInstruction(sid, txt));
            }
            if (standing.Count > ConversationPrompt.InstructionsMax) errors.Add($"{at}: at most {ConversationPrompt.InstructionsMax} standing instructions");
        }

        if (errors.Count > before) return null;
        return new ConversationContext(recent, pending, running, standing, LanguageCode.Auto, speaking ?? false);
    }
}
