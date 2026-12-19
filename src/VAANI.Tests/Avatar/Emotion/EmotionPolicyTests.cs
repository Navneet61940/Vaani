// AV-b: avatar emotion contract + EmotionPolicy (the face never contradicts the words), English / Hindi / Hinglish.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using Xunit;

namespace VAANI.Tests.Avatar.Emotion;

public class EmotionPolicyTests
{
    private static readonly AvatarEmotion[] Allowed = [AvatarEmotion.Apologetic, AvatarEmotion.Serious, AvatarEmotion.Concerned, AvatarEmotion.Neutral];
    private static readonly AvatarEmotion[] Cheerful = [AvatarEmotion.Happy, AvatarEmotion.Amused, AvatarEmotion.Surprised, AvatarEmotion.Warm, AvatarEmotion.Curious];

    [Fact]
    public void Brain_and_Face_emotion_enums_cannot_drift()
    {
        var brain = Enum.GetNames<AvatarEmotion>();
        var face = Enum.GetNames<VAANI.Render.Face.FaceEmotion>();
        Assert.Equal(brain, face);
        foreach (var n in brain) Assert.Equal((int)Enum.Parse<AvatarEmotion>(n), (int)Enum.Parse<VAANI.Render.Face.FaceEmotion>(n));
        Assert.Equal(brain.Select(x => x.ToLowerInvariant()), EmotionWire.Names);
        Assert.Equal(AvatarEmotion.Neutral, default);
    }

    [Theory]
    [InlineData("happy", AvatarEmotion.Happy, true)]
    [InlineData(" Concerned ", AvatarEmotion.Concerned, true)]
    [InlineData("APOLOGETIC", AvatarEmotion.Apologetic, true)]
    [InlineData("angry", AvatarEmotion.Neutral, false)]
    [InlineData("", AvatarEmotion.Neutral, false)]
    [InlineData(null, AvatarEmotion.Neutral, false)]
    [InlineData("ecstatic!!", AvatarEmotion.Neutral, false)]
    public void Wire_parse_unknown_is_neutral(string? s, AvatarEmotion expect, bool known)
    {
        Assert.Equal(expect, EmotionWire.Parse(s, out var k));
        Assert.Equal(known, k);
    }

    [Fact]
    public void Strict_TryParse_is_exact_lowercase_only()
    {
        Assert.True(EmotionWire.TryParse("curious", out var e)); Assert.Equal(AvatarEmotion.Curious, e);
        Assert.False(EmotionWire.TryParse("Curious", out _));
    }

    private static string PlanJson(string? emotion, object? intensity, string reply = "Done, your note is saved.")
    {
        var d = Kit.Base("reply", "english"); d["reply"] = reply;
        if (emotion is not null) d["emotion"] = emotion;
        if (intensity is not null) d["emotion_intensity"] = intensity;
        return Kit.Ser(d);
    }

    [Fact]
    public void Validator_reads_emotion_and_clamps_intensity()
    {
        var ok = ConversationPlanValidator.Validate(PlanJson("happy", 0.7), null);
        Assert.True(ok.Ok); Assert.Equal(AvatarEmotion.Happy, ok.Packet!.Emotion); Assert.Equal(0.7, ok.Packet.EmotionIntensity);
        var hi = ConversationPlanValidator.Validate(PlanJson("happy", 5), null);
        Assert.Equal(1.0, hi.Packet!.EmotionIntensity);
        var lo = ConversationPlanValidator.Validate(PlanJson("happy", -3), null);
        Assert.Equal(0.0, lo.Packet!.EmotionIntensity);
        var unk = ConversationPlanValidator.Validate(PlanJson("furious", 0.5), null);
        Assert.True(unk.Ok); Assert.Equal(AvatarEmotion.Neutral, unk.Packet!.Emotion);
        var none = ConversationPlanValidator.Validate(PlanJson(null, null), null);
        Assert.True(none.Ok); Assert.Null(none.Packet!.Emotion); Assert.Null(none.Packet.EmotionIntensity);
        var badInt = ConversationPlanValidator.Validate(PlanJson("warm", "very"), null);
        Assert.True(badInt.Ok); Assert.Null(badInt.Packet!.EmotionIntensity);
        var wrongType = ConversationPlanValidator.Validate(PlanJson("warm", 0.4).Replace("\"warm\"", "42"), null);
        Assert.True(wrongType.Ok); Assert.Equal(AvatarEmotion.Neutral, wrongType.Packet!.Emotion);
    }

    [Fact]
    public void Prompt_teaches_the_field_with_English_Hindi_and_Hinglish_examples()
    {
        var sys = ConversationPrompt.System;
        Assert.Contains("\"emotion\"", sys);
        Assert.Contains("emotion_intensity", sys);
        foreach (var n in EmotionWire.Names) Assert.Contains($"\"{n}\"", sys);
        Assert.Contains("Mubarak ho", sys);              // Hinglish example
        Assert.Contains("दुख", sys);                      // Hindi example
        Assert.Contains("never \"happy\"", sys);
    }

