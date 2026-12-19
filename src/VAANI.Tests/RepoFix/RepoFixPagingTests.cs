// Owner 2026-12-15: files up to 5 MB; a file is read COMPLETELY, 500 lines a page (fewer only when long lines would not fit the 8,192-token window),
// read_file without a start goes on page by page until the last line, and the loop reminds her to go on until the end.
using VAANI.Agents.RepoFix;
using VAANI.Wiring.RepoFix;
using Xunit;

namespace VAANI.Tests.RepoFix;

public sealed class RepoFixPagingTests
{
    private static string J(string tool, object args) => LoopRig.Json(tool, args);

    private static RepoSandbox Lines(int n, int width = 10)
    {
        var sb = RepoSandbox.Empty("paging");
        sb.Write("big.py", string.Join("\n", Enumerable.Range(1, n).Select(i => ("x" + i).PadRight(width, '_'))) + "\n");
        return sb;
    }

    [Fact]
    public void A_page_is_500_lines_when_the_lines_are_short()
    {
        using var sb = Lines(1200);
        var o = new RepoFileTools(RepoScope.TryCreate(sb.Repo, out _)!).ReadFile("big.py", null, null);
        Assert.Contains("lines 1-500 of 1200", o.Text);
        Assert.Contains("500| x500", o.Text);
        Assert.DoesNotContain("501| ", o.Text);
    }

    [Fact]
    public void A_short_file_is_read_completely_in_one_call()
    {
        using var sb = Lines(420);
        var o = new RepoFileTools(RepoScope.TryCreate(sb.Repo, out _)!).ReadFile("big.py", null, null);
        Assert.Contains("lines 1-420 of 420", o.Text);
        Assert.DoesNotContain("(more:", o.Text);
    }

    [Fact]
    public void Long_lines_make_a_page_shorter_so_it_still_fits_the_window()
    {
        using var sb = Lines(800, width: 120);
        var o = new RepoFileTools(RepoScope.TryCreate(sb.Repo, out _)!).ReadFile("big.py", null, null);
        Assert.True(o.Text.Length <= RepoFileTools.MaxReadChars + 200);
        Assert.Contains("(more: read_file start", o.Text);
    }

    [Fact]
    public async Task Read_file_without_a_start_goes_on_page_by_page_until_the_last_line()
    {
        using var sb = Lines(1200);
        using var r = new LoopRig(sb, new RepoFixOptions { AutoScout = false });
        r.Say(J("read_file", new { path = "big.py" }), J("read_file", new { path = "big.py", n = 2 }), J("read_file", new { path = "big.py", n = 3 }), J("give_up", new { reason = "x" }));
        await r.Run("read it all");
        Assert.Contains("lines 1-500 of 1200", r.Requests[1].Prompt);
        Assert.Contains("continues at line 501", r.Requests[1].Prompt);
        Assert.Contains("lines 501-1000 of 1200", r.Requests[2].Prompt);
        Assert.Contains("lines 1001-1200 of 1200", r.Requests[3].Prompt);
        Assert.Empty(r.Loop.Ledger.ReadCursor);   // the whole file was read
        Assert.Equal("1-1200", r.Loop.Ledger.RangesOf("big.py"));
    }

    [Fact]
    public async Task While_a_file_is_half_read_the_loop_reminds_her_to_go_on_to_the_end()
    {
        using var sb = Lines(1200);
        using var r = new LoopRig(sb, new RepoFixOptions { AutoScout = false });
        r.Say(J("read_file", new { path = "big.py" }), J("list_dir", new { path = "." }), J("give_up", new { reason = "x" }));
        await r.Run("read it all");
        Assert.Contains("You are reading big.py page by page and stopped before line 501", r.Requests[1].Prompt);
        Assert.Contains("You are reading big.py page by page and stopped before line 501", r.Requests[2].Prompt);
    }

    [Fact]
    public async Task A_whole_page_reaches_the_model_uncut()
    {
        using var sb = Lines(1200);
        using var r = new LoopRig(sb, new RepoFixOptions { AutoScout = false });
        r.Say(J("read_file", new { path = "big.py" }), J("give_up", new { reason = "x" }));
        await r.Run("read it all");
        var p = r.Requests[1].Prompt;
        Assert.Contains("1| x1", p);
        Assert.Contains("500| x500", p);
        Assert.DoesNotContain("characters not shown", p);
    }

    [Fact]
    public void Files_up_to_5_MB_are_read_and_bigger_ones_are_refused_honestly()
    {
        using var sb = RepoSandbox.Empty("size");
        sb.Write("ok.txt", new string('a', 4_900_000));
        sb.Write("big.txt", new string('a', 5_100_000));
        var scope = RepoScope.TryCreate(sb.Repo, out _)!;
        Assert.True(scope.Resolve("ok.txt").Ok);
        var big = scope.Resolve("big.txt");
        Assert.Equal(RepoPathError.TooLarge, big.Error);
        Assert.Contains("the limit is 5,000,000", big.Reason);
    }

    [Fact]
    public async Task A_4_MB_file_can_be_edited()
    {
        using var r = new EditRig();
        r.Sb.Write("data.py", string.Concat(Enumerable.Repeat("value = 1\n", 400_000)) + "MARKER = 1\n");
        var o = await r.Edit("data.py", "MARKER = 1", "MARKER = 2");
        Assert.True(o.Succeeded, o.Detail);
    }

    [Fact]
    public async Task The_outline_is_still_there_when_asked_for()
    {
        using var sb = RepoShapes.LongFile();
        using var r = new LoopRig(sb, new RepoFixOptions { AutoScout = false });
        r.Say(J("read_file", new { path = "timetools/text.py", outline = true }), J("give_up", new { reason = "x" }));
        await r.Run(RepoShapes.LongFileIssue);
        Assert.Contains("Its outline", r.Requests[1].Prompt);
        Assert.Empty(r.Loop.Ledger.ReadCursor);
    }
}
