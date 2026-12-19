// Owner 2026-12-15 (voice document mode): the window in front as a document view, through UI Automation only.
//   Scroll: the window's own ScrollPattern (Scroll / SetScrollPercent). No key is pressed, no mouse moves, the focus and the foreground stay where they
//   are, nothing in the document changes: only which part of it is shown. A window without a vertically scrollable element is reported honestly
//   (NoScrollPattern / NotScrollable); this class never falls back to input by itself (screen_scroll asks the person first for that).
//   Visible text: the TextPattern visible ranges of the window's largest document / edit element (exactly what is shown), else the OCR lines of the
//   normal screen read (IScreenContextSource, secret filter included). Password fields are never read; secret-looking text is redacted.
// The window is the one screen_explain reads (WindowPicker: Vaani's own window, terminals and tool windows are skipped; sensitive windows refused).
// Every call runs on its own background thread (per-monitor DPI aware), bounded by a deadline; a hung app gives a timeout, never a hang.
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using VAANI.Brain.Screen;
using VAANI.Security;

namespace VAANI.Native.Screen;

public sealed class WindowsWindowView : IWindowView
{
    private readonly ScreenReadOptions _o;
    private readonly IScreenContextSource? _ocrSource;
    private readonly TimeSpan _timeout;

    /// <summary><paramref name="ocrSource"/> = the screen read used when the window exposes no document text (null = UIA text only).</summary>
    public WindowsWindowView(IScreenContextSource? ocrSource = null, ScreenReadOptions? options = null, TimeSpan? timeout = null)
    {
        _o = options ?? new ScreenReadOptions();
        _ocrSource = ocrSource;
        _timeout = timeout ?? TimeSpan.FromSeconds(8);
    }

    /// <summary>Tests: a specific window instead of the one in front (0 = the window in front).</summary>
    public nint TargetWindow { get; init; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint h, uint flags);

    /// <summary>Lines scrolled for one "down" / "up" step (a few lines, like one notch of a wheel).</summary>
    public const int LinesPerStep = 3;

    public Task<ScrollResult> ScrollAsync(ScrollMove move, int times, CancellationToken ct) =>
        OnThread(() => ScrollCore(move, Math.Max(1, times), ct), ScrollResult.Fail(ScrollFailure.Failed, $"the window did not answer within {_timeout.TotalSeconds:0} s"), ct);

    public async Task<VisibleText> VisibleTextAsync(CancellationToken ct)
    {
        var uia = await OnThread(() => VisibleCore(ct), VisibleText.Fail($"the window did not answer within {_timeout.TotalSeconds:0} s"), ct).ConfigureAwait(false);
        if (uia.Ok && uia.Text.Trim().Length > 0) return uia;
        if (_ocrSource is null || TargetWindow != 0) return uia;
        // no document text through UI Automation: the picture of the window, read by OCR (the normal screen read, secret filter included)
        ScreenContext? ctx;
        try { ctx = await _ocrSource.ReadAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return uia.Ok ? uia : VisibleText.Fail("the screen could not be read (" + ex.GetType().Name + ")"); }
        if (ctx is null || !ctx.Ok) return uia.Ok ? uia : VisibleText.Fail(ctx?.Error ?? "the screen could not be read");
        // the OCR read picks its window by z-order: its text is used only when it is the SAME window (never another window's text under this title)
        if (uia.Title.Length > 0 && !string.Equals(ScreenText.Clip(ctx.Window.Title, 200), uia.Title, StringComparison.Ordinal)) return uia;
        return new VisibleText(true, ctx.Window.Title, ctx.Window.App, OcrText(ctx), "ocr", null);
    }

    public Task<bool> HasKeyboardAsync(CancellationToken ct) => OnThread(() =>
    {
        var (t, _, sensitive) = Pick();
        return t is not null && !sensitive && IsForeground(t.Hwnd);
    }, false, ct);

    /// <summary>The OCR lines of a screen read in reading order (top to bottom, then left to right), one per line.</summary>
    public static string OcrText(ScreenContext ctx)
    {
        var lines = (ctx.Items ?? Array.Empty<ScreenItem>()).Where(i => !i.IsUia && !string.IsNullOrWhiteSpace(i.Text))
            .OrderBy(i => Math.Round(i.Rect.Y / 8)).ThenBy(i => i.Rect.X).Select(i => i.Text.Trim());
        return string.Join("\n", lines);
    }

