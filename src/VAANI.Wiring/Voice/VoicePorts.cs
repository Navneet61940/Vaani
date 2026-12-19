// Ports and records of the live voice loop (W4Ac, PLAN_2026-12-12 gates G1/G2/G9/G10). Pure logic over interfaces: no device, no network.
// Honest limits are written next to the port they concern (frames, partial captions, visemes).
using VAANI.App.Interact;
using VAANI.Core.Models;

namespace VAANI.Wiring.Voice;

/// <summary>Decides, for one block of 16-bit mono PCM, whether it contains speech. Pure and fast: called from the audio thread.</summary>
public interface IVoiceActivity
{
    bool IsSpeech(short[] pcm16);
}

/// <summary>
/// Default voice-activity detector: a block is speech when its RMS level is at or above <c>Threshold</c> (fraction of full scale).
/// It measures loudness only (no model): a loud non-speech noise counts as speech and a very quiet voice does not.
/// </summary>
public sealed class EnergyVoiceActivity : IVoiceActivity
{
    public const double DefaultThreshold = 0.02;
    private readonly double _threshold;

    public EnergyVoiceActivity(double threshold = DefaultThreshold) =>
        _threshold = double.IsFinite(threshold) && threshold > 0 && threshold < 1 ? threshold : DefaultThreshold;

    public double Threshold => _threshold;

    public static double Rms(short[] pcm)
    {
        if (pcm is null || pcm.Length == 0) return 0;
        double sum = 0;
        foreach (var s in pcm) sum += (double)s * s;
        return Math.Sqrt(sum / pcm.Length) / 32768.0;
    }

    public bool IsSpeech(short[] pcm16) => Rms(pcm16) >= _threshold;
}

/// <summary>
/// A source of live microphone blocks (16-bit mono PCM) that drives hands-free listening. NOTE: the existing IMicrophoneInput records a whole
/// utterance and offers no live blocks, so a real adapter in VAANI.Native must expose them; without one hands-free listening is unavailable
/// (push-to-talk still works) and the loop says so.
/// </summary>
public interface IMicFrameSource
{
    event Action<short[]>? Frame;

    /// <summary>
    /// True when this source carries the audio itself (live device blocks): the loop then collects the utterance (pre-roll + speech)
    /// from the blocks and transcribes it with TranscribeWavAsync instead of calling IMicrophoneInput.StartRecording (a second capture of
    /// the same device would lose the first moments of the utterance). Default false = legacy behaviour.
    /// </summary>
    bool ProvidesAudio => false;

    /// <summary>Opens the live device. Default: nothing to open (blocks are pushed by someone else).</summary>
    MicFrameStart Start() => new(true, null, MicFrameFailure.None);

    /// <summary>Closes the live device.</summary>
    void Stop() { }
}

public enum MicFrameFailure { None, NoDevice, DeviceNotFound, OpenFailed, Other }

/// <summary>Result of opening the live microphone, with a typed reason.</summary>
public sealed record MicFrameStart(bool Started, string? Reason, MicFrameFailure Failure);

/// <summary>Optional: a microphone / STT engine that can report partial text while the user is still speaking.</summary>
public interface IPartialTranscriptSource
{
    event Action<string>? PartialTranscript;
}

/// <summary>Optional: a speech engine that reports mouth shapes / loudness while it speaks. IVoiceOutput alone does not (presence only then).</summary>
public interface IVoiceOutputWithVisemes : IVoiceOutput
{
    event Action<VisemeFrame>? Viseme;
    event Action<float>? Envelope;

    /// <summary>Raised when an utterance is about to start: true = real viseme data follows (VisemeFrame ids "v0".."v21"), false = only the loudness envelope (lip-sync is approximate and must be labelled so). Default: never raised.</summary>
    event Action<bool>? UtteranceStarting { add { } remove { } }
}

/// <summary>The avatar as the loop sees it. The shell / avatar host implements it.</summary>
public interface IAvatarPort
{
    void SetPresence(PresenceState state);
    void PushViseme(VisemeFrame frame);
    void PushEnvelope(float envelope);
    /// <summary>Stops the mouth movement at once (barge-in, stop speech, stop all).</summary>
    void HaltLipSync();
}

