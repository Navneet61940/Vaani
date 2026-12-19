// RF 2026-12-14: path confinement of the repo-fix tools (traversal, absolute, UNC, streams, device names, version-control folders, junctions out of the
// folder) and the bounded read tools (list_dir, read_file, search_text).
using System.Diagnostics;
using System.Text;
using VAANI.Agents.RepoFix;
using Xunit;

namespace VAANI.Tests.RepoFix;

internal static class Junction
{
    /// <summary>Creates a directory junction (no admin rights needed). False when it could not be made (then the test checks nothing link-specific).</summary>
    public static bool Make(string link, string target)
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("/c"); psi.ArgumentList.Add("mklink"); psi.ArgumentList.Add("/J"); psi.ArgumentList.Add(link); psi.ArgumentList.Add(target);
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
            p.WaitForExit(10_000);
            return Directory.Exists(link) && new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception) { return false; }
    }
}

public sealed class RepoScopeTests : IDisposable
{
    private readonly RepoSandbox _sb = RepoSandbox.Stats();
    private readonly RepoScope _scope;

    public RepoScopeTests()
    {
        _scope = RepoScope.TryCreate(_sb.Repo, out var why) ?? throw new InvalidOperationException(why);
    }

    public void Dispose() => _sb.Dispose();

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("stats_utils/../../outside.txt")]
    [InlineData("stats_utils\\..\\..\\x.py")]
    [InlineData("..")]
    [InlineData("./../x")]
    public void Traversal_out_of_the_folder_is_refused(string path)
    {
        var r = _scope.Resolve(path, mustExist: false);
        Assert.False(r.Ok);
        Assert.Equal(RepoPathError.Outside, r.Error);
    }

    [Theory]
    [InlineData(@"C:\Windows\win.ini")]
    [InlineData(@"\\server\share\x.py")]
    [InlineData("//server/share/x.py")]
    [InlineData(@"\\?\C:\x.py")]
    public void Absolute_paths_elsewhere_and_network_or_device_paths_are_refused(string path)
    {
        var r = _scope.Resolve(path, mustExist: false);
        Assert.False(r.Ok);
    }

    [Fact]
    public void An_absolute_path_inside_the_folder_is_turned_into_a_relative_one()
    {
        var r = _scope.Resolve(Path.Combine(_sb.Repo, "stats_utils", "core.py"));
        Assert.True(r.Ok, r.Reason);
        Assert.Equal("stats_utils/core.py", r.Relative);
    }

    [Theory]
    [InlineData("stats_utils/core.py:hidden")]
    [InlineData("nul.py")]
    [InlineData("CON")]
    [InlineData("tests/COM1.txt")]
    public void Streams_and_reserved_device_names_are_refused(string path)
    {
        var r = _scope.Resolve(path, mustExist: false);
        Assert.False(r.Ok);
        Assert.Equal(RepoPathError.Invalid, r.Error);
    }

    [Theory]
    [InlineData(".git/config")]
    [InlineData(".GIT/HEAD")]
    [InlineData("sub/.git/hooks/pre-commit")]
    [InlineData(".hg/hgrc")]
    [InlineData(".svn/entries")]
    [InlineData(".vaani-backups/x.bak")]
    public void Version_control_internals_and_backups_are_protected(string path)
    {
        Directory.CreateDirectory(Path.Combine(_sb.Repo, ".git"));
        File.WriteAllText(Path.Combine(_sb.Repo, ".git", "config"), "[core]");
        var r = _scope.Resolve(path, mustExist: false);
        Assert.False(r.Ok);
        Assert.Equal(RepoPathError.Protected, r.Error);
    }

    [Fact]
    public void A_junction_inside_the_folder_that_points_outside_is_refused_for_reading_and_writing()
    {
        var outside = Path.Combine(_sb.Base, "secret");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keys.txt"), "TOP SECRET");
        if (!Junction.Make(Path.Combine(_sb.Repo, "linked"), outside)) return;   // junctions unavailable here: nothing to prove
        var read = _scope.Resolve("linked/keys.txt");
        Assert.False(read.Ok);
        Assert.Equal(RepoPathError.Outside, read.Error);
        var write = _scope.Resolve("linked/new.py", mustExist: false);
        Assert.False(write.Ok);
        Assert.Equal(RepoPathError.Outside, write.Error);
    }

    [Fact]
    public void Files_over_the_size_cap_and_binary_files_are_refused()
    {
        _sb.Write("big.txt", new string('a', (int)RepoScope.MaxFileBytes + 10));
        File.WriteAllBytes(Path.Combine(_sb.Repo, "image.bin"), new byte[] { 1, 2, 0, 3 });
        Assert.Equal(RepoPathError.TooLarge, _scope.Resolve("big.txt").Error);
        Assert.Equal(RepoPathError.Binary, _scope.Resolve("image.bin").Error);
    }

    [Fact]
    public void Missing_files_folders_and_the_root_itself_get_typed_answers()
    {
        Assert.Equal(RepoPathError.Missing, _scope.Resolve("nope.py").Error);
        Assert.True(_scope.Resolve("nope.py", mustExist: false).Ok);
        Assert.Equal(RepoPathError.NotAFile, _scope.Resolve("stats_utils").Error);
        Assert.Equal(RepoPathError.NotADirectory, _scope.Resolve("README.md", directory: true).Error);
        Assert.Equal(RepoPathError.NotAFile, _scope.Resolve(".").Error);
        Assert.True(_scope.Resolve(".", directory: true).Ok);
        Assert.True(_scope.Resolve("", directory: true).Ok);
    }

    [Theory]
    [InlineData("relative\\folder")]
    [InlineData("C:\\")]
    [InlineData("D:")]
    [InlineData("")]
    [InlineData(@"\\server\share")]
    public void Only_an_existing_full_folder_path_can_be_a_scope(string folder)
    {
        Assert.Null(RepoScope.TryCreate(folder, out var why));
        Assert.False(string.IsNullOrWhiteSpace(why));
    }

    [Fact]
    public void A_missing_folder_cannot_be_a_scope()
    {
        Assert.Null(RepoScope.TryCreate(Path.Combine(_sb.Base, "nothing-here"), out var why));
        Assert.Contains("does not exist", why);
    }
}

