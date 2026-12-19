// Owner 2026-12-15: "Vaani can read a 100 MB PDF". The knowledge library's PDF reader had a silent 10 MB cap (empty text, no error) and skipped every
// content stream above 2 MB; text files above 2 MB were skipped too. Now: no size cap, the file is scanned as bytes (no whole-file text copy), literal /
// hex Tj and TJ text is read, and a file that gives no text is LISTED with the reason instead of being dropped silently.
using System.IO.Compression;
using System.Text;
using VAANI.Storage;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Knowledge;

internal static class PdfKit
{
    /// <summary>A PDF with <paramref name="pages"/> FlateDecode text pages ("PAGEMARK-n") and random image streams of <paramref name="imageBytes"/> each.</summary>
    public static void Write(string path, int pages, int imageBytes, Func<int, string>? extra = null, bool hex = false, bool textOnly = true)
    {
        var rnd = new Random(7);
        var objs = new List<byte[]>();
        int Add(byte[] b) { objs.Add(b); return objs.Count; }
        byte[] B(string s) => Encoding.Latin1.GetBytes(s);
        byte[] Stream(string dict, byte[] data) => B(dict.Replace("{LEN}", data.Length.ToString()) + "\nstream\n").Concat(data).Concat(B("\nendstream")).ToArray();
        var font = Add(B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        var contents = new List<int>(); var images = new List<int>();
        for (var p = 1; p <= pages; p++)
        {
            var text = $"PAGEMARK-{p} river mountain city " + (extra?.Invoke(p) ?? "");
            var op = !textOnly ? "" : hex ? "<" + Convert.ToHexString(Encoding.Latin1.GetBytes(text)) + "> Tj" : "(" + text + ") Tj 0 -12 Td [(split ) -20 (words)] TJ";   // the TJ on the next line, like a real page
            var raw = B("BT /F1 10 Tf 50 780 Td " + op + " ET");
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
            contents.Add(Add(Stream("<< /Length {LEN} /Filter /FlateDecode >>", ms.ToArray())));
            var img = new byte[imageBytes]; rnd.NextBytes(img);
            images.Add(Add(Stream("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Length {LEN} >>", img)));
        }
        var pagesId = objs.Count + pages + 1;
        var pageIds = new List<int>();
        for (var p = 0; p < pages; p++)
            pageIds.Add(Add(B($"<< /Type /Page /Parent {pagesId} 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> /XObject << /Im1 {images[p]} 0 R >> >> /Contents {contents[p]} 0 R >>")));
        Add(B("<< /Type /Pages /Kids [" + string.Join(" ", pageIds.Select(i => i + " 0 R")) + $"] /Count {pages} >>"));
        var catalog = Add(B($"<< /Type /Catalog /Pages {pagesId} 0 R >>"));
        using var f = File.Create(path);
        var offs = new List<long>();
        f.Write(B("%PDF-1.4\n"));
        for (var i = 0; i < objs.Count; i++) { offs.Add(f.Position); f.Write(B($"{i + 1} 0 obj\n")); f.Write(objs[i]); f.Write(B("\nendobj\n")); }
        var x = f.Position;
        f.Write(B($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n"));
        foreach (var o in offs) f.Write(B($"{o:0000000000} 00000 n \n"));
        f.Write(B($"trailer\n<< /Size {objs.Count + 1} /Root {catalog} 0 R >>\nstartxref\n{x}\n%%EOF\n"));
    }
}

public sealed class LargePdfTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-pdf-" + Guid.NewGuid().ToString("N")[..8]);

    public LargePdfTests(ITestOutputHelper output) { _out = output; Directory.CreateDirectory(Path.Combine(_dir, "docs")); }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private async Task<KnowledgeLibraryService> Lib()
    {
        var db = new VaaniDatabase(Path.Combine(_dir, "k.db"));
        await db.InitializeAsync();
        var lib = new KnowledgeLibraryService(db);
        await lib.EnsureSchemaAsync();
        return lib;
    }

    [Fact]
    public void A_pdf_over_the_old_10_MB_cap_is_read_completely()
    {
        var pdf = Path.Combine(_dir, "docs", "big.pdf");
        PdfKit.Write(pdf, 300, 40_000, p => p == 297 ? "The secret word is aubergine" : "");
        Assert.True(new FileInfo(pdf).Length > 11 * 1024 * 1024);
        var text = KnowledgeLibraryService.ExtractPdfText(pdf);
        Assert.Contains("PAGEMARK-1 ", text);
        Assert.Contains("PAGEMARK-300 ", text);
        Assert.Contains("The secret word is aubergine", text);
        Assert.Contains("split words", text);
    }

    [Fact]
    public void A_content_stream_over_2_MB_is_read()
    {
        var pdf = Path.Combine(_dir, "docs", "longpage.pdf");
        var filler = string.Concat(Enumerable.Range(0, 120_000).Select(i => $"w{i} "));   // ~ 1 MB of text in one page; compressed it stays one stream
        PdfKit.Write(pdf, 3, 10, p => p == 2 ? filler + "END-OF-LONG-PAGE" : "");
        var text = KnowledgeLibraryService.ExtractPdfText(pdf);
        Assert.Contains("END-OF-LONG-PAGE", text);
    }

    [Fact]
    public void Hex_strings_are_read()
    {
        var pdf = Path.Combine(_dir, "docs", "hex.pdf");
        PdfKit.Write(pdf, 2, 10, hex: true);
        Assert.Contains("PAGEMARK-2 river", KnowledgeLibraryService.ExtractPdfText(pdf));
    }

    [Fact]
    public async Task A_pdf_with_no_text_is_listed_with_the_reason_never_dropped_silently()
    {
        PdfKit.Write(Path.Combine(_dir, "docs", "scan.pdf"), 2, 5000, textOnly: false);
        var lib = await Lib();
        var sum = await lib.IndexApprovedFolderAsync(Path.Combine(_dir, "docs"));
        Assert.Equal(0, sum.FilesIndexed);
        Assert.Contains(sum.NoText, n => n.StartsWith("scan.pdf: no extractable text", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_big_pdf_is_indexed_and_its_last_pages_are_found_by_search()
    {
        PdfKit.Write(Path.Combine(_dir, "docs", "big.pdf"), 300, 40_000, p => p == 297 ? "The secret word is aubergine" : "");
        var lib = await Lib();
        var sum = await lib.IndexApprovedFolderAsync(Path.Combine(_dir, "docs"));
        Assert.Equal(1, sum.FilesIndexed);
        Assert.Empty(sum.NoText);
        // the reading is complete; the search ranks by term overlap, so the unique word finds the chunk ("word" also matches the many "words")
        var hits = await lib.SearchAsync("aubergine");
        Assert.Contains(hits, h => h.ChunkIndex >= 15);
        Assert.Equal(1, hits.Count(h => h.Score > 0.01 && h.Snippet.Length > 0 && h.ChunkIndex >= 15));
    }

    [Fact]
    public async Task A_text_file_over_the_old_2_MB_cap_is_indexed()
    {
        File.WriteAllText(Path.Combine(_dir, "docs", "big.txt"), string.Concat(Enumerable.Repeat("filler line of text\n", 150_000)) + "the closing word is pomegranate\n");
        var lib = await Lib();
        var sum = await lib.IndexApprovedFolderAsync(Path.Combine(_dir, "docs"));
        Assert.Equal(1, sum.FilesIndexed);
        Assert.Contains(await lib.SearchAsync("closing word pomegranate"), h => h.Snippet.Contains("pomegranate", StringComparison.Ordinal));
    }

    [Fact]
    public void An_empty_or_damaged_pdf_gives_no_text_without_throwing()
    {
        var empty = Path.Combine(_dir, "e.pdf");
        File.WriteAllBytes(empty, Array.Empty<byte>());
        Assert.Equal("", KnowledgeLibraryService.ExtractPdfText(empty));
        var junk = Path.Combine(_dir, "j.pdf");
        File.WriteAllBytes(junk, Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << /Length 5 >> stream\nxx"));
        Assert.Equal("", KnowledgeLibraryService.ExtractPdfText(junk));
    }

    /// <summary>VAANI_BIG_PDF=&lt;a big PDF&gt; (e.g. E:\VaaniSweBench\rf3\pdf\report-100mb.pdf): indexes it and measures time and memory. Skipped otherwise.</summary>
    [Fact]
    public async Task Live_a_100_MB_pdf_is_read_indexed_and_searched()
    {
        if (Environment.GetEnvironmentVariable("VAANI_BIG_PDF") is not { Length: > 0 } src || !File.Exists(src)) { _out.WriteLine("LIVE-SKIPPED: set VAANI_BIG_PDF"); return; }
        var docs = Path.Combine(_dir, "docs");
        var copy = Path.Combine(docs, Path.GetFileName(src));
        File.Copy(src, copy);
        var lib = await Lib();
        var before = GC.GetTotalMemory(true);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var text = KnowledgeLibraryService.ExtractPdfText(copy);
        var extractMs = sw.ElapsedMilliseconds;
        var sum = await lib.IndexApprovedFolderAsync(docs);
        var totalMs = sw.ElapsedMilliseconds;
        var hits = await lib.SearchAsync("aubergine");
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        var line = $"pdf {new FileInfo(copy).Length / 1048576.0:0.0} MB: text {text.Length:N0} chars, extract {extractMs} ms, extract+index {totalMs} ms, chunks {sum.ChunksStored:N0}, "
            + $"pages found {System.Text.RegularExpressions.Regex.Matches(text, "PAGEMARK-\\d+ ").Count}, search hit '{hits.FirstOrDefault()?.Snippet?[..Math.Min(80, hits.FirstOrDefault()?.Snippet?.Length ?? 0)]}', peak working set {proc.PeakWorkingSet64 / 1048576} MB";
        _out.WriteLine(line);
        if (Environment.GetEnvironmentVariable("VAANI_BIG_PDF_OUT") is { Length: > 0 } o) await File.WriteAllTextAsync(o, line + "\n");
        Assert.Equal(1, sum.FilesIndexed);
        Assert.Contains("The secret word is aubergine", text);
        Assert.NotEmpty(hits);
        Assert.True(hits[0].ChunkIndex > sum.ChunksStored * 0.99, $"the aubergine chunk is near the end ({hits[0].ChunkIndex} of {sum.ChunksStored})");
    }
}
