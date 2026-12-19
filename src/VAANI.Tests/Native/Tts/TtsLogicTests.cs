using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Native.Tts;
using Xunit;

namespace VAANI.Tests.Native.Tts;

public class TtsLogicTests
{
    private static VoiceInventory Inv(params (TtsEngineKind e, string name, string tag)[] v) =>
        new(v.Select(x => new VoiceInfo(x.e, "id-" + x.name, x.name, x.tag, "Female")));

    private static readonly VoiceInventory Machine = Inv(
        (TtsEngineKind.OneCore, "Microsoft David", "en-US"),
        (TtsEngineKind.OneCore, "Microsoft Kalpana", "hi-IN"),
        (TtsEngineKind.Sapi, "Microsoft Zira Desktop", "en-US"));

    [Fact]
    public void English_picks_onecore_before_sapi_and_notes_no_en_IN()
    {
        var s = VoiceSelector.Select(Machine, LanguageCode.English, "auto", HinglishVoicePolicy.HindiVoice);
        Assert.True(s.Found);
        Assert.Equal(TtsEngineKind.OneCore, s.Voice!.Engine);
        Assert.Contains("No en-IN voice installed", s.Note);
    }

    [Fact]
    public void English_prefers_en_IN_when_present()
    {
        var inv = Inv((TtsEngineKind.OneCore, "A", "en-US"), (TtsEngineKind.OneCore, "Heera", "en-IN"));
        Assert.Equal("Heera", VoiceSelector.Select(inv, LanguageCode.English, "auto", HinglishVoicePolicy.HindiVoice).Voice!.DisplayName);
    }

    [Fact]
    public void Hindi_missing_is_VoiceNotInstalled_with_hint_and_no_english_fallback()
    {
        var inv = Inv((TtsEngineKind.OneCore, "Microsoft David", "en-US"));
        var s = VoiceSelector.Select(inv, LanguageCode.Hindi, "auto", HinglishVoicePolicy.HindiVoice);
        Assert.False(s.Found);
        Assert.Contains("Manage voices", s.InstallHint);
        Assert.Contains("No fallback", s.Note);
    }

    [Fact]
    public void Hinglish_uses_hindi_voice_by_policy_and_states_it()
    {
        var s = VoiceSelector.Select(Machine, LanguageCode.Hinglish, "auto", HinglishVoicePolicy.HindiVoice);
        Assert.Equal("hi-IN", s.Voice!.LanguageTag);
        Assert.Contains("HinglishVoicePolicy=HindiVoice", s.Note);
    }

    [Fact]
    public void Hinglish_indian_english_policy_is_strict_en_IN()
    {
        var s = VoiceSelector.Select(Machine, LanguageCode.Hinglish, "auto", HinglishVoicePolicy.IndianEnglishVoice);
        Assert.False(s.Found); // only en-US installed: not silently substituted
        var inv = Inv((TtsEngineKind.OneCore, "Heera", "en-IN"));
        Assert.Equal("Heera", VoiceSelector.Select(inv, LanguageCode.Hinglish, "auto", HinglishVoicePolicy.IndianEnglishVoice).Voice!.DisplayName);
    }

    [Fact]
    public void Named_voice_must_exist_for_the_language()
    {
        Assert.Equal("Microsoft Kalpana", VoiceSelector.Select(Machine, LanguageCode.Hindi, "kalpana", HinglishVoicePolicy.HindiVoice).Voice!.DisplayName);
        var miss = VoiceSelector.Select(Machine, LanguageCode.Hindi, "David", HinglishVoicePolicy.HindiVoice);
        Assert.False(miss.Found);
    }

    [Fact]
    public void Auto_language_resolves_from_script()
    {
        Assert.Equal("hi-IN", VoiceSelector.Select(Machine, LanguageCode.Auto, "auto", HinglishVoicePolicy.HindiVoice, true).Voice!.LanguageTag);
        Assert.Equal("en-US", VoiceSelector.Select(Machine, LanguageCode.Auto, "auto", HinglishVoicePolicy.HindiVoice, false).Voice!.LanguageTag);
    }

    [Fact]
    public void Envelope_follows_amplitude_and_is_labelled_envelope()
    {
        int rate = 16000; var s = new short[rate]; // 1 s: first half silent, second half loud sine
        for (int i = rate / 2; i < rate; i++) s[i] = (short)(20000 * Math.Sin(2 * Math.PI * 220 * i / rate));
        var ev = PcmEnvelope.Compute(new PcmWavData(rate, 1, s), 40);
        Assert.Equal(25, ev.Count);
        Assert.All(ev, e => Assert.Equal(TtsTimingKind.Envelope, e.Kind));
        Assert.All(ev, e => Assert.Equal("envelope", e.Label));
        Assert.Equal(0f, ev[2].Weight);
        Assert.True(ev[15].Weight > 0.9f);
    }

    [Fact]
    public void Silence_gives_zero_envelope()
    {
        var ev = PcmEnvelope.Compute(new PcmWavData(16000, 1, new short[3200]));
        Assert.All(ev, e => Assert.Equal(0f, e.Weight));
    }

