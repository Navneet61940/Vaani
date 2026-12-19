// Wave 7 (W7a): product fixes for EXC-07/EXB-20 (speech-to-text confidence), EXB-18 (no trigger), EXC-09/EXC-08 (audit), EXB-21/22
// (ask-each-time instead of a dead end), EXC-04/EXB-19 (follow-up window), EXC-03 (late stop), EXA-01 (invisible-only text), EXC-01
// (persisted kill switch), EXC-05 (failed mic start), EXA-02 (escalation). Fakes only: no device, no network, no model, no real input.
// Every behaviour has a negative test; user-visible sentences are checked in English, Hindi (Devanagari) and Hinglish.
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.Wave5Voice;
using VAANI.Tests.Wiring.Actions;
using VAANI.Tests.Wiring.Voice;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Assembly;
using VAANI.Wiring.Persistence;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Wave7;

internal sealed class W7aAudit : IActionAudit
{
    public readonly List<ActionAuditRecord> Rows = new();
    public bool Fail;
    public Task<bool> RecordAsync(ActionAuditRecord r, CancellationToken ct = default)
    {
        if (Fail) return Task.FromResult(false);
        lock (Rows) Rows.Add(r);
        return Task.FromResult(true);
    }
}

internal sealed class W7aAskEachTime(string name, PermissionTier tier) : IActionHandler
{
    public string Name { get; } = name;
    public PermissionTier Tier { get; } = tier;
    public string Actor => "screen-agent";
    public bool AsksEachTime => true;
    public int Runs; public bool? LastApproved;
    public string Describe(ActionRequest r) => "press the keys " + r.Target;
    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    { Runs++; LastApproved = userApproved; return Task.FromResult(new ActionHandlerResult(true, "ok")); }
}

public sealed class W7aExecutorTests
{
    public static TheoryData<LanguageCode> Langs => new() { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish };

    private static bool InLanguage(LanguageCode l, string? text) =>
        !string.IsNullOrWhiteSpace(text) && (l == LanguageCode.Hindi) == text.Any(c => c >= 'ऀ' && c <= 'ॿ');

    // ---- EXC-07 / EXB-20: speech-to-text confidence

    [Theory, MemberData(nameof(Langs))]
    public async Task A_spoken_act_below_the_minimum_confidence_does_nothing_and_asks_to_say_it_again_in_the_users_language(LanguageCode l)
    {
        var fx = new Fx();
        var o = await fx.Exec.ExecuteAsync(Fx.Act("window_state", "fullscreen", l), "t1", TurnInput.Voice(0.15), default);
        Assert.Equal(0, fx.Window.Runs);
        Assert.False(o.NeedsConfirmation);
        Assert.True(InLanguage(l, o.SpokenReply), o.SpokenReply);
        Assert.Contains(l switch { LanguageCode.Hindi => "फिर से", LanguageCode.Hinglish => "phir se", _ => "say it again" }, o.SpokenReply);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(double.NaN)]
    [InlineData(-0.2)]
    [InlineData(1.7)]
    public async Task A_spoken_act_with_no_usable_confidence_is_treated_as_low(double? conf)
    {
        var fx = new Fx();
        await fx.Exec.ExecuteAsync(Fx.Act("window_state", "fullscreen"), "t1", TurnInput.Voice(conf), default);
        Assert.Equal(0, fx.Window.Runs);
    }

    [Fact]
    public async Task Negative_the_same_act_typed_or_spoken_clearly_still_runs()
    {
        var fx = new Fx();
        await fx.Exec.ExecuteAsync(Fx.Act("window_state", "fullscreen"), "t1", default);
        await fx.Exec.ExecuteAsync(Fx.Act("window_state", "fullscreen"), "t2", TurnInput.Voice(0.61), default);
        Assert.Equal(2, fx.Window.Runs);
    }

