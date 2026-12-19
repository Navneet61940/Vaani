// RF 2026-12-14: repo_fix through the REAL TurnExecutor (fake confirmation model, scripted loop model, fake child runner): the ONE grant card (Level 3,
// asked every time, a standing grant never covers it), denial = nothing changes, the yes starts a WORK item that changes exactly that folder, the
// grant is bound to that folder and ends with the task, E-STOP / kill switch, the catalogue entry and the planner note (with negative cases).
using System.Text.Json;
using VAANI.Agents.RepoFix;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Tests.Wiring.Actions;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using VAANI.Wiring.RepoFix;
using Xunit;

namespace VAANI.Tests.RepoFix;

internal sealed class HandlerRig : IDisposable
{
    public readonly EditRig Edit;
    public readonly FakeProcesses Proc = new();
    public readonly Queue<string> Confirm = new();
    public readonly Queue<string> Loop = new();
    public readonly RepoFixHandler Handler;
    public readonly TurnExecutor Exec;
    public readonly VAANI.Tests.WebTasks.RecordingActionAudit Audit = new();
    public readonly List<ConfirmRequest> Cards = new();
    public readonly List<WorkItemView> Work = new();
    public readonly RepoFixSentences Sentences = new();
    public readonly TaskCompletionSource LoopStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource? Gate;

    public HandlerRig(RepoSandbox? sb = null, bool withModel = true, string? dataRoot = null)
    {
        Edit = new EditRig(sb);
        Handler = new RepoFixHandler(new RepoFixServices
        {
            Permissions = Edit.Perm,
            Coding = Edit.Coding,
            Model = withModel ? LoopModel : null,
            WorkRoot = Edit.Sb.Work,
            DataRoot = dataRoot,
            Processes = Proc,
            ToolLocator = (_, _) => @"C:\fake\python.exe",
            Audit = () => Audit,
            Sentences = Sentences,
        });
        Exec = new TurnExecutor(new ActionPorts(new IActionHandler[] { Handler }, null, null, null, null), Edit.Perm,
            (_, _) => Task.FromResult(Confirm.Count > 0 ? Confirm.Dequeue() : "{\"answer\":\"unrelated\",\"confidence\":0.9}")) { Audit = Audit };
        Exec.ConfirmRequested += c => Cards.Add(c);
        Exec.WorkChanged += w => { lock (Work) Work.Add(w); };
    }

    /// <summary>RF4: when set, an empty script makes the brain wait (like a long think) until the work item is stopped.</summary>
    public volatile bool BlockWhenEmpty;
    public readonly TaskCompletionSource BlockedOnEmpty = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task<string> LoopModel(ModelRequest r, CancellationToken ct)
    {
        LoopStarted.TrySetResult();
        if (Gate is { } g) await g.Task.WaitAsync(ct);
        if (r.System == RepoFixLoop.CompactionSystem) return "Summary: earlier steps.";
        lock (Loop) if (Loop.Count > 0) return Loop.Dequeue();
        if (BlockWhenEmpty) { BlockedOnEmpty.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }
        return LoopRig.Json("give_up", new { reason = "script ended" });
    }

    public RepoSandbox Sb => Edit.Sb;

    public HandlerRig Script(params string[] answers) { lock (Loop) foreach (var a in answers) Loop.Enqueue(a); return this; }

