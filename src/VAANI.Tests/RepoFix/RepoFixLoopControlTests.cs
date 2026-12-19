// RF2 2026-12-14: loop control after the examiner's run 2 (7 of 20 runs re-read the same code until the 25-step cap, 3 edited but never tested, 2 ended
// with "kaam mere bas mein nahi" and no card): read memory (a range is never read twice), outline for long files, the code in focus kept in view,
// the task's names searched before step 1, progress rules (nudge, exploring closed, edit and test reserve), Vaani's own syntax check after an edit,
// honest reports, and the planner rescue to repo_fix. Generic sandbox repos of different shapes only.
using System.Text.Json;
using VAANI.Agents.RepoFix;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using VAANI.Wiring.RepoFix;
using Xunit;

namespace VAANI.Tests.RepoFix;

public sealed class RepoFixReadMemoryTests
{
    private static string J(string tool, object args) => LoopRig.Json(tool, args);

    [Fact]
    public async Task A_range_read_twice_is_answered_from_memory_and_counted_as_wasted()
    {
        using var r = new LoopRig().Say(
            J("read_file", new { path = "stats_utils/core.py", start = 1, end = 23 }),
            J("read_file", new { path = "stats_utils/core.py", start = 10, end = 20 }),
            J("give_up", new { reason = "x" }));
        var rep = await r.Run();
        var p = r.Requests[2].Prompt;
        Assert.Contains("ALREADY READ: you read stats_utils/core.py lines 10-20 at step 1", p);
        Assert.Contains("wasted step (1 so far)", p);
        Assert.Contains("Next: make your edit with edit_file", p);
        Assert.Equal(1, r.Loop.Ledger.WastedReads);
        Assert.Contains("wasted steps (repeated reads / repeated calls): 1", rep.Markdown);
    }

    [Fact]
    public async Task The_repeat_excerpt_shows_the_lines_around_the_task_s_names_at_most_40()
    {
        using var sb = RepoShapes.LongFile();
        using var r = new LoopRig(sb).Say(
            J("read_file", new { path = "timetools/text.py", start = 520, end = 660 }),
            J("read_file", new { path = "timetools/text.py", start = 520, end = 660 }),
            J("give_up", new { reason = "x" }));
        await r.Run(RepoShapes.LongFileIssue);
        var p = r.Requests[2].Prompt;
        var at = p.IndexOf("ALREADY READ", StringComparison.Ordinal);
        Assert.True(at > 0);
        var excerpt = p[at..];
        Assert.Contains("def parse_duration(text):", excerpt);
        var numbered = excerpt.Split('\n').Count(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\d+\| "));
        Assert.InRange(numbered, 1, RepoFixTools.RepeatExcerptLines);
    }

    [Fact]
    public async Task A_range_that_is_only_partly_read_is_read_normally()
    {
        using var sb = RepoShapes.LongFile();
        using var r = new LoopRig(sb).Say(
            J("read_file", new { path = "timetools/text.py", start = 1, end = 50 }),
            J("read_file", new { path = "timetools/text.py", start = 40, end = 90 }),
            J("give_up", new { reason = "x" }));
        await r.Run(RepoShapes.LongFileIssue);
        Assert.DoesNotContain("ALREADY READ", r.Requests[2].Prompt);
        Assert.Contains("lines 40-90 of", r.Requests[2].Prompt);
        Assert.Equal(0, r.Loop.Ledger.WastedReads);
    }

    [Fact]
    public async Task After_an_edit_the_file_may_be_read_again_because_its_lines_moved()
    {
        using var r = new LoopRig().Say(
            J("read_file", new { path = "stats_utils/core.py", start = 1, end = 23 }),
            J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }),
            J("read_file", new { path = "stats_utils/core.py", start = 1, end = 10 }),
            J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.DoesNotContain("ALREADY READ", r.Requests[3].Prompt);
        Assert.Equal(0, r.Loop.Ledger.WastedReads);
    }

    [Fact]
    public async Task A_long_file_asked_for_its_outline_gives_the_definitions_not_its_first_lines()
    {
        using var sb = RepoShapes.LongFile();
        using var r = new LoopRig(sb).Say(J("read_file", new { path = "timetools/text.py", outline = true }), J("give_up", new { reason = "x" }));
        await r.Run(RepoShapes.LongFileIssue);
        var p = r.Requests[1].Prompt;
        Assert.Contains("too long to read at once. Its outline", p);
        Assert.Matches(@"\d+\| def parse_duration\(text\):", p);
        Assert.Contains("read a NARROW range", p);
        Assert.DoesNotContain("1| \"\"\"Text and time helpers", p);
    }

