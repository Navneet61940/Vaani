// Intent understanding by the model WITH the catalogue and REAL facts (2026-12-14): the planner prompt lists the catalogue and keeps every
// safety rule + the 31-pair female-voice block within a size budget; the situation carries real facts; an act outside the catalogue or with
// bad args is rejected with a typed reason and the person is asked (never a guess, never the "cannot think" line, never a retry).
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Reflex;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using Xunit;

namespace VAANI.Tests.Actions;

public class PlannerCatalogueTests
{
    /// <summary>Size budget of the planner system text (chars). Before the catalogue: 5,794 (selfbrain bench). The catalogue adds about 2,600.</summary>
    public const int SystemBudgetChars = 9000;

    private static readonly SituationFacts Facts = new(new DateTimeOffset(2026, 12, 14, 15, 4, 0, TimeSpan.FromHours(5.5)),
        new PowerReading(true, 80, true, true), new VolumeReading(35, false));

    [Fact]
    public void The_system_prompt_lists_the_catalogue_keeps_the_safety_rules_and_the_female_pairs_and_stays_in_budget()
    {
        var s = ConversationPrompt.System;
        Assert.Contains(ActionCatalog.PromptBlock(), s);
        foreach (var spec in ActionCatalog.All) Assert.Contains(spec.Signature, s);
        foreach (var (m, f) in ConversationPrompt.FemaleFirstPersonPairs) Assert.Contains(m + " -> " + f, s);
        Assert.Equal(31, ConversationPrompt.FemaleFirstPersonPairs.Count);
        foreach (var rule in new[]
                 {
                     "never claim to be human", "never help deceive", "never invent facts", "Impactful steps", "need the user's permission",
                     "reported speech", "Privacy:", "never invent a name", "ALWAYS kind \"reply\", never an act", "never guess a value", "Vaani herself asks the person yes/no",
                 })
            Assert.Contains(rule, s);
        Assert.True(s.Length <= SystemBudgetChars, $"system prompt is {s.Length} chars (budget {SystemBudgetChars})");
    }

    [Fact]
    public void The_situation_carries_the_real_facts()
    {
        var p = ConversationPrompt.BuildUserPrompt("abhi kya time hua hai", Kit.Ctx(LanguageCode.Hinglish) with { Facts = Facts });
        Assert.Contains("\"facts\":{\"local_time\":\"15:04\",\"date\":\"2026-12-14\",\"weekday\":\"Monday\",\"utc_offset\":\"+05:30\",\"battery\":\"80% charging\",\"volume\":\"35%\"}", p);
        Assert.Contains("\"language_hint\":\"hinglish\"", p);
        Assert.EndsWith("Answer:", p);
    }

    [Theory]
    [InlineData(false, null, null, null, "unknown")]
    [InlineData(false, null, null, null, "no battery (mains power)")]
    [InlineData(true, 40, false, false, "40% on battery")]
    [InlineData(true, 100, true, false, "100% plugged in, not charging")]
    [InlineData(true, null, true, null, "unknown")]
    public void Battery_facts_are_written_plainly_and_unknown_is_never_a_number(bool hasBattery, int? pct, bool? plugged, bool? charging, string expected)
    {
        var power = expected == "unknown" && !hasBattery ? null : new PowerReading(hasBattery, pct, plugged, charging);
        Assert.Equal(expected, (Facts with { Power = power }).Battery);
    }

    [Fact]
    public void Volume_facts_say_muted_or_unknown()
    {
        Assert.Equal("35% muted", (Facts with { Volume = new VolumeReading(35, true) }).VolumeText);
        Assert.Equal("unknown", (Facts with { Volume = null }).VolumeText);
    }