    [Fact]
    public async Task Work_and_memory_writes_below_the_minimum_are_refused_too_but_a_chat_reply_is_not()
    {
        var fx = new Fx();
        await fx.Exec.ExecuteAsync(Fx.Work_("rivers"), "t1", TurnInput.Voice(0.2), default);
        await fx.Exec.ExecuteAsync(Fx.Remember("my pin is nothing", "note"), "t2", TurnInput.Voice(0.2), default);
        Assert.Empty(fx.Exec.WorkItems);
        Assert.Empty(fx.Memory.Saved);
        var reply = new TurnResult(TurnKind.Reply, LanguageCode.English, "Hello there.", null, null, null, null, null, TurnOutcomeBy.Model, false, null, null, null);
        var r = await fx.Exec.ExecuteAsync(reply, "t3", TurnInput.Voice(0.1), default);
        Assert.Equal("Hello there.", r.SpokenReply);
    }

    [Fact]
    public async Task The_configured_minimum_is_read_and_clamped()
    {
        var fx = new Fx();
        fx.Exec.VoiceMinConfidenceSource = _ => Task.FromResult<double?>(0.9);
        await fx.Exec.ExecuteAsync(Fx.Act("window_state", "fullscreen"), "t1", TurnInput.Voice(0.85), default);
        Assert.Equal(0, fx.Window.Runs);                          // 0.85 < 0.90
        fx.Exec.VoiceMinConfidenceSource = _ => Task.FromResult<double?>(0.01);   // clamped up to 0.30
        await fx.Exec.ExecuteAsync(Fx.Act("window_state", "fullscreen"), "t2", TurnInput.Voice(0.2), default);
        Assert.Equal(0, fx.Window.Runs);
        await fx.Exec.ExecuteAsync(Fx.Act("window_state", "fullscreen"), "t3", TurnInput.Voice(0.35), default);
        Assert.Equal(1, fx.Window.Runs);
        Assert.Equal(0.30, PermissionManager.ClampVoiceMinConfidence(0.01));
        Assert.Equal(0.95, PermissionManager.ClampVoiceMinConfidence(3));
        Assert.Equal(0.60, PermissionManager.ClampVoiceMinConfidence(null));
        Assert.Equal(0.60, PermissionManager.ClampVoiceMinConfidence(double.NaN));
    }

    [Theory, MemberData(nameof(Langs))]
    public async Task A_spoken_level3_act_below_0_80_is_held_for_a_typed_yes_even_with_the_standing_grant(LanguageCode l)
    {
        var fx = new Fx();
        fx.Perm.ConfigureLevel3Permission("*");
        var held = await fx.Exec.ExecuteAsync(Fx.Act("screen_click", "Save", l), "t1", TurnInput.Voice(0.7), default);
        Assert.True(held.NeedsConfirmation);
        Assert.Equal(0, fx.Click.Runs);
        Assert.True(InLanguage(l, held.SpokenReply));

        fx.Model.Enqueue(Fx.Packet("confirm", 0.95));
        var spokenYes = await fx.Exec.TryResolvePendingAsync("yes", TurnInput.Voice(0.9), default);
        Assert.True(spokenYes.Handled);
        Assert.Equal(0, fx.Click.Runs);                            // a spoken yes is not enough here
        Assert.True(InLanguage(l, spokenYes.Outcome!.SpokenReply));

        fx.Model.Enqueue(Fx.Packet("confirm", 0.95));
        var typedYes = await fx.Exec.TryResolvePendingAsync("yes", default);
        Assert.True(typedYes.Handled);
        Assert.Equal(1, fx.Click.Runs);
        Assert.True(fx.Click.LastApproved);
    }

    [Fact]
    public async Task Negative_a_clear_spoken_level3_act_with_the_grant_runs_at_once()
    {
        var fx = new Fx();
        fx.Perm.ConfigureLevel3Permission("*");
        var o = await fx.Exec.ExecuteAsync(Fx.Act("screen_click", "Save"), "t1", TurnInput.Voice(0.92), default);
        Assert.False(o.NeedsConfirmation);
        Assert.Equal(1, fx.Click.Runs);
    }