    [Fact]
    public async Task A_long_file_with_an_explicit_start_is_read()
    {
        using var sb = RepoShapes.LongFile();
        using var r = new LoopRig(sb).Say(J("read_file", new { path = "timetools/text.py", start = 1 }), J("give_up", new { reason = "x" }));
        await r.Run(RepoShapes.LongFileIssue);
        Assert.Contains("1| \"\"\"Text and time helpers", r.Requests[1].Prompt);
    }

    [Fact]
    public void The_outline_lists_definitions_of_several_languages()
    {
        using var sb = RepoSandbox.Empty("outline");
        var body = string.Join("\n", Enumerable.Range(0, 300).Select(i => "x = " + i));
        sb.Write("m.py", "class A:\n    def f(self):\n        pass\n" + body + "\nasync def g():\n    pass\n");
        sb.Write("m.js", "export function h(a) {\n}\n" + body + "\nfunction k() {}\n");
        sb.Write("m.cs", "public class C {\n  public int Run(int a) { return a; }\n" + body + "\n}\n");
        sb.Write("m.go", "func Do(x int) int {\n return x\n}\n" + body);
        var t = new RepoFileTools(RepoScope.TryCreate(sb.Repo, out _)!);
        Assert.Contains("1| class A:", t.Outline("m.py").Text);
        Assert.Contains("2|     def f(self):", t.Outline("m.py").Text);
        Assert.Contains("async def g():", t.Outline("m.py").Text);
        Assert.Contains("export function h(a)", t.Outline("m.js").Text);
        Assert.Contains("function k()", t.Outline("m.js").Text);
        Assert.Contains("public int Run(int a)", t.Outline("m.cs").Text);
        Assert.Contains("func Do(x int)", t.Outline("m.go").Text);
        Assert.Equal(305, t.LineCount("m.py"));
        Assert.Null(t.LineCount("../x.py"));
    }

    [Fact]
    public async Task The_code_in_focus_stays_in_the_prompt_after_it_scrolls_out()
    {
        using var r = new LoopRig().Say(
            J("read_file", new { path = "stats_utils/core.py", start = 10, end = 17 }),
            J("list_dir", new { path = "." }),
            J("list_dir", new { path = "tests" }),
            J("give_up", new { reason = "x" }));
        await r.Run();
        var p = r.Requests[3].Prompt;   // the read (step 1) is no longer among the last 2 results
        Assert.Contains("Code in focus (stats_utils/core.py lines 10-17, read at step 1", p);
        Assert.Contains("16|     return s[n // 2]", p);
    }

    [Fact]
    public async Task The_focus_is_not_repeated_when_it_is_the_latest_result()
    {
        using var r = new LoopRig().Say(J("read_file", new { path = "stats_utils/core.py", start = 10, end = 17 }), J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.DoesNotContain("Code in focus", r.Requests[1].Prompt);
    }

    [Fact]
    public async Task After_an_edit_the_focus_is_the_changed_region()
    {
        using var r = new LoopRig().Say(
            J("read_file", new { path = "stats_utils/core.py", start = 1, end = 23 }),
            J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }),
            J("list_dir", new { path = "." }),
            J("list_dir", new { path = "tests" }),
            J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.Contains("(s[n // 2 - 1] + s[n // 2]) / 2", r.Requests[4].Prompt);
        Assert.Contains("Code in focus (stats_utils/core.py lines 13-", r.Requests[4].Prompt);
    }
}

public sealed class RepoFixProgressRuleTests
{
    private static string J(string tool, object args) => LoopRig.Json(tool, args);

