// Live tests: Windows.Media.Ocr on text we render ourselves, UIA + capture on a window WE create. Never moves the mouse,
// never types into any window, never captures anything but our own window's rectangle / HWND.
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VAANI.Brain.Screen;
using VAANI.Native.Screen;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Native.Screen;

[Trait("Category", "Live")]
public class ScreenLiveTests
{
    private readonly ITestOutputHelper _out;
    public ScreenLiveTests(ITestOutputHelper o) { _out = o; }

    private const string English = "Hello Vaani screen reading test";
    private const string Hindi = "नमस्ते दुनिया यह एक परीक्षण है";

    private static T OnSta<T>(Func<T> f)
    {
        T? r = default; Exception? ex = null;
        var t = new Thread(() => { try { r = f(); } catch (Exception e) { ex = e; } }); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (ex is not null) throw new InvalidOperationException("STA work failed", ex);
        return r!;
    }

    /// <summary>Renders black text on white into a BGRA buffer (no window, no screen).</summary>
    private static (byte[] Px, int W, int H) RenderText(string text, string font, double size)
    {
        return OnSta(() =>
        {
            var tb = new TextBlock { Text = text, FontFamily = new FontFamily(font), FontSize = size, Foreground = Brushes.Black, Background = Brushes.White, Padding = new Thickness(24) };
            tb.Measure(new Size(2400, 400)); tb.Arrange(new Rect(tb.DesiredSize));
            int w = (int)Math.Ceiling(tb.DesiredSize.Width), h = (int)Math.Ceiling(tb.DesiredSize.Height);
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); rtb.Render(tb);
            var px = new byte[w * h * 4]; rtb.CopyPixels(px, w * 4, 0);
            return (px, w, h);
        });
    }

    [Fact] public void Report_installed_ocr_languages()
    {
        var r = WindowsOcr.Languages();
        _out.WriteLine("OCR languages: " + r);
        Assert.True(r.MaxImageDimension > 0);
        if (r.Installed.Count == 0) { _out.WriteLine("SKIPPED-REAL: no OCR language pack installed at all."); return; }
        Assert.NotEmpty(r.Installed);
    }

    [Fact] public async Task Ocr_reads_english_text_we_rendered()
    {
        var rep = WindowsOcr.Languages();
        if (!rep.HasEnglish) { _out.WriteLine("EARLY RETURN: English OCR language pack is not installed. Installed: " + rep); return; }
        var (px, w, h) = RenderText(English, "Segoe UI", 40);
        var sw = Stopwatch.StartNew();
        var (lang, lines, err) = await WindowsOcr.RecognizeBgraAsync(px, w, h, new[] { "en" }, CancellationToken.None);
        sw.Stop();
        var text = string.Join(" | ", lines.Select(l => l.Text));
        _out.WriteLine($"EN OCR {sw.ElapsedMilliseconds} ms (first call includes engine load), lang={lang}, image {w}x{h}, text='{text}'");
        Assert.Null(err);
        Assert.Contains("vaani", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hello", text, StringComparison.OrdinalIgnoreCase);
        Assert.All(lines.SelectMany(l => l.Words), x => { Assert.True(x.Rect.W > 0 && x.Rect.H > 0); Assert.InRange(x.Rect.X, 0, w); Assert.InRange(x.Rect.Y, 0, h); });
        // warm latency
        sw.Restart(); await WindowsOcr.RecognizeBgraAsync(px, w, h, new[] { "en" }, CancellationToken.None); sw.Stop();
        _out.WriteLine($"EN OCR warm: {sw.ElapsedMilliseconds} ms");
    }

    [Fact] public async Task Ocr_reads_devanagari_hindi_text_we_rendered()
    {
        var rep = WindowsOcr.Languages();
        if (!rep.HasHindi) { _out.WriteLine("EARLY RETURN: Hindi (hi) OCR language pack is not installed, so Devanagari cannot be recognised on this machine. Installed: " + rep); return; }
        var (px, w, h) = RenderText(Hindi, "Nirmala UI", 44);
        var sw = Stopwatch.StartNew();
        var (lang, lines, err) = await WindowsOcr.RecognizeBgraAsync(px, w, h, new[] { "hi" }, CancellationToken.None);
        sw.Stop();
        var text = string.Join(" | ", lines.Select(l => l.Text));
        _out.WriteLine($"HI OCR {sw.ElapsedMilliseconds} ms, lang={lang}, text='{text}' (expected '{Hindi}')");
        Assert.Null(err);
        Assert.True(text.Any(c => c >= 'ऀ' && c <= 'ॿ'), "no Devanagari characters recognised: '" + text + "'");
        Assert.Contains("नमस्ते", text);
    }

    [Fact] public async Task Ocr_reports_a_missing_language_honestly()
    {
        var (px, w, h) = RenderText("x", "Segoe UI", 20);
        var (lang, lines, err) = await WindowsOcr.RecognizeBgraAsync(px, w, h, new[] { "zz-Qaaa" }, CancellationToken.None);
        Assert.Null(lang); Assert.Empty(lines);
        Assert.Equal(ScreenErrors.NoOcrLanguage, err);
    }

    // ---- own window: UIA + capture + OCR through the real source ----
    private sealed class OwnWindow : IDisposable
    {
        private readonly Thread _t; public nint Hwnd; public Window? Win; private readonly ManualResetEventSlim _ready = new();
        public OwnWindow(bool hindi)
        {
            _t = new Thread(() =>
            {
                var tb1 = new TextBlock { Text = English, FontFamily = new FontFamily("Segoe UI"), FontSize = 36, Foreground = Brushes.Black, Margin = new Thickness(10) };
                var tb2 = new TextBlock { Text = Hindi, FontFamily = new FontFamily("Nirmala UI"), FontSize = 40, Foreground = Brushes.Black, Margin = new Thickness(10) };
                var btn = new Button { Content = "Save file", FontSize = 24, Width = 200, Height = 44, Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Left };
                var pwd = new PasswordBox { Password = "hunter2secret", FontSize = 24, Width = 300, Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Left };
                var edit = new TextBox { Text = "visible note text", FontSize = 24, Width = 400, Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Left };
                var sp = new StackPanel(); sp.Children.Add(tb1); if (hindi) sp.Children.Add(tb2); sp.Children.Add(btn); sp.Children.Add(pwd); sp.Children.Add(edit);
                Win = new Window { Title = "Vaani screen test window", Width = 900, Height = 560, Left = 120, Top = 120, Background = Brushes.White, Content = sp, ShowActivated = false, Topmost = true };
                Win.Show();
                Hwnd = new WindowInteropHelper(Win).Handle;
                _ready.Set();
                System.Windows.Threading.Dispatcher.Run();
            });
            _t.SetApartmentState(ApartmentState.STA); _t.IsBackground = true; _t.Start();
            _ready.Wait(); Thread.Sleep(900); // let DWM render the first frame
        }
        public void Dispose() { try { Win?.Dispatcher.InvokeShutdown(); _t.Join(2000); } catch { } }
    }

    [Fact] public async Task Source_reads_our_own_window_uia_ocr_and_redacts_the_password()
    {
        var rep = WindowsOcr.Languages();
        bool ocrOk = rep.HasEnglish;
        using var w = new OwnWindow(hindi: rep.HasHindi);
        var src = new WindowsScreenContextSource(new ScreenReadOptions { OcrLanguages = rep.HasHindi ? new[] { "en", "hi" } : (ocrOk ? new[] { "en" } : null) });
        var sw = Stopwatch.StartNew();
        var ctx = await src.ReadWindowAsync(w.Hwnd, CancellationToken.None);
        sw.Stop();
        Assert.NotNull(ctx);
        var d = src.LastDiagnostics!;
        _out.WriteLine($"READ total {sw.ElapsedMilliseconds} ms | capture {d.CaptureMs} ms by '{d.CaptureBy}' | uia {d.UiaMs} ms | ocr {d.OcrMs} ms ({d.OcrLang}) | session {d.SessionState}");
        _out.WriteLine($"Installed OCR: {string.Join(",", d.OcrLanguagesInstalled)} | redacted fields {d.RedactedFields}, ocr lines {d.RedactedOcrLines}");
        _out.WriteLine("Notes: " + string.Join(" ; ", ctx!.Notes));
        Assert.True(ctx.Ok, ctx.Error);
        foreach (var i in ctx.Items) _out.WriteLine($"  {i.Id} [{i.Kind}] '{i.Text}' @({i.Rect.X},{i.Rect.Y} {i.Rect.W}x{i.Rect.H})");
        Assert.Equal("Vaani screen test window", ctx.Window.Title);

        // UIA: our button is there with a sane physical rectangle inside the window
        var btn = ctx.Items.FirstOrDefault(i => i.IsUia && i.Kind == "Button" && i.Text == "Save file");
        Assert.NotNull(btn);
        Assert.True(btn!.Rect.W > 20 && btn.Rect.H > 10);
        Assert.InRange(btn.Rect.X, ctx.Window.Rect.X - 2, ctx.Window.Rect.X + ctx.Window.Rect.W);
        Assert.InRange(btn.Rect.Y, ctx.Window.Rect.Y - 2, ctx.Window.Rect.Y + ctx.Window.Rect.H);

        // password never read, anywhere
        var all = ScreenContextTools.ForModel(ctx, 100000) + string.Join("|", ctx.DocText.Select(x => x.Text)) + string.Join("|", ctx.Notes);
        Assert.DoesNotContain("hunter2secret", all);
        Assert.True(d.RedactedFields >= 1, "the PasswordBox must be counted as redacted");
        Assert.Contains(ctx.Items, i => i.IsUia && i.Text == ScreenMerger.RedactedText);

        // Edit text read through UIA (not password)
        Assert.Contains(ctx.DocText, x => x.Text.Contains("visible note text"));

        if (!ocrOk) { _out.WriteLine("OCR part SKIPPED: English OCR pack missing. Installed: " + rep); return; }
        var ocrText = string.Join(" | ", ctx.Items.Where(i => !i.IsUia).Select(i => i.Text));
        _out.WriteLine("OCR text: " + ocrText);
        Assert.Contains("vaani", ocrText, StringComparison.OrdinalIgnoreCase);
        // OCR boxes are in physical screen pixels: the English line sits inside our window rect
        var line = ctx.Items.First(i => !i.IsUia && i.Text.Contains("Vaani", StringComparison.OrdinalIgnoreCase));
        Assert.InRange(line.Rect.X, ctx.Window.Rect.X - 2, ctx.Window.Rect.X + ctx.Window.Rect.W);
        Assert.InRange(line.Rect.Y, ctx.Window.Rect.Y - 2, ctx.Window.Rect.Y + ctx.Window.Rect.H);
        if (rep.HasHindi) Assert.Contains(ctx.Items, i => !i.IsUia && i.Text.Any(c => c >= 'ऀ' && c <= 'ॿ'));
    }

    [Fact] public async Task Source_times_out_honestly()
    {
        using var w = new OwnWindow(hindi: false);
        var src = new WindowsScreenContextSource(new ScreenReadOptions { Timeout = TimeSpan.FromMilliseconds(1) });
        var ctx = await src.ReadWindowAsync(w.Hwnd, CancellationToken.None);
        Assert.NotNull(ctx);
        // Either the 1 ms budget expired (typed timeout) or the machine was fast enough to finish: never a hang, never a fake.
        Assert.True(!ctx!.Ok ? ctx.Error!.StartsWith("screen read timed out after 1 ms") : ctx.Items.Count > 0);
    }

    [Fact] public async Task Source_refuses_a_dead_window_handle()
    {
        var ctx = await new WindowsScreenContextSource().ReadWindowAsync(0x7FFFFFF0, CancellationToken.None);
        Assert.False(ctx!.Ok); Assert.Equal(ScreenErrors.NoWindow, ctx.Error);
    }

    [Fact] public async Task Source_refuses_a_sensitive_window_by_policy()
    {
        using var w = new OwnWindow(hindi: false);
        var src = new WindowsScreenContextSource(new ScreenReadOptions { SensitiveTitleFragments = new[] { "Vaani screen test" } });
        var ctx = await src.ReadWindowAsync(w.Hwnd, CancellationToken.None);
        Assert.False(ctx!.Ok); Assert.Equal(ScreenErrors.SensitiveWindow, ctx.Error);
    }
}
