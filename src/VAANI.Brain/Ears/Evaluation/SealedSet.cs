// Brain-Ears SEALED evaluation set (A4c, 2026-12-12): typed loader with strict validation.
// The set measures the REAL model live (EarsEvaluator). Its sentences must never be pasted into prompts, few-shot examples or training data.
// A file that breaks any rule is rejected as a whole with a SealedSetException that lists every problem (item id + field), never half-loaded.
using System.Text.Json;
using VAANI.Brain.Ears;

namespace VAANI.Brain.Ears.Evaluation;

/// <summary>The language an item is written in. Mixed = code-switched (Roman and Devanagari, or English and Hindi words in one line).</summary>
public enum SealedLanguage { English, Hindi, Hinglish, Mixed }

/// <summary>What makes an item hard on purpose.</summary>
public enum SealedTrap { None, ReportedSpeech, PhoneCall, Tv, Garble, QuestionAboutCommand, Negation, ThirdParty, CutOff }

/// <summary>A sealed file that cannot be used. <see cref="Errors"/> holds every problem found, each naming the item and field.</summary>
public sealed class SealedSetException : Exception
{
    public SealedSetException(string source, IReadOnlyList<string> errors, Exception? inner = null)
        : base(BuildMessage(source, errors), inner)
    {
        SetSource = source;
        Errors = errors;
    }

    /// <summary>The file path (or "(memory)") the set was read from.</summary>
    public string SetSource { get; }

    public IReadOnlyList<string> Errors { get; }

    private static string BuildMessage(string source, IReadOnlyList<string> errors)
    {
        var shown = errors.Take(25).ToList();
        var more = errors.Count > shown.Count ? $"\n  ... and {errors.Count - shown.Count} more" : "";
        return $"sealed set '{source}' is not usable ({errors.Count} problem{(errors.Count == 1 ? "" : "s")}):\n  " + string.Join("\n  ", shown) + more;
    }
}

/// <summary>Wire names of the sealed-set enums (snake_case, as in the JSON file).</summary>
public static class SealedWire
{
    private static readonly string[] LanguageNames = ["english", "hindi", "hinglish", "mixed"];
    private static readonly string[] TrapNames =
        ["none", "reported_speech", "phone_call", "tv", "garble", "question_about_command", "negation", "third_party", "cut_off"];
    private static readonly string[] ViaNames = ["unknown", "follow-up", "wake", "button"];

    public static string Language(SealedLanguage l) => LanguageNames[(int)l];
    public static string Trap(SealedTrap t) => TrapNames[(int)t];

    public static bool TryParseLanguage(string? s, out SealedLanguage l)
    {
        var i = s is null ? -1 : Array.IndexOf(LanguageNames, s);
        l = i >= 0 ? (SealedLanguage)i : default;
        return i >= 0;
    }

    public static bool TryParseTrap(string? s, out SealedTrap t)
    {
        var i = s is null ? -1 : Array.IndexOf(TrapNames, s);
        t = i >= 0 ? (SealedTrap)i : default;
        return i >= 0;
    }

    /// <summary>Strict: only the four wire names (EarsWire.ParseVia maps anything unknown to Unknown, which would hide a typo here).</summary>
    public static bool TryParseVia(string? s, out EarsVia via)
    {
        via = EarsVia.Unknown;
        if (s is null || Array.IndexOf(ViaNames, s) < 0) return false;
        via = EarsWire.ParseVia(s);
        return true;
    }

    public static IReadOnlyList<SealedLanguage> AllLanguages { get; } = Enum.GetValues<SealedLanguage>();
    public static IReadOnlyList<SealedTrap> AllTraps { get; } = Enum.GetValues<SealedTrap>();

    /// <summary>True when the text contains at least one Devanagari letter / sign (U+0900..U+097F, U+A8E0..U+A8FF).</summary>
    public static bool HasDevanagari(string? s) => s is not null && s.Any(c => c is >= 'ऀ' and <= 'ॿ' or >= '꣠' and <= 'ꣿ');
}

/// <summary>The situation the sentence was spoken in.</summary>
public sealed record SealedSituation(EarsVia Via, bool Explicit, bool Speaking, IReadOnlyList<RunningTask> Running, string? Pending, IReadOnlyList<RecentLine> Recent);

