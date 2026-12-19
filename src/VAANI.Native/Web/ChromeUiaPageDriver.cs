// WT 2026-12-14: the REAL page driver of web form tasks: UI Automation on a Chromium browser's accessibility tree (Chrome / Edge expose the web
// page to UIA clients and switch their renderer accessibility on when a UIA client asks; when they do not, the read says AccessibilityOff and
// an OCR read of the window is offered as read-only text). It is bound to ONE browser window (IBrowserLauncher) and acts only there:
//   - type:   ValuePattern.SetValue on that very field (no keyboard, no focus change); when the value does not stick, a keystroke fallback types
//             ONLY after the field has the keyboard focus AND the bound window is the foreground window (checked right before typing);
//   - select: the select's list is opened, the option selected (SelectionItem) and the list closed;
//   - tick:   TogglePattern on that box; press: InvokePattern on that button / link (no mouse, no screen coordinates).
// A password field's value is never read. Every action first checks that the bound window still exists. Screenshots: PrintWindow of the bound
// window, password / code / CAPTCHA / payment fields blanked, skipped when the session's input desktop is not the person's (locked / disconnected).
using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using VAANI.Brain.WebTasks;
using VAANI.Native.Screen;

namespace VAANI.Native.Web;

public sealed class ChromeUiaDriverOptions
{
    public int MaxElements { get; init; } = 4000;
    public int MaxTexts { get; init; } = 400;
    public TimeSpan SettleAfterSet { get; init; } = TimeSpan.FromMilliseconds(250);
    /// <summary>Allow the focused-keystroke fallback when SetValue does not stick (default on; it never types without focus + foreground checks).</summary>
    public bool KeystrokeFallback { get; init; } = true;
}

public sealed class ChromeUiaPageDriver : IWebPageDriver
{
    private readonly IBrowserLauncher _launcher;
    private readonly ChromeUiaDriverOptions _o;
    private readonly object _sync = new();
    private BrowserWindow? _window;
    private long _seq;
    private Dictionary<string, AutomationElement> _refs = new(StringComparer.Ordinal);
    private Dictionary<string, List<AutomationElement>> _radios = new(StringComparer.Ordinal);