    public HandlerRig FixScript() => Script(
        LoopRig.Json("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }),
        LoopRig.Json("run_tests", new { command = "python -m pytest tests/test_core.py -q" }),
        LoopRig.Json("finish", new { summary = "median averages the middle values" }));

    public string Sentence(string? folder = null) => $"Please fix this bug in my code. The repository is in the folder {folder ?? Sb.Repo} - change the code files in that folder so the issue is fixed.\n\nThe issue:\n{RepoSandbox.StatsIssue}";

    /// <summary>The planner's turn: the note runs (captures the sentence), then the act.</summary>
    public Task<ExecutionOutcome> Ask(string? folder = null, LanguageCode l = LanguageCode.English, string? sentence = null, Dictionary<string, string>? args = null)
    {
        RepoFixWiring.Hint(sentence ?? Sentence(folder), Sentences);
        return Exec.ExecuteAsync(Fx.Act("repo_fix", folder ?? Sb.Repo, l, args), "t1", default);
    }

    public async Task<PendingResolution> Yes() { Confirm.Enqueue(Fx.Packet("confirm", 0.95)); return await Exec.TryResolvePendingAsync("yes", default); }
    public async Task<PendingResolution> No() { Confirm.Enqueue(Fx.Packet("deny", 0.95)); return await Exec.TryResolvePendingAsync("no", default); }

    public WorkItemView? Final() { lock (Work) return Work.LastOrDefault(w => w.State is WorkItemState.Done or WorkItemState.Failed or WorkItemState.Cancelled); }

    public void Dispose() { Exec.DisposeAsync().AsTask().GetAwaiter().GetResult(); Edit.Dispose(); }
}

public sealed class RepoFixHandlerTests
{
    [Fact]
    public void The_action_is_contextual_rises_per_request_and_stays_out_of_the_planner_system_text()
    {
        var s = ActionCatalog.Find("repo_fix")!;
        Assert.Contains(s, ActionCatalog.Contextual);
        Assert.DoesNotContain(s, ActionCatalog.All);
        Assert.True(s.RisesPerRequest);
        Assert.Equal(PermissionTier.Level2Assist, s.Tier);
        Assert.DoesNotContain("repo_fix", ActionCatalog.PromptBlock());
        Assert.DoesNotContain("repo_fix", ConversationPrompt.System);
        Assert.True(ConversationPrompt.System.Length <= 9000, ConversationPrompt.System.Length.ToString());
        var h = new RepoFixHandler(null);
        Assert.Equal(s.Tier, h.Tier);
        Assert.IsAssignableFrom<IRequestRiskHandler>(h);
    }

    [Theory]
    [InlineData(@"D:\code\app", null, ActionCheckCode.Ok)]
    [InlineData(@"D:\code\app", "task", ActionCheckCode.Ok)]
    [InlineData("", null, ActionCheckCode.MissingTarget)]
    [InlineData(@"D:\code\..\windows", null, ActionCheckCode.BadArg)]
    [InlineData(@"\\server\share", null, ActionCheckCode.BadArg)]
    [InlineData(@"D:\code\app", "command", ActionCheckCode.UnknownArg)]
    public void Catalogue_schema(string target, string? arg, ActionCheckCode code)
    {
        var args = new Dictionary<string, string>();
        if (arg is not null) args[arg] = "x";
        Assert.Equal(code, ActionCatalog.Check(new ActionRequest("repo_fix", target, args)).Code);
    }

    [Theory]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public void The_catalogue_confirmation_line_is_one_question_in_three_languages(LanguageCode l)
    {
        var line = ActionCatalog.ConfirmLine(new ActionRequest("repo_fix", @"D:\code\app", new Dictionary<string, string>()), l);
        Assert.EndsWith("?", line);
        Assert.Equal(l == LanguageCode.Hindi, line.Any(c => c >= 'ऀ' && c <= 'ॿ'));
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(line));
    }

    [Fact]
    public async Task The_request_is_held_as_ONE_card_that_names_the_folder_the_task_and_every_limit()
    {
        using var r = new HandlerRig();
        var o = await r.Ask();
        Assert.True(o.NeedsConfirmation);
        var card = Assert.Single(r.Cards);
        Assert.Contains(r.Sb.Repo, card.PlainQuestion);
        Assert.Contains("median()", card.PlainQuestion);
        foreach (var w in new[] { "backup", "outside that folder", "delete nothing", "no network", "install nothing", "commit or push", "tests", "without your keys" })
            Assert.Contains(w, card.PlainQuestion);
        Assert.EndsWith("Shall I start?", card.PlainQuestion);
        Assert.Contains("repo_fix|Level3Execute|held_for_yes", r.Audit.All);
        Assert.Empty(r.Work);
    }