    [Fact]
    public async Task Every_eighth_look_without_an_edit_brings_a_hypothesis_nudge_but_nothing_is_blocked()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false });
        for (var i = 0; i < 9; i++) r.Say(J("search_text", new { pattern = "needle" + i }));
        r.Say(J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.DoesNotContain("You have looked", r.Requests[7].Prompt);
        Assert.Contains("You have looked 8 times without changing anything", r.Requests[8].Prompt);
        Assert.All(r.Requests, q => Assert.DoesNotContain("refused: exploring is closed", q.Prompt));
    }

    [Fact]
    public async Task Exploring_is_never_closed_however_long_she_looks()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, Patience = 1000 });
        r.Say(J("read_file", new { path = "stats_utils/core.py", start = 1, end = 23 }));
        for (var i = 0; i < 40; i++) r.Say(J("search_text", new { pattern = "def " + i % 7 + "_" + i }));
        r.Say(J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }), J("finish", new { summary = "done" }));
        var rep = await r.Run();
        Assert.True(rep.AnyChange);
        Assert.Equal(RepoFixEnd.Finished, rep.End);
        Assert.Equal(43, rep.Steps);   // well past the old 25-step cap
    }

    [Fact]
    public async Task No_new_information_for_the_patience_ends_the_run_as_no_progress()
    {
        using var r = new LoopRig(options: new RepoFixOptions { Patience = 15, AutoScout = false });
        r.Default = _ => J("list_dir", new { path = ".", n = Guid.NewGuid().ToString() });   // the same listing every time
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(16, rep.Steps);   // the first listing is new, then 15 without progress
        Assert.Contains("for 15 steps in a row I found nothing new", rep.Spoken);
        Assert.Contains("did not change any file", rep.Spoken);
    }

    [Fact]
    public async Task New_information_resets_the_patience()
    {
        using var sb = RepoShapes.LongFile();
        using var r = new LoopRig(sb, new RepoFixOptions { Patience = 5, AutoScout = false });
        var n = 0;
        // every 4th step reads a region never seen, so 3 dull steps never reach the patience of 5: the loop is never stopped (the scripted brain ends it)
        r.Default = _ => ++n == 60 ? J("give_up", new { reason = "enough" }) : (n % 4 == 0) ? J("read_file", new { path = "timetools/text.py", start = n * 10, end = n * 10 + 4 }) : J("list_dir", new { path = ".", n });
        var rep = await r.Run(RepoSandbox.StatsIssue);
        Assert.Equal(RepoFixEnd.GaveUp, rep.End);
        Assert.Equal(60, rep.Steps);
    }

    [Fact]
    public async Task Repeated_identical_calls_and_already_read_ranges_are_no_progress()
    {
        using var r = new LoopRig(options: new RepoFixOptions { Patience = 4, AutoScout = false });
        r.Default = _ => J("read_file", new { path = "README.md" });
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(5, rep.Steps);
        Assert.True(r.Loop.Ledger.WastedReads >= 3);
    }

    [Fact]
    public async Task A_successful_edit_is_progress()
    {
        using var r = new LoopRig(options: new RepoFixOptions { Patience = 2, AutoScout = false });
        r.Say(J("list_dir", new { path = "." }), J("list_dir", new { path = ".", n = 1 }),
              J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }),
              J("list_dir", new { path = ".", n = 2 }), J("finish", new { summary = "x" }));
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.Finished, rep.End);
    }

    [Fact]
    public async Task A_failed_edit_and_a_recall_are_not_progress()
    {
        using var r = new LoopRig(options: new RepoFixOptions { Patience = 3, AutoScout = false });
        r.Say(J("edit_file", new { path = "stats_utils/core.py", old = "nope 1", @new = "x" }),
              J("edit_file", new { path = "stats_utils/core.py", old = "nope 2", @new = "x" }),
              J("recall_step", new { step = 1 }));
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(3, rep.Steps);
    }

    [Fact]
    public async Task Half_the_patience_without_progress_brings_a_change_your_approach_nudge()
    {
        using var r = new LoopRig(options: new RepoFixOptions { Patience = 10, AutoScout = false });
        r.Default = _ => J("list_dir", new { path = ".", n = Guid.NewGuid().ToString() });
        await r.Run();
        Assert.DoesNotContain("no progress for", r.Requests[4].Prompt);
        Assert.Contains("You have made no progress for 5 steps", r.Requests[6].Prompt);
    }

    [Fact]
    public async Task An_untested_change_gets_a_test_reminder_after_some_steps()
    {
        using var r = new LoopRig(options: new RepoFixOptions { TestNudgeAfter = 3, AutoScout = false });
        r.Say(J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }));
        for (var i = 0; i < 4; i++) r.Say(J("search_text", new { pattern = "z" + i }));
        r.Say(J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.DoesNotContain("not tested yet", r.Requests[2].Prompt);
        Assert.Contains("Your change is not tested yet", r.Requests[3].Prompt);
    }

    [Fact]
    public async Task A_tested_change_gets_no_test_reminder()
    {
        using var r = new LoopRig(options: new RepoFixOptions { TestNudgeAfter = 2, AutoScout = false });
        r.Say(J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }),
              J("run_tests", new { command = "python -m pytest tests/test_core.py" }));
        for (var i = 0; i < 4; i++) r.Say(J("search_text", new { pattern = "q" + i }));
        r.Say(J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.All(r.Requests, q => Assert.DoesNotContain("not tested yet", q.Prompt));
    }

    [Fact]
    public async Task The_edit_observation_says_what_to_do_next()
    {
        using var r = new LoopRig().Say(J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }), J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.Contains("Next: if the folder has tests for this code, run them once", r.Requests[1].Prompt);
    }

    [Fact]
    public async Task The_prompt_says_there_is_no_step_limit()
    {
        using var r = new LoopRig().Say(J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.Contains("Step 1 (no step limit", r.Requests[0].Prompt);
        Assert.DoesNotContain("min left", r.Requests[0].Prompt);
        Assert.DoesNotContain("of 25", r.Requests[0].Prompt);
    }

    [Fact]
    public void No_directive_at_the_start()
    {
        using var r = new LoopRig();
        Assert.Null(r.Loop.Directive(1));
    }
}