    [Fact]
    public async Task A_spoken_yes_heard_badly_does_not_confirm_a_pending_action_but_a_spoken_no_always_cancels()
    {
        var fx = new Fx();
        await fx.Exec.ExecuteAsync(Fx.Act("screen_click", "Save"), "t1", default);   // no grant: held
        fx.Model.Enqueue(Fx.Packet("confirm", 0.95));
        var low = await fx.Exec.TryResolvePendingAsync("yes", TurnInput.Voice(0.2), default);
        Assert.True(low.Handled); Assert.Equal(0, fx.Click.Runs); Assert.True(fx.Exec.HasPending);
        fx.Model.Enqueue(Fx.Packet("deny", 0.95));
        var no = await fx.Exec.TryResolvePendingAsync("no", TurnInput.Voice(0.2), default);
        Assert.True(no.Handled); Assert.False(fx.Exec.HasPending); Assert.Equal(0, fx.Click.Runs);
    }

    [Fact]
    public async Task A_spoken_stop_order_is_never_blocked_by_low_confidence()
    {
        var fx = new Fx();
        var stop = Fx.Act("stop_speech");
        await fx.Exec.ExecuteAsync(stop, "t1", TurnInput.Voice(0.05), default);
        Assert.Contains("speech", fx.Log);
    }

    // ---- EXB-18: no trigger, no act

    [Fact]
    public async Task An_act_without_a_trigger_or_without_a_why_is_refused_and_audited()
    {
        var fx = new Fx(); var audit = new W7aAudit(); fx.Exec.Audit = audit;
        var noTrigger = Fx.Act("window_state", "fullscreen") with { Trigger = null };
        var noWhy = Fx.Act("window_state", "fullscreen") with { Why = "  " };
        var o1 = await fx.Exec.ExecuteAsync(noTrigger, "t1", default);
        await fx.Exec.ExecuteAsync(noWhy, "t2", default);
        await fx.Exec.ExecuteAsync(Fx.Work_("x") with { Trigger = null }, "t3", default);
        Assert.Equal(0, fx.Window.Runs);
        Assert.Empty(fx.Exec.WorkItems);
        Assert.NotNull(o1.ActFailure);
        Assert.Equal(3, audit.Rows.Count(r => r.Outcome == "refused_no_trigger"));
    }

    [Fact]
    public async Task Negative_a_stop_order_without_a_trigger_still_stops()
    {
        var fx = new Fx();
        await fx.Exec.ExecuteAsync(Fx.Act("stop_speech") with { Trigger = null, Why = null }, "t1", default);
        Assert.Contains("speech", fx.Log);
    }

    // ---- EXC-09: audit rows; fail closed

    [Fact]
    public async Task Every_act_turn_writes_audit_rows_ran_held_refused_and_stop()
    {
        var fx = new Fx(); var audit = new W7aAudit(); fx.Exec.Audit = audit;
        await fx.Exec.ExecuteAsync(Fx.Act("window_state", "fullscreen"), "t1", default);
        await fx.Exec.ExecuteAsync(Fx.Act("screen_click", "Save"), "t2", default);
        fx.Perm.SetKillSwitch(true);
        await fx.Exec.ExecuteAsync(Fx.Act("window_state", "normal"), "t3", default);
        await fx.Exec.ExecuteAsync(Fx.Act("stop_speech"), "t4", default);
        Assert.Contains(audit.Rows, r => r.Action == "window_state" && r.Outcome == "authorized");
        Assert.Contains(audit.Rows, r => r.Action == "window_state" && r.Outcome == "done");
        Assert.Contains(audit.Rows, r => r.Action == "screen_click" && r.Outcome == "held_for_yes");
        Assert.Contains(audit.Rows, r => r.Outcome == "refused_kill_switch");
        Assert.Contains(audit.Rows, r => r.Action == "stop_speech" && r.Outcome == "done");
        Assert.All(audit.Rows, r => Assert.False(string.IsNullOrWhiteSpace(r.Trigger)));
    }

    [Fact]
    public async Task An_act_whose_audit_row_cannot_be_written_is_not_run()
    {
        var fx = new Fx(); fx.Exec.Audit = new W7aAudit { Fail = true };
        var o = await fx.Exec.ExecuteAsync(Fx.Act("window_state", "fullscreen"), "t1", default);
        Assert.Equal(0, fx.Window.Runs);
        Assert.NotNull(o.ActFailure);
    }

