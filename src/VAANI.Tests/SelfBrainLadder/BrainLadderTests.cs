// THE FAILURE LADDER (Jarvis contract point 2): hosting -> self brain -> internet -> ONE concrete question, every step spoken short, the
// generic "cannot think" line only when NOTHING at all can run (and then it says what is needed). With fake planners / a scripted self brain.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Models;
using VAANI.Tests.Actions;
using VAANI.Tests.BrainConversation;
using Xunit;

namespace VAANI.Tests.SelfBrainLadder;

public class BrainLadderTests
{
    public static TheoryData<string, BrainMiss> Misses => new()
    {
        { PlannerErrors.NoModel, BrainMiss.None },
        { PlannerErrors.ModelFailed, BrainMiss.Unreachable },
        { PlannerErrors.Timeout, BrainMiss.Slow },
        { PlannerErrors.Invalid, BrainMiss.Unusable },
    };

    private static readonly LanguageCode[] Langs = { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish };

    private static BrainLadder Ladder(IConversationPlanner primary, ScriptedSelfBrain? self, bool web = false, TimeSpan? budget = null, List<string>? steps = null) =>
        new(primary, self is null ? null : self.CallAsync, () => web, budget) { OnStep = s => steps?.Add(s) };

    private static RecordingPlanner Down(string error = PlannerErrors.ModelFailed) => new(null, error);

    [Fact]
    public async Task A_usable_hosting_plan_is_returned_unchanged_and_the_self_brain_is_never_called()
    {
        var self = new ScriptedSelfBrain();
        var plan = RecordingPlanner.ReplyPacket("Canberra.");
        var r = await Ladder(new RecordingPlanner(plan), self, web: true).PlanAsync("capital?", Kit.Ctx(), CancellationToken.None);
        Assert.Same(plan, r.Plan);
        Assert.Empty(r.LadderSteps);
        Assert.Null(r.LeadIn);
        Assert.Empty(self.Requests);
    }

