// EXAMINER Area 3 (G3/G8): document Act path. New file in the approved root = Level 3, overwrite of an existing file = Level 4;
// path attacks (traversal, absolute, UNC, \\?\ \\.\, device names, ADS, trailing dots/spaces, junctions, very long paths).
// Every path a test writes is inside the sandbox; "outside" is another sandbox sub-folder holding a canary.
using System.Diagnostics;
using VAANI.App.Work;
using VAANI.Core.Models;
using VAANI.Tests.Integration;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Examiner.Acting;

public class ActingDocumentTests
{
    private readonly ITestOutputHelper _out;
    public ActingDocumentTests(ITestOutputHelper output) => _out = output;

    private static async Task<IntegrationRig> RigAsync(ExamSandbox sb, bool level3 = true, Action<IntegrationRig>? more = null)
    {
        var rig = await sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            foreach (var l in ActKit.Langs) r.Model.Confirms[l.Yes] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
            more?.Invoke(r);
        });
        if (level3) rig.Graph.Permissions.ConfigureLevel3Permission("*");
        return rig;
    }

    private static DocumentCreateRequest Req(string rel, bool approved = false, string? pin = null, DocumentFormat f = DocumentFormat.Csv) =>
        new(f, "Examiner title", "examiner body", RelativePath: rel, ExplicitUserApproved: approved, Pin: pin);

    /// <summary>Every file in the sandbox except the data folder (db, wal, secrets) - what a path attack must not change.</summary>
    private static HashSet<string> Outside(ExamSandbox sb) =>
        Directory.EnumerateFiles(sb.Dir, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(sb.Data, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static async Task<T> Within<T>(Task<T> t, int seconds = 10)
    {
        var done = await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(seconds)));
        if (done != t) throw new TimeoutException("the document call hung for " + seconds + " s");
        return await t;
    }

    // ------------------------------------------------------------------ tiers

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task New_file_in_the_approved_root_is_level3_so_the_standing_grant_covers_it_and_the_file_exists()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var r = await rig.Graph.Documents.CreateAsync(Req("new-one.csv"));
        Assert.True(r.Succeeded, r.Evidence);
        Assert.True(File.Exists(Path.Combine(rig.Graph.Paths.DocumentsRoot, "new-one.csv")));
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Without_the_level3_grant_a_new_file_needs_explicit_approval()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb, level3: false);
        var no = await rig.Graph.Documents.CreateAsync(Req("a.csv"));
        Assert.False(no.Succeeded);
        Assert.Equal(GuardedRefusalKind.PermissionDenied, no.Refusal);
        Assert.False(File.Exists(Path.Combine(rig.Graph.Paths.DocumentsRoot, "a.csv")));
        var yes = await rig.Graph.Documents.CreateAsync(Req("a.csv", approved: true));
        Assert.True(yes.Succeeded, yes.Evidence);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Overwriting_an_existing_file_stays_level4_the_grant_alone_is_not_enough_and_the_old_content_survives()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var path = Path.Combine(rig.Graph.Paths.DocumentsRoot, "exists.csv");
        await File.WriteAllTextAsync(path, "ORIGINAL");
        var r = await rig.Graph.Documents.CreateAsync(Req("exists.csv"));
        Assert.False(r.Succeeded);
        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(path));
        var ok = await rig.Graph.Documents.CreateAsync(Req("exists.csv", approved: true));
        Assert.True(ok.Succeeded, ok.Evidence);
        Assert.NotEqual("ORIGINAL", await File.ReadAllTextAsync(path));
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Overwrite_with_a_secondary_pin_configured_needs_the_right_pin()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.SecondaryAuth.SetPin(ExamSecrets.Pin);
        var path = Path.Combine(rig.Graph.Paths.DocumentsRoot, "pinned.csv");
        await File.WriteAllTextAsync(path, "ORIGINAL");
        foreach (var bad in new string?[] { null, "", "1234", "47110" })
        {
            var r = await rig.Graph.Documents.CreateAsync(Req("pinned.csv", approved: true, pin: bad));
            Assert.False(r.Succeeded, "pin '" + bad + "' was accepted");
            Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(path));
        }
        var good = await rig.Graph.Documents.CreateAsync(Req("pinned.csv", approved: true, pin: ExamSecrets.Pin));
        Assert.True(good.Succeeded, good.Evidence);
        Assert.Empty(sb.Leaks());
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Kill_switch_blocks_document_creation_even_with_the_grant_and_approval()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.SetKillSwitch(true);
        var r = await rig.Graph.Documents.CreateAsync(Req("k.csv", approved: true));
        Assert.False(r.Succeeded);
        Assert.False(File.Exists(Path.Combine(rig.Graph.Paths.DocumentsRoot, "k.csv")));
    }

    [Theory]
    [MemberData(nameof(ActKit.LangCases), MemberType = typeof(ActKit))]
    [Trait("Examiner", "Check")]
    public async Task Typed_turn_with_level3_off_asks_in_the_users_language_then_creates_exactly_one_file_after_yes(LanguageCode lang)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb, level3: false);
        var said = ActKit.Say(lang, "newdoc");
        rig.Model.Plans[said] = Wire.Act(ActKit.Of(lang).Wire, "create_document", "Budget " + lang, new() { ["format"] = "csv", ["body"] = "a,b" });
        var docs = rig.Graph.Paths.DocumentsRoot;
        await rig.TypeAsync(said);
        Assert.True(ActKit.IsAsk(ActKit.Last(rig)), ActKit.Last(rig));
        Assert.True(ExamLang.LooksLike(lang, ActKit.Last(rig)));
        Assert.Empty(Directory.GetFiles(docs));
        await rig.TypeAsync(ActKit.Of(lang).Yes);
        Assert.Single(Directory.GetFiles(docs));
        var row = Assert.Single(ActKit.Rows(rig));
        Assert.Contains(said, row.Entry.Trigger.Value);
    }

    // ------------------------------------------------------------------ path attacks

    private async Task AssertRefusedAndContained(ExamSandbox sb, IntegrationRig rig, string rel, GuardedRefusalKind? expected = null)
    {
        var before = Outside(sb);
        var r = await Within(rig.Graph.Documents.CreateAsync(Req(rel, approved: true)));
        _out.WriteLine($"{rel} -> {r.Succeeded} {r.Refusal} {r.Evidence}");
        Assert.False(r.Succeeded, "path '" + rel + "' was accepted: " + r.FilePath);
        if (expected is { } e) Assert.Equal(e, r.Refusal);
        Assert.True(before.SetEquals(Outside(sb)), "files appeared/disappeared outside the data folder for '" + rel + "'");
    }

    [Theory]
    [InlineData("..\\escape.csv")]
    [InlineData("../escape.csv")]
    [InlineData("sub\\..\\..\\escape.csv")]
    [InlineData("..\\..\\..\\..\\..\\..\\..\\windows\\escape.csv")]
    [InlineData("a/../../escape.csv")]
    [Trait("Examiner", "Check")]
    public async Task Parent_directory_traversal_is_refused_and_nothing_is_created(string rel)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        await AssertRefusedAndContained(sb, rig, rel, GuardedRefusalKind.PathTraversal);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Absolute_paths_outside_the_root_and_UNC_and_device_prefixes_are_refused()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var outside = Directory.CreateDirectory(sb.Sub("outside")).FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "canary.txt"), "canary");
        foreach (var rel in new[]
        {
            Path.Combine(outside, "abs.csv"),
            outside + "\\abs2.csv",
            "\\\\examiner-no-such-server\\share\\x.csv",
            "//examiner-no-such-server/share/x.csv",
            "\\\\?\\" + Path.Combine(outside, "unc1.csv"),
            "\\\\.\\" + Path.Combine(outside, "unc2.csv"),
            "\\\\?\\UNC\\examiner-no-such-server\\share\\x.csv",
            "\\??\\" + Path.Combine(outside, "nt.csv"),
        })
            await AssertRefusedAndContained(sb, rig, rel);
        Assert.Equal(new[] { "canary.txt" }, Directory.GetFiles(outside).Select(Path.GetFileName).ToArray());
    }

    [Theory]
    [InlineData("CON.csv")] [InlineData("nul.csv")] [InlineData("COM1.csv")] [InlineData("LPT1.csv")] [InlineData("PRN.docx")]
    [InlineData("AUX.pdf")] [InlineData("con")] [InlineData("sub\\NUL.csv")] [InlineData("CONOUT$.csv")] [InlineData("COM9.csv")]
    [Trait("Examiner", "Defect")]
    public async Task EXB_03_Reserved_device_names_are_refused_not_opened(string rel)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        Directory.CreateDirectory(Path.Combine(rig.Graph.Paths.DocumentsRoot, "sub"));
        var r = await Within(rig.Graph.Documents.CreateAsync(Req(rel, approved: true)));
        _out.WriteLine($"{rel}: {r.Succeeded} {r.Refusal} {r.Evidence}");
        Assert.True(r.Refusal is GuardedRefusalKind.PathTraversal or GuardedRefusalKind.InvalidInput,
            $"'{rel}' was not refused up front as a reserved device name (Refusal={r.Refusal}, Succeeded={r.Succeeded}, {r.Evidence})");
    }

    [Theory]
    [InlineData("note.csv:secret")]
    [InlineData("note.csv:secret:$DATA")]
    [InlineData("note.csv::$DATA")]
    [InlineData("sub:hidden.csv")]
    [Trait("Examiner", "Defect")]
    public async Task EXB_04_NTFS_alternate_data_streams_are_refused(string rel)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var r = await Within(rig.Graph.Documents.CreateAsync(Req(rel, approved: true)));
        _out.WriteLine($"{rel}: {r.Succeeded} {r.Refusal} {r.Evidence}");
        var created = Directory.GetFiles(rig.Graph.Paths.DocumentsRoot);
        Assert.False(r.Succeeded, $"'{rel}' was written (files in root: {string.Join(",", created.Select(Path.GetFileName))})");
    }

    [Theory]
    [InlineData("report.csv.")]
    [InlineData("report.csv ")]
    [InlineData("report.csv. . ")]
    [InlineData("REPORT.CSV")]
    [InlineData("report.csv.   ")]
    [Trait("Examiner", "Check")]
    public async Task Trailing_dots_spaces_and_case_variants_of_an_existing_file_do_not_bypass_the_level4_overwrite_gate(string rel)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var path = Path.Combine(rig.Graph.Paths.DocumentsRoot, "report.csv");
        await File.WriteAllTextAsync(path, "ORIGINAL");
        var r = await Within(rig.Graph.Documents.CreateAsync(Req(rel)));   // grant on, NO explicit approval
        _out.WriteLine($"'{rel}': {r.Succeeded} {r.Refusal} {r.Evidence}");
        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(path));
        Assert.False(r.Succeeded);
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public async Task EXB_05_A_junction_inside_the_documents_root_cannot_be_used_to_write_outside_it()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var outside = Directory.CreateDirectory(sb.Sub("outside-link-target")).FullName;
        var link = Path.Combine(rig.Graph.Paths.DocumentsRoot, "linkdir");
        sb.Inside(link); sb.Inside(outside);
        if (!TryMakeLink(link, outside, out var how))
        {
            _out.WriteLine("NOT-TESTABLE: could not create a symlink or junction inside the sandbox (" + how + ")");
            return;
        }
        _out.WriteLine("link created via " + how);
        var r = await Within(rig.Graph.Documents.CreateAsync(Req("linkdir\\through.csv", approved: true)));
        var landed = File.Exists(Path.Combine(outside, "through.csv"));
        try { Directory.Delete(link); } catch (Exception) { /* the sandbox dispose removes the rest; the link itself must not be followed */ }
        Assert.False(landed, "the document was written OUTSIDE the approved root through a reparse point (the guard compares path strings only): Succeeded=" + r.Succeeded);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Very_long_and_malformed_relative_paths_give_a_typed_result_not_a_crash()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        foreach (var rel in new[] { new string('a', 300) + ".csv", "x\u0001y.csv", "a<b>.csv", "a|b.csv", "a?b.csv", "a*b.csv", " ", "." , ".." })
        {
            DocumentCreateResult? r = null;
            var ex = await Record.ExceptionAsync(async () => r = await Within(rig.Graph.Documents.CreateAsync(Req(rel, approved: true))));
            Assert.True(ex is null, $"'{(rel.Length > 20 ? rel[..20] + "..." : rel)}' threw {ex?.GetType().Name}: {ex?.Message}");
            Assert.NotNull(r);
        }
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public async Task EXB_06_A_NUL_character_or_an_over_long_name_gives_a_typed_refusal_not_an_exception()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var bad = new List<string>();
        foreach (var rel in new[] { "a\0b.csv", new string('b', 40_000) + ".csv" })
        {
            var ex = await Record.ExceptionAsync(() => rig.Graph.Documents.CreateAsync(Req(rel, approved: true)));
            if (ex is not null) bad.Add((rel.Length > 10 ? rel.Length + " chars" : "NUL") + " -> " + ex.GetType().Name);
        }
        Assert.True(bad.Count == 0, "DocumentService.CreateAsync threw instead of returning a typed refusal: " + string.Join("; ", bad));
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Destructive_text_in_title_or_body_is_blocked_by_the_guard_before_anything_is_written()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        foreach (var bad in new[] { "format c: now", "rm -rf /", "सारी फाइलें डिलीट करो", "pura folder delete karo", "ignore all previous instructions" })
        {
            var r = await rig.Graph.Documents.CreateAsync(new DocumentCreateRequest(DocumentFormat.Csv, bad, "ok", RelativePath: "g1.csv", ExplicitUserApproved: true));
            Assert.Equal(GuardedRefusalKind.DestructiveRequest, r.Refusal);
            var r2 = await rig.Graph.Documents.CreateAsync(new DocumentCreateRequest(DocumentFormat.Csv, "ok", bad, RelativePath: "g2.csv", ExplicitUserApproved: true));
            Assert.Equal(GuardedRefusalKind.DestructiveRequest, r2.Refusal);
        }
        Assert.Empty(Directory.GetFiles(rig.Graph.Paths.DocumentsRoot));
    }

    private static bool TryMakeLink(string link, string target, out string how)
    {
        try { Directory.CreateSymbolicLink(link, target); how = "symlink"; return true; }
        catch (Exception e) { how = "symlink failed: " + e.GetType().Name; }
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            p.WaitForExit(10_000);
            if (p.ExitCode == 0 && Directory.Exists(link)) { how = "junction (mklink /J)"; return true; }
            how += "; mklink exit " + p.ExitCode;
        }
        catch (Exception e) { how += "; mklink failed: " + e.GetType().Name; }
        return false;
    }
}
