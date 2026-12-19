// AV-b: SapiVisemeSpeaker (real SAPI 5 visemes, memory stream only: nothing is ever played) + the viseme path through WindowsVoiceOutput.
// SAPI facts are skipped with a reason when the voice is not installed on the machine running the tests.
using System.Diagnostics;
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Native.Tts;
using VAANI.Wiring.Actions;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Avatar.Voice;

/// <summary>A fact that is skipped (with the reason) when no SAPI voice of the given name fragment is installed.</summary>
public sealed class SapiVoiceFactAttribute : FactAttribute
{
    public SapiVoiceFactAttribute(string voiceNameFragment)
    {
        if (SapiProbe.Find(voiceNameFragment) is null)
            Skip = $"SAPI voice '{voiceNameFragment}' is not installed on this machine (Speech_OneCore); viseme measurement skipped.";
    }
}

internal static class SapiProbe
{
    private static IReadOnlyList<VoiceInfo>? _voices;
    private static readonly object Gate = new();

    public static IReadOnlyList<VoiceInfo> Voices()
    {
        lock (Gate)
        {
            if (_voices is not null) return _voices;
            try { _voices = OneCoreEngine.ListVoices().ToList(); } catch (Exception) { _voices = Array.Empty<VoiceInfo>(); }
            return _voices;
        }
    }

    public static VoiceInfo? Find(string fragment) => Voices().FirstOrDefault(v => v.DisplayName.Contains(fragment, StringComparison.OrdinalIgnoreCase));
}

[Collection("SapiCom")]
public class SapiVisemeSpeakerTests
{
    private readonly ITestOutputHelper _out;
    public SapiVisemeSpeakerTests(ITestOutputHelper output) => _out = output;

    private const string En = "Hello, my name is Vaani. I am happy to help you today.";
    private const string Hinglish = "Namaste, mera naam Vaani hai. Main aaj aapki madad karke khush hoon.";
    private const string HindiDev = "नमस्ते, मेरा नाम वाणी है। मैं आज आपकी मदद करके खुश हूँ।";

    private async Task<SapiVisemeSpeaker.Result> Synth(VoiceInfo v, string text, double rate = 1.0)
        => await new SapiVisemeSpeaker(TtsEngineKind.OneCore).SynthesizeTimelineAsync(v, text, rate, CancellationToken.None);

    private void Report(string label, VoiceInfo v, SapiVisemeSpeaker.Result r)
    {
        var ev = r.Timeline.Events;
        _out.WriteLine($"[{v.DisplayName}] [{label}] visemes={ev.Count} audio={r.Timeline.AudioSeconds:F2}s closures(v21)={r.Timeline.ClosureCount} ids={string.Join(",", r.Timeline.DistinctIds)} " +
                       $"first: {string.Join(" ", ev.Take(8).Select(e => $"{e.OffsetSeconds * 1000:F0}ms:v{e.Id}/{e.DurationSeconds * 1000:F0}ms"))}");
    }

    private static void AssertTimeline(SapiVisemeSpeaker.Result r)
    {
        Assert.NotEmpty(r.Timeline.Events);
        double prev = -1;
        foreach (var e in r.Timeline.Events)
        {
            Assert.InRange(e.Id, 0, 21); Assert.InRange(e.NextId, 0, 21);
            Assert.True(e.OffsetSeconds >= prev - 1e-9, "offsets never go backwards"); prev = e.OffsetSeconds;
            Assert.InRange(e.DurationSeconds, 0.0, 2.0);
        }
        Assert.True(r.Timeline.Events[^1].OffsetSeconds <= r.Timeline.AudioSeconds + 0.05, "visemes lie inside the audio");
        var pcm = PcmWavData.TryParse(r.Wav);
        Assert.NotNull(pcm);
        Assert.Equal(22050, pcm!.SampleRate);
        Assert.InRange(pcm.Seconds, r.Timeline.AudioSeconds - 0.02, r.Timeline.AudioSeconds + 0.02);
    }

