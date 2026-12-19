using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Security;

namespace VAANI.Agents;

public sealed record DocumentSection(
    string Heading,
    IReadOnlyList<string> Paragraphs,
    IReadOnlyList<string>? Bullets = null);

public sealed record CellUpdate(int RowIndex, int ColumnIndex, string NewValue);

public sealed record DocumentOperationOutcome(
    bool Succeeded,
    bool VerifiedByVoe,
    string Format,      // csv | xlsx | docx | pdf
    string Operation,   // create | update
    string FilePath,
    string? BackupPath,
    string Evidence);

/// <summary>
/// Professional Document Studio for VAANI.
/// Creates, reads, edits, and updates RFC 4180 CSV, OpenXML Excel (.xlsx), OpenXML Word (.docx),
/// and ISO 32000 PDF 1.4 (.pdf) documents with zero external NuGet dependencies.
/// Enforces sibling-safe path-traversal protection, Level 4 PermissionManager + secondary PIN,
/// pre-edit .bak backups, VOE read-back verification, and SHA-256 AuditLogService recording.
/// </summary>
public sealed class ProfessionalDocumentStudioService
{
    private readonly PermissionManager _permissions;
    private readonly IVoeVerifier _voe;
    private readonly AuditLogService _audit;

    public ProfessionalDocumentStudioService(PermissionManager permissions, IVoeVerifier voe, AuditLogService audit)
    {
        _permissions = permissions;
        _voe = voe;
        _audit = audit;
    }

    // =========================================================================
    // 1. CSV (.csv) — Create & Update
    // =========================================================================

