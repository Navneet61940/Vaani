// Skydive S5 (honest form): the small model reads the stable partial ahead; the plan is used only for the SAME final words; nothing is executed from a partial.
using VAANI.Brain.Conversation;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests.WindowDesk;

public class StreamingStartTests
{
    /// <summary>A clock whose one-shot timers fire only when the test advances it.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
        private readonly List<Tm> _timers = new();
        public override DateTimeOffset GetUtcNow() => _now;
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period)
        { var t = new Tm(this, cb, state, _now + due); lock (_timers) _timers.Add(t); return t; }
        public void Advance(TimeSpan d)
        {
            _now += d;
            List<Tm> due; lock (_timers) { due = _timers.Where(t => !t.Disposed && t.At <= _now).ToList(); foreach (var t in due) t.Disposed = true; }
            foreach (var t in due) t.Cb(t.State);
        }
        private sealed class Tm : ITimer
        {
            public readonly TimerCallback Cb; public readonly object? State; public readonly DateTimeOffset At; public bool Disposed;
            public Tm(ManualTime _, TimerCallback cb, object? state, DateTimeOffset at) { Cb = cb; State = state; At = at; }
            public bool Change(TimeSpan d, TimeSpan p) => false;
            public void Dispose() { Disposed = true; }
            public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
        }
    }

    private static readonly ScreenSituation Sit = new(new[] { new ScreenWindowFact("Untitled - Notepad", "notepad", 0, "normal"), new ScreenWindowFact("Calculator", "calculator", 0, "normal") }, 0, false, false);
    private const string ArrangeJson = "{\"do\":\"window_arrange\",\"target\":\"left\",\"args\":{\"windows\":\"notepad\"}}";

    private sealed class Rig
    {
        public int BrainCalls; public int InnerCalls;
        public readonly List<string> Steps = new();
        public TaskCompletionSource<string>? Gate;
        public readonly ScreenFirstPlanner Planner;
        public Rig(string answer = ArrangeJson)
        {
            var inner = new FakeInner(this);
            Planner = new ScreenFirstPlanner(inner, async (_, ct) =>
            {
                Interlocked.Increment(ref BrainCalls);
                if (Gate is not null) return await Gate.Task.WaitAsync(ct);
                return answer;
            }, () => Sit, () => true) { OnStep = Steps.Add };
        }
        private sealed class FakeInner : IConversationPlanner
        {
            private readonly Rig _r; public FakeInner(Rig r) { _r = r; }
            public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) { Interlocked.Increment(ref _r.InnerCalls); return Task.FromResult(new PlannerResult(null, "inner")); }
        }
    }

    private static ConversationContext Ctx() => new(new List<RecentTurn>(), null, new List<RunningWork>(), Array.Empty<StandingInstruction>(), LanguageCode.Hinglish, false);

    [Fact]
    public async Task The_final_sentence_with_the_same_words_reuses_the_plan_read_ahead_and_asks_the_model_once()
    {
        var r = new Rig();
        r.Planner.Prefetch("notepad aur calculator ko left right kar do", Ctx());
        await Task.Delay(100);
        var res = await r.Planner.PlanAsync("Notepad aur calculator ko left right kar do.", Ctx(), CancellationToken.None);
        Assert.NotNull(res.Plan);
        Assert.Equal("window_arrange", res.Plan!.Action?.Action);
        Assert.True(res.Plan.MustConfirm, "the read-ahead plan is still an ASK-first self-brain act: nothing was executed");
        Assert.Equal(1, r.BrainCalls);
        Assert.Contains("screen.prefetch_hit", r.Steps);
    }

    [Fact]
    public async Task A_final_sentence_with_different_words_drops_the_plan_and_reads_again()
    {
        var r = new Rig();
        r.Planner.Prefetch("notepad aur calculator ko left right", Ctx());
        await Task.Delay(100);
        await r.Planner.PlanAsync("notepad aur calculator ko upar neeche kar do", Ctx(), CancellationToken.None);
        Assert.Equal(2, r.BrainCalls);
        Assert.DoesNotContain("screen.prefetch_hit", r.Steps);
    }

    [Fact]
    public async Task A_plan_read_ahead_is_used_once_and_never_after_it_is_too_old()
    {
        var r = new Rig();
        r.Planner.Prefetch("windows ko side by side karo", Ctx());
        await Task.Delay(100);
        await r.Planner.PlanAsync("windows ko side by side karo", Ctx(), CancellationToken.None);
        await r.Planner.PlanAsync("windows ko side by side karo", Ctx(), CancellationToken.None);   // second time: not cached
        Assert.Equal(2, r.BrainCalls);
    }

    [Fact]
    public async Task A_final_sentence_arriving_while_the_read_ahead_is_still_running_waits_for_it_instead_of_asking_twice()
    {
        var r = new Rig { Gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously) };
        r.Planner.Prefetch("notepad ko left karo", Ctx());
        await Task.Delay(100);
        var pending = r.Planner.PlanAsync("notepad ko left karo", Ctx(), CancellationToken.None);
        Assert.False(pending.IsCompleted);
        r.Gate.SetResult(ArrangeJson);
        var res = await pending;
        Assert.Equal("window_arrange", res.Plan!.Action?.Action);
        Assert.Equal(1, r.BrainCalls);
    }

    [Fact]
    public async Task A_read_ahead_that_hands_off_still_lets_the_normal_brain_answer_the_final_sentence()
    {
        var r = new Rig("{\"do\":\"handoff\"}");
        r.Planner.Prefetch("kal ka mausam kaisa hoga", Ctx());
        await Task.Delay(100);
        var res = await r.Planner.PlanAsync("kal ka mausam kaisa hoga", Ctx(), CancellationToken.None);
        Assert.Equal(1, r.InnerCalls);
        Assert.Equal("inner", res.Error);
    }

    [Fact]
    public async Task Cancelling_the_final_turn_cancels_the_wait_without_throwing_from_the_read_ahead()
    {
        var r = new Rig { Gate = new TaskCompletionSource<string>() };
        r.Planner.Prefetch("notepad ko left karo", Ctx());
        await Task.Delay(50);
        using var cts = new CancellationTokenSource(80);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => r.Planner.PlanAsync("notepad ko left karo", Ctx(), cts.Token));
    }

    [Theory]
    [InlineData("  Notepad  ko LEFT karo. ", "notepad ko left karo")]
    [InlineData("kya haal hai?", "kya haal hai")]
    [InlineData("", "")]
    public void Words_are_compared_without_case_extra_spaces_or_a_final_stop(string input, string expected)
        => Assert.Equal(expected, ScreenFirstPlanner.Normalize(input));

    // ---- stability: the model is not started on every letter
    [Fact]
    public void The_stable_callback_fires_once_when_the_words_stop_changing_and_not_for_short_or_repeated_text()
    {
        var time = new ManualTime();
        var fired = new List<string>();
        using var s = new PartialStability(fired.Add, time, TimeSpan.FromMilliseconds(300), 3);
        s.Offer("notepad"); time.Advance(TimeSpan.FromMilliseconds(400));
        Assert.Empty(fired);                                            // too short
        s.Offer("notepad ko left"); time.Advance(TimeSpan.FromMilliseconds(100));
        s.Offer("notepad ko left karo"); time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Empty(fired);                                            // still changing
        time.Advance(TimeSpan.FromMilliseconds(300));
        Assert.Equal(new[] { "notepad ko left karo" }, fired);
        s.Offer("notepad ko left karo"); time.Advance(TimeSpan.FromMilliseconds(400));
        Assert.Single(fired);                                           // same text: not again
    }

    [Fact]
    public void A_final_sentence_resets_the_stability_so_nothing_fires_afterwards()
    {
        var time = new ManualTime();
        var fired = new List<string>();
        using var s = new PartialStability(fired.Add, time, TimeSpan.FromMilliseconds(300), 3);
        s.Offer("notepad ko left karo");
        s.Reset();
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Empty(fired);
    }
}