/// <summary>One sealed item: a sentence, its situation and the expected understanding.</summary>
public sealed record SealedItem(
    string Id,
    SealedLanguage Lang,
    string Text,
    SealedSituation Situation,
    EarsAddressed ExpectedAddressed,
    EarsAct ExpectedAct,
    string? ExpectedTarget,
    IReadOnlyList<EarsAct> AcceptAlso,
    SealedTrap Trap)
{
    /// <summary>The raw voice input for this item (no language hint and no ASR confidence: the model must judge the sentence itself).</summary>
    public EarsInput ToInput() => new()
    {
        Text = Text,
        Via = Situation.Via,
        Explicit = Situation.Explicit,
        Speaking = Situation.Speaking,
        Running = Situation.Running,
        Pending = Situation.Pending,
        Recent = Situation.Recent,
        Language = null,
        AsrConfidence = null,
    };

    /// <summary>True when <paramref name="act"/> is the expected act or one of the equally right alternatives.</summary>
    public bool Accepts(EarsAct act) => act == ExpectedAct || AcceptAlso.Contains(act);
}

/// <summary>A loaded, validated sealed set.</summary>
public sealed class SealedSet
{
    public const int TextMax = EarsContext.SentenceMax;

    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 16, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow };
    private static readonly HashSet<string> RootKeys = ["version", "note", "items"];
    private static readonly HashSet<string> ItemKeys = ["id", "lang", "text", "situation", "expect", "acceptAlso", "trap"];
    private static readonly HashSet<string> SituationKeys = ["via", "explicit", "speaking", "running", "pending", "recent"];
    private static readonly HashSet<string> ExpectKeys = ["addressed", "act", "target"];

    private SealedSet(string version, string note, IReadOnlyList<SealedItem> items, string source)
    {
        Version = version;
        Note = note;
        Items = items;
        Source = source;
    }

    public string Version { get; }
    public string Note { get; }
    public IReadOnlyList<SealedItem> Items { get; }

    /// <summary>The file path, or "(memory)" for <see cref="Parse"/>.</summary>
    public string Source { get; }

    /// <summary>Reads and validates a sealed set file (UTF-8 JSON). Throws <see cref="SealedSetException"/> on any problem.</summary>
    public static SealedSet Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new SealedSetException("(no path)", ["the path is empty"]);
        string json;
        try
        {
            var bytes = File.ReadAllBytes(path);
            json = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (Exception e) when (e is not System.Text.DecoderFallbackException && (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException))
        {
            throw new SealedSetException(path, [$"cannot read the file: {e.Message}"], e);
        }
        catch (System.Text.DecoderFallbackException e)
        {
            throw new SealedSetException(path, ["the file is not valid UTF-8"], e);
        }
        return Parse(json, path);
    }

    /// <summary>Validates sealed-set JSON text. Throws <see cref="SealedSetException"/> on any problem.</summary>
    public static SealedSet Parse(string json, string source = "(memory)")
    {
        if (string.IsNullOrWhiteSpace(json)) throw new SealedSetException(source, ["the file is empty"]);
        if (json[0] == '\uFEFF') json = json[1..];
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, JsonOptions); }
        catch (JsonException e) { throw new SealedSetException(source, [$"not valid JSON: {e.Message}"], e); }

        using (doc)
        {
            var errors = new List<string>();
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new SealedSetException(source, ["the root must be a JSON object"]);
            UnknownKeys(root, RootKeys, "root", errors);

            var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (version.Trim().Length == 0) errors.Add("root: 'version' must be a non-empty string");
            var note = root.TryGetProperty("note", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";

            var items = new List<SealedItem>();
            if (!root.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array)
                errors.Add("root: 'items' must be an array");
            else
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                var texts = new Dictionary<string, string>(StringComparer.Ordinal);
                var index = 0;
                foreach (var el in arr.EnumerateArray())
                {
                    var item = ParseItem(el, index, errors);
                    index++;
                    if (item is null) continue;
                    if (!ids.Add(item.Id)) errors.Add($"{item.Id}: duplicate id");
                    if (texts.TryGetValue(item.Text, out var other)) errors.Add($"{item.Id}: the same text as {other} (texts must be unique)");
                    else texts[item.Text] = item.Id;
                    items.Add(item);
                }
                if (index == 0) errors.Add("root: 'items' is empty");
            }

            if (errors.Count > 0) throw new SealedSetException(source, errors);
            return new SealedSet(version, note, items, source);
        }
    }

    private static SealedItem? ParseItem(JsonElement el, int index, List<string> errors)
    {
        if (el.ValueKind != JsonValueKind.Object) { errors.Add($"items[{index}]: must be an object"); return null; }
        var before = errors.Count;

        var id = el.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : "";
        var at = id.Length > 0 ? id : $"items[{index}]";
        if (id.Length == 0 || id.Any(char.IsWhiteSpace)) errors.Add($"{at}: 'id' must be a non-empty string without spaces");
        UnknownKeys(el, ItemKeys, at, errors);

        var langName = Str(el, "lang");
        if (!SealedWire.TryParseLanguage(langName, out var lang)) errors.Add($"{at}: unknown lang '{langName}' (english|hindi|hinglish|mixed)");

        var text = Str(el, "text");
        if (text is null || text.Trim().Length == 0) errors.Add($"{at}: 'text' must be a non-empty string");
        else
        {
            if (text != EarsText.Clip(text, TextMax))
                errors.Add($"{at}: 'text' must be trimmed, single-spaced and at most {TextMax} characters (the ears clip it otherwise)");
            if (lang == SealedLanguage.Hindi && !SealedWire.HasDevanagari(text)) errors.Add($"{at}: a hindi item must be written in Devanagari");
            if (lang is SealedLanguage.Hinglish or SealedLanguage.English && SealedWire.HasDevanagari(text))
                errors.Add($"{at}: a {SealedWire.Language(lang)} item must not contain Devanagari");
        }

        var trapName = Str(el, "trap");
        if (!SealedWire.TryParseTrap(trapName, out var trap)) errors.Add($"{at}: unknown trap '{trapName}'");

        var situation = ParseSituation(el, at, errors);

        EarsAddressed addressed = default;
        EarsAct act = default;
        string? target = null;
        var actOk = false;
        if (!el.TryGetProperty("expect", out var ex) || ex.ValueKind != JsonValueKind.Object) errors.Add($"{at}: 'expect' must be an object");
        else
        {
            UnknownKeys(ex, ExpectKeys, $"{at}.expect", errors);
            var a = Str(ex, "addressed");
            if (!EarsWire.TryParseAddressed(a, out addressed)) errors.Add($"{at}: unknown expect.addressed '{a}' (yes|no|unsure)");
            var actName = Str(ex, "act");
            actOk = EarsWire.TryParseAct(actName, out act);
            if (!actOk) errors.Add($"{at}: unknown expect.act '{actName}'");
            if (ex.TryGetProperty("target", out var t))
            {
                if (t.ValueKind == JsonValueKind.String) target = t.GetString();
                else if (t.ValueKind != JsonValueKind.Null) errors.Add($"{at}: expect.target must be a string or null");
            }
            else errors.Add($"{at}: expect.target is missing (use null)");
        }

        var acceptAlso = new List<EarsAct>();
        if (el.TryGetProperty("acceptAlso", out var acc))
        {
            if (acc.ValueKind != JsonValueKind.Array) errors.Add($"{at}: 'acceptAlso' must be an array of acts");
            else
                foreach (var x in acc.EnumerateArray())
                {
                    var s = x.ValueKind == JsonValueKind.String ? x.GetString() : null;
                    if (!EarsWire.TryParseAct(s, out var alt)) { errors.Add($"{at}: unknown act '{s}' in acceptAlso"); continue; }
                    if (actOk && alt == act) errors.Add($"{at}: acceptAlso repeats the expected act '{s}'");
                    else if (EarsWire.IsControl(alt)) errors.Add($"{at}: acceptAlso must not contain a control act ('{s}'): a stop is never 'equally right'");
                    else if (alt == EarsAct.NotForMe) errors.Add($"{at}: acceptAlso must not contain not_for_me (it changes 'addressed')");
                    else if (acceptAlso.Contains(alt)) errors.Add($"{at}: acceptAlso lists '{s}' twice");
                    else acceptAlso.Add(alt);
                }
        }

        // label consistency (the definitions in the set's note)
        if (actOk && situation is not null)
        {
            var runningIds = situation.Running.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            if (act == EarsAct.CancelOne)
            {
                if (string.IsNullOrEmpty(target)) errors.Add($"{at}: cancel_one needs expect.target");
                else if (!runningIds.Contains(target)) errors.Add($"{at}: cancel_one target '{target}' is not in situation.running");
            }
            else if (target is not null) errors.Add($"{at}: expect.target must be null for {EarsWire.Act(act)}");
            if (act == EarsAct.AnswerPending && situation.Pending is null) errors.Add($"{at}: answer_pending needs situation.pending");
            if (acceptAlso.Contains(EarsAct.AnswerPending) && situation.Pending is null) errors.Add($"{at}: acceptAlso answer_pending needs situation.pending");
            if ((act == EarsAct.NotForMe) != (addressed == EarsAddressed.No))
                errors.Add($"{at}: not_for_me goes with addressed 'no' and only with it");
            if (act == EarsAct.NotForMe && (situation.Explicit || situation.Via == EarsVia.Button))
                errors.Add($"{at}: not_for_me cannot be explicit (her name or the mic button means the sentence is for her)");
        }

        if (errors.Count > before || situation is null || text is null) return null;
        return new SealedItem(id, lang, text, situation, addressed, act, target, acceptAlso, trap);
    }

    private static SealedSituation? ParseSituation(JsonElement el, string at, List<string> errors)
    {
        if (!el.TryGetProperty("situation", out var s) || s.ValueKind != JsonValueKind.Object) { errors.Add($"{at}: 'situation' must be an object"); return null; }
        var before = errors.Count;
        UnknownKeys(s, SituationKeys, $"{at}.situation", errors);

        var viaName = Str(s, "via");
        if (!SealedWire.TryParseVia(viaName, out var via)) errors.Add($"{at}: unknown situation.via '{viaName}' (wake|button|follow-up|unknown)");
        var isExplicit = Bool(s, "explicit", at, errors);
        var speaking = Bool(s, "speaking", at, errors);

        var running = new List<RunningTask>();
        if (!s.TryGetProperty("running", out var r) || r.ValueKind != JsonValueKind.Array) errors.Add($"{at}: situation.running must be an array (may be empty)");
        else
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in r.EnumerateArray())
            {
                var tid = t.ValueKind == JsonValueKind.Object ? Str(t, "id") : null;
                var title = t.ValueKind == JsonValueKind.Object ? Str(t, "title") : null;
                if (string.IsNullOrEmpty(tid) || tid.Any(char.IsWhiteSpace) || tid.Length > EarsContext.IdMax)
                    errors.Add($"{at}: a running task needs an 'id' (no spaces, at most {EarsContext.IdMax} chars)");
                else if (!ids.Add(tid)) errors.Add($"{at}: running id '{tid}' appears twice");
                if (string.IsNullOrWhiteSpace(title) || title != EarsText.Clip(title, EarsContext.TitleMax))
                    errors.Add($"{at}: running task '{tid}' needs a trimmed, single-spaced 'title' of at most {EarsContext.TitleMax} chars");
                if (!string.IsNullOrEmpty(tid) && !string.IsNullOrEmpty(title)) running.Add(new RunningTask(tid, title));
            }
            if (running.Count > EarsContext.RunningMax) errors.Add($"{at}: at most {EarsContext.RunningMax} running tasks (the ears drop the rest)");
        }

        string? pending = null;
        if (!s.TryGetProperty("pending", out var p)) errors.Add($"{at}: situation.pending is missing (use null)");
        else if (p.ValueKind == JsonValueKind.String)
        {
            pending = p.GetString();
            if (string.IsNullOrWhiteSpace(pending) || pending != EarsText.Clip(pending, EarsContext.PendingMax))
                errors.Add($"{at}: situation.pending must be a trimmed, single-spaced question of at most {EarsContext.PendingMax} chars, or null");
        }
        else if (p.ValueKind != JsonValueKind.Null) errors.Add($"{at}: situation.pending must be a string or null");

        var recent = new List<RecentLine>();
        if (s.TryGetProperty("recent", out var rc))
        {
            if (rc.ValueKind != JsonValueKind.Array) errors.Add($"{at}: situation.recent must be an array");
            else
                foreach (var line in rc.EnumerateArray())
                {
                    var who = line.ValueKind == JsonValueKind.Object ? Str(line, "who") : null;
                    var txt = line.ValueKind == JsonValueKind.Object ? Str(line, "text") : null;
                    if (who is not ("person" or "assistant") || string.IsNullOrWhiteSpace(txt)) errors.Add($"{at}: a recent line needs who person|assistant and a text");
                    else recent.Add(new RecentLine(who, txt));
                }
        }

        return errors.Count > before ? null : new SealedSituation(via, isExplicit, speaking, running, pending, recent);
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement obj, string name, string at, List<string> errors)
    {
        if (obj.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) return v.GetBoolean();
        errors.Add($"{at}: situation.{name} must be true or false");
        return false;
    }

    private static void UnknownKeys(JsonElement obj, HashSet<string> allowed, string at, List<string> errors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in obj.EnumerateObject())
        {
            if (!allowed.Contains(p.Name)) errors.Add($"{at}: unknown key '{p.Name}'");
            else if (!seen.Add(p.Name)) errors.Add($"{at}: key '{p.Name}' appears twice");
        }
    }
}
