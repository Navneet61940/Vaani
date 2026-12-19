using VAANI.MicLab.Content;
using VAANI.MicLab.Core;
using VAANI.Native.Tts;
using Xunit;

namespace VAANI.Tests.MicLab.Lab;

public class SyntheticSpeechTests
{
    private sealed class FakeCatalog(params VoiceInfo[] voices) : IVoiceCatalog
    {
        public VoiceInventory Probe() => new(voices);
    }

    private sealed class FakeEngine(TtsEngineKind kind, int rate = 22050, double seconds = 1.0, bool fail = false) : ISpeechSynthEngine
    {
        public TtsEngineKind Kind => kind;
        public List<(string voice, string text)> Calls { get; } = new();
        public Task<SynthOutput> SynthesizeAsync(VoiceInfo voice, string text, double r, CancellationToken ct)
        {
            Calls.Add((voice.DisplayName, text));
            if (fail) throw new InvalidOperationException("engine exploded");
            var pcm = new short[(int)(rate * seconds)];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(8000 * Math.Sin(2 * Math.PI * 220 * i / rate));
            return Task.FromResult(new SynthOutput(PcmWavData.Build(pcm, rate), Array.Empty<TtsTimingEvent>()));
        }
    }

    private static VoiceInfo V(string name, string tag, TtsEngineKind k = TtsEngineKind.OneCore) => new(k, "id-" + name, name, tag, "Female");

    [Fact]
    public async Task English_is_resampled_to_16k_mono()
    {
        var eng = new FakeEngine(TtsEngineKind.OneCore, rate: 22050, seconds: 1.0);
        var s = new WindowsSyntheticSpeech(new FakeCatalog(V("Zira", "en-US")), new[] { eng });
        var a = await s.SynthesizeAsync("hello", LabLanguage.English, CancellationToken.None);
        Assert.True(a.Ok, a.Error);
        Assert.InRange(a.Pcm16k.Length, 15900, 16100);
        Assert.Contains("Zira", a.VoiceName);
        Assert.Contains(a.Pcm16k, x => Math.Abs(x) > 1000);
    }

    [Fact]
    public async Task English_prefers_en_IN_then_onecore()
    {
        var eng = new FakeEngine(TtsEngineKind.OneCore);
        var sapi = new FakeEngine(TtsEngineKind.Sapi);
        var s = new WindowsSyntheticSpeech(new FakeCatalog(V("David", "en-US"), V("Heera", "en-IN", TtsEngineKind.Sapi), V("Neerja", "en-IN")), new ISpeechSynthEngine[] { eng, sapi });
        var a = await s.SynthesizeAsync("hello", LabLanguage.English, CancellationToken.None);
        Assert.True(a.Ok);
        Assert.Contains("Neerja", a.VoiceName);
        Assert.Single(eng.Calls);
        Assert.Empty(sapi.Calls);
    }

    [Fact]
    public async Task Hindi_without_hindi_voice_fails_honestly_naming_language_and_install_step()
    {
        var eng = new FakeEngine(TtsEngineKind.OneCore);
        var s = new WindowsSyntheticSpeech(new FakeCatalog(V("Zira", "en-US")), new[] { eng });
        var a = await s.SynthesizeAsync("नमस्ते", LabLanguage.Hindi, CancellationToken.None);
        Assert.False(a.Ok);
        Assert.Empty(a.Pcm16k);
        Assert.Contains("Hindi", a.Error);
        Assert.Contains("Settings > Time & language > Speech", a.Error);
        Assert.Empty(eng.Calls);
    }

    [Fact]
    public async Task No_voices_at_all_fails_for_every_language()
    {
        var s = new WindowsSyntheticSpeech(new FakeCatalog(), new[] { new FakeEngine(TtsEngineKind.OneCore) });
        foreach (var l in new[] { LabLanguage.English, LabLanguage.Hindi, LabLanguage.Hinglish })
        {
            var a = await s.SynthesizeAsync("x", l, CancellationToken.None);
            Assert.False(a.Ok, l.ToString());
            Assert.False(string.IsNullOrWhiteSpace(a.Error));
        }
    }

    [Fact]
    public async Task Hinglish_uses_hindi_voice_when_present_and_says_so()
    {
        var s = new WindowsSyntheticSpeech(new FakeCatalog(V("Neerja", "en-IN"), V("Kalpana", "hi-IN")), new[] { new FakeEngine(TtsEngineKind.OneCore) });
        var a = await s.SynthesizeAsync("kal subah saat baje", LabLanguage.Hinglish, CancellationToken.None);
        Assert.True(a.Ok);
        Assert.Contains("Kalpana", a.VoiceName);
        Assert.Contains("Hinglish read by the Hindi voice", a.VoiceName);
    }

    [Fact]
    public async Task Hinglish_falls_back_to_en_IN_and_the_voice_name_says_so()
    {
        var s = new WindowsSyntheticSpeech(new FakeCatalog(V("Neerja", "en-IN"), V("Zira", "en-US")), new[] { new FakeEngine(TtsEngineKind.OneCore) });
        var a = await s.SynthesizeAsync("kal subah saat baje", LabLanguage.Hinglish, CancellationToken.None);
        Assert.True(a.Ok);
        Assert.Contains("Neerja", a.VoiceName);
        Assert.Contains("no Hindi voice installed", a.VoiceName);
    }

    [Fact]
    public async Task Hinglish_with_only_en_US_voice_fails_honestly()
    {
        var s = new WindowsSyntheticSpeech(new FakeCatalog(V("Zira", "en-US")), new[] { new FakeEngine(TtsEngineKind.OneCore) });
        var a = await s.SynthesizeAsync("kal subah", LabLanguage.Hinglish, CancellationToken.None);
        Assert.False(a.Ok);
        Assert.Contains("Hinglish", a.Error);
    }

    [Fact]
    public async Task Engine_failure_is_reported_not_thrown()
    {
        var s = new WindowsSyntheticSpeech(new FakeCatalog(V("Zira", "en-US")), new[] { new FakeEngine(TtsEngineKind.OneCore, fail: true) });
        var a = await s.SynthesizeAsync("hello", LabLanguage.English, CancellationToken.None);
        Assert.False(a.Ok);
        Assert.Contains("engine exploded", a.Error);
    }

    [Fact]
    public async Task Missing_engine_for_the_voice_kind_is_reported()
    {
        var s = new WindowsSyntheticSpeech(new FakeCatalog(V("Hemant", "hi-IN", TtsEngineKind.Sapi)), new[] { new FakeEngine(TtsEngineKind.OneCore) });
        var a = await s.SynthesizeAsync("नमस्ते", LabLanguage.Hindi, CancellationToken.None);
        Assert.False(a.Ok);
        Assert.Contains("Sapi", a.Error);
    }

    [Fact]
    public async Task Empty_text_and_auto_language_are_refused()
    {
        var s = new WindowsSyntheticSpeech(new FakeCatalog(V("Zira", "en-US")), new[] { new FakeEngine(TtsEngineKind.OneCore) });
        Assert.False((await s.SynthesizeAsync("  ", LabLanguage.English, CancellationToken.None)).Ok);
        Assert.False((await s.SynthesizeAsync("hello", LabLanguage.Auto, CancellationToken.None)).Ok);
    }
}
