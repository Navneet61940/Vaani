// RF3 2026-12-14 (owner: "free hands: no time limit and no step count limit"): progress-based stopping only, machine-protection pauses, the runaway
// backstop said honestly, the notebook outside the 8,192-token window, compaction (model first, deterministic fallback), raw results on disk with
// recall_step, and 100+ step runs with a scripted brain that stay inside the window.
using System.Text.Json;
using VAANI.Agents.RepoFix;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Wiring;
using VAANI.Wiring.RepoFix;
using Xunit;

namespace VAANI.Tests.RepoFix;

public sealed class RepoFixFreeHandsTests
{
    private static string J(string tool, object args) => LoopRig.Json(tool, args);

    private static void AssertInsideWindow(LoopRig r)
    {
        var o = new RepoFixOptions();
        foreach (var q in r.Requests)
        {
            var total = RepoFixPrompt.EstimateTokens(q.System) + RepoFixPrompt.EstimateTokens(q.Prompt) + q.MaxTokens;
            Assert.True(total <= o.ContextTokens - 300, $"a request used ~{total} tokens");
        }
    }

    [Fact]
    public void The_defaults_have_no_thinking_limits_only_guards()
    {
        var o = new RepoFixOptions();
        Assert.Equal(40, o.Patience);
        Assert.Equal(TimeSpan.FromSeconds(60), o.PauseRecheck);
        Assert.Equal(8, o.MinCommitFreeGb);
        Assert.Equal(3, o.BrainRetryDelays.Count);
    }

    [Fact]
    public async Task A_150_step_run_stays_inside_the_window_and_then_fixes_the_bug()
    {
        using var sb = RepoShapes.LongFile();
        using var r = new LoopRig(sb, new RepoFixOptions { AutoScout = false });
        var n = 0;
        r.Default = q =>
        {
            n++;
            if (n == 148) return J("read_file", new { path = "timetools/text.py", start = 560, end = 600, note = "found parse_duration" });
            if (n == 149) return J("edit_file", new { path = "timetools/text.py", old = "        elif unit == \"m\":\n            total += n\n", @new = "        elif unit == \"m\":\n            total += n * 60\n" });
            if (n == 150) return J("finish", new { summary = "minutes times 60" });
            // a long, honest exploration: a new region or a new search every step, each with a note
            return n % 2 == 0
                ? LoopRig.Json("read_file", new { path = "timetools/text.py", start = 1 + (n * 5 % 700), end = 5 + (n * 5 % 700) }, "looked at region " + n)
                : LoopRig.Json("search_text", new { pattern = "helper_" + (n % 110).ToString("00") }, "searched helper " + n);
        };
        var rep = await r.Run(RepoShapes.LongFileIssue);
        Assert.Equal(RepoFixEnd.Finished, rep.End);
        Assert.Equal(150, rep.Steps);
        Assert.Contains("total += n * 60", sb.Read("timetools/text.py"));
        AssertInsideWindow(r);
        Assert.True(r.Loop.Compactions > 5, r.Loop.Compactions.ToString());
        Assert.NotEmpty(r.CompactionRequests);
    }

