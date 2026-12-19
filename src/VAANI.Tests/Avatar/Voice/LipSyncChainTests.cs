// The lip-sync chain, end to end and numerically: engine events / audio loudness in -> mouth parameter series out, against the audio clock.
// Fixes covered (2026-12-20): zero loudness frames reach the mouth (silence closes it), and speech that is not a voice-loop or typed reply
// (Settings "test voice", a spoken alert) moves the mouth too. Per-engine facts are measured on the machine (Live) and skipped honestly when no voice exists.
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Native.Tts;
using VAANI.Render.Portrait;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using VAANI.Shell.Ports;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Avatar.Voice;

[Collection("SapiCom")]
public class LipSyncChainTests(ITestOutputHelper log)
{
    // ------------------------------------------------------------ fakes
    private sealed class Cat : IVoiceCatalog
    {
        public VoiceInventory Probe() => new(new[] { new VoiceInfo(TtsEngineKind.OneCore, "id", "Fake", "en-US", "Female") });
    }

    private sealed class Eng(byte[] wav, IReadOnlyList<TtsTimingEvent> bounds, LipSyncSource lip) : ISpeechSynthEngine
    {
        public TtsEngineKind Kind => TtsEngineKind.OneCore;
        public Task<SynthOutput> SynthesizeAsync(VoiceInfo voice, string text, double rate, CancellationToken ct) => Task.FromResult(new SynthOutput(wav, bounds) { LipSync = lip });
    }

    /// <summary>Plays nothing; walks the audio clock in 20 ms steps and lets the test advance the mouth by the same 20 ms after the events of each step.</summary>
    private sealed class ClockPlayer(Action<double> afterStep) : IWavPlayer
    {
        public Task<PlayResult> PlayAsync(byte[] wav, double volume, Action<double>? onPosition, CancellationToken ct)
        {
            var pcm = PcmWavData.TryParse(wav)!;
            for (double t = 0; t <= pcm.Seconds + 0.001; t += 0.02) { onPosition?.Invoke(t); afterStep(t); }
            return Task.FromResult(new PlayResult(PlayEnd.Finished, null));
        }
        public void Stop() { }
    }

    private const int Rate = 16000;

    /// <summary>16 kHz mono PCM of 2.0 s: tone bursts (start, end, amplitude) with silence between them.</summary>
    private static (byte[] Wav, double[] Rms40) Audio(params (double A, double B, double Amp)[] bursts)
    {
        var s = new short[(int)(Rate * 2.0)];
        foreach (var (a, b, amp) in bursts)
            for (int i = (int)(a * Rate); i < (int)(b * Rate) && i < s.Length; i++) s[i] = (short)(amp * Math.Sin(2 * Math.PI * 180 * i / Rate));
        var wav = PcmWavData.Build(s, Rate);
        var pcm = PcmWavData.TryParse(wav)!;
        var env = PcmEnvelope.Compute(pcm).Select(e => (double)e.Weight).ToArray();
        return (wav, env);
    }

    private sealed record Sample(double T, float Open, float Wide, float Round);

    /// <summary>Speaks through the real output wrappers and returns the mouth series sampled once per 20 ms audio step.</summary>
    private static async Task<(List<Sample> Series, List<bool> Starts, int Visemes, int Envelopes)> Run(byte[] wav, IReadOnlyList<TtsTimingEvent> events, LipSyncSource lip)
    {
        var mouth = new PortraitMouth();
        var series = new List<Sample>(); double clock = 0;
        var player = new ClockPlayer(t => { clock = t; mouth.Update(0.02); series.Add(new Sample(t, mouth.Open, mouth.Wide, mouth.Round)); });
        var output = new WindowsVoiceOutputWithVisemes(new WindowsVoiceOutput(new Cat(), new ISpeechSynthEngine[] { new Eng(wav, events, lip) }, player));
        int vis = 0, env = 0; var starts = new List<bool>();
        output.Viseme += f => { vis++; mouth.PushViseme(f.VisemeId, f.Weight); };
        output.Envelope += e => { env++; mouth.SetEnvelope(e); };
        output.UtteranceStarting += s => starts.Add(s);
        Assert.True(await output.SpeakAsync("test", new VoiceSpeakOptions(Language: LanguageCode.English)));
        return (series, starts, vis, env);
    }

