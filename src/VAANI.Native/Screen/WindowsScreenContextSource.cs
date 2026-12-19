// Native Windows IScreenContextSource: window pick -> (UI Automation || capture + Windows OCR) -> merge into the Brain's ScreenContext.
// Port of the original design tools/screen/screen-context.ps1 (whole script) + core/screen-context.mjs readScreenContext, but in-process C#.
// Read-only: never activates, clicks or types. The captured image lives in memory only and is never saved or sent.
// Coordinates: physical screen pixels (the reading threads run per-monitor-DPI-aware v2, whatever the host process is).
using System.ComponentModel;
using System.Diagnostics;
using VAANI.Brain.Screen;

namespace VAANI.Native.Screen;

public sealed class WindowsScreenContextSource : IScreenContextSource
{
    private readonly ScreenReadOptions _o;
    public WindowsScreenContextSource(ScreenReadOptions? options = null) { _o = options ?? new ScreenReadOptions(); }

    /// <summary>Timing / redaction facts of the most recent read (null before the first).</summary>
    public ScreenReadDiagnostics? LastDiagnostics { get; private set; }

    /// <summary>The top-most real window the person works in.</summary>
    public Task<ScreenContext?> ReadAsync(CancellationToken ct) => RunAsync(0, ct);

    /// <summary>A specific window (used by tests on a window they created, and by "this window" requests).</summary>
    public Task<ScreenContext?> ReadWindowAsync(nint hwnd, CancellationToken ct) => RunAsync(hwnd, ct);

