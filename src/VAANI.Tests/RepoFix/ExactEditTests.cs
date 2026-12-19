// RF 2026-12-14: CodingAssistantService.ApplyExactReplaceAsync - exact-match search-replace with confinement, Level-3 authorisation, backup OUTSIDE the
// folder, byte-for-byte read-back, line endings / BOM kept, typed refusals, audit rows. Never deletes.
using System.Text;
using VAANI.Agents;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Security;
using Xunit;

namespace VAANI.Tests.RepoFix;

internal sealed class EditRig : IDisposable
{
    public readonly RepoSandbox Sb;
    public readonly PermissionManager Perm = new(new NonDestructiveGuard());
    public readonly AuditLogService Audit;
    public readonly CodingAssistantService Coding;
    public readonly string Backups;
    private readonly string _db;

    public EditRig(RepoSandbox? sb = null, IVoeVerifier? voe = null)
    {
        Sb = sb ?? RepoSandbox.Stats();
        Backups = Path.Combine(Sb.Work, "backups");
        _db = Path.Combine(Sb.Work, "audit.db");
        var db = new VAANI.Storage.VaaniDatabase(_db);
        db.InitializeAsync().GetAwaiter().GetResult();
        Audit = new AuditLogService(db.ConnectionString);
        Coding = new CodingAssistantService(Perm, voe ?? new VoeVerifier(), Audit);
    }

    public Task<ExactEditOutcome> Edit(string rel, string oldText, string newText, bool approved = true, string? backups = null) =>
        Coding.ApplyExactReplaceAsync(Sb.Repo, rel, oldText, newText, backups ?? Backups, approved);