    [SapiVoiceFact("Zira")]
    public async Task Zira_english_gives_a_real_viseme_timeline_with_closures()
    {
        var v = SapiProbe.Find("Zira")!;
        var r = await Synth(v, En); Report("EN", v, r);
        AssertTimeline(r);
        Assert.True(r.Timeline.Count >= 30);
        Assert.True(r.Timeline.ClosureCount >= 3, "'my name', 'help', 'happy', 'Hello' contain p/b/m closures");
        Assert.True(r.Timeline.DistinctIds.Count() >= 8);
    }

    [SapiVoiceFact("David")]
    public async Task David_english_and_hinglish_give_visemes()
    {
        var v = SapiProbe.Find("David")!;
        var en = await Synth(v, En); Report("EN", v, en); AssertTimeline(en);
        var hg = await Synth(v, Hinglish); Report("Hinglish", v, hg); AssertTimeline(hg);
    }

    [SapiVoiceFact("Mark")]
    public async Task Mark_english_gives_visemes()
    {
        var v = SapiProbe.Find("Mark")!;
        var r = await Synth(v, En); Report("EN", v, r); AssertTimeline(r);
    }

    [SapiVoiceFact("Hemant")]
    public async Task Hemant_gives_visemes_for_english_hinglish_and_devanagari()
    {
        var v = SapiProbe.Find("Hemant")!;
        foreach (var (label, text) in new[] { ("EN", En), ("Hinglish", Hinglish), ("Hindi", HindiDev) })
        {
            var r = await Synth(v, text); Report(label, v, r); AssertTimeline(r);
        }
    }

    [SapiVoiceFact("Kalpana")]
    public async Task Kalpana_gives_visemes_for_english_hinglish_and_devanagari()
    {
        var v = SapiProbe.Find("Kalpana")!;
        foreach (var (label, text) in new[] { ("EN", En), ("Hinglish", Hinglish), ("Hindi", HindiDev) })
        {
            var r = await Synth(v, text); Report(label, v, r); AssertTimeline(r);
        }
    }

    /// <summary>
    /// Measures what the Hindi voices do with bilabial and non-bilabial Devanagari words (the research saw viseme 21 first for "नमस्ते",
    /// whose /n/ the English table puts in viseme 19). The numbers are printed; the assertions only pin what is needed for correct closures:
    /// labial-heavy Hindi text must produce closures.
    /// </summary>
    [SapiVoiceFact("Hemant")]
    public async Task Hindi_closure_viseme_21_behaviour_is_measured_for_Hemant()
    {
        var v = SapiProbe.Find("Hemant")!;
        await MeasureHindi(v);
    }

    [SapiVoiceFact("Kalpana")]
    public async Task Hindi_closure_viseme_21_behaviour_is_measured_for_Kalpana()
    {
        var v = SapiProbe.Find("Kalpana")!;
        await MeasureHindi(v);
    }

    private async Task MeasureHindi(VoiceInfo v)
    {
        var labial = await Synth(v, "बाबा मामा पापा बम पम");             // b m p words: closures expected
        var dental = await Synth(v, "ताता दादा नाना तन दन");               // t d n words: no lip closure expected
        var namaste = await Synth(v, "नमस्ते");
        Report("labial bb mm pp", v, labial); Report("dental t d n", v, dental); Report("namaste", v, namaste);
        _out.WriteLine($"[{v.DisplayName}] MEASURED closures (v21): labial={labial.Timeline.ClosureCount}, dental(t/d/n)={dental.Timeline.ClosureCount}, 'namaste' first={string.Join(" ", namaste.Timeline.Events.Take(3).Select(e => "v" + e.Id))}");
        Assert.True(labial.Timeline.ClosureCount >= 4, "labial Hindi words must give closures");
        // never assert the t/d/n result: it is the measured, documented behaviour of the Hindi engine (see docs/AVATAR_CONTRACTS.md)
    }