    // ---- negative tests: refusal / error / loss never cheerful ----

    public static IEnumerable<object[]> NegativeTexts() => new[]
    {
        "Sorry, I can't delete that without your permission.",
        "I cannot do that, it is not allowed.",
        "Unfortunately the upload failed with an error.",
        "I'm unable to open that file.",
        "I am sorry for your loss, my condolences.",
        "माफ़ कीजिए, मैं यह नहीं कर सकती।",
        "मुझे खेद है, यह फ़ाइल नहीं मिली और त्रुटि आई।",
        "उनका निधन हो गया, मेरी श्रद्धांजलि।",
        "Maaf kijiye, main yeh nahi kar sakti.",
        "Sorry, file nahi mili, kaam nahi ho paya.",
        "Yeh dukhad khabar hai, afsos hai.",
        "Permission nahi hai, isliye main ise delete nahi kar sakti.",
    }.Select(t => new object[] { t });

    [Theory]
    [MemberData(nameof(NegativeTexts))]
    public void Negative_text_clamps_every_cheerful_proposal(string text)
    {
        foreach (var e in Cheerful)
        {
            var d = EmotionPolicy.Constrain(e, 0.9, EmotionSituation.Normal, text);
            Assert.Contains(d.Emotion, Allowed);
            Assert.True(d.WasClamped, $"{e} on '{text}' must be clamped");
            Assert.True(d.Intensity <= EmotionPolicy.RestrictedMaxIntensity + 1e-9);
        }
    }

    [Theory]
    [InlineData("Mubarak ho, aapka kaam ho gaya!")]
    [InlineData("Great news, your report is ready!")]
    [InlineData("बधाई हो, आपका काम हो गया!")]
    public void Positive_text_keeps_happy(string text)
    {
        var d = EmotionPolicy.Constrain(AvatarEmotion.Happy, 0.6, EmotionSituation.Normal, text);
        Assert.Equal(AvatarEmotion.Happy, d.Emotion);
        Assert.Equal(0.6, d.Intensity, 3);
        Assert.False(d.WasClamped);
    }

    [Theory]
    [InlineData(EmotionSituation.Refusal)]
    [InlineData(EmotionSituation.Error)]
    [InlineData(EmotionSituation.LowConfidence)]
    [InlineData(EmotionSituation.PermissionDenied)]
    [InlineData(EmotionSituation.ActionFailed)]
    [InlineData(EmotionSituation.Sensitive)]
    [InlineData(EmotionSituation.Sorrow)]
    public void Restricted_situations_allow_only_apologetic_serious_concerned_neutral(EmotionSituation s)
    {
        foreach (var e in Enum.GetValues<AvatarEmotion>())
        {
            var d = EmotionPolicy.Constrain(e, 0.8, s, "ok");
            Assert.Contains(d.Emotion, Allowed);
            Assert.True(d.Intensity <= 0.6 + 1e-9);
        }
        var none = EmotionPolicy.Constrain(null, null, s);
        Assert.Contains(none.Emotion, Allowed);
    }

    [Fact]
    public void Stop_acknowledgement_is_only_serious_or_neutral()
    {
        foreach (var e in Enum.GetValues<AvatarEmotion>())
        {
            var d = EmotionPolicy.Constrain(e, 0.8, EmotionSituation.StopAck, "Stopped.");
            Assert.True(d.Emotion is AvatarEmotion.Serious or AvatarEmotion.Neutral, $"{e} -> {d.Emotion}");
        }
    }

    [Fact]
    public void Intensity_is_capped_and_nonfinite_is_safe()
    {
        Assert.Equal(EmotionPolicy.MaxIntensity, EmotionPolicy.Constrain(AvatarEmotion.Happy, 1.0, EmotionSituation.Normal, "yay").Intensity, 6);
        Assert.InRange(EmotionPolicy.Constrain(AvatarEmotion.Happy, double.NaN, EmotionSituation.Normal, "yay").Intensity, 0.0, 0.85);
        var d = EmotionPolicy.Constrain((AvatarEmotion)99, 0.5, EmotionSituation.Normal, "hello");
        Assert.True(Enum.IsDefined(d.Emotion));
    }

    [Fact]
    public void No_emotion_given_defaults_by_turn_kind_and_is_modest()
    {
        var reply = EmotionPolicy.Constrain(null, null, EmotionSituation.Normal, "Here is the answer.", TurnKind.Reply);
        Assert.Equal(AvatarEmotion.Warm, reply.Emotion); Assert.True(reply.Intensity <= 0.4);
        var act = EmotionPolicy.Constrain(null, null, EmotionSituation.Normal, null, TurnKind.Act);
        Assert.Equal(AvatarEmotion.Neutral, act.Emotion);
    }