public sealed class RepoFolderPolicyTests
{
    [Fact]
    public void System_folders_the_profile_root_and_secret_folders_are_never_granted()
    {
        Assert.NotNull(RepoFolderPolicy.Refusal(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        Assert.NotNull(RepoFolderPolicy.Refusal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32")));
        Assert.NotNull(RepoFolderPolicy.Refusal(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.NotNull(RepoFolderPolicy.Refusal(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)));
        Assert.NotNull(RepoFolderPolicy.Refusal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.NotNull(RepoFolderPolicy.Refusal(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        Assert.NotNull(RepoFolderPolicy.Refusal(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)));
        Assert.NotNull(RepoFolderPolicy.Refusal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani")));
        Assert.NotNull(RepoFolderPolicy.Refusal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Protect")));
        Assert.NotNull(RepoFolderPolicy.Refusal("C:\\"));
    }

    [Fact]
    public void Vaani_s_own_data_folder_a_folder_inside_it_and_a_folder_that_contains_it_are_refused()
    {
        var data = Path.Combine(Path.GetTempPath(), "vaani-data-" + Guid.NewGuid().ToString("N")[..6]);
        Assert.NotNull(RepoFolderPolicy.Refusal(data, data));
        Assert.NotNull(RepoFolderPolicy.Refusal(Path.Combine(data, "work"), data));
        Assert.NotNull(RepoFolderPolicy.Refusal(Path.GetDirectoryName(data)!, data));
    }

    [Fact]
    public void A_normal_project_folder_is_allowed()
    {
        Assert.Null(RepoFolderPolicy.Refusal(@"D:\code\myapp"));
        Assert.Null(RepoFolderPolicy.Refusal(@"E:\VaaniSweBench\work\some-repo"));
        Assert.Null(RepoFolderPolicy.Refusal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos", "app")));
    }
}

public sealed class RepoFileToolsTests : IDisposable
{
    private readonly RepoSandbox _sb = RepoSandbox.Pages();
    private readonly RepoFileTools _t;

    public RepoFileToolsTests() => _t = new RepoFileTools(RepoScope.TryCreate(_sb.Repo, out _)!);

    public void Dispose() => _sb.Dispose();

    [Fact]
    public void List_dir_shows_folders_and_files_but_never_version_control_internals()
    {
        Directory.CreateDirectory(Path.Combine(_sb.Repo, ".git"));
        var o = _t.ListDir(".");
        Assert.True(o.Ok);
        Assert.Contains("shop/", o.Text);
        Assert.Contains("README.md", o.Text);
        Assert.DoesNotContain(".git", o.Text);
    }

    [Fact]
    public void List_dir_is_capped()
    {
        for (var i = 0; i < RepoFileTools.MaxListEntries + 15; i++) _sb.Write($"many/f{i:000}.txt", "x");
        var o = _t.ListDir("many");
        Assert.Contains("15 more entries", o.Text);
    }

    [Fact]
    public void List_dir_outside_is_refused()
    {
        Assert.False(_t.ListDir("..").Ok);
        Assert.False(_t.ListDir(@"C:\Windows").Ok);
    }

    [Fact]
    public void Read_file_numbers_the_lines_and_honours_the_range()
    {
        var o = _t.ReadFile("shop/paging.py", 2, 4);
        Assert.True(o.Ok, o.Text);
        Assert.Contains("lines 2-4 of", o.Text);
        Assert.Contains("2| ", o.Text);
        Assert.Contains("4| ", o.Text);
        Assert.DoesNotContain("1| def page_count", o.Text);
        Assert.DoesNotContain("5| ", o.Text);
    }

    [Fact]
    public void Read_file_is_capped_and_says_where_to_continue()
    {
        _sb.Write("long.py", string.Join("\n", Enumerable.Range(1, 1300).Select(i => $"x{i} = {i}")));
        var o = _t.ReadFile("long.py", null, null);
        Assert.Contains($"lines 1-{RepoFileTools.MaxReadLines} of 1300", o.Text);
        Assert.Contains($"(more: read_file start {RepoFileTools.MaxReadLines + 1})", o.Text);
        Assert.True(o.Text.Length <= RepoFileTools.MaxReadChars + 200);
    }

    [Fact]
    public void Read_file_past_the_end_and_empty_files_are_answered_plainly()
    {
        Assert.False(_t.ReadFile("shop/paging.py", 999, null).Ok);
        _sb.Write("empty.py", "");
        Assert.Contains("empty", _t.ReadFile("empty.py", null, null).Text);
    }

    [Fact]
    public void Read_file_handles_crlf_files_without_carriage_returns_in_the_lines()
    {
        File.WriteAllText(Path.Combine(_sb.Repo, "win.py"), "a = 1\r\nb = 2\r\n");
        var o = _t.ReadFile("win.py", null, null);
        Assert.DoesNotContain("\r", o.Text);
        Assert.Contains("2| b = 2", o.Text);
    }

    [Fact]
    public void Read_file_refuses_non_utf8_text()
    {
        File.WriteAllBytes(Path.Combine(_sb.Repo, "latin.txt"), new byte[] { 0x63, 0x61, 0x66, 0xE9, 0x0A });
        Assert.False(_t.ReadFile("latin.txt", null, null).Ok);
    }

    [Fact]
    public void Search_finds_literal_text_with_file_and_line()
    {
        var o = _t.Search("page_count");
        Assert.True(o.Ok);
        Assert.Contains("shop/paging.py:1:", o.Text);
        Assert.Contains("shop/catalogue.py:", o.Text);
    }

    [Fact]
    public void Search_with_a_glob_and_a_sub_folder()
    {
        var o = _t.Search("def ", "shop", "pag*.py");
        Assert.Contains("shop/paging.py", o.Text);
        Assert.DoesNotContain("pricing.py", o.Text);
    }

    [Fact]
    public void Search_with_a_regex_and_an_invalid_regex()
    {
        Assert.Contains("shop/paging.py", _t.Search(@"total\s*//", regex: true).Text);
        Assert.False(_t.Search("(unclosed", regex: true).Ok);
    }

    [Fact]
    public void Search_skips_version_control_and_noise_folders_and_binary_files()
    {
        _sb.Write(".git/config", "page_count = secret");
        _sb.Write("node_modules/x/index.js", "page_count");
        File.WriteAllBytes(Path.Combine(_sb.Repo, "blob.bin"), Encoding.UTF8.GetBytes("page_count\0\0"));
        var o = _t.Search("page_count");
        Assert.DoesNotContain(".git", o.Text);
        Assert.DoesNotContain("node_modules", o.Text);
        Assert.DoesNotContain("blob.bin", o.Text);
    }

    [Fact]
    public void Search_never_follows_a_junction_out_of_the_folder()
    {
        var outside = Path.Combine(_sb.Base, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "leak.py"), "UNIQUE_OUTSIDE_TOKEN");
        if (!Junction.Make(Path.Combine(_sb.Repo, "jn"), outside)) return;
        var o = _t.Search("UNIQUE_OUTSIDE_TOKEN");
        Assert.Contains("0 matching lines", o.Text);
    }

    [Fact]
    public void Search_output_is_capped_at_the_hit_limit()
    {
        _sb.Write("many.py", string.Join("\n", Enumerable.Range(0, 120).Select(i => "needle " + i)));
        var o = _t.Search("needle");
        Assert.Contains("120 matching lines", o.Text);
        Assert.Contains("80 more matching lines not shown", o.Text);
    }

    [Fact]
    public void Search_refuses_empty_or_huge_patterns_and_paths_outside()
    {
        Assert.False(_t.Search("").Ok);
        Assert.False(_t.Search(new string('a', 301)).Ok);
        Assert.False(_t.Search("x", "..").Ok);
        Assert.False(_t.Search("x", glob: "../*.py").Ok);
    }

    [Fact]
    public void Search_in_a_single_file()
    {
        var o = _t.Search("return", "shop/paging.py");
        Assert.Contains("shop/paging.py:5:", o.Text);
        Assert.Contains("1 files searched", o.Text);
    }
}
