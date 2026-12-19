// Wave 5 voice fakes: no microphone, speaker, model or network. Time is a manual clock.
using VAANI.App.Interact;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Native.Mic;
using VAANI.Tests.BrainConversation;
using VAANI.Wiring.Voice;
using NativeSource = VAANI.Native.Mic.IMicFrameSource;

namespace VAANI.Tests.Wave5Voice;

/// <summary>A live-block mic (ProvidesAudio) + scripted STT. Records the WAV it was asked to transcribe.</summary>
internal sealed class LiveFakeMic : IMicrophoneInput, VAANI.Wiring.Voice.IMicFrameSource
{
    public event Action<short[]>? Frame;
    public bool ProvidesAudio { get; set; } = true;
    public bool IsRecording { get; private set; }
    public MicFrameStart StartResult = new(true, null, MicFrameFailure.None);
    public int Opens, Closes, LegacyStarts;
    public readonly Queue<string> Script = new();
    public readonly List<byte[]> Wavs = new();
    public readonly List<string> Tags = new();

    public MicFrameStart Start() { Opens++; return StartResult; }
    public void Stop() => Closes++;
    public (bool Started, string Detail) StartRecording() { LegacyStarts++; IsRecording = true; return (true, "ok"); }
    public Task<VoiceTranscription> StopAndTranscribeAsync(string languageTag, string engine, CancellationToken ct = default)
    {
        IsRecording = false; Tags.Add(languageTag);
        return Task.FromResult(Next());
    }
    public Task<VoiceTranscription> TranscribeWavAsync(byte[] wavBytes, string languageTag, string engine, CancellationToken ct = default)
    {
        Wavs.Add(wavBytes); Tags.Add(languageTag);
        return Task.FromResult(Next());
    }
    private VoiceTranscription Next() => Script.Count > 0 ? new VoiceTranscription(true, Script.Dequeue(), 0.9, "fake", null) : new VoiceTranscription(true, "", 0, "fake", null);
    public void Say(string t) => Script.Enqueue(t);
    public void Emit(short[] f) => Frame?.Invoke(f);
}

internal sealed class W5Voice : IVoiceOutput
{
    private readonly TimeProvider _clock;
    private CancellationTokenSource? _cur;
    public TimeSpan SentenceDuration = TimeSpan.Zero;
    public readonly List<string> Spoken = new();
    public int StopCalls;
    public volatile bool Playing;
    public W5Voice(TimeProvider clock) => _clock = clock;
    public async Task<bool> SpeakAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default)
    {
        Spoken.Add(text);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cur = cts; Playing = true;
        try { await Task.Delay(SentenceDuration, _clock, cts.Token); }
        catch (OperationCanceledException) { return true; }
        finally { Playing = false; }
        return true;
    }
    public void Stop() { StopCalls++; try { _cur?.Cancel(); } catch (ObjectDisposedException) { } }
}

/// <summary>A real LanguageUnderstandingService over a scripted model whose answer the test can change between utterances.</summary>
internal sealed class W5Nlu
{
    public string Language = "english";
    public string Addressed = "yes";
    public int Calls;
    public LanguageUnderstandingService Service => new((_, _) =>
    {
        Calls++;
        return Task.FromResult($"{{\"language\":\"{Language}\",\"switchRequest\":\"none\",\"addressed\":\"{Addressed}\",\"confidence\":0.95}}");
    });
}

internal static class W5Kit
{
    public static short[] Block(short amplitude, int ms = 20) => Enumerable.Repeat(amplitude, 16 * ms).ToArray();
    public static short[] Loud(int ms = 20) => Block(8000, ms);
    public static short[] Quiet(int ms = 20) => new short[16 * ms];

    public static void Feed(LiveFakeMic mic, ManualTimeProvider clock, short amplitude, int totalMs, int step = 20)
    {
        for (var t = 0; t < totalMs; t += step) { mic.Emit(Block(amplitude, step)); clock.Advance(TimeSpan.FromMilliseconds(step)); }
    }

    public static async Task<bool> Until(Func<bool> cond, int ms = 3000)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end) { if (cond()) return true; await Task.Delay(5); }
        return cond();
    }

    /// <summary>Sample count in a 44-byte-header PCM16 WAV.</summary>
    public static int WavSamples(byte[] wav) => (wav.Length - 44) / 2;
    public static short WavSample(byte[] wav, int i) => BitConverter.ToInt16(wav, 44 + i * 2);

    public static readonly (LanguageCode Lang, string Wire, string Said, string Reply, string Stop)[] Cases =
    {
        (LanguageCode.English, "english", "Vaani, open notepad please", "Sure, opening it now. Tell me if you need more.", "stop talking"),
        (LanguageCode.Hindi, "hindi", "वाणी, मेरे लिए नोटपैड खोलो", "ठीक है, मैं इसे अभी खोल रही हूँ। और कुछ चाहिए तो बताइए।", "रुको, चुप हो जाओ"),
        (LanguageCode.Hinglish, "hinglish", "Vaani, mere liye notepad kholo", "Theek hai, abhi khol rahi hoon. Aur kuch chahiye to batao.", "ruko, chup ho jao"),
    };
    public static IEnumerable<object[]> CaseData => Cases.Select(c => new object[] { c.Lang, c.Wire, c.Said, c.Reply, c.Stop });
}

/// <summary>Fake device catalog + capture for NAudioMicFrameSource (no real microphone).</summary>
internal sealed class FakeCatalog : IMicDeviceCatalog
{
    public List<MicDevice> Devices = new() { new MicDevice(0, "Fake Mic", 1), new MicDevice(1, "Headset", 1) };
    public IReadOnlyList<MicDevice> List() => Devices;
}

internal sealed class FakeCapture : IAudioCapture
{
    public event Action<short[]>? FrameAvailable;
    public bool Started, Stopped, Disposed, ThrowOnStart;
    public void Start() { if (ThrowOnStart) throw new InvalidOperationException("device is in use by another application"); Started = true; }
    public void Stop() => Stopped = true;
    public void Dispose() => Disposed = true;
    public void Push(short[] f) => FrameAvailable?.Invoke(f);
}