    [Fact]
    public void Wav_roundtrip()
    {
        var s = new short[] { 1, -2, 300, -400 };
        var p = PcmWavData.TryParse(PcmWavData.Build(s, 22050));
        Assert.NotNull(p); Assert.Equal(22050, p!.SampleRate); Assert.Equal(s, p.Samples);
        Assert.Null(PcmWavData.TryParse(new byte[10]));
    }

    [Fact]
    public void Scheduler_releases_events_in_order_once()
    {
        var ev = new[] { 0.3, 0.1, 0.2 }.Select(t => new TtsTimingEvent(TtsTimingKind.Envelope, "envelope", 1, t, 0.1));
        var sch = new TimingScheduler(ev);
        Assert.Empty(sch.Due(0.05));
        Assert.Equal(new[] { 0.1, 0.2 }, sch.Due(0.25).Select(e => e.TimeSeconds));
        Assert.Single(sch.Due(5)); Assert.Empty(sch.Due(9));
    }

    [Fact]
    public void Avatar_adapter_pushes_only_envelope_frames()
    {
        var got = new List<(string, float, double)>();
        var sink = AvatarTimingAdapter.ToSink((id, w, t) => got.Add((id, w, t)));
        sink(new TtsTimingEvent(TtsTimingKind.WordBoundary, "hi", 1, 0.1, 0.2));
        sink(new TtsTimingEvent(TtsTimingKind.Envelope, "envelope", 0.5f, 0.2, 0.04));
        Assert.Equal(("envelope", 0.5f, 0.2), Assert.Single(got));
    }

    // ---- WindowsVoiceOutput with fakes ----
    private sealed class FakeCatalog(VoiceInventory inv) : IVoiceCatalog { public VoiceInventory Probe() => inv; }
    private sealed class FakeEngine(TtsEngineKind k) : ISpeechSynthEngine
    {
        public int Calls; public TtsEngineKind Kind => k;
        public Task<SynthOutput> SynthesizeAsync(VoiceInfo v, string t, double r, CancellationToken ct)
        { Calls++; return Task.FromResult(new SynthOutput(PcmWavData.Build(new short[1600], 16000), Array.Empty<TtsTimingEvent>())); }
    }
    private sealed class FakePlayer(PlayEnd end) : IWavPlayer
    {
        public int Plays;
        public Task<PlayResult> PlayAsync(byte[] w, double v, Action<double>? p, CancellationToken ct) { Plays++; p?.Invoke(1.0); return Task.FromResult(new PlayResult(end, end == PlayEnd.NoDevice ? "no device" : null)); }
        public void Stop() { }
    }

    [Fact]
    public async Task Missing_voice_returns_VoiceNotInstalled_and_never_synthesises_or_plays()
    {
        var eng = new FakeEngine(TtsEngineKind.OneCore); var pl = new FakePlayer(PlayEnd.Finished);
        var o = new WindowsVoiceOutput(new FakeCatalog(Inv((TtsEngineKind.OneCore, "David", "en-US"))), new[] { eng }, pl);
        var r = await o.SpeakDetailedAsync("namaste", new VoiceSpeakOptions(Language: LanguageCode.Hindi));
        Assert.Equal(SpeakOutcome.VoiceNotInstalled, r.Outcome);
        Assert.NotNull(r.InstallHint);
        Assert.Equal(0, eng.Calls); Assert.Equal(0, pl.Plays);
        Assert.False(await o.SpeakAsync("namaste", new VoiceSpeakOptions(Language: LanguageCode.Hindi)));
    }

    [Fact]
    public async Task No_audio_device_is_reported_honestly()
    {
        var o = new WindowsVoiceOutput(new FakeCatalog(Machine), new[] { new FakeEngine(TtsEngineKind.OneCore) }, new FakePlayer(PlayEnd.NoDevice));
        var r = await o.SpeakDetailedAsync("hello", new VoiceSpeakOptions(Language: LanguageCode.English));
        Assert.Equal(SpeakOutcome.NoAudioDevice, r.Outcome);
        Assert.False(r.Ok);
        Assert.Contains("envelope", r.TimingKinds);
    }

    [Fact]
    public async Task Spoken_emits_envelope_timing_and_empty_text_is_typed()
    {
        var o = new WindowsVoiceOutput(new FakeCatalog(Machine), new[] { new FakeEngine(TtsEngineKind.OneCore) }, new FakePlayer(PlayEnd.Finished));
        var ev = new List<TtsTimingEvent>(); o.Timing += ev.Add;
        var r = await o.SpeakDetailedAsync("hello", new VoiceSpeakOptions(Language: LanguageCode.English));
        Assert.Equal(SpeakOutcome.Spoken, r.Outcome);
        Assert.NotEmpty(ev); Assert.All(ev, e => Assert.NotEqual("viseme", e.Label));
        Assert.Equal(SpeakOutcome.EmptyText, (await o.SpeakDetailedAsync("  ", new VoiceSpeakOptions())).Outcome);
    }

    [Fact]
    public void Sapi_lcid_parsing()
    {
        Assert.Equal("en-US", SapiEngine.LcidToTag("409"));
        Assert.Equal("hi-IN", SapiEngine.LcidToTag("439;9"));
        Assert.Equal("und", SapiEngine.LcidToTag("zz"));
    }
}
