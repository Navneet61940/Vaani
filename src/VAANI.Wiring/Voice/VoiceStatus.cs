// Honest voice status for the shell (VX-a): what the microphone loop is really doing, the live input level, and whether speech-to-text can work at all.
// The shell subscribes to IVoiceStatusSource (reached as IVaaniRuntime.VoiceStatus); nothing here is faked: every value comes from the loop / the probe.
namespace VAANI.Wiring.Voice;

/// <summary>What the ears are doing right now. Heard carries the recognised text, NoSound carries the device name (see IVoiceStatusSource.Phase).</summary>
public enum VoiceListenPhase { Off, Listening, HearingSpeech, Transcribing, Heard, NoSound }

/// <summary>One input level sample. <c>Rms</c> is 0..1 of full scale (EnergyVoiceActivity.Rms); <c>IsSpeech</c> is the VAD verdict for that block.</summary>
public sealed record VoiceLevel(double Rms, bool IsSpeech, DateTimeOffset At);

/// <summary>Why speech-to-text can or cannot work. Installed = model file present and valid and the native runtime found (not proof it loads).</summary>
public enum SttAvailabilityKind { Installed, NotConfigured, ModelMissing, ModelInvalid, RuntimeMissing, NoTranscriber }

/// <summary>Result of the speech-to-text preflight. <c>Reason</c> is the exact English cause (null when Installed); <c>ModelPath</c> the configured path if any.</summary>
public sealed record SttAvailability(SttAvailabilityKind Kind, string? Reason, string? ModelPath)
{
    public bool IsAvailable => Kind == SttAvailabilityKind.Installed;
}

/// <summary>Cheap speech-to-text preflight: never loads the model on each call (results are cached on path + length + last write time).</summary>
public interface ISttAvailability
{
    SttAvailability Availability { get; }
    /// <summary>Forgets the cache and probes again (after the person changed the setting or installed a model).</summary>
    SttAvailability Recheck();
}

/// <summary>Everything the shell needs to show the microphone honestly. Events may be raised on any thread.</summary>
public interface IVoiceStatusSource
{
    /// <summary>EVERY VoiceFault of the loop, of every kind, with its exact reason (never dropped).</summary>
    event Action<VoiceFault>? Fault;
    /// <summary>Input level, at most 15 per second, while listening.</summary>
    event Action<VoiceLevel>? Level;
    /// <summary>Listening phase. The string is the heard text for Heard, the device name for NoSound (null when unknown), else null.</summary>
    event Action<VoiceListenPhase, string?>? Phase;
    SttAvailability SpeechToText { get; }
    SttAvailability RecheckSpeechToText();
    /// <summary>Awaits a fresh read of the settings, THEN probes: a model path the person just saved is seen by this call (the sync Recheck may still use the previous copy). Default: the sync recheck.</summary>
    Task<SttAvailability> RecheckSpeechToTextAsync(CancellationToken ct = default) => Task.FromResult(RecheckSpeechToText());
    /// <summary>Name of the microphone in use (setting voice.input.device), or null for the system default / unknown.</summary>
    string? InputDeviceName { get; }
    /// <summary>The shell tells the loop whether its window is in the foreground. When it is not (or in the tray) the wake word is always required.</summary>
    void SetWindowActive(bool active);
}