public sealed class RepoFixScoutAndSymbolTests
{
    [Theory]
    [InlineData("`normalize_email()` keeps upper-case", "normalize_email")]
    [InlineData("Inventory.remove(\"apple\", 2) leaves 5", "Inventory.remove")]
    [InlineData("parse_duration(\"2m\") returns 2", "parse_duration")]
    [InlineData("the ColumnTransformer drops columns", "ColumnTransformer")]
    [InlineData("see sklearn/compose/_column_transformer.py line 40", "sklearn/compose/_column_transformer.py")]
    [InlineData("the value of DEFAULT_TIMEOUT is wrong", "DEFAULT_TIMEOUT")]
    public void Names_are_taken_from_the_task(string task, string expected) => Assert.Contains(expected, RepoFixSymbols.FromTask(task));

    [Theory]
    [InlineData("print(len(x)) raises a TypeError")]
    [InlineData("it is broken, please help")]
    [InlineData("")]
    public void Common_words_and_builtins_are_not_names(string task)
    {
        var names = RepoFixSymbols.FromTask(task);
        Assert.DoesNotContain("print", names);
        Assert.DoesNotContain("len", names);
        Assert.DoesNotContain("TypeError", names);
    }

    [Fact]
    public void Names_are_bounded_and_distinct()
    {
        var task = string.Join(" ", Enumerable.Range(0, 40).Select(i => $"func_{i}() fails"));
        var n = RepoFixSymbols.FromTask(task);
        Assert.Equal(8, n.Count);
        Assert.Equal(n.Count, n.Distinct().Count());
    }

    [Theory]
    [InlineData("a.b.Foo", "Foo")]
    [InlineData("Inventory.remove", "remove")]
    [InlineData("parse", "parse")]
    [InlineData("pkg/mod.py", "mod.py")]
    public void Search_terms(string symbol, string term) => Assert.Equal(term, RepoFixSymbols.SearchTerm(symbol));

    [Fact]
    public async Task The_named_function_is_found_before_step_one_without_using_a_step()
    {
        using var sb = RepoShapes.SymbolNamed();
        using var r = new LoopRig(sb).Say(LoopRig.Json("give_up", new { reason = "x" }));
        var rep = await r.Run(RepoShapes.SymbolIssue);
        var p = r.Requests[0].Prompt;
        Assert.Contains("automatic search for the names in the task (no step used)", p);
        Assert.Contains("app/utils/text/emails.py:1: def normalize_email(address):", p);
        Assert.Contains("Names in the task (search these first): normalize_email", p);
        Assert.Contains("Step 1 (no step limit", p);
        Assert.Equal(1, rep.Steps);
    }

    [Fact]
    public async Task A_class_method_name_is_found_by_its_last_segment()
    {
        using var sb = RepoShapes.ClassMethod();
        using var r = new LoopRig(sb).Say(LoopRig.Json("give_up", new { reason = "x" }));
        await r.Run(RepoShapes.ClassMethodIssue);
        Assert.Contains("store/inventory.py:8: def remove(self, name, count=1):", r.Requests[0].Prompt);
    }

