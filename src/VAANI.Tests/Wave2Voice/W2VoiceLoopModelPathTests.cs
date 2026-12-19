using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Voice;
using Xunit;

namespace VAANI.Tests.Wave2Voice;

public class W2VoiceLoopModelPathTests
{
    private static readonly float[] Silence = new float[1600];

    private static VoiceLoopController Loop(Func<LanguageModelRequest, CancellationToken, Task<string>>? model) =>
        new(null, new LanguageUnderstandingService(model, TimeSpan.FromMilliseconds(200)));

    [Theory]
    [InlineData("hey vaani what is the time", "english", LanguageCode.English)]
    [InlineData("हे वाणी आज का मौसम बताओ", "hindi", LanguageCode.Hindi)]
    [InlineData("vaani ji mera status batao", "hinglish", LanguageCode.Hinglish)]
    public async Task Standby_ModelAddressedWithName_Accepts(string text, string lang, LanguageCode expected)
    {
        var loop = Loop(W2Fakes.Always(W2Fakes.Ans(lang, "none", "yes", 0.95)));
        loop.SetLanguagePreference(expected);   // the person's language setting (owner 2026-12-13: never detected from the words)
        var d = await loop.EvaluateVoiceInputAsync(text, Silence);
        Assert.True(d.Accepted);
        Assert.True(d.WakeWordMatched);
        Assert.Equal("model", d.By);
        Assert.Equal(expected, d.ResolvedLanguage);
        Assert.Equal(VoiceLoopState.Listening, loop.State);
    }

    [Theory]
    [InlineData("Vaani is a character in the Mahabharata", "english")]
    [InlineData("वाणी महाभारत की पात्र है", "hindi")]
    [InlineData("vaani mahabharat ki patra hai", "hinglish")]
    [InlineData("usne kaha vaani ko bulao", "hinglish")]
    public async Task Standby_AboutVaani_StaysInStandby(string text, string lang)
    {
        var loop = Loop(W2Fakes.Always(W2Fakes.Ans(lang, "none", "no", 0.95)));
        var d = await loop.EvaluateVoiceInputAsync(text, Silence);
        Assert.False(d.Accepted);
        Assert.Equal("model", d.By);
        Assert.Equal(VoiceLoopState.Standby, loop.State);
    }

    [Fact]
    public async Task Standby_ModelSaysYesOnNameFreeSentence_DoesNotWake()
    {
        var loop = Loop(W2Fakes.Always(W2Fakes.Ans("english", "none", "yes", 1.0)));
        var d = await loop.EvaluateVoiceInputAsync("what is the time", Silence);
        Assert.False(d.Accepted);
        Assert.Equal(VoiceLoopState.Standby, loop.State);
    }

    [Fact]
    public async Task ModelDown_UsesRules_LabelledAndSafe()
    {
        var loop = Loop((_, _) => throw new InvalidOperationException("down"));
        var about = await loop.EvaluateVoiceInputAsync("vaani mahabharat ki patra hai", Silence);
        Assert.False(about.Accepted);
        Assert.Equal("rules", about.By);
        Assert.Equal(LanguageUnderstandingError.ModelFailed, about.UnderstandingError);

        var wake = await loop.EvaluateVoiceInputAsync("hey vaani hindi mein bolo", Silence);
        Assert.True(wake.Accepted);
        Assert.Equal("rules", wake.By);
        Assert.Equal(LanguageCode.Hindi, loop.ActiveLanguage);
    }

    [Fact]
    public async Task NoUnderstandingAttached_AsyncUsesRules()
    {
        var loop = new VoiceLoopController();
        Assert.False(loop.HasLanguageUnderstanding);
        var d = await loop.EvaluateVoiceInputAsync("हे वाणी", Silence);
        Assert.True(d.Accepted);
        Assert.Equal("rules", d.By);
    }

    [Fact]
    public async Task ThrowingUnderstandingImplementation_DoesNotCrashTheLoop()
    {
        var loop = new VoiceLoopController(null, new ThrowingUnderstanding());
        var d = await loop.EvaluateVoiceInputAsync("hey vaani", Silence);
        Assert.True(d.Accepted);
        Assert.Equal("rules", d.By);
        Assert.Equal(LanguageUnderstandingError.ModelFailed, d.UnderstandingError);
    }