    [Fact]
    public async Task A_300_step_run_keeps_the_notebook_bounded_and_the_early_edit_listed()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, Patience = 1000 });
        var n = 0;
        r.Default = _ =>
        {
            n++;
            if (n == 3) return J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew });
            if (n == 300) return J("finish", new { summary = "done" });
            return LoopRig.Json("search_text", new { pattern = "token_" + n }, "note number " + n + " " + new string('x', 150));
        };
        var rep = await r.Run();
        Assert.Equal(300, rep.Steps);
        AssertInsideWindow(r);
        var last = r.Requests[^1].Prompt;
        Assert.Contains("step 3 stats_utils/core.py changed at line 16 (ok, read back)", last);   // compaction never loses the facts
        Assert.Contains("earlier steps (summary):", last);
        Assert.Contains("note number 299", last);   // the newest notes stay verbatim
    }

    [Fact]
    public async Task Compaction_moves_the_oldest_notes_into_a_summary()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, CompactNotesAbove = 10 });
        for (var i = 0; i < 12; i++) r.Say(LoopRig.Json("search_text", new { pattern = "p" + i }, "note " + i));
        r.Say(J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.True(r.Loop.Ledger.Summaries.Count >= 1);
        Assert.True(r.Loop.Ledger.ActiveNoteStart >= 7);
        Assert.Contains("Summary: read core.py", r.Requests[^1].Prompt);
        Assert.Equal(12, r.Loop.Ledger.Notes.Count);   // the report keeps every note
        Assert.Contains("[1] note 0", r.CompactionRequests[0].Prompt);
        Assert.Contains("<<<DATA-", r.CompactionRequests[0].Prompt);
    }

    [Fact]
    public async Task A_failing_compaction_call_falls_back_to_a_deterministic_summary_and_the_run_goes_on()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, CompactNotesAbove = 6 });
        r.CompactionAnswer = _ => throw new VAANI.Wiring.Models.ModelUnavailableException(VAANI.Brain.Gateway.GatewayErrorCode.Timeout, "t");
        for (var i = 0; i < 10; i++) r.Say(LoopRig.Json("search_text", new { pattern = "p" + i }, "fact " + i + " about median"));
        r.Say(J("give_up", new { reason = "x" }));
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.GaveUp, rep.End);
        Assert.True(r.Loop.CompactionFallbacks >= 1);
        Assert.Contains("[1] fact 0 about median", string.Join(" ", r.Loop.Ledger.Summaries));
    }

    [Theory]
    [InlineData("{\"tool\":\"x\"}")]
    [InlineData("ok")]
    [InlineData("")]
    public async Task An_unusable_compaction_answer_falls_back(string answer)
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, CompactNotesAbove = 6 });
        r.CompactionAnswer = _ => answer;
        for (var i = 0; i < 9; i++) r.Say(LoopRig.Json("search_text", new { pattern = "p" + i }, "fact " + i));
        r.Say(J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.True(r.Loop.CompactionFallbacks >= 1);
    }

    [Fact]
    public async Task Summaries_are_merged_when_they_grow()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, CompactNotesAbove = 6, SummaryMaxChars = 200, Patience = 1000 });
        r.CompactionAnswer = q => "Summary block: " + new string('s', 150);
        for (var i = 0; i < 40; i++) r.Say(LoopRig.Json("search_text", new { pattern = "p" + i }, "fact " + i));
        r.Say(J("give_up", new { reason = "x" }));
        await r.Run();
        Assert.True(r.Loop.Ledger.Summaries.Count <= 2);
    }

    [Fact]
    public void The_fallback_summary_is_bounded()
    {
        var s = RepoFixLoop.Fallback(Enumerable.Range(0, 50).Select(i => "[" + i + "] " + new string('n', 200)).ToList());
        Assert.True(s.Length <= 700);
        Assert.StartsWith("[0] ", s);
    }

    [Fact]
    public async Task Every_raw_result_is_kept_on_disk_and_recall_step_brings_it_back_without_progress()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false });
        r.Say(J("read_file", new { path = "stats_utils/core.py", start = 1, end = 23 }), J("recall_step", new { step = 1 }), J("give_up", new { reason = "x" }));
        await r.Run();
        var steps = Path.Combine(r.Sb.Work, "steps");
        Assert.True(File.Exists(Path.Combine(steps, "step-0001.md")));
        Assert.Contains("16|     return s[n // 2]", File.ReadAllText(Path.Combine(steps, "step-0001.md")));
        Assert.Contains("RECALLED (old information, not new)", r.Requests[2].Prompt);
        Assert.Contains("16|     return s[n // 2]", r.Requests[2].Prompt);
        Assert.Equal(1, r.Loop.StepsWithoutProgress);
        Assert.True(File.Exists(Path.Combine(steps, "notebook.md")));
    }

    [Theory]
    [InlineData(99, "no saved result for step 99")]
    [InlineData(-1, "recall_step needs")]
    public void Recall_of_a_missing_or_bad_step_says_so(int step, string expected)
    {
        using var r = new LoopRig();
        Assert.Contains(expected, r.Loop.Recall(step));
        Assert.Contains("recall_step needs", r.Loop.Recall(null));
    }

    [Fact]
    public void Recall_without_a_steps_folder_says_results_are_not_kept()
    {
        using var r = new LoopRig(keepSteps: false);
        Assert.Contains("not kept", r.Loop.Recall(3));
    }

    [Fact]
    public async Task A_cancel_at_step_50_ends_as_cancelled_with_the_facts_so_far()
    {
        using var cts = new CancellationTokenSource();
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, Patience = 1000 });
        var n = 0;
        r.Default = _ =>
        {
            n++;
            if (n == 2) return J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew });
            if (n == 50) cts.Cancel();
            return J("search_text", new { pattern = "s" + n });
        };
        var rep = await r.Run(ct: cts.Token);
        Assert.Equal(RepoFixEnd.Cancelled, rep.End);
        Assert.Contains("stats_utils/core.py", rep.Spoken);   // the change already made is still reported
        Assert.Contains("stopped", rep.Spoken);
    }

    [Fact]
    public async Task The_kill_switch_at_step_60_stops_the_loop()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false, Patience = 1000 });
        var n = 0;
        r.Default = _ => { if (++n == 60) r.Edit.Perm.SetKillSwitch(true); return J("search_text", new { pattern = "k" + n }); };
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.Stopped, rep.End);
        Assert.Equal(60, rep.Steps);
    }

    [Fact]
    public async Task Low_system_commit_pauses_before_the_first_step_and_goes_on_when_memory_is_back()
    {
        using var r = new LoopRig().Say(J("give_up", new { reason = "x" }));
        r.CommitGb = 5.2;
        r.OnPauseWait = n => { if (n == 3) r.CommitGb = 40; };
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.GaveUp, rep.End);
        Assert.Equal(3, r.PauseWaits);
        Assert.Single(r.Requests);   // nothing was asked while memory was low
        Assert.Contains("only 5.2 GB of memory commit is free", rep.Spoken);
        Assert.Contains("paused 1 time(s)", rep.Spoken);
        Assert.Contains("paused 1 time(s); last reason", rep.Markdown);
    }

    [Fact]
    public async Task Low_commit_in_the_middle_pauses_and_the_change_and_steps_go_on_after()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false });
        var n = 0;
        r.OnPauseWait = w => { if (w == 2) r.CommitGb = 100; };
        r.Default = _ =>
        {
            n++;
            if (n == 2) return J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew });
            if (n == 10) r.CommitGb = 3;
            if (n == 12) return J("finish", new { summary = "done" });
            return J("search_text", new { pattern = "c" + n });
        };
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.Finished, rep.End);
        Assert.Equal(12, rep.Steps);
        Assert.Equal(1, rep.Pauses);
        Assert.True(rep.AnyChange);
        Assert.True(File.Exists(Path.Combine(r.Sb.Work, "steps", "notebook.md")));   // saved when it paused
    }

    [Fact]
    public async Task An_unknown_commit_reading_never_pauses()
    {
        using var r = new LoopRig().Say(J("give_up", new { reason = "x" }));
        r.CommitGb = null;
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.GaveUp, rep.End);
        Assert.Equal(0, r.PauseWaits);
    }

    [Fact]
    public async Task A_quota_answer_pauses_with_the_429_reason_and_goes_on_when_the_quota_is_back()
    {
        using var r = new LoopRig();
        var calls = 0;
        r.Default = _ =>
        {
            if (++calls <= 9) throw new VAANI.Wiring.Models.ModelUnavailableException(VAANI.Brain.Gateway.GatewayErrorCode.Http, "Provider 'local-test' answered HTTP 429: daily token quota reached");
            return J("give_up", new { reason = "x" });
        };
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.GaveUp, rep.End);
        Assert.Equal(2, r.PauseWaits);   // 4 tries, wait, 4 tries, wait, 1 try that works
        Assert.Contains("refused more requests (HTTP 429", rep.Spoken);
        Assert.Contains("model call failed", rep.Markdown);
    }

    [Fact]
    public async Task A_stop_during_a_pause_ends_it_at_once()
    {
        using var cts = new CancellationTokenSource();
        using var r = new LoopRig().Say(J("give_up", new { reason = "x" }));
        r.CommitGb = 1;
        r.OnPauseWait = n => { if (n == 5) cts.Cancel(); };
        var rep = await r.Run(ct: cts.Token);
        Assert.Equal(RepoFixEnd.Cancelled, rep.End);
        Assert.Empty(r.Requests);
    }

    [Fact]
    public async Task The_kill_switch_during_a_pause_ends_it()
    {
        using var r = new LoopRig().Say(J("give_up", new { reason = "x" }));
        r.CommitGb = 1;
        r.OnPauseWait = n => { if (n == 2) r.Edit.Perm.SetKillSwitch(true); };
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.Stopped, rep.End);
        Assert.Empty(r.Requests);
    }

    [Fact]
    public async Task A_brain_that_recovers_on_a_retry_does_not_pause()
    {
        using var r = new LoopRig();
        var fails = 0;
        r.Default = _ => { if (fails++ < 2) throw new VAANI.Wiring.Models.ModelUnavailableException(VAANI.Brain.Gateway.GatewayErrorCode.Transport, "down"); return J("give_up", new { reason = "x" }); };
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.GaveUp, rep.End);
        Assert.Equal(0, rep.Pauses);
        Assert.Contains("could not be reached", rep.Markdown);
    }

    [Fact]
    public async Task Patience_40_stops_only_an_exact_loop()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false });
        r.Default = _ => J("list_dir", new { path = ".", n = Guid.NewGuid().ToString() });
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(41, rep.Steps);
        Assert.Contains("for 40 steps in a row I found nothing new", rep.Spoken);
    }

    [Theory]
    [InlineData("HTTP 429 Too Many Requests", "HTTP 429")]
    [InlineData("daily token quota of 2000000 reached", "HTTP 429")]
    [InlineData("rate limit exceeded", "HTTP 429")]
    public void Quota_messages_are_recognised(string message, string expected) =>
        Assert.Contains(expected, RepoFixLoop.Describe(new VAANI.Wiring.Models.ModelUnavailableException(VAANI.Brain.Gateway.GatewayErrorCode.Http, message)));

    [Theory]
    [InlineData(VAANI.Brain.Gateway.GatewayErrorCode.Timeout, "did not answer in time")]
    [InlineData(VAANI.Brain.Gateway.GatewayErrorCode.Transport, "could not be reached")]
    [InlineData(VAANI.Brain.Gateway.GatewayErrorCode.NoProvider, "could not be reached")]
    [InlineData(VAANI.Brain.Gateway.GatewayErrorCode.BadResponse, "failed (BadResponse)")]
    public void Brain_failures_are_described_without_secrets(VAANI.Brain.Gateway.GatewayErrorCode code, string expected) =>
        Assert.Contains(expected, RepoFixLoop.Describe(new VAANI.Wiring.Models.ModelUnavailableException(code, "x")));

    [Fact]
    public void Other_exceptions_are_described_by_type()
    {
        Assert.Contains("did not answer in time", RepoFixLoop.Describe(new TimeoutException()));
        Assert.Contains("InvalidOperationException", RepoFixLoop.Describe(new InvalidOperationException("secret test_key_x")));
        Assert.DoesNotContain("test_key_", RepoFixLoop.Describe(new InvalidOperationException("secret test_key_x")));
    }

    [Theory]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    [InlineData(LanguageCode.English)]
    public async Task Pause_and_no_progress_texts_follow_the_language_in_the_female_voice(LanguageCode lang)
    {
        using var p = new LoopRig().Say(J("give_up", new { reason = "x" }));
        p.CommitGb = 1;
        p.OnPauseWait = n => { if (n == 1) p.CommitGb = 50; };
        var paused = await p.Run(lang: lang);
        Assert.Equal(lang == LanguageCode.Hindi, paused.Spoken.Any(c => c >= 'ऀ' && c <= 'ॿ'));
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(paused.Spoken));
        Assert.All(p.Notices, t => Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(t)));
        Assert.All(p.Notices, t => Assert.Equal(lang == LanguageCode.Hindi, t.Any(c => c >= 'ऀ' && c <= 'ॿ')));
        using var r = new LoopRig(options: new RepoFixOptions { Patience = 2, AutoScout = false });
        r.Default = _ => J("list_dir", new { path = ".", n = Guid.NewGuid().ToString() });
        var rep = await r.Run(lang: lang);
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(lang == LanguageCode.Hindi, rep.Spoken.Any(c => c >= 'ऀ' && c <= 'ॿ'));
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(rep.Spoken));
    }

    [Fact]
    public async Task The_same_test_output_twice_is_not_progress_a_new_one_is()
    {
        using var r = new LoopRig(options: new RepoFixOptions { Patience = 2, AutoScout = false });
        var outputs = new Queue<string>(new[] { "1 failed in 0.1s", "1 failed in 0.1s", "2 passed in 0.1s", "2 passed in 0.1s", "2 passed in 0.1s" });
        r.Proc.Answer = (_, _) => new RepoProcessResult(true, 0, false, false, outputs.Count > 0 ? outputs.Dequeue() : "x", 0, 5, null);
        r.Default = _ => J("run_tests", new { command = "python -m pytest tests/test_core.py" });
        var rep = await r.Run();
        Assert.Equal(RepoFixEnd.NoProgress, rep.End);
        Assert.Equal(5, rep.Steps);   // new, same, new, same, same
    }

    [Fact]
    public void Machine_memory_can_be_read_here()
    {
        var gb = MachineMemory.CommitFreeGb();
        Assert.NotNull(gb);
        Assert.True(gb > 0);
    }
}