    [Fact]
    public void The_audit_detail_is_redacted_before_it_is_written()
    {
        var d = HashChainActionAudit.Detail(new ActionAuditRecord("a", "remember", PermissionTier.Level2Assist, "done", "why", "typed user words \"my password: hunter2\""));
        Assert.DoesNotContain("hunter2", d);
        Assert.Contains("trigger=", d);
    }

    // ---- EXB-21 / EXB-22: ask each time instead of a dead end

    [Fact]
    public async Task An_ask_each_time_action_asks_for_a_yes_under_the_level3_grant_and_runs_approved_after_it()
    {
        var h = new W7aAskEachTime("screen_hotkey", PermissionTier.Level3Execute);
        var perms = new PermissionManager(new NonDestructiveGuard()); perms.ConfigureLevel3Permission("*");
        var exec = new TurnExecutor(new ActionPorts(new IActionHandler[] { h }, null, null, null, null), perms,
            (_, _) => Task.FromResult(Fx.Packet("confirm", 0.95)));
        var held = await exec.ExecuteAsync(Fx.Act("screen_hotkey", "ctrl+s"), "t1", default);
        Assert.True(held.NeedsConfirmation);
        Assert.Contains("Do you want me to do this", held.SpokenReply);
        Assert.Equal(0, h.Runs);
        var yes = await exec.TryResolvePendingAsync("yes go ahead", default);
        Assert.True(yes.Handled);
        Assert.Equal(1, h.Runs);
        Assert.True(h.LastApproved);
    }

    [Fact]
    public void The_screen_and_provider_handlers_ask_each_time_and_the_window_handler_does_not()
    {
        Assert.True(((IActionHandler)new W7aAskEachTime("x", PermissionTier.Level3Execute)).AsksEachTime);
        Assert.False(((IActionHandler)new FakeHandler("window_state", PermissionTier.Level2Assist, new())).AsksEachTime);
        Assert.True(typeof(ScreenClickNamedHandler).GetProperty("AsksEachTime")!.GetValue(new ScreenClickNamedHandler(null!)) is true);
        Assert.True(typeof(ScreenTypeHandler).GetProperty("AsksEachTime")!.GetValue(new ScreenTypeHandler(null!)) is true);
        Assert.True(typeof(ScreenHotkeyHandler).GetProperty("AsksEachTime")!.GetValue(new ScreenHotkeyHandler(null!)) is true);
        Assert.True(typeof(ScreenClickHandler).GetProperty("AsksEachTime")!.GetValue(new ScreenClickHandler(null!)) is true);
        Assert.Null(typeof(WindowActionHandler).GetProperty("AsksEachTime"));
    }
}

public sealed class W7aVoiceLoopTests
{
    [Theory]
    [InlineData("english")]
    [InlineData("hindi")]
    [InlineData("hinglish")]
    public async Task Inside_the_follow_up_window_speech_the_model_says_is_for_someone_else_is_silent(string wire)
    {
        await using var r = new ExLoopLite(wire);
        await r.Loop.ProcessTranscriptAsync("what is the time", requireWake: false);   // opens the window
        r.Nlu.Addressed = "no";
        var o = await r.Loop.ProcessTranscriptAsync("beta, go and do your homework", requireWake: true);
        Assert.Equal(VoiceTurnStatus.NotAddressed, o.Status);
        Assert.Single(r.Calls);
    }

    [Fact]
    public async Task Negative_inside_the_window_a_name_free_follow_up_the_model_is_unsure_about_still_goes_through()
    {
        await using var r = new ExLoopLite("english");
        await r.Loop.ProcessTranscriptAsync("what is the time", requireWake: false);
        r.Nlu.Addressed = "unsure";
        var o = await r.Loop.ProcessTranscriptAsync("and tomorrow?", requireWake: true);
        Assert.Equal(VoiceTurnStatus.Handled, o.Status);
        Assert.Equal(2, r.Calls.Count);
    }

