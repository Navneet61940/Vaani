// Adapter: W4Ac's VoiceConversationLoop -> IVoiceChannel (and ISpeechControl for the E-STOP).
using VAANI.Wiring.Actions;
using VAANI.Wiring.Voice;

namespace VAANI.Wiring.Assembly;

public sealed class VoiceLoopChannel : IVoiceChannel, ISpeechControl, IVoiceStatusSource, ILanguageSettingSink
{
    private readonly VoiceConversationLoop _loop;
    private Func<VAANI.Core.Models.LanguageCode?>? _languageSetting;   // reads the stored setting conversation.language (null = not readable)

    /// <summary>Reads the stored language setting at every StartListening (a change made in Settings applies at the next mic click even
    /// when nobody pushed it). Null = the loop keeps what it has (default Hinglish).</summary>
    public Func<VAANI.Core.Models.LanguageCode?>? LanguageSettingReader { get => _languageSetting; set => _languageSetting = value; }

    /// <summary>The person's language setting, applied now (from the next utterance).</summary>
    public void SetLanguageSetting(VAANI.Core.Models.LanguageCode language) { _lastStoredLanguage = VAANI.Core.Language.VaaniLanguage.OrDefault(language); _loop.SetLanguagePreference(language); }
    private VAANI.Core.Models.LanguageCode? _lastStoredLanguage;
    private readonly ISttAvailability? _stt;
    private readonly bool _sttChecked;
    private readonly Func<bool?>? _wakeSetting;
    private readonly TimeProvider _time;
    private long _faultHandlerErrors;
    private readonly Func<CancellationToken, Task>? _refreshSettingsAsync;   // reloads the settings copy and completes when it is fresh
    private readonly Action? _refreshSettings;   // asks the settings copy to reload in the background (never blocks)

    /// <summary>Unchecked channel: the speech-to-text engine of the host microphone is not probed (tests, host-supplied microphones).</summary>
    /// <summary>Live Mode on = no wake word needed for each sentence (see VoiceConversationLoop.LiveActive).</summary>
    public void SetLiveActive(Func<bool> active) => _loop.LiveActive = active;

    public VoiceLoopChannel(VoiceConversationLoop loop) : this(loop, null, false, null, null, null, null) { }

    /// <summary>Checked channel: StartListening first asks <paramref name="stt"/>; null means there is no speech-to-text engine at all (NoTranscriber).</summary>
    /// <param name="wakeWordSetting">Reads the setting voice.wakeWord.required (null = not set); asked at every StartListening so a change in Settings applies at the next mic click.</param>
    /// <param name="inputDeviceName">Name of the selected microphone, shown by the NoSound message.</param>
    public VoiceLoopChannel(VoiceConversationLoop loop, ISttAvailability? stt, Func<bool?>? wakeWordSetting = null, string? inputDeviceName = null, TimeProvider? time = null, Action? refreshSettings = null, Func<CancellationToken, Task>? refreshSettingsAsync = null)
        : this(loop, stt, true, wakeWordSetting, inputDeviceName, time, refreshSettings, refreshSettingsAsync) { }

    private VoiceLoopChannel(VoiceConversationLoop loop, ISttAvailability? stt, bool sttChecked, Func<bool?>? wakeWordSetting, string? inputDeviceName, TimeProvider? time, Action? refreshSettings = null, Func<CancellationToken, Task>? refreshSettingsAsync = null)
    {
        _refreshSettings = refreshSettings; _refreshSettingsAsync = refreshSettingsAsync;
        _loop = loop ?? throw new ArgumentNullException(nameof(loop));
        _stt = stt; _sttChecked = sttChecked; _wakeSetting = wakeWordSetting; _time = time ?? TimeProvider.System;
        if (!string.IsNullOrWhiteSpace(inputDeviceName)) _loop.InputDeviceName = inputDeviceName;
        _loop.Level += OnLevel;
        _loop.ListenPhase += OnPhase;
        _loop.Caption += OnCaption;
        _loop.Avatar += OnAvatar;
        _loop.PresenceChanged += OnPresence;
        _loop.Fault += OnFault;
        _loop.TurnFinished += OnTurnFinished;
    }

    // a later utterance that was heard means the microphone works again: the old start problem is no longer shown
    private void OnTurnFinished(VoiceTurnOutcome o)
    {
        if (o.Status is VoiceTurnStatus.Handled or VoiceTurnStatus.NotAddressed) lock (_sync) _micProblem = null;
    }

