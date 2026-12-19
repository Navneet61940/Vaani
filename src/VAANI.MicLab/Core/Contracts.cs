// Vaani Mic Lab - interface contract (written by the lead ML before the split; documented in docs/MICLAB.md section "Contract").
// Owner after the split: ML-a-core. ML-b-ui and ML-c bind to these types and never edit this file; a needed change is asked of ML-a
// (additive only: never rename or remove a member someone else binds to).
// Only types live here: the implementations are in the other files of VAANI.MicLab/Core (ML-a) and VAANI.MicLab/Content (ML-c).
using VAANI.Native.Mic;

namespace VAANI.MicLab.Core;

// ---------------------------------------------------------------- languages
/// <summary>Language mode of one transcription. Hinglish = Whisper language "hi" + a Roman-Hinglish initial prompt (bias to Roman script, best effort).</summary>
public enum LabLanguage { Auto, Hindi, English, Hinglish }

// ---------------------------------------------------------------- devices
public enum DeviceKind { Physical, RdpRemoteAudio, Virtual }

/// <summary>One capture device as the lab shows it. WarningEn/WarningHi are set for RdpRemoteAudio and Virtual devices (the banner text).</summary>
public sealed record LabDevice(int Index, string Name, int Channels, DeviceKind Kind, string? WarningEn, string? WarningHi);

/// <summary>Real catalog (NAudioMicDeviceCatalog underneath) or a fake in tests. Never throws: enumeration failure = empty list.</summary>
public interface ILabDeviceCatalog { IReadOnlyList<LabDevice> List(); }

// ---------------------------------------------------------------- levels
/// <summary>Levels of one block in dBFS (full scale = 0 dB; digital silence = <see cref="LevelMath.FloorDbfs"/>).</summary>
public readonly record struct LevelReading(double PeakDbfs, double RmsDbfs, bool Clipped, bool DigitalSilence);

/// <summary>Running signal state: NoSignal after 3 s of digital silence, ClippingWarning while clipped blocks were seen in the last ~1 s.</summary>
public sealed record SignalStatus(LevelReading Level, bool NoSignal, bool ClippingWarning, double SilentSeconds, bool SpeechDetected);

/// <summary>Result of the 1.5 s room check (nobody speaks): noise floor = RMS dBFS of the quietest 50 % of 20 ms blocks.</summary>
public sealed record RoomCheckResult(bool Ok, double NoiseFloorDbfs, double PeakDbfs, double Seconds, string VerdictEn, string VerdictHi, string? Error);

// ---------------------------------------------------------------- endpointing (VAD)
/// <summary>Defaults = the app's voice loop (VoiceLoopOptions: StartSpeechMs 60, EndSilenceMs 700, MaxUtteranceMs 30000; EnergyVoiceActivity threshold 0.02 RMS).</summary>
public sealed record EndpointOptions(int SilenceMs = 700, double Threshold = 0.02, int StartSpeechMs = 60, int MaxTakeMs = 30000, int PreRollMs = 300)
{
    public const int MinSilenceMs = 300, MaxSilenceMs = 2000;
}

public enum EndpointEvent { None, SpeechStarted, SpeechEnded, MaxLengthReached }

// ---------------------------------------------------------------- recording
public enum RecordMode { Toggle, HoldToTalk }
public enum StopReason { User, Silence, MaxLength, DeviceError, Cancelled }

public sealed record RecorderOptions(RecordMode Mode = RecordMode.Toggle, bool AutoStop = true, EndpointOptions? Endpoint = null)
{
    public EndpointOptions EffectiveEndpoint => Endpoint ?? new EndpointOptions();
}

/// <summary>One finished recording. Pcm16k = 16 kHz mono PCM16. RecordMs = wall time from start to stop; VadTailMs = silence recorded after the last speech
/// (time the user waited for auto-stop); SpeechEndOffsetMs = position of the end of speech in the take (null = no speech found).</summary>
public sealed record Take(string Id, DateTimeOffset StartedAt, short[] Pcm16k, StopReason StopReason, string DeviceName,
    double RecordMs, double VadTailMs, double? SpeechEndOffsetMs, bool Clipped, bool SilenceOnly, string? WavPath)
{
    public const int SampleRate = 16000;
    public double AudioSeconds => Pcm16k.Length / (double)SampleRate;
}

public enum LabAudioFailure { None, NoDevice, DeviceNotFound, DeviceBusy, OpenFailed, Disposed }
public sealed record LabAudioStart(bool Started, LabAudioFailure Failure, string Detail, LabDevice? Device);

