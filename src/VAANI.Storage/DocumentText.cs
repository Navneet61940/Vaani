// Owner 2026-12-15 ("vaani can locally understand all files, every document, no cap for any file size"): ONE local text reader for every file
// Vaani is given, used by the knowledge library (indexing a folder) and by read_document (answering a question about a file / folder in chat).
// Nothing leaves the PC. What each kind gives:
//   - plain text of any extension (code, Markdown, CSV, JSON, logs, .eml mail, ...): the file's text; a file with no extension Vaani knows is read
//     as text when its first bytes are text (no NUL byte, or a UTF-16 BOM);
//   - PDF: PdfPig, else the byte scanner; scanned pages through OCR (KnowledgeLibraryService.ImageOcr);
//   - Office OpenXML (.docx/.xlsx/.pptx and their macro / template forms): paragraphs, sheet rows (shared strings resolved), slide text;
//   - OpenDocument (.odt/.ods/.odp/.odg), EPUB, HTML / XHTML (tags, scripts and styles removed), RTF (control words removed);
//   - pictures (.png/.jpg/.bmp/.gif/.tif incl. every TIFF page/.webp/.heic/.ico): their TEXT through Windows' offline OCR (a picture with no text gives
//     no text: Vaani cannot "see" a photo, and says so);
//   - audio / video (.wav/.mp3/.m4a/.wma/.aac/.flac/.mp4/.mov/.wmv/.avi/.mkv/...): the spoken words through Vaani's offline Whisper
//     (<see cref="MediaTranscriber"/>; the picture track of a video is not understood);
//   - ZIP, 7z, RAR, TAR, GZip, BZip2, XZ archives: every file inside, each by its own kind (nested archives too);
//   - old Word / Excel / PowerPoint 97-2003 (.doc/.xls/.ppt) and Outlook .msg (with its attachments): Formats.LegacyOffice;
//   - ANY other type: Windows' own text filter for it when this PC has one (installed apps register theirs, so new types work without a change to
//     Vaani), else the readable text strings inside the file, labelled as such; programs are named, not read. A file with nothing readable says why.
// There is no size cap: a text file is streamed part by part (ReadParts); other kinds are limited only by what the format's library / memory can hold,
// and a failure says why.
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace VAANI.Storage;

/// <summary>The spoken words of an audio / video file, or null text + the reason.</summary>
public sealed record MediaText(string? Text, string? Why);

/// <summary>The text of one file and how it was read (<see cref="Method"/>: text, pdf, office, opendocument, epub, html, rtf, ocr, speech, zip).</summary>
/// <summary>The OCR and speech engines one read uses (null engine = not connected). <see cref="Current"/> = the ones the runtime set.</summary>
public sealed record DocumentHooks(Func<byte[], CancellationToken, Task<string?>>? Ocr, Func<string, CancellationToken, Task<MediaText>>? Media)
{
    public static DocumentHooks Current => new(KnowledgeLibraryService.ImageOcr, DocumentText.MediaTranscriber);
}

public sealed record DocumentExtract(string Text, string Method, string? Why)
{
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
}