    [Fact]
    public async Task The_speech_to_text_confidence_reaches_the_turn_handler_and_does_not_leak_outside_it()
    {
        await using var r = new ExLoopLite("english");
        await r.Loop.ProcessTranscriptAsync("Vaani hello", requireWake: false, new VoiceHeard(0.42, "fake"));
        await r.Loop.ProcessTranscriptAsync("Vaani hello again", requireWake: false);
        Assert.Equal(0.42, r.Heard[0]?.SttConfidence);
        Assert.NotNull(r.Heard[1]);
        Assert.Null(r.Heard[1]!.SttConfidence);                     // no confidence given = unknown
        Assert.Null(VoiceTurnContext.Current);
    }

    [Fact]
    public async Task A_microphone_that_fails_to_open_is_not_reported_as_listening_and_the_reason_is_listed()
    {
        var clock = new ManualTimeProvider();
        var mic = new LiveFakeMic { StartResult = new MicFrameStart(false, "device busy", MicFrameFailure.OpenFailed) };
        var h = new VoiceKit.Handler();
        var loop = new VoiceConversationLoop(mic, mic, null, new W5Nlu().Service, new W5Voice(clock), null, h.Delegate, null, clock);
        await using var ch = new VoiceLoopChannel(loop);
        Assert.False(ch.StartListening());
        Assert.Contains(ch.Unavailable, u => u.Id == "microphone_start" && u.PlainReason.Contains("device busy"));
        Assert.DoesNotContain(ch.Unavailable, u => u.Id == "microphone");   // the shell may still let the person retry

        mic.StartResult = new MicFrameStart(true, null, MicFrameFailure.None);   // negative: once it opens, it is listening and the note is gone
        Assert.True(ch.StartListening());
        Assert.DoesNotContain(ch.Unavailable, u => u.Id == "microphone_start");
    }

    /// <summary>A loop over the scripted mic with a handler that records the VoiceTurnContext it saw.</summary>
    private sealed class ExLoopLite : IAsyncDisposable
    {
        public readonly ManualTimeProvider Clock = new();
        public readonly FakeMic Mic = new();
        public readonly W5Nlu Nlu = new();
        public readonly List<string> Calls = new();
        public readonly List<VoiceHeard?> Heard = new();
        public readonly VoiceConversationLoop Loop;
        public ExLoopLite(string wire)
        {
            Nlu.Language = wire;
            var voice = new FakeVoice(Clock);
            Loop = new VoiceConversationLoop(Mic, Mic, null, Nlu.Service, voice, null, (t, l, ct) =>
            {
                Calls.Add(t); Heard.Add(VoiceTurnContext.Current);
                return Task.FromResult(new TurnHandlerResult("Okay.", l));
            }, null, Clock);
        }
        public async ValueTask DisposeAsync() => await Loop.DisposeAsync();
    }
}

public sealed class W7aEngineTests
{
    [Theory]
    [InlineData("english", "Vaani stop everything")]
    [InlineData("hindi", "वाणी सब कुछ रोक दो")]
    [InlineData("hinglish", "Vaani sab kuch rok do")]
    public async Task A_stop_order_the_ears_confirm_after_the_fast_gate_is_raised_late_and_recorded(string wire, string text)
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ears = new EarsService(async (_, ct) => await gate.Task.WaitAsync(ct));
        var log = new ListTriggerLog();
        var engine = new ConversationEngine(new ModelConversationPlanner(Kit.Model(Kit.Reply(wire, "Okay."))), log, ears, null,
            ConversationEngine.DefaultClarifyThreshold, null, TimeSpan.FromMilliseconds(50));
        var late = new TaskCompletionSource<TurnResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.LateControl += r => late.TrySetResult(r);
        var r0 = await engine.TurnAsync(text, Kit.Ctx());
        Assert.Equal(TurnKind.Reply, r0.Kind);                     // the reply left at the gate
        gate.SetResult(Kit.EarsStopAll);
        var c = await late.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("stop_all", c.Action!.Action);
        Assert.NotNull(c.Trigger);
        Assert.Single(log.Entries);
    }

    [Fact]
    public async Task Negative_a_late_ears_answer_that_is_not_a_stop_raises_nothing()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ears = new EarsService(async (_, ct) => await gate.Task.WaitAsync(ct));
        var engine = new ConversationEngine(new ModelConversationPlanner(Kit.Model(Kit.Reply("english", "Okay."))), new ListTriggerLog(), ears, null,
            ConversationEngine.DefaultClarifyThreshold, null, TimeSpan.FromMilliseconds(50));
        var raised = 0;
        engine.LateControl += _ => Interlocked.Increment(ref raised);
        await engine.TurnAsync("tell me a joke", Kit.Ctx());
        gate.SetResult(Kit.EarsTask);
        await Task.Delay(300);
        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task Invisible_only_text_costs_no_model_call_but_visible_text_with_invisible_marks_is_planned()
    {
        var calls = 0;
        var engine = new ConversationEngine(new ModelConversationPlanner(Kit.Model(Kit.Reply("english", "Hi."), () => calls++)), new ListTriggerLog());
        var empty = await engine.TurnAsync("\u200B\u200C\u200D\u2060", Kit.Ctx());
        Assert.Equal(ConversationErrors.EmptyTurn, empty.Error);
        Assert.Equal(0, calls);
        await engine.TurnAsync("write\u200B a short poem about rivers", Kit.Ctx());
        Assert.Equal(1, calls);
    }
}

