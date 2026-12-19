// Pure, testable logic of the screen source: window pick, sensitive-window gate, locked-session decision, bounds maths,
// redaction, OCR dedup, UIA + OCR merge into the Brain's ScreenContext.
// Ported from the original design tools/screen/screen-context.ps1 (pick loop lines 38-52, keep list 58, UIA filters 66-82, OCR shift 102-114)
// and core/screen-context.mjs normalizeContext (lines 16-32). Coordinates: physical screen pixels.
using System.Text.RegularExpressions;
using VAANI.Brain.Screen;

namespace VAANI.Native.Screen;

public enum CaptureStrategy { Screen, WindowPrint, Refuse }

public static class CapturePolicy
{
    /// <summary>
    /// Locked / secure desktop detection result -> capture plan. Input desktop other than "Default" (or not openable) means the
    /// user's desktop is not the one receiving input (lock screen, UAC): CopyFromScreen would return the wrong pixels or throw
    /// "The handle is invalid", so the window's own rendering (PrintWindow) is used and the context says so.
    /// </summary>
    public static CaptureStrategy Decide(string? inputDesktopName, bool inputDesktopOpenable, string? targetProcess)
    {
        if (targetProcess is not null && ScreenText.Eq(targetProcess, "LogonUI")) return CaptureStrategy.Refuse;
        if (!inputDesktopOpenable) return CaptureStrategy.WindowPrint;
        return string.Equals(inputDesktopName, "Default", StringComparison.OrdinalIgnoreCase) ? CaptureStrategy.Screen : CaptureStrategy.WindowPrint;
    }

    public static string SessionState(string? inputDesktopName, bool openable) =>
        !openable ? "locked-or-secure-desktop (input desktop not accessible)" :
        string.Equals(inputDesktopName, "Default", StringComparison.OrdinalIgnoreCase) ? "interactive" : $"desktop '{inputDesktopName}'";

    /// <summary>CopyFromScreen of a locked / disconnected session can succeed and return only black pixels; that is not a capture.</summary>
    public static bool IsBlank(ReadOnlySpan<byte> bgra, int stride, int w, int h)
    {
        if (w <= 0 || h <= 0) return true;
        int stepY = Math.Max(1, h / 48), stepX = Math.Max(1, w / 48);
        for (int y = 0; y < h; y += stepY)
            for (int x = 0; x < w; x += stepX)
            {
                int o = y * stride + x * 4;
                if (o + 2 < bgra.Length && (bgra[o] | bgra[o + 1] | bgra[o + 2]) != 0) return false;
            }
        return true;
    }
}

public static class ScreenText
{
    public static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static readonly Regex Ws = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex Ctl = new(@"[\x00-\x1F]", RegexOptions.Compiled);
    public static string Clip(string? s, int n) { var t = Ws.Replace(s ?? "", " ").Trim(); return t.Length > n ? t[..n] : t; }
    public static string NoCtl(string? s) => Ctl.Replace(s ?? "", " ");
}

public static class WindowPicker
{
    /// <summary>First candidate in z-order that is a real, visible, titled, large-enough window not on the skip list (PS1 lines 38-52).</summary>
    public static WindowCandidate? Pick(IEnumerable<WindowCandidate> zOrder, ScreenReadOptions o)
    {
        foreach (var c in zOrder)
        {
            if (!c.Visible || c.Iconic || c.ToolWindow || c.NoActivate || c.Transparent || c.Cloaked) continue;
            if (string.IsNullOrEmpty(c.Title) || c.W < o.MinWindowWidth || c.H < o.MinWindowHeight) continue;
            if (o.SkipProcesses.Contains(c.Process)) continue;
            return c;
        }
        return null;
    }

    public static bool IsSensitive(string title, string process, ScreenReadOptions o) =>
        o.SensitiveProcesses.Contains(process) ||
        o.SensitiveTitleFragments.Any(f => title.Contains(f, StringComparison.OrdinalIgnoreCase));
}

public static class BoundsMath
{
    /// <summary>The window rectangle intersected with the virtual screen; null when nothing is on screen.</summary>
    public static ScreenRect? ClipToScreen(ScreenRect win, ScreenRect screen)
    {
        double x0 = Math.Max(win.X, screen.X), y0 = Math.Max(win.Y, screen.Y);
        double x1 = Math.Min(win.X + win.W, screen.X + screen.W), y1 = Math.Min(win.Y + win.H, screen.Y + screen.H);
        return x1 - x0 > 0 && y1 - y0 > 0 ? new ScreenRect(x0, y0, x1 - x0, y1 - y0) : null;
    }