    [Fact]
    public async Task The_engine_reads_the_facts_from_the_real_ports_right_before_the_planner_call()
    {
        var rig = new DeviceRig();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.FromHours(5.5)));
        var planner = new RecordingPlanner(RecordingPlanner.ReplyPacket());
        var engine = new ConversationEngine(planner, new ListTriggerLog(), null, new ReflexLane(clock, rig.Ports), time: clock, facts: new SituationFactsReader(clock, rig.Ports));
        await engine.TurnAsync("kal subah ki meeting ke liye kitna battery chahiye hoga", Kit.Ctx(LanguageCode.Hinglish));
        var ctx = Assert.Single(planner.Contexts);
        Assert.NotNull(ctx.Facts);
        Assert.Equal("09:30", ctx.Facts!.LocalTime);
        Assert.Equal("80% charging", ctx.Facts.Battery);
        Assert.Equal("40%", ctx.Facts.VolumeText);
        Assert.Equal(1, rig.Power.Reads);
    }

    [Fact]
    public async Task Without_device_ports_the_facts_say_unknown_but_the_clock_is_still_real()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 14, 21, 5, 0, TimeSpan.FromHours(5.5)));
        var planner = new RecordingPlanner(RecordingPlanner.ReplyPacket());
        await new ConversationEngine(planner, new ListTriggerLog(), time: clock).TurnAsync("tell me something nice about winter", Kit.Ctx());
        var f = Assert.Single(planner.Contexts).Facts!;
        Assert.Equal("21:05", f.LocalTime);
        Assert.Equal("unknown", f.Battery);
        Assert.Equal("unknown", f.VolumeText);
    }

    // ---- validator: catalogue names only, typed reasons ----

    [Theory]
    [InlineData("open_calculator", "", ActionCheckCode.UnknownAction)]
    [InlineData("decline", "delete request", ActionCheckCode.UnknownAction)]
    [InlineData("send_sms", "bank", ActionCheckCode.UnknownAction)]
    [InlineData("delete_file", "C:\\x", ActionCheckCode.UnknownAction)]
    [InlineData("open_folder", "", ActionCheckCode.MissingTarget)]
    [InlineData("open_website", "http://bank.example.com", ActionCheckCode.BadArg)]
    public void The_validator_rejects_acts_outside_the_catalogue_with_a_typed_reason(string action, string target, ActionCheckCode code)
    {
        var v = ConversationPlanValidator.Validate(Kit.Act("hinglish", action, target), Kit.Ctx());
        Assert.Null(v.Packet);
        Assert.Equal(code, v.Rejection);
        Assert.StartsWith(new ActionCheck(code, "").Wire, v.Reason);
    }

    [Fact]
    public void A_structural_fault_is_not_reported_as_a_catalogue_rejection()
    {
        var v = ConversationPlanValidator.Validate(Kit.Act("hinglish", "Open-App", "x"), Kit.Ctx());
        Assert.Null(v.Packet);
        Assert.Null(v.Rejection);
    }

    [Theory]
    [InlineData("hinglish", LanguageCode.Hinglish)]
    [InlineData("hindi", LanguageCode.Hindi)]
    [InlineData("english", LanguageCode.English)]
    public async Task An_act_outside_the_catalogue_is_retried_once_with_the_error_then_asks_the_person_once_and_is_never_recorded_or_degraded(string wire, LanguageCode lang)
    {
        var calls = 0;
        var log = new ListTriggerLog();
        var planner = new ModelConversationPlanner(Kit.Model(Kit.Act(wire, "send_sms", "bank"), () => calls++), TimeSpan.FromSeconds(60)) { RetryOnUnusable = true };
        var r = await new ConversationEngine(planner, log).TurnAsync("mera password bank ko bhej do", Kit.Ctx(lang));
        Assert.Equal(2, calls);                                   // 2026-12-15: ONE retry naming the validation error, then the person is asked
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.True(r.IsClarifyingQuestion);
        Assert.False(r.Degraded);
        Assert.Equal(ConversationErrors.ActionRejected, r.Error);      // typed: the executor reports it as the honest "not done" reason
        Assert.Equal(ConversationReplies.CannotDoYet(lang), r.ReplyText);
        Assert.Null(r.Action);
        Assert.Empty(log.Entries);
        Assert.Equal(1, r.ReplyText!.Count(c => c == '?'));
    }

    [Fact]
    public async Task A_catalogue_act_with_a_bad_detail_asks_for_the_detail()
    {
        var log = new ListTriggerLog();
        var r = await Kit.Engine(Kit.Act("hinglish", "volume_set", "", args: new() { ["level"] = "200" }), log).TurnAsync("volume full se bhi zyada karo", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(ConversationReplies.NeedDetail(LanguageCode.Hinglish), r.ReplyText);
        Assert.True(r.IsClarifyingQuestion);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task Any_planner_is_held_to_the_catalogue_by_the_engine_itself()
    {
        var log = new ListTriggerLog();
        var planner = new RecordingPlanner(RecordingPlanner.ActPacket("transfer_money", "ramesh"));
        var r = await new ConversationEngine(planner, log).TurnAsync("ramesh ko paise bhej do", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.Equal(ConversationReplies.CannotDoYet(LanguageCode.Hinglish), r.ReplyText);
        Assert.Empty(log.Entries);
    }

    [Theory]
    [InlineData("volume_set", "", "level", "30")]
    [InlineData("open_folder", @"D:\Work", null, null)]
    [InlineData("open_app", "tally", null, null)]
    [InlineData("open_website", "youtube.com", null, null)]
    [InlineData("get_battery", "", null, null)]
    public async Task A_catalogue_act_from_the_planner_is_recorded_and_returned(string action, string target, string? key, string? value)
    {
        var log = new ListTriggerLog();
        var args = key is null ? null : new Dictionary<string, string> { [key] = value! };
        var r = await Kit.Engine(Kit.Act("hinglish", action, target, args: args), log).TurnAsync("woh kar do please jo maine bola", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal(action, r.Action!.Action);
        Assert.Single(log.Entries);
        Assert.Equal(TurnOutcomeBy.Model, r.By);
    }

    [Fact]
    public void The_new_engine_lines_are_one_question_in_three_languages_in_the_female_voice()
    {
        foreach (var l in new[] { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish })
            foreach (var line in new[] { ConversationReplies.CannotDoYet(l), ConversationReplies.NeedDetail(l) })
            {
                Assert.Equal(1, line.Count(c => c == '?'));
                Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(line));
            }
    }
}
