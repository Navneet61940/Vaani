// Port of the original screen-explain design: EXPLAIN_SYSTEM (19-31), promptFor (33-35), parseJson / slugId (55-60), validateSpec (62-94).
// Honest by construction: an anchor the screen does not contain is dropped and counted, never moved "close enough".
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VAANI.Brain.Screen;

public static class ScreenPrompts
{
    public const string ExplainSystem = """
You are Vaani, a screen companion. The person looks at a window and asks you to explain it, make notes on it, or draw a diagram of it.
You get the window's lines as text: "o<n> <text>" = a line read from the screen by OCR, "u<n> [Type] <name>" = a UI control, "[Document text] ..." = the document's own text.
You do NOT see the picture: never describe colours, photos or layout you cannot read. If the text is not enough, say so in "spoken".
Reply with ONE line of minified JSON only:
{"title":"<=50 chars","spoken":"1-2 short sentences to say aloud","items":[ ... up to 10 ... ]}
item types:
{"type":"note","anchor":"o12","text":"<=200 chars: explain that line"}   (anchor null = a general note about the whole window)
{"type":"highlight","anchor":"o5"}
{"type":"step","anchor":"u3","text":"<=100 chars"}                         (steps are numbered 1,2,3 in the order you give them)
{"type":"arrow","from":"o2","to":"o9","label":"<=30 chars"}
{"type":"diagram","title":"<=40 chars","nodes":[{"id":"a","label":"<=30 chars"}],"edges":[{"from":"a","to":"b","label":"<=20 chars"}]}   (at most one diagram, 3-10 nodes)
Rules: every anchor / from / to MUST be an id that appears in the window text - never invent one. Explain what the text really says; do not invent facts that are not in it.
A diagram shows the structure or flow of what the text says (steps, parts, cause and effect). Keep notes short and useful.
""";

    public static string PromptFor(string? request, ScreenLang lang, ScreenContext ctx) =>
        $"Language: {ScreenLanguage.ToWire(lang)}. {ScreenLanguage.LangRule(lang)}\nRequest: {ScreenContextTools.Clip(request, 400)}\n\nWindow text:\n{ScreenContextTools.ForModel(ctx)}\n\nAnswer:";
}