    /// <summary>An OCR box measured in image pixels -> physical screen pixels (image origin + optional downscale factor the image went through).</summary>
    public static ScreenRect ImageToScreen(double x, double y, double w, double h, double originX, double originY, double scale = 1.0)
    {
        double s = scale <= 0 ? 1.0 : scale;
        return new ScreenRect(Math.Round(x / s + originX), Math.Round(y / s + originY), Math.Round(w / s), Math.Round(h / s));
    }

    public static double Area(ScreenRect r) => Math.Max(0, r.W) * Math.Max(0, r.H);

    public static double IntersectionArea(ScreenRect a, ScreenRect b)
    {
        double x0 = Math.Max(a.X, b.X), y0 = Math.Max(a.Y, b.Y), x1 = Math.Min(a.X + a.W, b.X + b.W), y1 = Math.Min(a.Y + a.H, b.Y + b.H);
        return x1 > x0 && y1 > y0 ? (x1 - x0) * (y1 - y0) : 0;
    }

    public static ScreenRect Union(IEnumerable<ScreenRect> rs)
    {
        double minx = double.MaxValue, miny = double.MaxValue, maxx = double.MinValue, maxy = double.MinValue;
        foreach (var r in rs) { minx = Math.Min(minx, r.X); miny = Math.Min(miny, r.Y); maxx = Math.Max(maxx, r.X + r.W); maxy = Math.Max(maxy, r.Y + r.H); }
        return new ScreenRect(minx, miny, maxx - minx, maxy - miny);
    }
}

public static class OcrLineMerge
{
    /// <summary>Lines from several OCR engines (en + hi): overlapping lines (IoU > 0.5) are one line; the one with more letters wins.</summary>
    public static List<(ScreenRect Rect, string Text, List<ScreenWord> Words)> Dedup(IEnumerable<(ScreenRect Rect, string Text, List<ScreenWord> Words)> lines)
    {
        var kept = new List<(ScreenRect Rect, string Text, List<ScreenWord> Words)>();
        foreach (var l in lines)
        {
            int dup = -1;
            for (int i = 0; i < kept.Count && dup < 0; i++)
            {
                double inter = BoundsMath.IntersectionArea(kept[i].Rect, l.Rect);
                double uni = BoundsMath.Area(kept[i].Rect) + BoundsMath.Area(l.Rect) - inter;
                if (uni > 0 && inter / uni > 0.5) dup = i;
            }
            if (dup < 0) kept.Add(l);
            else if (Letters(l.Text) > Letters(kept[dup].Text)) kept[dup] = l;
        }
        return kept;
    }
    private static int Letters(string s) => s.Count(char.IsLetter);
}

public sealed record MergeInput(
    ScreenWindow Window, ScreenRect Screen, IReadOnlyList<RawUiaElement> Uia, bool UiaTruncated, IReadOnlyList<RawDoc> Docs,
    IReadOnlyList<(ScreenRect Rect, string Text, List<ScreenWord> Words)> OcrLines,
    string? OcrLang, string? CaptureBy, string? OcrError, string? UiaError, IReadOnlyList<string> ExtraNotes, int Ms);

public sealed record MergeResult(ScreenContext Context, int RedactedFields, int RedactedOcrLines);

public static class ScreenMerger
{
    public const string RedactedText = "[redacted]";
    private static readonly HashSet<string> Keep = new(StringComparer.Ordinal)
    {
        "Button", "Edit", "Text", "Hyperlink", "MenuItem", "TabItem", "ListItem", "CheckBox", "RadioButton", "ComboBox",
        "Document", "Header", "HeaderItem", "TreeItem", "DataItem", "Image",
    };
    public static bool IsKeptControlType(string t) => Keep.Contains(t);

