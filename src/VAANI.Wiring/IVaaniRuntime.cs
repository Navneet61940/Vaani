using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Wiring.Models;
namespace VAANI.Wiring;

public enum PresenceState { Idle, Listening, Thinking, Speaking, Working }
public enum WorkItemState { Queued, Running, Done, Failed, Cancelled }
public sealed record TranscriptEvent(string Text, bool IsFinal, LanguageCode Language, string Source /* "voice" | "typed" */, DateTimeOffset At);
public sealed record VisemeFrame(string VisemeId, float Weight, double TimestampSeconds);
public sealed record AvatarEvent(PresenceState Presence, VisemeFrame? Viseme, float Envelope)
{
    /// <summary>Set when this event announces a new emotion for the face (raised at turn completion, before the words are spoken). Null = no emotion change.</summary>
    public VAANI.Brain.Conversation.AvatarEmotion? Emotion { get; init; }
    public double EmotionIntensity { get; init; }
    /// <summary>Set (true) on the first event of an utterance that has real viseme data, false when the voice gives only a loudness envelope (lip-sync is then approximate). Null = unchanged.</summary>
    public bool? VisemeData { get; init; }
    /// <summary>True when <see cref="Envelope"/> is a real loudness frame of the audio being played (0 is a valid value: silence between words closes the mouth). False = a presence event whose Envelope is just 0.</summary>
    public bool EnvelopeFrame { get; init; }
}
public sealed record WorkItemView(string Id, string Title, string ProgressSentence, TimeSpan Elapsed, WorkItemState State, string? Result);
public sealed record ConfirmRequest(string Id, string PlainQuestion, LanguageCode Language, string ActionSummary);
public sealed record TurnView(string TurnId, TurnResult Result, string? SpokenReply, bool NeedsConfirmation, ConfirmRequest? Confirm, string? ActFailure /* honest typed reason when an act/work could not run */, DateTimeOffset At)
{
    /// <summary>The avatar emotion and intensity for this turn: the turn's own emotion re-constrained with what only the executor knows (a failed act, a pending confirmation). The face never contradicts the words.</summary>
    public EmotionDecision FaceEmotion => EmotionPolicy.Resolve(Result, ActFailure, NeedsConfirmation);
    /// <summary>Set only when the turn is degraded because no brain answered: the real reason (hosting not signed in, brain switch off, the brain failed,
    /// nothing set up, or unknown). The spoken reply stays the short degraded line; the UI shows the fix as a note. Null otherwise.</summary>
    public BrainUnavailable? BrainUnavailable { get; init; }
}
public sealed record BrainStatus(string BrainName /* which brain answered: "selfbrain", "openai", "rules", "none" ... */, bool LeftMachine, decimal BudgetUsed, decimal? MonthlyCap, IReadOnlyList<string> DegradedFlags);
public sealed record UnavailableCapability(string Id, string PlainReason);
public interface IVaaniRuntime : IAsyncDisposable
{
    /// <summary>Runs one typed turn. <paramref name="languageOverride"/> (null = auto) forces the reply language for this turn and the next ones (the person's explicit language choice).</summary>
    Task<TurnView> SubmitTextAsync(string text, CancellationToken ct = default, LanguageCode? languageOverride = null);
    bool StartListening();             // false when mic/STT unavailable (reason in Unavailable)
    void StopListening();
    void StopSpeech();
    /// <summary>THE E-STOP (VAANI.Security.EmergencyStop): kill switch first, then in-flight turns and work, speech, lip-sync and listening are stopped, then the model server is asked to stop.
    /// The typed result carries the number of client operations cancelled and the honest server outcome (Reached / NotConfigured / Failed + reason). Never throws for ordinary failures.</summary>
    Task<EmergencyStopResult> StopAllAsync();
    /// <summary>Cancels ONE running work item (id or exact title). True when an active item was cancelled; false when no such active item exists.</summary>
    Task<bool> StopWorkAsync(string workId, CancellationToken ct = default);
    /// <summary>The model delegates (planner / language / screen / scaffold / ears roles) over the same gateway the conversation uses, so UI features (the Lens) call the REAL model.
    /// Null when this runtime has no model gateway (a test runtime): callers must then say the model is unavailable.</summary>
    ModelDelegates? Models { get; }
    void StopAll();                    // sync wrapper
    event Action<TranscriptEvent> Transcript;
    event Action<TurnView> TurnCompleted;
    event Action<WorkItemView> WorkChanged;
    event Action<AvatarEvent> Avatar;
    event Action<BrainStatus> Status;
    event Action<ConfirmRequest> ConfirmRequested;
    PresenceState Presence { get; }
    BrainStatus CurrentStatus { get; }
    IReadOnlyList<WorkItemView> WorkItems { get; }
    IReadOnlyList<UnavailableCapability> Unavailable { get; }
    /// <summary>Honest voice status (phase, level, faults, speech-to-text preflight). Null when this runtime has no voice channel that reports it.</summary>
    VAANI.Wiring.Voice.IVoiceStatusSource? VoiceStatus => null;
    bool TypedOnly { get; }            // true when mic/STT/TTS engines are unavailable
}
