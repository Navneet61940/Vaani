// Owner 2026-12-15 (voice document mode: "page 5 par jao", "is page ka summary"): the text of a file WITH its real pages when the format has them.
//   - PDF: every page through PdfPig (a page with no text but pictures goes through OCR when it is connected), numbered as in the file; an empty page
//     keeps its number (so "page 5" is the fifth page of the PDF, not the fifth page that had text);
//   - PowerPoint (.pptx and its forms): one "page" per slide ([slide N] markers of DocumentText), unit "slide";
//   - Excel (.xlsx and its forms): one "page" per sheet ([sheet name] markers), unit "sheet";
//   - anything else (Word, text, HTML, pictures, recordings, archives ...): ONE text without pages (Word files keep no page layout in the file: where a
//     page ends depends on the printer and fonts, so Vaani does not invent page numbers); the reader then offers its parts instead.
// Never throws: an unreadable file gives no pages + the reason (DocumentText.Extract's).
using System.Text.RegularExpressions;

namespace VAANI.Storage;

/// <summary>One page (or slide / sheet). <see cref="Number"/> = its number in the file, 1-based; <see cref="Label"/> = a sheet's name when it has one.</summary>
public sealed record DocumentPage(int Number, string Text, string? Label = null);

/// <summary>The text of a file in its pages. <see cref="Unit"/> = "page" / "slide" / "sheet", or null when the file has no pages (then
/// <see cref="Pages"/> holds ONE entry with the whole text).</summary>
public sealed record DocumentPaging(IReadOnlyList<DocumentPage> Pages, string? Unit, string Method, string? Why)
{
    public bool HasText => Pages.Any(p => !string.IsNullOrWhiteSpace(p.Text));
    public bool HasPages => Unit is not null;
}

public static partial class DocumentPages
{
    [GeneratedRegex(@"^\[(slide|sheet) ([^\]\n]{1,120})\]\n", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Marker();

    public static DocumentPaging Read(string path, CancellationToken ct = default, DocumentHooks? hooks = null)
    {
        try
        {
            if (File.Exists(path) && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase) && PdfPages(path, ct) is { } pdf) return pdf;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { /* PdfPig cannot open it: the whole-text reader below says what it can */ }
        var x = DocumentText.Extract(path, ct, hooks);
        if (!x.HasText) return new(Array.Empty<DocumentPage>(), null, x.Method, x.Why);
        var ext = Path.GetExtension(path);
        if (x.Method == "office" && (ext.StartsWith(".ppt", StringComparison.OrdinalIgnoreCase) || ext.StartsWith(".pps", StringComparison.OrdinalIgnoreCase)
            || ext.StartsWith(".pot", StringComparison.OrdinalIgnoreCase) || ext.StartsWith(".xl", StringComparison.OrdinalIgnoreCase)))
            if (Split(x.Text) is { } marked) return new(marked.Pages, marked.Unit, x.Method, null);
        return new(new[] { new DocumentPage(1, x.Text.Trim()) }, null, x.Method, null);
    }

    /// <summary>A text with [slide N] / [sheet name] markers as pages (text in front of the first marker belongs to the first page); null = no markers.</summary>
    public static (IReadOnlyList<DocumentPage> Pages, string Unit)? Split(string text)
    {
        var ms = Marker().Matches(text);
        if (ms.Count == 0) return null;
        var unit = ms[0].Groups[1].Value;
        var pages = new List<DocumentPage>();
        var lead = text[..ms[0].Index].Trim();
        for (var i = 0; i < ms.Count; i++)
        {
            var start = ms[i].Index + ms[i].Length;
            var end = i + 1 < ms.Count ? ms[i + 1].Index : text.Length;
            var body = text[start..end].Trim();
            if (i == 0 && lead.Length > 0) body = (lead + "\n" + body).Trim();
            var name = ms[i].Groups[2].Value.Trim();
            var number = unit == "slide" && int.TryParse(name, out var n) && n > 0 ? n : i + 1;
            pages.Add(new DocumentPage(number, body, unit == "sheet" ? name : null));
        }
        return (pages, unit);
    }

    private static DocumentPaging? PdfPages(string path, CancellationToken ct)
    {
        using var doc = UglyToad.PdfPig.PdfDocument.Open(path, new UglyToad.PdfPig.ParsingOptions { UseLenientParsing = true });
        var pages = new List<DocumentPage>();
        var ocr = KnowledgeLibraryService.ImageOcr;
        foreach (var page in doc.GetPages())
        {
            ct.ThrowIfCancellationRequested();
            var t = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page);
            if (string.IsNullOrWhiteSpace(t) && ocr is not null) t = KnowledgeLibraryService.OcrPageImages(page, ocr);
            pages.Add(new DocumentPage(page.Number, (t ?? "").Trim()));
        }
        if (!pages.Any(p => p.Text.Length > 0)) return null;   // nothing through PdfPig: the byte scanner of DocumentText gets its turn
        return new(pages, "page", "pdf", null);
    }
}