/// <summary>What the turn callback hands back: the reply text (or a stream of reply pieces), the language to speak it in, control orders.</summary>
/// <param name="ReplyText">Whole reply text, or null.</param>
/// <param name="ReplyLanguage">Language of the reply (spoken in this language).</param>
/// <param name="ReplyPieces">Optional streamed pieces; when present they are spoken sentence by sentence as they arrive and ReplyText is ignored.</param>
/// <param name="StopSpeech">The turn was a "be quiet" control order: stop speaking now.</param>
/// <param name="StopAll">The turn was an emergency stop: stop speech, listening and the in-flight turn.</param>
/// <param name="Error">A plain-language reason when the turn could not be handled (spoken/captioned honestly by the caller, not by the loop).</param>
public sealed record TurnHandlerResult(string? ReplyText, LanguageCode ReplyLanguage, IAsyncEnumerable<string>? ReplyPieces = null,
    bool StopSpeech = false, bool StopAll = false, string? Error = null);

/// <summary>The engine turn: text + the language packet (detected language / chip) in, a reply out. W4Aa's runtime adapts its TurnExecutor to this.</summary>
public delegate Task<TurnHandlerResult> TurnHandler(string text, LanguageCode language, CancellationToken ct);

public enum VoiceInputMode { Off, HandsFree, PushToTalk }
public enum CaptionSpeaker { User, Vaani }

/// <summary>A live caption: partial or final text, who said it, in which language.</summary>
public sealed record CaptionEvent(CaptionSpeaker Speaker, string Text, bool IsFinal, LanguageCode Language, DateTimeOffset At);

public enum VoiceFaultKind { MicUnavailable, MicStartFailed, SttFailed, TtsUnavailable, TtsFailed, TurnFailed, HandsFreeUnavailable, WakeUnavailable,
    /// <summary>15 s of silence while listening (the device delivers no sound).</summary>
    NoSound,
    /// <summary>The engine returned empty / garbage / whitespace text.</summary>
    SttEmpty,
    /// <summary>Preflight refusal: speech-to-text is not installed.</summary>
    SttNotInstalled }

/// <summary>An honest, plain-language problem (never swallowed).</summary>
public sealed record VoiceFault(VoiceFaultKind Kind, string PlainReason, DateTimeOffset At);

/// <summary>User speech (or a push-to-talk press) stopped Vaani's speech; <c>Latency</c> is measured with the injected clock from the first speech block.</summary>
public sealed record BargeInEvent(TimeSpan Latency, DateTimeOffset At);

public enum VoiceTurnStatus { Handled, NotAddressed, Empty, SttFailed, TurnFailed, Cancelled }

/// <summary>The outcome of one heard utterance.</summary>
public sealed record VoiceTurnOutcome(VoiceTurnStatus Status, string Transcript, LanguageCode Language, string? Reply, string? Error);

public sealed record VoiceStartResult(bool Started, string? Reason, MicFrameFailure Failure = MicFrameFailure.None);

