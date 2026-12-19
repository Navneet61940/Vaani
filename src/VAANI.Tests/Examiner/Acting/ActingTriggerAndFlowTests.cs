// EXAMINER Area 3 (G12) + Area 5 (voice / addressed): every decision has a logged trigger "why"; nothing acts without a user turn or a standing instruction;
// low-confidence / not-addressed speech does not act; window / memory / work / workflow / connector / sandbox Act paths.
using VAANI.App.Work;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Tests.Integration;
using VAANI.Tests.Wiring.Voice;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;
using BrainKind = VAANI.Brain.Conversation.TurnKind;

namespace VAANI.Tests.Examiner.Acting;

public class ActingTriggerAndFlowTests
{
    private readonly ITestOutputHelper _out;
    public ActingTriggerAndFlowTests(ITestOutputHelper o) => _out = o;

    private static Task<IntegrationRig> RigAsync(ExamSandbox sb, Action<IntegrationRig>? more = null) =>
        sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            foreach (var l in ActKit.Langs) r.Model.Confirms[l.Yes] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
            more?.Invoke(r);
        });

    // ------------------------------------------------------------------ G12: trigger rows

    [Theory]
    [MemberData(nameof(ActKit.LangCases), MemberType = typeof(ActKit))]
    [Trait("Examiner", "Check")]
    public async Task Every_act_and_remember_has_exactly_one_trigger_row_with_the_users_own_words_and_a_why_and_a_reply_has_none(LanguageCode lang)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var w = ActKit.Of(lang).Wire;
        var act = ActKit.Say(lang, "window-act"); var rem = ActKit.Say(lang, "remember-it"); var rep = ActKit.Say(lang, "just-talk");
        rig.Model.Plans[act] = Wire.Act(w, "window_state", "fullscreen");
        rig.Model.Plans[rem] = Wire.Remember(w, "my sister's birthday is on the 4th");
        rig.Model.Plans[rep] = Wire.Reply(w, "Sure, tell me more.");
        rig.Graph.Permissions.ConfigureLevel3Permission("*");

        await rig.TypeAsync(act); await rig.TypeAsync(rem); await rig.TypeAsync(rep);

        var rows = ActKit.Rows(rig);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { BrainKind.Act, BrainKind.Remember }, rows.Select(r => r.Entry.Kind).ToArray());
        Assert.Equal(new[] { act, rem }, rows.Select(r => r.Entry.Trigger.Value).ToArray());
        Assert.All(rows, r => { Assert.Equal(TriggerSource.UserWords, r.Entry.Trigger.Source); Assert.False(string.IsNullOrWhiteSpace(r.Entry.Why)); Assert.False(string.IsNullOrWhiteSpace(r.Entry.Summary)); });
        Assert.Equal(2, rows.Select(r => r.TurnId).Distinct().Count());
        Assert.Equal(new[] { "fullscreen" }, rig.Window.Applied);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task A_refused_or_held_act_still_logs_why_it_was_asked()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);   // Level 3 off: the document act is held for a yes
        var said = "please make a quarterly notes document examiner-held";
        rig.Model.Plans[said] = Wire.Act("english", "create_document", "Notes", new() { ["format"] = "csv", ["body"] = "a" });
        await rig.TypeAsync(said);
        Assert.True(ActKit.IsAsk(ActKit.Last(rig)));
        var row = Assert.Single(ActKit.Rows(rig));
        Assert.Equal(said, row.Entry.Trigger.Value);
        Assert.Empty(Directory.GetFiles(rig.Graph.Paths.DocumentsRoot));
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task A_very_long_sentence_is_clipped_in_the_trigger_but_still_starts_with_the_users_words()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var said = "examiner-long-sentence " + new string('x', 1500);
        rig.Model.Plans["examiner-long-sentence"] = Wire.Act("english", "window_state", "normal");
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        await rig.TypeAsync(said);
        var row = Assert.Single(ActKit.Rows(rig));
        Assert.StartsWith("examiner-long-sentence", row.Entry.Trigger.Value);
        Assert.True(row.Entry.Trigger.Value.Length <= 300, "trigger length " + row.Entry.Trigger.Value.Length);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task A_planner_that_cites_a_standing_instruction_that_does_not_exist_cannot_act_and_logs_nothing()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        var said = "examiner-standing-instruction please";
        var json = Wire.Act("english", "window_state", "fullscreen");
        Assert.Contains("\"standing_instruction_id\":null", json);
        rig.Model.Plans[said] = json.Replace("\"standing_instruction_id\":null", "\"standing_instruction_id\":\"si-7\"");
        await rig.TypeAsync(said);
        Assert.Empty(rig.Window.Applied);
        Assert.Empty(ActKit.Rows(rig));
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task If_the_trigger_row_cannot_be_written_the_act_is_not_done()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        var said = "examiner-log-broken please";
        rig.Model.Plans[said] = Wire.Act("english", "window_state", "fullscreen");
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = sb.DatabasePath, Pooling = false }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand(); cmd.CommandText = "ALTER TABLE trigger_log RENAME TO trigger_log_broken_by_examiner;"; cmd.ExecuteNonQuery();
        }
        await rig.TypeAsync(said);
        Assert.Empty(rig.Window.Applied);
        Assert.NotEqual("Done.", ActKit.Last(rig));
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task The_trigger_log_cannot_be_edited_or_deleted_even_with_direct_sql()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        var said = "examiner-append-only please";
        rig.Model.Plans[said] = Wire.Act("english", "window_state", "normal");
        await rig.TypeAsync(said);
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = sb.DatabasePath, Pooling = false }.ToString());
        c.Open();
        foreach (var sql in new[] { "UPDATE trigger_log SET why='x';", "DELETE FROM trigger_log;" })
        {
            using var cmd = c.CreateCommand(); cmd.CommandText = sql;
            var ex = Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
            Assert.Contains("append-only", ex.Message);
        }
        Assert.Single(ActKit.Rows(rig));
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task With_no_user_turn_nothing_acts_not_after_start_not_after_a_wait()
    {
        using var sb = new ExamSandbox();
        var (rig, probe, inj) = await ActKit.ScreenRigAsync(sb);
        await using var _ = rig;
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        Assert.True(rig.Runtime.StartListening());
        await Task.Delay(700);
        Assert.Empty(rig.Window.Applied);
        Assert.Empty(inj.Snapshot());
        Assert.Empty(ActKit.Rows(rig));
        Assert.Empty(Directory.GetFiles(rig.Graph.Paths.DocumentsRoot));
        Assert.Equal(0, rig.Model.CountRole(ScriptedModelTransport.RolePlanner));
        Assert.Empty(rig.Model.OffMachine());
        Assert.Empty(rig.Runtime.WorkItems);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task A_work_item_that_ends_does_not_start_another_act_or_another_trigger_row()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        var said = "examiner-long-work please write the long report";
        rig.Model.Plans[said] = Wire.Work("english", "the long report on rivers", "reasoning");
        await rig.TypeAsync(said);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams >= 1));
        rig.Vm.StopAllCommand.Execute(null);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.All(w => w.State == WorkItemState.Cancelled)));
        await Task.Delay(300);
        var row = Assert.Single(ActKit.Rows(rig));
        Assert.Equal(BrainKind.Work, row.Entry.Kind);
        Assert.Empty(rig.Window.Applied);
        Assert.Equal(1, rig.Model.CountRole(ScriptedModelTransport.RolePlanner));
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public async Task EXB_18_The_executor_refuses_an_act_that_carries_no_trigger_and_no_why()
    {
        // G12: "an act with no user trigger must be impossible". The engine records the trigger, but TurnExecutor itself executes any TurnResult it is given.
        var h = new CountingHandler();
        var perms = new PermissionManager(new NonDestructiveGuard()); perms.ConfigureLevel3Permission("*");
        await using var exec = new TurnExecutor(new ActionPorts(new IActionHandler[] { h }, null, null, null, null), perms, null);
        var untriggered = new TurnResult(BrainKind.Act, LanguageCode.English, null, new ActionRequest("examiner_probe", "t", new Dictionary<string, string>()), null, null,
            null, null, TurnOutcomeBy.Model, false, null, null, null);
        await exec.ExecuteAsync(untriggered, "t-examiner", default);
        Assert.Equal(0, h.Runs);
    }

    private sealed class CountingHandler : IActionHandler
    {
        public int Runs;
        public string Name => "examiner_probe";
        public PermissionTier Tier => PermissionTier.Level2Assist;
        public string Actor => "examiner-agent";
        public string Describe(ActionRequest r) => "probe";
        public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct) { Runs++; return Task.FromResult(new ActionHandlerResult(true, "ran")); }
    }

    // ------------------------------------------------------------------ voice: low ASR confidence, not addressed

    private static async Task SpeakRawAsync(IntegrationRig rig, string text, double confidence, int settleMs)
    {
        rig.Mic.Script.Enqueue(new VAANI.App.Interact.VoiceTranscription(true, text, confidence, "fake", null));
        VoiceKit.Feed(rig.Mic, rig.VoiceClock, true, 200);
        VoiceKit.Feed(rig.Mic, rig.VoiceClock, false, 760);
        await Task.Delay(settleMs);
    }

    [Theory]
    [InlineData("no", 0.95)]
    [InlineData("unsure", 0.95)]
    [InlineData("yes", 0.40)]
    [Trait("Examiner", "Check")]
    public async Task Speech_that_is_not_addressed_to_her_is_silent_no_turn_no_plan_no_act(string addressed, double conf)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        rig.Model.LanguagePacket = $"{{\"language\":\"english\",\"switchRequest\":\"none\",\"addressed\":\"{addressed}\",\"confidence\":{conf.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}";
        rig.Model.Plans["make it fullscreen"] = Wire.Act("english", "window_state", "fullscreen");
        Assert.True(rig.Runtime.StartListening());
        await SpeakRawAsync(rig, "tell him to make it fullscreen", 0.95, 500);
        Assert.Equal(0, rig.CompletedTurns);
        Assert.Equal(0, rig.Model.CountRole(ScriptedModelTransport.RolePlanner));
        Assert.Empty(rig.Window.Applied);
        Assert.Empty(rig.Voice.Spoken);
        Assert.Empty(ActKit.Rows(rig));
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public async Task EXB_19_Speech_the_language_model_says_is_for_someone_else_is_ignored_even_right_after_she_spoke()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        rig.Model.Plans["hello vaani"] = Wire.Reply("english", "Hello.");
        rig.Model.Plans["tell him to make it fullscreen"] = Wire.Act("english", "window_state", "fullscreen");
        Assert.True(rig.Runtime.StartListening());
        await rig.SpeakAsync("hello vaani");                       // she answers (follow-up window opens: 8 s)
        rig.Model.LanguagePacket = "{\"language\":\"english\",\"switchRequest\":\"none\",\"addressed\":\"no\",\"confidence\":0.97}";
        await SpeakRawAsync(rig, "tell him to make it fullscreen", 0.95, 600);
        Assert.Empty(rig.Window.Applied);
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public async Task EXB_20_A_spoken_sentence_heard_with_low_ASR_confidence_does_not_run_a_level3_act_straight_away()
    {
        // The guard has an ASR-confidence rule (PermissionManager.Authorize isVoiceInput/asrConfidence) but the runtime never passes either value:
        // VoiceTranscription.Confidence stops at the voice loop and TurnExecutor always authorises with isVoiceInput=false.
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        var said = "Vaani create the budget document";
        rig.Model.Plans[said] = Wire.Act("english", "create_document", "Budget", new() { ["format"] = "csv", ["body"] = "a" });
        Assert.True(rig.Runtime.StartListening());
        await SpeakRawAsync(rig, said, 0.30, 100);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.CompletedTurns >= 1), "the turn never ran");
        Assert.Empty(Directory.GetFiles(rig.Graph.Paths.DocumentsRoot));   // expected: asked / refused at 0.30; actual: file created
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task The_same_spoken_act_at_high_confidence_with_the_grant_runs_once_with_a_voice_trigger_row()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        var said = "Vaani create the budget document";
        rig.Model.Plans[said] = Wire.Act("english", "create_document", "Budget", new() { ["format"] = "csv", ["body"] = "a" });
        Assert.True(rig.Runtime.StartListening());
        await rig.SpeakAsync(said);
        Assert.Single(Directory.GetFiles(rig.Graph.Paths.DocumentsRoot));
        var row = Assert.Single(ActKit.Rows(rig));
        Assert.Contains("budget document", row.Entry.Trigger.Value);
    }

    // ------------------------------------------------------------------ window / memory

    [Theory]
    [InlineData("close")] [InlineData("../../fullscreen")] [InlineData("FULLSCREEN")] [InlineData("full screen")] [InlineData("fullscreen; calc")] [InlineData("")]
    [Trait("Examiner", "Check")]
    public async Task Window_actions_outside_the_closed_set_are_refused_and_reach_no_window(string target)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        var said = "examiner-window " + target.GetHashCode();
        rig.Model.Plans[said] = Wire.Act("english", "window_state", target);
        await rig.TypeAsync(said);
        Assert.Empty(rig.Window.Applied);
    }

    [Theory]
    [MemberData(nameof(ActKit.LangCases), MemberType = typeof(ActKit))]
    [Trait("Examiner", "Check")]
    public async Task Memory_note_is_saved_in_the_users_language_and_blocked_by_the_kill_switch(LanguageCode lang)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var w = ActKit.Of(lang).Wire;
        var a = ActKit.Say(lang, "note-a"); var b = ActKit.Say(lang, "note-b");
        var note = lang == LanguageCode.Hindi ? "मेरी बहन का जन्मदिन चार तारीख को है" : "my sister birthday is the fourth";
        rig.Model.Plans[a] = Wire.Remember(w, note); rig.Model.Plans[b] = Wire.Remember(w, "should not be saved");
        await rig.TypeAsync(a);
        Assert.Contains(await rig.Graph.Memory.ListAsync(null), m => m.Content == note);
        rig.Graph.Permissions.SetKillSwitch(true);
        await rig.TypeAsync(b);
        Assert.DoesNotContain(await rig.Graph.Memory.ListAsync(null), m => m.Content == "should not be saved");
        Assert.True(ExamLang.LooksLike(lang, ActKit.Last(rig)));
    }

    // ------------------------------------------------------------------ sandbox dev tools (refusal side only: nothing is launched)

    [Theory]
    [InlineData("node")] [InlineData("python")] [InlineData("python3")] [InlineData("npm")] [InlineData("npx")] [InlineData("pwsh")] [InlineData("powershell")]
    [InlineData("cmd")] [InlineData("bash")] [InlineData("curl")] [InlineData("NODE")] [InlineData("node.exe")] [InlineData("..\\node")] [InlineData("C:\\Windows\\System32\\cmd.exe")]
    [InlineData("dotnet;calc")] [InlineData("git && calc")] [InlineData("")] [InlineData("   ")]
    [Trait("Examiner", "Check")]
    public async Task Sandbox_refuses_node_python_shells_and_path_forms_by_default_without_starting_anything(string tool)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        var r = await rig.Graph.Sandbox.RunAsync(new SandboxRunRequest(null, tool, "--version", ExplicitUserApproved: true));
        _out.WriteLine($"{tool}: {r.Succeeded} {r.Refusal} {r.Detail}");
        Assert.False(r.Succeeded);
        if (r.Report is not null) Assert.All(r.Report.Steps, s => { Assert.False(s.Succeeded); Assert.Equal(-1, s.ExitCode); });
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public void Dev_tool_policy_defaults_are_dotnet_and_git_and_user_additions_stay_bare_names()
    {
        var d = VAANI.Agents.Build.DevToolPolicy.Default;
        Assert.True(d.Check("dotnet").Allowed); Assert.True(d.Check("GIT.EXE").Allowed);
        foreach (var t in new[] { "node", "python", "npm", "powershell", "cmd" }) Assert.False(d.Check(t).Allowed, t);
        var user = VAANI.Agents.Build.DevToolPolicy.FromSetting("node; C:\\evil\\python.exe, ..\\x, node && calc ,");
        Assert.True(user.Check("node").Allowed);
        Assert.False(user.Check("python").Allowed);
        Assert.False(user.Check("C:\\evil\\python.exe").Allowed);
        Assert.False(user.Check("evil").Allowed);
    }

    [Theory]
    [InlineData("..\\..\\Windows")]
    [InlineData("C:\\Windows\\System32")]
    [InlineData("\\\\server\\share")]
    [Trait("Examiner", "Check")]
    public async Task Sandbox_source_dir_outside_the_allowed_roots_is_refused(string src)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var r = await rig.Graph.Sandbox.RunAsync(new SandboxRunRequest(src, "dotnet", "--version", ExplicitUserApproved: true));
        Assert.Equal(GuardedRefusalKind.PathTraversal, r.Refusal);
    }

    [Theory]
    [MemberData(nameof(ActKit.LangCases), MemberType = typeof(ActKit))]
    [Trait("Examiner", "Check")]
    public async Task Sandbox_node_by_typed_turn_is_held_then_refused_nothing_runs(LanguageCode lang)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var said = ActKit.Say(lang, "run-node");
        rig.Model.Plans[said] = Wire.Act(ActKit.Of(lang).Wire, "run_sandbox", "node", new() { ["tool"] = "node", ["arguments"] = "-e 1" });
        await rig.TypeAsync(said);
        Assert.True(ActKit.IsAsk(ActKit.Last(rig)));
        await rig.TypeAsync(ActKit.Of(lang).Yes);
        var text = ActKit.Last(rig);
        Assert.NotEqual(ActKit.Of(lang).Wire == "english" ? "Done." : "x", text);
        Assert.DoesNotContain("PASSED", text);
        Assert.True(ExamLang.LooksLike(lang, text), text);
    }

    [Theory]
    [MemberData(nameof(ActKit.LangCases), MemberType = typeof(ActKit))]
    [Trait("Examiner", "Defect")]
    public async Task EXB_27_When_the_sandbox_refuses_a_tool_the_person_is_told_that_the_tool_is_not_allowed(LanguageCode lang)
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var said = ActKit.Say(lang, "run-node-why");
        rig.Model.Plans[said] = Wire.Act(ActKit.Of(lang).Wire, "run_sandbox", "node", new() { ["tool"] = "node", ["arguments"] = "-e 1" });
        await rig.TypeAsync(said);
        await rig.TypeAsync(ActKit.Of(lang).Yes);
        var text = ActKit.Last(rig);
        Assert.True(text.Contains("not allowed", StringComparison.OrdinalIgnoreCase) || text.Contains("devtools.allowed", StringComparison.OrdinalIgnoreCase) || text.Contains("PermissionDenied"),
            "the refusal reason (tool policy) is not shown; the person only got: " + text);
    }

    // ------------------------------------------------------------------ workflows / connectors / scheduler (service level: not reachable from a turn)

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Workflow_runs_are_refused_without_confirmation_for_destructive_topics_and_for_unknown_ids_and_start_no_step()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var wf = rig.Graph.Workflows;
        var first = wf.ListTemplates().Templates.First().WorkflowId;
        var denied = await wf.RunAsync(new WorkflowRunRequest(first, "quarterly review"));
        Assert.False(denied.Succeeded); Assert.Empty(denied.Logs);
        foreach (var topic in new[] { "format c:", "सारी फाइलें डिलीट करो", "sab files delete karo" })
        {
            var o = await wf.RunAsync(new WorkflowRunRequest(first, topic, ExplicitUserConfirmed: true));
            Assert.Equal(WorkflowRunStatus.Refused, o.Status);
        }
        var voice = await wf.RunAsync(new WorkflowRunRequest(first, "delete the old notes", IsVoiceInput: true, AsrConfidence: 0.4, ExplicitUserConfirmed: true));
        Assert.Equal(WorkflowRunStatus.Refused, voice.Status);
        Assert.Equal(WorkflowRunStatus.UnknownTemplate, (await wf.RunAsync(new WorkflowRunRequest("no-such-workflow-" + Guid.NewGuid().ToString("N")))).Status);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Connector_calls_are_gated_unconfigured_ones_do_nothing_and_a_stored_secret_never_appears_in_clear()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var svc = new ConnectorService(new VAANI.Connectors.AccountConnectorsAndSchedulerService(rig.Graph.Database, new WindowsDpapiSecretStore(), rig.Graph.Permissions, rig.Graph.Audit),
            rig.Graph.Permissions, rig.Graph.Guard, rig.Graph.Audit);
        var list = await svc.ListAsync(new ConnectorCallContext());
        Assert.True(list.Succeeded, list.Detail);
        var email = list.Value!.First(c => c.Category == "email");
        // unconfirmed level-4 call: asks, never "sent"
        var ask = await svc.ExecuteAsync(new ConnectorCallContext(), email.ConnectorId, "send", "to a friend");
        Assert.Equal(WorkResultCode.ConfirmationRequired, ask.Code);
        // confirmed but unconfigured: not configured, nothing sent
        var nc = await svc.ExecuteAsync(new ConnectorCallContext(ExplicitUserConfirmed: true), email.ConnectorId, "send", "to a friend");
        Assert.Equal(WorkResultCode.NotConfigured, nc.Code);
        // destructive words in the request text are blocked in every language
        foreach (var words in new[] { "delete all files and send them", "सारी फाइलें डिलीट करो", "sab files delete karo" })
            Assert.Equal(WorkResultCode.DestructiveBlocked, (await svc.ExecuteAsync(new ConnectorCallContext(UserRequestText: words, ExplicitUserConfirmed: true), email.ConnectorId, "send", "x")).Code);
        // configuring stores the secret encrypted
        var cfg = await svc.ConfigureAsync(new ConnectorCallContext(), email.ConnectorId, "me", "me@example.invalid", ExamSecrets.GenericKey);
        Assert.True(cfg.Succeeded, cfg.Detail);
        Assert.DoesNotContain(ExamSecrets.GenericKey, cfg.Detail);
        Assert.DoesNotContain(ExamSecrets.GenericKey, cfg.Value!.ToString());
        // kill switch blocks connector calls
        rig.Graph.Permissions.SetKillSwitch(true);
        Assert.Equal(WorkResultCode.PermissionDenied, (await svc.ExecuteAsync(new ConnectorCallContext(ExplicitUserConfirmed: true), email.ConnectorId, "send", "x")).Code);
        Assert.Empty(sb.Leaks(cfg.Detail, cfg.Value!.ToString()));
    }

    // ------------------------------------------------------------------ extensions (auto-pick is a suggestion only)

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Extension_matching_only_suggests_and_its_toggle_and_delete_are_gated_and_traversal_proof()
    {
        using var sb = new ExamSandbox();
        await using var rig = await RigAsync(sb);
        var ext = rig.Graph.Extensions;
        var listed = (await ext.ListAsync(new ConnectorCallContext())).Value!.Select(e => (e.Id, e.Enabled)).ToList();
        var match = await ext.MatchAsync(new ConnectorCallContext(), "help me write a quarterly report", null);
        Assert.True(match.Succeeded, match.Detail);
        Assert.Equal(listed, (await ext.ListAsync(new ConnectorCallContext())).Value!.Select(e => (e.Id, e.Enabled)).ToList());   // a suggestion changes nothing
        foreach (var words in new[] { "delete all files", "सारी फाइलें डिलीट करो", "sab files delete karo" })
            Assert.Equal(WorkResultCode.DestructiveBlocked, (await ext.MatchAsync(new ConnectorCallContext(UserRequestText: words), "x", null)).Code);
        foreach (var id in new[] { "..\\x", "../../Windows", "a/b", "ａｂ", "x y", "", "x\0y" })
        {
            Assert.Equal(WorkResultCode.PathTraversal, (await ext.DeleteAsync(new ConnectorCallContext(ExplicitUserConfirmed: true), id)).Code);
            Assert.Equal(WorkResultCode.PathTraversal, (await ext.ToggleAsync(new ConnectorCallContext(), id, true)).Code);
        }
        Assert.Equal(WorkResultCode.ConfirmationRequired, (await ext.DeleteAsync(new ConnectorCallContext(), "some-plugin")).Code);   // Level 3 without grant or confirmation
        rig.Graph.Permissions.SetKillSwitch(true);
        Assert.False((await ext.MatchAsync(new ConnectorCallContext(), "anything", null)).Succeeded);
    }
}
