// EXAMINER (EX-d-work-ui) Area 8: background work - start / progress / finish / stop wording in English, Hindi (Devanagari) and Hinglish,
// per-item stop, honest stop notices. Real runtime graph (ExamSandbox + IntegrationRig); the model is a scripted provider; no network or GPU.
using System.Text.RegularExpressions;
using VAANI.Core.Models;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Integration;
using VAANI.Wiring;
using Xunit;

namespace VAANI.Tests.Examiner.Work;

public class WorkLifecycleTests
{
    public static IEnumerable<object[]> Langs() => new[]
    {
        new object[] { LanguageCode.English, "english", "please write the long river report", "the long river report" },
        new object[] { LanguageCode.Hindi, "hindi", "कृपया नदियों की लंबी रिपोर्ट बनाओ", "नदियों की लंबी रिपोर्ट" },
        new object[] { LanguageCode.Hinglish, "hinglish", "please nadiyon ki lambi report banao", "nadiyon ki lambi report" },
    };

    public static IEnumerable<object[]> NonEnglish() => Langs().Where(a => (LanguageCode)a[0] != LanguageCode.English);

    private static async Task<bool> AllFinishedAsync(IntegrationRig rig) =>
        await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.Count > 0 && rig.Runtime.WorkItems.All(w => w.State is WorkItemState.Done or WorkItemState.Failed or WorkItemState.Cancelled));

    // ------------------------------------------------------------------------------------------------------------------ start / progress

    [Theory, Trait("Examiner", "Check")]
    [MemberData(nameof(Langs))]
    public async Task Work_start_and_progress_are_natural_sentences_in_the_users_language_with_no_ids_or_enum_names(LanguageCode lang, string wire, string said, string goal)
    {
        using var sb = new ExamSandbox();
        var prov = new ScriptedWorkProvider();
        var gate = new TaskCompletionSource();
        prov.OnStream = async (_, ct) => { await gate.Task.WaitAsync(ct); return new VAANI.AI.ChatCompletionResponse(true, "x", "none", "the finished answer", null); };
        await using var rig = await sb.StartRigAsync(r => { WorkKit.UseProvider(r, prov); WorkKit.PlanWork(r, said, wire, goal); });

        await rig.TypeAsync(said);
        Assert.True(await IntegrationRig.UntilAsync(() => prov.Prompts.Count > 0), "the work never reached the model");

        // the sentence Vaani says when she starts
        var started = rig.TurnTexts.Skip(1).First();
        Assert.Contains(goal, started);
        Assert.True(ExamLang.LooksLike(lang, started), "start sentence is not in the user's language: " + started);
        var startedWithoutTitle = started.Replace(goal, "");
        Assert.DoesNotMatch(WorkKit.RawLeak, startedWithoutTitle);

        // the work row
        var row = Assert.Single(await WorkKit.RowsAsync(rig));
        Assert.False(row.IsFinished);
        Assert.False(string.IsNullOrWhiteSpace(row.ProgressSentence));
        Assert.True(ExamLang.LooksLike(lang, row.ProgressSentence), "progress is not in the user's language: " + row.ProgressSentence);
        Assert.DoesNotMatch(WorkKit.RawLeak, row.ProgressSentence);
        Assert.True(row.ProgressSentence.TrimEnd().EndsWith('.') || row.ProgressSentence.TrimEnd().EndsWith('।'), "progress should be a sentence: " + row.ProgressSentence);
        Assert.Matches(new Regex(@"^\d+:\d\d(:\d\d)?$"), row.ElapsedText);
        Assert.True(row.StopCommand.CanExecute(null));

        // finishing
        gate.SetResult();
        Assert.True(await AllFinishedAsync(rig));
        var done = Assert.Single(await WorkKit.RowsAsync(rig));
        Assert.True(done.IsFinished);
        Assert.Equal("the finished answer", done.ResultSummary);
        Assert.False(done.StopCommand.CanExecute(null));
        Assert.Empty(sb.Leaks());
    }

    [Theory, Trait("Examiner", "Check")]
    [MemberData(nameof(Langs))]
    public async Task Research_work_progress_is_a_natural_sentence_and_finishes_with_a_report_path_in_the_sandbox(LanguageCode lang, string wire, string said, string goal)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => WorkKit.PlanWork(r, said, wire, goal, "research"));
        // QA 2026-12-18 HARD-05: research with NO source at all is honestly a failure, so this "finishes with a report" case needs a real local source
        await new VAANI.Storage.KnowledgeLibraryService(rig.Graph.Database).IndexRawDocumentAsync("doc://rivers", "",
            goal + ". The long river report: rivers carry water to the sea. नदियाँ पानी को समुद्र तक ले जाती हैं. nadiyon ki lambi report: nadiyan paani samundar tak le jaati hain.");
        await rig.TypeAsync(said);
        Assert.True(await AllFinishedAsync(rig));
        var item = Assert.Single(rig.Runtime.WorkItems);
        Assert.Equal(WorkItemState.Done, item.State);
        Assert.True(ExamLang.LooksLike(lang, item.ProgressSentence), "final sentence not in the user's language: " + item.ProgressSentence);
        Assert.DoesNotMatch(WorkKit.RawLeak, item.ProgressSentence);
        Assert.False(string.IsNullOrWhiteSpace(item.Result));
        sb.Inside(item.Result!);                       // the report was written inside the sandbox, not the real profile
        Assert.True(File.Exists(item.Result));
    }

    // ------------------------------------------------------------------------------------------------------------------ language of the endings

    // Finding EXD-01 (MEDIUM): a failed work item is announced in English whatever the person's language.
    [Theory, Trait("Examiner", "Defect")]
    [MemberData(nameof(NonEnglish))]
    public async Task EXD_01_a_failed_work_is_announced_in_the_users_language(LanguageCode lang, string wire, string said, string goal)
    {
        using var sb = new ExamSandbox();
        var prov = new ScriptedWorkProvider { OnStream = (_, _) => Task.FromResult(new VAANI.AI.ChatCompletionResponse(false, "x", "none", "", "model server refused", "ModelFailed")) };
        await using var rig = await sb.StartRigAsync(r => { WorkKit.UseProvider(r, prov); WorkKit.PlanWork(r, said, wire, goal); });
        await rig.TypeAsync(said);
        Assert.True(await AllFinishedAsync(rig));
        Assert.True(await IntegrationRig.UntilAsync(() => rig.TurnTexts.Count >= 3), "no completion turn: " + string.Join(" | ", rig.TurnTexts));
        var ending = rig.TurnTexts.Last();
        Assert.True(ExamLang.LooksLike(lang, ending) && !Regex.IsMatch(ending, "could not be finished|This task", RegexOptions.IgnoreCase),
            $"[{lang}] the failure sentence is English: '{ending}'");
    }

    // Finding EXD-02 (LOW): the failed row shows the bare engine text (provider id + error text) with no sentence around it.
    [Theory, Trait("Examiner", "Defect")]
    [MemberData(nameof(Langs))]
    public async Task EXD_02_a_failed_row_explains_itself_in_a_sentence_instead_of_showing_bare_engine_text(LanguageCode lang, string wire, string said, string goal)
    {
        using var sb = new ExamSandbox();
        var prov = new ScriptedWorkProvider { OnStream = (_, _) => Task.FromResult(new VAANI.AI.ChatCompletionResponse(false, "x", "none", "", "model server refused", "ModelFailed")) };
        await using var rig = await sb.StartRigAsync(r => { WorkKit.UseProvider(r, prov); WorkKit.PlanWork(r, said, wire, goal); });
        await rig.TypeAsync(said);
        Assert.True(await AllFinishedAsync(rig));
        var row = Assert.Single(await WorkKit.RowsAsync(rig));
        Assert.True(row.IsFinished);
        Assert.False(string.IsNullOrWhiteSpace(row.ResultSummary));
        Assert.DoesNotContain("examiner-scripted", row.ResultSummary);   // the provider's internal name is not for the person
        Assert.True(ExamLang.LooksLike(lang, row.ResultSummary), "failure summary not in the user's language: " + row.ResultSummary);
    }

    // Finding EXD-03 (MEDIUM): stopping a work item produces English wording ("Stopped: ...", "stopped before it finished") in Hindi / Hinglish.
    [Theory, Trait("Examiner", "Defect")]
    [MemberData(nameof(NonEnglish))]
    public async Task EXD_03_a_stopped_work_is_worded_in_the_users_language(LanguageCode lang, string wire, string said, string goal)
    {
        using var sb = new ExamSandbox();
        var prov = new ScriptedWorkProvider { OnStream = (_, ct) => ScriptedWorkProvider.Hang(ct) };
        await using var rig = await sb.StartRigAsync(r => { WorkKit.UseProvider(r, prov); WorkKit.PlanWork(r, said, wire, goal); });
        await rig.TypeAsync(said);
        Assert.True(await IntegrationRig.UntilAsync(() => prov.Prompts.Count > 0));
        var row = Assert.Single(await WorkKit.RowsAsync(rig));
        row.StopCommand.Execute(null);
        Assert.True(await AllFinishedAsync(rig));
        Assert.True(await IntegrationRig.UntilAsync(() => rig.TurnTexts.Any(t => t.Contains(goal) && t != rig.TurnTexts.First() && t != rig.TurnTexts.Skip(1).First())));
        var ending = rig.TurnTexts.Last();
        row = Assert.Single(await WorkKit.RowsAsync(rig));
        var english = new Regex("stopped|before it finished", RegexOptions.IgnoreCase);
        Assert.False(english.IsMatch(ending), $"[{lang}] stop announcement is English: '{ending}'");
        Assert.False(english.IsMatch(row.ResultSummary), $"[{lang}] stopped row summary is English: '{row.ResultSummary}'");
        if (lang == LanguageCode.Hindi) { Assert.True(ExamLang.HasDevanagari(ending)); Assert.True(ExamLang.HasDevanagari(row.ResultSummary)); }
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task Stopping_a_work_row_cancels_that_items_model_run_and_the_row_ends_finished_without_a_kill_switch()
    {
        using var sb = new ExamSandbox();
        var prov = new ScriptedWorkProvider { OnStream = (_, ct) => ScriptedWorkProvider.Hang(ct) };
        await using var rig = await sb.StartRigAsync(r => { WorkKit.UseProvider(r, prov); WorkKit.PlanWork(r, "write the long report", "english", "the long report"); });
        await rig.TypeAsync("write the long report");
        Assert.True(await IntegrationRig.UntilAsync(() => prov.Prompts.Count > 0));
        var row = Assert.Single(await WorkKit.RowsAsync(rig));
        row.StopCommand.Execute(null);
        Assert.True(await AllFinishedAsync(rig));
        Assert.Equal(WorkItemState.Cancelled, Assert.Single(rig.Runtime.WorkItems).State);
        Assert.True(await IntegrationRig.UntilAsync(() => prov.Cancelled >= 1), "the model call behind the item was not cancelled");
        Assert.False(rig.Graph.Permissions.IsKillSwitchEngaged);
        row = Assert.Single(await WorkKit.RowsAsync(rig));
        Assert.True(row.IsFinished);
        Assert.False(row.StopCommand.CanExecute(null));
        Assert.False(string.IsNullOrWhiteSpace(row.ResultSummary));
    }

    // ------------------------------------------------------------------------------------------------------------------ per-item stop

    private static async Task<(IntegrationRig Rig, ScriptedWorkProvider Prov, TaskCompletionSource GateBeta, ExamSandbox Sb)> TwoItemsAsync()
    {
        var sb = new ExamSandbox();
        var prov = new ScriptedWorkProvider();
        var gateBeta = new TaskCompletionSource();
        prov.OnStream = async (req, ct) =>
        {
            if (req.Prompt.Contains("alpha", StringComparison.OrdinalIgnoreCase)) return await ScriptedWorkProvider.Hang(ct);
            await gateBeta.Task.WaitAsync(ct);
            return new VAANI.AI.ChatCompletionResponse(true, "x", "none", "beta result", null);
        };
        var rig = await sb.StartRigAsync(r =>
        {
            WorkKit.UseProvider(r, prov);
            WorkKit.PlanWork(r, "do the alpha job", "english", "alpha river report");
            WorkKit.PlanWork(r, "do the beta job", "english", "beta mountain report");
        });
        await rig.TypeAsync("do the alpha job");
        await rig.TypeAsync("do the beta job");
        Assert.True(await IntegrationRig.UntilAsync(() => prov.Prompts.Count >= 2), "both works did not reach the model: " + string.Join(" | ", prov.Prompts));
        return (rig, prov, gateBeta, sb);
    }

    // Finding EXD-13 (HIGH): per-item stop is not per item. AgentsWorkRunner registers agents.Cancel() on the stopped item's token, and
    // AgentsService.Cancel() -> AgentOrchestrator.CancelActiveRuns() cancels the orchestrator's CURRENT run, i.e. the other (later) item:
    // stopping alpha leaves alpha cancelled and sends beta to Failed("Cancelled."). G2: "stop one thing, the rest continues".
    [Fact, Trait("Examiner", "Defect")]
    public async Task EXD_13_per_item_stop_cancels_only_that_row_and_the_other_row_keeps_running_and_finishes()
    {
        var (rig, prov, gateBeta, sb) = await TwoItemsAsync();
        using (sb) await using (rig)
        {
            var rows = await WorkKit.RowsAsync(rig);
            Assert.Equal(2, rows.Count);
            var alpha = rows.Single(r => r.Title.Contains("alpha"));
            var beta = rows.Single(r => r.Title.Contains("beta"));
            alpha.StopCommand.Execute(null);
            Assert.True(await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.Single(w => w.Title.Contains("alpha")).State == WorkItemState.Cancelled), "alpha was not cancelled");
            await Task.Delay(400);
            var betaNow = rig.Runtime.WorkItems.Single(w => w.Title.Contains("beta"));
            Assert.True(betaNow.State == WorkItemState.Running, $"stopping alpha also ended beta: beta is {betaNow.State} ('{betaNow.Result}')");
            gateBeta.SetResult();
            Assert.True(await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.Single(w => w.Title.Contains("beta")).State == WorkItemState.Done), "beta did not finish");
            Assert.Equal("beta result", rig.Runtime.WorkItems.Single(w => w.Title.Contains("beta")).Result);
            _ = beta;
        }
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task Stopping_a_row_that_already_finished_says_so_in_words_and_changes_nothing()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => { WorkKit.UseProvider(r, new ScriptedWorkProvider()); WorkKit.PlanWork(r, "do job", "english", "quick job"); });
        await rig.TypeAsync("do job");
        Assert.True(await AllFinishedAsync(rig));
        var before = rig.Runtime.WorkItems.Single();
        var res = await rig.Host.Runtime!.StopWorkAsync(before.Id);
        Assert.False(res);
        var port = new VAANI.Shell.Composition.RuntimeWorkPort(rig.Host, rig.Ui);
        var r2 = await port.StopAsync(before.Id, default);
        Assert.False(r2.IsAvailable);
        Assert.Contains("not running", r2.UnavailableReason);
        Assert.Equal(before.State, rig.Runtime.WorkItems.Single().State);
        Assert.False(await rig.Host.Runtime!.StopWorkAsync("w999"));
        Assert.False(await rig.Host.Runtime!.StopWorkAsync(""));
        Assert.False(await rig.Host.Runtime!.StopWorkAsync("../../etc"));
    }

    [Theory, Trait("Examiner", "Check")]
    [MemberData(nameof(Langs))]
    public async Task While_the_kill_switch_is_on_no_new_work_starts_and_the_refusal_is_in_the_users_language(LanguageCode lang, string wire, string said, string goal)
    {
        using var sb = new ExamSandbox();
        var prov = new ScriptedWorkProvider();
        await using var rig = await sb.StartRigAsync(r => { WorkKit.UseProvider(r, prov); WorkKit.PlanWork(r, said, wire, goal); });
        rig.Graph.Permissions.SetKillSwitch(true);
        await rig.TypeAsync(said);
        Assert.Empty(rig.Runtime.WorkItems);
        Assert.Empty(prov.Prompts);
        var text = rig.TurnTexts.Last();
        Assert.True(ExamLang.LooksLike(lang, text), "refusal not in the user's language: " + text);
        Assert.Contains(lang == LanguageCode.Hindi ? "किल स्विच" : "ill switch", text, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------------------------------------------------------ long titles

    // Finding EXD-04 (LOW): the 60-character title cut can split a surrogate pair (an emoji), producing an invalid string shown in the Work panel.
    [Fact, Trait("Examiner", "Defect")]
    public async Task EXD_04_a_long_work_title_is_cut_without_producing_a_lone_surrogate()
    {
        using var sb = new ExamSandbox();
        var goal = new string('a', 59) + "😀" + " and a lot more words after it";
        await using var rig = await sb.StartRigAsync(r => WorkKit.PlanWork(r, "do long job", "english", goal));
        await rig.TypeAsync("do long job");
        var item = Assert.Single(rig.Runtime.WorkItems);
        Assert.True(item.Title.Length <= 61);
        Assert.False(item.Title.Length > 0 && char.IsHighSurrogate(item.Title[^1]), "title ends with a lone high surrogate (split emoji)");
        var bytes = System.Text.Encoding.UTF8.GetBytes(item.Title);
        Assert.DoesNotContain("�", System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Theory, Trait("Examiner", "Check")]
    [MemberData(nameof(Langs))]
    public async Task A_very_long_goal_gives_a_bounded_title_and_does_not_crash_the_work_tray(LanguageCode lang, string wire, string said, string goal)
    {
        using var sb = new ExamSandbox();
        var big = string.Join(" ", Enumerable.Repeat(goal, 12));
        await using var rig = await sb.StartRigAsync(r => { WorkKit.UseProvider(r, new ScriptedWorkProvider()); WorkKit.PlanWork(r, said, wire, big); });
        await rig.TypeAsync(said);
        Assert.True(await AllFinishedAsync(rig));
        var row = Assert.Single(await WorkKit.RowsAsync(rig));
        Assert.True(row.Title.Length <= 61, "title length " + row.Title.Length);
        Assert.StartsWith(goal[..Math.Min(goal.Length, 10)], row.Title);
        Assert.NotNull(rig.Vm.WorkTray.Rows);
        _ = lang;
    }
}