public static partial class DocumentText
{
    public static readonly IReadOnlySet<string> OpenXmlExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".docx", ".docm", ".dotx", ".dotm", ".xlsx", ".xlsm", ".xltx", ".xltm", ".pptx", ".pptm", ".ppsx", ".ppsm", ".potx", ".potm" };
    public static readonly IReadOnlySet<string> OpenDocumentExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".odt", ".ods", ".odp", ".odg", ".ott", ".ots", ".otp" };
    public static readonly IReadOnlySet<string> HtmlExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".html", ".htm", ".xhtml", ".mht", ".mhtml" };
    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".heif", ".ico", ".dib" };
    public static readonly IReadOnlySet<string> MediaExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".wav", ".mp3", ".m4a", ".aac", ".wma", ".flac", ".ogg", ".opus", ".amr", ".3gp", ".3g2", ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".mpg", ".mpeg", ".ts", ".asf" };
    public static readonly IReadOnlySet<string> ArchiveExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".zip" };

    /// <summary>Binary formats Vaani has no reader for, with the reason it says (anything else binary gets a general reason).</summary>
    /// <summary>Programs and machine code: not documents (their names are said, their bytes are not read as text).</summary>
    public static readonly IReadOnlySet<string> ProgramExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".sys", ".ocx", ".drv", ".so", ".dylib", ".o", ".obj", ".lib", ".a", ".pdb", ".class", ".pyc", ".wasm", ".msi", ".cab" };
    /// <summary>Old Office / Outlook files (Compound File Binary): read by LegacyOffice.</summary>
    public static readonly IReadOnlySet<string> LegacyOfficeExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".doc", ".dot", ".xls", ".xlt", ".ppt", ".pps", ".pot", ".msg" };
    /// <summary>Archives read through SharpCompress (MIT): every file inside, each by its own kind.</summary>
    public static readonly IReadOnlySet<string> OtherArchiveExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2", ".xz", ".txz", ".lz", ".zst" };

    /// <summary>Speech to text for an audio / video file (set once by the runtime to Vaani's offline Whisper). Null = no speech engine: such files give
    /// no text and say why.</summary>
    public static Func<string, CancellationToken, Task<MediaText>>? MediaTranscriber { get; set; }

    /// <summary>Owner 2026-12-15 (self-written readers): the text through a reader Vaani wrote, tested and pinned for this file's type, or null (none
    /// approved). Set once by the runtime (VAANI.Wiring.Documents.ReaderExtensions).</summary>
    public static Func<string, CancellationToken, string?>? ExtensionReader { get; set; }

    /// <summary>True when Vaani reads this file's type with her own built-in readers (no filter, no strings fallback needed).</summary>
    public static bool HasBuiltInReader(string path)
    {
        var ext = Path.GetExtension(path);
        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase) || OpenXmlExtensions.Contains(ext) || OpenDocumentExtensions.Contains(ext)
            || HtmlExtensions.Contains(ext) || ImageExtensions.Contains(ext) || MediaExtensions.Contains(ext) || ArchiveExtensions.Contains(ext)
            || OtherArchiveExtensions.Contains(ext) || LegacyOfficeExtensions.Contains(ext) || ProgramExtensions.Contains(ext)
            || string.Equals(ext, ".epub", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".rtf", StringComparison.OrdinalIgnoreCase)) return true;
        try { return Formats.CompoundFile.IsCompoundFile(path) || LooksLikeText(path); } catch (Exception) { return false; }
    }

    /// <summary>The text of a file (never throws; an unreadable file gives empty text + the reason).</summary>
    public static DocumentExtract Extract(string path, CancellationToken ct = default, DocumentHooks? hooks = null) => Extract(path, ct, hooks ?? DocumentHooks.Current, 0);

    private static DocumentExtract Extract(string path, CancellationToken ct, DocumentHooks hooks, int depth)
    {
        var ext = Path.GetExtension(path);
        try
        {
            if (!File.Exists(path)) return new("", "none", "the file does not exist");
            if (new FileInfo(path).Length == 0) return new("", "none", "the file is empty");
            if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
                return Done(KnowledgeLibraryService.ExtractPdfText(path), "pdf", KnowledgeLibraryService.ImageOcr is null
                    ? "no extractable text (a scanned PDF needs OCR, which is not connected here)" : "no extractable text, and OCR found no words on its pages");
            if (OpenXmlExtensions.Contains(ext)) return Done(ExtractOpenXml(path), "office", "the Office file holds no text");
            if (OpenDocumentExtensions.Contains(ext)) return Done(ExtractOpenDocument(path), "opendocument", "the OpenDocument file holds no text");
            if (string.Equals(ext, ".epub", StringComparison.OrdinalIgnoreCase)) return Done(ExtractEpub(path), "epub", "the e-book holds no text");
            if (HtmlExtensions.Contains(ext)) return Done(HtmlToText(ReadAllTextSmart(path)), "html", "the page holds no text");
            if (string.Equals(ext, ".rtf", StringComparison.OrdinalIgnoreCase)) return Done(RtfToText(ReadAllTextSmart(path)), "rtf", "the RTF file holds no text");
            if (ImageExtensions.Contains(ext)) return ExtractImage(path, hooks.Ocr, ct);
            if (MediaExtensions.Contains(ext)) return ExtractMedia(path, hooks.Media, ct);
            if (ArchiveExtensions.Contains(ext)) return ExtractZip(path, ct, hooks, depth);
            if (OtherArchiveExtensions.Contains(ext)) return ExtractArchive(path, ct, hooks, depth);
            if (LegacyOfficeExtensions.Contains(ext) || Formats.CompoundFile.IsCompoundFile(path)) return ExtractCompound(path, ct, hooks, depth);
            if (LooksLikeText(path)) return Done(ReadAllTextSmart(path), "text", "the file holds only blank text");
            if (ProgramExtensions.Contains(ext)) return new("", "none", $"a program file ({ext}), not a document");
            // owner 2026-12-15 ("do not miss any file; new types too"): a type Vaani has no reader for -> Windows' own filter for it (installed apps add
            // theirs), then the readable text strings inside the file, said as such
            // a reader Vaani wrote and tested herself for this type (add_file_reader), pinned by its hash
            if (ExtensionReader is { } ext2 && ext2(path, ct) is { } own && Readable(own)) return new(own.Trim(), "own-reader", null);
            if (Formats.WindowsFilter.Read(path, ct) is { } filtered && Readable(filtered)) return new(filtered, "windows-filter", null);
            if (TextStrings(path) is { Length: > 0 } strings)
                return new("[text strings found inside a " + (ext.Length == 0 ? "file with no extension" : ext + " file") + " whose format Vaani has no reader for; they may be partial or out of order]\n" + strings, "strings", null);
            return new("", "none", $"a binary file ({(ext.Length == 0 ? "no extension" : ext)}) with no readable text, and no Windows filter for its type on this PC");
        }
        catch (OperationCanceledException) { throw; }
        catch (OutOfMemoryException) { return new("", "none", "too large to hold in memory at once on this PC"); }
        catch (Exception ex) { return new("", "none", "could not be read (" + ex.GetType().Name + ": " + ex.Message + ")"); }
    }

    private static DocumentExtract Done(string? text, string method, string whyEmpty) =>
        string.IsNullOrWhiteSpace(text) ? new("", method, whyEmpty) : new(text, method, null);

    /// <summary>True when the file's first bytes are text: a UTF-16 BOM, or (in the first 64 KB) no NUL byte and at most 2 % control bytes.</summary>
    public static bool LooksLikeText(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var head = new byte[64 * 1024];
        var n = fs.Read(head, 0, head.Length);
        if (n >= 2 && ((head[0] == 0xFF && head[1] == 0xFE) || (head[0] == 0xFE && head[1] == 0xFF))) return true;
        if (Array.IndexOf(head, (byte)0, 0, n) >= 0) return false;
        // no NUL is not enough (compressed data can have none): real text has almost no control bytes besides tab / line ends / form feed / escape
        var control = 0;
        for (var i = 0; i < n; i++) { var b = head[i]; if ((b < 0x20 && b is not (9 or 10 or 12 or 13 or 27)) || b == 0x7F) control++; }
        return control <= n / 50;
    }

    /// <summary>A text file's text (BOM honoured, UTF-8 otherwise).</summary>
    public static string ReadAllTextSmart(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>True when the file is plain text that <see cref="ReadParts"/> streams without loading it whole.</summary>
    public static bool IsStreamableText(string path)
    {
        var ext = Path.GetExtension(path);
        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase) || OpenXmlExtensions.Contains(ext) || OpenDocumentExtensions.Contains(ext)
            || HtmlExtensions.Contains(ext) || ImageExtensions.Contains(ext) || MediaExtensions.Contains(ext) || ArchiveExtensions.Contains(ext)
            || OtherArchiveExtensions.Contains(ext) || LegacyOfficeExtensions.Contains(ext)
            || string.Equals(ext, ".epub", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".rtf", StringComparison.OrdinalIgnoreCase)) return false;
        try { return File.Exists(path) && LooksLikeText(path); } catch (Exception) { return false; }
    }

    /// <summary>A plain-text file in parts of about <paramref name="partChars"/> characters, cut at a line end (else a space) when there is one, read
    /// as a stream: ANY size works. Every character is in exactly one part.</summary>
    public static IEnumerable<string> ReadParts(string path, int partChars)
    {
        partChars = Math.Max(200, partChars);
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buf = new char[partChars];
        var carry = "";   // always shorter than a part (a cut is in the second half)
        while (true)
        {
            var want = partChars - carry.Length;
            var n = reader.ReadBlock(buf, 0, want);
            var s = carry + new string(buf, 0, n);
            if (n < want || reader.EndOfStream)
            {
                if (s.Length > 0) yield return s;
                yield break;
            }
            var cut = CutPoint(s);
            yield return s[..cut];
            carry = s[cut..];
        }
    }

    /// <summary>A text in parts of about <paramref name="partChars"/> characters, cut at a line end (else a space). Every character is in exactly one part.</summary>
    public static IEnumerable<string> SplitParts(string text, int partChars)
    {
        partChars = Math.Max(200, partChars);
        var pos = 0;
        while (pos < text.Length)
        {
            if (text.Length - pos <= partChars) { yield return text[pos..]; yield break; }
            var window = text.Substring(pos, partChars);
            var cut = CutPoint(window);
            yield return window[..cut];
            pos += cut;
        }
    }

    /// <summary>The last line end in the second half of the window, else the last space there, else the whole window.</summary>
    private static int CutPoint(string s)
    {
        var half = s.Length / 2;
        var nl = s.LastIndexOf('\n');
        if (nl >= half) return nl + 1;
        var sp = s.LastIndexOf(' ');
        if (sp >= half) return sp + 1;
        return s.Length;
    }

    // ---------------- Office OpenXML ----------------

    private static string ExtractOpenXml(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext.StartsWith(".xl", StringComparison.Ordinal)) return ExtractXlsx(zip);
        var sb = new StringBuilder();
        // Word: the body, then headers / footers / notes / comments; PowerPoint: the slides in their number order, then the notes
        var parts = zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                (e.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase) || e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase)
                 || e.FullName.StartsWith("ppt/notesSlides/", StringComparison.OrdinalIgnoreCase))
                && !e.FullName.Contains("/_rels/", StringComparison.OrdinalIgnoreCase)
                && !Regex.IsMatch(e.FullName, @"(styles|settings|fontTable|webSettings|numbering|theme\d*|stylesWithEffects)\.xml$", RegexOptions.IgnoreCase))
            .OrderBy(e => e.FullName.Contains("document.xml", StringComparison.OrdinalIgnoreCase) ? 0 : e.FullName.Contains("/slides/", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(e => NumberIn(e.FullName)).ThenBy(e => e.FullName, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in parts)
        {
            using var s = entry.Open();
            var doc = XDocument.Load(s);
            if (entry.FullName.Contains("/slides/", StringComparison.OrdinalIgnoreCase)) sb.Append("[slide ").Append(NumberIn(entry.FullName)).Append("]\n");
            AppendParagraphs(doc, sb);
        }
        return sb.ToString().Trim();
    }

    private static int NumberIn(string name)
    {
        var m = Regex.Match(Path.GetFileNameWithoutExtension(name), @"\d+");
        return m.Success && int.TryParse(m.Value, out var n) ? n : 0;
    }

    /// <summary>Every paragraph (w:p / a:p / text:p / text:h) on its own line; text outside paragraphs is kept too.</summary>
    private static void AppendParagraphs(XDocument doc, StringBuilder sb)
    {
        var paras = doc.Descendants().Where(e => e.Name.LocalName is "p" or "h" && !e.Ancestors().Any(a => a.Name.LocalName is "p" or "h")).ToList();
        if (paras.Count == 0)
        {
            foreach (var t in doc.DescendantNodes().OfType<XText>()) if (!string.IsNullOrWhiteSpace(t.Value)) sb.Append(t.Value.Trim()).Append(' ');
            sb.Append('\n');
            return;
        }
        foreach (var p in paras)
        {
            var line = new StringBuilder();
            foreach (var node in p.DescendantNodes())
            {
                if (node is XText t) { if (t.Parent?.Name.LocalName is not ("instrText" or "delText")) line.Append(t.Value); }   // field codes / deleted text are not content
                else if (node is XElement el && el.Name.LocalName is "tab") line.Append('\t');
                else if (node is XElement br && br.Name.LocalName is "br" or "line-break") line.Append('\n');
                else if (node is XElement sp && sp.Name.LocalName == "s") line.Append(' ');
            }
            var text = line.ToString().TrimEnd();
            if (text.Length > 0) sb.Append(text).Append('\n');
        }
    }

    private static string ExtractXlsx(ZipArchive zip)
    {
        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } ss)
        {
            using var s = ss.Open();
            foreach (var si in XDocument.Load(s).Descendants().Where(e => e.Name.LocalName == "si"))
                shared.Add(string.Concat(si.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value)));
        }
        // sheet names in workbook order
        var names = new List<string>();
        if (zip.GetEntry("xl/workbook.xml") is { } wb)
        {
            using var s = wb.Open();
            names.AddRange(XDocument.Load(s).Descendants().Where(e => e.Name.LocalName == "sheet").Select(e => (string?)e.Attribute("name") ?? ""));
        }
        var sb = new StringBuilder();
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(e => NumberIn(e.FullName)))
        {
            var n = NumberIn(entry.FullName);
            sb.Append("[sheet ").Append(n >= 1 && n <= names.Count && names[n - 1].Length > 0 ? names[n - 1] : n.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("]\n");
            using var s = entry.Open();
            foreach (var row in XDocument.Load(s).Descendants().Where(e => e.Name.LocalName == "row"))
            {
                var cells = new List<string>();
                foreach (var c in row.Elements().Where(e => e.Name.LocalName == "c"))
                {
                    var type = (string?)c.Attribute("t");
                    var v = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                    string value = type switch
                    {
                        "s" when int.TryParse(v, out var i) && i >= 0 && i < shared.Count => shared[i],
                        "inlineStr" => string.Concat(c.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value)),
                        _ => v ?? "",
                    };
                    var cellRef = (string?)c.Attribute("r");
                    if (value.Length > 0) cells.Add(cellRef is { Length: > 0 } ? cellRef + "=" + value : value);
                }
                if (cells.Count > 0) sb.Append(string.Join("\t", cells)).Append('\n');
            }
        }
        return sb.ToString().Trim();
    }

    // ---------------- OpenDocument / EPUB / HTML / RTF ----------------

    private static string ExtractOpenDocument(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var sb = new StringBuilder();
        foreach (var name in new[] { "content.xml", "styles.xml" })   // styles.xml holds headers / footers
        {
            if (zip.GetEntry(name) is not { } e) continue;
            using var s = e.Open();
            var before = sb.Length;
            var doc = XDocument.Load(s);
            if (name == "styles.xml")
            {
                foreach (var p in doc.Descendants().Where(x => x.Name.LocalName is "header" or "footer"))
                    AppendParagraphs(new XDocument(new XElement(p)), sb);
            }
            else AppendParagraphs(doc, sb);
            if (sb.Length == before) continue;
        }
        return sb.ToString().Trim();
    }

    private static string ExtractEpub(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        // the reading order (spine) when the package file names it, else the archive order
        var order = new List<ZipArchiveEntry>();
        try
        {
            var container = zip.GetEntry("META-INF/container.xml");
            if (container is not null)
            {
                string? opfPath;
                using (var s = container.Open()) opfPath = XDocument.Load(s).Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
                if (opfPath is not null && zip.GetEntry(opfPath) is { } opf)
                {
                    XDocument pkg;
                    using (var s = opf.Open()) pkg = XDocument.Load(s);
                    var baseDir = opfPath.Contains('/') ? opfPath[..(opfPath.LastIndexOf('/') + 1)] : "";
                    var items = pkg.Descendants().Where(e => e.Name.LocalName == "item").ToDictionary(e => (string?)e.Attribute("id") ?? "", e => (string?)e.Attribute("href") ?? "");
                    foreach (var r in pkg.Descendants().Where(e => e.Name.LocalName == "itemref"))
                        if (items.TryGetValue((string?)r.Attribute("idref") ?? "", out var href) && zip.GetEntry(baseDir + Uri.UnescapeDataString(href)) is { } entry) order.Add(entry);
                }
            }
        }
        catch (Exception) { order.Clear(); }
        if (order.Count == 0) order.AddRange(zip.Entries.Where(e => Regex.IsMatch(e.FullName, @"\.(x?html?)$", RegexOptions.IgnoreCase)));
        var sb = new StringBuilder();
        foreach (var e in order)
        {
            using var r = new StreamReader(e.Open(), Encoding.UTF8);
            var t = HtmlToText(r.ReadToEnd());
            if (t.Length > 0) sb.Append(t).Append("\n\n");
        }
        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"<(script|style|head|noscript)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HtmlHidden();
    [GeneratedRegex(@"<\s*(br|/p|/div|/li|/tr|/h[1-6]|/table|/section|/article|/blockquote|/pre|hr)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBreaks();
    [GeneratedRegex(@"<\s*/?\s*(td|th)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlCells();
    [GeneratedRegex(@"<!--.*?-->|<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex HtmlTags();
    [GeneratedRegex(@"[ \t\f\v ]+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"\n\s*\n\s*\n+")]
    private static partial Regex BlankLines();

    /// <summary>The visible text of an HTML / XHTML page: scripts, styles and comments removed, block ends as line ends, entities decoded.</summary>
    public static string HtmlToText(string html)
    {
        var s = HtmlHidden().Replace(html ?? "", " ");
        s = HtmlBreaks().Replace(s, "\n");
        s = HtmlCells().Replace(s, "\t");
        s = HtmlTags().Replace(s, " ");
        s = WebUtility.HtmlDecode(s);
        s = Spaces().Replace(s, " ");
        s = string.Join("\n", s.Split('\n').Select(l => l.Trim()));
        return BlankLines().Replace(s, "\n\n").Trim();
    }

    /// <summary>The text of an RTF document: control words and the font / colour / style / picture / info groups removed; \par = line end; \'hh and
    /// \uN characters decoded (Windows-1252 for \'hh unless \ansicpgN names another code page).</summary>
    public static string RtfToText(string rtf)
    {
        if (string.IsNullOrEmpty(rtf)) return "";
        Encoding cp = Encoding.Latin1;
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); cp = Encoding.GetEncoding(1252); } catch (Exception) { }
        var sb = new StringBuilder();
        var skipStack = new Stack<(bool Skip, int Uc)>();
        bool skip = false; int uc = 1; int pendingSkip = 0;
        var bytes = new List<byte>();
        void FlushBytes() { if (bytes.Count > 0) { if (!skip) sb.Append(cp.GetString(bytes.ToArray())); bytes.Clear(); } }
        int i = 0;
        while (i < rtf.Length)
        {
            var c = rtf[i];
            if (c == '{') { FlushBytes(); skipStack.Push((skip, uc)); i++; continue; }
            if (c == '}') { FlushBytes(); if (skipStack.Count > 0) (skip, uc) = skipStack.Pop(); i++; continue; }
            if (c == '\\')
            {
                if (i + 1 >= rtf.Length) break;
                var n = rtf[i + 1];
                if (n == '\'' && i + 3 < rtf.Length)
                {
                    if (pendingSkip > 0) { pendingSkip--; i += 4; continue; }
                    if (byte.TryParse(rtf.AsSpan(i + 2, 2), System.Globalization.NumberStyles.HexNumber, null, out var b)) bytes.Add(b);
                    i += 4; continue;
                }
                FlushBytes();
                if (n is '\\' or '{' or '}') { if (!skip) sb.Append(n); i += 2; continue; }
                if (n == '*') { skip = true; i += 2; continue; }
                if (n == '~') { if (!skip) sb.Append(' '); i += 2; continue; }
                if (n is '-' or '_') { i += 2; continue; }
                if (n is '\n' or '\r') { if (!skip) sb.Append('\n'); i += 2; continue; }
                // a control word: letters, an optional signed number, an optional space
                var j = i + 1;
                while (j < rtf.Length && char.IsAsciiLetter(rtf[j])) j++;
                var word = rtf[(i + 1)..j];
                var k = j;
                if (k < rtf.Length && (rtf[k] == '-' || char.IsAsciiDigit(rtf[k]))) { k++; while (k < rtf.Length && char.IsAsciiDigit(rtf[k])) k++; }
                int? num = k > j && int.TryParse(rtf.AsSpan(j, k - j), out var parsed) ? parsed : null;
                if (k < rtf.Length && rtf[k] == ' ') k++;
                i = k;
                switch (word)
                {
                    case "par": case "line": case "row": case "sect": case "page": if (!skip) sb.Append('\n'); break;
                    case "tab": case "cell": if (!skip) sb.Append('\t'); break;
                    case "uc": uc = num ?? 1; break;
                    case "u":
                        if (!skip && num is { } u) sb.Append((char)(u < 0 ? u + 65536 : u));
                        pendingSkip = uc; break;
                    case "ansicpg":
                        try { if (num is { } cpn) cp = Encoding.GetEncoding(cpn); } catch (Exception) { }
                        break;
                    case "fonttbl": case "colortbl": case "stylesheet": case "info": case "pict": case "object": case "themedata": case "colorschememapping":
                    case "latentstyles": case "datastore": case "xmlnstbl": case "listtable": case "listoverridetable": case "rsidtbl": case "generator":
                        skip = true; break;
                }
                continue;
            }
            if (c is '\r' or '\n') { i++; continue; }
            if (pendingSkip > 0) { pendingSkip--; i++; continue; }
            FlushBytes();
            if (!skip) sb.Append(c);
            i++;
        }
        FlushBytes();
        return BlankLines().Replace(string.Join("\n", sb.ToString().Split('\n').Select(l => l.TrimEnd())), "\n\n").Trim();
    }

    // ---------------- pictures / audio / video / archives ----------------

    private static DocumentExtract ExtractImage(string path, Func<byte[], CancellationToken, Task<string?>>? ocr, CancellationToken ct)
    {
        if (ocr is null) return new("", "ocr", "a picture: reading its text needs OCR, which is not connected here");
        var bytes = File.ReadAllBytes(path);
        string? text;
        try { text = Task.Run(() => ocr(bytes, ct), ct).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new("", "ocr", "a picture: OCR could not read it (" + ex.GetType().Name + ")"); }
        return string.IsNullOrWhiteSpace(text)
            ? new("", "ocr", "a picture with no readable text (Vaani reads the text in pictures; it cannot describe a photo)")
            : new(text.Trim(), "ocr", null);
    }

    private static DocumentExtract ExtractMedia(string path, Func<string, CancellationToken, Task<MediaText>>? t, CancellationToken ct)
    {
        if (t is null) return new("", "speech", "audio / video: turning its speech into text needs Vaani's speech engine, which is not connected here");
        MediaText r;
        try { r = Task.Run(() => t(path, ct), ct).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new("", "speech", "audio / video: the speech engine failed (" + ex.GetType().Name + ")"); }
        return string.IsNullOrWhiteSpace(r.Text) ? new("", "speech", r.Why ?? "no speech was recognised") : new(r.Text.Trim(), "speech", null);
    }

    /// <summary>Every file in a ZIP archive, each read by its own kind (nested archives too). Each entry is unpacked to a temporary folder first (freed at
    /// once); an entry larger than the free disk space is reported, never written.</summary>
    private static DocumentExtract ExtractZip(string path, CancellationToken ct, DocumentHooks hooks, int depth)
    {
        var sb = new StringBuilder();
        var gaps = new List<string>();
        var tmp = Path.Combine(Path.GetTempPath(), "vaani-zip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var e in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (e.FullName.EndsWith('/') || e.Length == 0) continue;
                var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(tmp))!).AvailableFreeSpace;
                if (e.Length > free - 1024L * 1024 * 1024) { gaps.Add(e.FullName + ": larger than the free disk space for unpacking"); continue; }
                var file = Path.Combine(tmp, Guid.NewGuid().ToString("N") + Path.GetExtension(e.Name));
                e.ExtractToFile(file);
                try
                {
                    var x = Extract(file, ct, hooks, depth + 1);
                    if (x.HasText) sb.Append("== ").Append(e.FullName).Append(" ==\n").Append(x.Text).Append("\n\n");
                    else gaps.Add(e.FullName + ": " + x.Why);
                }
                finally { try { File.Delete(file); } catch (Exception) { } }
            }
        }
        finally { try { Directory.Delete(tmp, true); } catch (Exception) { } }
        var text = sb.ToString().Trim();
        if (gaps.Count > 0 && text.Length > 0) text += "\n\n[files in the archive with no text: " + string.Join("; ", gaps) + "]";
        return text.Length > 0 ? new(text, "zip", null) : new("", "zip", gaps.Count == 0 ? "the archive is empty" : "no file in the archive has text: " + string.Join("; ", gaps));
    }

    // ---------------- old Office / Outlook, other archives, unknown binaries ----------------

    private static DocumentExtract ExtractCompound(string path, CancellationToken ct, DocumentHooks hooks, int depth)
    {
        Formats.CompoundFile cf;
        try { cf = new Formats.CompoundFile(path); }
        catch (Exception ex)
        {
            // not a valid compound file: Windows' filter may still read it
            if (Formats.WindowsFilter.Read(path, ct) is { } f && Readable(f)) return new(f, "windows-filter", null);
            return new("", "none", "an old Office / Outlook file that could not be opened (" + ex.Message + ")");
        }
        string? text = null; string method = "office-97"; string? why = null;
        try
        {
            if (cf.Find("WordDocument") is not null) text = Formats.LegacyOffice.WordText(cf);
            else if (cf.Find("Workbook") is not null || cf.Find("Book") is not null) text = Formats.LegacyOffice.ExcelText(cf);
            else if (cf.Find("PowerPoint Document") is not null) text = Formats.LegacyOffice.PowerPointText(cf);
            else if (cf.Children(cf.Root).Any(e => e.Name.StartsWith("__substg1.0_", StringComparison.OrdinalIgnoreCase)))
            {
                method = "outlook-msg";
                var (mail, atts) = Formats.LegacyOffice.MailText(cf);
                var sb = new StringBuilder(mail);
                foreach (var (name, data) in atts)
                {
                    ct.ThrowIfCancellationRequested();
                    var x = ExtractBytes(name, data, ct, hooks, depth);
                    sb.Append("\n\n== attachment ").Append(name).Append(" ==\n").Append(x.HasText ? x.Text : "[no text: " + x.Why + "]");
                }
                text = sb.ToString();
            }
            else why = "a compound file that is not Word, Excel, PowerPoint or Outlook";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { why = ex.Message; }
        if (!string.IsNullOrWhiteSpace(text)) return new(text.Trim(), method, null);
        if (Formats.WindowsFilter.Read(path, ct) is { } filtered && Readable(filtered)) return new(filtered, "windows-filter", null);
        return new("", method, why is null ? "the file holds no text" : "could not be read: " + why);
    }

    /// <summary>A file given as bytes (an attachment, an archive entry): unpacked to a temporary file (freed at once) and read by its own kind.</summary>
    private static DocumentExtract ExtractBytes(string name, byte[] data, CancellationToken ct, DocumentHooks hooks, int depth)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "vaani-part-" + Guid.NewGuid().ToString("N") + Path.GetExtension(name));
        try
        {
            File.WriteAllBytes(tmp, data);
            return Extract(tmp, ct, hooks, depth + 1);
        }
        finally { try { File.Delete(tmp); } catch (Exception) { } }
    }

    /// <summary>7z / RAR / TAR / GZip / BZip2 / XZ archives (SharpCompress): every file inside, each by its own kind; a single compressed file (.gz) is
    /// its one entry.</summary>
    private static DocumentExtract ExtractArchive(string path, CancellationToken ct, DocumentHooks hooks, int depth)
    {
        var sb = new StringBuilder();
        var gaps = new List<string>();
        var tmp = Path.Combine(Path.GetTempPath(), "vaani-arc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        void One(string entryName, long size, Func<Stream> open)
        {
            ct.ThrowIfCancellationRequested();
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(tmp))!).AvailableFreeSpace;
            if (size > free - 1024L * 1024 * 1024) { gaps.Add(entryName + ": larger than the free disk space for unpacking"); return; }
            var file = Path.Combine(tmp, Guid.NewGuid().ToString("N") + Path.GetExtension(entryName));
            using (var src = open())
            using (var dst = File.Create(file)) src.CopyTo(dst);
            try
            {
                var x = Extract(file, ct, hooks, depth + 1);
                if (x.HasText) sb.Append("== ").Append(entryName).Append(" ==\n").Append(x.Text).Append("\n\n");
                else gaps.Add(entryName + ": " + x.Why);
            }
            finally { try { File.Delete(file); } catch (Exception) { } }
        }
        try
        {
            var viaArchive = false;
            try
            {
                // random-access formats (7z, RAR, ZIP, TAR, a single GZip file)
                using var archive = SharpCompress.Archives.ArchiveFactory.OpenArchive(path);
                viaArchive = true;
                foreach (var e in archive.Entries)
                {
                    if (e.IsDirectory) continue;
                    One(string.IsNullOrEmpty(e.Key) ? Path.GetFileNameWithoutExtension(path) : e.Key, e.Size, e.OpenEntryStream);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) when (!viaArchive)
            {
                // compressed TARs (.tgz / .tar.bz2 / .tar.xz) are read as a stream
                using var fs = File.OpenRead(path);
                using var reader = SharpCompress.Readers.ReaderFactory.OpenReader(fs);
                while (reader.MoveToNextEntry())
                {
                    if (reader.Entry.IsDirectory) continue;
                    var name = string.IsNullOrEmpty(reader.Entry.Key) ? Path.GetFileNameWithoutExtension(path) : reader.Entry.Key;
                    One(name, reader.Entry.Size, reader.OpenEntryStream);
                }
            }
        }
        finally { try { Directory.Delete(tmp, true); } catch (Exception) { } }
        var text = sb.ToString().Trim();
        if (gaps.Count > 0 && text.Length > 0) text += "\n\n[files in the archive with no text: " + string.Join("; ", gaps) + "]";
        return text.Length > 0 ? new(text, "archive", null) : new("", "archive", gaps.Count == 0 ? "the archive is empty" : "no file in the archive has text: " + string.Join("; ", gaps));
    }

    /// <summary>True when a filter's text is mostly readable characters (a filter that dumped binary is not used).</summary>
    private static bool Readable(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var good = text.Count(c => !char.IsControl(c) || c is '\n' or '\t' or '\r');
        return good >= text.Length * 0.95;
    }

    /// <summary>A run that reads like words, not like random bytes: at least 6 characters, almost all of them ASCII printable or Devanagari, and a word
    /// of 4+ letters in it (live: compressed data gave runs like "át;Ā*" and CJK noise that were not text at all).</summary>
    private static bool LooksLikeWords(string run)
    {
        if (run.Length < 6) return false;
        var plain = run.Count(c => (c >= ' ' && c < 0x7F) || c == '\t' || (c >= 0x0900 && c <= 0x097F));
        if (plain < run.Length * 0.95) return false;
        var streak = 0;
        foreach (var c in run) { streak = char.IsAsciiLetter(c) || (c >= 0x0900 && c <= 0x097F) ? streak + 1 : 0; if (streak >= 4) return true; }
        return false;
    }

    /// <summary>The readable text runs inside a binary file (UTF-16LE and UTF-8 / ASCII runs of at least 6 letters-or-punctuation characters), in file
    /// order, streamed. Empty when the file holds hardly any (under 40 characters).</summary>
    public static string TextStrings(string path)
    {
        var sb = new StringBuilder();
        var run = new StringBuilder();
        void End() { if (LooksLikeWords(run.ToString())) sb.Append(run).Append('\n'); run.Clear(); }
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
        {
            // pass 1: UTF-8 / ASCII
            using var r = new StreamReader(fs, new UTF8Encoding(false, false), false, 1 << 16, leaveOpen: true);
            int ch;
            while ((ch = r.Read()) >= 0)
            {
                var c = (char)ch;
                if (c != '\uFFFD' && (!char.IsControl(c) || c == '\t')) run.Append(c); else End();
            }
            End();
            // pass 2: UTF-16LE (Windows binaries and old Office keep text so)
            fs.Position = 0;
            var buf = new byte[1 << 16];
            int n; var carry = -1;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                var i = 0;
                if (carry >= 0) { var c = (char)(carry | (buf[0] << 8)); if (!char.IsControl(c) && !char.IsSurrogate(c) && c != '\uFFFD' && c >= ' ' && buf[0] == 0) run.Append(c); else End(); carry = -1; i = 1; }
                for (; i + 1 < n; i += 2)
                {
                    var c = (char)(buf[i] | (buf[i + 1] << 8));
                    // only BMP letters that are plainly text (high byte 0 = Latin, or a script block) and never a control character
                    if (!char.IsControl(c) && !char.IsSurrogate(c) && c >= ' ' && (buf[i + 1] == 0 || buf[i + 1] == 0x09)) run.Append(c); else End();
                }
                if (i < n) carry = buf[i];
            }
            End();
        }
        var s = sb.ToString().Trim();
        return s.Length >= 40 ? s : "";
    }
}
