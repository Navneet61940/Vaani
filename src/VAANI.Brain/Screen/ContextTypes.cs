// Screen context types (port of the original screen-context design, shape of normalizeContext lines 16-32).
// Physical screen pixels. Items are the ONLY things an overlay may point at (grounding):
// ids "o<n>" = an OCR line (with its words), "u<n>" = a named UI Automation control.
namespace VAANI.Brain.Screen;

public sealed record ScreenRect(double X, double Y, double W, double H);

/// <summary>An OCR word inside an OCR line (JS words[] entry: t + box).</summary>
public sealed record ScreenWord(string T, ScreenRect Rect);

/// <summary>JS item: { id, src: 'ocr'|'uia', kind, text, x,y,w,h, words? }. Kind = "text" for OCR, the UIA control type otherwise.</summary>
public sealed record ScreenItem(string Id, string Text, ScreenRect Rect, string Kind, string Src = ScreenItem.SrcOcr, IReadOnlyList<ScreenWord>? Words = null)
{
    public const string SrcOcr = "ocr";
    public const string SrcUia = "uia";
    public bool IsUia => Src == SrcUia;
}

/// <summary>JS window: { title, process, x,y,w,h }. App = process name.</summary>
public sealed record ScreenWindow(string Title, string App, ScreenRect Rect);

/// <summary>JS docText entry: the document's / edit control's own text (max 1500 chars, at most 4 entries).</summary>
public sealed record ScreenDocText(string Type, string Name, string Text, ScreenRect? Rect = null);

/// <summary>
/// What is on the window the person works in. When <see cref="Ok"/> is false only <see cref="Error"/> is meaningful
/// (JS { ok:false, error }).
/// </summary>
public sealed record ScreenContext(ScreenWindow Window, IReadOnlyList<ScreenItem> Items)
{
    public bool Ok { get; init; } = true;
    public string? Error { get; init; }
    public ScreenRect Screen { get; init; } = new(0, 0, 1920, 1080);
    public IReadOnlyList<ScreenDocText> DocText { get; init; } = Array.Empty<ScreenDocText>();
    public string? OcrLang { get; init; }
    public string? CaptureBy { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
    public int? Ms { get; init; }

    public static ScreenContext Failure(string error) =>
        new(new ScreenWindow("", "", new ScreenRect(0, 0, 0, 0)), Array.Empty<ScreenItem>()) { Ok = false, Error = error };
}

/// <summary>Reads the window + items (OCR / UI Automation). Implemented outside Brain (no Vision/Security reference here).</summary>
public interface IScreenContextSource
{
    Task<ScreenContext?> ReadAsync(CancellationToken ct);
}
