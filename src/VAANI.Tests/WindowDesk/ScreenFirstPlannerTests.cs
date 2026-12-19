// The screen-first planner: it turns ONLY a clean window / screen act of the self brain into a (confirmed-first) act; everything else, and every fault, goes on to the inner planner.
using VAANI.Brain.Conversation;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests.WindowDesk;

public class ScreenFirstPlannerTests
{
    private sealed class Inner : IConversationPlanner
    {
        public int Calls;
        public Task<PlannerResult> PlanAsync(string userText, ConversationContext context, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new PlannerResult(new ConversationPlanPacket(TurnKind.Reply, LanguageCode.English, "inner", null, null, null, 1, false, "", PrivacyClass.Private, false, "model"), null));
        }
    }

    private static readonly ScreenSituation Sit = new(new[] { new ScreenWindowFact("Notepad", "notepad", 1, "normal") }, 2, true, false);

    private static string Json(string doo, string target = "", string args = "{}") => $"{{\"do\":\"{doo}\",\"target\":\"{target}\",\"args\":{args},\"language\":\"english\",\"reply\":\"\"}}";

    private static (ScreenFirstPlanner P, Inner In, List<SelfBrainRequest> Seen) Make(Func<SelfBrainRequest, CancellationToken, Task<string>> brain, bool enabled = true, ScreenSituation? sit = null, TimeSpan? budget = null)
    {
        var inner = new Inner(); var seen = new List<SelfBrainRequest>();
        var p = new ScreenFirstPlanner(inner, (r, ct) => { seen.Add(r); return brain(r, ct); }, () => sit ?? Sit, () => enabled, budget);
        return (p, inner, seen);
    }

    private static Task<PlannerResult> Run(ScreenFirstPlanner p, string text = "put notepad on the left", CancellationToken ct = default) => p.PlanAsync(text, ConversationContext.Empty, ct);

    [Fact]
    public async Task A_clean_window_act_becomes_a_self_brain_act_that_is_asked_first()
    {
        var (p, inner, _) = Make((_, _) => Task.FromResult(Json("window_arrange", "left", "{\"windows\":\"notepad\",\"count\":\"\",\"monitor\":\"\"}")));
        var r = await Run(p);
        Assert.Equal(0, inner.Calls);
        var plan = r.Plan!;
        Assert.Equal(TurnKind.Act, plan.Kind);
        Assert.Equal("window_arrange", plan.Action!.Action);
        Assert.Equal("left", plan.Action.Target);
        Assert.Equal(new Dictionary<string, string> { ["windows"] = "notepad" }, plan.Action.Args.ToDictionary(a => a.Key, a => a.Value));     // empty args are "not given"
        Assert.True(plan.MustConfirm);                                                                                                         // never acted on unasked (measured 2/9 wrong acts)
        Assert.Equal(SelfBrainNames.By, plan.By);
    }

    [Theory]
    [InlineData("reply")] [InlineData("ask")] [InlineData("handoff")]
    public async Task Reply_ask_and_handoff_go_to_the_normal_planner(string decision)
    {
        var (p, inner, _) = Make((_, _) => Task.FromResult(Json(decision)));
        var r = await Run(p, "write me a login system");
        Assert.Equal(1, inner.Calls);
        Assert.Equal("inner", r.Plan!.ReplyText);
    }

    [Theory]
    [InlineData("")] [InlineData("not json")] [InlineData("{}")] [InlineData("[1,2]")] [InlineData("{\"do\":5}")] [InlineData("{\"do\":\"screen_click\",\"target\":\"\",\"args\":{}}")]
    [InlineData("{\"do\":\"format_disk\",\"target\":\"c\",\"args\":{}}")] [InlineData("{\"do\":\"window_arrange\"")]
    public async Task An_unusable_or_unknown_answer_goes_to_the_normal_planner(string raw)
    {
        var (p, inner, _) = Make((_, _) => Task.FromResult(raw));
        var r = await Run(p);
        Assert.Equal(1, inner.Calls);
        Assert.Equal(TurnKind.Reply, r.Plan!.Kind);
    }

    [Fact]
    public async Task A_fault_or_a_too_slow_answer_goes_to_the_normal_planner()
    {
        var (p, inner, _) = Make((_, _) => throw new InvalidOperationException("server down"));
        Assert.Equal("inner", (await Run(p)).Plan!.ReplyText);
        var (p2, inner2, _) = Make(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return ""; }, budget: TimeSpan.FromMilliseconds(80));
        Assert.Equal("inner", (await Run(p2)).Plan!.ReplyText);
        Assert.Equal(1, inner.Calls); Assert.Equal(1, inner2.Calls);
    }

    [Fact]
    public async Task The_callers_cancel_is_honoured_not_swallowed()
    {
        var (p, _, _) = Make(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return ""; });
        using var cts = new CancellationTokenSource(60);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(p, ct: cts.Token));
    }

    [Fact]
    public async Task Disabled_or_blank_means_the_small_brain_is_never_called()
    {
        var (p, inner, seen) = Make((_, _) => Task.FromResult(Json("window_arrange", "left")), enabled: false);
        await Run(p);
        var (p2, inner2, seen2) = Make((_, _) => Task.FromResult(Json("window_arrange", "left")));
        await Run(p2, "   ");
        Assert.Empty(seen); Assert.Empty(seen2); Assert.Equal(1, inner.Calls); Assert.Equal(1, inner2.Calls);
    }

    [Fact]
    public async Task An_undo_with_nothing_to_undo_is_left_to_the_normal_planner_which_says_so()
    {
        var none = new ScreenSituation(Sit.Windows, 0, false, false);
        var (p, inner, _) = Make((_, _) => Task.FromResult(Json("work_back")), sit: none);
        Assert.Equal("inner", (await Run(p, "undo that")).Plan!.ReplyText);
        var (p2, inner2, _) = Make((_, _) => Task.FromResult(Json("work_forward")), sit: Sit);                    // can_forward is false in Sit
        Assert.Equal("inner", (await Run(p2, "redo")).Plan!.ReplyText);
        var (p3, inner3, _) = Make((_, _) => Task.FromResult(Json("work_back")), sit: Sit);                       // can_back is true
        Assert.Equal("work_back", (await Run(p3, "undo that")).Plan!.Action!.Action);
        Assert.Equal(0, inner3.Calls);
    }

    [Fact]
    public async Task The_small_brain_is_told_the_real_windows_and_trail_state()
    {
        var (p, _, seen) = Make((_, _) => Task.FromResult(Json("reply")));
        await Run(p, "arrange them");
        var user = Assert.Single(seen).Prompt;
        Assert.Contains("\"windows\":[{\"n\":1,\"title\":\"Notepad\"", user);
        Assert.Contains("\"can_back\":true", user);
        Assert.Contains("\"can_forward\":false", user);
        Assert.Equal(ScreenBrainPrompt.Schema, seen[0].JsonSchema);
        Assert.Equal(ScreenBrainPrompt.System, seen[0].System);
    }

    [Fact]
    public async Task A_failing_situation_reader_never_breaks_the_turn()
    {
        var inner = new Inner();
        var p = new ScreenFirstPlanner(inner, (_, _) => Task.FromResult(Json("window_arrange", "left")), () => throw new InvalidOperationException("no screen"), () => true);
        Assert.Equal("inner", (await Run(p)).Plan!.ReplyText);
    }
}