public sealed class RepoFixNotebookTests
{
    [Theory]
    [InlineData(400)]
    [InlineData(1200)]
    [InlineData(3000)]
    public void The_notebook_fits_any_size_and_keeps_the_edits_section(int max)
    {
        var l = new RepoFixLedger { Plan = new string('p', 2000) };
        for (var i = 0; i < 50; i++)
        {
            l.Edits.Add(new RepoEditRecord($"pkg/m{i}.py", i % 2 == 0, i, false, null, i, "detail " + new string('d', 100)));
            l.RecordRead($"pkg/m{i}.py", 1, 100, i);
            l.NoteGist($"pkg/m{i}.py", "1| def f_" + i + "():");
            l.Notes.Add("[" + i + "] " + new string('n', 190));
            l.Searches.Add("\"s" + i + "\" -> 3 hits");
            l.OpenQuestions.Add("why " + i);
        }
        l.Summaries.Add(new string('s', 3000));
        var c = l.Compact(max);
        Assert.True(c.Length <= max, c.Length.ToString());
        Assert.Contains("- edits:", c);
    }

    [Fact]
    public void The_notebook_has_every_section()
    {
        var l = new RepoFixLedger { Plan = "median is wrong for even n" };
        l.Edits.Add(new RepoEditRecord("a.py", true, 16, false, "b", 3, "ok"));
        l.RecordRead("a.py", 1, 23, 1);
        l.NoteGist("a.py", "11| def median(values):\n19| class Stats:");
        l.OpenQuestions.Add("are there tests for even counts?");
        l.Summaries.Add("read a.py; found median");
        l.Notes.Add("[4] looked at tests");
        var c = l.Compact(4000);
        Assert.Contains("plan / hypothesis: median is wrong for even n", c);
        Assert.Contains("edits: step 3 a.py changed at line 16 (ok, read back)", c);
        Assert.Contains("files read: a.py lines 1-23 defines median, Stats", c);
        Assert.Contains("open questions: are there tests for even counts?", c);
        Assert.Contains("earlier steps (summary): read a.py; found median", c);
        Assert.Contains("your recent notes: [4] looked at tests", c);
    }