    [Fact]
    public async Task When_no_definition_matches_the_scout_falls_back_to_plain_text()
    {
        using var sb = RepoShapes.MultiFile();
        using var r = new LoopRig(sb).Say(LoopRig.Json("give_up", new { reason = "x" }));
        await r.Run(RepoShapes.MultiFileIssue);
        Assert.Contains("netlib/settings.py:2: DEFAULT_TIMEOUT = 30000", r.Requests[0].Prompt);
    }

    [Fact]
    public async Task Auto_scout_can_be_switched_off_and_is_skipped_without_names()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false }).Say(LoopRig.Json("give_up", new { reason = "x" }));
        await r.Run();
        Assert.DoesNotContain("automatic search", r.Requests[0].Prompt);
        using var r2 = new LoopRig().Say(LoopRig.Json("give_up", new { reason = "x" }));
        await r2.Run("it is broken, please help");
        Assert.DoesNotContain("automatic search", r2.Requests[0].Prompt);
    }

    [Fact]
    public async Task The_scout_respects_a_revoked_grant()
    {
        using var r = new LoopRig();
        r.Grant.Revoke();
        await r.Run(RepoShapes.SymbolIssue);
        Assert.Empty(r.Requests);
        Assert.DoesNotContain("repo_fix.search_text|Level1Read|done", r.Audit.All);
    }
}

public sealed class RepoFixSyntaxCheckTests
{
    private static string J(string tool, object args) => LoopRig.Json(tool, args);

    [Fact]
    public async Task A_python_edit_is_followed_by_vaani_s_own_syntax_check()
    {
        using var r = new LoopRig().Say(J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }), J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.Equal(1, r.Proc.SyntaxCalls);
        Assert.Empty(r.Proc.TestCalls);
        Assert.Contains("Syntax check (python parses the file): ok.", r.Requests[1].Prompt);
        Assert.Contains("repo_fix.syntax_check|Level3Execute|passed", r.Audit.All);
        var args = r.Proc.Calls.Single().Args;
        Assert.Contains("-I", args);
        Assert.Contains("-B", args);
        Assert.EndsWith("core.py", args[^1]);
    }

    [Fact]
    public async Task A_failed_syntax_check_is_shown_to_the_model_and_in_the_answer()
    {
        using var r = new LoopRig();
        r.Proc.SyntaxAnswer = _ => new RepoProcessResult(true, 1, false, false, "  File \"core.py\", line 17\nSyntaxError: invalid syntax", 0, 3, null);
        r.Say(J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = "    return s[n // 2" }), J("finish", new { summary = "done" }));
        var rep = await r.Run();
        Assert.Contains("Syntax check FAILED", r.Requests[1].Prompt);
        Assert.Contains("SyntaxError", r.Requests[1].Prompt);
        Assert.Contains("syntax check FAILED for stats_utils/core.py", rep.Spoken);
    }

    [Fact]
    public async Task An_ok_syntax_check_is_reported_as_exactly_that_not_as_a_test()
    {
        using var r = new LoopRig().Say(J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }), J("finish", new { summary = "done" }));
        var rep = await r.Run();
        Assert.Contains("did not run any tests", rep.Spoken);
        Assert.Contains("syntax check of the 1 changed Python file(s) passed", rep.Spoken);
        Assert.Contains("not a test of the behaviour", rep.Spoken);
        Assert.Contains("syntax checks: stats_utils/core.py ok", rep.Markdown);
    }

    [Fact]
    public async Task Non_python_files_and_a_grant_without_tests_get_no_check()
    {
        using var r = new LoopRig().Say(J("edit_file", new { path = "README.md", old = "Small statistics helpers.", @new = "Small statistics helpers (median fixed)." }), J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.Equal(0, r.Proc.SyntaxCalls);
        using var r2 = new LoopRig(allowTests: false).Say(J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }), J("give_up", new { reason = "x" }));
        await r2.Run();
        Assert.Equal(0, r2.Proc.SyntaxCalls);
    }

    [Theory]
    [InlineData("def f():\n    return 1\n", true)]
    [InlineData("def f(:\n    return 1\n", false)]
    [InlineData("x = (1,\n", false)]
    public async Task The_real_python_syntax_check_parses_without_running_the_code(string code, bool ok)
    {
        if (RepoToolLocator.Find("python", null, null, out _) is null) return;   // no python here: nothing to prove
        using var sb = RepoSandbox.Empty("syntax");
        sb.Write("mod.py", code + "\nopen('ran.txt', 'w').write('the code ran')\n");
        var scope = RepoScope.TryCreate(sb.Repo, out _)!;
        var run = new RepoRunTools(scope, new SystemRepoProcessRunner(), Path.Combine(sb.Work, "s"));
        var c = await run.PythonSyntaxCheckAsync("mod.py", CancellationToken.None);
        Assert.NotNull(c);
        Assert.Equal(ok, c!.Ok);
        Assert.False(File.Exists(Path.Combine(sb.Repo, "ran.txt")));   // parsed, never executed
        Assert.False(Directory.Exists(Path.Combine(sb.Repo, "__pycache__")));
    }

    [Fact]
    public async Task A_non_python_path_or_a_path_outside_gets_no_check()
    {
        using var sb = RepoSandbox.Stats();
        var scope = RepoScope.TryCreate(sb.Repo, out _)!;
        var run = new RepoRunTools(scope, new FakeProcesses(), Path.Combine(sb.Work, "s"), (_, _) => "python.exe");
        Assert.Null(await run.PythonSyntaxCheckAsync("README.md", default));
        Assert.Null(await run.PythonSyntaxCheckAsync("../x.py", default));
    }
}