public static class ScreenSpecValidator
{
    private static readonly Regex Think = new(@"<think>[\s\S]*?</think>", RegexOptions.Compiled);
    private static readonly Regex Fence = new(@"```(?:json)?", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex NonSlug = new(@"[^A-Za-z0-9_-]", RegexOptions.Compiled);

    private static string Clip(string? s, int n) => ScreenContextTools.Clip(s, n);
    private static string SlugId(string? s) { var t = NonSlug.Replace(s ?? "", ""); return t.Length > 16 ? t[..16] : t; }

    /// <summary>Robust parse of a model answer (think tags, ``` fences, prose around the JSON); null when no JSON object. The caller disposes nothing: the element is cloned.</summary>
    public static JsonElement? ParseJson(string? raw)
    {
        var s = Fence.Replace(Think.Replace(raw ?? "", ""), "");
        var a = s.IndexOf('{'); var b = s.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try
        {
            using var doc = JsonDocument.Parse(s[a..(b + 1)]);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Raw model answer text -> validated spec, or null when it is not a JSON object with an items array.</summary>
    public static SpecValidation? Validate(string? rawModelAnswer, ScreenContext ctx, ScreenLang lang) =>
        ParseJson(rawModelAnswer) is { } j ? Validate(j, ctx, lang) : null;

    /// <summary>An object is used as is; a JSON string is parsed like text; anything else is not an answer.</summary>
    public static SpecValidation? Validate(JsonElement raw, ScreenContext ctx, ScreenLang lang)
    {
        JsonElement j;
        if (raw.ValueKind == JsonValueKind.Object) j = raw;
        else if (raw.ValueKind == JsonValueKind.String) { if (ParseJson(raw.GetString()) is not { } p) return null; j = p; }
        else return null;
        if (!ScreenContextTools.TryProp(j, "items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array) return null;

        var idx = ScreenContextTools.ItemIndex(ctx);
        var dropped = new List<DroppedItem>();
        var items = new List<ScreenSpecItem>();
        void Drop(string type, string why) => dropped.Add(new DroppedItem(type, why));
        var diagram = false;
        var n = 0;
        foreach (var it in itemsEl.EnumerateArray())
        {
            if (n++ >= 14) break;
            string type = it.ValueKind == JsonValueKind.Object && ScreenContextTools.TryProp(it, "type", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() ?? "" : "";
            if (!ScreenSpecTypes.All.Contains(type))
            {
                var label = it.ValueKind == JsonValueKind.Object && ScreenContextTools.TryProp(it, "type", out var t2) && t2.ValueKind != JsonValueKind.Null ? ScreenContextTools.StrOf(t2) : "?";
                Drop(label.Length > 0 ? label : "?", "unknown item type");
                continue;
            }
            if (type == ScreenSpecTypes.Diagram)
            {
                if (diagram) { Drop(type, "only one diagram"); continue; }
                var nodes = new List<DiagramNode>(); var seen = new HashSet<string>();
                foreach (var nd in ScreenContextTools.Many(it, "nodes"))
                {
                    var id = SlugId(ScreenContextTools.Str(nd, "id")); var lab = Clip(ScreenContextTools.Str(nd, "label"), 30);
                    if (id.Length > 0 && lab.Length > 0 && seen.Add(id)) nodes.Add(new DiagramNode(id, lab));
                }
                var uniq = nodes.Take(10).ToList(); var ids = uniq.Select(x => x.Id).ToHashSet();
                var edges = new List<DiagramEdge>();
                foreach (var e in ScreenContextTools.Many(it, "edges"))
                {
                    var f = SlugId(ScreenContextTools.Str(e, "from")); var t = SlugId(ScreenContextTools.Str(e, "to"));
                    if (ids.Contains(f) && ids.Contains(t) && f != t) edges.Add(new DiagramEdge(f, t, Clip(ScreenContextTools.Str(e, "label"), 20)));
                }
                if (uniq.Count < 2) { Drop(type, "a diagram needs at least 2 nodes"); continue; }
                diagram = true;
                items.Add(new SpecDiagram(Clip(ScreenContextTools.Str(it, "title"), 40), uniq, edges.Take(16).ToList()));
                continue;
            }
            if (type == ScreenSpecTypes.Arrow)
            {
                var from = ScreenContextTools.Str(it, "from"); var to = ScreenContextTools.Str(it, "to");
                if (!idx.TryGetValue(from, out var a) || !idx.TryGetValue(to, out var b))
                {
                    Drop(type, $"arrow anchor not on the screen ({Clip(from, 12)} -> {Clip(to, 12)})");
                    continue;
                }
                items.Add(new SpecArrow(a.Id, b.Id, Clip(ScreenContextTools.Str(it, "label"), 30)));
                continue;
            }
            string? anchor = ScreenContextTools.TryProp(it, "anchor", out var aEl) && aEl.ValueKind != JsonValueKind.Null ? ScreenContextTools.StrOf(aEl) : null;
            if (anchor is not null && !idx.ContainsKey(anchor)) { Drop(type, $"anchor {Clip(anchor, 12)} is not on the screen"); continue; }
            if (type == ScreenSpecTypes.Highlight)
            {
                if (string.IsNullOrEmpty(anchor)) { Drop(type, "a highlight needs an anchor"); continue; }
                items.Add(new SpecHighlight(anchor));
                continue;
            }
            var text = Clip(ScreenContextTools.Str(it, "text"), type == ScreenSpecTypes.Step ? 100 : 200);
            if (text.Length == 0) { Drop(type, "empty text"); continue; }
            if (type == ScreenSpecTypes.Step)
            {
                if (string.IsNullOrEmpty(anchor)) { Drop(type, "a step needs an anchor"); continue; }
                items.Add(new SpecStep(anchor, text));
            }
            else items.Add(new SpecNote(anchor, text));
        }

        var kept = items.Take(10).ToList();
        var title = Clip(ScreenContextTools.Str(j, "title"), 50);
        var spoken = Clip(ScreenContextTools.Str(j, "spoken"), 260);
        var texts = new List<string> { title, spoken };
        foreach (var i in kept)
        {
            switch (i)
            {
                case SpecNote nt: texts.Add(nt.Text); break;
                case SpecStep st: texts.Add(st.Text); break;
                case SpecArrow ar: texts.Add(ar.Label); break;
                case SpecDiagram dg:
                    texts.Add(dg.Title);
                    texts.AddRange(dg.Nodes.Select(x => x.Label));
                    texts.AddRange(dg.Edges.Select(x => x.Label));
                    break;
            }
        }
        var mismatch = texts.Count(t => t.Length > 0 && !ScreenLanguage.LangFits(t, lang));
        return new SpecValidation(new ScreenSpec(title, spoken, kept, lang, mismatch), dropped);
    }
}
