// The FAST PATH is a pure optimisation (2026-12-14): it answers ONLY a plain, complete, unambiguous request for one catalogue fact / action,
// with ZERO model calls; every look-alike (extra words, reported speech, negation, a question about the feature, another day, other-person
// talk, low speech-to-text confidence, an app name that is not exactly one installed app) FALLS THROUGH to the planner, which is called and
// decides. The fast path never refuses, never ignores, never blocks.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Reflex;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using Xunit;

namespace VAANI.Tests.Actions;

public class FastPathTests
{
    private static readonly FixedClock Clock = new(new DateTimeOffset(2026, 12, 14, 14, 5, 0, TimeSpan.FromHours(5.5)));

    private static (ConversationEngine Engine, RecordingPlanner Planner, ListTriggerLog Log, DeviceRig Rig) Build(DevicePorts? ports = null)
    {
        var rig = new DeviceRig();
        var planner = new RecordingPlanner(RecordingPlanner.ReplyPacket("planner answered"));
        var log = new ListTriggerLog();
        var p = ports ?? rig.Ports;
        var engine = new ConversationEngine(planner, log, null, new ReflexLane(Clock, p), time: Clock, facts: new SituationFactsReader(Clock, p));
        return (engine, planner, log, rig);
    }

    // ---- plain sentences: answered without a model ----

    [Theory]
    [InlineData("what's the time", "clock_time")]
    [InlineData("what time is it now", "clock_time")]
    [InlineData("Vaani, kitne baje hain?", "clock_time")]
    [InlineData("abhi kya time hua hai", "clock_time")]
    [InlineData("अभी कितने बजे हैं", "clock_time")]
    [InlineData("time batao please", "clock_time")]
    [InlineData("aaj kya date hai", "clock_date")]
    [InlineData("आज कौन सा दिन है", "clock_day")]
    [InlineData("battery kitni bachi hai", "get_battery")]
    [InlineData("how much battery is left", "get_battery")]
    [InlineData("बैटरी कितनी है", "get_battery")]
    [InlineData("volume kitna hai", "get_volume")]
    [InlineData("what is the volume", "get_volume")]
    [InlineData("What is the current volume?", "get_volume")]
    public async Task Plain_fact_questions_are_answered_from_real_readings_with_no_model_call(string text, string handler)
    {
        var (engine, planner, log, _) = Build();
        var r = await engine.TurnAsync(text, Kit.Ctx(LanguageCode.Hinglish));
        Assert.Empty(planner.Sentences);
        Assert.Equal(TurnOutcomeBy.Reflex, r.By);
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.False(string.IsNullOrWhiteSpace(r.ReplyText));
        Assert.Empty(log.Entries);
        _ = handler;
    }

    [Theory]
    [InlineData("volume 50 karo", "volume_set", "", "50")]
    [InlineData("volume pachaas kar do", "volume_set", "", "50")]
    [InlineData("set the volume to 30 percent", "volume_set", "", "30")]
    [InlineData("वॉल्यूम 20 करो", "volume_set", "", "20")]
    [InlineData("That volume to 50%", "volume_set", "", "50")]
    [InlineData("Please volume to 30 percent", "volume_set", "", "30")]
    [InlineData("volume badhao", "volume_up", "", null)]
    [InlineData("thoda awaaz kam karo", "volume_down", "", null)]
    [InlineData("mute kar do", "volume_mute", "", null)]
    [InlineData("unmute", "volume_unmute", "", null)]
    [InlineData("undo the sort", "organize_folder", "last", null)]
    [InlineData("please undo the sort", "organize_folder", "last", null)]
    [InlineData("revert the last organize", "organize_folder", "last", null)]
    [InlineData("pichhla sort wapas karo", "organize_folder", "last", null)]
    [InlineData("downloads kholo", "open_folder", "downloads", null)]
    [InlineData("open my documents folder", "open_folder", "documents", null)]
    [InlineData("डाउनलोड्स खोलो", "open_folder", "downloads", null)]
    [InlineData("notepad kholo", "open_app", "notepad", null)]
    [InlineData("open calculator", "open_app", "calculator", null)]
    [InlineData("chrome kholo", "open_app", "chrome", null)]                       // strong: exactly one installed app has the word
    [InlineData("Vaani, visual studio code kholo", "open_app", "visual studio code", null)]
    [InlineData("tally open karo", "open_app", "tally", null)]
    public async Task Plain_orders_become_a_catalogue_act_recorded_in_the_trigger_log_with_no_model_call(string text, string action, string target, string? level)
    {
        var (engine, planner, log, _) = Build();
        var r = await engine.TurnAsync(text, Kit.Ctx(LanguageCode.Hinglish));
        Assert.Empty(planner.Sentences);
        Assert.Equal(TurnOutcomeBy.Reflex, r.By);
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal(action, r.Action!.Action);
        Assert.Equal(target, r.Action.Target);
        if (level is not null) Assert.Equal(level, r.Action.Args["level"]);
        Assert.True(ActionCatalog.Check(r.Action).Ok);                 // the fast path only ever emits valid catalogue acts
        Assert.Single(log.Entries);                                    // G12: recorded with its trigger
        Assert.NotNull(r.Trigger);
        Assert.False(string.IsNullOrWhiteSpace(r.Why));
    }

