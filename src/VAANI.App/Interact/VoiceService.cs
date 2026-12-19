// Native voice service. Ports the behaviour of the legacy voice command handlers:
//   the earlier prototype's IpcDispatcher.cs
//     1084-1088  voice.interrupt   (loop interrupt + halt lip-sync, reason "barge_in")
//     1097-1110  voice.speak       (voiceName/rate/volume, speak-done result)
//     1112-1114  voice.stop
//     1116-1237  voice.listenNative / stopListen / transcribeWav (auto-stop clamp 4..15 s, default "en-IN")
//     1239-1269  voice.enroll / voice.clearEnrollment (audited at Level3Execute)
// built on VAANI.Voice.VoiceLoopController / SpeakerVerificationService. Typed API, no JSON messages.
// Honest failure: speaking/listening/identity without a registered engine throws VoiceEngineUnavailableException.
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Voice;

namespace VAANI.App.Interact;

public sealed record VoiceSpeakResult(
    bool Succeeded,
    bool Interrupted,
    int ClausesSpoken,
    int ClausesTotal,
    LanguageCode Language,
    string? Error);

public sealed class VoiceService
{
    private readonly VoiceLoopController _loop;
    private readonly VoiceIdentityStore? _identity;
    private readonly IVoiceOutput? _output;
    private readonly IMicrophoneInput? _mic;
    private readonly AuditLogService? _audit;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _gate = new();
    private CancellationTokenSource? _speakCts;