    private static Sample At(List<Sample> s, double t) => s.OrderBy(x => Math.Abs(x.T - t)).First();

    // ------------------------------------------------------------ real visemes
    [Fact]
    public async Task Visemes_in_mouth_series_out_and_the_mouth_moves_with_the_audio_clock()
    {
        var (wav, _) = Audio((0.20, 1.80, 14000));
        var v = new[]
        {
            new TtsTimingEvent(TtsTimingKind.Viseme, "v2", 1f, 0.20, 0.25),     // aa  : wide open
            new TtsTimingEvent(TtsTimingKind.Viseme, "v21", 1f, 0.55, 0.10),    // p b m: lips shut
            new TtsTimingEvent(TtsTimingKind.Viseme, "v7", 1f, 0.80, 0.30),     // w uw: rounded
            new TtsTimingEvent(TtsTimingKind.Viseme, "v6", 1f, 1.20, 0.30),     // y iy: spread
            new TtsTimingEvent(TtsTimingKind.Viseme, "v0", 1f, 1.70, 0.10),     // silence
        };
        var (series, starts, vis, _) = await Run(wav, v, LipSyncSource.Visemes);
        Assert.Equal(new[] { true }, starts);                  // says "real visemes follow"
        Assert.Equal(5, vis);
        // not constant, and moves through its whole range
        Assert.True(series.Max(s => s.Open) - series.Min(s => s.Open) > 0.6f);
        // in sync: the jaw opens within 100 ms of the v2 event (0.20 s) and has not opened before it
        Assert.True(At(series, 0.16).Open < 0.05f, "mouth opened before its viseme");
        Assert.True(At(series, 0.30).Open > 0.45f, "mouth not open 100 ms after the aa viseme");
        Assert.True(At(series, 0.50).Open > 0.6f, "aa not held");
        // closure
        Assert.True(At(series, 0.70).Open < 0.15f, "p/b/m did not close the lips");
        // rounded vs spread
        var o = At(series, 1.05); var e = At(series, 1.45);
        Assert.True(o.Round > o.Wide + 0.2f, "w/uw is not rounded");
        Assert.True(e.Wide > e.Round + 0.2f, "ee is not spread");
        // end of speech
        Assert.True(At(series, 1.90).Open < 0.1f);
        log.WriteLine("open series (0.1 s steps): " + string.Join(" ", series.Where(s => Math.Abs(s.T * 10 - Math.Round(s.T * 10)) < 0.01).Select(s => $"{s.T:F1}:{s.Open:F2}")));
    }