    /// <summary>Merge. Password fields are never read: their item text is "[redacted]", their text is not copied, OCR lines drawn over them are dropped; both counted in Notes.</summary>
    public static MergeResult Merge(MergeInput m, ScreenReadOptions o)
    {
        if (m.Window.Rect.W <= 0 || m.Window.Rect.H <= 0) return new(ScreenContext.Failure("the window has no usable size"), 0, 0);
        var notes = new List<string>(m.ExtraNotes);
        var items = new List<ScreenItem>();

        // Password rectangles come from the full UIA list (also the filtered-out ones: an unnamed password Edit still hides its dots).
        var secret = m.Uia.Where(u => u.IsPassword && u.W > 2 && u.H > 2).Select(u => new ScreenRect(u.X, u.Y, u.W, u.H)).ToList();
        secret.AddRange(m.Docs.Where(d => d.IsPassword).Select(d => new ScreenRect(d.X, d.Y, d.W, d.H)));

        int redOcr = 0, oi = 0;
        foreach (var l in m.OcrLines.Take(o.MaxOcrLines))
        {
            var text = ScreenText.Clip(ScreenText.NoCtl(l.Text), 240);
            if (text.Length == 0 || l.Rect.W <= 0 || l.Rect.H <= 0) continue;
            double a = BoundsMath.Area(l.Rect);
            if (secret.Any(s => a > 0 && BoundsMath.IntersectionArea(s, l.Rect) / a >= 0.3)) { redOcr++; continue; }
            oi++;
            var words = l.Words.Where(w => w.Rect.W > 0 && w.Rect.H > 0).Select(w => w with { T = ScreenText.Clip(w.T, 60) }).ToList();
            items.Add(new ScreenItem($"o{oi}", text, l.Rect, "text", ScreenItem.SrcOcr, words));
        }

        int redFields = 0, n = 0; bool truncated = m.UiaTruncated;
        foreach (var u in m.Uia)
        {
            if (u.IsOffscreen || !Keep.Contains(u.ControlType) || u.W <= 2 || u.H <= 2 || double.IsInfinity(u.X) || double.IsNaN(u.X)) continue;
            if (u.IsPassword) { redFields++; n++; items.Add(new ScreenItem($"u{n}", RedactedText, new ScreenRect(u.X, u.Y, u.W, u.H), u.ControlType, ScreenItem.SrcUia)); continue; }
            var name = ScreenText.Clip(ScreenText.NoCtl(u.Name), 140);
            if (name.Length == 0 && u.ControlType != "Edit") continue;
            if (n + 1 > o.MaxUia) { truncated = true; break; }
            n++;
            items.Add(new ScreenItem($"u{n}", name, new ScreenRect(u.X, u.Y, u.W, u.H), u.ControlType, ScreenItem.SrcUia));
        }

        var docs = new List<ScreenDocText>();
        foreach (var d in m.Docs)
        {
            if (d.IsPassword) { redFields++; continue; }
            var t = ScreenText.Clip(d.Text, o.MaxDocChars);
            if (t.Length == 0 || secret.Any(s => BoundsMath.IntersectionArea(s, new ScreenRect(d.X, d.Y, d.W, d.H)) > 0 && BoundsMath.Area(new ScreenRect(d.X, d.Y, d.W, d.H)) <= BoundsMath.Area(s))) continue;
            docs.Add(new ScreenDocText(d.ControlType, ScreenText.Clip(d.Name, 100), t, new ScreenRect(d.X, d.Y, d.W, d.H)));
            if (docs.Count >= o.MaxDocTexts) break;
        }

        if (items.Count > o.MaxItems) { items = items.Take(o.MaxItems).ToList(); notes.Add("the item list was cut at its limit"); }
        if (truncated) notes.Add("the control list was cut at its limit");
        if (m.OcrError is { Length: > 0 }) notes.Add($"OCR unavailable: {ScreenText.Clip(m.OcrError, 160)}");
        if (m.UiaError is { Length: > 0 }) notes.Add($"UI Automation error: {ScreenText.Clip(m.UiaError, 160)}");
        if (redFields + redOcr > 0) notes.Add($"{redFields} sensitive field(s) redacted, {redOcr} OCR line(s) over them dropped");
        if (m.OcrLines.Count == 0 && m.Uia.Count == 0) notes.Add("nothing readable was found in this window");

        var ctx = new ScreenContext(m.Window, items)
        {
            Screen = m.Screen, DocText = docs, OcrLang = m.OcrLang, CaptureBy = m.CaptureBy, Notes = notes, Ms = m.Ms,
        };
        // Wave 7 (EXC-06): visible text that looks like a secret (outside password fields too) is redacted before any model sees it.
        ctx = ScreenSecretFilter.Apply(ctx).Context;
        return new(ctx, redFields, redOcr);
    }
}