    private async Task<T> OnThread<T>(Func<T> work, T timeoutValue, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var th = new Thread(() =>
        {
            nint prev = Win.SetThreadDpiAwarenessContext(Win.DpiPerMonitorAwareV2);
            try { tcs.TrySetResult(work()); }
            catch (OperationCanceledException) { tcs.TrySetCanceled(); }
            catch (Exception ex) { tcs.TrySetException(ex); }
            finally { if (prev != 0) Win.SetThreadDpiAwarenessContext(prev); }
        }) { IsBackground = true, Name = "vaani-window-view" };
        th.Start();
        var done = await Task.WhenAny(tcs.Task, Task.Delay(_timeout, ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return done == tcs.Task ? await tcs.Task.ConfigureAwait(false) : timeoutValue;
    }

    private (WindowCandidate? Target, string? Error, bool Sensitive) Pick()
    {
        var t = TargetWindow != 0 ? Win.Describe(TargetWindow) : Front(Win.ZOrder().ToList(), GetForegroundWindow() is var f && f != 0 ? GetAncestor(f, 2) : 0, _o);
        if (t is null) return (null, ScreenErrors.NoWindow, false);
        if (WindowPicker.IsSensitive(t.Title, t.Process, _o)) return (t, ScreenErrors.SensitiveWindow, true);
        return (t, null, false);
    }

    /// <summary>The window the person works in. live 2026-12-15: the plain z-order pick took an always-on-top "Bitdefender" pop-up over the
    /// document that had the keyboard. So: the FOREGROUND window when it is a usable one (not Vaani's own, not a terminal / tool window), else the
    /// first usable window that is not always-on-top (pop-ups, toasts and overlays are), else the first usable window.</summary>
    public static WindowCandidate? Front(IReadOnlyList<WindowCandidate> zOrder, nint foregroundRoot, ScreenReadOptions o, Func<nint, bool>? topmost = null)
    {
        topmost ??= h => (Win.GetWindowLong(h, -20) & 0x8) != 0;   // WS_EX_TOPMOST
        bool Usable(WindowCandidate c) => WindowPicker.Pick(new[] { c }, o) is not null;
        if (foregroundRoot != 0 && zOrder.FirstOrDefault(c => c.Hwnd == foregroundRoot) is { } fg && Usable(fg)) return fg;
        return zOrder.FirstOrDefault(c => Usable(c) && !topmost(c.Hwnd)) ?? WindowPicker.Pick(zOrder, o);
    }

    private static bool IsForeground(nint hwnd)
    {
        try
        {
            var fg = GetForegroundWindow();
            return fg != 0 && (fg == hwnd || GetAncestor(fg, 2 /* GA_ROOT */) == hwnd);
        }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------------------------------------------------------------------------ scroll

    private ScrollResult ScrollCore(ScrollMove move, int times, CancellationToken ct)
    {
        var (t, err, sensitive) = Pick();
        if (t is null) return ScrollResult.Fail(ScrollFailure.NoWindow, err!);
        if (sensitive) return ScrollResult.Fail(ScrollFailure.Sensitive, err!, t.Title, t.Process);
        var title = ScreenText.Clip(t.Title, 200);
        var fg = IsForeground(t.Hwnd);
        var deadline = DateTime.UtcNow + _timeout - TimeSpan.FromMilliseconds(300);
        AutomationElement? el;
        try { el = FindScrollable(AutomationElement.FromHandle(t.Hwnd), deadline, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return ScrollResult.Fail(ScrollFailure.Failed, "UI Automation could not read the window (" + ex.GetType().Name + ")", title, t.Process, fg); }
        if (el is null) return ScrollResult.Fail(ScrollFailure.NoScrollPattern, "the window offers no scrollable area through UI Automation", title, t.Process, fg);
        try
        {
            var sp = (ScrollPattern)el.GetCurrentPattern(ScrollPattern.Pattern);
            if (!sp.Current.VerticallyScrollable) return ScrollResult.Fail(ScrollFailure.NotScrollable, "the document is not longer than the window (nothing to scroll)", title, t.Process, fg);
            double? before = Percent(sp.Current.VerticalScrollPercent);
            var atBottom = before is >= 99.95;
            var atTop = before is <= 0.05;
            if ((move is ScrollMove.Down or ScrollMove.PageDown or ScrollMove.Bottom && atBottom) || (move is ScrollMove.Up or ScrollMove.PageUp or ScrollMove.Top && atTop))
                return new ScrollResult(true, title, t.Process, before, before, false, ScrollFailure.None, null, fg);
            switch (move)
            {
                case ScrollMove.Top: sp.SetScrollPercent(ScrollPattern.NoScroll, 0); break;
                case ScrollMove.Bottom: sp.SetScrollPercent(ScrollPattern.NoScroll, 100); break;
                default:
                    var amount = move switch
                    {
                        ScrollMove.Down => ScrollAmount.SmallIncrement,
                        ScrollMove.Up => ScrollAmount.SmallDecrement,
                        ScrollMove.PageDown => ScrollAmount.LargeIncrement,
                        _ => ScrollAmount.LargeDecrement,
                    };
                    var steps = move is ScrollMove.Down or ScrollMove.Up ? times * LinesPerStep : times;
                    for (var i = 0; i < steps; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        try { sp.ScrollVertical(amount); }
                        catch (InvalidOperationException) { break; }   // the end was reached part-way
                    }
                    break;
            }
            Thread.Sleep(80);   // some windows update their reported position a moment after the scroll
            double? after = null;
            try { after = Percent(sp.Current.VerticalScrollPercent); } catch (Exception) { }
            var moved = before is null || after is null || Math.Abs(after.Value - before.Value) > 0.01;
            return new ScrollResult(true, title, t.Process, before, after, moved, ScrollFailure.None, null, fg);
        }
        catch (OperationCanceledException) { throw; }
        catch (ElementNotAvailableException) { return ScrollResult.Fail(ScrollFailure.Failed, "the window closed or changed while scrolling", title, t.Process, fg); }
        catch (Exception ex) { return ScrollResult.Fail(ScrollFailure.Failed, "the window refused the scroll (" + ex.GetType().Name + ")", title, t.Process, fg); }
    }

    private static double? Percent(double p) => p < 0 || double.IsNaN(p) ? null : Math.Round(p, 2);

    /// <summary>The element to scroll: the focused element or one of its ancestors when it scrolls vertically inside this window, else the LARGEST
    /// visible vertically scrollable element of the window (the document, not a small list in a side bar).</summary>
    private static AutomationElement? FindScrollable(AutomationElement root, DateTime deadline, CancellationToken ct)
    {
        try
        {
            // the focus counts only when it is inside THIS window (its nearest native window's root is the window)
            var walker = TreeWalker.ControlViewWalker;
            var focus = AutomationElement.FocusedElement;
            if (focus is not null && RootOf(focus) == (nint)root.Current.NativeWindowHandle)
                for (var e = focus; e is not null; e = walker.GetParent(e))
                {
                    if (VerticalScroller(e)) return e;
                    if (System.Windows.Automation.Automation.Compare(e, root)) break;
                }
        }
        catch (Exception) { /* no usable focus: search the window */ }

        AutomationElement? best = null;
        double bestArea = 0;
        var cr = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        cr.Add(AutomationElement.IsScrollPatternAvailableProperty); cr.Add(AutomationElement.BoundingRectangleProperty); cr.Add(AutomationElement.IsOffscreenProperty);
        var queue = new Queue<(AutomationElement El, int Depth)>();
        using (cr.Activate())
        {
            queue.Enqueue((root.GetUpdatedCache(cr), 0));
            var walker = TreeWalker.ControlViewWalker;
            var visited = 0;
            while (queue.Count > 0 && visited < 4000 && DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                var (e, depth) = queue.Dequeue(); visited++;
                try
                {
                    var c = e.Cached;
                    if (c.IsOffscreen && depth > 0) continue;
                    if ((bool)e.GetCachedPropertyValue(AutomationElement.IsScrollPatternAvailableProperty))
                    {
                        var r = c.BoundingRectangle;
                        var area = r.IsEmpty || double.IsInfinity(r.Width) ? 0 : r.Width * r.Height;
                        if (area > bestArea && VerticalScroller(e)) { best = e; bestArea = area; }
                    }
                    if (depth >= 30) continue;
                    for (var k = walker.GetFirstChild(e, cr); k is not null; k = walker.GetNextSibling(k, cr)) queue.Enqueue((k, depth + 1));
                }
                catch (ElementNotAvailableException) { }
                catch (InvalidOperationException) { }
            }
        }
        return best;
    }

    private static bool VerticalScroller(AutomationElement e)
    {
        try { return e.TryGetCurrentPattern(ScrollPattern.Pattern, out var p) && ((ScrollPattern)p).Current.VerticallyScrollable; }
        catch (Exception) { return false; }
    }

    /// <summary>The top-level window of an element: its nearest native window handle, then that window's root (0 = none found).</summary>
    private static nint RootOf(AutomationElement e)
    {
        var walker = TreeWalker.ControlViewWalker;
        for (var x = e; x is not null; x = walker.GetParent(x))
        {
            var h = x.Current.NativeWindowHandle;
            if (h != 0) return GetAncestor(h, 2 /* GA_ROOT */);
        }
        return 0;
    }

    // ------------------------------------------------------------------------------------------------------------------------------ visible text

    private VisibleText VisibleCore(CancellationToken ct)
    {
        var (t, err, sensitive) = Pick();
        if (t is null || sensitive) return VisibleText.Fail(err!);
        var title = SecretRedactor.Redact(ScreenText.Clip(t.Title, 200));
        try
        {
            var root = AutomationElement.FromHandle(t.Hwnd);
            var doc = FindDocument(root, DateTime.UtcNow + _timeout - TimeSpan.FromMilliseconds(300), ct);
            if (doc is null) return new VisibleText(true, title, t.Process, "", "uia-visible", null);
            var tp = (TextPattern)doc.GetCurrentPattern(TextPattern.Pattern);
            var sb = new StringBuilder();
            foreach (var range in tp.GetVisibleRanges())
            {
                ct.ThrowIfCancellationRequested();
                var s = range.GetText(-1);
                if (!string.IsNullOrWhiteSpace(s)) sb.Append(s.TrimEnd()).Append('\n');
            }
            return new VisibleText(true, title, t.Process, SecretRedactor.Redact(sb.ToString().Replace("\r\n", "\n").Replace('\r', '\n').Trim()), "uia-visible", null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new VisibleText(false, title, t.Process, "", "uia-visible", "UI Automation could not read the window's text (" + ex.GetType().Name + ")"); }
    }

    /// <summary>The largest visible Document / Edit element with a text pattern that is not a password field.</summary>
    private static AutomationElement? FindDocument(AutomationElement root, DateTime deadline, CancellationToken ct)
    {
        AutomationElement? best = null;
        double bestArea = 0;
        var cr = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        cr.Add(AutomationElement.IsTextPatternAvailableProperty); cr.Add(AutomationElement.BoundingRectangleProperty); cr.Add(AutomationElement.IsOffscreenProperty);
        cr.Add(AutomationElement.IsPasswordProperty); cr.Add(AutomationElement.ControlTypeProperty);
        var queue = new Queue<(AutomationElement El, int Depth)>();
        using (cr.Activate())
        {
            queue.Enqueue((root.GetUpdatedCache(cr), 0));
            var walker = TreeWalker.ControlViewWalker;
            var visited = 0;
            while (queue.Count > 0 && visited < 4000 && DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                var (e, depth) = queue.Dequeue(); visited++;
                try
                {
                    var c = e.Cached;
                    if (c.IsOffscreen && depth > 0) continue;
                    if ((c.ControlType == ControlType.Document || c.ControlType == ControlType.Edit) && !c.IsPassword
                        && (bool)e.GetCachedPropertyValue(AutomationElement.IsTextPatternAvailableProperty))
                    {
                        var r = c.BoundingRectangle;
                        var area = r.IsEmpty || double.IsInfinity(r.Width) ? 0 : r.Width * r.Height;
                        if (area > bestArea) { best = e; bestArea = area; }
                    }
                    if (depth >= 30) continue;
                    for (var k = walker.GetFirstChild(e, cr); k is not null; k = walker.GetNextSibling(k, cr)) queue.Enqueue((k, depth + 1));
                }
                catch (ElementNotAvailableException) { }
                catch (InvalidOperationException) { }
            }
        }
        return best;
    }
}
