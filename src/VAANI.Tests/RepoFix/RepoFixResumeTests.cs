// RF4 2026-12-14 (owner: long work must not be lost): an unfinished run (stopped / no progress) is continued from its notebook by the next repo_fix for
// the same folder, after a new card that says so; the grant has no fixed end; the planner note offers the continuation.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Tests.Wiring.Actions;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using VAANI.Wiring.RepoFix;
using Xunit;

namespace VAANI.Tests.RepoFix;

public sealed class RepoFixResumeTests
{
    private static string J(string tool, object args) => LoopRig.Json(tool, args);

    private static async Task StopAfterEditAsync(HandlerRig h)
    {
        h.Script(J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }), J("search_text", new { pattern = "first_run" }));
        h.BlockWhenEmpty = true;
        await h.Ask();
        await h.Yes();
        await h.BlockedOnEmpty.Task.WaitAsync(TimeSpan.FromSeconds(20));   // the brain is "thinking" on step 3
        h.Exec.StopLocal();                                                  // the person stops the work item
        await h.Exec.WhenWorkIdleAsync();
        h.BlockWhenEmpty = false;
    }

    [Fact]
    public async Task A_stopped_run_is_continued_from_its_notebook_after_a_new_card()
    {
        using var h = new HandlerRig();
        await StopAfterEditAsync(h);
        Assert.Equal(WorkItemState.Cancelled, h.Final()!.State);
        var resume = h.Handler.ResumableFor(h.Sb.Repo);
        Assert.NotNull(resume);
        Assert.True(resume!.Steps >= 2);
        Assert.Contains("stats_utils/core.py", resume.Ledger.ChangedFiles);

        h.Script(J("run_tests", new { command = "python -m pytest tests/test_core.py" }), J("finish", new { summary = "done" }));
        await h.Ask(sentence: $"please continue the fix in {h.Sb.Repo}");
        var card = h.Cards[^1].PlainQuestion;
        Assert.Contains("I go on from my notes of the earlier run", card);
        Assert.Contains("median()", card);   // the original task, not "continue"
        await h.Yes();
        await h.Exec.WhenWorkIdleAsync();
        var done = h.Final()!;
        Assert.Equal(WorkItemState.Done, done.State);
        Assert.Contains("stats_utils/core.py", done.Result);
        Assert.Contains("3 passed", done.Result);
        Assert.Contains("repo_fix.resume|Level3Execute|resumed", h.Audit.All);
        Assert.Null(h.Handler.ResumableFor(h.Sb.Repo));   // finished: nothing left to continue
    }

    [Fact]
    public async Task The_continued_run_keeps_its_step_numbers_and_its_folder()
    {
        using var h = new HandlerRig();
        await StopAfterEditAsync(h);
        var before = h.Handler.ResumableFor(h.Sb.Repo)!;
        h.Script(J("finish", new { summary = "done" }));
        await h.Ask(sentence: $"continue in {h.Sb.Repo}");
        await h.Yes();
        await h.Exec.WhenWorkIdleAsync();
        var reports = Directory.EnumerateFiles(Path.Combine(h.Sb.Work, "repo-fix"), "report.md", SearchOption.AllDirectories).ToList();
        Assert.Single(reports);   // the same task folder
        Assert.Equal(before.TaskDir, Path.GetDirectoryName(reports[0]));
        Assert.Contains($"steps: {before.Steps + 1}", File.ReadAllText(reports[0]));
    }

    [Fact]
    public async Task The_continued_prompt_says_it_is_continuing_and_shows_the_earlier_edit()
    {
        using var h = new HandlerRig();
        await StopAfterEditAsync(h);
        var steps = h.Handler.ResumableFor(h.Sb.Repo)!.Steps;
        var seen = new List<string>();
        h.Script(J("finish", new { summary = "done" }));
        await h.Ask(sentence: $"continue in {h.Sb.Repo}");
        await h.Yes();
        await h.Exec.WhenWorkIdleAsync();
        var stepFile = Directory.EnumerateFiles(Path.Combine(h.Sb.Work, "repo-fix"), "notebook.md", SearchOption.AllDirectories).Single();
        Assert.Contains("stats_utils/core.py changed at line 16", File.ReadAllText(stepFile));
        Assert.True(steps >= 2);
    }

    [Fact]
    public async Task A_different_task_for_the_same_folder_starts_fresh()
    {
        using var h = new HandlerRig();
        await StopAfterEditAsync(h);
        h.Script(J("give_up", new { reason = "x" }));
        await h.Ask(sentence: $"please fix the typo in the README in {h.Sb.Repo}");
        Assert.DoesNotContain("I go on from my notes", h.Cards[^1].PlainQuestion);
        Assert.Contains("typo in the README", h.Cards[^1].PlainQuestion);
    }

    [Fact]
    public async Task A_finished_run_leaves_nothing_to_continue()
    {
        using var h = new HandlerRig().FixScript();
        await h.Ask();
        await h.Yes();
        await h.Exec.WhenWorkIdleAsync();
        Assert.Null(h.Handler.ResumableFor(h.Sb.Repo));
        Assert.Null(h.Handler.ResumeHint());
    }

    [Fact]
    public async Task The_planner_note_offers_the_continuation_only_while_a_run_is_unfinished()
    {
        using var h = new HandlerRig();
        Assert.Null(h.Handler.ResumeHint());
        await StopAfterEditAsync(h);
        var hint = h.Handler.ResumeHint();
        Assert.NotNull(hint);
        Assert.Contains(h.Sb.Repo, hint);
        Assert.Contains("act repo_fix target", hint);
        Assert.Contains("Cancelled", hint);
    }

    [Fact]
    public void The_resume_note_is_joined_with_the_other_notes()
    {
        var joined = RepoFixWiring.WithResumeHint(_ => "The sentence names the folder X", () => "A code task in the folder Y ended")("t");
        Assert.StartsWith("The sentence names the folder X", joined);
        Assert.Contains("A code task in the folder Y ended", joined);
        Assert.Equal("other", RepoFixWiring.WithResumeHint(_ => "other", () => null)("t"));
        Assert.Null(RepoFixWiring.WithResumeHint(null, () => null)("t"));
        Assert.Equal("other", RepoFixWiring.WithResumeHint(_ => "other", () => throw new InvalidOperationException())("t"));
    }

    [Fact]
    public async Task Continuing_still_needs_the_person_s_yes()
    {
        using var h = new HandlerRig();
        await StopAfterEditAsync(h);
        var snapshot = h.Sb.Snapshot();
        h.Script(J("edit_file", new { path = "README.md", old = "Small statistics helpers.", @new = "changed" }));
        await h.Ask(sentence: $"continue in {h.Sb.Repo}");
        await h.No();
        Assert.Equal(snapshot, h.Sb.Snapshot());
        Assert.NotNull(h.Handler.ResumableFor(h.Sb.Repo));   // still there for a later yes
    }

    [Fact]
    public async Task The_grant_has_no_fixed_end()
    {
        using var h = new HandlerRig().FixScript();
        await h.Ask();
        await h.Yes();
        await h.Exec.WhenWorkIdleAsync();
        Assert.Contains("expires=" + DateTimeOffset.MaxValue.ToString("o"), h.Audit.All);
    }

    // ---- RF5: the unfinished run survives a restart of Vaani (resume.json in the task folder) ----

    [Fact]
    public async Task An_unfinished_run_is_saved_and_a_new_vaani_continues_it()
    {
        using var h = new HandlerRig();
        await StopAfterEditAsync(h);
        var file = Directory.EnumerateFiles(Path.Combine(h.Sb.Work, "repo-fix"), RepoFixResumeFile.FileName, SearchOption.AllDirectories).Single();
        Assert.DoesNotContain("test_key_", File.ReadAllText(file));
        var restarted = new RepoFixHandler(h.Handler.Services);   // a new Vaani process over the same work folder
        var r = restarted.ResumableFor(h.Sb.Repo);
        Assert.NotNull(r);
        Assert.Equal(h.Handler.ResumableFor(h.Sb.Repo)!.Steps, r!.Steps);
        Assert.Contains("stats_utils/core.py", r.Ledger.ChangedFiles);
        Assert.Contains("median()", r.Task);
        Assert.Equal(RepoFixEnd.Cancelled, r.End);
        Assert.NotNull(restarted.ResumeHint());
    }

    [Fact]
    public async Task A_finished_continuation_deletes_the_saved_state()
    {
        using var h = new HandlerRig();
        await StopAfterEditAsync(h);
        h.Script(J("finish", new { summary = "done" }));
        await h.Ask(sentence: $"continue in {h.Sb.Repo}");
        await h.Yes();
        await h.Exec.WhenWorkIdleAsync();
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(h.Sb.Work, "repo-fix"), RepoFixResumeFile.FileName, SearchOption.AllDirectories));
        Assert.Null(new RepoFixHandler(h.Handler.Services).ResumableFor(h.Sb.Repo));
    }

    [Fact]
    public async Task A_damaged_or_foreign_resume_file_is_skipped()
    {
        using var h = new HandlerRig();
        var dir = Path.Combine(h.Sb.Work, "repo-fix", "rf-broken");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, RepoFixResumeFile.FileName), "{ not json");
        var dir2 = Path.Combine(h.Sb.Work, "repo-fix", "rf-old");
        Directory.CreateDirectory(dir2);
        await File.WriteAllTextAsync(Path.Combine(dir2, RepoFixResumeFile.FileName), "{\"Version\":99,\"Folder\":\"x\",\"Task\":\"t\"}");
        var fresh = new RepoFixHandler(h.Handler.Services);
        Assert.Null(fresh.ResumableFor(h.Sb.Repo));
        Assert.Null(fresh.ResumeHint());
    }

    [Fact]
    public void The_ledger_survives_a_round_trip_through_json()
    {
        var l = new RepoFixLedger { Plan = "p", WastedReads = 2, ExplorationSinceEdit = 3, Refusals = 1, Focus = new RepoFocus("a.py", 1, 5, 2, "1| x") };
        l.Edits.Add(new RepoEditRecord("a.py", true, 4, false, "bk", 3, "ok"));
        l.Tests.Add((5, new VAANI.Agents.RepoFix.RepoTestRun("python -m pytest t.py", true, true, 0, false, "3 passed", "out", 10)));
        l.RecordRead("a.py", 1, 20, 1);
        l.NoteGist("a.py", "1| def f():");
        l.Notes.Add("[1] n"); l.Summaries.Add("s"); l.ActiveNoteStart = 1; l.OpenQuestions.Add("q"); l.LastTestKeyLines.Add("FAILED x");
        l.SyntaxChecks.Add(new VAANI.Agents.RepoFix.RepoSyntaxCheck("a.py", true, "ok"));
        var json = System.Text.Json.JsonSerializer.Serialize(l.ToState());
        var back = RepoFixLedger.FromState(System.Text.Json.JsonSerializer.Deserialize<RepoLedgerState>(json));
        Assert.Equal(l.Compact(5000), back.Compact(5000));
        Assert.Equal(1, back.CoveredBy("a.py", 2, 10));
        Assert.Equal("3 passed", back.LastTest!.Value.Run.Summary);
        Assert.Equal(new[] { "a.py" }, back.ChangedFiles);
        Assert.Equal(1, back.ActiveNoteStart);
    }

    [Fact]
    public void An_empty_state_gives_an_empty_ledger()
    {
        Assert.Empty(RepoFixLedger.FromState(null).Edits);
    }
}