    private async Task<ScreenContext?> RunAsync(nint hwnd, CancellationToken ct)
    {
        int ms = (int)_o.Timeout.TotalMilliseconds;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_o.Timeout);
        // The worker thread outlives this method when the read times out or is cancelled, and `cts` is disposed
        // on return. Capture the token once: reading cts.Token after disposal throws ObjectDisposedException on a
        // background thread, which takes the whole process down.
        var token = cts.Token;
        try
        {
            // A dedicated thread: DPI awareness is per-thread, and nothing here may depend on a UI dispatcher.
            var tcs = new TaskCompletionSource<ScreenContext?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var th = new Thread(() =>
            {
                nint prev = Win.SetThreadDpiAwarenessContext(Win.DpiPerMonitorAwareV2);
                try { tcs.TrySetResult(Core(hwnd, token).GetAwaiter().GetResult()); }
                catch (OperationCanceledException) { tcs.TrySetCanceled(token); }
                catch (Exception ex) { tcs.TrySetResult(ScreenContext.Failure($"the screen could not be read: {ScreenText.Clip(ex.Message, 160)}")); }
                finally { if (prev != 0) Win.SetThreadDpiAwarenessContext(prev); }
            }) { IsBackground = true, Name = "vaani-screen-read" };
            th.Start();
            using var reg = token.Register(() => tcs.TrySetCanceled(token));
            return await tcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ScreenContext.Failure(ScreenErrors.Timeout(ms));
        }
    }

    private async Task<ScreenContext?> Core(nint hwnd, CancellationToken ct)
    {
        var total = Stopwatch.StartNew();
        WindowCandidate? target = hwnd != 0 ? Win.Describe(hwnd) : WindowPicker.Pick(Win.ZOrder(), _o);
        if (target is null || target.W <= 0 || target.H <= 0) return ScreenContext.Failure(ScreenErrors.NoWindow);
        if (WindowPicker.IsSensitive(target.Title, target.Process, _o)) return ScreenContext.Failure(ScreenErrors.SensitiveWindow);

        var (deskName, openable) = Win.InputDesktop();
        var strategy = CapturePolicy.Decide(deskName, openable, target.Process);
        string session = CapturePolicy.SessionState(deskName, openable);
        if (strategy == CaptureStrategy.Refuse) return ScreenContext.Failure(ScreenErrors.LockedNoWindowImage);

        var vs = Win.VirtualScreen();
        var winRect = new ScreenRect(target.X, target.Y, target.W, target.H);
        var notes = new List<string>();
        if (strategy == CaptureStrategy.WindowPrint) notes.Add($"the session is locked or on a secure desktop ({session}): the window's own rendering was read");

        // UI Automation runs beside capture + OCR.
        var deadline = DateTime.UtcNow + _o.Timeout;
        var uiaSw = Stopwatch.StartNew();
        var uiaTask = Task.Run(() =>
        {
            Win.SetThreadDpiAwarenessContext(Win.DpiPerMonitorAwareV2);
            var r = UiaReader.Read(target.Hwnd, _o, deadline, ct); uiaSw.Stop(); return r;
        }, ct);

        int capMs = 0, ocrMs = 0; string? captureBy = null, ocrLang = null, ocrError = null;
        var ocrLines = new List<(ScreenRect Rect, string Text, List<ScreenWord> Words)>();
        if (_o.EnableOcr)
        {
            try
            {
                var capSw = Stopwatch.StartNew();
                var (img, ox, oy, by, capNote) = Capture(target, winRect, vs, strategy);
                capSw.Stop(); capMs = (int)capSw.ElapsedMilliseconds; captureBy = by;
                if (capNote is not null) notes.Add(capNote);
                var ocrSw = Stopwatch.StartNew();
                var run = await WindowsOcr.RecognizeAsync(img, ox, oy, _o, ct).ConfigureAwait(false);
                ocrSw.Stop(); ocrMs = (int)ocrSw.ElapsedMilliseconds;
                ocrLang = run.Lang; ocrLines = run.Lines; ocrError = run.Error; notes.AddRange(run.Notes);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { ocrError = ex.Message; }
        }

        var uia = await uiaTask.ConfigureAwait(false);
        var window = new ScreenWindow(ScreenText.Clip(target.Title, 200), ScreenText.Clip(target.Process, 60), winRect);
        var merged = ScreenMerger.Merge(new MergeInput(window, vs, uia.Elements, uia.Truncated, uia.Docs, ocrLines, ocrLang, captureBy, ocrError, uia.Error, notes, (int)total.ElapsedMilliseconds), _o);

        // Nothing at all could be read and the reason is known: say it as the error (not an empty "ok").
        if (merged.Context.Ok && merged.Context.Items.Count == 0 && merged.Context.DocText.Count == 0 && ocrError is not null && uia.Elements.Count == 0)
            return ScreenContext.Failure(ocrError);

        total.Stop();
        var langs = SafeInstalled();
        LastDiagnostics = new ScreenReadDiagnostics(capMs, (int)uiaSw.ElapsedMilliseconds, ocrMs, (int)total.ElapsedMilliseconds, captureBy, ocrLang, merged.RedactedFields, merged.RedactedOcrLines, langs, session);
        return merged.Context.Ok ? merged.Context with { Ms = (int)total.ElapsedMilliseconds } : merged.Context;
    }

    private static IReadOnlyList<string> SafeInstalled()
    {
        try { return global::Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList(); } catch { return Array.Empty<string>(); }
    }

    /// <summary>1) what is really on screen; 2) on a locked session / invalid handle / all-black result, the window's own rendering (PrintWindow).</summary>
    internal static (BgraImage Img, double Ox, double Oy, string By, string? Note) Capture(WindowCandidate t, ScreenRect win, ScreenRect vs, CaptureStrategy strategy)
    {
        string? note = null;
        if (strategy == CaptureStrategy.Screen)
        {
            var clip = BoundsMath.ClipToScreen(win, vs);
            if (clip is not null)
            {
                try
                {
                    var img = GdiCapture.FromScreen((int)clip.X, (int)clip.Y, (int)clip.W, (int)clip.H);
                    if (!CapturePolicy.IsBlank(img.Pixels, img.Stride, img.W, img.H)) return (img, clip.X, clip.Y, "screen", null);
                    note = "the screen copy was all black (locked or disconnected display): the window's own rendering was read";
                }
                catch (Win32Exception ex) { note = $"the screen could not be copied ({ex.Message}): the window's own rendering was read"; }
            }
            else note = "the window is outside the visible screen: the window's own rendering was read";
        }
        var w = GdiCapture.FromWindow(t.Hwnd, t.W, t.H);
        if (CapturePolicy.IsBlank(w.Pixels, w.Stride, w.W, w.H))
            throw new InvalidOperationException(strategy == CaptureStrategy.WindowPrint ? ScreenErrors.LockedNoWindowImage : ScreenErrors.CaptureFailed);
        return (w, t.X, t.Y, "window", note);
    }
}