    [Fact]
    public async Task ActiveConversation_SwitchToSomeoneElse_DoesNotChangeLanguage()
    {
        var loop = Loop(W2Fakes.Always(W2Fakes.Ans("hinglish", "hindi", "no", 0.95)));
        loop.SetState(VoiceLoopState.Listening);
        loop.SetLanguagePreference(LanguageCode.English);
        var d = await loop.EvaluateVoiceInputAsync("beta, hindi mein bolo dadi se", Silence);
        Assert.True(d.Accepted);   // in an active conversation no wake is needed
        Assert.Equal(LanguageCode.English, loop.ActiveLanguage);
        Assert.False(d.Language!.SwitchApplied);
    }

    [Fact]
    public async Task ActiveConversation_ModelSwitch_SetsPreference()
    {
        var loop = Loop(W2Fakes.Always(W2Fakes.Ans("hindi", "hindi", "yes", 0.9)));
        loop.SetState(VoiceLoopState.Listening);
        var d = await loop.EvaluateVoiceInputAsync("हिंदी में बोलो", Silence);
        Assert.True(d.Accepted);
        Assert.Equal(LanguageCode.Hindi, d.ResolvedLanguage);
        Assert.Equal(LanguageCode.Hindi, loop.ActiveLanguage);
    }

    [Fact]
    public async Task MicOff_NoModelCall()
    {
        var calls = 0;
        var loop = Loop((_, _) => { calls++; return Task.FromResult(W2Fakes.Ans("english", "none", "yes", 1)); });
        loop.SetState(VoiceLoopState.MicOff);
        var d = await loop.EvaluateVoiceInputAsync("hey vaani", Silence);
        Assert.False(d.Accepted);
        Assert.Equal("none", d.By);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task UnauthorizedSpeaker_NoModelCall()
    {
        var verifier = new SpeakerVerificationService();
        verifier.EnrollFromSamples("owner", "Owner", [VAANI.Tests.AppInteract.A3aAudio.Owner()]);
        var calls = 0;
        var loop = new VoiceLoopController(verifier, new LanguageUnderstandingService((_, _) => { calls++; return Task.FromResult(W2Fakes.Ans("english", "none", "yes", 1)); }));
        var d = await loop.EvaluateVoiceInputAsync("hey vaani open mail", VAANI.Tests.AppInteract.A3aAudio.Stranger());
        Assert.False(d.Accepted);
        Assert.Equal(0, calls);
    }

    // ---- sync (degraded) surface keeps its contract ----

    [Theory]
    [InlineData("hey vaani", true)]
    [InlineData("hi vaanee", true)]
    [InlineData("हे वाणी", true)]
    [InlineData("vaani is a character in the Mahabharata", false)]
    [InlineData("usne kaha hey vaani bolo", false)]
    [InlineData("hey country", false)]
    public void ContainsWakeWord_IsRulesPath(string text, bool expected) => Assert.Equal(expected, VoiceLoopController.ContainsWakeWord(text));

    [Fact]
    public void SyncEvaluate_CarriesRulesLabel()
    {
        var d = new VoiceLoopController().EvaluateVoiceInput("hey vaani", Silence);
        Assert.True(d.Accepted);
        Assert.Equal("rules", d.By);
        Assert.NotNull(d.Language);
    }

    [Fact]
    public void ResolveTurnLanguage_ReportedSwitch_DoesNotChangePreference()
    {
        var loop = new VoiceLoopController();
        loop.SetLanguagePreference(LanguageCode.English);
        var lang = loop.ResolveTurnLanguage("usne kaha hindi mein bolo", out var changed);
        Assert.False(changed);
        Assert.Equal(LanguageCode.English, lang);
        lang = loop.ResolveTurnLanguage("हिंदी में बोलो", out changed);
        Assert.True(changed);
        Assert.Equal(LanguageCode.Hindi, lang);
    }

    private sealed class ThrowingUnderstanding : ILanguageUnderstanding
    {
        public Task<LanguageUnderstandingResult> UnderstandAsync(string? utterance, CancellationToken ct = default) => throw new InvalidOperationException("broken");
    }
}