    private readonly object _sync = new();
    private string? _micProblem;
    private bool _starting;
    private bool _startFaulted;

    /// <summary>The last microphone start problem in plain words (EXC-05), shown in <see cref="Unavailable"/> until a start succeeds.</summary>
    public string? MicProblem { get { lock (_sync) return _micProblem; } }

    public event Action<TranscriptEvent>? Transcript;
    public event Action<AvatarEvent>? Avatar;

    // ---- IVoiceStatusSource ----
    public event Action<VoiceFault>? Fault;
    public event Action<VoiceLevel>? Level;
    public event Action<VoiceListenPhase, string?>? Phase;

    /// <summary>How many times a subscriber of Fault / Level / Phase threw (the loop is never stopped by it; each one is also traced).</summary>
    public long FaultHandlerErrors => Interlocked.Read(ref _faultHandlerErrors);

    public string? InputDeviceName => _loop.InputDeviceName;
    /// <summary>True while the loop has the microphone open (listening, hearing, transcribing); the diagnostics level probe then stays off the device.</summary>
    public bool IsMicrophoneInUse => _loop.Phase != VoiceListenPhase.Off;
    public void SetWindowActive(bool active) => _loop.SetWindowActive(active);
    /// <summary>The setting voice.wakeWord.required, applied now.</summary>
    public void SetWakeWordRequired(bool required) => _loop.SetRequireWakeWord(required);

    /// <summary>Speech-to-text preflight. An unchecked channel (host-supplied microphone) reports Installed with a note that it was not probed.</summary>
    public SttAvailability SpeechToText => !_sttChecked
        ? new(SttAvailabilityKind.Installed, "not probed: the host microphone brings its own speech engine", null)
        : _stt?.Availability ?? NoTranscriber();
    public SttAvailability RecheckSpeechToText() { try { _refreshSettings?.Invoke(); } catch (Exception) { } return RecheckCore(); }
    public async Task<SttAvailability> RecheckSpeechToTextAsync(CancellationToken ct = default)
    {
        if (_refreshSettingsAsync is { } refresh)
        {
            try { await refresh(ct).ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException) { System.Diagnostics.Trace.TraceWarning("VAANI voice: settings refresh before recheck failed: " + e.Message); }
        }
        return RecheckCore();
    }

    private SttAvailability RecheckCore() => !_sttChecked ? SpeechToText : _stt?.Recheck() ?? NoTranscriber();

    private static SttAvailability NoTranscriber() => new(SttAvailabilityKind.NoTranscriber, "this microphone has no speech-to-text engine attached", null);

    private void Notify<T>(Action<T>? handler, T value, string what)
    {
        if (handler is null) return;
        foreach (var d in handler.GetInvocationList())
        {
            try { ((Action<T>)d)(value); }
            catch (Exception e) { Interlocked.Increment(ref _faultHandlerErrors); System.Diagnostics.Trace.TraceWarning($"VAANI voice: a {what} subscriber threw {e.GetType().Name}: {e.Message}"); }
        }
    }

    private void OnLevel(VoiceLevel l) => Notify(Level, l, "level");

    private void OnPhase(VoiceListenPhase p, string? text)
    {
        var h = Phase;
        if (h is null) return;
        foreach (var d in h.GetInvocationList())
        {
            try { ((Action<VoiceListenPhase, string?>)d)(p, text); }
            catch (Exception e) { Interlocked.Increment(ref _faultHandlerErrors); System.Diagnostics.Trace.TraceWarning($"VAANI voice: a phase subscriber threw {e.GetType().Name}: {e.Message}"); }
        }
    }

    public bool CanListen => _loop.CanListen;
    public bool CanSpeak => _loop.CanSpeak;

    public IReadOnlyList<UnavailableCapability> Unavailable
    {
        get
        {
            var reasons = _loop.UnavailableReasons;
            // same order as the loop builds its list
            var ids = new List<string>();
            if (!_loop.CanListen) ids.Add("microphone"); else if (!_loop.CanListenHandsFree) ids.Add("hands_free");
            if (!_loop.CanSpeak) ids.Add("text_to_speech"); else if (!_loop.SupportsVisemes) ids.Add("mouth_shapes");
            var list = reasons.Select((r, i) => new UnavailableCapability(i < ids.Count && ids.Count == reasons.Count ? ids[i] : "voice_" + (i + 1), r)).ToList();
            if (_sttChecked && SpeechToText is { IsAvailable: false } st) list.Add(new UnavailableCapability("speech_to_text", SttRefusal(st)));
            // id "microphone_start" (not "microphone"): the shell must still let the person try again
            if (MicProblem is { } why) list.Add(new UnavailableCapability("microphone_start", why));
            return list;
        }
    }