/// <summary>
/// Microphone side of the lab: an always-on monitor (levels, room check) plus recording takes. Events are raised on the capture thread
/// (the UI marshals). Never throws on device problems: failures are typed.
/// </summary>
public interface ILabAudio : IDisposable
{
    event Action<SignalStatus>? Level;          // throttled to <= 20 per second
    event Action<EndpointEvent>? Endpoint;      // speech lamp + auto-stop
    event Action<Take>? TakeCompleted;
    event Action<string>? Fault;                // device lost / driver error, verbatim

    bool IsMonitoring { get; }
    bool IsRecording { get; }
    LabDevice? Device { get; }
    IReadOnlyList<LabDevice> ListDevices();

    LabAudioStart OpenMonitor(int deviceIndex);
    void CloseMonitor();
    Task<RoomCheckResult> RoomCheckAsync(TimeSpan duration, CancellationToken ct);

    /// <summary>Starts a take on the open monitor (opens it first when needed).</summary>
    LabAudioStart StartTake(int deviceIndex, RecorderOptions options);
    /// <summary>Ends the take; TakeCompleted follows (also for auto-stop). Returns the take or null when none was running.</summary>
    Take? StopTake(StopReason reason = StopReason.User);
    void CancelTake();
    /// <summary>Copy of the audio recorded so far in the current take (streaming experiment). Empty when not recording.</summary>
    short[] SnapshotTake();
}

// ---------------------------------------------------------------- transcription
public sealed record TranscribeSettings(string ModelPath, LabLanguage Language, int Threads, string? Prompt = null, float? Temperature = null, int? BeamSize = null)
{
    public const int MinThreads = 2, MaxThreads = 14;
}

/// <summary>Stage timings in ms. ModelLoadMs = 0 when the model was already loaded (cache hit; stated in Engine/Notes).</summary>
public sealed record StageTimings(double RecordMs, double VadTailMs, double ModelLoadMs, double TranscribeMs)
{
    /// <summary>What the user waits after they stopped speaking: VAD tail + load + transcribe.</summary>
    public double AfterSpeechMs => VadTailMs + ModelLoadMs + TranscribeMs;
}

public sealed record TranscribeResult(bool Ok, string Text, string? DetectedLanguage, double Confidence, double AudioSeconds,
    StageTimings Timings, double RealtimeFactor, string Engine, string? Error, TranscribeSettings Settings, bool Cancelled = false);

public sealed record ModelInfo(string Path, long SizeBytes, string Sha256Prefix, bool Usable, string? Problem);

/// <summary>Wraps the real WhisperNetTranscriber (one loaded model at a time). RealtimeFactor = TranscribeMs / audio ms (lower is faster; 1.0 = real time).</summary>
public interface ILabTranscriber : IDisposable
{
    Task<TranscribeResult> TranscribeAsync(short[] pcm16k, TranscribeSettings settings, CancellationToken ct, double recordMs = 0, double vadTailMs = 0);
    /// <summary>Size + sha256 prefix (first 12 hex) + ggml header check. Hashing a 574 MB file takes seconds: call off the UI thread.</summary>
    ModelInfo DescribeModel(string path);
}

/// <summary>Every ggml-*.bin in the lab's model folders (WhisperNetTranscriber.StandardModelDir + %LOCALAPPDATA%\Vaani\models\whisper-ggml) plus browsed files.</summary>
public interface IModelCatalog
{
    IReadOnlyList<string> Folders { get; }
    IReadOnlyList<string> FindModels();
}

// ---------------------------------------------------------------- accuracy
public sealed record ReferenceSentence(string Id, LabLanguage Language, string Text, string Category, bool Hard);

public sealed record NormalizeOptions(bool TransliterateDevanagari = false, bool SpellOutNumerals = false);

/// <summary>Edit distance result. Rate = (S + D + I) / RefCount; RefCount 0 with an empty hypothesis = 0, with a non-empty one = 1.</summary>
public sealed record EditResult(int Substitutions, int Deletions, int Insertions, int RefCount)
{
    public int Distance => Substitutions + Deletions + Insertions;
    public double Rate => RefCount == 0 ? (Insertions == 0 ? 0 : 1) : Distance / (double)RefCount;
}

public sealed record AccuracyItem(ReferenceSentence Reference, string Hypothesis, string NormalizedReference, string NormalizedHypothesis,
    EditResult Wer, EditResult Cer, string? TakeId, bool Synthetic, TranscribeResult? Result, string Comparison = "")
{
    // Comparison (additive, ML-a): which comparison was actually applied, e.g. "Roman: both sides transliterated (Hinglish)" or "Devanagari: compared as written".
}

