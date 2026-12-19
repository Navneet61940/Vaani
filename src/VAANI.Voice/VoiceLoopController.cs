using System.Text;
using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Voice;

public sealed record VoiceActivationDecision(
    bool Accepted,
    bool WakeWordMatched,
    SpeakerVerificationResult SpeakerVerification,
    LanguageCode ResolvedLanguage,
    string Reason)
{
    /// <summary>"model" when the language/wake judgement came from the model packet, "rules" for the labelled degraded fallback,
    /// "none" when no judgement was made (mic off, unauthorized speaker before understanding).</summary>
    public string By { get; init; } = "rules";

    /// <summary>The full policy decision (null when the turn was rejected before understanding).</summary>
    public LanguageDecision? Language { get; init; }

    /// <summary>Why the model was not used for this turn (None when it was used).</summary>
    public LanguageUnderstandingError UnderstandingError { get; init; } = LanguageUnderstandingError.NoModel;
}

/// <summary>
/// Full-duplex voice loop state machine with wake-word detection ("Hey VAANI"),
/// local speaker-verification dual gate, authorized-only barge-in interruption,
/// configurable standby timeout, automatic EN/HI/Hinglish language override parsing,
/// and clause-level TTS splitting.
/// Wave 2 (A3.1): the wake decision and the language / switch request are read by an injected <see cref="ILanguageUnderstanding"/>
/// (model packet + pure <see cref="LanguagePolicy"/>) in <see cref="EvaluateVoiceInputAsync"/>. The synchronous
/// <see cref="EvaluateVoiceInput"/>, <see cref="ContainsWakeWord"/> and <see cref="ResolveTurnLanguage"/> use the closed degraded fallback
/// <see cref="LanguageRules"/> only (By = "rules"); the old wake / override regexes moved there (phonetic name match, never on reported
/// speech, questions or sentences about Vaani).
/// </summary>
public sealed partial class VoiceLoopController : IVoicePipeline
{
    private readonly object _gate = new();
    private readonly SpeakerVerificationService? _speakerVerifier;
    private readonly ILanguageUnderstanding? _understanding;
    private VoiceLoopState _state = VoiceLoopState.Standby;
    private LanguageCode _activeLanguage = VaaniLanguage.Default;   // the person's language (default Hinglish); never Auto (owner decision 2026-12-13)
    private CancellationTokenSource? _activeTurnCts;
    private DateTimeOffset _lastActivityUtc = DateTimeOffset.UtcNow;
    private int _conversationTimeoutSeconds = 30;

    public VoiceLoopController(SpeakerVerificationService? speakerVerifier = null, ILanguageUnderstanding? understanding = null)
    {
        _speakerVerifier = speakerVerifier;
        _understanding = understanding;
    }

    /// <summary>True when a model-backed understanding is attached (the async path then reads with the model first).</summary>
    public bool HasLanguageUnderstanding => _understanding is not null;

    public event Action? OnBargeIn;
    public event Action<VoiceLoopState>? OnStateChanged;

    public VoiceLoopState State
    {
        get { lock (_gate) return _state; }
    }

    public LanguageCode ActiveLanguage
    {
        get { lock (_gate) return _activeLanguage; }
    }

    public int ConversationTimeoutSeconds
    {
        get { lock (_gate) return _conversationTimeoutSeconds; }
        set { lock (_gate) _conversationTimeoutSeconds = Math.Clamp(value, 5, 600); }
    }

    public bool IsInActiveConversation
    {
        get
        {
            lock (_gate)
            {
                return _state is VoiceLoopState.Listening or VoiceLoopState.Thinking or VoiceLoopState.Speaking;
            }
        }
    }

