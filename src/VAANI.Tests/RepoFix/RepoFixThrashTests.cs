// RF6 2026-12-14 (examiner full30_v2: one instance cycled read -> edit -> git_diff for 584 steps): the definition of NEW information is strict, with no
// fixed number anywhere: re-reads of seen lines, git_diff, unchanged test output, A -> B -> A edits and re-edits of the same hunk are no progress; a
// thrashing run ends by the patience and its answer lists what was tried; a productive run is never stopped.
using VAANI.Agents.RepoFix;
using VAANI.Core.Models;
using VAANI.Wiring.RepoFix;
using Xunit;

namespace VAANI.Tests.RepoFix;

public sealed class RepoFixThrashTests
{
    private static string J(string tool, object args) => LoopRig.Json(tool, args);

    private const string A = "    return s[n // 2]";
    private const string B = "    return s[(n - 1) // 2]";

    [Fact]
    public async Task A_500_step_read_edit_diff_cycle_ends_by_patience_and_lists_what_was_tried()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false });
        var n = 0;
        r.Default = _ =>
        {
            n++;
            if (n >= 500) return J("give_up", new { reason = "script end" });
            return (n % 3) switch
            {
                1 => J("read_file", new { path = "stats_utils/core.py", start = 1, end = 23, n }),
                2 => (n / 3) % 2 == 0 ? J("edit_file", new { path = "stats_utils/core.py", old = A, @new = B }) : J("edit_file", new { path = "stats_utils/core.py", old = B, @new = A }),
                _ => J("git_diff", new { n }),
            };
        };
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.True(rep.Steps < 60, rep.Steps.ToString());   // patience 40 + the few first steps that were new
        Assert.Contains("What I tried: edits stats_utils/core.py (", rep.Spoken);
        Assert.Contains("read stats_utils/core.py", rep.Spoken);
        Assert.Contains("oscillation", rep.Markdown);
    }

    [Fact]
    public async Task A_to_B_to_A_edit_oscillation_is_no_progress()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, Patience = 3 });
        r.Say(J("edit_file", new { path = "stats_utils/core.py", old = A, @new = B }),
              J("edit_file", new { path = "stats_utils/core.py", old = B, @new = A }),
              J("edit_file", new { path = "stats_utils/core.py", old = A, @new = B }),
              J("edit_file", new { path = "stats_utils/core.py", old = B, @new = A }));
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(4, rep.Steps);   // only the first edit was progress
    }

    [Fact]
    public async Task Re_editing_the_same_hunk_without_a_new_test_result_is_no_progress()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, Patience = 3 });
        var cur = A;
        for (var i = 0; i < 6; i++) { var next = $"    return s[n // 2]  # try {i}"; var o = cur; r.Say(J("edit_file", new { path = "stats_utils/core.py", old = o, @new = next })); cur = next; }
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(4, rep.Steps);
    }

    [Fact]
    public async Task A_re_edit_of_the_same_hunk_followed_by_a_changed_test_result_keeps_going()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, Patience = 3 });
        var run = 0;
        r.Proc.Answer = (_, _) => new RepoProcessResult(true, 1, false, false, $"{++run} failed", 0, 5, null);
        var cur = A;
        for (var i = 0; i < 5; i++)
        {
            var next = $"    return s[n // 2]  # try {i}"; var o = cur;
            r.Say(J("edit_file", new { path = "stats_utils/core.py", old = o, @new = next }), J("run_tests", new { command = "python -m pytest tests/test_core.py" }));
            cur = next;
        }
        r.Say(J("give_up", new { reason = "x" }));
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.GaveUp, rep.End);
        Assert.Equal(11, rep.Steps);
    }

    [Fact]
    public async Task Edits_of_different_hunks_and_files_are_progress()
    {
        using var sb = RepoShapes.MultiFile();
        using var r = new LoopRig(sb, new RepoFixOptions { AutoScout = false, Patience = 2 });
        r.Say(J("edit_file", new { path = "netlib/settings.py", old = "DEFAULT_TIMEOUT = 30000", @new = "DEFAULT_TIMEOUT = 30" }),
              J("edit_file", new { path = "netlib/client.py", old = "        return wait(job, self.timeout)", @new = "        return wait(job, self.timeout)  # s" }),
              J("git_diff", new { }),
              J("edit_file", new { path = "netlib/client.py", old = "from . import settings", @new = "from . import settings  # seconds" }),
              J("git_diff", new { a = 1 }),
              J("finish", new { summary = "x" }));
        var rep = await r.Run(RepoShapes.MultiFileIssue);
        Assert.Equal(RepoFixEnd.Finished, rep.End);
    }

    [Fact]
    public async Task Git_diff_is_never_progress()
    {
        using var sb = RepoShapes.MultiFile();
        if (!sb.GitInit()) return;
        using var r = new LoopRig(sb, new RepoFixOptions { AutoScout = false, Patience = 2 });
        r.Say(J("git_diff", new { }), J("git_diff", new { a = 1 }), J("git_diff", new { a = 2 }));
        var rep = await r.Run(RepoShapes.MultiFileIssue);
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(2, rep.Steps);
    }

    [Fact]
    public async Task A_re_read_after_an_edit_elsewhere_is_not_new()
    {
        using var sb = RepoShapes.LongFile();
        using var r = new LoopRig(sb, new RepoFixOptions { AutoScout = false, Patience = 2 });
        r.Say(J("read_file", new { path = "timetools/text.py", start = 1, end = 30 }),
              J("edit_file", new { path = "timetools/text.py", old = "\"\"\"Text and time helpers.\"\"\"\n", @new = "\"\"\"Text and time helpers.\n\nMore docs.\"\"\"\n" }),   // shifts every line number
              J("read_file", new { path = "timetools/text.py", start = 6, end = 32 }),   // the same content, new numbers: not new
              J("read_file", new { path = "timetools/text.py", start = 1, end = 5 }),    // the changed region was already shown by the edit's read-back
              J("read_file", new { path = "timetools/text.py", start = 100, end = 110 }),
              J("give_up", new { reason = "x" }));
        var rep = await r.Run(RepoShapes.LongFileIssue);
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(4, rep.Steps);   // read (new), edit (new hunk), re-read of shifted lines (not new), changed region already seen (not new)
    }

    [Fact]
    public async Task Search_hits_seen_before_are_not_new_even_with_other_line_numbers()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, Patience = 2 });
        r.Say(J("search_text", new { pattern = "def median" }),
              J("edit_file", new { path = "stats_utils/core.py", old = "\"\"\"Basic statistics.\"\"\"", @new = "\"\"\"Basic statistics.\n\nMore.\"\"\"" }),
              J("search_text", new { pattern = "def median", a = 1 }),
              J("search_text", new { pattern = "median", path = "stats_utils/core.py" }),
              J("search_text", new { pattern = "def median", a = 2 }),
              J("search_text", new { pattern = "def median", a = 3 }));
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(6, rep.Steps);
    }

    [Fact]
    public async Task Test_output_that_differs_only_in_timing_is_not_new()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, Patience = 2 });
        var t = 0;
        r.Proc.Answer = (_, _) => new RepoProcessResult(true, 1, false, false, $"1 failed in {++t}.0{t}s\nDuration: {t} s", 0, 5, null);
        r.Default = _ => J("run_tests", new { command = "python -m pytest tests/test_core.py" });
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(3, rep.Steps);
    }

    [Theory]
    [InlineData(LanguageCode.English, "What I tried:")]
    [InlineData(LanguageCode.Hinglish, "Maine kya try kiya:")]
    [InlineData(LanguageCode.Hindi, "मैंने क्या आज़माया:")]
    public async Task The_no_progress_answer_lists_what_was_tried_in_the_person_s_language(LanguageCode lang, string expected)
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, Patience = 2 });
        r.Say(J("read_file", new { path = "stats_utils/core.py", start = 1, end = 23 }));
        r.Default = _ => J("git_diff", new { x = Guid.NewGuid().ToString() });
        var rep = await r.Run(lang: lang);
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Contains(expected, rep.Spoken);
        Assert.Equal(0, VAANI.Brain.Conversation.FeminineVoiceGuard.CountMasculineFirstPerson(rep.Spoken));
    }

    [Fact]
    public async Task Lines_changed_by_an_edit_are_new_when_read_for_the_first_time()
    {
        using var sb = RepoShapes.LongFile();
        using var r = new LoopRig(sb, new RepoFixOptions { AutoScout = false, Patience = 1 });
        r.Say(J("read_file", new { path = "timetools/text.py", start = 600, end = 640 }),
              J("edit_file", new { path = "timetools/text.py", old = "def helper_00(value):", @new = "def helper_00(value):  # CHANGED_MARK" }),
              J("read_file", new { path = "timetools/text.py", start = 1, end = 6 }),
              J("give_up", new { reason = "x" }));
        var rep = await r.Run(RepoShapes.LongFileIssue);
        Assert.Equal(RepoFixEnd.GaveUp, rep.End);   // every step brought something new (patience 1 never reached)
    }
}