public sealed record LanguageAverage(LabLanguage Language, int Count, double MeanWer, double MeanCer);

public sealed record AccuracySummary(IReadOnlyList<AccuracyItem> Items, IReadOnlyList<LanguageAverage> PerLanguage, IReadOnlyList<AccuracyItem> Worst, double OverallWer, double OverallCer);

/// <summary>Reference sentence set (ML-c: Content/reference_sentences.json, >= 40 items).</summary>
public interface IReferenceSet { IReadOnlyList<ReferenceSentence> All { get; } }

// ---------------------------------------------------------------- synthetic speech (ML-c)
public sealed record SyntheticAudio(bool Ok, short[] Pcm16k, string VoiceName, string? Error);

/// <summary>Synthesises a reference with an installed Windows voice (English via OneCore/SAPI, Hindi via Kalpana/Hemant/Swara if installed). Clearly SYNTHETIC.</summary>
public interface ISyntheticSpeech
{
    Task<SyntheticAudio> SynthesizeAsync(string text, LabLanguage language, CancellationToken ct);
}

// ---------------------------------------------------------------- A/B compare
public sealed record CompareRow(TranscribeSettings Settings, TranscribeResult Result, EditResult? Wer, EditResult? Cer);
public sealed record CompareTable(string TakeId, IReadOnlyList<CompareRow> Rows);

// ---------------------------------------------------------------- streaming experiment
public sealed record PartialResult(int Sequence, string Text, double AudioSeconds, double LatencyMs);

/// <summary>FinalLatencyMs = stop->final text with a full transcription at the end. StreamingFinalLatencyMs = stop->final text when the last partial
/// already covered all speech (then it is reused) else the full transcription; SavedMs = the difference (may be 0). Measured, not modelled.</summary>
public sealed record StreamingSummary(int Partials, double MeanPartialLatencyMs, double FinalLatencyMs, double StreamingFinalLatencyMs, double SavedMs, string Note);

// ---------------------------------------------------------------- session store
/// <summary>A session folder: %USERPROFILE%\Documents\VaaniMicLab\sessions\yyyyMMdd-HHmmss\ (WAVs, results.csv, results.json, summary.md, miclab.log).</summary>
public interface ILabSession
{
    string Folder { get; }
    string LogPath { get; }
    string SaveTakeWav(Take take);
    void RecordResult(Take take, TranscribeResult result, ReferenceSentence? reference, AccuracyItem? accuracy);
    void Log(string line);
    /// <summary>Writes results.csv, results.json and summary.md (plain markdown, no HTML). Returns the written paths.</summary>
    IReadOnlyList<string> WriteReport(AccuracySummary? accuracy, IReadOnlyList<CompareTable> compares, IReadOnlyList<StreamingSummary> streaming);
}

// ---------------------------------------------------------------- lab state machine (view-model core, non-WPF)
public enum LabState { Idle, Recording, Transcribing, Error }

public sealed record LabStateChange(LabState From, LabState To, string? Detail);

/// <summary>
/// The non-WPF state machine the main view model wraps. Idle -> Recording (StartRecording ok) -> Transcribing (take completed) -> Idle (result) |
/// Error (any failure; detail verbatim) -> Idle (ClearError / next StartRecording). Cancel during Transcribing -> Idle with a Cancelled result.
/// Illegal commands return false and change nothing.
/// </summary>
public interface ILabController : IDisposable
{
    LabState State { get; }
    string? LastError { get; }
    event Action<LabStateChange>? StateChanged;
    event Action<TranscribeResult, Take>? ResultReady;
    event Action<PartialResult>? Partial;
    /// <summary>Raised after the final transcription when streaming was on (additive, ML-a).</summary>
    event Action<StreamingSummary, Take>? StreamingSummaryReady;
    StreamingSummary? LastStreamingSummary { get; }
    IReadOnlyList<StreamingSummary> StreamingSummaries { get; }

    TranscribeSettings Settings { get; set; }
    RecorderOptions Recorder { get; set; }
    bool StreamingEnabled { get; set; }     // default false

    bool StartRecording(int deviceIndex);
    bool StopRecording();
    /// <summary>Legal only in Recording: discards the take (no transcription), state -> Idle with detail "cancelled". False elsewhere (additive, ML-a).</summary>
    bool CancelRecording();
    bool CancelTranscription();
    Task<TranscribeResult?> RetranscribeAsync(Take take, TranscribeSettings settings, CancellationToken ct);
    void ClearError();
}
