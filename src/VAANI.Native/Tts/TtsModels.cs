// Native TTS models. No Python/Node/web. Honest typed results (VoiceNotInstalled, NoAudioDevice, ...).
using VAANI.Core.Models;

namespace VAANI.Native.Tts;

public enum TtsEngineKind { OneCore, Sapi }

/// <summary>One really installed voice.</summary>
public sealed record VoiceInfo(TtsEngineKind Engine, string Id, string DisplayName, string LanguageTag, string Gender)
{
    public string PrimaryLanguage => LanguageTag.Split('-')[0].ToLowerInvariant();
}

/// <summary>What is really installed (probed, never assumed).</summary>
public sealed class VoiceInventory
{
    public IReadOnlyList<VoiceInfo> Voices { get; }
    public IReadOnlyList<string> ProbeNotes { get; }
    public VoiceInventory(IEnumerable<VoiceInfo> voices, IEnumerable<string>? probeNotes = null)
    {
        Voices = voices.ToList();
        ProbeNotes = (probeNotes ?? Array.Empty<string>()).ToList();
    }
    public IEnumerable<string> Languages => Voices.Select(v => v.LanguageTag).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x);
    public bool HasTag(string tag) => Voices.Any(v => v.LanguageTag.Equals(tag, StringComparison.OrdinalIgnoreCase));
    public bool HasPrimary(string primary) => Voices.Any(v => v.PrimaryLanguage == primary.ToLowerInvariant());
    public string Describe() => Voices.Count == 0 ? "(no voices)" :
        string.Join("; ", Voices.Select(v => $"{v.Engine}:{v.DisplayName}[{v.LanguageTag},{v.Gender}]"));
}

/// <summary>What a Hinglish (Roman Hindi) request should be spoken with. A setting, always stated in the result.</summary>
public enum HinglishVoicePolicy { HindiVoice, IndianEnglishVoice }

public enum SpeakOutcome { Spoken, Stopped, VoiceNotInstalled, NoAudioDevice, EngineFailed, EmptyText }

public sealed record VoiceSelection(VoiceInfo? Voice, string ResolvedTag, string Note, string? InstallHint)
{
    public bool Found => Voice is not null;
}

public sealed record TtsSpeakResult(
    SpeakOutcome Outcome,
    VoiceInfo? Voice,
    string RequestedLanguage,
    string ResolvedTag,
    string Note,
    string? InstallHint,
    string? Error,
    double AudioSeconds,
    string TimingKinds)
{
    public bool Ok => Outcome is SpeakOutcome.Spoken or SpeakOutcome.Stopped;
}

public enum TtsTimingKind { WordBoundary, SentenceBoundary, Envelope, Viseme }

/// <summary>
/// Timing event. WordBoundary/SentenceBoundary come from the engine; Envelope is an amplitude envelope from the PCM
/// and is NOT a viseme (no phoneme data exists) - it is labelled so. Viseme events (AV-b) come only from a real engine viseme stream:
/// Label "v0".."v21" (SAPI viseme id), Weight 1, TimeSeconds = start in the audio, DurationSeconds = how long the shape lasts.
/// </summary>
public sealed record TtsTimingEvent(TtsTimingKind Kind, string Label, float Weight, double TimeSeconds, double DurationSeconds);

/// <summary>Raw synthesis output: 16-bit PCM WAV bytes + engine boundaries.</summary>
public sealed record SynthOutput(byte[] Wav, IReadOnlyList<TtsTimingEvent> Boundaries)
{
    /// <summary>Where the mouth shapes of this utterance come from. Engines without viseme data keep the default (approximate envelope).</summary>
    public LipSyncSource LipSync { get; init; } = LipSyncSource.ApproximateEnvelope;

    /// <summary>Why the lip-sync is approximate (an honest note for diagnostics), or null.</summary>
    public string? LipSyncNote { get; init; }
}

public interface IVoiceCatalog
{
    VoiceInventory Probe();
}

public interface ISpeechSynthEngine
{
    TtsEngineKind Kind { get; }
    /// <summary>Synthesises to WAV. Rate: 1.0 normal. Throws on failure.</summary>
    Task<SynthOutput> SynthesizeAsync(VoiceInfo voice, string text, double rate, CancellationToken ct);
}

/// <summary>Plays WAV bytes; Stop() must return playback promptly.</summary>
public interface IWavPlayer
{
    /// <summary>Plays and completes at end or Stop. <paramref name="onPosition"/> is polled with the playback position.</summary>
    Task<PlayResult> PlayAsync(byte[] wav, double volume, Action<double>? onPosition, CancellationToken ct);
    void Stop();
}

public enum PlayEnd { Finished, Stopped, NoDevice, Failed }
public sealed record PlayResult(PlayEnd End, string? Error);