    public ChromeUiaPageDriver(IBrowserLauncher launcher, ChromeUiaDriverOptions? options = null)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _o = options ?? new ChromeUiaDriverOptions();
    }

    public BrowserWindow? Window => _window;

    /// <summary>The ms of the last full read (the end-to-end proof records it).</summary>
    public long LastReadMs { get; private set; }

    public async Task<WebOpenResult> OpenAsync(Uri? url, BrowserChoice browser, CancellationToken ct)
    {
        var (w, err) = await _launcher.OpenAsync(url, browser, ct).ConfigureAwait(false);
        if (w is null) return new WebOpenResult(false, err ?? "no browser window");
        lock (_sync) { _window = w; _refs.Clear(); _radios.Clear(); }
        var shown = await Task.Run(() => BrowserWin32.ActiveUrl(w.Hwnd), ct).ConfigureAwait(false);
        var reused = _launcher is SystemBrowserLauncher { LastReused: true };
        return new WebOpenResult(true, reused ? "already open" : "opened", shown ?? url?.AbsoluteUri, w.Browser) { Reused = reused };
    }

    // ------------------------------------------------------------------ read

    public Task<WebPageSnapshot> ReadAsync(CancellationToken ct) => Task.Run(() => Read(ct), ct);

    private static readonly CacheRequest Cache = BuildCache();

    private static CacheRequest BuildCache()
    {
        var c = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        foreach (var p in new AutomationProperty[]
        {
            AutomationElement.NameProperty, AutomationElement.ControlTypeProperty, AutomationElement.AutomationIdProperty, AutomationElement.IsPasswordProperty,
            AutomationElement.IsEnabledProperty, AutomationElement.IsOffscreenProperty, AutomationElement.BoundingRectangleProperty,
            AutomationElement.IsRequiredForFormProperty, AutomationElement.HelpTextProperty, AutomationElement.LocalizedControlTypeProperty,
            ValuePattern.ValueProperty, ValuePattern.IsReadOnlyProperty, TogglePattern.ToggleStateProperty, SelectionItemPattern.IsSelectedProperty,
            AutomationElement.IsValuePatternAvailableProperty, AutomationElement.IsTogglePatternAvailableProperty, AutomationElement.IsExpandCollapsePatternAvailableProperty,
        }) c.Add(p);
        return c;
    }

    private WebPageSnapshot Read(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var w = _window;
        if (w is null) return WebPageSnapshot.Failed("", "no browser window is bound");
        if (!BrowserWin32.IsWindow(w.Hwnd)) return WebPageSnapshot.Failed("", "the browser window was closed");
        using var dpi = Win32Dpi.EnterPerMonitorV2();
        try
        {
            var root = AutomationElement.FromHandle(w.Hwnd);
            var doc = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
            // no web document yet: the page is still being created (the engine waits and reads again); a document with an empty tree is "accessibility off"
            if (doc is null) return new WebPageSnapshot("", Win.Title(w.Hwnd), Array.Empty<WebField>(), Array.Empty<string>()) { ReadSeq = Interlocked.Increment(ref _seq) };
            var url = doc.TryGetCurrentPattern(ValuePattern.Pattern, out var dv) ? ((ValuePattern)dv).Current.Value ?? "" : "";
            var title = doc.Current.Name ?? "";
            BrowserWin32.GetWindowRect(w.Hwnd, out var wr);
            AutomationElementCollection all;
            using (Cache.Activate()) all = doc.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            // an open modal / stepper dialog: only the dialog is read (the page behind it is inert; its buttons must never be pressed by mistake)
            var dialog = OpenDialog(all);
            if (dialog is not null) using (Cache.Activate()) all = dialog.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            var recent = new List<string>();
            var fields = new List<WebField>();
            var texts = new List<string>();
            var refs = new Dictionary<string, AutomationElement>(StringComparer.Ordinal);
            var radios = new Dictionary<string, List<AutomationElement>>(StringComparer.Ordinal);
            string lastText = "";
            List<(AutomationElement El, string Name, bool Selected, bool Required, WebRect? Rect)>? radioRun = null;
            string radioLabel = "";
            void FlushRadios()
            {
                if (radioRun is not { Count: > 0 }) { radioRun = null; return; }
                var id = "r" + fields.Count;
                radios[id] = radioRun.Select(r => r.El).ToList();
                fields.Add(new WebField(id, WebFieldKind.Radio, radioLabel.Length > 0 ? radioLabel : string.Join(" / ", radioRun.Select(r => r.Name)))
                {
                    Options = radioRun.Select(r => r.Name).ToList(),
                    Value = radioRun.FirstOrDefault(r => r.Selected).Name,
                    Required = radioRun.Any(r => r.Required),
                    Rect = radioRun[0].Rect,
                });
                radioRun = null;
            }
            var n = 0;
            foreach (AutomationElement e in all)
            {
                ct.ThrowIfCancellationRequested();
                if (++n > _o.MaxElements) break;
                try
                {
                    var ctype = (ControlType)e.GetCachedPropertyValue(AutomationElement.ControlTypeProperty);
                    var name = Norm(e.GetCachedPropertyValue(AutomationElement.NameProperty) as string);
                    var pwd = e.GetCachedPropertyValue(AutomationElement.IsPasswordProperty) is true;
                    var enabled = e.GetCachedPropertyValue(AutomationElement.IsEnabledProperty) is true;
                    var required = e.GetCachedPropertyValue(AutomationElement.IsRequiredForFormProperty) is true || name.EndsWith('*');
                    var help = Norm(e.GetCachedPropertyValue(AutomationElement.HelpTextProperty) as string);
                    var aid = e.GetCachedPropertyValue(AutomationElement.AutomationIdProperty) as string;
                    var rect = RectOf(e, wr);
                    if (ctype != ControlType.RadioButton && radioRun is not null) FlushRadios();
                    if (ctype == ControlType.Text)
                    {
                        if (name.Length > 0 && name != lastText && texts.Count < _o.MaxTexts) { texts.Add(name); lastText = name; recent.Add(name); if (recent.Count > 8) recent.RemoveAt(0); }
                        continue;
                    }
                    var id = "e" + fields.Count;
                    if (ctype == ControlType.Edit)
                    {
                        var value = pwd ? null : CachedValue(e);
                        var ro = e.GetCachedPropertyValue(ValuePattern.IsReadOnlyProperty) is true;
                        var kind = pwd ? WebFieldKind.Password : KindOfEdit(e);
                        fields.Add(new WebField(id, kind, LabelOr(name, lastText)) { Value = value, Required = required, Enabled = enabled, ReadOnly = ro, Hint = help.Length > 0 ? help : null, HtmlId = Empty(aid), Rect = rect });
                        refs[id] = e;
                    }
                    else if (ctype == ControlType.ComboBox)
                    {
                        var expandable = e.GetCachedPropertyValue(AutomationElement.IsExpandCollapsePatternAvailableProperty) is true;
                        var ro = e.GetCachedPropertyValue(ValuePattern.IsReadOnlyProperty) is true;
                        var kind = expandable && (ro || !HasEditChild(e)) ? WebFieldKind.Select : WebFieldKind.Text;
                        fields.Add(new WebField(id, kind, LabelOr(name, lastText)) { Value = CachedValue(e), Required = required, Enabled = enabled, Hint = help.Length > 0 ? help : null, HtmlId = Empty(aid), Rect = rect });
                        refs[id] = e;
                    }
                    else if (ctype == ControlType.CheckBox)
                    {
                        var st = e.GetCachedPropertyValue(TogglePattern.ToggleStateProperty);
                        fields.Add(new WebField(id, WebFieldKind.Checkbox, LabelOr(name, lastText)) { Checked = st is ToggleState.On, Required = required, Enabled = enabled, Hint = help.Length > 0 ? help : null, HtmlId = Empty(aid), Rect = rect });
                        refs[id] = e;
                    }
                    else if (ctype == ControlType.RadioButton)
                    {
                        if (radioRun is null) { radioRun = new(); radioLabel = lastText; }
                        radioRun.Add((e, name, e.GetCachedPropertyValue(SelectionItemPattern.IsSelectedProperty) is true, required, rect));
                    }
                    else if (ctype == ControlType.Button || ctype == ControlType.Hyperlink)
                    {
                        if (name.Length == 0) continue;
                        fields.Add(new WebField(id, ctype == ControlType.Button ? WebFieldKind.Button : WebFieldKind.Link, name) { Enabled = enabled, HtmlId = Empty(aid), Rect = rect, Context = recent.ToList(), InDialog = dialog is not null });
                        refs[id] = e;
                    }
                    else if (ctype == ControlType.Document && name.Length > 0)
                    {
                        // an embedded page (iframe): a CAPTCHA / payment frame is reported as a field so the engine can stop on it
                        fields.Add(new WebField(id, WebFieldKind.Frame, name) { Rect = rect });
                        refs[id] = e;
                    }
                }
                catch (ElementNotAvailableException) { }
                catch (InvalidOperationException) { }
            }
            FlushRadios();
            lock (_sync) { _refs = refs; _radios = radios; }
            LastReadMs = sw.ElapsedMilliseconds;
            var off = fields.Count == 0 && texts.Count == 0 && all.Count <= 1;
            return new WebPageSnapshot(url, title, fields, texts) { AccessibilityOff = off, ReadSeq = Interlocked.Increment(ref _seq) };
        }
        catch (ElementNotAvailableException) { return WebPageSnapshot.Failed("", "the page changed while I was reading it"); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return WebPageSnapshot.Failed("", "UI Automation failed (" + ex.GetType().Name + ")"); }
    }

    /// <summary>The last visible dialog in the page (role dialog / alertdialog: UIA localized type "dialog", or a Window inside the document).</summary>
    private static AutomationElement? OpenDialog(AutomationElementCollection all)
    {
        AutomationElement? last = null;
        foreach (AutomationElement e in all)
        {
            try
            {
                var ct = (ControlType)e.GetCachedPropertyValue(AutomationElement.ControlTypeProperty);
                var loc = (e.GetCachedPropertyValue(AutomationElement.LocalizedControlTypeProperty) as string ?? "").ToLowerInvariant();
                if (!(loc.Contains("dialog", StringComparison.Ordinal) || ct == ControlType.Window)) continue;
                if (e.GetCachedPropertyValue(AutomationElement.IsOffscreenProperty) is true) continue;
                var r = (System.Windows.Rect)e.GetCachedPropertyValue(AutomationElement.BoundingRectangleProperty);
                if (r.IsEmpty || r.Width < 40 || r.Height < 40) continue;
                last = e;
            }
            catch (Exception) { }
        }
        return last;
    }

    private static string? CachedValue(AutomationElement e)
    {
        try { return e.GetCachedPropertyValue(AutomationElement.IsValuePatternAvailableProperty) is true ? e.GetCachedPropertyValue(ValuePattern.ValueProperty) as string : null; }
        catch (Exception) { return null; }
    }

    private static WebFieldKind KindOfEdit(AutomationElement e)
    {
        var loc = (e.GetCachedPropertyValue(AutomationElement.LocalizedControlTypeProperty) as string ?? "").ToLowerInvariant();
        return loc.Contains("email", StringComparison.Ordinal) ? WebFieldKind.Email
            : loc.Contains("phone", StringComparison.Ordinal) || loc.Contains("tel", StringComparison.Ordinal) ? WebFieldKind.Phone
            : loc.Contains("url", StringComparison.Ordinal) ? WebFieldKind.Url
            : WebFieldKind.Text;
    }

    private static bool HasEditChild(AutomationElement e)
    {
        try { return e.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)) is not null; }
        catch (Exception) { return false; }
    }

    private static WebRect? RectOf(AutomationElement e, Win.RECT wr)
    {
        try
        {
            var r = (System.Windows.Rect)e.GetCachedPropertyValue(AutomationElement.BoundingRectangleProperty);
            if (r.IsEmpty || double.IsInfinity(r.X)) return null;
            return new WebRect((int)Math.Round(r.X) - wr.L, (int)Math.Round(r.Y) - wr.T, (int)Math.Round(r.Width), (int)Math.Round(r.Height));
        }
        catch (Exception) { return null; }
    }

    private static string LabelOr(string name, string lastText) => name.Length > 0 ? name : lastText;
    private static string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    private static string Norm(string? s) => System.Text.RegularExpressions.Regex.Replace((s ?? "").Replace(' ', ' '), @"\s+", " ").Trim();

    // ------------------------------------------------------------------ act

    private AutomationElement? Resolve(WebField f)
    {
        AutomationElement? e;
        lock (_sync) _refs.TryGetValue(f.Ref, out e);
        if (e is not null)
        {
            try { _ = e.Current.ControlType; return e; } catch (ElementNotAvailableException) { e = null; }
        }
        // re-find in the bound window by the HTML id, else by name and type (the page re-rendered)
        var w = _window;
        if (w is null || !BrowserWin32.IsWindow(w.Hwnd)) return null;
        var root = AutomationElement.FromHandle(w.Hwnd);
        var doc = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
        if (doc is null) return null;
        if (f.HtmlId is { Length: > 0 } id)
            e = doc.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        return e ?? doc.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, f.Label));
    }

    private string? WindowProblem()
    {
        var w = _window;
        if (w is null) return "no browser window is bound";
        if (!BrowserWin32.IsWindow(w.Hwnd)) return "the browser window was closed";
        return null;
    }

    public Task<WebInputResult> SetTextAsync(WebField field, string value, CancellationToken ct) => Task.Run(() =>
    {
        if (WindowProblem() is { } p) return WebInputResult.Fail(p);
        if (field.Kind == WebFieldKind.Password) return WebInputResult.Fail("a password field is never typed into");
        using var dpi = Win32Dpi.EnterPerMonitorV2();
        try
        {
            var e = Resolve(field);
            if (e is null) return WebInputResult.Fail("the field is no longer on the page");
            if (e.Current.IsPassword) return WebInputResult.Fail("a password field is never typed into");
            if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) && !((ValuePattern)vp).Current.IsReadOnly)
            {
                ((ValuePattern)vp).SetValue(value);
                if (WaitValue(e, value, ct)) return WebInputResult.Done("set");
            }
            return _o.KeystrokeFallback ? TypeFocused(e, value, ct) : WebInputResult.Fail("the field did not take the value");
        }
        catch (ElementNotAvailableException) { return WebInputResult.Fail("the field disappeared"); }
        catch (InvalidOperationException ex) { return WebInputResult.Fail("the field refused the value (" + ex.GetType().Name + ")"); }
    }, ct);

    private bool WaitValue(AutomationElement e, string value, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(2))
        {
            Thread.Sleep(_o.SettleAfterSet);
            ct.ThrowIfCancellationRequested();
            try
            {
                var now = e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) ? ((ValuePattern)vp).Current.Value ?? "" : "";
                if (string.Equals(Norm(now), Norm(value), StringComparison.Ordinal)) return true;
            }
            catch (ElementNotAvailableException) { return false; }
        }
        return false;
    }

    /// <summary>The keystroke fallback: focus the field, then type ONLY when the bound window is the foreground window and the focused element is
    /// this very field (checked right before typing). The previous foreground window is put back afterwards.</summary>
    private WebInputResult TypeFocused(AutomationElement e, string value, CancellationToken ct)
    {
        var w = _window!;
        var previous = BrowserWin32.GetForegroundWindow();
        try
        {
            e.SetFocus();
            Thread.Sleep(150);
            if (BrowserWin32.GetForegroundWindow() != w.Hwnd) BrowserWin32.SetForegroundWindow(w.Hwnd);
            Thread.Sleep(150);
            var focused = AutomationElement.FocusedElement;
            if (BrowserWin32.GetForegroundWindow() != w.Hwnd) return WebInputResult.Fail("the browser window could not be brought to the front, so I typed nothing");
            if (focused is null || !System.Windows.Automation.Automation.Compare(focused, e)) return WebInputResult.Fail("the field did not get the keyboard focus, so I typed nothing");
            if (focused.Current.IsPassword) return WebInputResult.Fail("a password field is never typed into");
            var inj = new Win32ScreenInputInjector();
            inj.KeyChord(new ushort[] { HotkeyParser.VkControl, (ushort)'A' });
            inj.TypeText(value);
            return WaitValue(e, value, ct) ? WebInputResult.Done("typed") : WebInputResult.Fail("the field did not take the typed value");
        }
        finally
        {
            if (previous != 0 && previous != w.Hwnd) BrowserWin32.SetForegroundWindow(previous);
        }
    }

    /// <summary>The address a link points to (Chrome exposes it as the hyperlink's UIA value). READ ONLY: nothing is clicked.</summary>
    public Task<string?> LinkAddressAsync(WebField link, CancellationToken ct) => Task.Run<string?>(() =>
    {
        if (WindowProblem() is not null || link.Kind != WebFieldKind.Link) return null;
        try
        {
            var e = Resolve(link);
            return e is not null && e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) ? ((ValuePattern)vp).Current.Value : null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException) { return null; }
    }, ct);

    public Task<IReadOnlyList<string>> ReadOptionsAsync(WebField field, CancellationToken ct) => Task.Run<IReadOnlyList<string>>(() =>
    {
        if (WindowProblem() is not null) return Array.Empty<string>();
        if (field.Kind == WebFieldKind.Radio) return field.Options;
        using var dpi = Win32Dpi.EnterPerMonitorV2();
        try
        {
            var e = Resolve(field);
            if (e is null) return Array.Empty<string>();
            var items = Items(e);
            if (items.Count == 0 && e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var ecp))
            {
                var ec = (ExpandCollapsePattern)ecp;
                try { ec.Expand(); Thread.Sleep(300); items = Items(e); }
                finally { try { ec.Collapse(); } catch (Exception) { } }
            }
            return items.Select(i => Norm(i.Current.Name)).Where(s => s.Length > 0).ToList();
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException) { return Array.Empty<string>(); }
    }, ct);

    private static List<AutomationElement> Items(AutomationElement combo) =>
        combo.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>().ToList();

    public Task<WebInputResult> SelectAsync(WebField field, string option, CancellationToken ct) => Task.Run(() =>
    {
        if (WindowProblem() is { } p) return WebInputResult.Fail(p);
        using var dpi = Win32Dpi.EnterPerMonitorV2();
        try
        {
            if (field.Kind == WebFieldKind.Radio)
            {
                List<AutomationElement>? group;
                lock (_sync) _radios.TryGetValue(field.Ref, out group);
                var radio = group?.FirstOrDefault(r => string.Equals(Norm(r.Current.Name), Norm(option), StringComparison.OrdinalIgnoreCase));
                if (radio is null) return WebInputResult.Fail("that option is not on the page");
                ((SelectionItemPattern)radio.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                Thread.Sleep(_o.SettleAfterSet);
                return ((SelectionItemPattern)radio.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected ? WebInputResult.Done("selected") : WebInputResult.Fail("the option was not selected");
            }
            var e = Resolve(field);
            if (e is null) return WebInputResult.Fail("the list is no longer on the page");
            ExpandCollapsePattern? ec = e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var ecp) ? (ExpandCollapsePattern)ecp : null;
            try
            {
                var items = Items(e);
                if (items.Count == 0 && ec is not null) { ec.Expand(); Thread.Sleep(300); items = Items(e); }
                var item = items.FirstOrDefault(i => string.Equals(Norm(i.Current.Name), Norm(option), StringComparison.OrdinalIgnoreCase));
                if (item is null) return WebInputResult.Fail("that option is not in the list");
                if (item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sp)) ((SelectionItemPattern)sp).Select();
                else if (item.TryGetCurrentPattern(InvokePattern.Pattern, out var ip)) ((InvokePattern)ip).Invoke();
                else return WebInputResult.Fail("the option cannot be selected");
            }
            finally { if (ec is not null) { try { Thread.Sleep(150); ec.Collapse(); } catch (Exception) { } } }
            return WaitValue(e, option, ct) ? WebInputResult.Done("selected") : WebInputResult.Fail("the list did not take the option");
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException) { return WebInputResult.Fail("the list refused the option (" + ex.GetType().Name + ")"); }
    }, ct);

    public Task<WebInputResult> SetCheckedAsync(WebField field, bool value, CancellationToken ct) => Task.Run(() =>
    {
        if (WindowProblem() is { } p) return WebInputResult.Fail(p);
        using var dpi = Win32Dpi.EnterPerMonitorV2();
        try
        {
            var e = Resolve(field);
            if (e is null || !e.TryGetCurrentPattern(TogglePattern.Pattern, out var tp)) return WebInputResult.Fail("the box is no longer on the page");
            var t = (TogglePattern)tp;
            for (var i = 0; i < 3 && (t.Current.ToggleState == ToggleState.On) != value; i++) { t.Toggle(); Thread.Sleep(_o.SettleAfterSet); }
            return (t.Current.ToggleState == ToggleState.On) == value ? WebInputResult.Done(value ? "ticked" : "unticked") : WebInputResult.Fail("the box did not change");
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException) { return WebInputResult.Fail("the box refused (" + ex.GetType().Name + ")"); }
    }, ct);

    public Task<WebInputResult> ClickAsync(WebField field, CancellationToken ct) => Task.Run(() =>
    {
        if (WindowProblem() is { } p) return WebInputResult.Fail(p);
        using var dpi = Win32Dpi.EnterPerMonitorV2();
        try
        {
            var e = Resolve(field);
            if (e is null) return WebInputResult.Fail("the button is no longer on the page");
            if (!e.Current.IsEnabled) return WebInputResult.Fail("the button is disabled");
            if (!e.TryGetCurrentPattern(InvokePattern.Pattern, out var ip)) return WebInputResult.Fail("the button cannot be pressed through UI Automation");
            var w = _window!;
            var before = BrowserWin32.BrowserWindowsTopFirst().Where(x => x.Pid == w.Pid).Select(x => x.Hwnd).ToHashSet();
            ((InvokePattern)ip).Invoke();
            // a press that opens a NEW browser window (a popup of the same browser process) moves the task there; a new tab in the same
            // window needs nothing (the window's active document is read)
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(1.5))
            {
                Thread.Sleep(250);
                var fresh = BrowserWin32.BrowserWindowsTopFirst().FirstOrDefault(x => x.Pid == w.Pid && !before.Contains(x.Hwnd));
                if (fresh is not null)
                {
                    lock (_sync) { _window = new BrowserWindow(fresh.Hwnd, fresh.Pid, w.Browser); _refs.Clear(); _radios.Clear(); }
                    return WebInputResult.Done("pressed; it opened a new window, I continue there");
                }
            }
            return WebInputResult.Done("pressed");
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException) { return WebInputResult.Fail("the button refused (" + ex.GetType().Name + ")"); }
    }, ct);

    // ------------------------------------------------------------------ screenshot

    public Task<string?> ScreenshotAsync(string path, IReadOnlyList<WebField> blank, CancellationToken ct) => Task.Run<string?>(() =>
    {
        if (WindowProblem() is { } p) return p;
        var (desk, openable) = Win.InputDesktop();
        if (!openable || !string.Equals(desk, "Default", StringComparison.OrdinalIgnoreCase))
            return "the Windows session is locked or disconnected, so no screenshot was taken";
        using var dpi = Win32Dpi.EnterPerMonitorV2();
        var w = _window!;
        if (!BrowserWin32.GetWindowRect(w.Hwnd, out var r)) return "the window size could not be read";
        int width = r.R - r.L, height = r.B - r.T;
        if (width <= 0 || height <= 0) return "the window has no size";
        try
        {
            var img = GdiCapture.FromWindow(w.Hwnd, width, height);
            foreach (var f in blank)
            {
                if (f.Rect is not { } rc) continue;
                for (var y = Math.Max(0, rc.Y); y < Math.Min(img.H, rc.Y + rc.H); y++)
                    for (var x = Math.Max(0, rc.X); x < Math.Min(img.W, rc.X + rc.W); x++)
                    {
                        var i = (y * img.W + x) * 4;
                        img.Pixels[i] = 40; img.Pixels[i + 1] = 40; img.Pixels[i + 2] = 40;
                    }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PngWriter.WriteBgra(path, img.Pixels, img.W, img.H);
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "the window could not be captured (" + ex.GetType().Name + ")";
        }
    }, ct);
}
