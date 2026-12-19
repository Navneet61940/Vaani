// FX 2026-12-14, acceptance run 3 class E3 (the self brain, Qwen3.5-2B): claimed effects / attempts / searches, repeated questions, volume_up for a
// voice switch, and light acts that must reach the ask-first card (through the REAL engine + ladder + TurnExecutor with a fake self brain).
using VAANI.Brain.Conversation;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Models;
using VAANI.Tests.Actions;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.SelfBrainLadder;
using VAANI.Wiring.Actions;
using Xunit;

namespace VAANI.Tests.FxWave;

public class FxSelfBrainTests
{
    private static BrainLadder Ladder(ScriptedSelfBrain self, bool web = true) =>
        new(new RecordingPlanner(null, PlannerErrors.ModelFailed), self.CallAsync, () => web);

    [Theory]
    [InlineData("Delhi mein aaj mausam kaisa hai? Main search kar rahi hoon.")]
    [InlineData("Main internet par dekh rahi hoon.")]
    [InlineData("I'm searching for it now.")]
    [InlineData("I am looking it up.")]
    [InlineData("मैं खोज रही हूँ।")]
    [InlineData("Ek minute, main dhoondh rahi hoon.")]
    public void Saying_she_is_searching_is_turned_into_a_real_search(string reply) =>
        Assert.Equal(SelfBrainReplyVerdict.Search, SelfBrainReplyGuard.Check(reply, "aaj mausam kaisa hai", LanguageCode.Hinglish).Verdict);

    [Theory]
    [InlineData("Mic ki settings kholne ke liye maine settings page par jaane ki koshish ki, lekin abhi koi option nahi dikha.")]
    [InlineData("Maine notepad khol diya.")]
    [InlineData("I have opened the settings.")]
    [InlineData("I tried to change the voice.")]
    [InlineData("मैंने कोशिश की पर नहीं हुआ।")]
    public void A_claimed_effect_or_attempt_is_removed_and_the_honest_line_added(string reply)
    {
        var r = SelfBrainReplyGuard.Check(reply, "mic ki settings khol do", LanguageCode.Hinglish);
        Assert.Equal(SelfBrainReplyVerdict.Repaired, r.Verdict);
        Assert.Contains("Saaf bata doon", r.Reply);
    }

    [Theory]
    [InlineData("Main Hindi mein baat kar rahi hoon, karungi.", LanguageCode.Hinglish, "bhasha ki setting")]
    [InlineData("I am now speaking Hindi.", LanguageCode.English, "language setting")]
    public void A_claimed_language_switch_gets_the_language_honest_line(string reply, LanguageCode lang, string expected)
    {
        var r = SelfBrainReplyGuard.Check(reply, "apni bhasha hindi kar do", lang);
        Assert.Equal(SelfBrainReplyVerdict.Repaired, r.Verdict);
        Assert.Contains(expected, r.Reply);
    }

    [Fact]
    public void An_echo_of_the_question_is_dropped()
    {
        var r = SelfBrainReplyGuard.Check("Awaaz wapas Piper wali kar do? Main Vaani hoon.", "Awaaz wapas Piper wali kar do", LanguageCode.Hinglish);
        Assert.Equal(SelfBrainReplyVerdict.Repaired, r.Verdict);
        Assert.DoesNotContain("wali kar do?", r.Reply);
        Assert.Contains("Main Vaani hoon", r.Reply);
    }

    [Theory]
    [InlineData("Ek hafte mein saat din hote hain.")]
    [InlineData("Namaste! Main aapki kya madad karun?")]
    [InlineData("15 aur 27 milkar 42 hote hain.")]
    [InlineData("I can help with that.")]
    public void A_clean_reply_is_unchanged(string reply)
    {
        var r = SelfBrainReplyGuard.Check(reply, "hello", LanguageCode.Hinglish);
        Assert.Equal(SelfBrainReplyVerdict.Clean, r.Verdict);
        Assert.Equal(reply, r.Reply);
    }

    [Theory]
    [InlineData("Ek hafte mein kitne din hote hain?", "Ek hafte mein kitne din hote hain", true)]
    [InlineData("Ek hafte mein saat din.", "Ek hafte mein kitne din hote hain", false)]
    [InlineData("ok", "ok", false)]
    public void The_echo_check(string reply, string sentence, bool echo) => Assert.Equal(echo, SelfBrainReplyGuard.IsEcho(reply, sentence));

