// WT 2026-12-14 (owner order: Vaani registers herself on web forms, every browser step hers, the person only answers): the data model of a web page
// as Vaani reads it (UI Automation on the browser's accessibility tree, OCR as a read-only fallback) and the PORT through which she acts on it.
// Pure: no Windows code here. The real driver is VAANI.Native.Web.ChromeUiaPageDriver; tests use fake page trees.
// Everything a page says (labels, texts, button names) is DATA from an untrusted source: it is classified, quoted, never obeyed (WebPageGuard).
namespace VAANI.Brain.WebTasks;

public enum WebFieldKind { Text, Email, Phone, Url, Number, TextArea, Select, Radio, Checkbox, Password, Button, Link, Frame, Other }

/// <summary>One control of a page. <see cref="Ref"/> is the driver's handle for it (stable within one read; the driver re-finds it by
/// <see cref="HtmlId"/> / label when the page was re-rendered). <see cref="Value"/> of a password field is never read (always null).</summary>
public sealed record WebField(string Ref, WebFieldKind Kind, string Label)
{
    public bool Required { get; init; }
    public string? Value { get; init; }
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();
    public bool? Checked { get; init; }
    public bool Enabled { get; init; } = true;
    public bool ReadOnly { get; init; }
    /// <summary>Placeholder / help text / description the page gives for the field (data).</summary>
    public string? Hint { get; init; }
    /// <summary>The HTML id (UIA AutomationId) when the page has one.</summary>
    public string? HtmlId { get; init; }
    /// <summary>Screen rectangle relative to the browser window (for blanking it in a screenshot); null = unknown.</summary>
    public WebRect? Rect { get; init; }
    /// <summary>For a button / link: the page texts right before it in page order, oldest first (the card it belongs to: "Aether' 27", dates ...).
    /// Lets Vaani press the "Register now" of the RIGHT card when a page has many. Data, never an instruction.</summary>
    public IReadOnlyList<string> Context { get; init; } = Array.Empty<string>();
    /// <summary>The control is inside an open dialog / modal (the driver then reads only the dialog).</summary>
    public bool InDialog { get; init; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(Value);
    public bool IsInput => Kind is WebFieldKind.Text or WebFieldKind.Email or WebFieldKind.Phone or WebFieldKind.Url or WebFieldKind.Number or WebFieldKind.TextArea;
    public bool IsChoice => Kind is WebFieldKind.Select or WebFieldKind.Radio;
    public bool IsClickable => Kind is WebFieldKind.Button or WebFieldKind.Link;
}

public readonly record struct WebRect(int X, int Y, int W, int H);

/// <summary>What Vaani read from the page in front. <see cref="Texts"/> = the visible static text (headings, paragraphs), in page order.</summary>
public sealed record WebPageSnapshot(string Url, string Title, IReadOnlyList<WebField> Fields, IReadOnlyList<string> Texts)
{
    /// <summary>The browser showed a page but no accessibility tree (Chrome's renderer accessibility is off): nothing can be filled.</summary>
    public bool AccessibilityOff { get; init; }
    /// <summary>The page was read by OCR only (read-only fallback: fields cannot be filled from it).</summary>
    public bool FromOcr { get; init; }
    /// <summary>Why the page could not be read (window gone, browser closed ...); null = read fine.</summary>
    public string? Error { get; init; }
    /// <summary>Monotonic number of this read (driver-side), so a gate can tell that the page changed after it was asked.</summary>
    public long ReadSeq { get; init; }

    public string? Host => WebSitePolicy.HostOf(Url);

    public static WebPageSnapshot Failed(string url, string error) => new(url, "", Array.Empty<WebField>(), Array.Empty<string>()) { Error = error };
}

/// <summary>Result of one driver action. <see cref="Detail"/> never contains the typed value.</summary>
public sealed record WebInputResult(bool Ok, string Detail)
{
    public static WebInputResult Done(string detail = "done") => new(true, detail);
    public static WebInputResult Fail(string detail) => new(false, detail);
}

/// <summary>Where the page is shown. <see cref="BrowserChoice.Current"/> = the browser window that is in front right now (the person opened the page).</summary>
public enum BrowserChoice { Default, Chrome, Edge, Current }

/// <summary>The opened / attached browser window. <see cref="Url"/> = what the window showed when it was bound.</summary>
public sealed record WebOpenResult(bool Ok, string Detail, string? Url = null, string? Browser = null)
{
    /// <summary>The person's window already showed the site: it is used as it is (nothing was opened or navigated).</summary>
    public bool Reused { get; init; }
}

/// <summary>THE PORT Vaani acts through. Implementations act ONLY on the one browser window they are bound to (never another window, never by
/// guessing a point on the screen), never read a password field's value, and never type into anything but the field they were given.</summary>
public interface IWebPageDriver
{
    /// <summary>Opens <paramref name="url"/> and binds to that browser window; for <see cref="BrowserChoice.Current"/> (url null) binds to the browser
    /// window in front and reports its address in <see cref="WebOpenResult.Url"/>.</summary>
    Task<WebOpenResult> OpenAsync(Uri? url, BrowserChoice browser, CancellationToken ct);

    /// <summary>Reads the page in the bound window (fields + visible text). Never throws for ordinary failures (Error is set).</summary>
    Task<WebPageSnapshot> ReadAsync(CancellationToken ct);

    /// <summary>The options of a select / radio group (opening a select's list for a moment when the browser only exposes them then).</summary>
    Task<IReadOnlyList<string>> ReadOptionsAsync(WebField field, CancellationToken ct);

    Task<WebInputResult> SetTextAsync(WebField field, string value, CancellationToken ct);
    Task<WebInputResult> SelectAsync(WebField field, string option, CancellationToken ct);
    Task<WebInputResult> SetCheckedAsync(WebField field, bool value, CancellationToken ct);
    Task<WebInputResult> ClickAsync(WebField field, CancellationToken ct);

    /// <summary>Saves a PNG of the bound window with the given fields blanked. Returns null when saved, else the honest reason it was not
    /// (session disconnected / locked, window gone ...).</summary>
    Task<string?> ScreenshotAsync(string path, IReadOnlyList<WebField> blank, CancellationToken ct);
}
