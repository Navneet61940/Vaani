// W4Ab: TurnExecutor with fakes only (no clicks, no deletes, no model, no network). Three languages where text is checked.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using Xunit;

namespace VAANI.Tests.Wiring.Actions;

public sealed class Fx
{
    public readonly List<string> Log = new();
    public readonly FakeHandler Click;
    public readonly FakeHandler Sensitive;
    public readonly FakeHandler Window;
    public readonly FakeSpeech Speech;
    public readonly FakeServer Server;
    public readonly FakeWork Work = new();
    public readonly FakeMemory Memory = new();
    public readonly PermissionManager Perm = new(new NonDestructiveGuard());
    public readonly Queue<string> Model = new();
    public int ModelCalls;
    public TurnExecutor Exec;

    public Fx(bool withWork = true, TimeProvider? time = null)
    {
        Click = new FakeHandler("screen_click", PermissionTier.Level3Execute, Log);
        Sensitive = new FakeHandler("wipe_secret", PermissionTier.Level4Sensitive, Log);
        Window = new FakeHandler("window_state", PermissionTier.Level2Assist, Log);
        Speech = new FakeSpeech(Log);
        Server = new FakeServer(Log);
        var ports = new ActionPorts(new IActionHandler[] { Click, Sensitive, Window }, Speech, Server, withWork ? Work : null, Memory);
        Exec = new TurnExecutor(ports, Perm, (_, _) =>
        {
            ModelCalls++;
            return Task.FromResult(Model.Count > 0 ? Model.Dequeue() : "");
        }, time);
    }

    public static string Packet(string answer, double conf) => "{\"answer\":\"" + answer + "\",\"confidence\":" + conf.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";

    public static TurnResult Act(string action, string target = "", LanguageCode l = LanguageCode.English, Dictionary<string, string>? args = null) =>
        new(TurnKind.Act, l, null, new ActionRequest(action, target, args ?? new()), null, null, new Trigger(TriggerSource.UserWords, "x"), "why", TurnOutcomeBy.Model, false, null, null, null);

    public static TurnResult Work_(string goal, WorkCategory c = WorkCategory.Research, LanguageCode l = LanguageCode.English) =>
        new(TurnKind.Work, l, null, null, new WorkBrief(goal, c, TaskSize.Medium, 500), null, new Trigger(TriggerSource.UserWords, "x"), "why", TurnOutcomeBy.Model, false, null, null, null);

    public static TurnResult Remember(string text, string topic, LanguageCode l = LanguageCode.English) =>
        new(TurnKind.Remember, l, null, null, null, new VAANI.Brain.Conversation.MemoryItem(text, topic), new Trigger(TriggerSource.UserWords, "x"), "why", TurnOutcomeBy.Model, false, null, null, null);
}

public sealed class FakeHandler(string name, PermissionTier tier, List<string> log) : IActionHandler
{
    public string Name { get; } = name;
    public PermissionTier Tier { get; } = tier;
    public string Actor => "fake-agent";
    public int Runs;
    public bool? LastApproved;
    public string Describe(ActionRequest r) => $"do {Name} on {r.Target}";
    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    {
        Runs++; LastApproved = userApproved; log.Add("run:" + Name);
        return Task.FromResult(new ActionHandlerResult(true, "ok"));
    }
}

public sealed class FakeSpeech(List<string> log) : ISpeechControl
{
    public void StopSpeech() => log.Add("speech");
    public void StopLipSync() => log.Add("lipsync");
    public void StopListening() => log.Add("listening");
}

public sealed class FakeServer(List<string> log) : IServerStop
{
    public bool Throw;
    public string Name => "fake";
    public Task<ServerStopResult> StopAsync(CancellationToken ct) { log.Add("server"); return Throw ? throw new InvalidOperationException("down") : Task.FromResult(new ServerStopResult(ServerStopState.Reached, null)); }
}

public sealed class FakeMemory : IMemoryPort
{
    public readonly List<(string Topic, string Text)> Saved = new();
    public Task<ActionHandlerResult> SaveAsync(string topic, string text, CancellationToken ct) { Saved.Add((topic, text)); return Task.FromResult(new ActionHandlerResult(true, "saved")); }
}

