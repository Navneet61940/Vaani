// Owner 2026-12-15 ("do not miss any file"): text of the OLD binary Office formats and Outlook mail, inside a compound file (CompoundFile.cs), from the
// published layouts: Word 97-2003 .doc ([MS-DOC] FIB -> CLX piece table), Excel 97-2003 .xls ([MS-XLS] BIFF8: shared strings, label / number / RK cells,
// sheet names), PowerPoint 97-2003 .ppt ([MS-PPT] text atoms, master slides skipped) and Outlook .msg ([MS-OXMSG] subject, people, body; attachments are
// handed back to the caller to be read by their own kind).
using System.Globalization;
using System.Text;

namespace VAANI.Storage.Formats;

public static class LegacyOffice
{
    private static Encoding Ansi
    {
        get
        {
            try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); return Encoding.GetEncoding(1252); } catch (Exception) { return Encoding.Latin1; }
        }
    }

    // ---------------- Word 97-2003 ----------------

    public static string WordText(CompoundFile cf)
    {
        var wd = cf.Find("WordDocument") ?? throw new InvalidDataException("no WordDocument stream");
        var w = cf.Read(wd);
        if (w.Length < 0x01AA) throw new InvalidDataException("FIB too short");
        var flags = BitConverter.ToUInt16(w, 0x0A);
        if ((flags & 0x0100) != 0) throw new InvalidDataException("the document is encrypted");
        var table = cf.Find((flags & 0x0200) != 0 ? "1Table" : "0Table") ?? throw new InvalidDataException("no table stream");
        var t = cf.Read(table);
        var fcClx = BitConverter.ToInt32(w, 0x01A2);
        var lcbClx = BitConverter.ToInt32(w, 0x01A6);
        if (fcClx < 0 || lcbClx <= 0 || fcClx + lcbClx > t.Length) throw new InvalidDataException("no piece table");
        var p = fcClx;
        var end = fcClx + lcbClx;
        while (p < end && t[p] == 0x01) p += 3 + BitConverter.ToUInt16(t, p + 1);   // Prc entries (formatting), skipped
        if (p >= end || t[p] != 0x02) throw new InvalidDataException("no piece descriptor table");
        var lcb = BitConverter.ToInt32(t, p + 1);
        var plc = p + 5;
        var n = (lcb - 4) / 12;
        var sb = new StringBuilder();
        for (var i = 0; i < n; i++)
        {
            var cpStart = BitConverter.ToInt32(t, plc + i * 4);
            var cpEnd = BitConverter.ToInt32(t, plc + (i + 1) * 4);
            var pcd = plc + (n + 1) * 4 + i * 8;
            var fc = BitConverter.ToUInt32(t, pcd + 2);
            var count = cpEnd - cpStart;
            if (count <= 0) continue;
            if ((fc & 0x40000000) != 0)
            {
                var off = (int)((fc & ~0x40000000u) / 2);
                if (off + count <= w.Length) sb.Append(Ansi.GetString(w, off, count));
            }
            else
            {
                var off = (int)fc;
                if (off + count * 2 <= w.Length) sb.Append(Encoding.Unicode.GetString(w, off, count * 2));
            }
        }
        return CleanWord(sb.ToString());
    }

    /// <summary>Word's special characters: field codes (0x13 code 0x14 result 0x15) keep only the result; paragraph / cell / page marks become line
    /// ends or tabs; other control characters go.</summary>
    private static string CleanWord(string s)
    {
        var sb = new StringBuilder(s.Length);
        var depth = 0; var inCode = new Stack<bool>();
        foreach (var c in s)
        {
            switch (c)
            {
                case '\u0013': inCode.Push(true); depth++; continue;
                case '\u0014': if (inCode.Count > 0) { inCode.Pop(); inCode.Push(false); } continue;
                case '\u0015': if (inCode.Count > 0) inCode.Pop(); depth = Math.Max(0, depth - 1); continue;
            }
            if (inCode.Count > 0 && inCode.Peek()) continue;
            if (c is '\r' or '\u000B' or '\u000C') sb.Append('\n');
            else if (c == '\u0007') sb.Append('\t');
            else if (c == '\t' || c == '\n' || c >= ' ') sb.Append(c);
        }
        return string.Join("\n", sb.ToString().Split('\n').Select(l => l.TrimEnd())).Trim();
    }

    // ---------------- Excel 97-2003 (BIFF8) ----------------

    public static string ExcelText(CompoundFile cf)
    {
        var wb = cf.Find("Workbook") ?? cf.Find("Book") ?? throw new InvalidDataException("no Workbook stream");
        var b = cf.Read(wb);
        var records = new List<(int Type, int Off, int Len)>();
        for (var p = 0; p + 4 <= b.Length;)
        {
            var type = BitConverter.ToUInt16(b, p); var len = BitConverter.ToUInt16(b, p + 2);
            if (p + 4 + len > b.Length) break;
            records.Add((type, p + 4, len));
            p += 4 + len;
        }
        if (records.Any(r => r.Type == 0x002F)) throw new InvalidDataException("the workbook is encrypted");
        var sheetNames = new List<string>();
        var sst = new List<string>();
        for (var i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.Type == 0x0085 && r.Len >= 8) sheetNames.Add(ShortString(b, r.Off + 6));
            if (r.Type == 0x00FC)
            {
                var segs = new List<(int Off, int Len)> { (r.Off + 8, r.Len - 8) };
                for (var j = i + 1; j < records.Count && records[j].Type == 0x003C; j++) segs.Add((records[j].Off, records[j].Len));
                ReadSst(b, segs, BitConverter.ToInt32(b, r.Off + 4), sst);
            }
        }
        var sb = new StringBuilder();
        var sheet = -1;
        var cells = new SortedDictionary<(int R, int C), string>();
        void Flush()
        {
            if (sheet < 0) return;
            if (cells.Count > 0)
            {
                sb.Append("[sheet ").Append(sheet < sheetNames.Count ? sheetNames[sheet] : (sheet + 1).ToString(CultureInfo.InvariantCulture)).Append("]\n");
                foreach (var row in cells.GroupBy(c => c.Key.R))
                    sb.Append(string.Join("\t", row.Select(c => Cell(c.Key.R, c.Key.C) + "=" + c.Value))).Append('\n');
            }
            cells.Clear();
        }
        var nest = 0;            // BOF / EOF nesting (a chart inside a sheet is a nested substream)
        var sheetIndex = -1;     // the top-level substream after the globals = the BOUNDSHEET order (worksheets and chart sheets)
        (int R, int C)? pendingFormula = null;
        foreach (var r in records)
        {
            switch (r.Type)
            {
                case 0x0809:   // BOF
                    nest++;
                    if (nest == 1 && BitConverter.ToUInt16(b, r.Off + 2) != 0x0005)
                    {
                        Flush();
                        sheetIndex++;
                        sheet = BitConverter.ToUInt16(b, r.Off + 2) == 0x0010 ? sheetIndex : -1;   // cells only from worksheets
                    }
                    break;
                case 0x000A:   // EOF
                    nest = Math.Max(0, nest - 1);
                    break;
                case 0x00FD when r.Len >= 10 && sheet >= 0:   // LABELSST
                    var isst = BitConverter.ToInt32(b, r.Off + 6);
                    if (isst >= 0 && isst < sst.Count) cells[(BitConverter.ToUInt16(b, r.Off), BitConverter.ToUInt16(b, r.Off + 2))] = sst[isst];
                    break;
                case 0x0204 when sheet >= 0:   // LABEL
                    cells[(BitConverter.ToUInt16(b, r.Off), BitConverter.ToUInt16(b, r.Off + 2))] = LongString(b, r.Off + 6);
                    break;
                case 0x0203 when r.Len >= 14 && sheet >= 0:   // NUMBER
                    cells[(BitConverter.ToUInt16(b, r.Off), BitConverter.ToUInt16(b, r.Off + 2))] = Num(BitConverter.ToDouble(b, r.Off + 6));
                    break;
                case 0x027E when r.Len >= 10 && sheet >= 0:   // RK
                    cells[(BitConverter.ToUInt16(b, r.Off), BitConverter.ToUInt16(b, r.Off + 2))] = Num(Rk(BitConverter.ToUInt32(b, r.Off + 6)));
                    break;
                case 0x00BD when sheet >= 0:   // MULRK
                {
                    var row = BitConverter.ToUInt16(b, r.Off); var col = BitConverter.ToUInt16(b, r.Off + 2);
                    for (var k = 0; r.Off + 4 + k * 6 + 6 <= r.Off + r.Len - 2; k++)
                        cells[(row, col + k)] = Num(Rk(BitConverter.ToUInt32(b, r.Off + 4 + k * 6 + 2)));
                    break;
                }
                case 0x0006 when r.Len >= 20 && sheet >= 0:   // FORMULA: the cached result
                {
                    var key = (BitConverter.ToUInt16(b, r.Off), (int)BitConverter.ToUInt16(b, r.Off + 2));
                    if (BitConverter.ToUInt16(b, r.Off + 12) != 0xFFFF) cells[key] = Num(BitConverter.ToDouble(b, r.Off + 6));
                    else if (b[r.Off + 6] == 0) pendingFormula = key;   // a string result follows in a STRING record
                    break;
                }
                case 0x0207 when pendingFormula is { } pf:   // STRING (a formula's text result)
                    cells[pf] = LongString(b, r.Off);
                    pendingFormula = null;
                    break;
            }
        }
        Flush();
        return sb.ToString().Trim();
    }

    private static string Cell(int r, int c)
    {
        var col = "";
        for (var x = c + 1; x > 0; x = (x - 1) / 26) col = (char)('A' + (x - 1) % 26) + col;
        return col + (r + 1).ToString(CultureInfo.InvariantCulture);
    }

    private static string Num(double d) => d.ToString("G15", CultureInfo.InvariantCulture);

    private static double Rk(uint rk)
    {
        double v = (rk & 2) != 0 ? (int)rk >> 2 : BitConverter.Int64BitsToDouble((long)(rk & 0xFFFFFFFC) << 32);
        return (rk & 1) != 0 ? v / 100 : v;
    }

    private static string ShortString(byte[] b, int p)
    {
        int cch = b[p]; var high = (b[p + 1] & 1) != 0;
        return high ? Encoding.Unicode.GetString(b, p + 2, cch * 2) : Ansi.GetString(b, p + 2, cch);
    }

    private static string LongString(byte[] b, int p)
    {
        int cch = BitConverter.ToUInt16(b, p); var high = (b[p + 2] & 1) != 0;
        return high ? Encoding.Unicode.GetString(b, p + 3, Math.Min(cch * 2, b.Length - p - 3)) : Ansi.GetString(b, p + 3, Math.Min(cch, b.Length - p - 3));
    }

    /// <summary>The shared string table over the SST record and its CONTINUE records: a string's characters may cross into the next record, which then
    /// starts with a new option byte (high-byte flag).</summary>
    private static void ReadSst(byte[] b, List<(int Off, int Len)> segs, int unique, List<string> into)
    {
        var si = 0; var pos = segs[0].Off; var segEnd = segs[0].Off + segs[0].Len;
        bool Next() { si++; if (si >= segs.Count) return false; pos = segs[si].Off; segEnd = segs[si].Off + segs[si].Len; return true; }
        bool Ensure(int n) { while (pos + n > segEnd) { if (pos < segEnd) return false; if (!Next()) return false; } return true; }
        void Skip(int n) { while (n > 0) { var take = Math.Min(n, segEnd - pos); pos += take; n -= take; if (n > 0 && !Next()) return; } }
        for (var k = 0; k < unique; k++)
        {
            if (!Ensure(3)) break;
            int cch = BitConverter.ToUInt16(b, pos); var opt = b[pos + 2]; pos += 3;
            var high = (opt & 1) != 0; var rich = (opt & 8) != 0; var ext = (opt & 4) != 0;
            var runs = 0; var extLen = 0;
            if (rich) { if (!Ensure(2)) break; runs = BitConverter.ToUInt16(b, pos); pos += 2; }
            if (ext) { if (!Ensure(4)) break; extLen = BitConverter.ToInt32(b, pos); pos += 4; }
            var sb = new StringBuilder(cch);
            var left = cch;
            while (left > 0)
            {
                if (pos >= segEnd) { if (!Next()) break; high = (b[pos] & 1) != 0; pos++; }
                var bytesPer = high ? 2 : 1;
                var can = Math.Min(left, (segEnd - pos) / bytesPer);
                if (can <= 0) { pos = segEnd; continue; }
                sb.Append(high ? Encoding.Unicode.GetString(b, pos, can * 2) : Ansi.GetString(b, pos, can));
                pos += can * bytesPer; left -= can;
            }
            into.Add(sb.ToString());
            Skip(runs * 4 + extLen);
        }
    }

    // ---------------- PowerPoint 97-2003 ----------------

    public static string PowerPointText(CompoundFile cf)
    {
        var doc = cf.Find("PowerPoint Document") ?? throw new InvalidDataException("no PowerPoint Document stream");
        var b = cf.Read(doc);
        if (cf.Find("EncryptedSummary") is not null) throw new InvalidDataException("the presentation is encrypted");
        var sb = new StringBuilder();
        Walk(b, 0, b.Length, sb, inMaster: false, depth: 0);
        return sb.ToString().Trim();
    }

    private static void Walk(byte[] b, int start, int end, StringBuilder sb, bool inMaster, int depth)
    {
        var p = start;
        while (p + 8 <= end && depth < 64)
        {
            var verInst = BitConverter.ToUInt16(b, p); var type = BitConverter.ToUInt16(b, p + 2); var len = BitConverter.ToInt32(b, p + 4);
            if (len < 0 || p + 8 + len > end) break;
            var body = p + 8;
            if ((verInst & 0x0F) == 0x0F) Walk(b, body, body + len, sb, inMaster || type == 0x03F8, depth + 1);   // a container (0x03F8 = main master)
            else if (!inMaster)
            {
                if (type == 0x03EE) sb.Append("[slide]\n");   // SlideAtom: a new slide starts
                else if (type == 0x0FA0) sb.Append(Encoding.Unicode.GetString(b, body, len).Replace('\r', '\n').Replace('\u000B', '\n')).Append('\n');   // TextCharsAtom
                else if (type == 0x0FA8) sb.Append(Ansi.GetString(b, body, len).Replace('\r', '\n').Replace('\u000B', '\n')).Append('\n');   // TextBytesAtom
            }
            p = body + len;
        }
    }

    // ---------------- Outlook .msg ----------------

    /// <summary>The mail's subject, people, date-free body and its attachments (file name + bytes) for the caller to read by kind.</summary>
    public static (string Text, IReadOnlyList<(string Name, byte[] Data)> Attachments) MailText(CompoundFile cf)
    {
        string? Prop(CompoundFile.Entry storage, string id)
        {
            if (cf.Find("__substg1.0_" + id + "001F", storage) is { } u) return Encoding.Unicode.GetString(cf.Read(u)).TrimEnd('\0');
            if (cf.Find("__substg1.0_" + id + "001E", storage) is { } a) return Ansi.GetString(cf.Read(a)).TrimEnd('\0');
            return null;
        }
        var root = cf.Root;
        var sb = new StringBuilder();
        void Line(string label, string? v) { if (!string.IsNullOrWhiteSpace(v)) sb.Append(label).Append(": ").Append(v.Trim()).Append('\n'); }
        Line("Subject", Prop(root, "0037"));
        Line("From", Prop(root, "0C1A") ?? Prop(root, "0065"));
        Line("To", Prop(root, "0E04"));
        Line("Cc", Prop(root, "0E03"));
        var body = Prop(root, "1000");
        if (string.IsNullOrWhiteSpace(body) && cf.Find("__substg1.0_10130102", root) is { } html)
            body = VAANI.Storage.DocumentText.HtmlToText(Encoding.UTF8.GetString(cf.Read(html)));
        if (!string.IsNullOrWhiteSpace(body)) sb.Append('\n').Append(body.Trim()).Append('\n');
        var atts = new List<(string, byte[])>();
        foreach (var st in cf.Children(root).Where(e => e.Type == 1 && e.Name.StartsWith("__attach_version1.0_", StringComparison.OrdinalIgnoreCase)))
        {
            var name = Prop(st, "3707") ?? Prop(st, "3704") ?? "attachment";
            if (cf.Find("__substg1.0_37010102", st) is { } data) atts.Add((name, cf.Read(data)));
        }
        return (sb.ToString().Trim(), atts);
    }
}