    // ---- look-alikes: ALWAYS fall through to the planner (>= 60) ----

    public static IEnumerable<object[]> LookAlikes => new[]
    {
        // reported speech / other-person talk
        "usne kaha time kya hua hai", "he asked me what time it is", "mummy bol rahi thi volume kam karo", "she said open the downloads folder",
        "Ravi ne kaha notepad kholo", "उसने कहा वॉल्यूम बढ़ाओ", "my brother told me to mute it", "papa puch rahe hain battery kitni hai",
        // negation
        "volume mat badhao", "don't open notepad", "downloads mat kholo", "mute mat karo", "volume na badhao", "वॉल्यूम मत बढ़ाओ",
        "never mute the volume", "notepad nahi kholna", "don't tell me the time",
        // a question ABOUT the feature
        "how does the volume work", "volume kaise badhate hain", "what does mute mean", "how do I open the downloads folder",
        "battery kyun jaldi khatam hoti hai", "notepad kaise kholte hain", "why is the volume so low", "can you open apps",
        "kya tum volume badha sakti ho", "mute ka matlab kya hai",
        // another time / a condition
        "kal kitne baje meeting hai", "what time is the meeting", "what time is it in Tokyo", "kal ki date kya thi",
        "agar battery kam ho to batana", "when the volume is low tell me", "tomorrow open the downloads folder",
        // extra words / more than one request
        "open notepad and write a letter", "notepad kholo aur usme likho", "volume 50 karo aur gaana chalao", "open notepad and calculator",
        "downloads kholo aur latest file dikhao", "volume badhao aur screen brightness bhi", "time batao aur weather bhi",
        // not an installed app / not exactly one app / ambiguous verbs
        "crome kholo", "photoshop kholo", "open microsoft", "gaana chalao", "start the car", "darwaza kholo", "khidki kholo",
        "open the door", "run notepad", "notepad chalao",
        // half sentences / mixed intents / unrelated
        "volume", "battery", "open", "kholo", "volume 500 karo", "volume ko thoda sa", "the time", "downloads",
        "I love this song turn it", "play some music", "set an alarm for 6", "remind me at 5 pm", "delete my downloads folder",
        "send the time to Ravi", "what is my battery's brand", "open the folder called secrets on the server",
    }.Select(s => new object[] { s });