    public void TouchConversationActivity(DateTimeOffset? nowUtc = null)
    {
        lock (_gate) _lastActivityUtc = nowUtc ?? DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Automatically returns VAANI to Standby if the configured conversation inactivity timeout has elapsed.
    /// </summary>
    public bool CheckAndApplyStandbyTimeout(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        bool transitioned = false;
        lock (_gate)
        {
            if (_state is VoiceLoopState.Listening or VoiceLoopState.Thinking or VoiceLoopState.Speaking or VoiceLoopState.Interrupted)
            {
                if ((now - _lastActivityUtc).TotalSeconds >= _conversationTimeoutSeconds)
                {
                    _state = VoiceLoopState.Standby;
                    transitioned = true;
                }
            }
        }
        if (transitioned) OnStateChanged?.Invoke(VoiceLoopState.Standby);
        return transitioned;
    }

    /// <summary>
    /// Evaluates incoming voice audio + transcript against BOTH the wake word (when in Standby/WakeWordArmed)
    /// AND the local speaker verifier. Rejects and ignores unauthorized speakers, noise, and playback.
    /// </summary>
    public VoiceActivationDecision EvaluateVoiceInput(
        string transcript,
        ReadOnlySpan<float> audioPcm,
        int sampleRate = 16000,
        DateTimeOffset? nowUtc = null)
    {
        CheckAndApplyStandbyTimeout(nowUtc);

        var currentState = State;
        if (currentState == VoiceLoopState.MicOff)
        {
            return new VoiceActivationDecision(
                Accepted: false,
                WakeWordMatched: false,
                SpeakerVerification: new SpeakerVerificationResult(false, 0.0, 0.84, "MicOff", 0, 0, 0, "Microphone is turned OFF."),
                ResolvedLanguage: ActiveLanguage,
                Reason: "Microphone is turned OFF.");
        }
        var rules = LanguageUnderstandingService.RulesOnly(transcript);
        var decision = LanguagePolicy.Decide(rules.Packet, rules.NameHit, ActiveLanguage, transcript);
        var wakeMatched = decision.AddressedToVaani;
        var needsWakeWord = currentState is VoiceLoopState.Standby or VoiceLoopState.WakeWordArmed;

        var speakerResult = _speakerVerifier is not null
            ? _speakerVerifier.Verify(audioPcm, sampleRate)
            : new SpeakerVerificationResult(true, 1.0, 0.84, "NotEnrolled", 0, 0, 0, "No speaker verifier attached.");

        if (!speakerResult.IsAuthorized)
        {
            return new VoiceActivationDecision(
                Accepted: false,
                WakeWordMatched: wakeMatched,
                SpeakerVerification: speakerResult,
                ResolvedLanguage: ActiveLanguage,
                Reason: $"Ignored voice input: {speakerResult.Reason}");
        }

        if (needsWakeWord && !wakeMatched)
        {
            return new VoiceActivationDecision(
                Accepted: false,
                WakeWordMatched: false,
                SpeakerVerification: speakerResult,
                ResolvedLanguage: ActiveLanguage,
                Reason: "Standing by — wake word ('Hey VAANI' / 'हे वाणी') required to activate.");
        }

        if (decision.SwitchApplied && decision.NewPreference is LanguageCode np) SetLanguagePreference(np);
        TouchConversationActivity(nowUtc);
        SetState(VoiceLoopState.Listening);

        return new VoiceActivationDecision(
            Accepted: true,
            WakeWordMatched: wakeMatched,
            SpeakerVerification: speakerResult,
            ResolvedLanguage: decision.ReplyLanguage,
            Reason: "Authorized speaker and wake-word gate passed.")
        { By = LanguageWire.By_Rules, Language = decision, UnderstandingError = rules.Error };
    }

    /// <summary>
    /// Model-based evaluation: speaker gate first (no model call for a stranger), then ONE understanding call (model packet, or the labelled
    /// rules fallback when no model / it fails), then the pure <see cref="LanguagePolicy"/> decides wake, switch and reply language.
    /// In Standby / WakeWordArmed the turn is accepted only when the policy says the sentence is addressed to Vaani by name.
    /// </summary>
    public async Task<VoiceActivationDecision> EvaluateVoiceInputAsync(
        string transcript,
        ReadOnlyMemory<float> audioPcm,
        int sampleRate = 16000,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        CheckAndApplyStandbyTimeout(nowUtc);
        if (State == VoiceLoopState.MicOff)
        {
            return new VoiceActivationDecision(
                Accepted: false,
                WakeWordMatched: false,
                SpeakerVerification: new SpeakerVerificationResult(false, 0.0, 0.84, "MicOff", 0, 0, 0, "Microphone is turned OFF."),
                ResolvedLanguage: ActiveLanguage,
                Reason: "Microphone is turned OFF.")
            { By = LanguageWire.By_None, UnderstandingError = LanguageUnderstandingError.None };
        }

        var speakerResult = _speakerVerifier is not null
            ? _speakerVerifier.Verify(audioPcm.Span, sampleRate)
            : new SpeakerVerificationResult(true, 1.0, 0.84, "NotEnrolled", 0, 0, 0, "No speaker verifier attached.");
        if (!speakerResult.IsAuthorized)
        {
            return new VoiceActivationDecision(
                Accepted: false,
                WakeWordMatched: false,
                SpeakerVerification: speakerResult,
                ResolvedLanguage: ActiveLanguage,
                Reason: $"Ignored voice input: {speakerResult.Reason}")
            { By = LanguageWire.By_None, UnderstandingError = LanguageUnderstandingError.None };
        }

        LanguageUnderstandingResult understood;
        if (_understanding is null) understood = LanguageUnderstandingService.RulesOnly(transcript);
        else
        {
            try { understood = await _understanding.UnderstandAsync(transcript, ct).ConfigureAwait(false); }
            catch (Exception)
            {
                // the contract says never throw; a broken implementation still must not crash the voice loop: degrade, labelled
                understood = LanguageUnderstandingService.RulesOnly(transcript) with { Error = LanguageUnderstandingError.ModelFailed, Detail = "understanding threw" };
            }
        }

        var decision = LanguagePolicy.Decide(understood.Packet, understood.NameHit, ActiveLanguage, transcript);
        var needsWakeWord = State is VoiceLoopState.Standby or VoiceLoopState.WakeWordArmed;
        if (needsWakeWord && !decision.AddressedToVaani)
        {
            return new VoiceActivationDecision(
                Accepted: false,
                WakeWordMatched: false,
                SpeakerVerification: speakerResult,
                ResolvedLanguage: ActiveLanguage,
                Reason: $"Standing by — not addressed to Vaani ({decision.Reason}).")
            { By = understood.By, Language = decision, UnderstandingError = understood.Error };
        }

        if (decision.SwitchApplied && decision.NewPreference is LanguageCode np) SetLanguagePreference(np);
        TouchConversationActivity(nowUtc);
        SetState(VoiceLoopState.Listening);
        return new VoiceActivationDecision(
            Accepted: true,
            WakeWordMatched: decision.AddressedToVaani,
            SpeakerVerification: speakerResult,
            ResolvedLanguage: decision.ReplyLanguage,
            Reason: needsWakeWord ? "Authorized speaker and wake gate passed." : "Authorized speaker in an active conversation.")
        { By = understood.By, Language = decision, UnderstandingError = understood.Error };
    }

    /// <summary>
    /// Performs live barge-in interruption ONLY if the audio comes from the authorized speaker.
    /// </summary>
    public async Task<(bool Interrupted, SpeakerVerificationResult Verification)> TryAuthorizedBargeInAsync(
        ReadOnlyMemory<float> audioPcm,
        int sampleRate = 16000,
        CancellationToken ct = default)
    {
        if (State == VoiceLoopState.MicOff)
        {
            return (false, new SpeakerVerificationResult(false, 0.0, 0.84, "MicOff", 0, 0, 0, "Microphone is turned OFF."));
        }
        var speakerResult = _speakerVerifier is not null
            ? _speakerVerifier.Verify(audioPcm.Span, sampleRate)
            : new SpeakerVerificationResult(true, 1.0, 0.84, "NotEnrolled", 0, 0, 0, "No speaker verifier attached.");

        if (!speakerResult.IsAuthorized)
        {
            return (false, speakerResult);
        }

        await InterruptImmediateAsync(ct).ConfigureAwait(false);
        TouchConversationActivity();
        return (true, speakerResult);
    }

    public void SetState(VoiceLoopState newState)
    {
        lock (_gate) _state = newState;
        OnStateChanged?.Invoke(newState);
    }

    public void SetLanguagePreference(LanguageCode code)
    {
        lock (_gate) _activeLanguage = VaaniLanguage.OrDefault(code);
    }

    public CancellationToken BeginNewTurnCancellationToken()
    {
        lock (_gate)
        {
            _activeTurnCts?.Cancel();
            _activeTurnCts?.Dispose();
            _activeTurnCts = new CancellationTokenSource();
            return _activeTurnCts.Token;
        }
    }

    public Task InterruptImmediateAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            _activeTurnCts?.Cancel();
            _state = VoiceLoopState.Interrupted;
        }
        OnBargeIn?.Invoke();
        OnStateChanged?.Invoke(VoiceLoopState.Interrupted);
        return Task.CompletedTask;
    }

    /// <summary>Degraded-mode wake check (By = "rules"): greeting + phonetic name, never on reported speech / about-sentences.</summary>
    public static bool ContainsWakeWord(string? transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript)) return false;
        var r = LanguageUnderstandingService.RulesOnly(transcript);
        return LanguagePolicy.Decide(r.Packet, r.NameHit, LanguageCode.Auto, transcript).AddressedToVaani;
    }

    /// <summary>Degraded-mode language resolution (By = "rules"): a clear switch request sets the preference; otherwise the preference
    /// (the person's setting, default Hinglish). Never the marker detector.</summary>
    public LanguageCode ResolveTurnLanguage(string text, out bool preferenceChanged)
    {
        var r = LanguageUnderstandingService.RulesOnly(text);
        var d = LanguagePolicy.Decide(r.Packet, r.NameHit, ActiveLanguage, text);
        preferenceChanged = d.SwitchApplied;
        if (d.SwitchApplied && d.NewPreference is LanguageCode np) SetLanguagePreference(np);
        return d.ReplyLanguage;
    }
}

