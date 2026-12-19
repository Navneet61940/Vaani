// The voice side as VaaniRuntime sees it: listening state, stop controls, user captions, avatar frames. W4Ac's VoiceConversationLoop is
// adapted to this port by VoiceLoopChannel; tests use a fake. A null channel = typed-only runtime.
// The loop drives its own turns: it calls VaaniRuntime.HandleVoiceTurnAsync (the TurnHandler) and speaks the reply itself, so the runtime
// never speaks and never starts a turn from a caption (no double turn, no double speech).
namespace VAANI.Wiring.Assembly;

public interface IVoiceChannel : IAsyncDisposable
{
    bool CanListen { get; }
    bool CanSpeak { get; }
    /// <summary>Why the microphone / speech-to-text / speech engines are limited or missing, in words.</summary>
    IReadOnlyList<UnavailableCapability> Unavailable { get; }
    /// <summary>False when listening cannot start (reason is in <see cref="Unavailable"/>).</summary>
    bool StartListening();
    void StopListening();
    /// <summary>Stops speech and the avatar's mouth at once.</summary>
    void StopSpeech();
    /// <summary>What the user said by voice (partial and final), for display. Never starts a turn.</summary>
    event Action<TranscriptEvent>? Transcript;
    /// <summary>Presence changes and viseme / envelope frames from the loop.</summary>
    event Action<AvatarEvent>? Avatar;
}