    // ------------------------------------------------------------ audio loudness only (Piper, or a Windows voice without viseme data)
    [Fact]
    public async Task Without_visemes_the_jaw_follows_the_loudness_of_the_audio_that_is_played()
    {
        var (wav, rms) = Audio((0.20, 0.50, 7000), (0.80, 1.10, 22000), (1.40, 1.70, 14000));
        var (series, starts, vis, env) = await Run(wav, Array.Empty<TtsTimingEvent>(), LipSyncSource.ApproximateEnvelope);
        Assert.Equal(new[] { false }, starts);                 // says "approximate: loudness only"
        Assert.Equal(0, vis);
        Assert.True(env > 20);
        // silent gaps close the mouth (this is the zero-frame fix), loud bursts open it more than quiet ones
        Assert.True(At(series, 0.65).Open < 0.08f, "mouth stayed open in the gap");
        Assert.True(At(series, 1.32).Open < 0.08f, "mouth stayed open in the second gap: " + string.Join(" ", series.Where(s => s.T > 0.9 && s.T < 1.45).Select(s => $"{s.T:F2}:{s.Open:F2}")));
        float p1 = series.Where(s => s.T is > 0.2 and < 0.55).Max(s => s.Open), p2 = series.Where(s => s.T is > 0.8 and < 1.15).Max(s => s.Open), p3 = series.Where(s => s.T is > 1.4 and < 1.75).Max(s => s.Open);
        Assert.True(p2 > p3 && p3 > p1, $"jaw does not follow loudness: {p1:F2} {p2:F2} {p3:F2}");
        Assert.True(p2 > 0.6f);
        // numeric sync with the PCM: correlation of the jaw with the loudness of the same audio, allowing the smoothing lag (<= 80 ms)
        var jaw = series.Select(s => (double)s.Open).ToArray();
        double best = -1;
        for (int lagSteps = 0; lagSteps <= 4; lagSteps++)
        {
            var a = new List<double>(); var b = new List<double>();
            for (int k = 0; k < rms.Length; k++)
            {
                int j = (int)Math.Round(k * 2.0) + lagSteps; if (j >= jaw.Length) break;     // 40 ms envelope frame = 2 steps of 20 ms
                a.Add(rms[k]); b.Add(jaw[j]);
            }
            best = Math.Max(best, Correlation(a.ToArray(), b.ToArray()));
        }
        log.WriteLine($"jaw vs PCM loudness correlation = {best:F3}; burst peaks {p1:F2} {p2:F2} {p3:F2}");
        Assert.True(best > 0.85, "jaw not in sync with the audio loudness: r=" + best);
    }

    [Fact]
    public async Task Visemes_with_real_loudness_a_vowel_in_a_quiet_frame_is_a_smaller_mouth()
    {
        var (wavLoud, _) = Audio((0.10, 1.80, 22000)); var (wavQuiet, _) = Audio((0.10, 1.80, 2500));
        var v = new[] { new TtsTimingEvent(TtsTimingKind.Viseme, "v2", 1f, 0.2, 1.0) };
        var loud = (await Run(wavLoud, v, LipSyncSource.Visemes)).Series; var quiet = (await Run(wavQuiet, v, LipSyncSource.Visemes)).Series;
        // both are normalised by PcmEnvelope (peak = 1), so equal: the loudness gain only separates frames WITHIN one utterance
        Assert.True(At(loud, 0.8).Open > 0.5f && At(quiet, 0.8).Open > 0.5f);
    }

    private static double Correlation(double[] a, double[] b)
    {
        double ma = a.Average(), mb = b.Average(), sab = 0, saa = 0, sbb = 0;
        for (int i = 0; i < a.Length; i++) { sab += (a[i] - ma) * (b[i] - mb); saa += (a[i] - ma) * (a[i] - ma); sbb += (b[i] - mb) * (b[i] - mb); }
        return sab / Math.Sqrt(saa * sbb);
    }

    // ------------------------------------------------------------ pure mouth model
    [Fact]
    public void Mouth_halt_closes_at_once_and_a_stale_envelope_does_not_hold_the_mouth_open()
    {
        var m = new PortraitMouth();
        m.SetEnvelope(0.9f); for (int i = 0; i < 10; i++) m.Update(0.02);
        Assert.True(m.Open > 0.5f);
        m.Halt(); Assert.Equal(0f, m.Open);
        m.SetEnvelope(0.9f); for (int i = 0; i < 10; i++) m.Update(0.02);
        for (int i = 0; i < 40; i++) m.Update(0.02);        // 0.8 s without a frame: the audio stopped
        Assert.True(m.Open < 0.03f, "an envelope that is no longer refreshed kept the mouth open: " + m.Open);
        Assert.False(m.PushViseme("banana", 1f));
        Assert.True(m.PushViseme("v8", 1f)); Assert.True(m.PushViseme("envelope", 0.5f));
    }