public sealed class RepoFixShapeEndToEndTests
{
    private static string J(string tool, object args) => LoopRig.Json(tool, args);

    [Fact]
    public async Task Long_file_outline_then_narrow_read_then_edit()
    {
        using var sb = RepoShapes.LongFile();
        using var r = new LoopRig(sb);
        r.Say(J("read_file", new { path = "timetools/text.py", outline = true }));
        r.Do(q =>
        {
            var m = System.Text.RegularExpressions.Regex.Match(q.Prompt, @"(\d+)\| def parse_duration");
            var at = int.Parse(m.Groups[1].Value);
            return J("read_file", new { path = "timetools/text.py", start = at, end = at + 14 });
        });
        r.Say(J("edit_file", new { path = "timetools/text.py", old = "        elif unit == \"m\":\n            total += n\n", @new = "        elif unit == \"m\":\n            total += n * 60\n" }),
              J("run_tests", new { command = "python -m pytest tests/test_text.py -q" }),
              J("finish", new { summary = "minutes are multiplied by 60" }));
        var rep = await r.Run(RepoShapes.LongFileIssue);
        Assert.Equal(RepoFixEnd.Finished, rep.End);
        Assert.Contains("total += n * 60", sb.Read("timetools/text.py"));
        Assert.Equal(0, r.Loop.Ledger.WastedReads);
        Assert.True(r.Loop.MaxPromptTokens < 7000);
    }

    [Fact]
    public async Task A_multi_file_fix_changes_both_files_and_lists_both()
    {
        using var sb = RepoShapes.MultiFile();
        using var r = new LoopRig(sb).Say(
            J("edit_file", new { path = "netlib/settings.py", old = "# timeouts in milliseconds\nDEFAULT_TIMEOUT = 30000", @new = "# timeouts in seconds\nDEFAULT_TIMEOUT = 30" }),
            J("edit_file", new { path = "netlib/client.py", old = "        return wait(job, self.timeout)", @new = "        return wait(job, self.timeout)  # seconds" }),
            J("finish", new { summary = "timeout is in seconds" }));
        var rep = await r.Run(RepoShapes.MultiFileIssue);
        Assert.Equal(2, rep.ChangedFiles.Count);
        Assert.Contains("netlib/settings.py", rep.Spoken);
        Assert.Contains("netlib/client.py", rep.Spoken);
        Assert.Equal(2, r.Proc.SyntaxCalls);
    }

    [Fact]
    public async Task A_class_method_fix()
    {
        using var sb = RepoShapes.ClassMethod();
        using var r = new LoopRig(sb).Say(
            J("read_file", new { path = "store/inventory.py", start = 8, end = 13 }),
            J("edit_file", new { path = "store/inventory.py", old = "        self._stock[name] = have\n", @new = "        self._stock[name] = have - count\n" }),
            J("finish", new { summary = "remove decrements the stock" }));
        var rep = await r.Run(RepoShapes.ClassMethodIssue);
        Assert.True(rep.AnyChange);
        Assert.Contains("have - count", sb.Read("store/inventory.py"));
    }