/// <summary>Tunables (all have working defaults).</summary>
public sealed record VoiceLoopOptions
{
    public int SampleRate { get; init; } = 16000;
    /// <summary>Speech must last this long before it counts (also the barge-in confirmation time; must stay well under 150 ms).</summary>
    public int StartSpeechMs { get; init; } = 60;
    /// <summary>Silence that ends an utterance.</summary>
    public int EndSilenceMs { get; init; } = 700;
    /// <summary>Owner 2026-12-19 ("most of the time Vaani just sleeps"): while the turn is still being worked on she says ONE short line after <see cref="VAANI.Brain.Reflex.QuickAckProvider.QuickAckMs"/> and
    /// "still working" every <see cref="StillWorkingEveryMs"/>, in the turn's language. 0 StillWorkingEveryMs = only the first line; WorkingAcks false = silent (tests).</summary>
    public bool WorkingAcks { get; init; } = true;
    public int StillWorkingEveryMs { get; init; } = 12000;
    /// <summary>Owner 2026-12-19: a recording whose loudest moment is below this (0..1 of full scale) is room noise, not a voice, and is never sent to the speech engine (Whisper writes "Mm hmm", "See you at the end of the day" for it).
    /// Measured in the owner's logs: those noise clips peaked at 0.0013-0.0032, real speech at 0.0587 and above. 0 = off.</summary>
    public double MinSpeechPeak { get; init; } = 0.01;
    public int MaxUtteranceMs { get; init; } = 30000;
    /// <summary>Hands-free needs the name "Vaani" (read by LanguageUnderstandingService + LanguagePolicy) unless a conversation is going on.</summary>
    public bool RequireWakeWord { get; init; } = true;
    /// <summary>After Vaani spoke, a follow-up without the name is accepted for this long.</summary>
    public TimeSpan FollowUpWindow { get; init; } = TimeSpan.FromSeconds(8);
    /// <summary>Plain reasons supplied by the caller's probes (used in the typed-only list when a port is missing).</summary>
    /// <summary>Audio kept from before speech was confirmed, so the start of the first word is not cut (only with a source that ProvidesAudio).</summary>
    public int PreRollMs { get; init; } = 300;
    /// <summary>
    /// Echo gate (NOT acoustic echo cancellation): while Vaani speaks and for EchoTailMs afterwards, a mic block counts as speech only when its
    /// level exceeds the loudest echo seen so far times EchoMargin. The echo level is learned from the mic itself during the first
    /// EchoCalibrationMs of each reply (blocks then never count as speech: a user talking in that window raises the estimate) and from
    /// blocks below the gate afterwards; optionally seeded from the playback envelope x EchoCoupling (0 = off, unmeasured per device).
    /// Defaults leave calibration off (0), so out of the box barge-in reacts to any speech-level block; the shell should set about 120 ms
    /// once it has tried the speaker/mic pair. A user speaking more quietly than the echo cannot interrupt (use push-to-talk / headset).
    /// </summary>
    public bool EchoSuppression { get; init; } = true;
    public double EchoMargin { get; init; } = 2.0;
    public int EchoCalibrationMs { get; init; } = 0;
    public int EchoTailMs { get; init; } = 250;
    /// <summary>Lowest mic level (RMS 0..1) that can count as the person while she speaks (owner 2026-12-18: her own voice became questions). 0 = off.</summary>
    public double EchoFloor { get; init; } = 0;
    public double EchoCoupling { get; init; } = 0.0;
    public string? MicUnavailableReason { get; init; }
    public string? SpeechOutputUnavailableReason { get; init; }
}

/// <summary>What the speech-to-text engine said about one heard utterance (EXC-07 / EXB-20): its confidence (null = the engine gave none, or the
/// sentence did not come from the speech engine at all) and the engine label.</summary>
public sealed record VoiceHeard(double? SttConfidence, string? Engine);

/// <summary>
/// Carries <see cref="VoiceHeard"/> from the voice loop to the turn handler for the duration of one handler call (an AsyncLocal, so it flows
/// into the awaited handler and never leaks to another turn). The TurnHandler delegate keeps its (text, language, ct) shape so every existing
/// caller compiles; VaaniRuntime.HandleVoiceTurnAsync reads <see cref="Current"/> and passes the confidence to the executor and
/// PermissionManager.Authorize(isVoiceInput: true, asrConfidence: ...). A spoken turn without a value is treated as UNKNOWN confidence.
/// </summary>
public static class VoiceTurnContext
{
    private static readonly AsyncLocal<VoiceHeard?> s_current = new();

    /// <summary>The utterance being handled right now on this async flow, or null.</summary>
    public static VoiceHeard? Current => s_current.Value;

    /// <summary>Sets the value for the code that runs inside the returned scope; disposing restores the previous value.</summary>
    public static IDisposable Begin(VoiceHeard heard)
    {
        var previous = s_current.Value;
        s_current.Value = heard;
        return new Scope(previous);
    }

    private sealed class Scope(VoiceHeard? previous) : IDisposable
    {
        private bool _done;
        public void Dispose() { if (_done) return; _done = true; s_current.Value = previous; }
    }
}
