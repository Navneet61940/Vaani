using System;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Shell.Ports;

public interface IVoicePort
{
    Task<PortResult> StartListeningAsync(CancellationToken ct);
    Task<PortResult> StopListeningAsync(CancellationToken ct);
    Task<PortResult> StopSpeakingAsync(CancellationToken ct);
    /// <summary>Availability of speech input, with the missing piece named when not available.</summary>
    PortResult Availability { get; }
    /// <summary>Partial words while listening (live caption).</summary>
    event Action<string>? PartialHeard;
    /// <summary>Final recognised text.</summary>
    event Action<string>? FinalHeard;

    /// <summary>True when the engine itself runs the turn of a recognised sentence (the runtime voice loop): FinalHeard then only SHOWS what was said,
    /// the shell must not send it a second time. The answer arrives through IConversationPort.TurnArrived.</summary>
    bool EngineRunsVoiceTurns => false;

    /// <summary>A voice problem (typed kind name + the exact plain reason). Default: never raised (fakes).</summary>
    event Action<VoiceFaultNotice>? Faulted { add { } remove { } }
    /// <summary>Live input level 0..1 while listening (about 15 per second). Default: never raised.</summary>
    event Action<double>? LevelChanged { add { } remove { } }
    /// <summary>What the ears are doing (see <see cref="VoicePhase"/>); the string is the heard text (Heard) or the microphone name (NoSound).</summary>
    event Action<VoicePhase, string?>? PhaseChanged { add { } remove { } }

    /// <summary>Whether speech-to-text can run (model present and loadable). Default: same as <see cref="Availability"/>.</summary>
    PortResult SpeechToTextAvailability => Availability;
    /// <summary>Re-reads the speech-to-text availability from disk (after the model path changed or the user clicked again).</summary>
    PortResult RecheckSpeechToText() => Availability;
    /// <summary>Same, but waits for the saved settings to be read first, so a model path saved a moment ago is seen by THIS call. Default: the sync recheck.</summary>
    Task<PortResult> RecheckSpeechToTextAsync(CancellationToken ct) => Task.FromResult(RecheckSpeechToText());
    /// <summary>The main window gained or lost focus (it decides whether the wake word is required). Default: ignored.</summary>
    void SetWindowActive(bool active) { }
}

/// <summary>What the ears are doing, mirrored from the wiring layer so that Ports never depend on Wiring types.</summary>
public enum VoicePhase { Off, Listening, HearingSpeech, Transcribing, Heard, NoSound }

/// <summary>One voice problem. <paramref name="Kind"/> is the wiring fault kind name (an unknown name is still shown with its reason); <paramref name="EndsListening"/> is true when listening stopped because of it.</summary>
public sealed record VoiceFaultNotice(string Kind, string Reason, bool EndsListening, DateTimeOffset At);