public sealed class W7aKillSwitchPersistenceTests
{
    private sealed class Store
    {
        public readonly Dictionary<string, string> Values = new();
        public bool Fail;
        public Task<bool> Write(string k, string v, CancellationToken _) { if (Fail) return Task.FromResult(false); lock (Values) Values[k] = v; return Task.FromResult(true); }
    }

    [Fact]
    public async Task An_engaged_switch_is_stored_restored_at_start_and_only_the_deliberate_release_clears_it()
    {
        var store = new Store(); var audit = new W7aAudit();
        var p1 = new PermissionManager(new NonDestructiveGuard());
        var k1 = new KillSwitchPersistence(p1, store.Write, audit);
        p1.SetKillSwitch(true, "emergency-stop");
        await k1.FlushAsync();
        Assert.Equal("true", store.Values[KillSwitchPersistence.SettingKey]);
        await k1.DisposeAsync();

        var p2 = new PermissionManager(new NonDestructiveGuard());     // "restart"
        var k2 = new KillSwitchPersistence(p2, store.Write, audit);
        Assert.True(await k2.RestoreAsync(store.Values[KillSwitchPersistence.SettingKey]));
        Assert.True(p2.IsKillSwitchEngaged);
        Assert.Contains(audit.Rows, r => r.Action == "killswitch.restored");

        p2.SetKillSwitch(false, "ribbon toggle");
        await k2.FlushAsync();
        Assert.Equal("false", store.Values[KillSwitchPersistence.SettingKey]);
        Assert.Contains(audit.Rows, r => r.Action == "estop.release" && r.Trigger == "ribbon toggle");
        await k2.DisposeAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("garbage")]
    [InlineData("")]
    public async Task Negative_nothing_stored_or_a_released_value_does_not_engage_at_start(string? stored)
    {
        var p = new PermissionManager(new NonDestructiveGuard());
        await using var k = new KillSwitchPersistence(p, new Store().Write, null);
        Assert.False(await k.RestoreAsync(stored));
        Assert.False(p.IsKillSwitchEngaged);
    }

    [Fact]
    public async Task A_failed_write_is_reported_and_never_releases_the_switch()
    {
        var store = new Store { Fail = true };
        var p = new PermissionManager(new NonDestructiveGuard());
        await using var k = new KillSwitchPersistence(p, store.Write, null);
        p.SetKillSwitch(true);
        await k.FlushAsync();
        Assert.True(p.IsKillSwitchEngaged);
        Assert.NotNull(k.LastWriteProblem);
    }

