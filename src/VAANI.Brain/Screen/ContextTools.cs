// Port of the original screen-context design: normalizeContext (lines 12-32), contextForModel (44-52), itemIndex (53).
// readScreenContext (PowerShell) is intentionally NOT ported: a native IScreenContextSource supplies the window + items.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VAANI.Brain.Screen;

public static class ScreenContextTools
{
    private static readonly Regex Ws = new(@"\s+", RegexOptions.Compiled);

    /// <summary>JS clip: String(s ?? ''), whitespace collapsed, trimmed, cut to n UTF-16 units.</summary>
    public static string Clip(string? s, int n)
    {
        var t = Ws.Replace(s ?? "", " ").Trim();
        return t.Length > n ? t[..n] : t;
    }

    // ---- JSON helpers mirroring the JS coercions ----
    internal static bool TryProp(JsonElement o, string name, out JsonElement v)
    {
        v = default;
        return o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out v);
    }

    /// <summary>JS String(x ?? ''): null / missing -> "".</summary>
    internal static string Str(JsonElement o, string name)
    {
        if (!TryProp(o, name, out var v)) return "";
        return StrOf(v);
    }

    internal static string StrOf(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => NumStr(v.GetDouble()),
        _ => "",   // deliberate deviation from JS String(x): an object / array is never turned into "[object Object]" text
    };

    private static string NumStr(double d) =>
        d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>JS num(): Number(v) finite -> Math.round, else null (missing = NaN = null; explicit null = 0).</summary>
    internal static double? Num(JsonElement o, string name)
    {
        if (!TryProp(o, name, out var v)) return null;
        double d;
        switch (v.ValueKind)
        {
            case JsonValueKind.Number: d = v.GetDouble(); break;
            case JsonValueKind.Null: d = 0; break;
            case JsonValueKind.True: d = 1; break;
            case JsonValueKind.False: d = 0; break;
            case JsonValueKind.String:
                var s = (v.GetString() ?? "").Trim();
                if (s.Length == 0) d = 0;
                else if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return null;
                break;
            default: return null;
        }
        return double.IsFinite(d) ? Math.Floor(d + 0.5) : null;
    }

    /// <summary>JS box(): a positive-size integer rectangle or null.</summary>
    internal static ScreenRect? Box(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        var x = Num(o, "x"); var y = Num(o, "y"); var w = Num(o, "w"); var h = Num(o, "h");
        return x is not null && y is not null && w > 0 && h > 0 ? new ScreenRect(x.Value, y.Value, w.Value, h.Value) : null;
    }

    /// <summary>JS [].concat(x ?? []): an array's elements, a single non-null value as one element, nothing for null / missing.</summary>
    internal static IEnumerable<JsonElement> Many(JsonElement o, string name)
    {
        if (!TryProp(o, name, out var v)) yield break;
        if (v.ValueKind == JsonValueKind.Array) { foreach (var e in v.EnumerateArray()) yield return e; }
        else if (v.ValueKind != JsonValueKind.Null) yield return v;
    }

    private static int Count(JsonElement o, string name) =>
        TryProp(o, name, out var v) && v.ValueKind == JsonValueKind.Array ? v.GetArrayLength() : 0;

    private static bool Truthy(JsonElement o, string name)
    {
        if (!TryProp(o, name, out var v)) return false;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => (v.GetString() ?? "").Length > 0,
            JsonValueKind.Number => v.GetDouble() != 0,
            JsonValueKind.Object or JsonValueKind.Array => true,
            _ => false,
        };
    }

    /// <summary>Raw script JSON (a string holding JSON) -> context; invalid JSON is an honest failure.</summary>
    public static ScreenContext Normalize(string rawJson, int maxItems = 260)
    {
        try { using var doc = JsonDocument.Parse(rawJson ?? ""); return Normalize(doc.RootElement, maxItems); }
        catch (JsonException) { return ScreenContext.Failure("the screen reading was not valid JSON"); }
    }

    /// <summary>normalizeContext(raw, { maxItems }) - pure.</summary>
    public static ScreenContext Normalize(JsonElement raw, int maxItems = 260)
    {
        if (raw.ValueKind != JsonValueKind.Object || !TryProp(raw, "ok", out var ok) || ok.ValueKind != JsonValueKind.True)
        {
            var err = raw.ValueKind == JsonValueKind.Object && TryProp(raw, "error", out var e) && e.ValueKind != JsonValueKind.Null
                ? StrOf(e) : "the screen could not be read";
            return ScreenContext.Failure(err);
        }
        TryProp(raw, "window", out var winEl);
        var win = Box(winEl);
        if (win is null) return ScreenContext.Failure("the window has no usable size");

        var notes = new List<string>();
        var items = new List<ScreenItem>();
        var i = 0;
        foreach (var l in Many(raw, "ocr"))
        {
            i++;
            var b = Box(l); var t = Clip(Str(l, "text"), 240);
            if (b is null || t.Length == 0) continue;
            var words = new List<ScreenWord>();
            foreach (var w in Many(l, "words"))
            {
                var wb = Box(w);
                if (wb is not null) words.Add(new ScreenWord(Clip(Str(w, "t"), 60), wb));
            }
            items.Add(new ScreenItem($"o{i}", t, b, "text", ScreenItem.SrcOcr, words));
        }
        foreach (var u in Many(raw, "uia"))
        {
            var b = Box(u); var t = Clip(Str(u, "name"), 140);
            var type = Str(u, "type");
            if (b is not null && (t.Length > 0 || type == "Edit"))
            {
                // JS: id `u${u.id}` and kind String(u.type ?? 'control'); a missing id stays "uundefined" as in the legacy script contract
                var id = TryProp(u, "id", out var idEl) && idEl.ValueKind != JsonValueKind.Null ? StrOf(idEl) : "undefined";
                var hasType = TryProp(u, "type", out var te) && te.ValueKind != JsonValueKind.Null;
                items.Add(new ScreenItem($"u{id}", t, b, hasType ? type : "control", ScreenItem.SrcUia));
            }
        }
        if (Truthy(raw, "uiaTruncated")) notes.Add("the control list was cut at its limit");
        if (Truthy(raw, "ocrError")) notes.Add($"OCR unavailable: {Clip(Str(raw, "ocrError"), 160)}");
        if (Truthy(raw, "uiaError")) notes.Add($"UI Automation error: {Clip(Str(raw, "uiaError"), 160)}");
        if (Count(raw, "ocr") == 0 && Count(raw, "uia") == 0) notes.Add("nothing readable was found in this window");

        var screen = TryProp(winEl, "screen", out var scr) ? Box(scr) : null;
        var docs = new List<ScreenDocText>();
        foreach (var d in Many(raw, "docText"))
        {
            var text = Clip(Str(d, "text"), 1500);
            if (text.Length == 0) continue;
            docs.Add(new ScreenDocText(Str(d, "type"), Clip(Str(d, "name"), 100), text, Box(d)));
            if (docs.Count == 4) break;
        }
        int? ms = Num(raw, "ms") is { } m ? (int)Math.Clamp(m, int.MinValue, int.MaxValue) : null;
        string? OptStr(string n) => TryProp(raw, n, out var v) && v.ValueKind != JsonValueKind.Null ? StrOf(v) : null;

        return new ScreenContext(
            new ScreenWindow(Clip(Str(winEl, "title"), 200), Clip(Str(winEl, "process"), 60), win),
            items.Take(Math.Max(0, maxItems)).ToList())
        {
            Screen = screen ?? new ScreenRect(0, 0, 1920, 1080),
            DocText = docs,
            OcrLang = OptStr("ocrLang"),
            CaptureBy = OptStr("captureBy"),
            Notes = notes,
            Ms = ms,
        };
    }

    /// <summary>Numbered, compact text for the model: window line, OCR lines + controls (each with its id), then document / edit text.</summary>
    public static string ForModel(ScreenContext? ctx, int maxChars = 6000)
    {
        if (ctx is null || !ctx.Ok) return "";
        var w = ctx.Window.Rect;
        var lines = new List<string> { $"window: {ctx.Window.Title} ({ctx.Window.App}) {Px(w.W)}x{Px(w.H)}" };
        foreach (var it in ctx.Items) lines.Add($"{it.Id} {(it.IsUia ? $"[{it.Kind}] " : "")}{it.Text}");
        foreach (var d in ctx.DocText) lines.Add($"[{d.Type} text] {(d.Text.Length > 900 ? d.Text[..900] : d.Text)}");
        var s = string.Join("\n", lines);
        if (s.Length > maxChars) s = s[..maxChars] + "\n[cut]";
        return s;
    }

    private static string Px(double v) => ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);

    /// <summary>id -> item (a later duplicate id wins, like the JS Map).</summary>
    public static IReadOnlyDictionary<string, ScreenItem> ItemIndex(ScreenContext? ctx)
    {
        var map = new Dictionary<string, ScreenItem>(StringComparer.Ordinal);
        if (ctx is not null) foreach (var it in ctx.Items) map[it.Id] = it;
        return map;
    }
}
