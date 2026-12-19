// VX-a test kit: fakes only (no microphone, speaker, network or model). Time is a manual clock.
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.Wave5Voice;
using VAANI.Wiring.Assembly;
using VAANI.Wiring.Voice;

namespace VAANI.Tests.VoiceHonesty.Loop;

/// <summary>A live-block mic whose speech-to-text is a script of delegates (text, failure, exception, slow call).</summary>
internal sealed class HonestMic : IMicrophoneInput, VAANI.Wiring.Voice.IMicFrameSource
{
    public event Action<short[]>? Frame;
    public bool ProvidesAudio => true;
    public bool IsRecording => false;
    public MicFrameStart StartResult = new(true, null, MicFrameFailure.None);
    public int Opens, Closes, SttCalls;
    public volatile bool SttStarted;
    public readonly Queue<Func<CancellationToken, Task<VoiceTranscription>>> Script = new();

    public MicFrameStart Start() { Opens++; return StartResult; }
    public void Stop() => Closes++;
    public (bool Started, string Detail) StartRecording() => (true, "ok");
    public Task<VoiceTranscription> StopAndTranscribeAsync(string languageTag, string engine, CancellationToken ct = default) => Run(ct);
    public Task<VoiceTranscription> TranscribeWavAsync(byte[] wavBytes, string languageTag, string engine, CancellationToken ct = default) => Run(ct);
    private Task<VoiceTranscription> Run(CancellationToken ct)
    {
        SttCalls++; SttStarted = true;
        return Script.Count > 0 ? Script.Dequeue()(ct) : Task.FromResult(new VoiceTranscription(true, "", 0, "fake", null));
    }
    public void Say(string t) => Script.Enqueue(_ => Task.FromResult(new VoiceTranscription(true, t, 0.9, "fake", null)));
    public void Fail(string why) => Script.Enqueue(_ => Task.FromResult(new VoiceTranscription(false, "", 0, "fake", why)));
    public void Throw(Exception e) => Script.Enqueue(_ => throw e);
    public void Slow(TimeSpan d) => Script.Enqueue(async ct => { await Task.Delay(d, ct); return new VoiceTranscription(true, "never", 0.9, "fake", null); });
    public void Emit(short[] f) => Frame?.Invoke(f);
}

internal sealed class FakeStt : ISttAvailability
{
    public SttAvailability Current;
    public int Rechecks;
    public FakeStt(SttAvailability a) => Current = a;
    public static FakeStt Ok() => new(new SttAvailability(SttAvailabilityKind.Installed, null, "C:\\models\\ggml-small.bin"));
    public SttAvailability Availability => Current;
    public SttAvailability Recheck() { Rechecks++; return Current; }
}

internal sealed class LoopRig
{
    public readonly ManualTimeProvider Clock = new();
    public readonly HonestMic Mic = new();
    public readonly W5Voice Voice;
    public readonly W5Nlu Nlu = new();
    public readonly List<(string Text, LanguageCode Lang)> Calls = new();
    public Func<string, LanguageCode, TurnHandlerResult> Make = (_, l) => new TurnHandlerResult("Okay, done.", l);
    public readonly VoiceConversationLoop Loop;
    public readonly VoiceLoopChannel Channel;
    public readonly List<VoiceFault> Faults = new();
    public readonly List<VoiceFault> LoopFaults = new();
    public readonly List<(VoiceListenPhase Phase, string? Text)> Phases = new();
    public readonly List<VoiceLevel> Levels = new();
    public readonly List<VoiceTurnOutcome> Outcomes = new();

    public LoopRig(VoiceLoopOptions? o = null, string wire = "english", ISttAvailability? stt = null, bool checkedStt = true, string? device = "Fake USB Mic")
    {
        Nlu.Language = wire;
        Voice = new W5Voice(Clock);
        Loop = new VoiceConversationLoop(Mic, Mic, null, Nlu.Service, Voice, null,
            (t, l, ct) => { Calls.Add((t, l)); return Task.FromResult(Make(t, l)); }, o ?? new VoiceLoopOptions { RequireWakeWord = false }, Clock);
        Channel = checkedStt ? new VoiceLoopChannel(Loop, stt ?? FakeStt.Ok(), null, device, Clock) : new VoiceLoopChannel(Loop);
        Channel.Fault += Faults.Add; Channel.Phase += (p, t) => { lock (Phases) Phases.Add((p, t)); }; Channel.Level += Levels.Add;
        Loop.Fault += LoopFaults.Add; Loop.TurnFinished += Outcomes.Add;
    }

    public async Task Utterance(string transcript, int speechMs = 200, short amp = 8000)
    {
        Mic.Say(transcript);
        await Speak(speechMs, amp);
    }

    public async Task Speak(int speechMs = 200, short amp = 8000)
    {
        HK.Feed(Mic, Clock, amp, speechMs);
        HK.Feed(Mic, Clock, 0, 760);
        await Loop.WaitForIdleAsync();
    }

    public VoiceListenPhase[] PhaseNames { get { lock (Phases) return Phases.Select(p => p.Phase).ToArray(); } }

    /// <summary>The three languages the owner uses, with three sentences each (English, Hindi in Devanagari, Hinglish).</summary>
    public static IEnumerable<object[]> Languages => new[]
    {
        new object[] { LanguageCode.English, "english", new[] { "what time is it", "open notepad please", "thank you very much" } },
        new object[] { LanguageCode.Hindi, "hindi", new[] { "अभी क्या समय हुआ है", "कृपया नोटपैड खोलो", "आपका बहुत धन्यवाद" } },
        new object[] { LanguageCode.Hinglish, "hinglish", new[] { "abhi kya time hua hai", "notepad kholo please", "bahut shukriya yaar" } },
    };
}

internal static class HK
{
    /// <summary>Pushes blocks of a constant amplitude and advances the manual clock with them (same as W5Kit.Feed, for HonestMic).</summary>
    public static void Feed(HonestMic mic, ManualTimeProvider clock, short amplitude, int totalMs, int step = 20)
    {
        for (var t = 0; t < totalMs; t += step) { mic.Emit(W5Kit.Block(amplitude, step)); clock.Advance(TimeSpan.FromMilliseconds(step)); }
    }
}
