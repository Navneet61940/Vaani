// Owner 2026-12-15 ("every document, all file types, no cap for any file size"): DocumentText reads every kind of file locally, and says why when a file
// has no text. Office / OpenDocument / EPUB files are built here byte by byte (no Office needed); pictures and recordings go through fake OCR / speech
// hooks (the real ones have their own live tests).
using System.IO.Compression;
using System.Text;
using VAANI.Storage;
using Xunit;

namespace VAANI.Tests.Documents;

[Collection("DocumentTextHooks")]
public sealed class DocumentTextTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-doctext-" + Guid.NewGuid().ToString("N"));

    public DocumentTextTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private string P(string name) => Path.Combine(_dir, name);

    internal static void Zip(string path, params (string Name, string Content)[] entries)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var e = zip.CreateEntry(name);
            using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
            w.Write(content);
        }
    }

    internal static void ZipBytes(string path, params (string Name, byte[] Content)[] entries)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var s = zip.CreateEntry(name).Open();
            s.Write(content);
        }
    }

    internal static void Docx(string path, params string[] paragraphs) => Zip(path,
        ("[Content_Types].xml", "<Types/>"),
        ("word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>"
            + string.Concat(paragraphs.Select(p => $"<w:p><w:r><w:t>{System.Security.SecurityElement.Escape(p)}</w:t></w:r></w:p>"))
            + "<w:p><w:r><w:instrText>HYPERLINK secret-field-code</w:instrText></w:r></w:p></w:body></w:document>"),
        ("word/styles.xml", "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:style><w:name w:val=\"StyleNameNotContent\"/></w:style></w:styles>"));

    [Fact]
    public void Word_paragraphs_each_on_a_line_without_field_codes_or_styles()
    {
        Docx(P("a.docx"), "Invoice 4711 for Jaipur", "Total 250 rupees");
        var x = DocumentText.Extract(P("a.docx"));
        Assert.Equal("office", x.Method);
        Assert.Contains("Invoice 4711 for Jaipur\nTotal 250 rupees", x.Text);
        Assert.DoesNotContain("secret-field-code", x.Text);
        Assert.DoesNotContain("StyleNameNotContent", x.Text);
    }

    [Fact]
    public void Excel_rows_resolve_shared_strings_and_name_the_sheet()
    {
        Zip(P("b.xlsx"),
            ("xl/workbook.xml", "<workbook xmlns=\"x\"><sheets><sheet name=\"Sales\"/><sheet name=\"Stock\"/></sheets></workbook>"),
            ("xl/sharedStrings.xml", "<sst xmlns=\"x\"><si><t>Item</t></si><si><t>Mango</t></si><si><r><t>Ba</t></r><r><t>nana</t></r></si></sst>"),
            ("xl/worksheets/sheet1.xml", "<worksheet xmlns=\"x\"><sheetData><row><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\"><v>42</v></c></row>"
                + "<row><c r=\"A2\" t=\"s\"><v>1</v></c><c r=\"B2\"><v>7.5</v></c></row></sheetData></worksheet>"),
            ("xl/worksheets/sheet2.xml", "<worksheet xmlns=\"x\"><sheetData><row><c r=\"A1\" t=\"s\"><v>2</v></c><c r=\"B1\" t=\"inlineStr\"><is><t>low</t></is></c></row></sheetData></worksheet>"));
        var x = DocumentText.Extract(P("b.xlsx")).Text;
        Assert.Contains("[sheet Sales]\nA1=Item\tB1=42\nA2=Mango\tB2=7.5", x);
        Assert.Contains("[sheet Stock]\nA1=Banana\tB1=low", x);
    }

    [Fact]
    public void PowerPoint_slides_in_number_order_then_notes()
    {
        string Slide(string t) => $"<p:sld xmlns:p=\"p\" xmlns:a=\"a\"><a:p><a:r><a:t>{t}</a:t></a:r></a:p></p:sld>";
        Zip(P("c.pptx"), ("ppt/slides/slide10.xml", Slide("tenth")), ("ppt/slides/slide2.xml", Slide("second")), ("ppt/slides/slide1.xml", Slide("first")),
            ("ppt/notesSlides/notesSlide1.xml", Slide("speaker note")));
        var x = DocumentText.Extract(P("c.pptx")).Text;
        Assert.True(x.IndexOf("first", StringComparison.Ordinal) < x.IndexOf("second", StringComparison.Ordinal));
        Assert.True(x.IndexOf("second", StringComparison.Ordinal) < x.IndexOf("tenth", StringComparison.Ordinal));
        Assert.Contains("[slide 2]", x);
        Assert.Contains("speaker note", x);
    }

    [Fact]
    public void OpenDocument_text_and_headers()
    {
        Zip(P("d.odt"),
            ("content.xml", "<office:document-content xmlns:office=\"o\" xmlns:text=\"t\"><office:body><text:h>Chapter One</text:h><text:p>Delhi<text:s/>office<text:tab/>open</text:p></office:body></office:document-content>"),
            ("styles.xml", "<office:document-styles xmlns:office=\"o\" xmlns:style=\"s\" xmlns:text=\"t\"><style:master-page><style:header><text:p>Company header</text:p></style:header></style:master-page></office:document-styles>"));
        var x = DocumentText.Extract(P("d.odt"));
        Assert.Equal("opendocument", x.Method);
        Assert.Contains("Chapter One\nDelhi office\topen", x.Text);
        Assert.Contains("Company header", x.Text);
    }

    [Fact]
    public void Epub_in_spine_order_with_tags_removed()
    {
        Zip(P("e.epub"),
            ("META-INF/container.xml", "<container><rootfiles><rootfile full-path=\"OEBPS/book.opf\"/></rootfiles></container>"),
            ("OEBPS/book.opf", "<package><manifest><item id=\"b\" href=\"ch2.xhtml\"/><item id=\"a\" href=\"ch1.xhtml\"/></manifest><spine><itemref idref=\"a\"/><itemref idref=\"b\"/></spine></package>"),
            ("OEBPS/ch2.xhtml", "<html><body><p>Second chapter</p></body></html>"),
            ("OEBPS/ch1.xhtml", "<html><head><style>p{}</style></head><body><p>First &amp; best</p></body></html>"));
        var x = DocumentText.Extract(P("e.epub")).Text;
        Assert.True(x.IndexOf("First & best", StringComparison.Ordinal) >= 0 && x.IndexOf("First", StringComparison.Ordinal) < x.IndexOf("Second chapter", StringComparison.Ordinal));
        Assert.DoesNotContain("p{}", x);
    }

    [Fact]
    public void Html_keeps_visible_text_only()
    {
        File.WriteAllText(P("f.html"), "<html><head><title>T</title><script>var secret=1;</script><style>.x{}</style></head><body><h1>Report</h1><p>Line&nbsp;one<br>Line two</p><table><tr><td>a</td><td>b</td></tr></table><!-- hidden --></body></html>");
        var x = DocumentText.Extract(P("f.html")).Text;
        Assert.Contains("Report", x);
        Assert.Contains("Line one".Replace(' ', ' '), x);
        Assert.Contains("Line two", x);
        Assert.DoesNotContain("secret", x);
        Assert.DoesNotContain("hidden", x);
        Assert.DoesNotContain("<", x);
    }

    [Fact]
    public void Rtf_text_without_control_words_fonts_or_colours()
    {
        File.WriteAllText(P("g.rtf"), @"{\rtf1\ansi\ansicpg1252{\fonttbl{\f0 Arial;}}{\colortbl;\red255\green0\blue0;}\f0 Hello \b World\b0\par Caf\'e9 \u2325?x {\*\generator Riched20;}end}");
        var x = DocumentText.Extract(P("g.rtf"));
        Assert.Equal("rtf", x.Method);
        Assert.Contains("Hello World", x.Text);
        Assert.Contains("Café", x.Text);
        Assert.True(x.Text.Contains("कx"), x.Text);   // \u2325 is DECIMAL in RTF: U+0915 (Devanagari KA)
        Assert.Contains("end", x.Text);
        Assert.DoesNotContain("Arial", x.Text);
        Assert.DoesNotContain("red255", x.Text);
        Assert.DoesNotContain("Riched", x.Text);
    }

    [Theory]
    [InlineData("server.log")]
    [InlineData("notes")]
    [InlineData("mail.eml")]
    [InlineData("data.tsv")]
    [InlineData("Program.fs")]
    public void Any_text_file_of_any_extension_is_read(string name)
    {
        File.WriteAllText(P(name), "line one\nkhazana 99\n");
        var x = DocumentText.Extract(P(name));
        Assert.Equal("text", x.Method);
        Assert.Contains("khazana 99", x.Text);
    }

    [Fact]
    public void Utf16_text_is_read()
    {
        File.WriteAllText(P("u16.txt"), "नमस्ते duniya", Encoding.Unicode);
        Assert.Contains("नमस्ते duniya", DocumentText.Extract(P("u16.txt")).Text);
    }

    [Fact]
    public void Binary_and_old_formats_give_no_text_with_the_reason()
    {
        File.WriteAllBytes(P("blob.bin"), new byte[] { 1, 0, 2, 0, 3 });
        File.WriteAllBytes(P("old.doc"), new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0, 0 });
        File.WriteAllBytes(P("empty.txt"), Array.Empty<byte>());
        var bin = DocumentText.Extract(P("blob.bin"));
        Assert.False(bin.HasText);
        Assert.Contains("binary file (.bin)", bin.Why);
        Assert.Contains("could not be opened", DocumentText.Extract(P("old.doc"), default, new DocumentHooks(null, null)).Why);   // a damaged old Office file says why
        Assert.Contains("empty", DocumentText.Extract(P("empty.txt")).Why);
        Assert.Contains("does not exist", DocumentText.Extract(P("missing.pdf")).Why);
    }

    [Fact]
    public void Pictures_go_through_ocr_and_say_so_when_it_is_missing_or_finds_nothing()
    {
        File.WriteAllBytes(P("scan.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 });
        Assert.Contains("needs OCR", DocumentText.Extract(P("scan.png"), default, new DocumentHooks(null, null)).Why);
        byte[]? seen = null;
        var x = DocumentText.Extract(P("scan.png"), default, new DocumentHooks((b, _) => { seen = b; return Task.FromResult<string?>("BILL 77"); }, null));
        Assert.Equal("ocr", x.Method);
        Assert.Equal("BILL 77", x.Text);
        Assert.Equal(7, seen!.Length);   // the whole file, not a cut
        Assert.Contains("cannot describe a photo", DocumentText.Extract(P("scan.png"), default, new DocumentHooks((_, _) => Task.FromResult<string?>(null), null)).Why);
        Assert.Contains("OCR could not read it", DocumentText.Extract(P("scan.png"), default, new DocumentHooks((_, _) => throw new InvalidOperationException("x"), null)).Why);
    }

    [Fact]
    public void Recordings_go_through_speech_and_say_so_when_it_is_missing()
    {
        File.WriteAllBytes(P("talk.mp3"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(P("clip.mp4"), new byte[] { 1, 2, 3 });
        Assert.Contains("speech engine", DocumentText.Extract(P("talk.mp3"), default, new DocumentHooks(null, null)).Why);
        var hooks = new DocumentHooks(null, (path, _) => Task.FromResult(path.EndsWith(".mp4") ? new MediaText(null, "no sound") : new MediaText("meeting at ten", null)));
        var x = DocumentText.Extract(P("talk.mp3"), default, hooks);
        Assert.Equal("speech", x.Method);
        Assert.Equal("meeting at ten", x.Text);
        Assert.Equal("no sound", DocumentText.Extract(P("clip.mp4"), default, hooks).Why);
    }

    [Fact]
    public void Zip_reads_every_file_inside_by_its_kind_including_nested_archives()
    {
        var inner = P("inner.zip");
        Zip(inner, ("deep.txt", "deep secret word ozone"));
        var docx = P("w.docx");
        Docx(docx, "word inside zip");
        ZipBytes(P("pack.zip"), ("readme.txt", Encoding.UTF8.GetBytes("top level kiwi")), ("docs/w.docx", File.ReadAllBytes(docx)),
            ("nested/inner.zip", File.ReadAllBytes(inner)), ("tool.exe", new byte[] { 0x4D, 0x5A, 0, 0 }));
        var x = DocumentText.Extract(P("pack.zip"));
        Assert.Equal("zip", x.Method);
        Assert.Contains("== readme.txt ==\ntop level kiwi", x.Text);
        Assert.Contains("word inside zip", x.Text);
        Assert.Contains("ozone", x.Text);
        Assert.Contains("tool.exe: a program file (.exe), not a document", x.Text);
    }

    [Fact]
    public void Streamed_parts_of_a_big_text_file_lose_nothing_and_fit_the_part_size()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 200_000; i++) sb.Append("row ").Append(i).Append(i % 7 == 0 ? " a much longer line with several words to vary the length\n" : "\n");
        File.WriteAllText(P("big.csv"), sb.ToString());
        var parts = DocumentText.ReadParts(P("big.csv"), 18_000).ToList();
        Assert.True(parts.Count > 100);
        Assert.All(parts, p => Assert.True(p.Length <= 18_000));
        Assert.Equal(sb.ToString(), string.Concat(parts));
        Assert.All(parts.Take(parts.Count - 1), p => Assert.EndsWith("\n", p));   // cut at a line end
        Assert.True(DocumentText.IsStreamableText(P("big.csv")));
    }

    [Fact]
    public void Split_parts_lose_nothing_even_without_spaces()
    {
        var text = new string('x', 5000) + " tail words here\nlast";
        var parts = DocumentText.SplitParts(text, 1000).ToList();
        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts, p => Assert.True(p.Length <= 1000));
    }

    [Fact]
    public async Task Knowledge_library_indexes_every_kind_and_every_file_without_a_200_file_cap()
    {
        var docs = P("lib");
        Directory.CreateDirectory(docs);
        for (var i = 0; i < 230; i++) File.WriteAllText(Path.Combine(docs, $"n{i:D3}.log"), $"entry {i} pomegranate{i}");
        File.WriteAllText(Path.Combine(docs, "letter.rtf"), @"{\rtf1\ansi rtfword quince\par}");
        File.WriteAllBytes(Path.Combine(docs, "x.bin"), new byte[] { 0, 1, 0 });
        var db = new VaaniDatabase(Path.Combine(_dir, "k.db"));
        await db.InitializeAsync();
        var lib = new KnowledgeLibraryService(db);
        var sum = await lib.IndexApprovedFolderAsync(docs);
        Assert.Equal(231, sum.FilesIndexed);
        Assert.Contains(sum.NoText, n => n.StartsWith("x.bin: a binary file", StringComparison.Ordinal));
        Assert.Contains((await lib.SearchAsync("quince")), h => h.FilePath.EndsWith("letter.rtf", StringComparison.Ordinal));
        Assert.Contains((await lib.SearchAsync("pomegranate229")), h => h.FilePath.EndsWith("n229.log", StringComparison.Ordinal));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}

[CollectionDefinition("DocumentTextHooks", DisableParallelization = true)]
public sealed class DocumentTextHooksCollection { }