    [Theory]
    [InlineData(new[] { 1, 10, 11, 20 }, "1-20")]
    [InlineData(new[] { 1, 10, 30, 40 }, "1-10, 30-40")]
    [InlineData(new[] { 30, 40, 1, 10, 5, 35 }, "1-40")]
    public void Read_ranges_are_merged(int[] pairs, string expected)
    {
        var l = new RepoFixLedger();
        for (var i = 0; i < pairs.Length; i += 2) l.RecordRead("a.py", pairs[i], pairs[i + 1], 1);
        Assert.Equal(expected, l.RangesOf("a.py"));
        Assert.Equal("", l.RangesOf("b.py"));
    }

    [Fact]
    public void The_gist_collects_definitions_and_is_capped()
    {
        var l = new RepoFixLedger();
        l.NoteGist("a.py", string.Join("\n", Enumerable.Range(0, 60).Select(i => $"{i}| def f{i}(x):")));
        Assert.Equal(40, l.FileGists["a.py"].Count);
        l.NoteGist("a.py", "1| def f0(x):");
        Assert.Equal(40, l.FileGists["a.py"].Count);
    }

    [Theory]
    [InlineData("FAILED tests/test_a.py::test_x - AssertionError\n1 failed", 2)]
    [InlineData("all good\n3 passed", 0)]
    [InlineData("Traceback (most recent call last):\nValueError: bad\nError: x\nE   assert 1 == 2\nFAILED a\nFAILED b", 4)]
    public void Key_lines_of_a_test_output(string output, int count) => Assert.Equal(count, RepoFixTools.KeyLines(output).Count);

