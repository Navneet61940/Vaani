// Owner 2026-12-15 (voice document mode: "neeche scroll karo", "jo screen par hai woh padh kar sunao"): the window IN FRONT as a document view.
// Two read-only-in-meaning operations on the window the person works in (Vaani's own window, terminals and tool windows are skipped, sensitive
// windows are refused), implemented outside Brain (VAANI.Native.Screen.WindowsWindowView, UI Automation):
//   - ScrollAsync: moves the view through the window's OWN UI Automation ScrollPattern (no key, no mouse, no focus change). A window that offers
//     no scroll pattern is reported as such (Direct = false); the caller decides what to do (screen_scroll asks before pressing a key instead);
//   - VisibleTextAsync: the text the window SHOWS right now (UIA TextPattern visible ranges of its document; else the OCR lines of the screen read),
//     secret-looking text already redacted.
namespace VAANI.Brain.Screen;

/// <summary>Where to move the view. Down / Up = a few lines; PageDown / PageUp = one screen; Top / Bottom = the ends.</summary>
public enum ScrollMove { Down, Up, PageDown, PageUp, Top, Bottom }

public enum ScrollFailure { None, NoWindow, Sensitive, NoScrollPattern, NotScrollable, Failed }

/// <summary>The result of one scroll. <see cref="Before"/> / <see cref="After"/> = the vertical position in percent (0 top .. 100 bottom) when the
/// window reports it; <see cref="Moved"/> false with Ok = already at that end. <see cref="Foreground"/> = the window is also the keyboard foreground
/// (a key press would reach it).</summary>
public sealed record ScrollResult(bool Ok, string Title, string App, double? Before, double? After, bool Moved, ScrollFailure Failure, string? Error, bool Foreground = false)
{
    public static ScrollResult Fail(ScrollFailure f, string error, string title = "", string app = "", bool foreground = false) => new(false, title, app, null, null, false, f, error, foreground);
}

/// <summary>The text the window in front shows. <see cref="Method"/>: "uia-visible" (the document's own visible text) or "ocr" (read from the
/// picture of the window). Ok with an empty text = nothing readable is shown.</summary>
public sealed record VisibleText(bool Ok, string Title, string App, string Text, string Method, string? Error)
{
    public static VisibleText Fail(string error) => new(false, "", "", "", "none", error);
}

/// <summary>The window in front, as a document the person reads.</summary>
public interface IWindowView
{
    Task<ScrollResult> ScrollAsync(ScrollMove move, int times, CancellationToken ct);
    Task<VisibleText> VisibleTextAsync(CancellationToken ct);
    /// <summary>True when the window this view reads is also the one that has the keyboard (a key press would reach it, not Vaani's own window).</summary>
    Task<bool> HasKeyboardAsync(CancellationToken ct);
}