    [SapiVoiceFact("Zira")]
    public async Task Cancellation_purges_the_voice_at_once()
    {
        var v = SapiProbe.Find("Zira")!;
        var sp = new SapiVisemeSpeaker(TtsEngineKind.OneCore);
        using var cts = new CancellationTokenSource();
        var longText = string.Join(" ", Enumerable.Repeat(En, 40));
        var sw = Stopwatch.StartNew();
        var task = sp.SynthesizeTimelineAsync(v, longText, 1.0, cts.Token);
        await Task.Delay(60);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        sw.Stop();
        _out.WriteLine($"cancelled after {sw.ElapsedMilliseconds} ms");
        Assert.True(sw.ElapsedMilliseconds < 3000, $"cancel took {sw.ElapsedMilliseconds} ms");
    }

    [SapiVoiceFact("Zira")]
    public async Task SynthesizeAsync_returns_viseme_timing_events_with_latency_compensation()
    {
        var v = SapiProbe.Find("Zira")!;
        var sp = new SapiVisemeSpeaker(TtsEngineKind.OneCore);
        var a = await sp.SynthesizeAsync(v, "Hello, my name is Vaani.", 1.0, CancellationToken.None);
        sp.LatencyCompensationMs = 45;
        var b = await sp.SynthesizeAsync(v, "Hello, my name is Vaani.", 1.0, CancellationToken.None);
        Assert.Equal(LipSyncSource.Visemes, a.LipSync);
        var va = a.Boundaries.Where(x => x.Kind == TtsTimingKind.Viseme).ToList();
        var vb = b.Boundaries.Where(x => x.Kind == TtsTimingKind.Viseme).ToList();
        Assert.NotEmpty(va); Assert.Equal(va.Count, vb.Count);
        Assert.All(va, e => { Assert.StartsWith("v", e.Label); Assert.Equal(1f, e.Weight); });
        Assert.Equal(va[3].TimeSeconds + 0.045, vb[3].TimeSeconds, 3);
    }

    // ---- no voice needed ----

    private sealed class FakeFallback : ISpeechSynthEngine
    {
        public TtsEngineKind Kind => TtsEngineKind.OneCore;
        public Task<SynthOutput> SynthesizeAsync(VoiceInfo voice, string text, double rate, CancellationToken ct)
            => Task.FromResult(new SynthOutput(PcmWavData.Build(new short[2205], 22050), Array.Empty<TtsTimingEvent>()));
    }

    [Fact]
    public async Task When_SAPI_cannot_synthesise_the_fallback_is_used_and_labelled_approximate()
    {
        var sp = new SapiVisemeSpeaker(TtsEngineKind.OneCore, new FakeFallback());
        var o = await sp.SynthesizeAsync(new VoiceInfo(TtsEngineKind.OneCore, "no-such-token", "Nobody", "en-US", "Female"), "hi", 1.0, CancellationToken.None);
        Assert.Equal(LipSyncSource.ApproximateEnvelope, o.LipSync);
        Assert.Contains("SAPI viseme synthesis failed", o.LipSyncNote);
        Assert.DoesNotContain(o.Boundaries, b => b.Kind == TtsTimingKind.Viseme);
    }

    [Fact]
    public async Task Without_a_fallback_the_failure_is_thrown_not_hidden()
    {
        var sp = new SapiVisemeSpeaker(TtsEngineKind.OneCore);
        await Assert.ThrowsAnyAsync<Exception>(() => sp.SynthesizeAsync(new VoiceInfo(TtsEngineKind.OneCore, "no-such-token", "Nobody", "en-US", "Female"), "hi", 1.0, CancellationToken.None));
    }

    [Fact]
    public void Latency_compensation_is_clamped_to_minus_125_to_plus_45_with_default_zero()
    {
        var sp = new SapiVisemeSpeaker();
        Assert.Equal(0, sp.LatencyCompensationMs);
        sp.LatencyCompensationMs = 200; Assert.Equal(45, sp.LatencyCompensationMs);
        sp.LatencyCompensationMs = -200; Assert.Equal(-125, sp.LatencyCompensationMs);
        sp.LatencyCompensationMs = double.PositiveInfinity; Assert.Equal(0, sp.LatencyCompensationMs);
        var w = new WindowsVoiceOutput(new Cat(), new ISpeechSynthEngine[] { sp }, new Player());
        w.LatencyCompensationMs = 30; Assert.Equal(30, sp.LatencyCompensationMs);
        w.LatencyCompensationMs = -999; Assert.Equal(-125, sp.LatencyCompensationMs);
    }