    [Fact]
    public async Task The_plan_and_open_questions_from_the_model_reach_the_notebook()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false });
        for (var i = 0; i < 8; i++)
            r.Say(JsonSerializer.Serialize(new { note = "n", plan = "hypothesis " + i, open = "question " + i, tool = "search_text", args = new { pattern = "x" + i } }));
        r.Say(LoopRig.Json("give_up", new { reason = "x" }));
        await r.Run();
        Assert.Equal("hypothesis 7", r.Loop.Ledger.Plan);
        Assert.Equal(6, r.Loop.Ledger.OpenQuestions.Count);
        Assert.Contains("plan / hypothesis: hypothesis 7", r.Requests[^1].Prompt);
    }

    [Fact]
    public async Task Test_key_lines_stay_in_the_notebook_after_the_output_scrolls_out()
    {
        using var r = new LoopRig(options: new RepoFixOptions { AutoScout = false });
        r.Proc.Answer = (_, _) => new RepoProcessResult(true, 1, false, false, "FAILED tests/test_core.py::test_median_even - assert 3 == 2.5\n1 failed in 0.1s", 0, 5, null);
        r.Say(LoopRig.Json("run_tests", new { command = "python -m pytest tests/test_core.py" }),
              LoopRig.Json("list_dir", new { path = "." }), LoopRig.Json("list_dir", new { path = "tests" }), LoopRig.Json("give_up", new { reason = "x" }));
        await r.Run();
        Assert.Contains("key lines of the last run: FAILED tests/test_core.py::test_median_even - assert 3 == 2.5", r.Requests[3].Prompt);
    }
}

public sealed class RepoFixFreeHandsHandlerTests
{
    [Fact]
    public async Task The_card_promises_no_time_limit()
    {
        using var h = new HandlerRig();
        await h.Ask();
        var q = Assert.Single(h.Cards).PlainQuestion;
        Assert.Contains("until it is done, or until you stop it", q);
        Assert.DoesNotContain("minutes", q);
    }

    [Fact]
    public async Task A_run_longer_than_the_old_cap_finishes_through_the_real_executor()
    {
        using var h = new HandlerRig();
        for (var i = 0; i < 30; i++) h.Script(LoopRig.Json("search_text", new { pattern = "long_" + i }));
        h.FixScript();
        await h.Ask();
        await h.Yes();
        await h.Exec.WhenWorkIdleAsync();
        var done = h.Final()!;
        Assert.Equal(WorkItemState.Done, done.State);
        Assert.Contains("(33 steps", done.Result);
        Assert.True(Directory.EnumerateFiles(Path.Combine(h.Sb.Work, "repo-fix"), "step-0032.md", SearchOption.AllDirectories).Any());
        Assert.True(Directory.EnumerateFiles(Path.Combine(h.Sb.Work, "repo-fix"), "notebook.md", SearchOption.AllDirectories).Any());
    }
}