    [Fact]
    public async Task Every_shape_gives_an_honest_nothing_changed_answer_when_she_gives_up()
    {
        foreach (var make in new Func<RepoSandbox>[] { RepoShapes.LongFile, RepoShapes.MultiFile, RepoShapes.ClassMethod, RepoShapes.OffByOne, RepoShapes.SymbolNamed })
        {
            using var sb = make();
            var before = sb.Snapshot();
            using var r = new LoopRig(sb).Say(J("give_up", new { reason = "not sure" }));
            var rep = await r.Run("something is wrong");
            Assert.False(rep.AnyChange);
            Assert.Contains("did not change any file", rep.Spoken);
            Assert.Equal(before, sb.Snapshot());
        }
    }
}

public sealed class RepoFixRescueTests
{
    private static readonly string Folder = Path.GetTempPath().TrimEnd('\\');

    private static ConversationPlanPacket Packet(TurnKind kind, ActionRequest? act = null, WorkBrief? work = null) =>
        new(kind, LanguageCode.English, kind == TurnKind.Reply ? "ok" : "on it", act, work, null, 0.9, false, "", PrivacyClass.Private, false, "model") { Why = "the person asked" };

    private static (ConversationEngine Engine, RepoFixSentences Sentences) Engine(Func<PlannerResult> plan, bool rescue = true)
    {
        var sentences = new RepoFixSentences();
        var engine = new ConversationEngine(new ScriptedPlanner((_, _, _) => Task.FromResult(plan())), new ListTriggerLog())
        {
            TurnHints = text => RepoFixWiring.Hint(text, sentences),
            RejectedActRescue = rescue ? RepoFixWiring.Rescue(sentences) : null,
        };
        return (engine, sentences);
    }

    private static string Sentence => $"Please fix this bug in my code. The repository is in the folder {Folder} - change the code files so the issue is fixed.";