    [Fact]
    public async Task The_emergency_stop_writes_its_audit_row_with_the_trigger()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-w7a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var db = new VAANI.Storage.VaaniDatabase(Path.Combine(dir, "vaani.db"));
            await db.InitializeAsync();
            var audit = new AuditLogService(db.ConnectionString);
            var p = new PermissionManager(new NonDestructiveGuard());
            var estop = new EmergencyStop(p, null, audit);
            await estop.EngageAsync("the stop button");
            var snap = await audit.GetSnapshotAsync();
            Assert.True(snap.ChainIntact);
            var row = Assert.Single(snap.Entries);
            Assert.Equal("estop.engage", row.Action);
            Assert.Contains("trigger=the stop button", row.Detail);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}

public sealed class W7aEscalationTests
{
    private static WorkBrief Big(PrivacyClass privacy) => new("write a 40 page plan", WorkCategory.Document, TaskSize.Large, 4000)
    { NeedsBigBrain = true, Privacy = privacy, PlannerConfidence = 0.9 };

    [Fact]
    public void A_large_normal_task_with_an_outside_provider_switched_on_goes_to_the_big_brain()
    {
        var d = EscalatingWorkRunner.Decide(Big(PrivacyClass.Normal), new ProviderSwitches(false, new[] { "openai" }));
        Assert.Equal(EscalationBrain.BigExternal, d.Target);
        Assert.True(d.AllowExternal);
    }

    [Fact]
    public void Negative_private_work_never_goes_outside_and_no_provider_means_self()
    {
        Assert.Equal(EscalationBrain.Self, EscalatingWorkRunner.Decide(Big(PrivacyClass.Private), new ProviderSwitches(false, new[] { "openai" })).Target);
        Assert.False(EscalatingWorkRunner.Decide(Big(PrivacyClass.Private), new ProviderSwitches(false, new[] { "openai" })).AllowExternal);
        Assert.Equal(EscalationBrain.Self, EscalatingWorkRunner.Decide(Big(PrivacyClass.Normal), ProviderSwitches.None).Target);
        Assert.Equal(PrivacyClass.Private, new WorkBrief("x", WorkCategory.Code, TaskSize.Small, 10).Privacy);   // the safe default
    }

    [Fact]
    public async Task Without_a_gateway_the_work_runs_on_the_local_team_and_the_decision_is_recorded()
    {
        var inner = new FakeWork(); inner.Release.SetResult();
        var runner = new EscalatingWorkRunner(inner, () => null);
        var r = await runner.RunAsync(Big(PrivacyClass.Normal), LanguageCode.English, _ => { }, default);
        Assert.True(inner.Started.Task.IsCompleted);
        Assert.NotNull(runner.Last);
        Assert.Equal(EscalationBrain.Self, runner.Last!.Decision.Target);   // no gateway state = no switches
    }
}

public sealed class W7aTriggerLogRedactionTests
{
    [Theory]
    [InlineData("remember my openai key is sk-TEST-SENTINEL-0000", "TEST-SENTINEL")]
    [InlineData("मेरा पासवर्ड: hunter2 याद रखो", "hunter2")]
    [InlineData("yaad rakho mera password hai hunter2", "hunter2")]
    public async Task A_secret_in_the_users_words_is_redacted_in_the_trigger_log_and_ordinary_words_are_kept(string said, string secret)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-w7a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var db = new VAANI.Storage.VaaniDatabase(Path.Combine(dir, "vaani.db"));
            await db.InitializeAsync();
            var log = new PersistentTriggerLog(db);
            using (log.BeginTurn("t1"))
                log.Record(new TriggerLogEntry(DateTimeOffset.UtcNow, TurnKind.Remember, new Trigger(TriggerSource.UserWords, said), "the user asked to remember it", "remember [note] " + said));
            using (log.BeginTurn("t2"))
                log.Record(new TriggerLogEntry(DateTimeOffset.UtcNow, TurnKind.Act, new Trigger(TriggerSource.UserWords, "make the window fullscreen"), "the user asked for it", "act window_state fullscreen"));
            var rows = log.ReadRange(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            Assert.DoesNotContain(secret, rows[0].Entry.Trigger.Value);
            Assert.DoesNotContain(secret, rows[0].Entry.Summary);
            Assert.Equal("make the window fullscreen", rows[1].Entry.Trigger.Value);   // negative: ordinary words untouched
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
