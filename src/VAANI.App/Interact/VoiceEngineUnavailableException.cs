// Typed honest failure for the native voice layer (no engine registered yet).
namespace VAANI.App.Interact;

public enum VoiceEngineKind
{
    Output,
    Microphone,
    SpeakerIdentity
}

/// <summary>Thrown when a voice operation needs an engine that is not registered. Never silently substituted.</summary>
public sealed class VoiceEngineUnavailableException : InvalidOperationException
{
    public VoiceEngineKind Engine { get; }

    public VoiceEngineUnavailableException(VoiceEngineKind engine, string operation)
        : base($"Voice operation '{operation}' needs the {engine} engine, but none is registered in this build.")
    {
        Engine = engine;
    }
}

public enum VoiceEnrollmentFailure
{
    TooFewSamples,
    NoValidSpeech,
    InvalidSampleRate
}

/// <summary>Thrown when speaker enrolment cannot produce a trustworthy voiceprint.</summary>
public sealed class VoiceEnrollmentException : Exception
{
    public VoiceEnrollmentFailure Reason { get; }

    public VoiceEnrollmentException(VoiceEnrollmentFailure reason, string message) : base(message)
    {
        Reason = reason;
    }
}