    [Fact]
    public async Task An_unknown_action_with_the_note_becomes_repo_fix_for_that_folder()
    {
        var (e, _) = Engine(() => new PlannerResult(Packet(TurnKind.Act, new ActionRequest("fix_code_in_repo", Folder, new Dictionary<string, string>())), null));
        var r = await e.TurnAsync(Sentence, Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal("repo_fix", r.Action!.Action);
        Assert.Equal(Folder, r.Action.Target);
        Assert.True(r.MustConfirm);
        Assert.Equal(TurnOutcomeBy.Rules, r.By);
        Assert.NotNull(r.Trigger);
        Assert.Contains("asks you first", r.Why);
        Assert.Null(r.Error);
    }

    [Fact]
    public async Task A_validator_rejection_with_the_note_also_becomes_repo_fix()
    {
        var (e, _) = Engine(() => new PlannerResult(null, PlannerErrors.Invalid) { Rejection = VAANI.Brain.Actions.ActionCheckCode.UnknownAction });
        var r = await e.TurnAsync(Sentence, Kit.Ctx());
        Assert.Equal("repo_fix", r.Action?.Action);
    }

    [Fact]
    public async Task Code_work_for_a_named_folder_becomes_repo_fix()
    {
        var (e, _) = Engine(() => new PlannerResult(Packet(TurnKind.Work, work: new WorkBrief("fix the bug", WorkCategory.Code, TaskSize.Medium, 800)), null));
        var r = await e.TurnAsync(Sentence, Kit.Ctx());
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal("repo_fix", r.Action!.Action);
    }

    [Fact]
    public async Task Research_work_is_not_rescued()
    {
        var (e, _) = Engine(() => new PlannerResult(Packet(TurnKind.Work, work: new WorkBrief("read about it", WorkCategory.Research, TaskSize.Medium, 800)), null));
        var r = await e.TurnAsync(Sentence, Kit.Ctx());
        Assert.Equal(TurnKind.Work, r.Kind);
    }

    [Fact]
    public async Task A_planner_that_picked_repo_fix_itself_is_unchanged()
    {
        var (e, _) = Engine(() => new PlannerResult(Packet(TurnKind.Act, new ActionRequest("repo_fix", Folder, new Dictionary<string, string>())), null));
        var r = await e.TurnAsync(Sentence, Kit.Ctx());
        Assert.Equal("repo_fix", r.Action!.Action);
        Assert.Equal(TurnOutcomeBy.Model, r.By);
    }

    [Fact]
    public async Task Another_valid_act_or_a_reply_is_never_replaced()
    {
        var (e, _) = Engine(() => new PlannerResult(Packet(TurnKind.Act, new ActionRequest("open_folder", Folder, new Dictionary<string, string>())), null));
        Assert.Equal("open_folder", (await e.TurnAsync(Sentence, Kit.Ctx())).Action!.Action);
        var (e2, _) = Engine(() => new PlannerResult(Packet(TurnKind.Reply), null));
        Assert.Equal(TurnKind.Reply, (await e2.TurnAsync(Sentence, Kit.Ctx())).Kind);
    }

    [Theory]
    [InlineData("fix my bike please")]
    [InlineData("open the folder {0}")]
    [InlineData("fix the bug in Q:\\no\\such\\folder")]
    public async Task Without_the_note_for_one_existing_folder_an_unknown_action_stays_an_honest_question(string pattern)
    {
        var (e, _) = Engine(() => new PlannerResult(Packet(TurnKind.Act, new ActionRequest("fix_code_in_repo", Folder, new Dictionary<string, string>())), null));
        var r = await e.TurnAsync(string.Format(pattern, Folder), Kit.Ctx());
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.Equal(ConversationErrors.ActionRejected, r.Error);
    }

    [Fact]
    public async Task Two_existing_folders_are_ambiguous_and_not_rescued()
    {
        using var a = RepoSandbox.Empty("two-a");
        using var b = RepoSandbox.Empty("two-b");
        var (e, _) = Engine(() => new PlannerResult(Packet(TurnKind.Act, new ActionRequest("fix_code", Folder, new Dictionary<string, string>())), null));
        var r = await e.TurnAsync($"fix the bug: copy the change from {a.Repo} to {b.Repo}", Kit.Ctx());
        Assert.Equal(TurnKind.Reply, r.Kind);
    }

    [Fact]
    public async Task Without_the_rescue_hook_nothing_changes()
    {
        var (e, _) = Engine(() => new PlannerResult(Packet(TurnKind.Act, new ActionRequest("fix_code_in_repo", Folder, new Dictionary<string, string>())), null), rescue: false);
        var r = await e.TurnAsync(Sentence, Kit.Ctx());
        Assert.Equal(ConversationErrors.ActionRejected, r.Error);
    }

    [Fact]
    public async Task A_throwing_rescue_never_breaks_the_turn()
    {
        var engine = new ConversationEngine(new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(Packet(TurnKind.Act, new ActionRequest("nope_action", Folder, new Dictionary<string, string>())), null))), new ListTriggerLog())
        { RejectedActRescue = _ => throw new InvalidOperationException() };
        var r = await engine.TurnAsync(Sentence, Kit.Ctx());
        Assert.Equal(ConversationErrors.ActionRejected, r.Error);
    }

    [Fact]
    public async Task The_rescued_act_is_recorded_in_the_trigger_log()
    {
        var log = new ListTriggerLog();
        var sentences = new RepoFixSentences();
        var engine = new ConversationEngine(new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(Packet(TurnKind.Act, new ActionRequest("fix_code", Folder, new Dictionary<string, string>())), null))), log)
        { TurnHints = t => RepoFixWiring.Hint(t, sentences), RejectedActRescue = RepoFixWiring.Rescue(sentences) };
        await engine.TurnAsync(Sentence, Kit.Ctx());
        Assert.Single(log.Entries);
    }

    [Fact]
    public void Only_the_exact_recent_sentence_with_one_existing_folder_is_rescued()
    {
        var time = new ManualTime();
        var s = new RepoFixSentences(time);
        s.Offer("fix it in X", new[] { Folder });
        Assert.Equal(Folder, s.OnlyFolderFor("fix it in X"));
        Assert.Null(s.OnlyFolderFor("another sentence"));
        Assert.Null(s.OnlyFolderFor(""));
        s.Offer("fix it in Y", new[] { @"Q:\no\such" });
        Assert.Null(s.OnlyFolderFor("fix it in Y"));
        s.Offer("fix it in X", new[] { Folder });
        time.Now += TimeSpan.FromMinutes(20);
        Assert.Null(s.OnlyFolderFor("fix it in X"));
        Assert.Null(RepoFixWiring.Rescue(s)("fix it in X"));
    }
}