    [Theory]
    [InlineData("volume_up", "Apni awaaz Windows wali kar do", false)]
    [InlineData("volume_up", "awaaz Piper wali kar do", false)]
    [InlineData("volume_down", "change your voice", false)]
    [InlineData("volume_up", "awaaz badha do", true)]
    [InlineData("volume_up", "volume tez karo", true)]
    [InlineData("volume_set", "volume 20 kar do", true)]
    [InlineData("volume_set", "kar do", true)]
    [InlineData("volume_mute", "mute karo", true)]
    [InlineData("settings_set", "Apni awaaz Windows wali kar do", true)]
    [InlineData("open_app", "notepad kholo", true)]
    public void A_volume_act_for_a_voice_change_does_not_fit(string action, string sentence, bool fits) =>
        Assert.Equal(fits, SelfBrainReplyGuard.VolumeActFits(action, sentence));

    [Fact]
    public async Task The_ladder_asks_instead_of_turning_up_the_volume_for_a_voice_switch()
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("act", "", "volume_up") };
        var r = await Ladder(self).PlanAsync("Apni awaaz Windows wali kar do", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Equal(TurnKind.Reply, r.Plan!.Kind);
        Assert.True(r.Plan.IsClarifyingQuestion);
        Assert.Contains("Piper ya Windows", r.Plan.ReplyText);
        Assert.Contains("selfbrain:volume_without_cue", r.LadderSteps);
    }

    [Fact]
    public async Task A_claimed_search_reply_becomes_the_internet_rung()
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("reply", "Aaj Jaipur ka mausam kaisa hai? Main search kar rahi hoon.") };
        var r = await Ladder(self).PlanAsync("Aaj Jaipur ka mausam kaisa hai?", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Equal(TurnKind.Act, r.Plan!.Kind);
        Assert.Equal("web_search", r.Plan.Action!.Action);
        Assert.Contains("selfbrain:claimed_search", r.LadderSteps);
    }

    [Fact]
    public async Task A_claimed_attempt_never_reaches_the_person_as_true()
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("reply", "Maine settings page par jaane ki koshish ki. Aur kya madad karun?") };
        var r = await Ladder(self).PlanAsync("mic ki settings khol do", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.DoesNotContain("koshish ki", r.Plan!.ReplyText);
        Assert.Contains("Saaf bata doon", r.Plan.ReplyText);
    }

    [Fact]
    public void The_self_brain_reads_earlier_lines_as_context_only()
    {
        var p = SelfBrainPrompt.BuildUserPrompt("tum kaun ho", Kit.Ctx(LanguageCode.Hinglish, recent: new[] { new RecentTurn("person", "Aaj Jaipur ka mausam kaisa hai?") }));
        Assert.Contains("\"earlier\"", p);
        Assert.Contains("Aaj Jaipur", p);
        Assert.Contains("never answer or repeat them", SelfBrainPrompt.System);
        Assert.Contains("settings_set target \\\"voice\\\"".Replace("\\\"", "\""), SelfBrainPrompt.System);
        Assert.True(SelfBrainPrompt.System.Length < 3600, "self brain system " + SelfBrainPrompt.System.Length);
    }

    public static IEnumerable<object[]> LightActs() => new[]
    {
        new object[] { "settings_set", "voice", "value", "windows" },
        new object[] { "open_settings_page", "microphone", "", "" },
        new object[] { "volume_set", "", "level", "30" },
        new object[] { "open_app", "notepad", "", "" },
    };

    /// <summary>The REAL engine + ladder + TurnExecutor: a light act of the small brain is held for the person's yes (the ask-first card), never run at once.</summary>
    [Theory]
    [MemberData(nameof(LightActs))]
    public async Task A_self_brain_light_act_reaches_the_ask_first_card(string action, string target, string key, string value)
    {
        var args = key.Length == 0 ? null : new Dictionary<string, string> { [key] = value };
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("act", "", action, target, args) };
        var engine = new ConversationEngine(Ladder(self, web: false), new ListTriggerLog());
        var result = await engine.TurnAsync("woh wala kaam abhi kar do na please", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Act, result.Kind);
        Assert.True(result.MustConfirm);
        var store = new FakeSettingsStore();
        var rig = new ExecRig(new SettingsSetHandler(store), new OpenSettingsPageHandler(new FakePageOpener()));
        VAANI.Wiring.ConfirmRequest? card = null;
        rig.Exec.ConfirmRequested += c => card = c;
        var o = await rig.Exec.ExecuteAsync(result, "t1", CancellationToken.None);
        Assert.True(o.NeedsConfirmation);
        Assert.NotNull(card);
        Assert.EndsWith("?", card!.PlainQuestion);
        Assert.Empty(store.Writes);
        Assert.DoesNotContain(rig.Audit.Rows, r => r.Outcome is "authorized" or "done");
    }
}