    public async Task<DocumentOperationOutcome> CreateCsvAsync(
        string rootDir,
        string relativePath,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows,
        bool explicitUserApproved,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var gate = await AuthorizeAndResolveAsync(rootDir, relativePath, "csv", "create", explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
        if (!gate.Allowed) return gate.ErrorOutcome!;

        var sb = new StringBuilder();
        sb.AppendLine(FormatCsvLine(headers));
        foreach (var row in rows) sb.AppendLine(FormatCsvLine(row));

        EnsureParentDir(gate.TargetPath);
        await File.WriteAllTextAsync(gate.TargetPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct).ConfigureAwait(false);

        var probe = headers.FirstOrDefault() ?? "";
        var voe = await _voe.VerifyFileReadBackAsync(gate.TargetPath, probe, ct).ConfigureAwait(false);
        return await RecordAndReturnAsync("csv", "create", gate.TargetPath, null, voe.Verified, voe.Evidence, ct).ConfigureAwait(false);
    }

    public async Task<DocumentOperationOutcome> UpdateCsvAsync(
        string rootDir,
        string relativePath,
        IReadOnlyList<CellUpdate>? cellUpdates = null,
        IReadOnlyList<IReadOnlyList<string>>? appendRows = null,
        bool explicitUserApproved = false,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var gate = await AuthorizeAndResolveAsync(rootDir, relativePath, "csv", "update", explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
        if (!gate.Allowed) return gate.ErrorOutcome!;
        if (!File.Exists(gate.TargetPath))
            return new DocumentOperationOutcome(false, false, "csv", "update", gate.TargetPath, null, "Target CSV file does not exist.");

        var backup = CreateBackup(gate.FullRootTrimmed, gate.TargetPath);
        var lines = await File.ReadAllLinesAsync(gate.TargetPath, ct).ConfigureAwait(false);
        var grid = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(ParseCsvLine).ToList();

        if (cellUpdates is not null)
        {
            foreach (var u in cellUpdates)
            {
                if (u.RowIndex >= 0 && u.RowIndex < grid.Count && u.ColumnIndex >= 0)
                {
                    while (grid[u.RowIndex].Count <= u.ColumnIndex) grid[u.RowIndex].Add(string.Empty);
                    grid[u.RowIndex][u.ColumnIndex] = u.NewValue;
                }
            }
        }
        if (appendRows is not null)
        {
            foreach (var r in appendRows) grid.Add(r.ToList());
        }

        var sb = new StringBuilder();
        foreach (var r in grid) sb.AppendLine(FormatCsvLine(r));
        await File.WriteAllTextAsync(gate.TargetPath, sb.ToString(), new UTF8Encoding(true), ct).ConfigureAwait(false);

        var probe = cellUpdates?.FirstOrDefault()?.NewValue ?? appendRows?.FirstOrDefault()?.FirstOrDefault() ?? "";
        var voe = await _voe.VerifyFileReadBackAsync(gate.TargetPath, probe, ct).ConfigureAwait(false);
        return await RecordAndReturnAsync("csv", "update", gate.TargetPath, backup, voe.Verified, voe.Evidence, ct).ConfigureAwait(false);
    }

    // =========================================================================
    // 2. Excel (.xlsx) — Genuine OpenXML SpreadsheetML Create & Update
    // =========================================================================

    public async Task<DocumentOperationOutcome> CreateExcelAsync(
        string rootDir,
        string relativePath,
        string sheetName,
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows,
        bool explicitUserApproved,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var gate = await AuthorizeAndResolveAsync(rootDir, relativePath, "xlsx", "create", explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
        if (!gate.Allowed) return gate.ErrorOutcome!;

        var allRows = new List<IReadOnlyList<string>> { headers };
        allRows.AddRange(rows);
        EnsureParentDir(gate.TargetPath);
        WriteOpenXmlWorkbook(gate.TargetPath, string.IsNullOrWhiteSpace(sheetName) ? "Summary" : sheetName.Trim(), allRows);

        var verified = VerifyXlsxContains(gate.TargetPath, headers.FirstOrDefault() ?? "");
        return await RecordAndReturnAsync("xlsx", "create", gate.TargetPath, null, verified,
            verified ? $"VOE verified OpenXML Excel workbook ({allRows.Count} rows)." : "OpenXML Excel verification failed.", ct).ConfigureAwait(false);
    }

    public async Task<DocumentOperationOutcome> UpdateExcelAsync(
        string rootDir,
        string relativePath,
        IReadOnlyList<CellUpdate>? cellUpdates = null,
        IReadOnlyList<IReadOnlyList<string>>? appendRows = null,
        bool explicitUserApproved = false,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var gate = await AuthorizeAndResolveAsync(rootDir, relativePath, "xlsx", "update", explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
        if (!gate.Allowed) return gate.ErrorOutcome!;
        if (!File.Exists(gate.TargetPath))
            return new DocumentOperationOutcome(false, false, "xlsx", "update", gate.TargetPath, null, "Target Excel (.xlsx) file does not exist.");

        var backup = CreateBackup(gate.FullRootTrimmed, gate.TargetPath);
        var (sheetName, grid) = ReadOpenXmlWorkbook(gate.TargetPath);

        if (cellUpdates is not null)
        {
            foreach (var u in cellUpdates)
            {
                if (u.RowIndex >= 0 && u.RowIndex < grid.Count && u.ColumnIndex >= 0)
                {
                    while (grid[u.RowIndex].Count <= u.ColumnIndex) grid[u.RowIndex].Add(string.Empty);
                    grid[u.RowIndex][u.ColumnIndex] = u.NewValue;
                }
            }
        }
        if (appendRows is not null)
        {
            foreach (var r in appendRows) grid.Add(r.ToList());
        }

        WriteOpenXmlWorkbook(gate.TargetPath, sheetName, grid.Select(r => (IReadOnlyList<string>)r).ToList());
        var probe = cellUpdates?.FirstOrDefault()?.NewValue ?? appendRows?.FirstOrDefault()?.FirstOrDefault() ?? "";
        var verified = VerifyXlsxContains(gate.TargetPath, probe);
        return await RecordAndReturnAsync("xlsx", "update", gate.TargetPath, backup, verified,
            verified ? $"VOE verified updated Excel workbook ({grid.Count} rows)." : "Updated Excel VOE failed.", ct).ConfigureAwait(false);
    }

    // =========================================================================
    // 3. Word (.docx) — Genuine OpenXML WordprocessingML Create & Update
    // =========================================================================

    public async Task<DocumentOperationOutcome> CreateWordAsync(
        string rootDir,
        string relativePath,
        string title,
        string subtitle,
        IReadOnlyList<DocumentSection> sections,
        bool explicitUserApproved,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var gate = await AuthorizeAndResolveAsync(rootDir, relativePath, "docx", "create", explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
        if (!gate.Allowed) return gate.ErrorOutcome!;

        EnsureParentDir(gate.TargetPath);
        WriteOpenXmlWordDoc(gate.TargetPath, title, subtitle, sections);

        var verified = VerifyDocxContains(gate.TargetPath, title);
        return await RecordAndReturnAsync("docx", "create", gate.TargetPath, null, verified,
            verified ? $"VOE verified OpenXML Word document '{title}' ({sections.Count} sections)." : "OpenXML Word verification failed.", ct).ConfigureAwait(false);
    }

    public async Task<DocumentOperationOutcome> UpdateWordAsync(
        string rootDir,
        string relativePath,
        IReadOnlyDictionary<string, string>? findAndReplace = null,
        IReadOnlyList<DocumentSection>? appendSections = null,
        bool explicitUserApproved = false,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var gate = await AuthorizeAndResolveAsync(rootDir, relativePath, "docx", "update", explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
        if (!gate.Allowed) return gate.ErrorOutcome!;
        if (!File.Exists(gate.TargetPath))
            return new DocumentOperationOutcome(false, false, "docx", "update", gate.TargetPath, null, "Target Word (.docx) file does not exist.");

        var backup = CreateBackup(gate.FullRootTrimmed, gate.TargetPath);

        XDocument docXml;
        using (var zip = ZipFile.OpenRead(gate.TargetPath))
        {
            var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidOperationException("Missing word/document.xml.");
            using var s = entry.Open();
            docXml = XDocument.Load(s);
        }

        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        if (findAndReplace is not null)
        {
            foreach (var t in docXml.Descendants(w + "t"))
            {
                var val = t.Value;
                foreach (var kv in findAndReplace)
                {
                    if (val.Contains(kv.Key, StringComparison.Ordinal))
                        val = val.Replace(kv.Key, kv.Value, StringComparison.Ordinal);
                }
                t.Value = val;
            }
        }

        var body = docXml.Root?.Element(w + "body");
        if (body is not null && appendSections is not null)
        {
            foreach (var sec in appendSections)
            {
                body.Add(BuildDocxParagraph(w, sec.Heading, bold: true, fontSizeHalfPt: 28, colorHex: "1E3A8A"));
                foreach (var p in sec.Paragraphs)
                    body.Add(BuildDocxParagraph(w, p, bold: false, fontSizeHalfPt: 22, colorHex: "1F2937"));
                if (sec.Bullets is not null)
                {
                    foreach (var b in sec.Bullets)
                        body.Add(BuildDocxParagraph(w, $"• {b}", bold: false, fontSizeHalfPt: 22, colorHex: "374151"));
                }
            }
        }

        // Rewrite updated word/document.xml inside archive cleanly
        var tempZip = gate.TargetPath + ".tmp";
        using (var src = ZipFile.OpenRead(gate.TargetPath))
        using (var dst = ZipFile.Open(tempZip, ZipArchiveMode.Create))
        {
            foreach (var e in src.Entries)
            {
                var outEntry = dst.CreateEntry(e.FullName, CompressionLevel.Optimal);
                using var outStream = outEntry.Open();
                if (string.Equals(e.FullName, "word/document.xml", StringComparison.OrdinalIgnoreCase))
                {
                    docXml.Save(outStream);
                }
                else
                {
                    using var inStream = e.Open();
                    inStream.CopyTo(outStream);
                }
            }
        }
        File.Move(tempZip, gate.TargetPath, overwrite: true);

        var probe = findAndReplace?.Values.FirstOrDefault() ?? appendSections?.FirstOrDefault()?.Heading ?? "";
        var verified = VerifyDocxContains(gate.TargetPath, probe);
        return await RecordAndReturnAsync("docx", "update", gate.TargetPath, backup, verified,
            verified ? "VOE verified updated Word (.docx) document." : "Updated Word (.docx) VOE failed.", ct).ConfigureAwait(false);
    }

    // =========================================================================
    // 4. PDF (.pdf) — ISO 32000 PDF 1.4 Create & Update
    // =========================================================================

    public async Task<DocumentOperationOutcome> CreatePdfAsync(
        string rootDir,
        string relativePath,
        string title,
        string subtitle,
        IReadOnlyList<DocumentSection> sections,
        bool explicitUserApproved,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var gate = await AuthorizeAndResolveAsync(rootDir, relativePath, "pdf", "create", explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
        if (!gate.Allowed) return gate.ErrorOutcome!;

        EnsureParentDir(gate.TargetPath);
        var lines = BuildPdfLines(title, subtitle, sections);
        WritePdf14(gate.TargetPath, lines);

        var verified = VerifyPdfContains(gate.TargetPath, title);
        return await RecordAndReturnAsync("pdf", "create", gate.TargetPath, null, verified,
            verified ? $"VOE verified ISO PDF 1.4 document '{title}'." : "PDF 1.4 verification failed.", ct).ConfigureAwait(false);
    }

    public async Task<DocumentOperationOutcome> UpdatePdfAsync(
        string rootDir,
        string relativePath,
        IReadOnlyList<string> appendLines,
        string? updatedTitle = null,
        bool explicitUserApproved = false,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var gate = await AuthorizeAndResolveAsync(rootDir, relativePath, "pdf", "update", explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
        if (!gate.Allowed) return gate.ErrorOutcome!;
        if (!File.Exists(gate.TargetPath))
            return new DocumentOperationOutcome(false, false, "pdf", "update", gate.TargetPath, null, "Target PDF file does not exist.");

        var backup = CreateBackup(gate.FullRootTrimmed, gate.TargetPath);
        var existingText = ExtractPdfTextStrings(gate.TargetPath);
        var merged = new List<(string Text, bool Bold, int Size)>();

        if (!string.IsNullOrWhiteSpace(updatedTitle))
            merged.Add((updatedTitle.Trim(), true, 16));

        foreach (var line in existingText)
        {
            if (!string.IsNullOrWhiteSpace(line))
                merged.Add((line, false, 11));
        }

        merged.Add(("--- Revision Update ---", true, 12));
        foreach (var added in appendLines)
        {
            foreach (var wrapped in WrapLine(added, 82))
                merged.Add((wrapped, false, 11));
        }

        WritePdf14(gate.TargetPath, merged);
        var probe = appendLines.FirstOrDefault() ?? updatedTitle ?? "";
        var probeToken = probe.Length > 24 ? probe[..24] : probe;
        var verified = VerifyPdfContains(gate.TargetPath, probeToken);
        return await RecordAndReturnAsync("pdf", "update", gate.TargetPath, backup, verified,
            verified ? "VOE verified updated PDF 1.4 document." : "Updated PDF 1.4 VOE failed.", ct).ConfigureAwait(false);
    }

    // =========================================================================
    // Helpers: Security Gate, Backups, CSV, OpenXML & PDF 1.4 Writers
    // =========================================================================

    // an over-long or control-character path is never copied whole into the audit detail
    private static string Shorten(string? s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var clean = new string(s.Select(c => char.IsControl(c) ? '?' : c).ToArray());
        return clean.Length <= 200 ? clean : clean[..200] + "...";
    }

    private async Task<(bool Allowed, string FullRootTrimmed, string TargetPath, DocumentOperationOutcome? ErrorOutcome)> AuthorizeAndResolveAsync(
        string rootDir, string relativePath, string format, string operation, bool explicitUserApproved, string? secondaryPin, CancellationToken ct)
    {
        // Wave 7 (EXB-03..EXB-06): same typed path policy as DocumentService, repeated right before the write (defence in depth):
        // NUL / over-long names, alternate data streams, reserved device names, and junctions / symlinks leading outside the root.
        var safe = SafePathPolicy.Resolve(rootDir, relativePath);
        string fullRootTrimmed;
        try { fullRootTrimmed = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { fullRootTrimmed = rootDir ?? string.Empty; }
        var targetPath = safe.FullPath;

        if (!safe.Allowed)
        {
            const string traversal = "Blocked path traversal outside approved document root.";
            var msg = safe.Refusal == PathRefusal.PathTraversal && !safe.Reason.StartsWith(traversal, StringComparison.Ordinal)
                ? traversal + " " + safe.Reason
                : safe.Reason;
            await _audit.RecordAsync("doc-studio", $"docs.{operation}", PermissionTier.Level4Sensitive, "Blocked", $"{msg} ({Shorten(relativePath)})", ct).ConfigureAwait(false);
            return (false, fullRootTrimmed, targetPath, new DocumentOperationOutcome(false, false, format, operation, targetPath, null, msg));
        }

        var decision = _permissions.Authorize(
            "doc-studio",
            $"{operation} {format.ToUpperInvariant()} document '{relativePath}'",
            PermissionTier.Level4Sensitive,
            explicitUserConfirmed: explicitUserApproved,
            isVoiceInput: false,
            asrConfidence: null,
            secondaryPin: secondaryPin);

        if (!decision.Allowed)
        {
            await _audit.RecordAsync("doc-studio", $"docs.{operation}", PermissionTier.Level4Sensitive, "Blocked", decision.Reason, ct).ConfigureAwait(false);
            return (false, fullRootTrimmed, targetPath, new DocumentOperationOutcome(false, false, format, operation, targetPath, null, decision.Reason));
        }

        return (true, fullRootTrimmed, targetPath, null);
    }

    private async Task<DocumentOperationOutcome> RecordAndReturnAsync(
        string format, string operation, string path, string? backup, bool verified, string evidence, CancellationToken ct)
    {
        await _audit.RecordAsync("doc-studio", $"docs.{operation}", PermissionTier.Level4Sensitive,
            verified ? "Verified" : "VerificationFailed", $"[{format}] {path}: {evidence}", ct).ConfigureAwait(false);
        return new DocumentOperationOutcome(verified, verified, format, operation, path, backup, evidence);
    }

    private static void EnsureParentDir(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
    }

    private static string CreateBackup(string fullRootTrimmed, string targetPath)
    {
        var backupDir = Path.Combine(fullRootTrimmed, ".vaani-backups");
        Directory.CreateDirectory(backupDir);
        var backupPath = Path.Combine(backupDir, $"{Path.GetFileName(targetPath)}.{DateTime.UtcNow:yyyyMMddHHmmssfff}.bak");
        File.Copy(targetPath, backupPath, overwrite: true);
        return backupPath;
    }

    private static string FormatCsvLine(IReadOnlyList<string> cols)
    {
        return string.Join(",", cols.Select(c =>
        {
            var s = c ?? string.Empty;
            if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
                return $"\"{s.Replace("\"", "\"\"")}\"";
            return s;
        }));
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var cur = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (inQuotes)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else if (ch == '"') inQuotes = false;
                else cur.Append(ch);
            }
            else
            {
                if (ch == '"') inQuotes = true;
                else if (ch == ',') { result.Add(cur.ToString()); cur.Clear(); }
                else cur.Append(ch);
            }
        }
        result.Add(cur.ToString());
        return result;
    }

    private static void WriteOpenXmlWorkbook(string filePath, string sheetName, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (File.Exists(filePath)) File.Delete(filePath);
        var safeSheet = Regex.Replace(sheetName, @"[\[\]\:\*\?\/\\]", "").Trim();
        if (string.IsNullOrWhiteSpace(safeSheet)) safeSheet = "Sheet1";
        if (safeSheet.Length > 31) safeSheet = safeSheet[..31];

        using var zip = ZipFile.Open(filePath, ZipArchiveMode.Create);
        WriteZipText(zip, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
            </Types>
            """);
        WriteZipText(zip, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        WriteZipText(zip, "xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
            </Relationships>
            """);
        WriteZipText(zip, "xl/workbook.xml", $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets><sheet name="{System.Security.SecurityElement.Escape(safeSheet)}" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """);
        WriteZipText(zip, "xl/styles.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <fonts count="2">
                <font><sz val="11"/><name val="Calibri"/></font>
                <font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font>
              </fonts>
              <fills count="3">
                <fill><patternFill patternType="none"/></fill>
                <fill><patternFill patternType="gray125"/></fill>
                <fill><patternFill patternType="solid"><fgColor rgb="FF1E3A8A"/></patternFill></fill>
              </fills>
              <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
              <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
              <cellXfs count="2">
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                <xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/>
              </cellXfs>
            </styleSheet>
            """);

        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var sheetData = new XElement(ns + "sheetData");
        for (int r = 0; r < rows.Count; r++)
        {
            var rowEl = new XElement(ns + "row", new XAttribute("r", r + 1));
            for (int c = 0; c < rows[r].Count; c++)
            {
                var cellRef = $"{ColumnIndexToLetters(c)}{r + 1}";
                var raw = rows[r][c] ?? string.Empty;
                var styleId = r == 0 ? "1" : "0";
                if (r > 0 && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                {
                    rowEl.Add(new XElement(ns + "c",
                        new XAttribute("r", cellRef),
                        new XAttribute("s", styleId),
                        new XElement(ns + "v", raw)));
                }
                else
                {
                    rowEl.Add(new XElement(ns + "c",
                        new XAttribute("r", cellRef),
                        new XAttribute("s", styleId),
                        new XAttribute("t", "inlineStr"),
                        new XElement(ns + "is", new XElement(ns + "t", raw))));
                }
            }
            sheetData.Add(rowEl);
        }

        var sheetDoc = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), new XElement(ns + "worksheet", sheetData));
        var entry = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal);
        using var sw = entry.Open();
        sheetDoc.Save(sw);
    }

    private static (string SheetName, List<List<string>> Rows) ReadOpenXmlWorkbook(string filePath)
    {
        string sheetName = "Summary";
        var rows = new List<List<string>>();
        using var zip = ZipFile.OpenRead(filePath);

        var wbEntry = zip.GetEntry("xl/workbook.xml");
        if (wbEntry is not null)
        {
            using var ws = wbEntry.Open();
            var wbDoc = XDocument.Load(ws);
            var sn = wbDoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "sheet")?.Attribute("name")?.Value;
            if (!string.IsNullOrWhiteSpace(sn)) sheetName = sn;
        }

        var sharedStrings = new List<string>();
        var ssEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (ssEntry is not null)
        {
            using var s = ssEntry.Open();
            var ssDoc = XDocument.Load(s);
            foreach (var si in ssDoc.Descendants().Where(e => e.Name.LocalName == "si"))
                sharedStrings.Add(string.Concat(si.Descendants().Where(t => t.Name.LocalName == "t").Select(t => t.Value)));
        }

        var shEntry = zip.GetEntry("xl/worksheets/sheet1.xml") ?? throw new InvalidOperationException("Missing xl/worksheets/sheet1.xml.");
        using var shStream = shEntry.Open();
        var shDoc = XDocument.Load(shStream);
        foreach (var rowEl in shDoc.Descendants().Where(e => e.Name.LocalName == "row"))
        {
            var rList = new List<string>();
            foreach (var c in rowEl.Elements().Where(e => e.Name.LocalName == "c"))
            {
                var tAttr = c.Attribute("t")?.Value;
                if (tAttr == "inlineStr")
                {
                    rList.Add(string.Concat(c.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value)));
                }
                else if (tAttr == "s" && int.TryParse(c.Elements().FirstOrDefault(x => x.Name.LocalName == "v")?.Value, out var idx) && idx < sharedStrings.Count)
                {
                    rList.Add(sharedStrings[idx]);
                }
                else
                {
                    rList.Add(c.Elements().FirstOrDefault(x => x.Name.LocalName == "v")?.Value ?? string.Empty);
                }
            }
            rows.Add(rList);
        }
        return (sheetName, rows);
    }

    private static bool VerifyXlsxContains(string filePath, string expected)
    {
        try
        {
            var (_, rows) = ReadOpenXmlWorkbook(filePath);
            if (rows.Count == 0) return false;
            if (string.IsNullOrWhiteSpace(expected)) return true;
            return rows.SelectMany(r => r).Any(cell => cell.Contains(expected, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    private static void WriteOpenXmlWordDoc(string filePath, string title, string subtitle, IReadOnlyList<DocumentSection> sections)
    {
        if (File.Exists(filePath)) File.Delete(filePath);
        using var zip = ZipFile.Open(filePath, ZipArchiveMode.Create);
        WriteZipText(zip, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
            </Types>
            """);
        WriteZipText(zip, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
            </Relationships>
            """);

        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var body = new XElement(w + "body");
        body.Add(BuildDocxParagraph(w, title, bold: true, fontSizeHalfPt: 40, colorHex: "0F172A"));
        if (!string.IsNullOrWhiteSpace(subtitle))
            body.Add(BuildDocxParagraph(w, subtitle, bold: false, fontSizeHalfPt: 24, colorHex: "475569"));

        foreach (var sec in sections)
        {
            body.Add(BuildDocxParagraph(w, sec.Heading, bold: true, fontSizeHalfPt: 28, colorHex: "1E3A8A"));
            foreach (var p in sec.Paragraphs)
                body.Add(BuildDocxParagraph(w, p, bold: false, fontSizeHalfPt: 22, colorHex: "1F2937"));
            if (sec.Bullets is not null)
            {
                foreach (var b in sec.Bullets)
                    body.Add(BuildDocxParagraph(w, $"• {b}", bold: false, fontSizeHalfPt: 22, colorHex: "374151"));
            }
        }

        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), new XElement(w + "document", new XAttribute(XNamespace.Xmlns + "w", w), body));
        var entry = zip.CreateEntry("word/document.xml", CompressionLevel.Optimal);
        using var s = entry.Open();
        doc.Save(s);
    }

    private static XElement BuildDocxParagraph(XNamespace w, string text, bool bold, int fontSizeHalfPt, string colorHex)
    {
        var rPr = new XElement(w + "rPr",
            new XElement(w + "color", new XAttribute(w + "val", colorHex)),
            new XElement(w + "sz", new XAttribute(w + "val", fontSizeHalfPt)));
        if (bold) rPr.AddFirst(new XElement(w + "b"));

        return new XElement(w + "p",
            new XElement(w + "r",
                rPr,
                new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text ?? string.Empty)));
    }

    private static bool VerifyDocxContains(string filePath, string expected)
    {
        try
        {
            using var zip = ZipFile.OpenRead(filePath);
            var entry = zip.GetEntry("word/document.xml");
            if (entry is null) return false;
            using var s = entry.Open();
            var doc = XDocument.Load(s);
            var fullText = string.Join(" ", doc.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
            return string.IsNullOrWhiteSpace(expected) || fullText.Contains(expected, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static List<(string Text, bool Bold, int Size)> BuildPdfLines(string title, string subtitle, IReadOnlyList<DocumentSection> sections)
    {
        var lines = new List<(string, bool, int)> { (title, true, 18) };
        if (!string.IsNullOrWhiteSpace(subtitle)) lines.Add((subtitle, false, 11));
        lines.Add(("", false, 8));
        foreach (var sec in sections)
        {
            lines.Add((sec.Heading, true, 13));
            foreach (var p in sec.Paragraphs)
                foreach (var w in WrapLine(p, 84)) lines.Add((w, false, 10));
            if (sec.Bullets is not null)
                foreach (var b in sec.Bullets)
                    foreach (var w in WrapLine($"- {b}", 82)) lines.Add((w, false, 10));
            lines.Add(("", false, 6));
        }
        return lines;
    }

    private static void WritePdf14(string filePath, IReadOnlyList<(string Text, bool Bold, int Size)> lines)
    {
        var content = new StringBuilder();
        content.AppendLine("BT");
        int y = 760;
        foreach (var (text, bold, size) in lines)
        {
            if (y < 60) break;
            if (!string.IsNullOrEmpty(text))
            {
                var font = bold ? "/F2" : "/F1";
                var escaped = EscapePdfAscii(text);
                content.AppendLine($"{font} {size} Tf 50 {y} Td ({escaped}) Tj {-50} {-y} Td");
            }
            y -= (size + 6);
        }
        content.AppendLine("ET");

        var streamBytes = Encoding.ASCII.GetBytes(content.ToString());
        using var ms = new MemoryStream();
        void WriteAscii(string s) { var b = Encoding.ASCII.GetBytes(s); ms.Write(b, 0, b.Length); }

        WriteAscii("%PDF-1.4\n");
        var offsets = new List<long> { 0 };

        void AddObj(int num, string body)
        {
            offsets.Add(ms.Position);
            WriteAscii($"{num} 0 obj\n{body}\nendobj\n");
        }

        AddObj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        AddObj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        AddObj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>");
        AddObj(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        AddObj(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>");

        offsets.Add(ms.Position);
        WriteAscii($"6 0 obj\n<< /Length {streamBytes.Length} >>\nstream\n");
        ms.Write(streamBytes, 0, streamBytes.Length);
        WriteAscii("\nendstream\nendobj\n");

        long xrefPos = ms.Position;
        WriteAscii($"xref\n0 {offsets.Count}\n");
        WriteAscii("0000000000 65535 f \n");
        for (int i = 1; i < offsets.Count; i++)
            WriteAscii($"{offsets[i]:D10} 00000 n \n");

        WriteAscii($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        File.WriteAllBytes(filePath, ms.ToArray());
    }

    private static List<string> ExtractPdfTextStrings(string filePath)
    {
        var raw = Encoding.Latin1.GetString(File.ReadAllBytes(filePath));
        return Regex.Matches(raw, @"\(([^()\\]*(?:\\.[^()\\]*)*)\)\s*Tj")
            .Select(m => m.Groups[1].Value.Replace(@"\(", "(").Replace(@"\)", ")").Replace(@"\\", @"\"))
            .ToList();
    }

    private static bool VerifyPdfContains(string filePath, string expected)
    {
        try
        {
            var bytes = File.ReadAllBytes(filePath);
            if (bytes.Length < 100 || !Encoding.ASCII.GetString(bytes, 0, 5).Equals("%PDF-", StringComparison.Ordinal))
                return false;
            if (string.IsNullOrWhiteSpace(expected)) return true;
            var text = string.Join(" ", ExtractPdfTextStrings(filePath));
            return text.Contains(EscapePdfAscii(expected), StringComparison.OrdinalIgnoreCase) ||
                   text.Contains(expected, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static string EscapePdfAscii(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch == '\\') sb.Append(@"\\");
            else if (ch == '(') sb.Append(@"\(");
            else if (ch == ')') sb.Append(@"\)");
            else if (ch >= 32 && ch <= 126) sb.Append(ch);
            else sb.Append(' ');
        }
        return sb.ToString();
    }

    private static IEnumerable<string> WrapLine(string text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cur = new StringBuilder();
        foreach (var w in words)
        {
            if (cur.Length + w.Length + 1 > maxChars && cur.Length > 0)
            {
                yield return cur.ToString();
                cur.Clear();
            }
            if (cur.Length > 0) cur.Append(' ');
            cur.Append(w);
        }
        if (cur.Length > 0) yield return cur.ToString();
    }

    private static string ColumnIndexToLetters(int colIndex)
    {
        var sb = new StringBuilder();
        int n = colIndex + 1;
        while (n > 0)
        {
            n--;
            sb.Insert(0, (char)('A' + (n % 26)));
            n /= 26;
        }
        return sb.ToString();
    }

    private static void WriteZipText(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(content);
    }
}
