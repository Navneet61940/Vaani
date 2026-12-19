using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using VAANI.Storage.Text;

namespace VAANI.Storage;

public sealed record KnowledgeSearchHit(
    string FilePath,
    int ChunkIndex,
    string Snippet,
    double Score);

public sealed record IndexSummary(
    string FolderPath,
    int FilesIndexed,
    int ChunksStored)
{
    /// <summary>Owner 2026-12-15: files that gave NO text (with the reason), so nothing is dropped silently.</summary>
    public IReadOnlyList<string> NoText { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Local-only RAG Knowledge Library indexer over user-approved folders.
/// Parses every file kind DocumentText reads (text of any extension, PDF, Office, OpenDocument, EPUB, HTML, RTF, pictures by OCR, audio / video by speech, ZIP),
/// stores chunks in SQLite, and ranks citations locally without cloud uploads.
/// </summary>
public sealed partial class KnowledgeLibraryService
{

    private readonly string _cs;

    // Devanagari block minus the danda / double danda / abbreviation sign (U+0964, U+0965, U+0970): a Hindi
    // sentence-final word ("घर।") used to be stored as a different token from "घर" and never matched exactly.
    // ZWNJ / ZWJ (U+200C / U+200D) stay inside a word instead of splitting a conjunct in two.
    [GeneratedRegex(@"[A-Za-z0-9\u0900-\u0963\u0966-\u096F\u0971-\u097F\u200C\u200D]+", RegexOptions.Compiled)]
    private static partial Regex TokenRegex();

    /// <summary>
    /// Weight of a spelling-variant match (stem, Devanagari spelling variant, or the same word in the other script)
    /// relative to an exact token match (1.0). Below 1 so an exact match always ranks at least as high.
    /// </summary>
    private const double VariantWeight = 0.8;

    public KnowledgeLibraryService(VaaniDatabase db) => _cs = db.ConnectionString;

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS knowledge_chunks (
                id TEXT PRIMARY KEY,
                folder_root TEXT NOT NULL,
                file_path TEXT NOT NULL,
                chunk_index INTEGER NOT NULL,
                content TEXT NOT NULL,
                indexed_at_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_knowledge_path ON knowledge_chunks(file_path);
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Indexes EVERY file of the folder and its sub-folders (owner 2026-12-15: every document, no cap; build / VCS folders bin, obj, .git and
    /// node_modules are not documents and are skipped). <paramref name="maxFiles"/> = null: all files; a number only when a caller asks for fewer.</summary>
    public async Task<IndexSummary> IndexApprovedFolderAsync(string folderPath, int? maxFiles = null, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        if (!Directory.Exists(folderPath))
        {
            return new IndexSummary(folderPath, 0, 0);
        }

        // a folder that cannot be opened (no permission) is skipped, never the end of the whole index; hidden files are documents too
        var files = Directory.EnumerateFiles(folderPath, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System })
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}"))
            .Take(maxFiles is { } m && m > 0 ? m : int.MaxValue)
            .ToList();

        int filesIndexed = 0;
        int chunksStored = 0;

        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var noText = new List<string>();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var text = ExtractTextSafe(file, out var why, ct);
            if (string.IsNullOrWhiteSpace(text)) { noText.Add(Path.GetFileName(file) + ": " + (why ?? "no extractable text (scanned images or embedded-font text)")); continue; }

            // Clear prior chunks for this file
            await using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM knowledge_chunks WHERE file_path = $fp;";
                del.Parameters.AddWithValue("$fp", file);
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var chunks = ChunkText(text, chunkSize: 900, overlap: 120);
            for (int i = 0; i < chunks.Count; i++)
            {
                await using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO knowledge_chunks (id, folder_root, file_path, chunk_index, content, indexed_at_utc)
                    VALUES ($id, $root, $fp, $idx, $content, $now);
                    """;
                ins.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
                ins.Parameters.AddWithValue("$root", folderPath);
                ins.Parameters.AddWithValue("$fp", file);
                ins.Parameters.AddWithValue("$idx", i);
                ins.Parameters.AddWithValue("$content", chunks[i]);
                ins.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                chunksStored++;
            }

            filesIndexed++;
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new IndexSummary(folderPath, filesIndexed, chunksStored) { NoText = noText };
    }

    /// <summary>
    /// Indexes verified external/web or generated technical text directly into SQLite RAG chunks
    /// with its source URL/URI and UTC timestamp.
    /// </summary>
    public async Task<int> IndexRawDocumentAsync(string sourceUri, string title, string content, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(sourceUri) || string.IsNullOrWhiteSpace(content)) return 0;

        var chunks = ChunkText($"{title}\n{content}", chunkSize: 900, overlap: 120);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM knowledge_chunks WHERE file_path = $fp;";
            del.Parameters.AddWithValue("$fp", sourceUri);
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        for (int i = 0; i < chunks.Count; i++)
        {
            await using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO knowledge_chunks (id, folder_root, file_path, chunk_index, content, indexed_at_utc)
                VALUES ($id, $root, $fp, $idx, $content, $now);
                """;
            ins.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
            ins.Parameters.AddWithValue("$root", "web_research");
            ins.Parameters.AddWithValue("$fp", sourceUri);
            ins.Parameters.AddWithValue("$idx", i);
            ins.Parameters.AddWithValue("$content", chunks[i]);
            ins.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return chunks.Count;
    }

    public async Task<IReadOnlyList<KnowledgeSearchHit>> SearchAsync(string query, int topK = 5, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var queryTokens = Tokenize(query);
        if (queryTokens.Count == 0) return Array.Empty<KnowledgeSearchHit>();
        var matcher = new VariantMatcher(queryTokens);

        var scored = new List<KnowledgeSearchHit>();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT file_path, chunk_index, content FROM knowledge_chunks;";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var fp = reader.GetString(0);
            var idx = reader.GetInt32(1);
            var content = reader.GetString(2);
            var docTokens = Tokenize(content);
            if (docTokens.Count == 0) continue;

            var score = matcher.Score(docTokens);
            if (score > 0.01)
            {
                var snippet = content.Length > 280 ? content[..280] + "…" : content;
                scored.Add(new KnowledgeSearchHit(fp, idx, snippet, Math.Round(score, 4)));
            }
        }

        return scored.OrderByDescending(h => h.Score).Take(Math.Max(1, topK)).ToList();
    }


    /// <summary>Owner 2026-12-15 ("every document, no cap"): every kind of file through <see cref="DocumentText"/> (text of any extension, PDF, Office,
    /// OpenDocument, EPUB, HTML, RTF, pictures by OCR, audio / video by speech-to-text, ZIP); a file with no text gives the reason.</summary>
    private static string ExtractTextSafe(string filePath, out string? why, CancellationToken ct = default)
    {
        var x = DocumentText.Extract(filePath, ct);
        why = x.HasText ? null : x.Why;
        return x.Text;
    }

    /// <summary>Text of a PDF. Owner 2026-12-15 ("Vaani can read a 100 MB PDF"): there is NO size cap any more (it used to return empty text above
    /// 10 MB and skip every content stream above 2 MB, silently). The file is scanned as bytes for its streams (no whole-file text copy); each stream is
    /// inflated when it is FlateDecode, else read as plain text, and its text operators (Tj / TJ, literal and hex strings) are collected. Limits that
    /// remain are the format's, said honestly by the caller: text drawn with embedded CID fonts / CMaps and scanned images have no extractable text here.</summary>
    public static string ExtractPdfText(string pdfPath)
    {
        // owner 2026-12-15: PdfPig (Apache-2.0) first: it decodes embedded / CID fonts and CMaps, page by page; the byte scanner below is the fallback
        // for a file PdfPig cannot open (damaged xref, unusual structure)
        var viaPig = ExtractPdfTextWithPdfPig(pdfPath);
        if (!string.IsNullOrWhiteSpace(viaPig)) return viaPig;
        return ExtractPdfTextByScanning(pdfPath);
    }

    /// <summary>Owner 2026-12-15 (image-based / scanned PDFs): OCR of one embedded page image (PNG or JPEG bytes) -> its text, or null. Set once by the
    /// runtime to Windows' own offline OCR (VAANI.Native.Screen.WindowsOcr); null = no OCR (such pages then give no text and are reported).</summary>
    public static Func<byte[], CancellationToken, Task<string?>>? ImageOcr { get; set; }

    /// <summary>The text of every page through PdfPig (lenient parsing), pages separated by a blank line; empty when PdfPig cannot read the file. A page
    /// that has NO text but has images (a scanned page) is read by <see cref="ImageOcr"/> when it is set.</summary>
    public static string ExtractPdfTextWithPdfPig(string pdfPath)
    {
        try
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(pdfPath, new UglyToad.PdfPig.ParsingOptions { UseLenientParsing = true });
            var sb = new StringBuilder();
            foreach (var page in doc.GetPages())
            {
                var t = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page);
                if (string.IsNullOrWhiteSpace(t) && ImageOcr is { } ocr) t = OcrPageImages(page, ocr);
                if (!string.IsNullOrWhiteSpace(t)) sb.Append(t.Trim()).Append("\n\n");
            }
            return sb.ToString().Trim();
        }
        catch (Exception) { return string.Empty; }
    }

    /// <summary>The OCR text of a page's images: PNG when PdfPig can decode the image, the JPEG bytes as they are for a DCTDecode image.</summary>
    internal static string OcrPageImages(UglyToad.PdfPig.Content.Page page, Func<byte[], CancellationToken, Task<string?>> ocr)
    {
        var sb = new StringBuilder();
        foreach (var img in page.GetImages())
        {
            byte[]? encoded = null;
            try
            {
                if (img.TryGetPng(out var png)) encoded = png;
                else if (img.ImageDictionary.TryGet(UglyToad.PdfPig.Tokens.NameToken.Filter, out var f) && f.ToString().Contains("DCTDecode", StringComparison.Ordinal))
                    encoded = img.RawBytes.ToArray();
            }
            catch (Exception) { encoded = null; }
            if (encoded is null) continue;
            string? text = null;
            try { text = Task.Run(() => ocr(encoded, CancellationToken.None)).GetAwaiter().GetResult(); } catch (Exception) { text = null; }
            if (!string.IsNullOrWhiteSpace(text)) sb.Append(text.Trim()).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>The byte-scanning reader (no library): streams inflated, literal / hex Tj and TJ text. Used when PdfPig gives nothing.</summary>
    public static string ExtractPdfTextByScanning(string pdfPath)
    {
        var bytes = File.ReadAllBytes(pdfPath);   // up to 2 GB (a .NET array); larger files throw and are reported by the caller
        if (bytes.Length == 0) return string.Empty;
        var sb = new StringBuilder();
        ReadOnlySpan<byte> streamKw = "stream"u8, endKw = "endstream"u8;
        var pos = 0;
        while (pos < bytes.Length)
        {
            var rel = bytes.AsSpan(pos).IndexOf(streamKw);
            if (rel < 0) break;
            var kw = pos + rel;
            // "endstream" also contains "stream": skip it
            if (kw >= 3 && bytes[kw - 3] == (byte)'e' && bytes[kw - 2] == (byte)'n' && bytes[kw - 1] == (byte)'d') { pos = kw + streamKw.Length; continue; }
            var dataStart = kw + streamKw.Length;
            if (dataStart < bytes.Length && bytes[dataStart] == (byte)'\r') dataStart++;
            if (dataStart < bytes.Length && bytes[dataStart] == (byte)'\n') dataStart++;
            var endRel = bytes.AsSpan(dataStart).IndexOf(endKw);
            if (endRel <= 0) break;
            var len = endRel;
            if (len > 2)
            {
                string? content = null;
                try
                {
                    using var ms = new MemoryStream(bytes, dataStart, len, writable: false);
                    using var zlib = new ZLibStream(ms, CompressionMode.Decompress);
                    using var reader = new StreamReader(zlib, Encoding.Latin1);
                    content = reader.ReadToEnd();
                }
                catch (Exception) { content = null; }
                // not Flate: a plain content stream still carries text operators; images / fonts simply have none
                content ??= LooksLikeText(bytes.AsSpan(dataStart, Math.Min(len, 4096))) ? Encoding.Latin1.GetString(bytes, dataStart, len) : null;
                if (content is not null && (content.Contains("Tj", StringComparison.Ordinal) || content.Contains("TJ", StringComparison.Ordinal)))
                    AppendPdfTextOperators(content, sb);
            }
            pos = dataStart + endRel + endKw.Length;
        }
        return sb.ToString().Trim();
    }

    private static bool LooksLikeText(ReadOnlySpan<byte> head)
    {
        var printable = 0;
        foreach (var b in head) if (b is >= 32 and < 127 or (byte)'\n' or (byte)'\r' or (byte)'\t') printable++;
        return head.Length > 0 && printable >= head.Length * 0.9;
    }

    private static void AppendPdfTextOperators(string content, StringBuilder sb)
    {
        foreach (Match m in Regex.Matches(content, @"\(([^()\\]*(?:\\.[^()\\]*)*)\)\s*Tj"))
        {
            var token = m.Groups[1].Value.Replace(@"\(", "(").Replace(@"\)", ")").Replace(@"\\", @"\");
            if (!string.IsNullOrWhiteSpace(token)) sb.Append(token).Append(' ');
        }

        foreach (Match h in Regex.Matches(content, @"<([0-9A-Fa-f\s]+)>\s*Tj"))
        {
            var hex = Regex.Replace(h.Groups[1].Value, @"\s", "");
            if (hex.Length % 2 == 1) hex += "0";
            var chars = new StringBuilder(hex.Length / 2);
            for (var i = 0; i + 1 < hex.Length; i += 2)
            {
                var c = (char)Convert.ToByte(hex.Substring(i, 2), 16);
                if (!char.IsControl(c)) chars.Append(c);
            }
            if (chars.Length > 0) sb.Append(chars).Append(' ');
        }

        foreach (Match arr in Regex.Matches(content, @"\[([^\]]+)\]\s*TJ"))
        {
            foreach (Match item in Regex.Matches(arr.Groups[1].Value, @"\(([^()\\]*(?:\\.[^()\\]*)*)\)"))
            {
                var token = item.Groups[1].Value.Replace(@"\(", "(").Replace(@"\)", ")").Replace(@"\\", @"\");
                if (!string.IsNullOrWhiteSpace(token)) sb.Append(token);
            }
            sb.Append(' ');
        }
    }

    private static List<string> ChunkText(string text, int chunkSize, int overlap)
    {
        var chunks = new List<string>();
        int pos = 0;
        while (pos < text.Length)
        {
            var len = Math.Min(chunkSize, text.Length - pos);
            chunks.Add(text.Substring(pos, len).Trim());
            if (pos + len >= text.Length) break;
            pos += Math.Max(1, chunkSize - overlap);
        }
        return chunks;
    }

    private static Dictionary<string, int> Tokenize(string text)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in TokenRegex().Matches(text))
        {
            var w = m.Value.ToLowerInvariant();
            if (w.Length < 2) continue;
            map[w] = map.TryGetValue(w, out var c) ? c + 1 : 1;
        }
        return map;
    }

    /// <summary>
    /// Cosine-style overlap of query and chunk token counts, extended with spelling variants (WAVE2 A3.6).
    /// For each query token the chunk contributes its exact count; only when the chunk has NO exact occurrence does it
    /// contribute <see cref="VariantWeight"/> x the count of its variant tokens (same-script stem/spelling variant or
    /// the same word in the other script, see <see cref="PhoneticKey"/>). Norms use exact counts as before, so a chunk
    /// that contains every query token exactly scores exactly what the old exact-only search gave it.
    /// Normalisation runs over the stored chunk text at query time: there is no persisted token index, so rows
    /// indexed before this change are covered without a migration.
    /// </summary>
    private sealed class VariantMatcher
    {
        private readonly string[] _tokens;
        private readonly int[] _counts;
        private readonly double _queryNorm;
        private readonly Dictionary<string, int> _exact = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<int>> _byKey = new(StringComparer.Ordinal);

        public VariantMatcher(Dictionary<string, int> query)
        {
            _tokens = new string[query.Count];
            _counts = new int[query.Count];
            int i = 0;
            double norm = 0;
            foreach (var kv in query)
            {
                _tokens[i] = kv.Key;
                _counts[i] = kv.Value;
                _exact[kv.Key] = i;
                norm += kv.Value * kv.Value;
                var keys = PhoneticKey.For(kv.Key);
                if (keys.Script == TokenScript.Latin)
                {
                    foreach (var k in keys.SameScriptKeys) Add("L|" + k, i);
                    foreach (var k in keys.CrossScriptKeys) Add("dX|" + k, i); // matched by Devanagari chunk tokens
                }
                else if (keys.Script == TokenScript.Devanagari)
                {
                    foreach (var k in keys.SameScriptKeys) Add("D|" + k, i);
                    foreach (var k in keys.CrossScriptKeys) Add("lX|" + k, i); // matched by Latin chunk tokens
                }
                i++;
            }
            _queryNorm = Math.Sqrt(norm);
        }

        private void Add(string key, int index)
        {
            if (!_byKey.TryGetValue(key, out var list)) _byKey[key] = list = new List<int>(1);
            if (!list.Contains(index)) list.Add(index);
        }

        public double Score(Dictionary<string, int> doc)
        {
            int n = _tokens.Length;
            Span<double> exact = n <= 64 ? stackalloc double[n] : new double[n];
            Span<double> variant = n <= 64 ? stackalloc double[n] : new double[n];
            exact.Clear();
            variant.Clear();
            var hitThisToken = new List<int>(4);
            double docNorm = 0;

            foreach (var kv in doc)
            {
                docNorm += kv.Value * kv.Value;
                if (_exact.TryGetValue(kv.Key, out var qi)) exact[qi] += kv.Value;
                if (_byKey.Count == 0) continue;

                var keys = PhoneticKey.For(kv.Key);
                string samePrefix, crossPrefix;
                if (keys.Script == TokenScript.Latin) { samePrefix = "L|"; crossPrefix = "lX|"; }
                else if (keys.Script == TokenScript.Devanagari) { samePrefix = "D|"; crossPrefix = "dX|"; }
                else continue;

                hitThisToken.Clear();
                Collect(samePrefix, keys.SameScriptKeys, kv.Key, hitThisToken);
                Collect(crossPrefix, keys.CrossScriptKeys, kv.Key, hitThisToken);
                foreach (var q in hitThisToken) variant[q] += kv.Value;
            }

            double dot = 0;
            for (int i = 0; i < n; i++)
            {
                var matched = exact[i] > 0 ? exact[i] : VariantWeight * variant[i];
                dot += _counts[i] * matched;
            }
            var denom = _queryNorm * Math.Sqrt(docNorm);
            return denom > 0 ? Math.Min(1.0, dot / denom) : 0;
        }

        private void Collect(string prefix, string[] keys, string docToken, List<int> hits)
        {
            foreach (var k in keys)
            {
                if (!_byKey.TryGetValue(prefix + k, out var list)) continue;
                foreach (var q in list)
                {
                    if (string.Equals(_tokens[q], docToken, StringComparison.Ordinal)) continue; // exact, counted above
                    if (!hits.Contains(q)) hits.Add(q);
                }
            }
        }
    }
}