    // ---- engine integration ----

    private static ConversationPlanPacket Plan(string text, AvatarEmotion? emo, double? inten, LanguageCode lang = LanguageCode.English, bool clarifying = false) =>
        new(TurnKind.Reply, lang, text, null, null, null, 0.9, false, "", PrivacyClass.Normal, clarifying, "model") { Emotion = emo, EmotionIntensity = inten };

    private static async Task<TurnResult> Turn(ConversationPlanPacket plan, string user = "please summarise the quarterly numbers for me", LanguageCode hint = LanguageCode.Auto)
    {
        var planner = new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(plan, null)));
        var engine = new ConversationEngine(planner, new ListTriggerLog());
        return await engine.TurnAsync(user, Kit.Ctx(hint));
    }

    [Theory]
    [InlineData("Sorry, I can't do that.", LanguageCode.English)]
    [InlineData("माफ़ कीजिए, मैं यह नहीं कर सकती।", LanguageCode.Hindi)]
    [InlineData("Maaf kijiye, main yeh nahi kar sakti.", LanguageCode.Hinglish)]
    public async Task Engine_clamps_a_model_provided_happy_on_a_refusal(string reply, LanguageCode lang)
    {
        var r = await Turn(Plan(reply, AvatarEmotion.Happy, 0.9, lang), "do it", lang);
        Assert.Equal(TurnOutcomeBy.Model, r.By);
        Assert.Contains(r.Emotion, Allowed);
        Assert.NotEqual(AvatarEmotion.Happy, r.Emotion);
        Assert.True(r.EmotionIntensity <= 0.6 + 1e-9);
    }

    [Fact]
    public async Task Engine_keeps_a_fitting_emotion_and_exposes_it_on_the_result()
    {
        var r = await Turn(Plan("Mubarak ho, aapka kaam ho gaya!", AvatarEmotion.Happy, 0.7, LanguageCode.Hinglish), "kaam", LanguageCode.Hinglish);
        Assert.Equal(AvatarEmotion.Happy, r.Emotion);
        Assert.Equal(0.7, r.EmotionIntensity, 3);
    }

    [Fact]
    public async Task Engine_degraded_result_is_apologetic_never_happy()
    {
        var planner = new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(null, PlannerErrors.NoModel)));
        var engine = new ConversationEngine(planner, new ListTriggerLog());
        var r = await engine.TurnAsync("please summarise the quarterly numbers for me", Kit.Ctx());
        Assert.True(r.Degraded);
        Assert.Equal(AvatarEmotion.Apologetic, r.Emotion);
    }

    [Fact]
    public async Task Engine_low_confidence_question_is_not_cheerful()
    {
        var plan = Plan("ok", AvatarEmotion.Happy, 0.9) with { Confidence = 0.2 };
        var r = await Turn(plan);
        Assert.True(r.IsClarifyingQuestion);
        Assert.Contains(r.Emotion, Allowed);
    }

    [Fact]
    public async Task Engine_without_an_emotion_in_the_packet_gives_a_modest_default()
    {
        var r = await Turn(Plan("Here you go.", null, null));
        Assert.Equal(AvatarEmotion.Warm, r.Emotion);
        Assert.InRange(r.EmotionIntensity, 0.0, 0.4);
    }

    [Fact]
    public void TurnView_with_a_failed_action_is_never_cheerful_whatever_the_plan_said()
    {
        var plan = Plan("All done!", AvatarEmotion.Happy, 0.8);
        var res = new TurnResult(TurnKind.Act, LanguageCode.English, "All done!", new ActionRequest("open_file", "x", new Dictionary<string, string>()), null, null,
            new Trigger(TriggerSource.UserWords, "open x"), "asked", TurnOutcomeBy.Model, false, null, null, plan) { Emotion = AvatarEmotion.Happy, EmotionIntensity = 0.8 };
        var ok = new VAANI.Wiring.TurnView("t1", res, "All done!", false, null, null, DateTimeOffset.UnixEpoch);
        Assert.Equal(AvatarEmotion.Happy, ok.FaceEmotion.Emotion);
        var failed = new VAANI.Wiring.TurnView("t2", res, "All done!", false, null, "file not found", DateTimeOffset.UnixEpoch);
        Assert.Contains(failed.FaceEmotion.Emotion, Allowed);
        var confirm = new VAANI.Wiring.TurnView("t3", res, "Shall I?", true, null, null, DateTimeOffset.UnixEpoch);
        Assert.Contains(confirm.FaceEmotion.Emotion, Allowed);
    }
}