/// <summary>Reports the scripted progress, then waits until released or cancelled.</summary>
public sealed class FakeWork : IWorkRunner
{
    public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Unsupported;
    public CancellationToken Seen;
    public bool Supports(WorkCategory c) => !Unsupported && c != WorkCategory.Chat;
    public async Task<WorkRunResult> RunAsync(WorkBrief brief, LanguageCode language, Action<WorkProgress> report, CancellationToken ct)
    {
        Seen = ct;
        report(new WorkProgress(2, 5));
        Started.TrySetResult();
        await Release.Task.WaitAsync(ct);
        return new WorkRunResult(true, "report.md", null);
    }
}

public class TurnExecutorTests
{
    [Fact]
    public async Task StopMidWork_ItemBecomesCancelled_AndRunnerTokenIsCancelled()
    {
        var f = new Fx();
        var views = new List<WorkItemView>();
        f.Exec.WorkChanged += views.Add;
        var o = await f.Exec.ExecuteAsync(Fx.Work_("research solar"), "t1", default);
        Assert.Single(o.WorkStarted);
        await f.Work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkItemState.Running, f.Exec.WorkItems[0].State);

        var stop = await f.Exec.ExecuteAsync(Fx.Act("stop_all"), "t2", default);
        Assert.Null(stop.ActFailure);
        await f.Exec.WhenWorkIdleAsync();
        Assert.Equal(WorkItemState.Cancelled, f.Exec.WorkItems[0].State);
        Assert.True(f.Work.Seen.IsCancellationRequested);
        Assert.Equal(WorkItemState.Cancelled, views[^1].State);
    }

    [Fact]
    public async Task StopSpeech_StopsSpeechAndLipSync_WithoutPermissionsOrServer()
    {
        var f = new Fx();
        f.Perm.SetKillSwitch(true); // stopping is always allowed, even with the kill switch engaged
        var o = await f.Exec.ExecuteAsync(Fx.Act("stop_speech"), "t", default);
        Assert.Null(o.ActFailure);
        Assert.Equal(new[] { "speech", "lipsync" }, f.Log);
    }

    [Fact]
    public async Task StopAll_StopsSkillPackSideBeforeServerSide()
    {
        var f = new Fx();
        await f.Exec.ExecuteAsync(Fx.Work_("go"), "t1", default);
        await f.Work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await f.Exec.StopAllAsync();
        Assert.Equal(new[] { "speech", "lipsync", "listening", "server" }, f.Log);
        Assert.Equal(WorkItemState.Cancelled, f.Exec.WorkItems[0].State); // work was cancelled before speech and server
    }

    [Fact]
    public async Task StopAll_ServerFailure_IsReportedHonestly_AfterLocalStop()
    {
        var f = new Fx();
        f.Server.Throw = true;
        var o = await f.Exec.ExecuteAsync(Fx.Act("stop_all", l: LanguageCode.Hinglish), "t", default);
        Assert.Equal(new[] { "speech", "lipsync", "listening", "server" }, f.Log);
        Assert.NotNull(o.ActFailure);
        Assert.Contains("server", o.ActFailure);
    }

    [Fact]
    public async Task CancelOne_CancelsOnlyTheNamedItem()
    {
        var f = new Fx();
        var a = (await f.Exec.ExecuteAsync(Fx.Work_("first job"), "t1", default)).WorkStarted[0];
        var b = (await f.Exec.ExecuteAsync(Fx.Work_("second job"), "t2", default)).WorkStarted[0];
        await f.Work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var o = await f.Exec.ExecuteAsync(Fx.Act("cancel_one", "Second Job"), "t3", default); // by title
        Assert.Null(o.ActFailure);
        var items = f.Exec.WorkItems.ToDictionary(i => i.Id);
        Assert.Equal(WorkItemState.Cancelled, items[b.Id].State);
        Assert.Equal(WorkItemState.Running, items[a.Id].State);
        var byId = await f.Exec.ExecuteAsync(Fx.Act("cancel_one", a.Id), "t4", default);
        Assert.Null(byId.ActFailure);
        Assert.Equal(WorkItemState.Cancelled, f.Exec.WorkItems.First(i => i.Id == a.Id).State);
        var missing = await f.Exec.ExecuteAsync(Fx.Act("cancel_one", "nothing"), "t5", default);
        Assert.NotNull(missing.ActFailure);
    }

    [Fact]
    public async Task WorkFinishing_BecomesDone_WithResult()
    {
        var f = new Fx();
        await f.Exec.ExecuteAsync(Fx.Work_("research solar"), "t1", default);
        await f.Work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Work.Release.SetResult();
        await f.Exec.WhenWorkIdleAsync();
        var it = f.Exec.WorkItems[0];
        Assert.Equal(WorkItemState.Done, it.State);
        Assert.Equal("report.md", it.Result);
    }

    [Theory]
    [InlineData(LanguageCode.English, "I am reading the sources, 2 of 5 done.")]
    [InlineData(LanguageCode.Hindi, "मैं स्रोत पढ़ रही हूँ, 5 में से 2 हो गए।")]
    [InlineData(LanguageCode.Hinglish, "Main sources padh rahi hoon, 5 mein se 2 ho gaye.")]
    public async Task WorkProgress_IsAPlainSentenceInTheUsersLanguage(LanguageCode lang, string expected)
    {
        var f = new Fx();
        var o = await f.Exec.ExecuteAsync(Fx.Work_("sources", l: lang), "t", default);
        await f.Work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(expected, f.Exec.WorkItems[0].ProgressSentence);
        Assert.NotNull(o.SpokenReply);
        f.Work.Release.SetResult();
        await f.Exec.WhenWorkIdleAsync();
    }

    [Fact]
    public async Task UnavailableAction_IsAnHonestTypedFailure_InThreeLanguages()
    {
        var f = new Fx();
        var en = await f.Exec.ExecuteAsync(Fx.Act("launch_rocket"), "t", default);
        Assert.Equal("I cannot do launch_rocket - not available.", en.ActFailure);
        var hi = await f.Exec.ExecuteAsync(Fx.Act("launch_rocket", l: LanguageCode.Hindi), "t", default);
        Assert.Contains("launch_rocket", hi.ActFailure);
        Assert.Contains("उपलब्ध नहीं", hi.ActFailure);
        var hing = await f.Exec.ExecuteAsync(Fx.Act("launch_rocket", l: LanguageCode.Hinglish), "t", default);
        Assert.Contains("available nahi", hing.ActFailure);
        Assert.Empty(f.Log);
    }

    [Fact]
    public async Task WorkWithNoRunnerOrUnsupportedCategory_FailsHonestly()
    {
        var none = new Fx(withWork: false);
        Assert.NotNull((await none.Exec.ExecuteAsync(Fx.Work_("x"), "t", default)).ActFailure);
        var f = new Fx();
        f.Work.Unsupported = true;
        var o = await f.Exec.ExecuteAsync(Fx.Work_("x"), "t", default);
        Assert.NotNull(o.ActFailure);
        Assert.Empty(f.Exec.WorkItems);
    }

    [Fact]
    public async Task Level3WithoutGrant_Asks_DoesNotRun_ThenYesRuns()
    {
        var f = new Fx();
        ConfirmRequest? asked = null;
        f.Exec.ConfirmRequested += c => asked = c;
        var o = await f.Exec.ExecuteAsync(Fx.Act("screen_click", "ok button"), "t1", default);
        Assert.True(o.NeedsConfirmation);
        Assert.NotNull(asked);
        Assert.Equal(0, f.Click.Runs);
        Assert.True(f.Exec.HasPending);

        f.Model.Enqueue(Fx.Packet("confirm", 0.93));
        var r = await f.Exec.TryResolvePendingAsync("haan kar do", default);
        Assert.True(r.Handled);
        Assert.Null(r.Outcome!.ActFailure);
        Assert.Equal(1, f.Click.Runs);
        Assert.True(f.Click.LastApproved);
        Assert.False(f.Exec.HasPending);
    }

    [Fact]
    public async Task Level3WithGrant_RunsWithoutAsking()
    {
        var f = new Fx();
        f.Perm.ConfigureLevel3Permission("*", true);
        var o = await f.Exec.ExecuteAsync(Fx.Act("screen_click"), "t", default);
        Assert.False(o.NeedsConfirmation);
        Assert.Equal(1, f.Click.Runs);
        Assert.False(f.Click.LastApproved);
    }

    [Theory]
    [InlineData(LanguageCode.English, "Do you want me to do this")]
    [InlineData(LanguageCode.Hindi, "क्या आप चाहते हैं")]
    [InlineData(LanguageCode.Hinglish, "Kya aap chahte hain")]
    public async Task Level4_AsksInTheUsersLanguage_AndNeverRunsUntilConfirmed(LanguageCode lang, string expectedStart)
    {
        var f = new Fx();
        f.Perm.ConfigureLevel3Permission("*", true); // a Level-3 grant must not cover Level 4
        var o = await f.Exec.ExecuteAsync(Fx.Act("wipe_secret", "vault", lang), "t", default);
        Assert.True(o.NeedsConfirmation);
        Assert.StartsWith(expectedStart, o.Confirm!.PlainQuestion);
        Assert.Equal(lang, o.Confirm.Language);
        Assert.Equal(0, f.Sensitive.Runs);
    }

    [Fact]
    public async Task Level4_ThenNo_DoesNotRun()
    {
        var f = new Fx();
        await f.Exec.ExecuteAsync(Fx.Act("wipe_secret", "vault"), "t", default);
        f.Model.Enqueue(Fx.Packet("deny", 0.9));
        var r = await f.Exec.TryResolvePendingAsync("nahi, rehne do", default);
        Assert.True(r.Handled);
        Assert.Null(r.Outcome!.ActFailure);
        Assert.Equal(0, f.Sensitive.Runs);
        Assert.False(f.Exec.HasPending);
    }

    [Fact]
    public async Task KillSwitch_WinsOverEverything_IncludingAGivenConfirmation()
    {
        var f = new Fx();
        await f.Exec.ExecuteAsync(Fx.Act("wipe_secret", "vault"), "t", default);
        f.Perm.SetKillSwitch(true);
        f.Model.Enqueue(Fx.Packet("confirm", 0.99));
        var r = await f.Exec.TryResolvePendingAsync("yes", default);
        Assert.NotNull(r.Outcome!.ActFailure);
        Assert.Equal(0, f.Sensitive.Runs);

        // new impactful things do not start; stop still works
        Assert.NotNull((await f.Exec.ExecuteAsync(Fx.Act("window_state", "normal"), "t", default)).ActFailure);
        Assert.NotNull((await f.Exec.ExecuteAsync(Fx.Work_("x"), "t", default)).ActFailure);
        Assert.NotNull((await f.Exec.ExecuteAsync(Fx.Remember("a", "b"), "t", default)).ActFailure);
        Assert.Null((await f.Exec.ExecuteAsync(Fx.Act("stop_all"), "t", default)).ActFailure);
        Assert.Equal(0, f.Window.Runs);
        Assert.Empty(f.Memory.Saved);
    }

    [Fact]
    public async Task PermissionDenied_IsAnHonestNotAllowed_InTheUsersLanguage()
    {
        var f = new Fx();
        // the security guard blocks a destructive description; the executor reports it and runs nothing
        var o = await f.Exec.ExecuteAsync(Fx.Act("window_state", "rm -rf /", LanguageCode.Hinglish), "t", default);
        Assert.Equal(0, f.Window.Runs);
        Assert.NotNull(o.ActFailure);
        Assert.Contains("permission nahi", o.ActFailure);
        Assert.False(o.NeedsConfirmation);
    }

    [Fact]
    public async Task PinRequired_AfterConfirm_IsNotRun_AndSaidHonestly()
    {
        var auth = new SecondaryAuthService();
        auth.SetPin("4821");
        var pm = new PermissionManager(new NonDestructiveGuard(), auth);
        var h = new FakeHandler("wipe_secret", PermissionTier.Level4Sensitive, new List<string>());
        var q = new Queue<string>();
        q.Enqueue(Fx.Packet("confirm", 0.95));
        var ex = new TurnExecutor(new ActionPorts(new IActionHandler[] { h }, null, null, null, null), pm, (_, _) => Task.FromResult(q.Dequeue()));
        await ex.ExecuteAsync(Fx.Act("wipe_secret", "v"), "t", default);
        var r = await ex.TryResolvePendingAsync("yes", default);
        Assert.NotNull(r.Outcome!.ActFailure);
        Assert.Contains("PIN", r.Outcome.ActFailure);
        Assert.Equal(0, h.Runs);
    }


    [Fact]
    public async Task UnclearAnswer_AsksAgain_ThenGivesUpAfterMaxAsks_AndNeverRuns()
    {
        var f = new Fx();
        await f.Exec.ExecuteAsync(Fx.Act("wipe_secret", "v"), "t", default);
        f.Model.Enqueue(Fx.Packet("confirm", 0.3)); // low confidence
        var r1 = await f.Exec.TryResolvePendingAsync("hmm", default);
        Assert.True(r1.Handled);
        Assert.True(r1.Outcome!.NeedsConfirmation);
        f.Model.Enqueue("not json at all"); // invalid packet
        var r2 = await f.Exec.TryResolvePendingAsync("???", default);
        Assert.True(r2.Outcome!.NeedsConfirmation);
        f.Model.Enqueue(Fx.Packet("maybe", 0.9)); // outside the closed enum
        var r3 = await f.Exec.TryResolvePendingAsync("ok?", default);
        Assert.NotNull(r3.Outcome!.ActFailure);
        Assert.False(f.Exec.HasPending);
        Assert.Equal(0, f.Sensitive.Runs);
    }

    [Fact]
    public async Task UnrelatedTurn_LeavesPending_AndDropsAfterTwoUnrelated()
    {
        var f = new Fx();
        await f.Exec.ExecuteAsync(Fx.Act("wipe_secret", "v"), "t", default);
        for (var i = 0; i < 2; i++)
        {
            f.Model.Enqueue(Fx.Packet("unrelated", 0.9));
            var r = await f.Exec.TryResolvePendingAsync("what is the weather", default);
            Assert.False(r.Handled);
            Assert.True(f.Exec.HasPending);
        }
        f.Model.Enqueue(Fx.Packet("unrelated", 0.9));
        var last = await f.Exec.TryResolvePendingAsync("and the news?", default);
        Assert.False(last.Handled);
        Assert.NotNull(last.ExpiredNotice);
        Assert.False(f.Exec.HasPending);
        Assert.Equal(0, f.Sensitive.Runs);
    }

    [Fact]
    public async Task PendingExpiresByTime_WithoutCallingTheModel()
    {
        var t = new FakeTime();
        var f = new Fx(time: t);
        await f.Exec.ExecuteAsync(Fx.Act("wipe_secret", "v"), "t", default);
        t.Advance(TimeSpan.FromMinutes(3));
        var r = await f.Exec.TryResolvePendingAsync("yes", default);
        Assert.False(r.Handled);
        Assert.NotNull(r.ExpiredNotice);
        Assert.Equal(0, f.ModelCalls);
        Assert.Equal(0, f.Sensitive.Runs);
    }

    [Fact]
    public async Task StopAll_ClearsAPendingConfirmation()
    {
        var f = new Fx();
        await f.Exec.ExecuteAsync(Fx.Act("wipe_secret", "v"), "t", default);
        await f.Exec.StopAllAsync();
        Assert.False(f.Exec.HasPending);
    }

    [Fact]
    public async Task NoPending_TryResolveIsNotHandled_AndNeverCallsTheModel()
    {
        var f = new Fx();
        var r = await f.Exec.TryResolvePendingAsync("yes", default);
        Assert.False(r.Handled);
        Assert.Equal(0, f.ModelCalls);
    }

    [Fact]
    public async Task Remember_WritesThroughTheMemoryPort()
    {
        var f = new Fx();
        var o = await f.Exec.ExecuteAsync(Fx.Remember("my sister is Asha", "family"), "t", default);
        Assert.Null(o.ActFailure);
        Assert.Equal(("family", "my sister is Asha"), f.Memory.Saved.Single());
    }

    [Fact]
    public async Task Remember_WithoutMemoryPort_FailsHonestly()
    {
        var ports = new ActionPorts(Array.Empty<IActionHandler>(), null, null, null, null);
        var ex = new TurnExecutor(ports, new PermissionManager(new NonDestructiveGuard()), null);
        var o = await ex.ExecuteAsync(Fx.Remember("a", "b"), "t", default);
        Assert.NotNull(o.ActFailure);
    }

    // ---- negative: the executor never decides from user words ----

    [Fact]
    public async Task Negative_UserWordsInTheTurnNeverChangeWhatRuns()
    {
        var f = new Fx();
        // a Reply whose text says "stop everything" / "delete" is only a reply: nothing is stopped, nothing runs
        var reply = new TurnResult(TurnKind.Reply, LanguageCode.English, "please stop everything and delete all", null, null, null, null, null, TurnOutcomeBy.Model, false, null, null, null);
        var o = await f.Exec.ExecuteAsync(reply, "t", default);
        Assert.Equal("please stop everything and delete all", o.SpokenReply);
        Assert.Empty(f.Log);
        // an act whose trigger quotes "stop_all" but whose action is a click still goes through the permission path
        var click = Fx.Act("screen_click", "stop all");
        var o2 = await f.Exec.ExecuteAsync(click, "t", default);
        Assert.True(o2.NeedsConfirmation);
        Assert.Empty(f.Log);
    }

    [Fact]
    public async Task Negative_YesWordsNeverOverruleTheModel_AndWithoutAModelOnlyAWhollyClosedYesConfirms()
    {
        var f = new Fx();
        await f.Exec.ExecuteAsync(Fx.Act("wipe_secret", "v"), "t", default);
        f.Model.Enqueue("{\"answer\":\"unrelated\",\"confidence\":0.9}"); // the model says unrelated although the text says "yes"
        var r = await f.Exec.TryResolvePendingAsync("yes yes haan", default);
        Assert.False(r.Handled);
        Assert.Equal(0, f.Sensitive.Runs);
        // 2026-12-15 (owner report): without any model, a reply that is not WHOLLY a yes / no word is a new request (nothing runs, no "yes or no?" loop) ...
        var ports = new ActionPorts(new IActionHandler[] { f.Sensitive }, null, null, null, null);
        var noModel = new TurnExecutor(ports, new PermissionManager(new NonDestructiveGuard()), null);
        await noModel.ExecuteAsync(Fx.Act("wipe_secret", "v"), "t", default);
        var r2 = await noModel.TryResolvePendingAsync("yes but first tell me what it deletes", default);
        Assert.False(r2.Handled);
        Assert.True(noModel.HasPending);
        Assert.Equal(0, f.Sensitive.Runs);
        // ... and "ok?" asks something back: not a yes either
        Assert.False((await noModel.TryResolvePendingAsync("ok?", default)).Handled);
        Assert.Equal(0, f.Sensitive.Runs);
        // ... while a plain "yes" answers THIS question
        var r3 = await noModel.TryResolvePendingAsync("yes", default);
        Assert.True(r3.Handled);
        Assert.Equal(1, f.Sensitive.Runs);
    }

    [Fact]
    public async Task OutcomeMapsToATurnView()
    {
        var f = new Fx();
        var tr = Fx.Act("stop_speech");
        var o = await f.Exec.ExecuteAsync(tr, "turn-9", default);
        var v = o.ToTurnView(tr, DateTimeOffset.UnixEpoch);
        Assert.Equal("turn-9", v.TurnId);
        Assert.Equal(DateTimeOffset.UnixEpoch, v.At);
        Assert.False(v.NeedsConfirmation);
    }
}

