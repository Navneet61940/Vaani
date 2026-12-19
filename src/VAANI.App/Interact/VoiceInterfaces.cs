// Native voice engine contracts for VAANI.App.Interact.
// Ports the sidecar surface used by the legacy dispatcher:
//   the earlier prototype's IpcDispatcher.cs  lines 1097-1114 (voice.speak / voice.stop)
//                                                              lines 1116-1188 (voice.listenNative / voice.stopListen)
// No JSON / web-page layer: these are typed C# interfaces. No native engine ships yet; VoiceService
// throws VoiceEngineUnavailableException when none is registered.
using VAANI.Core.Models;

namespace VAANI.App.Interact;

/// <summary>Options for one speak call (legacy defaults: voiceName "auto", rate 1.02, volume 1.0).</summary>
public sealed record VoiceSpeakOptions(
    string VoiceName = "auto",
    double Rate = 1.02,
    double Volume = 1.0,
    LanguageCode Language = LanguageCode.Auto);

/// <summary>Text-to-speech output engine (e.g. Windows OneCore/SAPI, Piper).</summary>
public interface IVoiceOutput
{
    /// <summary>Speaks one clause and completes when playback has ended or was stopped. Returns false on engine failure.</summary>
    Task<bool> SpeakAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default);

    /// <summary>Stops playback immediately.</summary>
    void Stop();
}

/// <summary>Optional: a speech output that can start making the audio of the NEXT sentence while the current one plays (the voice loop calls it
/// one sentence ahead, so the next sentence follows without a pause). Never throws; a prefetch that is not used is simply dropped.</summary>
public interface IVoiceOutputPrefetch
{
    void Prefetch(string text, VoiceSpeakOptions options);
}

/// <summary>Optional: a speech output that says, once, why it could not use its preferred engine (for example "the Piper voice does not
/// answer, the Windows voice speaks instead"). <c>code</c> is a short stable code (no text of the reply, never a secret).</summary>
public interface IVoiceEngineNotices
{
    event Action<string>? EngineNotice;
}

/// <summary>Optional: a speech output that can say WHY its last speak call failed (which step, and the fix), instead of a generic "engine failed".
/// Null when the last call was spoken. Plain words, never text of the reply, never a secret.</summary>
public interface IVoiceFailureReason
{
    string? LastFailureReason { get; }
}

/// <summary>The measured result of a voice test: which engine spoke, when the first sound started (ms after the request) and the whole time.</summary>
public sealed record VoiceEngineTestResult(string Engine, bool Spoken, long? FirstAudioMs, long TotalMs, string? Reason);

/// <summary>Optional: a speech output that can run the Settings "Test voice" (speaks a short line and measures the first-audio time).</summary>
public interface IVoiceEngineTest
{
    Task<VoiceEngineTestResult> TestVoiceAsync(string text, LanguageCode language, CancellationToken ct = default);
}

/// <summary>Result of one transcription (legacy fields: succeeded, transcript, confidence, engine, error).</summary>
public sealed record VoiceTranscription(
    bool Succeeded,
    string Transcript,
    double Confidence,
    string Engine,
    string? Error);

/// <summary>What a streaming speech-to-text engine measured for one utterance (diagnostics only, never text). Times are in milliseconds:
/// FirstPartialMs from the first audio block to the first partial text, FinalMs from the end of the audio (finish call) to the end of the
/// utterance (all final text received); PassMs = engine time per step; LagMs = how far the live text was behind the newest sound.</summary>
public sealed record StreamingSttMetrics(double AudioSeconds, double? FirstPartialMs, double? FinalMs, double? MeanPassMs, double? MaxPassMs,
    double? LastLagMs, double? MaxLagMs, string? Language, int Partials, int Finals, double? EngineRealtimeFactor = null);

/// <summary>One utterance streamed to a live speech-to-text engine while it is spoken. <see cref="Feed"/> never blocks (it only queues).</summary>
public interface IStreamingUtterance : IDisposable
{
    /// <summary>Tentative text so far (firm words + the engine's current guess), raised on any thread.</summary>
    event Action<string>? Partial;
    /// <summary>Queues 16 kHz mono 16-bit PCM. Ignored after <see cref="FinishAsync"/> or Dispose.</summary>
    void Feed(short[] pcm16k);
    /// <summary>The engine ignores sound until <see cref="Resume"/> (Vaani is speaking: never transcribe her own voice).</summary>
    void Pause();
    void Resume();
    /// <summary>No more audio: returns the final text of the utterance (Succeeded=false with "no speech recognised" when nothing was heard).</summary>
    Task<VoiceTranscription> FinishAsync(CancellationToken ct);
    /// <summary>Measurements of this utterance (null until something was measured).</summary>
    StreamingSttMetrics? Metrics { get; }
}

/// <summary>Optional: a speech-to-text engine that transcribes while the user is still speaking (the voicemic sidecar).</summary>
public interface IStreamingSpeechToText
{
    /// <summary>True when the engine in use right now streams (the voice loop then feeds it live); false = the whole-utterance path.</summary>
    bool IsStreamingActive { get; }
    IStreamingUtterance BeginUtterance(string languageTag);
    /// <summary>Starts the engine in the background so the first utterance does not wait for it. Never throws.</summary>
    void Prewarm() { }
    /// <summary>Measurements of the last finished utterance (also of a whole-WAV call), or null.</summary>
    StreamingSttMetrics? LastMetrics { get; }
}

/// <summary>Microphone capture + speech-to-text engine (e.g. Whisper.net).</summary>
public interface IMicrophoneInput
{
    bool IsRecording { get; }

    /// <summary>Starts capture. Returns (false, reason) when the device cannot be opened.</summary>
    (bool Started, string Detail) StartRecording();

    /// <summary>Stops capture and transcribes what was recorded.</summary>
    Task<VoiceTranscription> StopAndTranscribeAsync(string languageTag, string engine, CancellationToken ct = default);

    /// <summary>Transcribes already captured 16-bit WAV bytes (legacy voice.transcribeWav).</summary>
    Task<VoiceTranscription> TranscribeWavAsync(byte[] wavBytes, string languageTag, string engine, CancellationToken ct = default);
}