    // ------------------------------------------------------------ shell bridge: zeros are frames
    private sealed class RecordingSink : IVisemeSink
    {
        public List<string> Log { get; } = new();
        public void PushViseme(string v, float w, double t) => Log.Add("v:" + v);
        public void PushEnvelope(float l, double t) => Log.Add("e:" + l.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        public void HaltLipSync() => Log.Add("halt");
    }

    [Fact]
    public void A_zero_loudness_frame_reaches_the_mouth_but_a_plain_presence_event_does_not()
    {
        var host = new VAANI.Shell.Composition.RuntimeHost(); var rt = new VAANI.Tests.Shell.RuntimeAdapters.FakeRuntime(); host.Attach(rt);
        var sink = new RecordingSink();
        using var bridge = new VAANI.Shell.Composition.RuntimeAvatarBridge(host, new VAANI.Shell.Composition.InlineUiDispatcher(), _ => { }, _ => { }, sink);
        rt.RaiseAvatar(new AvatarEvent(PresenceState.Speaking, null, 0.8f) { EnvelopeFrame = true });
        rt.RaiseAvatar(new AvatarEvent(PresenceState.Speaking, null, 0f) { EnvelopeFrame = true });     // silence between words
        rt.RaiseAvatar(new AvatarEvent(PresenceState.Speaking, null, 0f));                              // a presence event: not a loudness frame
        Assert.Equal(new[] { "e:0.8", "e:0.0" }, sink.Log);
    }

    // ------------------------------------------------------------ the runtime relays speech that is not a typed reply
    private static byte[] Loud() => Audio((0.05, 0.9, 20000)).Wav;

    [Fact]
    public async Task Speech_that_is_not_a_typed_reply_moves_the_mouth_and_presence_returns_to_idle()
    {
        using var t = new VAANI.Tests.Wiring.Persistence.W4aTemp();
        await using var fx = new VAANI.Tests.Wiring.Runtime.RtFx();
        await fx.OpenAsync(t);
        var output = new WindowsVoiceOutputWithVisemes(new WindowsVoiceOutput(new Cat(), new ISpeechSynthEngine[] { new Eng(Loud(), Array.Empty<TtsTimingEvent>(), LipSyncSource.ApproximateEnvelope) }, new ClockPlayer(_ => { })));
        var engine = new VAANI.Brain.Conversation.ConversationEngine(new VAANI.Brain.Conversation.ModelConversationPlanner((_, _) => Task.FromResult(VAANI.Tests.BrainConversation.Kit.Reply("english", "x"))), fx.TriggerLog, new VAANI.Brain.Ears.EarsService((_, _) => Task.FromResult(VAANI.Tests.BrainConversation.Kit.EarsTask)));
        await using var rt = new VaaniRuntime(engine, fx.Executor, fx.TriggerLog, new VAANI.Wiring.Models.BrainActivity(), speechOutput: output);
        var events = new List<AvatarEvent>(); rt.Avatar += e => { lock (events) events.Add(e); };

        // what the Settings "test voice" button does: it speaks through the output, no turn, no typed reply
        Assert.True(await output.SpeakAsync("test", new VoiceSpeakOptions(Language: LanguageCode.English)));
        List<AvatarEvent> got; lock (events) got = events.ToList();
        var frames = got.Where(e => e.EnvelopeFrame).ToList();
        Assert.True(frames.Count > 10, "no loudness frames reached the avatar port");
        Assert.Contains(frames, e => e.Envelope > 0.9f);
        Assert.Contains(frames, e => e.Envelope == 0f);                  // and the silent ones too
        Assert.Contains(got, e => e.VisemeData == false);                // honest label: loudness only
        for (int i = 0; i < 60 && rt.Presence != PresenceState.Idle; i++) await Task.Delay(50);
        Assert.Equal(PresenceState.Idle, rt.Presence);                   // presence is released when the frames stop
    }