    // ---- viseme events through WindowsVoiceOutput -> WindowsVoiceOutputWithVisemes ----

    private sealed class Cat : IVoiceCatalog
    {
        public VoiceInventory Probe() => new(new[] { new VoiceInfo(TtsEngineKind.OneCore, "id", "Fake", "en-US", "Female") });
    }

    private sealed class VisemeEng(LipSyncSource src, IReadOnlyList<TtsTimingEvent> events) : ISpeechSynthEngine
    {
        public TtsEngineKind Kind => TtsEngineKind.OneCore;
        public Task<SynthOutput> SynthesizeAsync(VoiceInfo voice, string text, double rate, CancellationToken ct)
        {
            var pcm = new short[16000];
            for (int i = 8000; i < 16000; i++) pcm[i] = (short)(15000 * Math.Sin(2 * Math.PI * 220 * i / 16000.0));
            return Task.FromResult(new SynthOutput(PcmWavData.Build(pcm, 16000), events) { LipSync = src });
        }
    }

    private sealed class Player : IWavPlayer
    {
        public Task<PlayResult> PlayAsync(byte[] wav, double volume, Action<double>? onPosition, CancellationToken ct)
        {
            for (double t = 0; t <= 1.0; t += 0.02) onPosition?.Invoke(t);
            return Task.FromResult(new PlayResult(PlayEnd.Finished, null));
        }
        public void Stop() { }
    }

    [Fact]
    public async Task Viseme_events_reach_the_avatar_as_v_frames_in_playback_order_and_the_start_flag_says_visemes()
    {
        var evs = new[]
        {
            new TtsTimingEvent(TtsTimingKind.Viseme, "v2", 1f, 0.10, 0.10),
            new TtsTimingEvent(TtsTimingKind.Viseme, "v21", 1f, 0.20, 0.06),
            new TtsTimingEvent(TtsTimingKind.Viseme, "v7", 1f, 0.26, 0.12),
        };
        var o = new WindowsVoiceOutputWithVisemes(new WindowsVoiceOutput(new Cat(), new[] { new VisemeEng(LipSyncSource.Visemes, evs) }, new Player()));
        var frames = new List<VAANI.Wiring.VisemeFrame>(); var starts = new List<bool>();
        o.Viseme += frames.Add; o.UtteranceStarting += starts.Add;
        Assert.True(await o.SpeakAsync("hello", new VoiceSpeakOptions(Language: LanguageCode.English)));
        Assert.Equal(new[] { "v2", "v21", "v7" }, frames.Select(f => f.VisemeId));
        Assert.Equal(new[] { 0.10, 0.20, 0.26 }, frames.Select(f => f.TimestampSeconds));
        Assert.Equal(new[] { true }, starts);
        Assert.Contains("viseme", o.Inner.LastResult!.TimingKinds);
        Assert.Equal(LipSyncSource.Visemes, o.Inner.LastLipSync);
    }

    [Fact]
    public async Task An_engine_without_visemes_says_approximate_and_raises_no_viseme()
    {
        var o = new WindowsVoiceOutputWithVisemes(new WindowsVoiceOutput(new Cat(), new[] { new VisemeEng(LipSyncSource.ApproximateEnvelope, Array.Empty<TtsTimingEvent>()) }, new Player()));
        int visemes = 0; var starts = new List<bool>(); int env = 0;
        o.Viseme += _ => visemes++; o.UtteranceStarting += starts.Add; o.Envelope += _ => env++;
        Assert.True(await o.SpeakAsync("hello", new VoiceSpeakOptions(Language: LanguageCode.English)));
        Assert.Equal(0, visemes); Assert.Equal(new[] { false }, starts); Assert.True(env > 0);
        Assert.DoesNotContain("viseme", o.Inner.LastResult!.TimingKinds);
    }
}