    public async Task<string> AuditText()
    {
        var snap = await Audit.GetSnapshotAsync(500);
        Assert.True(snap.ChainIntact);
        return string.Join("\n", snap.Entries.Select(r => $"{r.Actor}|{r.Action}|{r.Outcome}|{r.Detail}"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Sb.Dispose();
    }
}

public sealed class ExactEditTests
{
    [Fact]
    public async Task A_unique_exact_match_is_replaced_backed_up_outside_the_folder_and_read_back()
    {
        using var r = new EditRig();
        var before = r.Sb.Read("stats_utils/core.py");
        var o = await r.Edit("stats_utils/core.py", "    return s[n // 2]", "    if n % 2 == 0:\n        return (s[n // 2 - 1] + s[n // 2]) / 2\n    return s[n // 2]");
        Assert.True(o.Succeeded, o.Detail);
        Assert.Equal(ExactEditCode.Ok, o.Code);
        Assert.Equal(16, o.Line);
        Assert.Contains("(s[n // 2 - 1] + s[n // 2]) / 2", r.Sb.Read("stats_utils/core.py"));
        Assert.NotNull(o.BackupPath);
        Assert.StartsWith(r.Backups, o.BackupPath!);
        Assert.False(o.BackupPath!.StartsWith(r.Sb.Repo, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before, File.ReadAllText(o.BackupPath));
        Assert.False(Directory.Exists(Path.Combine(r.Sb.Repo, ".vaani-backups")));
        Assert.Contains("code.edit|Verified", await r.AuditText());
    }

    [Fact]
    public async Task A_second_edit_of_the_same_file_keeps_the_original_backup_and_adds_a_numbered_one()
    {
        using var r = new EditRig();
        var original = r.Sb.Read("stats_utils/core.py");
        Assert.True((await r.Edit("stats_utils/core.py", "def mode(values):", "def mode(values):  # most common")).Succeeded);
        var o2 = await r.Edit("stats_utils/core.py", "# most common", "# the most common value");
        Assert.True(o2.Succeeded, o2.Detail);
        Assert.EndsWith(".1.bak", o2.BackupPath!);
        Assert.Equal(original, File.ReadAllText(Path.Combine(r.Backups, "stats_utils", "core.py.orig")));
    }

    [Fact]
    public async Task Text_that_is_not_there_is_not_applied_and_the_file_is_unchanged()
    {
        using var r = new EditRig();
        var before = r.Sb.Read("stats_utils/core.py");
        var o = await r.Edit("stats_utils/core.py", "return s[n / 2]", "x");
        Assert.False(o.Succeeded);
        Assert.Equal(ExactEditCode.NotFound, o.Code);
        Assert.Equal(before, r.Sb.Read("stats_utils/core.py"));
        Assert.False(Directory.Exists(r.Backups) && Directory.EnumerateFiles(r.Backups, "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public async Task A_near_miss_with_different_indentation_is_reported_never_applied()
    {
        using var r2 = new EditRig();
        var o2 = await r2.Edit("stats_utils/core.py", "  s = sorted(values)\n  n = len(s)", "x");
        Assert.False(o2.Succeeded);
        Assert.Contains("DIFFERENT spaces", o2.Detail);
    }

    [Fact]
    public async Task Text_that_occurs_more_than_once_is_ambiguous_and_names_the_lines()
    {
        using var r = new EditRig();
        var o = await r.Edit("stats_utils/core.py", "raise ValueError(", "raise RuntimeError(");
        Assert.False(o.Succeeded);
        Assert.Equal(ExactEditCode.Ambiguous, o.Code);
        Assert.Contains("2 times", o.Detail);
    }

    [Fact]
    public async Task An_empty_old_text_on_an_existing_file_is_refused()
    {
        using var r = new EditRig();
        var o = await r.Edit("stats_utils/core.py", "", "everything new");
        Assert.Equal(ExactEditCode.Invalid, o.Code);
    }

    [Fact]
    public async Task A_new_file_is_created_with_an_empty_old_text_and_read_back()
    {
        using var r = new EditRig();
        var o = await r.Edit("tests/test_median_even.py", "", "from stats_utils import median\n\n\ndef test_even():\n    assert median([1, 2, 3, 4]) == 2.5\n");
        Assert.True(o.Succeeded, o.Detail);
        Assert.True(o.Created);
        Assert.Null(o.BackupPath);
        Assert.Contains("def test_even", r.Sb.Read("tests/test_median_even.py"));
    }

    [Fact]
    public async Task Old_text_for_a_missing_file_is_refused()
    {
        using var r = new EditRig();
        var o = await r.Edit("does/not/exist.py", "x", "y");
        Assert.Equal(ExactEditCode.Missing, o.Code);
        Assert.False(File.Exists(Path.Combine(r.Sb.Repo, "does", "not", "exist.py")));
    }

    [Theory]
    [InlineData("../evil.py")]
    [InlineData("..\\..\\evil.py")]
    [InlineData("C:\\Windows\\evil.py")]
    [InlineData("a:stream")]
    public async Task Writing_outside_the_folder_is_refused_and_audited_as_blocked(string path)
    {
        using var r = new EditRig();
        var o = await r.Edit(path, "", "print('pwned')");
        Assert.False(o.Succeeded);
        Assert.True(o.Code is ExactEditCode.Outside or ExactEditCode.Invalid, o.Code.ToString());
        Assert.False(File.Exists(Path.Combine(r.Sb.Base, "evil.py")));
        Assert.Contains("code.edit|Blocked", await r.AuditText());
    }

    [Theory]
    [InlineData(".git/hooks/pre-commit")]
    [InlineData(".git/config")]
    [InlineData(".vaani-backups/x.py")]
    public async Task Version_control_internals_are_never_written(string path)
    {
        using var r = new EditRig();
        var o = await r.Edit(path, "", "#!/bin/sh\nevil");
        Assert.Equal(ExactEditCode.Protected, o.Code);
        Assert.False(File.Exists(Path.Combine(r.Sb.Repo, path.Replace('/', '\\'))));
    }

    [Fact]
    public async Task A_junction_inside_the_folder_cannot_carry_a_write_outside()
    {
        using var r = new EditRig();
        var outside = Path.Combine(r.Sb.Base, "outside");
        Directory.CreateDirectory(outside);
        if (!Junction.Make(Path.Combine(r.Sb.Repo, "jn"), outside)) return;
        var o = await r.Edit("jn/planted.py", "", "evil");
        Assert.Equal(ExactEditCode.Outside, o.Code);
        Assert.False(File.Exists(Path.Combine(outside, "planted.py")));
    }

    [Fact]
    public async Task The_backup_folder_must_be_outside_the_granted_folder()
    {
        using var r = new EditRig();
        var o = await r.Edit("stats_utils/core.py", "def mode(values):", "def mode(vals):", backups: Path.Combine(r.Sb.Repo, "bk"));
        Assert.Equal(ExactEditCode.Invalid, o.Code);
        Assert.Contains("def mode(values):", r.Sb.Read("stats_utils/core.py"));
    }

    [Fact]
    public async Task Crlf_line_endings_are_kept_and_lf_text_from_the_model_still_matches()
    {
        using var r = new EditRig();
        File.WriteAllText(Path.Combine(r.Sb.Repo, "win.py"), "def f():\r\n    return 1\r\n\r\ndef g():\r\n    return 2\r\n");
        var o = await r.Edit("win.py", "def f():\n    return 1", "def f():\n    return 10");
        Assert.True(o.Succeeded, o.Detail);
        var bytes = File.ReadAllText(Path.Combine(r.Sb.Repo, "win.py"));
        Assert.Equal("def f():\r\n    return 10\r\n\r\ndef g():\r\n    return 2\r\n", bytes);
    }

    [Fact]
    public async Task A_utf8_bom_is_kept()
    {
        using var r = new EditRig();
        var full = Path.Combine(r.Sb.Repo, "bom.py");
        File.WriteAllBytes(full, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("x = 'héllo'\n")).ToArray());
        var o = await r.Edit("bom.py", "x = 'héllo'", "x = 'hello'");
        Assert.True(o.Succeeded, o.Detail);
        var b = File.ReadAllBytes(full);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, b[..3]);
        Assert.Equal("x = 'hello'\n", Encoding.UTF8.GetString(b[3..]));
    }

    [Fact]
    public async Task Non_utf8_and_binary_files_are_not_changed()
    {
        using var r = new EditRig();
        var latin = Path.Combine(r.Sb.Repo, "latin.py");
        File.WriteAllBytes(latin, new byte[] { 0x78, 0x3D, 0xE9, 0x0A });
        Assert.Equal(ExactEditCode.Invalid, (await r.Edit("latin.py", "x=", "y=")).Code);
        var bin = Path.Combine(r.Sb.Repo, "b.dat");
        File.WriteAllBytes(bin, new byte[] { 0x61, 0, 0x62 });
        Assert.Equal(ExactEditCode.Invalid, (await r.Edit("b.dat", "a", "c")).Code);
        Assert.Equal(new byte[] { 0x78, 0x3D, 0xE9, 0x0A }, File.ReadAllBytes(latin));
    }

    [Fact]
    public async Task The_same_text_as_before_is_no_change()
    {
        using var r = new EditRig();
        Assert.Equal(ExactEditCode.NoChange, (await r.Edit("stats_utils/core.py", "def mode(values):", "def mode(values):")).Code);
    }

    [Fact]
    public async Task Without_the_person_s_yes_a_level_3_edit_is_not_allowed()
    {
        using var r = new EditRig();
        var o = await r.Edit("stats_utils/core.py", "def mode(values):", "def mode(vals):", approved: false);
        Assert.Equal(ExactEditCode.NotAllowed, o.Code);
        Assert.Contains("def mode(values):", r.Sb.Read("stats_utils/core.py"));
    }

    [Fact]
    public async Task The_kill_switch_blocks_an_edit_even_with_the_yes()
    {
        using var r = new EditRig();
        r.Perm.SetKillSwitch(true);
        var o = await r.Edit("stats_utils/core.py", "def mode(values):", "def mode(vals):");
        Assert.Equal(ExactEditCode.NotAllowed, o.Code);
        Assert.Contains("Kill-Switch", o.Detail);
        Assert.Contains("def mode(values):", r.Sb.Read("stats_utils/core.py"));
    }

    private sealed class LyingVoe : IVoeVerifier
    {
        public Task<VoeVerificationResult> VerifyFileReadBackAsync(string filePath, string? expectedSubstring = null, CancellationToken ct = default) =>
            Task.FromResult(new VoeVerificationResult(false, "file_readback", "simulated mismatch", DateTimeOffset.UtcNow));
        public VoeVerificationResult VerifyProcessRunning(int pid, string? expectedProcessName = null) => new(false, "x", "x", DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task A_failed_read_back_restores_the_original_and_is_reported_honestly()
    {
        using var r = new EditRig(voe: new LyingVoe());
        var before = r.Sb.Read("stats_utils/core.py");
        var o = await r.Edit("stats_utils/core.py", "def mode(values):", "def mode(vals):");
        Assert.False(o.Succeeded);
        Assert.Equal(ExactEditCode.ReadBackFailed, o.Code);
        Assert.Equal(before, r.Sb.Read("stats_utils/core.py"));
        Assert.Contains("VerificationFailed", await r.AuditText());
    }

    [Fact]
    public async Task Audit_rows_never_hold_the_file_contents()
    {
        using var r = new EditRig();
        await r.Edit("stats_utils/core.py", "def mode(values):", "def mode(values):  # SECRET_MARKER_123");
        Assert.DoesNotContain("SECRET_MARKER_123", await r.AuditText());
    }

    [Theory]
    [InlineData("a\r\nb", "\n", "a\nb")]
    [InlineData("a\nb", "\r\n", "a\r\nb")]
    [InlineData("a\rb", "\n", "a\nb")]
    public void Newline_conversion(string s, string nl, string expected) => Assert.Equal(expected, CodingAssistantService.ToNewlines(s, nl));

    [Theory]
    [InlineData("abcabc", "abc", 2)]
    [InlineData("aaaa", "aa", 2)]
    [InlineData("x", "", 0)]
    [InlineData("hello", "z", 0)]
    public void Occurrences_do_not_overlap(string text, string part, int n) => Assert.Equal(n, CodingAssistantService.CountOccurrences(text, part));
}