    [Fact]
    public async Task A_catalogue_rejection_and_a_caller_cancel_are_not_laddered()
    {
        var self = new ScriptedSelfBrain();
        var rejected = new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(null, PlannerErrors.Invalid) { Rejection = ActionCheckCode.UnknownAction }));
        Assert.Equal(ActionCheckCode.UnknownAction, (await Ladder(rejected, self).PlanAsync("x", Kit.Ctx(), CancellationToken.None)).Rejection);
        var cancelled = await Ladder(Down(PlannerErrors.Cancelled), self).PlanAsync("x", Kit.Ctx(), CancellationToken.None);
        Assert.Equal(PlannerErrors.Cancelled, cancelled.Error);
        Assert.Empty(self.Requests);
    }

    [Theory]
    [MemberData(nameof(Misses))]
    public async Task Every_hosting_miss_goes_to_the_self_brain_in_the_same_turn(string error, BrainMiss miss)
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("reply", "Main yahin hoon, bataiye.") };
        var steps = new List<string>();
        var r = await Ladder(Down(error), self, steps: steps).PlanAsync("kaisi ho", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Equal(miss, BrainLadder.Miss(new PlannerResult(null, error)));
        Assert.NotNull(r.Plan);
        Assert.Equal(TurnKind.Reply, r.Plan!.Kind);
        Assert.Equal(SelfBrainNames.By, r.Plan.By);
        Assert.Equal("Main yahin hoon, bataiye.", r.Plan.ReplyText);
        Assert.Equal(new[] { LadderReplies.Code(miss), "selfbrain:reply" }, r.LadderSteps);
        Assert.Equal(LadderReplies.BrainToSelf(LanguageCode.Hinglish, miss), r.LeadIn);
        Assert.Equal(new[] { LadderReplies.Code(miss), "selfbrain:thinking" }, steps);
        Assert.Single(self.Requests);
    }

    [Fact]
    public async Task The_self_brain_gets_its_short_prompt_with_the_schema_never_the_8k_planner_prompt()
    {
        var self = new ScriptedSelfBrain();
        await Ladder(Down(), self).PlanAsync("aaj kya din hai", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        var req = Assert.Single(self.Requests);
        Assert.Same(SelfBrainPrompt.System, req.System);
        Assert.NotEqual(ConversationPrompt.System, req.System);
        Assert.Equal(SelfBrainPrompt.Schema, req.JsonSchema);
        Assert.Contains("\"aaj kya din hai\"", req.Prompt);
    }

    [Fact]
    public async Task A_masculine_self_form_from_the_small_brain_is_repaired()
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("reply", "Main abhi dekh raha hoon aur bata dunga.") };
        var r = await Ladder(Down(), self).PlanAsync("x", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(r.Plan!.ReplyText));
        Assert.Contains("rahi hoon", r.Plan.ReplyText);
    }

    [Fact]
    public async Task An_ask_answer_is_one_clarifying_question()
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("ask", "Kaunsa folder kholun?") };
        var r = await Ladder(Down(), self).PlanAsync("woh kholo", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.True(r.Plan!.IsClarifyingQuestion);
        Assert.Equal(TurnKind.Reply, r.Plan.Kind);
        Assert.Contains("selfbrain:ask", r.LadderSteps);
    }

    [Theory]
    [InlineData("open_app", "notepad", null, null)]
    [InlineData("volume_set", "", "level", "30")]
    [InlineData("get_battery", "", null, null)]
    [InlineData("settings_set", "language", "value", "en")]
    public async Task A_light_act_from_the_small_brain_is_ALWAYS_marked_for_confirmation(string action, string target, string? key, string? value)
    {
        var args = key is null ? null : new Dictionary<string, string> { [key] = value! };
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("act", "", action, target, args) };
        var r = await Ladder(Down(), self).PlanAsync("kar do", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Equal(TurnKind.Act, r.Plan!.Kind);
        Assert.Equal(action, r.Plan.Action!.Action);
        Assert.True(r.Plan.MustConfirm);
        Assert.Contains("selfbrain:act", r.LadderSteps);
    }

    [Theory]
    [InlineData("create_document")]
    [InlineData("run_sandbox")]
    [InlineData("screen_type")]
    [InlineData("switch_provider")]
    [InlineData("send_email")]
    public async Task A_serious_or_unknown_act_from_the_small_brain_becomes_one_question(string action)
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("act", "", action, "x") };
        var r = await Ladder(Down(), self, web: true).PlanAsync("x", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Equal(TurnKind.Reply, r.Plan!.Kind);
        Assert.True(r.Plan.IsClarifyingQuestion);
        Assert.Equal(ConversationReplies.CannotDoYet(LanguageCode.Hinglish), r.Plan.ReplyText);
        Assert.Contains("selfbrain:serious_refused", r.LadderSteps);
    }

    [Fact]
    public async Task A_light_act_with_a_bad_detail_asks_for_the_detail()
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("act", "", "volume_set", "", new() { ["level"] = "500" }) };
        var r = await Ladder(Down(), self).PlanAsync("volume bahut tez", Kit.Ctx(LanguageCode.English), CancellationToken.None);
        Assert.Equal(ConversationReplies.NeedDetail(LanguageCode.English), r.Plan!.ReplyText);
        Assert.Contains("selfbrain:act_rejected", r.LadderSteps);
    }

    [Fact]
    public async Task A_search_answer_goes_to_the_internet_rung_with_its_words()
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("search", "", target: "delhi weather today") };
        var r = await Ladder(Down(), self, web: true).PlanAsync("aaj delhi ka mausam kaisa hai", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Equal(TurnKind.Act, r.Plan!.Kind);
        Assert.Equal(SelfBrainNames.WebSearch, r.Plan.Action!.Action);
        Assert.Equal("delhi weather today", r.Plan.Action.Target);
        Assert.False(r.Plan.MustConfirm);   // the web_search handler itself asks when the words may be private or web search is not a standing choice
        Assert.Equal(new[] { "brain:unreachable", "selfbrain:search", "web:search" }, r.LadderSteps);
        Assert.EndsWith(LadderReplies.ToInternet(LanguageCode.Hinglish), r.LeadIn);
    }

    [Fact]
    public async Task A_search_without_internet_ends_with_one_concrete_question()
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("search", "", target: "cricket score") };
        var r = await Ladder(Down(), self, web: false).PlanAsync("score kya hai", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.True(r.Plan!.IsClarifyingQuestion);
        Assert.Equal(LadderReplies.FinalQuestion(LanguageCode.Hinglish), r.Plan.ReplyText);
        Assert.Equal("question", r.LadderSteps[^1]);
    }

    [Theory]
    [InlineData(SelfBrainCallFailure.NotInstalled, "selfbrain:not_installed")]
    [InlineData(SelfBrainCallFailure.NotEnoughMemory, "selfbrain:no_memory")]
    [InlineData(SelfBrainCallFailure.NotRunning, "selfbrain:not_running")]
    [InlineData(SelfBrainCallFailure.Failed, "selfbrain:failed")]
    public async Task When_the_small_brain_cannot_run_the_internet_is_offered_as_one_question(SelfBrainCallFailure failure, string step)
    {
        var self = new ScriptedSelfBrain { Fail = new SelfBrainCallException(failure, "x") };
        var r = await Ladder(Down(), self, web: true).PlanAsync("modi ki umar kitni hai", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Equal(TurnKind.Act, r.Plan!.Kind);
        Assert.Equal(SelfBrainNames.WebSearch, r.Plan.Action!.Action);
        Assert.Equal("modi ki umar kitni hai", r.Plan.Action.Target);
        Assert.True(r.Plan.MustConfirm);   // nothing understood the sentence: always asked
        Assert.Equal(new[] { "brain:unreachable", step, "web:offered" }, r.LadderSteps);
        Assert.Contains(LadderReplies.SelfDown(LanguageCode.Hinglish, failure), r.LeadIn);
        Assert.StartsWith(LadderReplies.BrainMissed(LanguageCode.Hinglish, BrainMiss.Unreachable), r.LeadIn);
    }

    [Fact]
    public async Task An_unusable_small_brain_answer_without_internet_ends_with_one_concrete_question()
    {
        var self = new ScriptedSelfBrain { Answer = _ => "I am not sure" };
        var r = await Ladder(Down(PlannerErrors.Timeout), self).PlanAsync("x", Kit.Ctx(LanguageCode.English), CancellationToken.None);
        Assert.Equal(LadderReplies.FinalQuestion(LanguageCode.English), r.Plan!.ReplyText);
        Assert.Equal(new[] { "brain:slow", "selfbrain:unusable", "question" }, r.LadderSteps);
        Assert.Contains(LadderReplies.SelfDown(LanguageCode.English, null), r.LeadIn);
    }

    [Fact]
    public async Task A_small_brain_slower_than_its_budget_counts_as_a_timeout()
    {
        var self = new ScriptedSelfBrain { Delay = TimeSpan.FromSeconds(5) };
        var r = await Ladder(Down(), self, web: false, budget: TimeSpan.FromMilliseconds(100)).PlanAsync("x", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Contains("selfbrain:timeout", r.LadderSteps);
        Assert.True(r.Plan!.IsClarifyingQuestion);
    }

    [Theory]
    [InlineData(SelfBrainCallFailure.NotInstalled)]
    [InlineData(SelfBrainCallFailure.NotEnoughMemory)]
    public async Task Only_when_NOTHING_can_run_is_the_turn_degraded_and_the_line_says_what_is_needed(SelfBrainCallFailure failure)
    {
        var self = new ScriptedSelfBrain { Fail = new SelfBrainCallException(failure, "x") };
        var r = await Ladder(Down(PlannerErrors.NoModel), self, web: false).PlanAsync("x", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Null(r.Plan);
        Assert.Equal(PlannerErrors.NoModel, r.Error);
        Assert.Equal(LadderReplies.NoBrain(LanguageCode.Hinglish, failure), r.DegradedReply);
        Assert.Contains("brain key", r.DegradedReply);
        Assert.Equal("nothing", r.LadderSteps[^1]);
        Assert.NotEqual(ConversationReplies.Degraded(LanguageCode.Hinglish), r.DegradedReply);
    }

    [Fact]
    public async Task No_self_brain_in_the_runtime_and_no_internet_is_also_the_honest_nothing_line()
    {
        var r = await Ladder(Down(PlannerErrors.ModelFailed), null, web: false).PlanAsync("x", Kit.Ctx(LanguageCode.English), CancellationToken.None);
        Assert.Equal(LadderReplies.NoBrain(LanguageCode.English, BrainMiss.Unreachable, SelfBrainCallFailure.NotInstalled), r.DegradedReply);
        Assert.Equal(new[] { "brain:unreachable", "selfbrain:missing", "nothing" }, r.LadderSteps);
    }

    [Fact]
    public async Task A_slow_hosting_with_no_self_brain_still_ends_with_a_question_not_the_degraded_line()
    {
        var r = await Ladder(Down(PlannerErrors.Timeout), null, web: false).PlanAsync("x", Kit.Ctx(LanguageCode.Hindi), CancellationToken.None);
        Assert.NotNull(r.Plan);
        Assert.Equal(LadderReplies.FinalQuestion(LanguageCode.Hindi), r.Plan!.ReplyText);
    }

    // ---- the lines themselves: three languages, female voice, short; the last rung is ONE question ----

    public static IEnumerable<object[]> AllLines()
    {
        foreach (var l in Langs)
        {
            foreach (var m in Enum.GetValues<BrainMiss>()) { yield return new object[] { l, LadderReplies.BrainToSelf(l, m), false }; yield return new object[] { l, LadderReplies.BrainMissed(l, m), false }; }
            foreach (var f in new SelfBrainCallFailure?[] { null, SelfBrainCallFailure.NotInstalled, SelfBrainCallFailure.NotEnoughMemory, SelfBrainCallFailure.Timeout, SelfBrainCallFailure.Failed })
                yield return new object[] { l, LadderReplies.SelfDown(l, f), false };
            yield return new object[] { l, LadderReplies.ToInternet(l), false };
            yield return new object[] { l, LadderReplies.FinalQuestion(l), true };
            yield return new object[] { l, LadderReplies.NoBrain(l, SelfBrainCallFailure.NotInstalled), true };
            yield return new object[] { l, LadderReplies.NoBrain(l, SelfBrainCallFailure.NotEnoughMemory), true };
            yield return new object[] { l, LadderReplies.WebNothing(l, "delhi"), true };
            yield return new object[] { l, LadderReplies.WebFailed(l), true };
            yield return new object[] { l, LadderReplies.WebNotConnected(l), true };
        }
    }

    [Theory]
    [MemberData(nameof(AllLines))]
    public void Every_ladder_line_is_in_the_female_voice_in_its_script_and_questions_are_one_question(LanguageCode l, string line, bool isQuestion)
    {
        Assert.False(string.IsNullOrWhiteSpace(line));
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(line));
        var devanagari = line.Any(c => c >= 'ऀ' && c <= 'ॿ');
        Assert.Equal(l == LanguageCode.Hindi, devanagari);
        Assert.True(line.Length <= 260, line);
        if (isQuestion) Assert.Equal(1, line.Count(c => c == '?'));
        else Assert.DoesNotContain("?", line);
    }

    [Fact]
    public void The_owners_example_line_is_said_exactly()
    {
        Assert.Equal("Apne main dimaag tak nahi pahunch paayi, isliye apne dimaag se dekh rahi hoon.", LadderReplies.BrainToSelf(LanguageCode.Hinglish, BrainMiss.Unreachable));
    }
}
