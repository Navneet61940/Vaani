// Owner 2026-12-15 ("do not miss any file; new types too"): old Office files made by REAL Microsoft Office (Fixtures\legacy.doc / .xls / .ppt, saved
// once through Word / Excel / PowerPoint in their 97-2003 formats), Outlook .msg (built here from the [MS-CFB] / [MS-OXMSG] layout), TAR / GZip
// archives, a known format under an unknown extension, and an unknown binary type (its text strings, labelled).
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using VAANI.Storage;
using VAANI.Storage.Formats;
using Xunit;

namespace VAANI.Tests.Documents;

public sealed class LegacyFormatTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-legacy-" + Guid.NewGuid().ToString("N"));
    private static readonly DocumentHooks NoHooks = new(null, null);

    public LegacyFormatTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Documents", "Fixtures", name);

    private string P(string name) => Path.Combine(_dir, name);

    [Fact]
    public void An_old_word_doc_made_by_word_is_read_with_its_table_and_no_field_codes()
    {
        var x = DocumentText.Extract(Fixture("legacy.doc"), default, NoHooks);
        Assert.Equal("office-97", x.Method);
        Assert.Contains("Legacy Word fixture", x.Text);
        Assert.Contains("Invoice 5521 for Udaipur office, total 980 rupees.", x.Text);
        Assert.Contains("namaste duniya", x.Text);
        Assert.Contains("Pencil\t12", x.Text);
    }

    [Fact]
    public void An_old_excel_xls_made_by_excel_gives_named_sheets_cells_and_formula_results()
    {
        var x = DocumentText.Extract(Fixture("legacy.xls"), default, NoHooks);
        Assert.Equal("office-97", x.Method);
        Assert.Contains("[sheet Sales]", x.Text);
        Assert.Contains("A2=Mango\tB2=42", x.Text);
        Assert.Contains("A3=Banana\tB3=7.5", x.Text);
        Assert.Contains("B4=49.5", x.Text);            // =B2+B3, the cached result
        Assert.Contains("A5=Label joined", x.Text);    // a formula's text result
        Assert.Contains("[sheet Stock]", x.Text);
        Assert.Contains("A1=Warehouse Kota\tC1=100000", x.Text);
    }

    [Fact]
    public void An_old_powerpoint_ppt_made_by_powerpoint_gives_slide_text_in_order_without_the_master()
    {
        var x = DocumentText.Extract(Fixture("legacy.ppt"), default, NoHooks);
        Assert.Equal("office-97", x.Method);
        Assert.Contains("Revenue grew in Bhopal", x.Text);
        Assert.Contains("Open office in Indore", x.Text);
        Assert.True(x.Text.IndexOf("Quarterly Review", StringComparison.Ordinal) < x.Text.IndexOf("Next Steps", StringComparison.Ordinal));
        Assert.DoesNotContain("Click to edit Master", x.Text);
    }

    [Fact]
    public void A_known_format_under_an_unknown_extension_is_still_read()
    {
        File.Copy(Fixture("legacy.doc"), P("renamed.kdat"));
        var x = DocumentText.Extract(P("renamed.kdat"), default, NoHooks);
        Assert.Contains("Udaipur", x.Text);
    }

    [Fact]
    public void Windows_own_filter_reads_a_type_when_this_pc_has_one()
    {
        // Windows' Office filter (or the installed Office's) reads .doc; on a PC without one this proves nothing and returns
        var t = WindowsFilter.Read(Fixture("legacy.doc"));
        if (t is null) return;
        Assert.Contains("Udaipur", t);
    }

    // ---------------- Outlook .msg ----------------

    private sealed record Node(string Name, byte[]? Data, List<Node>? Children = null);

    /// <summary>A compound file from the [MS-CFB] layout (512-byte sectors, every stream in the regular FAT: the mini-stream cutoff in the header is 0).</summary>
    private static byte[] Cfb(List<Node> rootChildren)
    {
        var flat = new List<(Node N, int Type)>();
        var childOf = new Dictionary<int, List<int>>();
        void Add(Node n, int type, int parent)
        {
            var id = flat.Count; flat.Add((n, type));
            if (parent >= 0) { if (!childOf.TryGetValue(parent, out var l)) childOf[parent] = l = new(); l.Add(id); }
            if (n.Children is { } kids) foreach (var k in kids) Add(k, k.Children is null ? 2 : 1, id);
        }
        Add(new Node("Root Entry", null, rootChildren), 5, -1);
        var dirSectors = (flat.Count + 3) / 4;
        var dataSectors = flat.Sum(f => f.N.Data is { Length: > 0 } d ? (d.Length + 511) / 512 : 0);
        var fatSectors = 1;
        while (fatSectors * 128 < fatSectors + dirSectors + dataSectors) fatSectors++;
        var total = fatSectors + dirSectors + dataSectors;
        var fat = Enumerable.Repeat(0xFFFFFFFFu, fatSectors * 128).ToArray();
        for (var i = 0; i < fatSectors; i++) fat[i] = 0xFFFFFFFD;
        for (var i = 0; i < dirSectors; i++) fat[fatSectors + i] = i == dirSectors - 1 ? 0xFFFFFFFE : (uint)(fatSectors + i + 1);
        var next = fatSectors + dirSectors;
        var start = new uint[flat.Count];
        var body = new MemoryStream();
        for (var i = 0; i < flat.Count; i++)
        {
            var d = flat[i].N.Data;
            if (d is not { Length: > 0 }) { start[i] = 0xFFFFFFFE; continue; }
            var n = (d.Length + 511) / 512;
            start[i] = (uint)next;
            for (var k = 0; k < n; k++) fat[next + k] = k == n - 1 ? 0xFFFFFFFE : (uint)(next + k + 1);
            next += n;
            body.Write(d); body.Write(new byte[n * 512 - d.Length]);
        }
        var o = new MemoryStream();
        var h = new byte[512];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(h, 0);
        BitConverter.GetBytes((ushort)0x3E).CopyTo(h, 0x18); BitConverter.GetBytes((ushort)3).CopyTo(h, 0x1A); BitConverter.GetBytes((ushort)0xFFFE).CopyTo(h, 0x1C);
        BitConverter.GetBytes((ushort)9).CopyTo(h, 0x1E); BitConverter.GetBytes((ushort)6).CopyTo(h, 0x20);
        BitConverter.GetBytes(fatSectors).CopyTo(h, 0x2C); BitConverter.GetBytes(fatSectors).CopyTo(h, 0x30);
        BitConverter.GetBytes(0u).CopyTo(h, 0x38); BitConverter.GetBytes(0xFFFFFFFEu).CopyTo(h, 0x3C); BitConverter.GetBytes(0u).CopyTo(h, 0x40);
        BitConverter.GetBytes(0xFFFFFFFEu).CopyTo(h, 0x44); BitConverter.GetBytes(0u).CopyTo(h, 0x48);
        for (var i = 0; i < 109; i++) BitConverter.GetBytes(i < fatSectors ? (uint)i : 0xFFFFFFFFu).CopyTo(h, 0x4C + i * 4);
        o.Write(h);
        foreach (var f in fat) o.Write(BitConverter.GetBytes(f));
        var dir = new byte[dirSectors * 512];
        for (var i = 0; i < flat.Count; i++)
        {
            var e = i * 128;
            var name = Encoding.Unicode.GetBytes(flat[i].N.Name);
            name.CopyTo(dir, e);
            BitConverter.GetBytes((ushort)(name.Length + 2)).CopyTo(dir, e + 0x40);
            dir[e + 0x42] = (byte)flat[i].Type; dir[e + 0x43] = 1;
            BitConverter.GetBytes(-1).CopyTo(dir, e + 0x44);
            var parent = childOf.FirstOrDefault(kv => kv.Value.Contains(i));
            var right = parent.Value is { } sibs && sibs.IndexOf(i) + 1 < sibs.Count ? sibs[sibs.IndexOf(i) + 1] : -1;
            BitConverter.GetBytes(right).CopyTo(dir, e + 0x48);
            BitConverter.GetBytes(childOf.TryGetValue(i, out var kids) ? kids[0] : -1).CopyTo(dir, e + 0x4C);
            BitConverter.GetBytes(start[i]).CopyTo(dir, e + 0x74);
            BitConverter.GetBytes((uint)(flat[i].N.Data?.Length ?? 0)).CopyTo(dir, e + 0x78);
        }
        for (var i = flat.Count; i < dirSectors * 4; i++) { BitConverter.GetBytes(-1).CopyTo(dir, i * 128 + 0x44); BitConverter.GetBytes(-1).CopyTo(dir, i * 128 + 0x48); BitConverter.GetBytes(-1).CopyTo(dir, i * 128 + 0x4C); }
        o.Write(dir);
        o.Write(body.ToArray());
        Assert.Equal(512 + total * 512, o.Length);
        return o.ToArray();
    }

    private static Node U(string id, string value) => new("__substg1.0_" + id + "001F", Encoding.Unicode.GetBytes(value));

    [Fact]
    public void An_outlook_msg_gives_subject_people_body_and_reads_its_attachments_by_kind()
    {
        var attachment = Encoding.UTF8.GetBytes("Attached note: the godown key is with Ramesh.");
        File.WriteAllBytes(P("mail.msg"), Cfb(new List<Node>
        {
            U("0037", "Dispatch plan for Jodhpur"),
            U("0C1A", "Sunita Sharma"),
            U("0E04", "Accounts Team"),
            U("1000", "Please send 40 cartons on Friday."),
            new("__attach_version1.0_#00000000", null, new List<Node> { U("3707", "note.txt"), new("__substg1.0_37010102", attachment) }),
        }));
        var x = DocumentText.Extract(P("mail.msg"), default, NoHooks);
        Assert.Equal("outlook-msg", x.Method);
        Assert.Contains("Subject: Dispatch plan for Jodhpur", x.Text);
        Assert.Contains("From: Sunita Sharma", x.Text);
        Assert.Contains("To: Accounts Team", x.Text);
        Assert.Contains("Please send 40 cartons on Friday.", x.Text);
        Assert.Contains("== attachment note.txt ==\nAttached note: the godown key is with Ramesh.", x.Text);
    }

    [Fact]
    public void A_damaged_compound_file_says_why_instead_of_hanging()
    {
        var bytes = File.ReadAllBytes(Fixture("legacy.doc"));
        var cut = bytes.AsSpan(0, 1024).ToArray();
        File.WriteAllBytes(P("broken.doc"), cut);
        var x = DocumentText.Extract(P("broken.doc"), default, NoHooks);
        Assert.False(x.HasText && x.Text.Contains("Udaipur"));
        if (!x.HasText) Assert.False(string.IsNullOrWhiteSpace(x.Why));
    }

    // ---------------- archives ----------------

    [Fact]
    public void Tar_and_gzip_archives_are_read_entry_by_entry()
    {
        var src = P("src");
        Directory.CreateDirectory(Path.Combine(src, "inner"));
        File.WriteAllText(Path.Combine(src, "readme.txt"), "tarball text Nagpur");
        File.Copy(Fixture("legacy.xls"), Path.Combine(src, "inner", "sheet.xls"));
        TarFile.CreateFromDirectory(src, P("bundle.tar"), false);
        using (var fs = File.Create(P("bundle.tgz")))
        using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
        using (var tar = File.OpenRead(P("bundle.tar"))) tar.CopyTo(gz);
        using (var fs = File.Create(P("single.txt.gz")))
        using (var gz = new GZipStream(fs, CompressionLevel.Optimal)) gz.Write(Encoding.UTF8.GetBytes("one compressed file from Ajmer"));
        foreach (var name in new[] { "bundle.tar", "bundle.tgz" })
        {
            var x = DocumentText.Extract(P(name), default, NoHooks);
            Assert.True(x.HasText, name + ": " + x.Why);
            Assert.Equal("archive", x.Method);
            Assert.Contains("tarball text Nagpur", x.Text);
            Assert.Contains("A2=Mango", x.Text);   // the .xls inside, read by its own kind
        }
        var single = DocumentText.Extract(P("single.txt.gz"), default, NoHooks);
        Assert.Contains("one compressed file from Ajmer", single.Text);
    }

    [Fact]
    public void A_real_rar_archive_is_read_when_one_is_on_this_pc()
    {
        const string rar = @"C:\SkillPacks\core\intent.rar";
        if (!File.Exists(rar)) return;
        var x = DocumentText.Extract(rar, default, NoHooks);
        Assert.True(x.HasText, x.Why);
        Assert.Equal("archive", x.Method);
        Assert.Contains("== ", x.Text);
    }

    // ---------------- unknown types ----------------

    [Fact]
    public void An_unknown_binary_type_gives_its_text_strings_labelled_as_such()
    {
        var b = new MemoryStream();
        var rnd = new Random(7);
        void Junk(int n) { var j = new byte[n]; rnd.NextBytes(j); for (var i = 0; i < n; i += 3) j[i] = 0; b.Write(j); }
        Junk(300); b.Write(Encoding.ASCII.GetBytes("Mumbai branch quarterly report")); Junk(200);
        b.Write(Encoding.Unicode.GetBytes("Second title in wide characters")); Junk(300);
        File.WriteAllBytes(P("data.qzx"), b.ToArray());
        var x = DocumentText.Extract(P("data.qzx"), default, NoHooks);
        Assert.Equal("strings", x.Method);
        Assert.StartsWith("[text strings found inside a .qzx file whose format Vaani has no reader for", x.Text);
        Assert.Contains("Mumbai branch quarterly report", x.Text);
        Assert.Contains("Second title in wide characters", x.Text);
    }

    [Fact]
    public void Programs_are_named_not_read_and_pure_noise_says_why()
    {
        File.WriteAllBytes(P("tool.exe"), new byte[] { 0x4D, 0x5A, 0, 1, 2 });
        Assert.Contains("a program file (.exe)", DocumentText.Extract(P("tool.exe"), default, NoHooks).Why);
        File.WriteAllBytes(P("noise.zzq"), new byte[] { 0, 1, 2, 0, 3, 0, 255, 0 });
        Assert.Contains("no readable text", DocumentText.Extract(P("noise.zzq"), default, NoHooks).Why);
    }
}