    [Theory]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task The_card_follows_the_person_s_language_in_the_female_voice(LanguageCode l)
    {
        using var r = new HandlerRig();
        await r.Ask(l: l);
        var q = Assert.Single(r.Cards).PlainQuestion;
        Assert.Equal(l == LanguageCode.Hindi, q.Any(c => c >= 'ऀ' && c <= 'ॿ'));
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(q));
    }

    [Fact]
    public async Task A_no_changes_nothing_and_starts_nothing()
    {
        using var r = new HandlerRig().FixScript();
        var before = r.Sb.Snapshot();
        await r.Ask();
        var res = await r.No();
        Assert.True(res.Handled);
        Assert.Equal(before, r.Sb.Snapshot());
        Assert.Empty(r.Work);
        Assert.Empty(r.Proc.TestCalls);
        Assert.Contains("denied_by_person", r.Audit.All);
        Assert.False(r.LoopStarted.Task.IsCompleted);
    }

    [Fact]
    public async Task No_answer_until_the_question_expires_runs_nothing()
    {
        var time = new ManualTime();
        using var r = new HandlerRig().FixScript();
        var exec = new TurnExecutor(new ActionPorts(new IActionHandler[] { r.Handler }, null, null, null, null), r.Edit.Perm,
            (_, _) => Task.FromResult(Fx.Packet("confirm", 0.95)), time, TimeSpan.FromMinutes(2));
        RepoFixWiring.Hint(r.Sentence(), r.Sentences);
        await exec.ExecuteAsync(Fx.Act("repo_fix", r.Sb.Repo), "t1", default);
        time.Now += TimeSpan.FromMinutes(3);
        var before = r.Sb.Snapshot();
        var res = await exec.TryResolvePendingAsync("yes", default);
        Assert.False(res.Handled);
        Assert.NotNull(res.ExpiredNotice);
        Assert.Equal(before, r.Sb.Snapshot());
        await exec.DisposeAsync();
    }

    [Fact]
    public async Task The_yes_starts_a_work_item_that_changes_exactly_that_folder_and_reports_honestly()
    {
        using var r = new HandlerRig().FixScript();
        await r.Ask();
        var res = await r.Yes();
        Assert.True(res.Handled);
        Assert.Single(res.Outcome!.WorkStarted);
        Assert.Contains("starting on the code", res.Outcome.SpokenReply);
        await r.Exec.WhenWorkIdleAsync();
        var done = r.Final()!;
        Assert.Equal(WorkItemState.Done, done.State);
        Assert.Contains("stats_utils/core.py", done.Result);
        Assert.Contains("3 passed", done.Result);
        Assert.Contains("(s[n // 2 - 1] + s[n // 2]) / 2", r.Sb.Read("stats_utils/core.py"));
        var all = r.Audit.All;
        Assert.Contains("repo_fix|Level3Execute|authorized", all);
        Assert.Contains("the person said yes", all);
        Assert.Contains("work|work.start|Level2Assist|started", all);
        Assert.Contains("repo_fix.grant|Level3Execute|granted", all);
        Assert.Contains("repo_fix.end|Level3Execute|finished", all);
        // the report is saved in Vaani's own work area, never in the person's folder
        Assert.Single(Directory.EnumerateFiles(Path.Combine(r.Sb.Work, "repo-fix"), "report.md", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(r.Sb.Repo, "report.md", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_run_that_changed_nothing_is_a_failed_work_item_with_the_honest_reason()
    {
        using var r = new HandlerRig().Script(LoopRig.Json("give_up", new { reason = "I could not find the median code" }));
        await r.Ask();
        await r.Yes();
        await r.Exec.WhenWorkIdleAsync();
        var done = r.Final()!;
        Assert.Equal(WorkItemState.Failed, done.State);
        Assert.Contains("did not change any file", done.Result);
        Assert.Contains("could not find the median code", done.Result);
    }

    [Fact]
    public async Task A_standing_level_3_grant_does_not_skip_the_card()
    {
        using var r = new HandlerRig().FixScript();
        r.Edit.Perm.ConfigureLevel3Permission("*");
        r.Edit.Perm.ConfigureLevel3Permission("repo-agent");
        var o = await r.Ask();
        Assert.True(o.NeedsConfirmation);
        Assert.Single(r.Cards);
        Assert.Empty(r.Work);
    }

    [Fact]
    public async Task The_kill_switch_refuses_before_any_card_and_after_a_yes()
    {
        using var r = new HandlerRig().FixScript();
        r.Edit.Perm.SetKillSwitch(true);
        var o = await r.Ask();
        Assert.NotNull(o.ActFailure);
        Assert.Empty(r.Cards);
        r.Edit.Perm.SetKillSwitch(false);
        await r.Ask();
        r.Edit.Perm.SetKillSwitch(true);
        var before = r.Sb.Snapshot();
        var res = await r.Yes();
        Assert.NotNull(res.Outcome!.ActFailure);
        Assert.Empty(r.Work);
        Assert.Equal(before, r.Sb.Snapshot());
    }

    [Fact]
    public async Task E_stop_cancels_the_running_loop_and_ends_the_grant()
    {
        using var r = new HandlerRig();
        r.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        r.FixScript();
        await r.Ask();
        await r.Yes();
        await r.LoopStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        r.Exec.StopLocal();
        await r.Exec.WhenWorkIdleAsync();
        Assert.Equal(WorkItemState.Cancelled, r.Final()!.State);
        Assert.DoesNotContain("(s[n // 2 - 1]", r.Sb.Read("stats_utils/core.py"));
    }

    [Fact]
    public async Task An_unusable_folder_gets_no_card_and_an_honest_reason()
    {
        using var r = new HandlerRig();
        var missing = Path.Combine(r.Sb.Base, "nope");
        var o = await r.Ask(missing);
        Assert.Empty(r.Cards);
        Assert.NotNull(o.ActFailure);
        Assert.Contains("does not exist", o.SpokenReply);
        var w = await r.Ask(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Assert.Empty(r.Cards);
        Assert.NotNull(w.ActFailure);   // the Non-Destructive Guard already vetoes a system folder; the folder policy is the second wall
        Assert.True(w.SpokenReply!.Contains("system folders") || w.SpokenReply.Contains("NDG-"), w.SpokenReply);
    }

    [Fact]
    public async Task Vaani_s_own_work_and_data_folders_cannot_be_granted()
    {
        using var r = new HandlerRig(dataRoot: null);
        var o = await r.Ask(r.Sb.Work);
        Assert.Empty(r.Cards);
        Assert.Contains("work folder", o.SpokenReply);
    }

    [Fact]
    public async Task Without_a_brain_the_action_says_it_is_not_connected()
    {
        using var r = new HandlerRig(withModel: false);
        var o = await r.Ask();
        Assert.Empty(r.Cards);
        Assert.Contains("not connected", o.SpokenReply);
    }

    [Fact]
    public async Task Without_the_yes_the_handler_never_reads_or_changes_anything()
    {
        using var r = new HandlerRig().FixScript();
        RepoFixWiring.Hint(r.Sentence(), r.Sentences);
        var res = await r.Handler.RunAsync(new ActionRequest("repo_fix", r.Sb.Repo, new Dictionary<string, string>()), false, LanguageCode.English, default);
        Assert.False(res.Succeeded);
        Assert.Null(res.Work);
        Assert.False(r.LoopStarted.Task.IsCompleted);
    }

    [Fact]
    public async Task The_task_on_the_card_stays_bound_to_that_request_whatever_is_said_next()
    {
        using var r = new HandlerRig().FixScript();
        await r.Ask();
        RepoFixWiring.Hint($"please fix the readme typo in {r.Sb.Repo}", r.Sentences);   // another sentence about the same folder before the yes
        await r.Yes();
        await r.Exec.WhenWorkIdleAsync();
        var report = File.ReadAllText(Directory.EnumerateFiles(Path.Combine(r.Sb.Work, "repo-fix"), "report.md", SearchOption.AllDirectories).Single());
        Assert.NotNull(report);
        Assert.Contains("median()", r.Cards[0].PlainQuestion);
    }

    [Fact]
    public async Task Without_any_task_text_she_asks_what_to_change()
    {
        using var r = new HandlerRig();
        var o = await r.Exec.ExecuteAsync(Fx.Act("repo_fix", r.Sb.Repo), "t1", default);   // no note ran, no task arg
        Assert.Empty(r.Cards);
        Assert.Contains("What should I change", o.SpokenReply);
    }

    [Fact]
    public async Task The_planner_s_one_line_task_is_used_when_no_sentence_was_captured()
    {
        using var r = new HandlerRig();
        await r.Exec.ExecuteAsync(Fx.Act("repo_fix", r.Sb.Repo, LanguageCode.English, new Dictionary<string, string> { ["task"] = "make median handle even counts" }), "t1", default);
        Assert.Contains("make median handle even counts", Assert.Single(r.Cards).PlainQuestion);
    }

    [Fact]
    public void The_grant_covers_exactly_its_folder()
    {
        var g = new RepoFolderGrant(@"D:\code\app", "t", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5), true);
        Assert.True(g.Covers(@"D:\code\app"));
        Assert.True(g.Covers(@"D:\code\app\"));
        Assert.False(g.Covers(@"D:\code"));
        Assert.False(g.Covers(@"D:\code\app\sub"));
        Assert.False(g.Covers(@"D:\code\app2"));
        Assert.True(g.IsValid(DateTimeOffset.UtcNow));
        Assert.False(g.IsValid(DateTimeOffset.UtcNow.AddMinutes(10)));
        g.Revoke();
        Assert.False(g.IsValid(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Tools_refuse_a_grant_for_another_folder()
    {
        using var sb = RepoSandbox.Stats();
        using var e = new EditRig(sb);
        var scope = RepoScope.TryCreate(sb.Repo, out _)!;
        var other = new RepoFolderGrant(sb.Base, "t", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1), true);
        Assert.Throws<ArgumentException>(() => new RepoFixTools(other, scope, e.Coding, new RepoRunTools(scope, new FakeProcesses(), Path.Combine(sb.Work, "s")), e.Perm, e.Backups, new RepoFixAudit(() => null, "t")));
    }

    [Fact]
    public async Task The_grant_ends_with_the_task()
    {
        using var r = new HandlerRig().FixScript();
        await r.Ask();
        await r.Yes();
        await r.Exec.WhenWorkIdleAsync();
        Assert.Contains("repo_fix.end", r.Audit.All);
        // a second request for the same folder asks again (a fresh card): the old yes is not reused
        await r.Ask();
        Assert.Equal(2, r.Cards.Count);
    }
}

public sealed class RepoFixHintTests
{
    private static readonly string Existing = Path.GetTempPath().TrimEnd('\\');

    [Theory]
    [InlineData("Please fix this bug in my code. The repository is in the folder {0} - change the code files.")]
    [InlineData("{0} mein jo bug hai use theek kar do")]
    [InlineData("add a --verbose flag to the tool in {0}")]
    [InlineData("{0} फ़ोल्डर में बग ठीक करो")]
    [InlineData("In {0}, update the README and refactor utils.py")]
    [InlineData("the tests in {0} are failing, can you fix them?")]
    public void A_folder_plus_a_change_request_gets_the_note(string pattern)
    {
        var s = new RepoFixSentences();
        var sentence = string.Format(pattern, Existing);
        var hint = RepoFixWiring.Hint(sentence, s);
        Assert.NotNull(hint);
        Assert.Contains("repo_fix", hint);
        Assert.Contains(Existing, hint);
        Assert.True(hint!.Length <= 450, hint.Length.ToString());
        Assert.Equal(sentence, s.For(Existing));
    }

    [Theory]
    [InlineData("fix my bike please")]
    [InlineData("what is a git repository?")]
    [InlineData("open the folder {0}")]
    [InlineData("what is inside {0}?")]
    [InlineData("show me the files in {0}")]
    [InlineData("C:\\ drive is full, fix it")]
    [InlineData("")]
    public void No_folder_or_no_change_request_means_no_note(string pattern)
    {
        var s = new RepoFixSentences();
        Assert.Null(RepoFixWiring.Hint(string.Format(pattern, Existing), s));
        Assert.Null(s.For(Existing));
    }

    [Fact]
    public void A_folder_that_does_not_exist_is_marked()
    {
        var hint = RepoFixWiring.Hint(@"fix the bug in Q:\no\such\folder please", new RepoFixSentences());
        Assert.Contains("not found on this PC", hint);
    }

    [Fact]
    public void A_folder_with_spaces_is_found_by_extending_word_by_word()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani rf spaced " + Guid.NewGuid().ToString("N")[..4]);
        Directory.CreateDirectory(dir);
        try
        {
            var f = RepoFixWiring.Folders($"fix the bug in {dir} today");
            Assert.Equal(dir, Assert.Single(f).Path);
            Assert.True(f[0].Exists);
        }
        finally { Directory.Delete(dir); }
    }

    [Fact]
    public void A_named_file_gives_its_folder()
    {
        using var sb = RepoSandbox.Stats();
        var f = RepoFixWiring.Folders($"fix {Path.Combine(sb.Repo, "stats_utils", "core.py")} please");
        Assert.Equal(Path.Combine(sb.Repo, "stats_utils"), Assert.Single(f).Path);
    }

    [Fact]
    public void Trailing_punctuation_is_not_part_of_the_path()
    {
        var f = RepoFixWiring.Folders($"fix the bug in {Existing}.");
        Assert.Equal(Existing, Assert.Single(f).Path);
    }

    [Fact]
    public void The_captured_sentence_is_only_for_that_folder_and_only_for_a_while()
    {
        var time = new ManualTime();
        var s = new RepoFixSentences(time);
        s.Offer("fix it", new[] { @"D:\code\app" });
        Assert.Equal("fix it", s.For(@"D:\code\app\"));
        Assert.Null(s.For(@"D:\code\other"));
        Assert.Null(s.For(""));
        time.Now += TimeSpan.FromMinutes(16);
        Assert.Null(s.For(@"D:\code\app"));
    }

    [Fact]
    public void The_note_goes_in_front_of_the_other_notes_and_a_failing_other_note_is_ignored()
    {
        var s = new RepoFixSentences();
        var both = RepoFixWiring.WithHint(_ => "OTHER NOTE", s)($"fix the bug in {Existing}");
        Assert.StartsWith("The sentence names the folder", both);
        Assert.EndsWith("OTHER NOTE", both);
        Assert.Equal("OTHER NOTE", RepoFixWiring.WithHint(_ => "OTHER NOTE", s)("hello"));
        Assert.NotNull(RepoFixWiring.WithHint(_ => throw new InvalidOperationException(), s)($"fix the bug in {Existing}"));
    }

    [Fact]
    public void The_note_fits_the_planner_s_per_turn_budget_with_the_web_note()
    {
        var hint = RepoFixWiring.Hint($"please fix the form bug at https://example.com in {Existing}", new RepoFixSentences())!;
        var ctx = new ConversationContext(Array.Empty<RecentTurn>(), null, Array.Empty<RunningWork>(), Array.Empty<StandingInstruction>(), LanguageCode.English, false) { TurnHints = hint + "\nweb note" };
        Assert.Contains("repo_fix", ConversationPrompt.HintLines(ctx));
    }

    [Theory]
    [InlineData("fix")]
    [InlineData("Fixing")]
    [InlineData("theek karo")]
    [InlineData("sudhaar do")]
    [InlineData("badal do")]
    [InlineData("ठीक करो")]
    [InlineData("there is a bug")]
    [InlineData("implement the feature")]
    public void Change_words_in_three_languages(string s) => Assert.True(RepoFixWiring.AsksForChange(s));

    [Theory]
    [InlineData("open it")]
    [InlineData("show the folder")]
    [InlineData("kya hai isme")]
    [InlineData("prefix suffix")]
    public void Non_change_words(string s) => Assert.False(RepoFixWiring.AsksForChange(s));
}
