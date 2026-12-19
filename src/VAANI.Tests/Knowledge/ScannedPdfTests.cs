// Owner 2026-12-15: "check an image-based PDF too". PdfPig alone gives NO text for a scanned page (it is a picture); such a page is now read with
// Windows' own offline OCR (KnowledgeLibraryService.ImageOcr = WindowsOcr.RecognizeEncodedImageAsync): JPEG (DCTDecode) and PNG-decodable images.
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text;
using VAANI.Storage;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Knowledge;

[Collection("DocumentTextHooks")]
public sealed class ScannedPdfTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-scan-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Func<byte[], CancellationToken, Task<string?>>? _savedOcr = KnowledgeLibraryService.ImageOcr;

    public ScannedPdfTests(ITestOutputHelper output) { _out = output; Directory.CreateDirectory(Path.Combine(_dir, "docs")); }

    public void Dispose()
    {
        KnowledgeLibraryService.ImageOcr = _savedOcr;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private static readonly string[] PageText =
    {
        "VAANI SCANNED INVOICE 4711",
        "Total amount 250 rupees",
        "Delivered to Jaipur warehouse",
    };

    /// <summary>A page rendered as a picture (like a scanner makes it): black text on white, as JPEG bytes, PNG bytes and raw RGB.</summary>
    private sealed record Scan(int W, int H, byte[] Jpeg, byte[] Rgb);

    private static Scan Render(string[] lines)
    {
        Scan? r = null; Exception? ex = null;
        var t = new Thread(() =>
        {
            try
            {
                var tb = new TextBlock { Text = string.Join("\n", lines), FontFamily = new FontFamily("Arial"), FontSize = 56, Foreground = Brushes.Black, Background = Brushes.White, Padding = new Thickness(60) };
                tb.Measure(new Size(1800, 1000)); tb.Arrange(new Rect(tb.DesiredSize));
                int w = (int)Math.Ceiling(tb.DesiredSize.Width), h = (int)Math.Ceiling(tb.DesiredSize.Height);
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); rtb.Render(tb);
                var enc = new JpegBitmapEncoder { QualityLevel = 90 }; enc.Frames.Add(BitmapFrame.Create(rtb));
                using var ms = new MemoryStream(); enc.Save(ms);
                var px = new byte[w * h * 4]; rtb.CopyPixels(px, w * 4, 0);
                var rgb = new byte[w * h * 3];
                for (var i = 0; i < w * h; i++) { rgb[i * 3] = px[i * 4 + 2]; rgb[i * 3 + 1] = px[i * 4 + 1]; rgb[i * 3 + 2] = px[i * 4]; }
                r = new Scan(w, h, ms.ToArray(), rgb);
            }
            catch (Exception e) { ex = e; }
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (ex is not null) throw new InvalidOperationException("render failed", ex);
        return r!;
    }

    private static byte[] B(string s) => Encoding.Latin1.GetBytes(s);

    /// <summary>A one-page PDF whose only content is the image (JPEG = DCTDecode, or raw RGB = FlateDecode).</summary>
    private static void WriteImagePdf(string path, Scan scan, bool jpeg)
    {
        byte[] data; string dict;
        if (jpeg)
        {
            data = scan.Jpeg;
            dict = $"<< /Type /XObject /Subtype /Image /Width {scan.W} /Height {scan.H} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {data.Length} >>";
        }
        else
        {
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true)) z.Write(scan.Rgb);
            data = ms.ToArray();
            dict = $"<< /Type /XObject /Subtype /Image /Width {scan.W} /Height {scan.H} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {data.Length} >>";
        }
        var content = B("q 612 0 0 324 0 400 cm /Im1 Do Q");
        var objs = new List<byte[]>
        {
            B("<< /Type /Catalog /Pages 2 0 R >>"),
            B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /XObject << /Im1 4 0 R >> >> /Contents 5 0 R >>"),
            B(dict + "\nstream\n").Concat(data).Concat(B("\nendstream")).ToArray(),
            B($"<< /Length {content.Length} >>\nstream\n").Concat(content).Concat(B("\nendstream")).ToArray(),
        };
        using var f = File.Create(path);
        var offs = new List<long>();
        f.Write(B("%PDF-1.4\n"));
        for (var i = 0; i < objs.Count; i++) { offs.Add(f.Position); f.Write(B($"{i + 1} 0 obj\n")); f.Write(objs[i]); f.Write(B("\nendobj\n")); }
        var x = f.Position;
        f.Write(B($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n"));
        foreach (var o in offs) f.Write(B($"{o:0000000000} 00000 n \n"));
        f.Write(B($"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R >>\nstartxref\n{x}\n%%EOF\n"));
    }

    /// <summary>WPF draws NO glyphs while the Windows session is disconnected (seen 2026-12-15: an RDP session in state "Disc" rendered blank pages), so
    /// an OCR test then has nothing to read: it says so instead of failing on the environment.</summary>
    private static bool HasInk(Scan s)
    {
        // a real page is mostly white paper with some dark ink (a blank render is all one colour: all black when nothing was drawn)
        long white = 0, dark = 0, n = s.Rgb.Length / 3;
        for (var i = 0; i < s.Rgb.Length; i += 3)
        {
            if (s.Rgb[i] > 200 && s.Rgb[i + 1] > 200 && s.Rgb[i + 2] > 200) white++;
            else if (s.Rgb[i] < 100 && s.Rgb[i + 1] < 100 && s.Rgb[i + 2] < 100) dark++;
        }
        return white > n / 2 && dark > 0;
    }

    private static bool EnglishOcrInstalled()
    {
        try { return VAANI.Native.Screen.WindowsOcr.Languages().HasEnglish; } catch (Exception) { return false; }
    }

    [Fact]
    public void Without_ocr_a_scanned_pdf_gives_no_text()
    {
        KnowledgeLibraryService.ImageOcr = null;
        var bmp = Render(PageText);
        var pdf = Path.Combine(_dir, "docs", "scan.pdf");
        WriteImagePdf(pdf, bmp, jpeg: true);
        Assert.Equal("", KnowledgeLibraryService.ExtractPdfText(pdf));
    }

    [Fact]
    public async Task Without_ocr_the_scanned_pdf_is_listed_with_the_reason()
    {
        KnowledgeLibraryService.ImageOcr = null;
        var bmp = Render(PageText);
        WriteImagePdf(Path.Combine(_dir, "docs", "scan.pdf"), bmp, jpeg: true);
        var db = new VaaniDatabase(Path.Combine(_dir, "k.db"));
        await db.InitializeAsync();
        var lib = new KnowledgeLibraryService(db);
        var sum = await lib.IndexApprovedFolderAsync(Path.Combine(_dir, "docs"));
        Assert.Contains(sum.NoText, n => n.StartsWith("scan.pdf: no extractable text", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_windows_ocr_a_scanned_page_is_read(bool jpeg)
    {
        if (!EnglishOcrInstalled()) { _out.WriteLine("SKIPPED: no English OCR language on this PC"); return; }
        KnowledgeLibraryService.ImageOcr = VAANI.Native.Screen.WindowsOcr.RecognizeEncodedImageAsync;
        var bmp = Render(PageText);
        if (!HasInk(bmp)) { _out.WriteLine("SKIPPED: this session renders no text (disconnected Windows session)"); return; }
        var pdf = Path.Combine(_dir, "docs", jpeg ? "scan.pdf" : "scan-png.pdf");
        WriteImagePdf(pdf, bmp, jpeg);
        var text = KnowledgeLibraryService.ExtractPdfText(pdf);
        _out.WriteLine(text);
        Assert.Contains("4711", text);
        Assert.Contains("INVOICE", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Jaipur", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_scanned_pdf_is_indexed_and_found_by_search_with_ocr()
    {
        if (!EnglishOcrInstalled()) { _out.WriteLine("SKIPPED: no English OCR language on this PC"); return; }
        KnowledgeLibraryService.ImageOcr = VAANI.Native.Screen.WindowsOcr.RecognizeEncodedImageAsync;
        var bmp = Render(PageText);
        if (!HasInk(bmp)) { _out.WriteLine("SKIPPED: this session renders no text (disconnected Windows session)"); return; }
        WriteImagePdf(Path.Combine(_dir, "docs", "scan.pdf"), bmp, jpeg: true);
        var db = new VaaniDatabase(Path.Combine(_dir, "k.db"));
        await db.InitializeAsync();
        var lib = new KnowledgeLibraryService(db);
        var sum = await lib.IndexApprovedFolderAsync(Path.Combine(_dir, "docs"));
        Assert.Equal(1, sum.FilesIndexed);
        Assert.Empty(sum.NoText);
        Assert.Contains(await lib.SearchAsync("Jaipur warehouse"), h => h.Snippet.Contains("Jaipur", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_text_pdf_does_not_call_ocr()
    {
        var calls = 0;
        KnowledgeLibraryService.ImageOcr = (_, _) => { calls++; return Task.FromResult<string?>("SHOULD NOT APPEAR"); };
        var pdf = Path.Combine(_dir, "docs", "text.pdf");
        PdfKit.Write(pdf, 2, 50);
        var text = KnowledgeLibraryService.ExtractPdfText(pdf);
        Assert.Contains("PAGEMARK-1", text);
        Assert.Equal(0, calls);
        Assert.DoesNotContain("SHOULD NOT APPEAR", text);
    }

    [Fact]
    public void A_failing_ocr_never_breaks_the_reading()
    {
        KnowledgeLibraryService.ImageOcr = (_, _) => throw new InvalidOperationException("ocr down");
        var bmp = Render(PageText);
        var pdf = Path.Combine(_dir, "docs", "scan.pdf");
        WriteImagePdf(pdf, bmp, jpeg: true);
        Assert.Equal("", KnowledgeLibraryService.ExtractPdfText(pdf));
    }

    [Fact]
    public void A_real_pdf_with_embedded_cid_fonts_is_read_through_pdfpig()
    {
        const string real = @"C:\Docs\Runtimes_Same_Machine.pdf";
        if (!File.Exists(real)) { _out.WriteLine("SKIPPED: the owner's sample PDF is not on this PC"); return; }
        var text = KnowledgeLibraryService.ExtractPdfText(real);
        Assert.Contains("runtimes vs llama.cpp", text);
        Assert.True(text.Length > 5000);
    }
}