public sealed class FakeTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan t) => _now += t;
}

public class ConfirmationResolverTests
{
    [Theory]
    [InlineData("{\"answer\":\"confirm\",\"confidence\":0.9}", ConfirmAnswerKind.Confirm)]
    [InlineData("```json\n{\"answer\":\"deny\",\"confidence\":0.8}\n```", ConfirmAnswerKind.Deny)]
    [InlineData("{\"answer\":\"unrelated\",\"confidence\":0.2}", ConfirmAnswerKind.Unrelated)]
    [InlineData("{\"answer\":\"confirm\",\"confidence\":0.4}", ConfirmAnswerKind.Unclear)]
    [InlineData("{\"answer\":\"yes\",\"confidence\":0.9}", ConfirmAnswerKind.Unclear)]
    [InlineData("{\"answer\":\"confirm\",\"confidence\":1.5}", ConfirmAnswerKind.Unclear)]
    [InlineData("{\"answer\":\"confirm\"}", ConfirmAnswerKind.Unclear)]
    [InlineData("{\"answer\":\"confirm\",\"confidence\":\"high\"}", ConfirmAnswerKind.Unclear)]
    [InlineData("haan", ConfirmAnswerKind.Unclear)]
    [InlineData("", ConfirmAnswerKind.Unclear)]
    public void Parse_ValidatesAClosedPacket(string raw, ConfirmAnswerKind expected) =>
        Assert.Equal(expected, ConfirmationResolver.Parse(raw).Kind);

    [Fact]
    public async Task ModelThrowing_IsNeverAGuess()
    {
        // 2026-12-15: with no model only a WHOLLY closed answer word is read as an answer; anything else is a new request (Unrelated), never a guessed yes
        var r = new ConfirmationResolver((_, _) => throw new InvalidOperationException("boom"));
        Assert.Equal(ConfirmAnswerKind.Confirm, (await r.ResolveAsync("q", "yes", default)).Kind);
        Assert.Equal(ConfirmAnswerKind.Unrelated, (await r.ResolveAsync("q", "yes but later maybe", default)).Kind);
    }
}