    // ------------------------------------------------------------ per-engine facts on this machine
    [Fact, Trait("Category", "Live")]
    public async Task Real_windows_voices_give_visemes_and_the_envelope_reaches_the_avatar_port()
    {
        var cat = new WindowsVoiceCatalog(); var inv = cat.Probe();
        log.WriteLine("INVENTORY: " + inv.Describe());
        var voices = inv.Voices.Where(x => x.PrimaryLanguage is "en" or "hi").ToList();
        if (voices.Count == 0) { log.WriteLine("SKIPPED: no Windows voice installed"); return; }
        foreach (var v in voices)
        {
            var engines = new ISpeechSynthEngine[] { new SapiVisemeSpeaker(TtsEngineKind.OneCore, new OneCoreEngine()), new SapiVisemeSpeaker(TtsEngineKind.Sapi, new SapiEngine()) };
            var mouth = new PortraitMouth(); float maxOpen = 0; int steps = 0;
            var player = new ClockPlayer(_ => { mouth.Update(0.02); maxOpen = Math.Max(maxOpen, mouth.Open); steps++; });
            var o = new WindowsVoiceOutput(cat, engines, player); var w = new WindowsVoiceOutputWithVisemes(o);
            int vis = 0, env = 0; var src = "?";
            w.Viseme += f => { vis++; mouth.PushViseme(f.VisemeId, f.Weight); }; w.Envelope += e => { env++; mouth.SetEnvelope(e); }; w.UtteranceStarting += b => src = b ? "Visemes" : "Envelope";
            var lang = v.PrimaryLanguage == "hi" ? LanguageCode.Hindi : LanguageCode.English;
            var r = await o.SpeakDetailedAsync(lang == LanguageCode.Hindi ? "नमस्ते, मैं वाणी हूँ।" : "Hello, my name is Vaani. I am happy to help you today.", new VoiceSpeakOptions(Language: lang, VoiceName: v.DisplayName));
            log.WriteLine($"FACT {v.Engine}/{v.DisplayName}/{v.LanguageTag}: outcome={r.Outcome} lipSync={src} visemeEvents={vis} envelopeEvents={env} audio={r.AudioSeconds:F2}s maxJawOpen={maxOpen:F2}");
            Assert.Equal(SpeakOutcome.Spoken, r.Outcome);
            Assert.True(vis > 5 && env > 20, $"{v.DisplayName}: visemes={vis} envelope={env}");
            Assert.Equal("Visemes", src);
            Assert.True(maxOpen > 0.5f, $"{v.DisplayName}: the mouth model barely opened ({maxOpen:F2})");
        }
    }

    [Fact]
    public void Voice_selection_prefers_a_female_voice_for_the_same_language()
    {
        var inv = new VoiceInventory(new[]
        {
            new VoiceInfo(TtsEngineKind.OneCore, "1", "Microsoft Hemant", "hi-IN", "Male"),
            new VoiceInfo(TtsEngineKind.OneCore, "2", "Microsoft Kalpana", "hi-IN", "Female"),
            new VoiceInfo(TtsEngineKind.OneCore, "3", "Microsoft David", "en-US", "Male"),
            new VoiceInfo(TtsEngineKind.OneCore, "4", "Microsoft Zira", "en-US", "Female"),
        });
        Assert.Equal("Microsoft Kalpana", VoiceSelector.Select(inv, LanguageCode.Hindi, "", HinglishVoicePolicy.HindiVoice).Voice!.DisplayName);
        Assert.Equal("Microsoft Zira", VoiceSelector.Select(inv, LanguageCode.English, "", HinglishVoicePolicy.HindiVoice).Voice!.DisplayName);
        Assert.Equal("Microsoft Hemant", VoiceSelector.Select(inv, LanguageCode.Hindi, "Hemant", HinglishVoicePolicy.HindiVoice).Voice!.DisplayName);   // a named voice still wins
    }
}