    [Theory]
    [MemberData(nameof(LookAlikes))]
    public async Task Look_alikes_fall_through_to_the_planner_which_is_called_exactly_once(string text)
    {
        var (engine, planner, log, rig) = Build();
        var r = await engine.TurnAsync(text, Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(new[] { text }, planner.Sentences);
        Assert.Equal(TurnOutcomeBy.Model, r.By);
        Assert.Equal("planner answered", r.ReplyText);
        Assert.Empty(log.Entries);
        Assert.Empty(rig.Shell.Calls);
        Assert.DoesNotContain(rig.Volume.Calls, c => c.StartsWith("set") || c.StartsWith("mute"));
    }

    [Fact]
    public void There_are_at_least_sixty_look_alikes()
    {
        Assert.True(LookAlikes.Count() >= 60, LookAlikes.Count().ToString());
    }

    [Fact]
    public void The_recogniser_patterns_never_contain_a_doubt_word_so_doubt_always_falls_through()
    {
        // a pattern word that is also a doubt / negation word could never match: the lists must stay disjoint
        Assert.True(ReflexMatcher.PatternWords.Count > 100);
        Assert.Empty(ReflexMatcher.PatternWords.Intersect(ReflexMatcher.DoubtWords));
        Assert.Empty(ReflexMatcher.PatternWords.Intersect(ReflexMatcher.NegationWords));
        foreach (var s in new[] { "why", "kaise", "kyun", "kaha", "bola", "matlab", "agar", "kal", "said" })
            Assert.False(ReflexMatcher.Match("volume " + s).Matched, s);
    }

    // ---- low speech-to-text confidence / unknown confidence ----

    [Theory]
    [InlineData("volume 50 karo")]
    [InlineData("downloads kholo")]
    [InlineData("kitne baje hain")]
    [InlineData("battery kitni hai")]
    [InlineData("thank you")]
    public async Task A_spoken_sentence_heard_with_low_confidence_goes_to_the_planner(string text)
    {
        var (engine, planner, _, _) = Build();
        var r = await engine.TurnAsync(text, Kit.Ctx(LanguageCode.Hinglish) with { InputIsVoice = true, InputConfidence = 0.41 });
        Assert.Single(planner.Sentences);
        Assert.Equal(TurnOutcomeBy.Model, r.By);
    }

    [Fact]
    public async Task A_spoken_order_with_unknown_confidence_goes_to_the_planner_but_a_spoken_fact_question_is_answered()
    {
        var (engine, planner, _, _) = Build();
        var act = await engine.TurnAsync("volume 50 karo", Kit.Ctx(LanguageCode.Hinglish) with { InputIsVoice = true, InputConfidence = null });
        Assert.Equal(TurnOutcomeBy.Model, act.By);
        var fact = await engine.TurnAsync("kitne baje hain", Kit.Ctx(LanguageCode.Hinglish) with { InputIsVoice = true, InputConfidence = null });
        Assert.Equal(TurnOutcomeBy.Reflex, fact.By);
        Assert.Single(planner.Sentences);
    }

    [Fact]
    public async Task A_spoken_order_heard_clearly_takes_the_fast_path()
    {
        var (engine, planner, _, _) = Build();
        var r = await engine.TurnAsync("volume 50 karo", Kit.Ctx(LanguageCode.Hinglish) with { InputIsVoice = true, InputConfidence = 0.93 });
        Assert.Equal(TurnOutcomeBy.Reflex, r.By);
        Assert.Equal("volume_set", r.Action!.Action);
        Assert.Empty(planner.Sentences);
    }

    // ---- no OS access / no model ----

    [Theory]
    [InlineData("battery kitni hai")]
    [InlineData("volume 50 karo")]
    [InlineData("downloads kholo")]
    [InlineData("notepad kholo")]
    public async Task Without_device_ports_device_requests_go_to_the_planner(string text)
    {
        var (engine, planner, _, _) = Build(DevicePorts.None);
        await engine.TurnAsync(text, Kit.Ctx(LanguageCode.Hinglish));
        Assert.Single(planner.Sentences);
    }

    [Theory]
    [InlineData(LanguageCode.Hinglish)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.English)]
    public async Task No_model_and_no_fast_path_match_says_honestly_that_she_did_not_act(LanguageCode lang)
    {
        var rig = new DeviceRig();
        var engine = new ConversationEngine(new RecordingPlanner(null, PlannerErrors.NoModel), new ListTriggerLog(), null, new ReflexLane(Clock, rig.Ports), time: Clock);
        var r = await engine.TurnAsync("volume mat badhao, bas bata do kitna hai", Kit.Ctx(lang));
        Assert.True(r.Degraded);
        Assert.Equal(ConversationReplies.Degraded(lang), r.ReplyText);
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.Null(r.Action);
        Assert.Empty(rig.Shell.Calls);
    }

    [Fact]
    public async Task A_fast_path_hit_makes_zero_calls_on_a_real_model_gateway_delegate()
    {
        var calls = 0;
        var rig = new DeviceRig();
        var planner = new ModelConversationPlanner(Kit.Model(Kit.Reply("hinglish", "x"), () => Interlocked.Increment(ref calls)));
        var engine = new ConversationEngine(planner, new ListTriggerLog(), null, new ReflexLane(Clock, rig.Ports), time: Clock);
        foreach (var t in new[] { "kitne baje hain", "battery kitni hai", "volume 30 karo", "downloads kholo", "chrome kholo", "aaj kya date hai" })
            await engine.TurnAsync(t, Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(0, calls);
        await engine.TurnAsync("volume kaise badhate hain", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task The_fast_path_reads_the_real_clock_and_battery_never_a_made_up_value()
    {
        var (engine, _, _, rig) = Build();
        var t = await engine.TurnAsync("kitne baje hain", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Contains("2:05", t.ReplyText);
        Assert.Equal("Abhi dopahar ke do baj kar paanch minute hue hain.", t.SpokenText);
        var b = await engine.TurnAsync("battery kitni hai", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Contains("80", b.ReplyText);
        Assert.True(rig.Power.Reads >= 1);
    }

    [Fact]
    public void An_app_check_that_throws_is_a_no_match_not_a_crash()
    {
        Assert.False(ReflexMatcher.Match("notepad kholo", _ => throw new InvalidOperationException()).Matched);
        Assert.False(ReflexMatcher.Match("notepad kholo").Matched);                     // no check = app opening never matched here
    }
}
