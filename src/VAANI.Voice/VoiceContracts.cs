using VAANI.Core.Models;

namespace VAANI.Voice;

public enum VoiceLoopState
{
    MicOff,
    Standby,
    WakeWordArmed,
    Listening,
    Thinking,
    Speaking,
    Interrupted
}

public interface IVoicePipeline
{
    VoiceLoopState State { get; }
    LanguageCode ActiveLanguage { get; }
    Task InterruptImmediateAsync(CancellationToken ct = default);
}
