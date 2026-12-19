// W4Ac fakes: no device, no network, no model. Time is a manual clock.
using VAANI.App.Interact;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using VAANI.Wiring;
using VAANI.Wiring.Voice;

namespace VAANI.Tests.Wiring.Voice;

internal sealed class FakeMic : IMicrophoneInput, IMicFrameSource, IPartialTranscriptSource
{
    public event Action<short[]>? Frame;
    public event Action<string>? PartialTranscript;
    public bool IsRecording { get; private set; }
    public bool StartOk = true;
    public int Starts, Stops;
    public readonly Queue<VoiceTranscription> Script = new();
    public List<string> Tags = new();

    public (bool Started, string Detail) StartRecording() { Starts++; if (!StartOk) return (false, "device busy"); IsRecording = true; return (true, "ok"); }
    public Task<VoiceTranscription> StopAndTranscribeAsync(string languageTag, string engine, CancellationToken ct = default)
    {
        Stops++; IsRecording = false; Tags.Add(languageTag);
        return Task.FromResult(Script.Count > 0 ? Script.Dequeue() : new VoiceTranscription(true, "", 0, "fake", null));
    }
    public Task<VoiceTranscription> TranscribeWavAsync(byte[] wavBytes, string languageTag, string engine, CancellationToken ct = default) =>
        Task.FromResult(new VoiceTranscription(false, "", 0, "fake", "not used"));
    public void Say(string transcript) => Script.Enqueue(new VoiceTranscription(true, transcript, 0.9, "fake", null));
    public void Emit(short[] f) => Frame?.Invoke(f);
    public void EmitPartial(string t) => PartialTranscript?.Invoke(t);
}

internal sealed class FakeVoice : IVoiceOutputWithVisemes
{
    private readonly TimeProvider _clock;
    private CancellationTokenSource? _cur;
    public TimeSpan SentenceDuration = TimeSpan.Zero;
    public bool Ok = true;
    public readonly List<(string Text, LanguageCode Language)> Spoken = new();
    public int StopCalls;
    public volatile bool Playing;
    public event Action<VisemeFrame>? Viseme;
    public event Action<float>? Envelope;

    public FakeVoice(TimeProvider clock) => _clock = clock;

    public async Task<bool> SpeakAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default)
    {
        Spoken.Add((text, options.Language));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cur = cts;
        Playing = true;
        Viseme?.Invoke(new VisemeFrame("aa", 0.8f, 0));
        Envelope?.Invoke(0.5f);
        try { await Task.Delay(SentenceDuration, _clock, cts.Token); }
        catch (OperationCanceledException) { return true; }
        finally { Playing = false; }
        return Ok;
    }

    public void Stop() { StopCalls++; try { _cur?.Cancel(); } catch (ObjectDisposedException) { } }
}

internal sealed class VoiceNoViseme : IVoiceOutput
{
    public readonly List<string> Spoken = new();
    public Task<bool> SpeakAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default) { Spoken.Add(text); return Task.FromResult(true); }
    public void Stop() { }
}

internal sealed class FakeAvatar : IAvatarPort
{
    public readonly List<PresenceState> Presence = new();
    public readonly List<VisemeFrame> Visemes = new();
    public int Envelopes, Halts;
    public void SetPresence(PresenceState state) => Presence.Add(state);
    public void PushViseme(VisemeFrame frame) => Visemes.Add(frame);
    public void PushEnvelope(float envelope) => Envelopes++;
    public void HaltLipSync() => Halts++;
}

internal static class VoiceKit
{
    public static readonly (LanguageCode Lang, string Wire, string Said, string Reply)[] Cases =
    {
        (LanguageCode.English, "english", "Vaani, open notepad please", "Sure, opening it now. Tell me if you need more."),
        (LanguageCode.Hindi, "hindi", "वाणी, मेरे लिए नोटपैड खोलो", "ठीक है, मैं इसे अभी खोल रही हूँ। और कुछ चाहिए तो बताइए।"),
        (LanguageCode.Hinglish, "hinglish", "Vaani, mere liye notepad kholo", "Theek hai, abhi khol rahi hoon. Aur kuch chahiye to batao."),
    };

    /// <summary>A real LanguageUnderstandingService over a scripted model: always answers the given packet.</summary>
    public static LanguageUnderstandingService Understanding(string language, string addressed, double confidence = 0.95) =>
        new((_, _) => Task.FromResult($"{{\"language\":\"{language}\",\"switchRequest\":\"none\",\"addressed\":\"{addressed}\",\"confidence\":{confidence.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}"));

    public static short[] Loud(int ms = 20) => Enumerable.Repeat((short)8000, 16 * ms).ToArray();
    public static short[] Quiet(int ms = 20) => new short[16 * ms];

    public static void Feed(FakeMic mic, ManualTimeProvider clock, bool loud, int totalMs, int step = 20)
    {
        for (var t = 0; t < totalMs; t += step) { mic.Emit(loud ? Loud(step) : Quiet(step)); clock.Advance(TimeSpan.FromMilliseconds(step)); }
    }

    public static async Task<bool> Until(Func<bool> cond, int ms = 3000)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end) { if (cond()) return true; await Task.Delay(5); }
        return cond();
    }

    public sealed class Handler
    {
        public readonly List<(string Text, LanguageCode Language)> Calls = new();
        public Func<string, LanguageCode, TurnHandlerResult> Make = (_, l) => new TurnHandlerResult("Okay, done. Anything else?", l);
        public TurnHandler Delegate => (t, l, ct) => { Calls.Add((t, l)); return Task.FromResult(Make(t, l)); };
    }
}
