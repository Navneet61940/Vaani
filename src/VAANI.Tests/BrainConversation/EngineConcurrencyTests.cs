// W4Ac: ears and planner run concurrently in ConversationEngine.TurnAsync. Scripted slow / gated fakes, short real delays, three languages.
using System.Diagnostics;
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests.BrainConversation;

public class EngineConcurrencyTests
{
    public static TheoryData<LanguageCode, string, string> Requests => new()
    {
        { LanguageCode.English, "english", "open notepad for me" },
        { LanguageCode.Hindi, "hindi", "मेरे लिए नोटपैड खोलो" },
        { LanguageCode.Hinglish, "hinglish", "abhi mere liye notepad kholo" },
    };

    /// <summary>Ears whose model waits on a gate (or forever) and records whether its token was cancelled.</summary>
    private sealed class GatedEars
    {
        public readonly TaskCompletionSource<string> Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Cancelled;
        public volatile int Calls; public volatile bool Ended;
        public EarsService Service => new(async (_, ct) =>
        {
            Calls++;
            try { return await Gate.Task.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            finally { Ended = true; }
        });
    }

    private static ScriptedPlanner Immediate(string answer) => new((t, c, ct) => new ModelConversationPlanner(Kit.Model(answer)).PlanAsync(t, c, ct));

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Ordinary_reply_does_not_wait_for_slow_ears(LanguageCode lang, string wire, string text)
    {
        var ears = new GatedEars(); // never answers: stands for a 6 s ears call
        var log = new ListTriggerLog();
        var engine = new ConversationEngine(Immediate(Kit.Reply(wire, "ok, here is the answer")), log, ears.Service, null,
            ConversationEngine.DefaultClarifyThreshold, null, TimeSpan.FromMilliseconds(80));
        var sw = Stopwatch.StartNew();
        var r = await engine.TurnAsync(text, Kit.Ctx(lang));
        sw.Stop();
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.Equal("ok, here is the answer", r.ReplyText);
        Assert.False(r.Degraded);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"took {sw.ElapsedMilliseconds} ms");
        // EXC-03 (Wave 7): the old assertion "ears is cancelled after the fast gate" encoded the defect (a slow spoken stop was lost).
        // The reply still leaves at the gate (asserted above); the ears call is now HELD and still evaluated, so it must not be cancelled.
        Assert.False(SpinWait.SpinUntil(() => ears.Cancelled, 300), $"ears was cancelled after the fast gate (calls={ears.Calls} ended={ears.Ended})");
        Assert.Empty(log.Entries);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Control_order_from_fast_ears_cancels_the_slow_planner(LanguageCode lang, string wire, string text)
    {
        var plannerCancelled = false;
        var plannerStarted = new TaskCompletionSource();
        var planner = new ScriptedPlanner(async (t, c, ct) =>
        {
            plannerStarted.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { plannerCancelled = true; throw; }
            return new PlannerResult(null, PlannerErrors.ModelFailed);
        });
        var ears = new EarsService(async (_, ct) => { await Task.Delay(40, ct); return Kit.EarsStopAll; });
        var log = new ListTriggerLog();
        var engine = new ConversationEngine(planner, log, ears);
        var r = await engine.TurnAsync(text, Kit.Ctx(lang)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal("stop_all", r.Action!.Action);
        Assert.Equal(TurnOutcomeBy.Ears, r.By);
        Assert.Equal(1, planner.Calls);
        Assert.True(SpinWait.SpinUntil(() => plannerCancelled, 2000), "the planner token was cancelled");
        var e = Assert.Single(log.Entries);
        Assert.Contains("stop_all", e.Summary);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Planned_action_waits_for_ears_and_loses_to_a_control_order(LanguageCode lang, string wire, string text)
    {
        var ears = new GatedEars();
        var log = new ListTriggerLog();
        var engine = new ConversationEngine(Immediate(Kit.Act(wire, "open_app", "notepad")), log, ears.Service, null,
            ConversationEngine.DefaultClarifyThreshold, null, TimeSpan.FromMilliseconds(30));
        var turn = engine.TurnAsync(text, Kit.Ctx(lang));
        await Task.Delay(300); // well past the fast gate: an action must still be waiting for ears
        Assert.False(turn.IsCompleted);
        Assert.Empty(log.Entries);
        Assert.False(ears.Cancelled);
        ears.Gate.SetResult(Kit.EarsStopAll);
        var r = await turn.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal("stop_all", r.Action!.Action);
        var e = Assert.Single(log.Entries); // the planned open_app was never recorded
        Assert.DoesNotContain("open_app", e.Summary);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Planned_action_is_recorded_after_ears_finishes_without_a_control_order(LanguageCode lang, string wire, string text)
    {
        var ears = new GatedEars();
        var log = new ListTriggerLog();
        var engine = new ConversationEngine(Immediate(Kit.Act(wire, "open_app", "notepad")), log, ears.Service, null,
            ConversationEngine.DefaultClarifyThreshold, null, TimeSpan.FromMilliseconds(30));
        var turn = engine.TurnAsync(text, Kit.Ctx(lang));
        await Task.Delay(200);
        Assert.False(turn.IsCompleted);
        Assert.Empty(log.Entries);
        ears.Gate.SetResult(Kit.EarsTask);
        var r = await turn.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal("open_app", r.Action!.Action);
        Assert.Single(log.Entries);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Ears_that_faults_does_not_break_the_turn(LanguageCode lang, string wire, string text)
    {
        var ears = new EarsService((_, _) => throw new InvalidOperationException("ears model exploded"));
        var log = new ListTriggerLog();
        var engine = new ConversationEngine(Immediate(Kit.Act(wire, "open_app", "notepad")), log, ears);
        var act = await engine.TurnAsync(text, Kit.Ctx(lang)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TurnKind.Act, act.Kind);
        Assert.Single(log.Entries);

        var engine2 = new ConversationEngine(Immediate(Kit.Reply(wire, "fine")), new ListTriggerLog(), ears);
        var reply = await engine2.TurnAsync(text, Kit.Ctx(lang)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("fine", reply.ReplyText);
        Assert.False(reply.Degraded);
    }

    [Fact]
    public async Task Fast_gate_uses_the_injected_time_provider()
    {
        var clock = new ManualTimeProvider();
        var ears = new GatedEars();
        var engine = new ConversationEngine(Immediate(Kit.Reply("english", "hello there friend")), new ListTriggerLog(), ears.Service, null,
            ConversationEngine.DefaultClarifyThreshold, clock, TimeSpan.FromSeconds(1.5));
        var turn = engine.TurnAsync("what is the weather like", Kit.Ctx(LanguageCode.English));
        await Task.Delay(150);
        Assert.False(turn.IsCompleted); // 1.5 s of FAKE time has not passed
        clock.Advance(TimeSpan.FromSeconds(1.6));
        var r = await turn.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("hello there friend", r.ReplyText);
    }

    [Fact]
    public async Task Caller_cancellation_while_waiting_is_a_cancelled_degraded_turn()
    {
        var ears = new GatedEars();
        using var cts = new CancellationTokenSource();
        var engine = new ConversationEngine(Immediate(Kit.Act("english", "open_app", "notepad")), new ListTriggerLog(), ears.Service);
        var turn = engine.TurnAsync("open notepad for me", Kit.Ctx(LanguageCode.English), cts.Token);
        await Task.Delay(100);
        cts.Cancel();
        var r = await turn.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(r.Degraded);
        Assert.Equal(PlannerErrors.Cancelled, r.Error);
    }
}

/// <summary>A TimeProvider whose timers fire only when the test advances it.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private readonly List<Timer> _timers = new();

    public override DateTimeOffset GetUtcNow() { lock (_gate) return _now; }
    public override long GetTimestamp() { lock (_gate) return _now.UtcTicks; }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var t = new Timer(this, callback, state, dueTime, period);
        lock (_gate) _timers.Add(t);
        return t;
    }

    public void Advance(TimeSpan by)
    {
        List<Timer> due;
        lock (_gate)
        {
            _now += by;
            due = _timers.Where(t => t.Due is { } d && d <= _now).ToList();
        }
        foreach (var t in due) t.Fire();
    }

    private sealed class Timer : ITimer
    {
        private readonly ManualTimeProvider _p; private readonly TimerCallback _cb; private readonly object? _state;
        public DateTimeOffset? Due { get; private set; }
        public Timer(ManualTimeProvider p, TimerCallback cb, object? state, TimeSpan due, TimeSpan period)
        { _p = p; _cb = cb; _state = state; Due = due == Timeout.InfiniteTimeSpan ? null : p._now + due; }
        public bool Change(TimeSpan dueTime, TimeSpan period) { lock (_p._gate) Due = dueTime == Timeout.InfiniteTimeSpan ? null : _p._now + dueTime; return true; }
        public void Fire() { lock (_p._gate) Due = null; _cb(_state); }
        public void Dispose() { lock (_p._gate) { Due = null; _p._timers.Remove(this); } }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