    public VoiceService(
        VoiceLoopController loop,
        VoiceIdentityStore? identity = null,
        IVoiceOutput? output = null,
        IMicrophoneInput? microphone = null,
        AuditLogService? audit = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _loop = loop ?? throw new ArgumentNullException(nameof(loop));
        _identity = identity;
        _output = output;
        _mic = microphone;
        _audit = audit;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>Raised on barge-in so the avatar can stop lip-sync at once (legacy "avatar.haltLipSync").</summary>
    public event Action<string>? LipSyncHaltRequested;

    public VoiceLoopController Loop => _loop;
    public bool HasOutputEngine => _output is not null;
    public bool HasMicrophoneEngine => _mic is not null;

    // ---- pure language helpers -------------------------------------------------

    /// <summary>English / Hindi (Devanagari) / Hinglish detection (script + Roman-Hindi markers). Information only: it never picks the spoken
    /// or reply language (that is the person's setting, default Hinglish).</summary>
    public static LanguageCode DetectLanguage(string? text) => VaaniLanguageDetector.Detect(text);

    /// <summary>Speech-engine language tag for a language; Hinglish is spoken with the Hindi (India) voice.</summary>
    public static string LanguageTag(LanguageCode code) => code switch
    {
        LanguageCode.Hindi or LanguageCode.Hinglish => "hi-IN",
        _ => "en-IN"
    };

    /// <summary>Splits text into speakable clauses (English . ? !, Devanagari danda, newlines) for low-latency TTS.</summary>
    public static IReadOnlyList<string> SplitClauses(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var splitter = new ClauseStreamSplitter();
        result.AddRange(splitter.PushToken(text));
        var rest = splitter.FlushRemainder();
        if (rest is not null) result.Add(rest);
        return result;
    }

    // ---- speak / stop / interrupt ---------------------------------------------

    public async Task<VoiceSpeakResult> SpeakAsync(string text, VoiceSpeakOptions? options = null, CancellationToken ct = default)
    {
        var output = _output ?? throw new VoiceEngineUnavailableException(VoiceEngineKind.Output, "speak");
        options ??= new VoiceSpeakOptions();
        // owner decision 2026-12-13: never guessed from the text - a language that is not given is the default, Hinglish
        var language = VaaniLanguage.OrDefault(options.Language);
        var clauses = SplitClauses(text);
        if (clauses.Count == 0)
            return new VoiceSpeakResult(false, false, 0, 0, language, "Nothing to speak (empty text).");

        var turnToken = _loop.BeginNewTurnCancellationToken();
        CancellationTokenSource mine;
        lock (_gate)
        {
            _speakCts?.Cancel();
            _speakCts = mine = CancellationTokenSource.CreateLinkedTokenSource(ct, turnToken);
        }

        _loop.SetState(VoiceLoopState.Speaking);
        _loop.TouchConversationActivity();
        var spoken = 0;
        string? error = null;
        try
        {
            foreach (var clause in clauses)
            {
                if (mine.IsCancellationRequested) break;
                var ok = await output.SpeakAsync(clause, options with { Language = language }, mine.Token).ConfigureAwait(false);
                if (mine.IsCancellationRequested) break;
                if (!ok) { error = "The speech engine reported a failure."; break; }
                spoken++;
            }
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested) { }
        finally
        {
            lock (_gate) { if (ReferenceEquals(_speakCts, mine)) _speakCts = null; }
        }

        var cancelled = mine.IsCancellationRequested;
        mine.Dispose();
        if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
        var interrupted = cancelled || _loop.State == VoiceLoopState.Interrupted;
        if (!interrupted) _loop.SetState(VoiceLoopState.Listening);
        return new VoiceSpeakResult(error is null && !interrupted && spoken == clauses.Count, interrupted, spoken, clauses.Count, language, error);
    }

    /// <summary>Stops playback (legacy voice.stop). Without an output engine there is nothing playing, so this is a no-op.</summary>
    public void Stop()
    {
        lock (_gate) _speakCts?.Cancel();
        _output?.Stop();
    }

    /// <summary>Immediate interruption (legacy voice.interrupt): loop -> Interrupted, playback stopped, lip-sync halted.</summary>
    public async Task InterruptAsync(CancellationToken ct = default)
    {
        await _loop.InterruptImmediateAsync(ct).ConfigureAwait(false);
        Stop();
        LipSyncHaltRequested?.Invoke("barge_in");
    }

    /// <summary>Barge-in from live audio: only the authorized speaker may interrupt.</summary>
    public async Task<(bool Interrupted, SpeakerVerificationResult Verification)> TryBargeInAsync(
        ReadOnlyMemory<float> audioPcm, int sampleRate = 16000, CancellationToken ct = default)
    {
        var (interrupted, verification) = await _loop.TryAuthorizedBargeInAsync(audioPcm, sampleRate, ct).ConfigureAwait(false);
        if (interrupted)
        {
            Stop();
            LipSyncHaltRequested?.Invoke("barge_in");
        }
        return (interrupted, verification);
    }

    /// <summary>Wake-word + speaker dual gate for incoming audio and its transcript.</summary>
    public VoiceActivationDecision EvaluateVoiceInput(string transcript, ReadOnlySpan<float> audioPcm, int sampleRate = 16000, DateTimeOffset? nowUtc = null)
        => _loop.EvaluateVoiceInput(transcript, audioPcm, sampleRate, nowUtc);

    // ---- listening -------------------------------------------------------------

    public (bool Started, string Detail) StartListening()
    {
        var mic = _mic ?? throw new VoiceEngineUnavailableException(VoiceEngineKind.Microphone, "listen");
        return mic.StartRecording();
    }

    public async Task<VoiceTranscription> StopListeningAsync(string languageTag = "en-IN", string engine = "auto", CancellationToken ct = default)
    {
        var mic = _mic ?? throw new VoiceEngineUnavailableException(VoiceEngineKind.Microphone, "stopListen");
        if (!mic.IsRecording)
            return new VoiceTranscription(false, string.Empty, 0.0, "none", "The microphone was not recording.");
        return await mic.StopAndTranscribeAsync(languageTag, engine, ct).ConfigureAwait(false);
    }

    /// <summary>Records for the clamped window (4..15 s, legacy) then transcribes. A mic that cannot start yields a failed transcription with the device's reason.</summary>
    public async Task<VoiceTranscription> ListenAsync(int maxSeconds = 10, string languageTag = "en-IN", string engine = "auto", CancellationToken ct = default)
    {
        var mic = _mic ?? throw new VoiceEngineUnavailableException(VoiceEngineKind.Microphone, "listen");
        var (started, detail) = mic.StartRecording();
        if (!started)
            return new VoiceTranscription(false, string.Empty, 0.0, "Windows Native Direct Mic", detail);
        try
        {
            await _delay(TimeSpan.FromSeconds(Math.Clamp(maxSeconds, 4, 15)), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (mic.IsRecording) await mic.StopAndTranscribeAsync(languageTag, engine, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        return mic.IsRecording
            ? await mic.StopAndTranscribeAsync(languageTag, engine, ct).ConfigureAwait(false)
            : new VoiceTranscription(false, string.Empty, 0.0, "none", "The recording was already stopped.");
    }

    public async Task<VoiceTranscription> TranscribeWavAsync(byte[] wavBytes, string languageTag = "en-IN", string engine = "auto", CancellationToken ct = default)
    {
        var mic = _mic ?? throw new VoiceEngineUnavailableException(VoiceEngineKind.Microphone, "transcribeWav");
        if (wavBytes is null || wavBytes.Length == 0)
            return new VoiceTranscription(false, string.Empty, 0.0, "none", "Empty audio recording received.");
        try
        {
            return await mic.TranscribeWavAsync(wavBytes, languageTag, engine, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new VoiceTranscription(false, string.Empty, 0.0, engine, ex.Message);
        }
    }

    // ---- speaker identity ------------------------------------------------------

    private VoiceIdentityStore Identity =>
        _identity ?? throw new VoiceEngineUnavailableException(VoiceEngineKind.SpeakerIdentity, "identity");

    public VoiceIdentityStatus GetIdentityStatus() => Identity.GetStatus();

    public async Task<VoiceprintProfile> EnrollAsync(string displayName, IReadOnlyList<float[]> samples, int sampleRate = 16000, CancellationToken ct = default)
    {
        var identity = Identity;
        VoiceprintProfile profile;
        try
        {
            profile = await identity.EnrollAndPersistAsync(string.IsNullOrWhiteSpace(displayName) ? "Authorized User" : displayName, samples, sampleRate, ct).ConfigureAwait(false);
        }
        catch (VoiceEnrollmentException ex)
        {
            if (_audit is not null)
                await _audit.RecordAsync("user", "voice.enroll", PermissionTier.Level3Execute, "Failed", ex.Message, ct).ConfigureAwait(false);
            throw;
        }
        if (_audit is not null)
            await _audit.RecordAsync("user", "voice.enroll", PermissionTier.Level3Execute, "Allowed",
                $"Enrolled local DPAPI voiceprint for '{profile.DisplayName}' (F0={profile.BaselinePitchHz}Hz).", ct).ConfigureAwait(false);
        return profile;
    }

    public async Task ClearEnrollmentAsync(CancellationToken ct = default)
    {
        await Identity.ClearVoiceprintAsync(ct).ConfigureAwait(false);
        if (_audit is not null)
            await _audit.RecordAsync("user", "voice.clearEnrollment", PermissionTier.Level3Execute, "Allowed",
                "Cleared local DPAPI voiceprint enrollment.", ct).ConfigureAwait(false);
    }

    public async Task SetPinAsync(string pin, CancellationToken ct = default)
    {
        await Identity.SetSecondaryPinAsync(pin, ct).ConfigureAwait(false);
        if (_audit is not null)
            await _audit.RecordAsync("user", "security.setPin", PermissionTier.Level4Sensitive, "Allowed",
                "Configured Level 4 secondary PIN (PBKDF2-SHA256 + DPAPI).", ct).ConfigureAwait(false);
    }

    public async Task ClearPinAsync(CancellationToken ct = default)
    {
        await Identity.ClearSecondaryPinAsync(ct).ConfigureAwait(false);
        if (_audit is not null)
            await _audit.RecordAsync("user", "security.clearPin", PermissionTier.Level4Sensitive, "Allowed",
                "Cleared Level 4 secondary security PIN.", ct).ConfigureAwait(false);
    }
}
