// Windows.Media.Ocr (offline) with word boxes. Ported from screen-context.ps1 lines 117-150 (engine choice, lines, words).
using System.Runtime.InteropServices.WindowsRuntime;
using VAANI.Brain.Screen;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace VAANI.Native.Screen;

/// <summary>Which OCR language packs are installed (for honest reporting: Hindi / English availability).</summary>
public sealed record OcrLanguageReport(IReadOnlyList<string> Installed, IReadOnlyList<string> UserProfile, bool HasEnglish, bool HasHindi, int MaxImageDimension)
{
    public override string ToString() =>
        $"installed=[{string.Join(", ", Installed)}] userProfile=[{string.Join(", ", UserProfile)}] english={HasEnglish} hindi={HasHindi}";
}

public sealed record OcrRun(string? Lang, List<(ScreenRect Rect, string Text, List<ScreenWord> Words)> Lines, string? Error, IReadOnlyList<string> Notes);

public static class WindowsOcr
{
    public static OcrLanguageReport Languages()
    {
        var inst = OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();
        var prof = new List<string>();
        var e = OcrEngine.TryCreateFromUserProfileLanguages();
        if (e is not null) prof.Add(e.RecognizerLanguage.LanguageTag);
        return new OcrLanguageReport(inst, prof,
            inst.Any(t => t.StartsWith("en", StringComparison.OrdinalIgnoreCase)), inst.Any(t => t.StartsWith("hi", StringComparison.OrdinalIgnoreCase)),
            (int)OcrEngine.MaxImageDimension);
    }

    /// <summary>OCR a BGRA image. Box coordinates are shifted by (originX, originY) into physical screen pixels.</summary>
    internal static async Task<OcrRun> RecognizeAsync(BgraImage img, double originX, double originY, ScreenReadOptions o, CancellationToken ct)
    {
        var notes = new List<string>();
        int max = (int)OcrEngine.MaxImageDimension;
        if (img.W > max || img.H > max) return new OcrRun(null, new(), $"the window image {img.W}x{img.H} exceeds the OCR limit {max}", notes);
        var engines = new List<OcrEngine>();
        if (o.OcrLanguages is { Count: > 0 })
        {
            foreach (var tag in o.OcrLanguages)
            {
                OcrEngine? e = null;
                try { e = OcrEngine.TryCreateFromLanguage(new Language(tag)); } catch { }
                if (e is null) notes.Add($"OCR language '{tag}' is not installed (add its OCR language pack in Settings > Time & language > Language)");
                else engines.Add(e);
            }
        }
        else
        {
            var e = OcrEngine.TryCreateFromUserProfileLanguages();
            if (e is not null) engines.Add(e);
        }
        if (engines.Count == 0) return new OcrRun(null, new(), ScreenErrors.NoOcrLanguage, notes);

        using var sbmp = SoftwareBitmap.CreateCopyFromBuffer(img.Pixels.AsBuffer(), BitmapPixelFormat.Bgra8, img.W, img.H, BitmapAlphaMode.Premultiplied);
        var all = new List<(ScreenRect, string, List<ScreenWord>)>();
        foreach (var eng in engines)
        {
            ct.ThrowIfCancellationRequested();
            var res = await eng.RecognizeAsync(sbmp).AsTask(ct).ConfigureAwait(false);
            foreach (var ln in res.Lines)
            {
                var words = new List<ScreenWord>();
                foreach (var w in ln.Words)
                {
                    var b = w.BoundingRect;
                    words.Add(new ScreenWord(w.Text, BoundsMath.ImageToScreen(b.X, b.Y, b.Width, b.Height, originX, originY)));
                }
                if (words.Count == 0) continue;
                var rect = BoundsMath.Union(words.Select(w => w.Rect));
                all.Add((rect, ln.Text, words));
            }
        }
        var lines = engines.Count > 1 ? OcrLineMerge.Dedup(all) : all;
        string lang = string.Join("+", engines.Select(e => e.RecognizerLanguage.LanguageTag));
        return new OcrRun(lang, lines.Take(o.MaxOcrLines).ToList(), null, notes);
    }

    /// <summary>Owner 2026-12-15: OCR of an encoded image (PNG / JPEG / BMP bytes, e.g. a scanned PDF page): decoded by Windows, scaled down when it is
    /// larger than the OCR limit, read with the installed English and Hindi OCR languages (else the profile language). Null when nothing could be read.</summary>
    public static async Task<string?> RecognizeEncodedImageAsync(byte[] encoded, CancellationToken ct)
    {
        using var stream = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(encoded.AsBuffer()).AsTask(ct).ConfigureAwait(false);
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
        var langs = OcrEngine.AvailableRecognizerLanguages.Where(l => l.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase) || l.LanguageTag.StartsWith("hi", StringComparison.OrdinalIgnoreCase)).ToList();
        var engines = langs.Select(l => OcrEngine.TryCreateFromLanguage(l)).Where(e => e is not null).ToList();
        if (engines.Count == 0 && OcrEngine.TryCreateFromUserProfileLanguages() is { } prof) engines.Add(prof);
        if (engines.Count == 0) return null;
        var max = OcrEngine.MaxImageDimension;
        // owner 2026-12-15 (every document): EVERY frame (a multi-page TIFF / fax is one page per frame), each read on its own
        var pages = new List<string>();
        for (uint f = 0; f < decoder.FrameCount; f++)
        {
            ct.ThrowIfCancellationRequested();
            var frame = await decoder.GetFrameAsync(f).AsTask(ct).ConfigureAwait(false);
            var w = frame.PixelWidth; var h = frame.PixelHeight;
            var scale = Math.Min(1.0, Math.Min((double)max / w, (double)max / h));
            var transform = new BitmapTransform { ScaledWidth = (uint)Math.Max(1, w * scale), ScaledHeight = (uint)Math.Max(1, h * scale), InterpolationMode = BitmapInterpolationMode.Fant };
            using var bmp = await frame.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage).AsTask(ct).ConfigureAwait(false);
            // the engine that reads the most text wins (a page is mostly one script)
            string? best = null;
            foreach (var eng in engines)
            {
                ct.ThrowIfCancellationRequested();
                var res = await eng!.RecognizeAsync(bmp).AsTask(ct).ConfigureAwait(false);
                var text = string.Join("\n", res.Lines.Select(l => l.Text));
                if (best is null || text.Length > best.Length) best = text;
            }
            if (!string.IsNullOrWhiteSpace(best)) pages.Add(best);
        }
        var all = string.Join("\n\n", pages);
        return string.IsNullOrWhiteSpace(all) ? null : all;
    }

    /// <summary>OCR of an arbitrary BGRA buffer, no screen involved (used by tests that render their own bitmap).</summary>
    public static async Task<(string? Lang, List<(ScreenRect Rect, string Text, List<ScreenWord> Words)> Lines, string? Error)> RecognizeBgraAsync(
        byte[] bgra, int w, int h, IReadOnlyList<string>? languages, CancellationToken ct)
    {
        var o = new ScreenReadOptions { OcrLanguages = languages };
        var r = await RecognizeAsync(new BgraImage(bgra, w, h), 0, 0, o, ct).ConfigureAwait(false);
        return (r.Lang, r.Lines, r.Error ?? (r.Notes.Count > 0 ? string.Join("; ", r.Notes) : null));
    }
}