    /// <summary>Hands-free first; push-to-talk when hands-free is not possible.</summary>
    /// <summary>Hands-free first; push-to-talk when hands-free is not possible on this microphone. A microphone that FAILED to open (busy,
    /// missing, refused) is never reported as listening (EXC-05): false is returned and the reason is listed in <see cref="Unavailable"/>.</summary>
    public bool StartListening()
    {
        try { _refreshSettings?.Invoke(); } catch (Exception) { }   // a changed model path / wake-word setting is picked up by the next call
        // speech-to-text first: listening without an engine that can understand is a lie ("Listening..." and then nothing happens)
        if (_sttChecked)
        {
            var st = SpeechToText;
            if (!st.IsAvailable)
            {
                RaiseFault(new VoiceFault(VoiceFaultKind.SttNotInstalled, SttRefusal(st), _time.GetUtcNow()));
                return false;
            }
        }
        try { if (_wakeSetting?.Invoke() is { } w) _loop.SetRequireWakeWord(w); } catch (Exception e) { System.Diagnostics.Trace.TraceWarning("VAANI voice: reading voice.wakeWord.required failed: " + e.Message); }
        // only a CHANGED stored value is applied, so a spoken "Hindi mein bolo" switch is not undone by the next mic click
        try { if (_languageSetting?.Invoke() is { } l && l != _lastStoredLanguage) { _lastStoredLanguage = l; _loop.SetLanguagePreference(l); } } catch (Exception e) { System.Diagnostics.Trace.TraceWarning("VAANI voice: reading conversation.language failed: " + e.Message); }
        lock (_sync) { _starting = true; _startFaulted = false; }
        VoiceStartResult hf;
        try { hf = _loop.StartListening(VoiceInputMode.HandsFree); }
        finally { lock (_sync) _starting = false; }
        bool faulted;
        lock (_sync) faulted = _startFaulted;
        if (hf.Started) { lock (_sync) _micProblem = null; return true; }
        if (faulted || hf.Failure != MicFrameFailure.None)
        {
            lock (_sync) _micProblem = string.IsNullOrWhiteSpace(hf.Reason) ? "The microphone could not be started." : hf.Reason;
            return false;
        }
        if (!_loop.CanListen) return false;   // no microphone at all: the fault was already raised once, do not raise it again for push-to-talk
        return _loop.StartListening(VoiceInputMode.PushToTalk).Started;
    }

    private static string SttRefusal(SttAvailability st) => "Speech-to-text is not installed: " + (string.IsNullOrWhiteSpace(st.Reason) ? st.Kind.ToString() : st.Reason);

    private void OnFault(VoiceFault f)
    {
        if (f.Kind == VoiceFaultKind.MicStartFailed)
        {
            lock (_sync)
            {
                if (_starting) _startFaulted = true;
                _micProblem = f.PlainReason;
            }
        }
        RaiseFault(f);   // EVERY kind reaches the shell
    }

    private void RaiseFault(VoiceFault f) => Notify(Fault, f, "fault");

    public void StopListening() => _loop.StopListening();
    public void StopSpeech() => _loop.StopSpeech();
    void ISpeechControl.StopLipSync() => _loop.StopSpeech();   // the loop halts the mouth together with the speech

    private void OnCaption(CaptionEvent c)
    {
        if (c.Speaker != CaptionSpeaker.User) return;
        try { Transcript?.Invoke(new TranscriptEvent(c.Text, c.IsFinal, c.Language, "voice", c.At)); } catch (Exception) { }
    }

    private void OnAvatar(AvatarEvent e) { try { Avatar?.Invoke(e); } catch (Exception) { } }
    private void OnPresence(PresenceState p) { try { Avatar?.Invoke(new AvatarEvent(p, null, 0f)); } catch (Exception) { } }

    public async ValueTask DisposeAsync()
    {
        _loop.Caption -= OnCaption;
        _loop.Avatar -= OnAvatar;
        _loop.PresenceChanged -= OnPresence;
        _loop.Fault -= OnFault;
        _loop.Level -= OnLevel;
        _loop.ListenPhase -= OnPhase;
        _loop.TurnFinished -= OnTurnFinished;
        await _loop.DisposeAsync().ConfigureAwait(false);
    }
}