/// <summary>
/// Splits streaming LLM tokens into speakable clauses (handling English `.?!` and Hindi Devanagari `।`).
/// Enables low-latency clause-level streaming TTS.
/// </summary>
public sealed class ClauseStreamSplitter
{
    private readonly StringBuilder _buffer = new();

    public IEnumerable<string> PushToken(string token)
    {
        if (string.IsNullOrEmpty(token)) yield break;
        _buffer.Append(token);

        while (true)
        {
            var current = _buffer.ToString();
            int splitIdx = -1;
            for (int i = 0; i < current.Length; i++)
            {
                var c = current[i];
                if (c is '.' or '?' or '!' or '।' or '\n')
                {
                    if (i >= 12 || c is '!' or '?' or '।' or '\n')
                    {
                        splitIdx = i;
                        break;
                    }
                }
            }

            if (splitIdx < 0) yield break;

            var clause = current[..(splitIdx + 1)].Trim();
            _buffer.Remove(0, splitIdx + 1);
            if (!string.IsNullOrWhiteSpace(clause))
            {
                yield return clause;
            }
        }
    }

    public string? FlushRemainder()
    {
        var rem = _buffer.ToString().Trim();
        _buffer.Clear();
        return string.IsNullOrWhiteSpace(rem) ? null : rem;
    }
}
