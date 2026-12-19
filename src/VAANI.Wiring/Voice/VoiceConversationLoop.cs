// The live voice loop (W4Ac part c): mic -> VAD -> STT -> engine turn callback -> TTS sentence by sentence, with barge-in, wake word,
// push-to-talk, typed-only mode, live captions and avatar presence (Idle -> Listening -> Thinking -> Speaking -> Idle).
// Understanding is never done here by intent words: the wake decision and the reply language come from LanguageUnderstandingService
// (one model call, strict packet; degraded rules labelled By = "rules") + the pure LanguagePolicy, exactly as VAANI.Voice does.
// Honest limits:
//  - hands-free needs an IMicFrameSource (the current IMicrophoneInput exposes no live blocks); without it only push-to-talk works;
//  - with a source that ProvidesAudio (NativeMicFramePort over NAudioMicFrameSource) the loop keeps PreRollMs of audio from before speech was
//    confirmed and transcribes pre-roll + speech with TranscribeWavAsync, so the start of the first word is not lost. A source that only pushes
//    blocks (legacy) still starts IMicrophoneInput.StartRecording when speech is confirmed and then the first StartSpeechMs are not in the recording;
//  - there is NO acoustic echo cancellation. While Vaani speaks, mic blocks count as speech only above a learned echo level x EchoMargin
//    (VoiceLoopOptions.Echo*): a level gate, not AEC. Her own voice can still trigger barge-in if the echo is louder than learned or the
//    calibration window is off (default), and a user quieter than the echo cannot interrupt;
//  - visemes / envelope are forwarded only when the speech engine implements IVoiceOutputWithVisemes; otherwise the avatar gets presence only;
//  - partial user captions exist only when the STT engine implements IPartialTranscriptSource or a live engine streams (Streaming, stt.engine =
//    voicemic); otherwise only the final transcript is captioned.
using VAANI.App.Interact;
using VAANI.Brain.Reflex;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Diagnostics;

namespace VAANI.Wiring.Voice;

/// <summary>A voice side that takes the person's language setting (Hinglish / Hindi / English) when it changes in Settings.</summary>
public interface ILanguageSettingSink
{
    void SetLanguageSetting(LanguageCode language);
}

public sealed partial class VoiceConversationLoop : IAsyncDisposable
{
    private readonly IMicrophoneInput? _mic;
    private readonly IMicFrameSource? _frames;
    private readonly IVoiceActivity _vad;
    private readonly ILanguageUnderstanding? _language;
    private readonly IVoiceOutput? _voice;
    private readonly IAvatarPort? _avatar;
    private readonly TurnHandler _handler;
    private readonly VoiceLoopOptions _o;
    private readonly TimeProvider _time;

    private readonly object _gate = new();
    private enum VadState { Idle, Recording, Transcribing }
    private VadState _vstate = VadState.Idle;
    private double _candidateMs, _recMs, _silenceMs;
    private long _candidateStamp;
    private readonly Queue<short[]> _preRoll = new();
    private int _preRollSamples;
    private readonly List<short> _utt = new();
    private bool _selfCapture;      // this utterance is collected from live blocks (source ProvidesAudio)
    private bool _framesOpen;       // we opened the live source and must close it
    private double _echoEst;        // loudest echo level seen (RMS 0..1)
    private long _speakStartStamp, _lastEchoStamp;
    private double _uttPeak;        // loudest block of the running utterance (diagnostics only)
    private long _pttStartStamp;    // push-to-talk press (diagnostics: length of the recording)
    private IStreamingUtterance? _stream;   // the running utterance is also streamed to a live engine (voicemic), else null

    private VoiceInputMode _mode = VoiceInputMode.Off;
    private PresenceState _presence = PresenceState.Idle;
    private LanguageCode _preference = VaaniLanguage.Default;   // the person's language setting; never Auto (owner decision 2026-12-13)
    private volatile bool _speaking;
    private long _lastSpokeStamp;
    private bool _everSpoke;
    private CancellationTokenSource? _speechCts;
    private CancellationTokenSource _turnCts = new(); // replaced after every StopAll so later turns are not born cancelled
    private readonly SemaphoreSlim _turnLock = new(1, 1);
    private readonly List<Task> _work = new();
    private bool _disposed;

    // ---- honest status (VX-a): phase, level, silence, wake-word policy, listen scope ----
    private volatile bool _wakeSetting;              // setting voice.wakeWord.required (init: options.RequireWakeWord)
    private volatile bool _windowActive = true;      // the shell window is in the foreground
    private VoiceListenPhase _phase = VoiceListenPhase.Off;
    private CancellationTokenSource _listenCts = new();  // cancelled by StopListening: ends a running speech-to-text call promptly
    private long _lastLevelStamp, _silentSinceStamp;
    private double _levelPeak;
    private bool _levelSpeech, _noSoundRaised;
    private ITimer? _silenceTimer;
    /// <summary>Longest continuous silence while listening before NoSound is reported.</summary>
    public static readonly TimeSpan NoSoundAfter = TimeSpan.FromSeconds(15);
    private const int MaxLevelsPerSecond = 15;

    public VoiceConversationLoop(IMicrophoneInput? mic, IMicFrameSource? frames, IVoiceActivity? vad, ILanguageUnderstanding? language,
        IVoiceOutput? voice, IAvatarPort? avatar, TurnHandler handler, VoiceLoopOptions? options = null, TimeProvider? time = null)
    {
        _mic = mic; _frames = frames; _vad = vad ?? new EnergyVoiceActivity(); _language = language; _voice = voice; _avatar = avatar;
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _o = options ?? new VoiceLoopOptions();
        _wakeSetting = _o.RequireWakeWord;
        _time = time ?? TimeProvider.System;
        if (_frames is not null) _frames.Frame += OnFrame;
        if (_mic is IPartialTranscriptSource p) p.PartialTranscript += OnPartial;
        if (_voice is IVoiceOutputWithVisemes v) { v.Viseme += OnViseme; v.Envelope += OnEnvelope; v.UtteranceStarting += OnUtteranceStarting; }
    }

    // ---- state the runtime reads ----

    public event Action<CaptionEvent>? Caption;
    public event Action<PresenceState>? PresenceChanged;
    public event Action<AvatarEvent>? Avatar;
    public event Action<VoiceFault>? Fault;
    public event Action<BargeInEvent>? BargeIn;
    public event Action<VoiceTurnOutcome>? TurnFinished;
    public event Action<LanguageCode>? LanguageChanged;
    /// <summary>Input level while listening, at most 15 per second (measured with the injected clock). Rms is the loudest block since the last event.</summary>
    public event Action<VoiceLevel>? Level;
    /// <summary>Listening phase (Heard carries the text, NoSound the device name).</summary>
    public event Action<VoiceListenPhase, string?>? ListenPhase;

    public VoiceListenPhase Phase { get { lock (_gate) return _phase; } }
    /// <summary>Name of the microphone in use (for the NoSound message); set by whoever knows the device.</summary>
    public string? InputDeviceName { get; set; }
    /// <summary>Diagnostics: the speech model file name and thread count of the engine behind the microphone (null = unknown). Read at each stt.call log line.</summary>
    public Func<(string? Model, int? Threads)>? SttInfo { get; set; }
    /// <summary>
    /// Optional live speech-to-text engine (stt.engine = voicemic). While <c>IsStreamingActive</c> and the frame source carries the audio, each
    /// hands-free utterance is streamed to it as it is spoken (pre-roll first): its partial text becomes the live caption and its final text
    /// replaces the whole-utterance transcription. While Vaani speaks the stream is paused (her own voice is never transcribed). Null / inactive
    /// = exactly the previous behaviour (Whisper on the whole utterance, no partial captions).
    /// </summary>
    public IStreamingSpeechToText? Streaming { get; set; }
    /// <summary>Diagnostics: keeps the last voice takes while support mode is ON (Save does nothing while it is OFF).</summary>
    public IVoiceTakeStore VoiceTakes { get; set; } = VoiceTakeStore.Default;
    /// <summary>True when the wake word is needed right now: the setting says so, or the window is not the active one.</summary>
    public bool EffectiveRequireWakeWord => _wakeSetting || !_windowActive;
    /// <summary>The setting voice.wakeWord.required (thread-safe, takes effect for the next utterance).</summary>
    public void SetRequireWakeWord(bool required) => _wakeSetting = required;
    /// <summary>The shell window is active (foreground) or not (minimised / tray). Not active = the wake word is always required.</summary>
    public void SetWindowActive(bool active) => _windowActive = active;

    public PresenceState Presence => _presence;
    public VoiceInputMode Mode => _mode;
    public bool IsSpeaking => _speaking;
    public bool CanListen => _mic is not null;
    public bool CanSpeak => _voice is not null;
    public bool CanListenHandsFree => _mic is not null && _frames is not null;
    /// <summary>True when the engines for BOTH listening and speaking are missing: only typing works.</summary>
    public bool IsTypedOnly => !CanListen && !CanSpeak;
    public bool SupportsPartialCaptions => _mic is IPartialTranscriptSource || Streaming is { IsStreamingActive: true };
    public bool SupportsVisemes => _voice is IVoiceOutputWithVisemes;
    /// <summary>The person's language (Settings; default Hinglish). Speech-to-text and the reply use it; it is never detected from what is said.</summary>
    public LanguageCode LanguagePreference => _preference;
    /// <summary>The last measured barge-in latency (fake or real clock, from the first speech block to the speech stop).</summary>
    public TimeSpan? LastBargeInLatency { get; private set; }

    /// <summary>Plain-language reasons that voice is limited (for the runtime's Unavailable list). Empty when everything is present.</summary>
    public IReadOnlyList<string> UnavailableReasons
    {
        get
        {
            var l = new List<string>();
            if (_mic is null) l.Add(_o.MicUnavailableReason ?? "No microphone / speech-to-text engine is available, so I cannot listen. You can type to me.");
            else if (_frames is null) l.Add("Hands-free listening is not available (the microphone gives no live audio blocks). Push-to-talk works.");
            if (_voice is null) l.Add(_o.SpeechOutputUnavailableReason ?? "No speech engine is available, so I cannot speak. My answers appear as text.");
            else if (!SupportsVisemes) l.Add("The speech engine does not report mouth shapes, so the avatar shows presence only while I speak.");
            if (_mic is not null && _language is null) l.Add("Wake-word understanding is not available, so hands-free listening needs push-to-talk.");
            return l;
        }
    }

    /// <summary>Sets the person's language (Hinglish / Hindi / English). Auto or an unknown value means the default, Hinglish.</summary>
    public void SetLanguagePreference(LanguageCode language)
    {
        language = VaaniLanguage.OrDefault(language);
        if (language == _preference) return;
        _preference = language;
        Raise(() => LanguageChanged?.Invoke(language));
    }

    // ---- listening ----

    public VoiceStartResult StartListening(VoiceInputMode mode = VoiceInputMode.HandsFree)
    {
        if (_disposed) return new(false, "The voice loop was closed.");
        if (mode == VoiceInputMode.Off) { StopListening(); return new(true, null); }
        if (_mic is null)
        {
            var why = _o.MicUnavailableReason ?? "No microphone / speech-to-text engine is available, so I cannot listen. You can type to me.";
            Emit(VoiceFaultKind.MicUnavailable, why);
            return new(false, why);
        }
        if (mode == VoiceInputMode.HandsFree)
        {
            if (_frames is null)
            {
                const string why = "Hands-free listening needs live microphone blocks and this microphone does not give them. Use push-to-talk.";
                Emit(VoiceFaultKind.HandsFreeUnavailable, why);
                return new(false, why);
            }
            if (EffectiveRequireWake && _language is null)
            {
                const string why = "Hands-free listening needs wake-word understanding, which is not available. Use push-to-talk.";
                Emit(VoiceFaultKind.WakeUnavailable, why);
                return new(false, why);
            }
        }
        if (mode == VoiceInputMode.HandsFree && !_framesOpen)
        {
            MicFrameStart st;
            try { st = _frames!.Start(); } catch (Exception e) { st = new MicFrameStart(false, Short(e), MicFrameFailure.Other); }
            if (!st.Started)
            {
                var why = $"I could not start the microphone: {(string.IsNullOrWhiteSpace(st.Reason) ? "the device did not open" : st.Reason)}";
                Emit(VoiceFaultKind.MicStartFailed, why);
                return new(false, why, st.Failure);
            }
            _framesOpen = true;
        }
        lock (_gate)
        {
            _mode = mode; _vstate = VadState.Idle; _candidateMs = _recMs = _silenceMs = 0; ResetCapture();
            var old = _listenCts; _listenCts = new CancellationTokenSource(); try { old.Cancel(); } catch (Exception) { }
            _silentSinceStamp = _time.GetTimestamp(); _noSoundRaised = false; _lastLevelStamp = 0; _levelPeak = 0; _levelSpeech = false;
        }
        DropStream();
        if (mode == VoiceInputMode.HandsFree)
        {
            ArmSilenceTimer();
            try { if (Streaming is { IsStreamingActive: true } live) live.Prewarm(); } catch (Exception) { /* the first utterance reports the reason */ }
        }
        SetListenPhase(VoiceListenPhase.Listening, null);
        return new(true, null);
    }

    private void ResetCapture() { _preRoll.Clear(); _preRollSamples = 0; _utt.Clear(); _selfCapture = false; }

    // an utterance that is no longer wanted: its live stream is dropped without a turn
    private void DropStream()
    {
        IStreamingUtterance? s;
        lock (_gate) { s = _stream; _stream = null; }
        if (s is null) return;
        try { s.Partial -= OnPartial; s.Dispose(); } catch (Exception) { }
        ClearPartialCaption();
    }

    private void ClearPartialCaption() => Raise(() => Caption?.Invoke(new CaptionEvent(CaptionSpeaker.User, "", false, _preference, _time.GetUtcNow())));

    public void StopListening()
    {
        bool wasRecording;
        bool self;
        CancellationTokenSource listen;
        lock (_gate) { wasRecording = _vstate == VadState.Recording; self = _selfCapture; _mode = VoiceInputMode.Off; _vstate = VadState.Idle; _candidateMs = _recMs = _silenceMs = 0; ResetCapture(); listen = _listenCts; }
        try { listen.Cancel(); } catch (Exception) { }   // a speech-to-text call that is still running ends now, without a turn
        DisarmSilenceTimer();
        DropStream();
        SetListenPhase(VoiceListenPhase.Off, null);
        if (_framesOpen) { _framesOpen = false; try { _frames?.Stop(); } catch (Exception) { } }
        if (wasRecording && !self) AbandonRecording();
        if (!_speaking && _presence is PresenceState.Listening) SetPresence(PresenceState.Idle);
    }

    /// <summary>Stops speech only (Vaani goes quiet at once; listening continues).</summary>
    public void StopSpeech()
    {
        var wasSpeaking = _speaking;
        if (wasSpeaking) KeepRest(RestFrom(_curList, _curIdx)); else StopExternalSpeech();
        CancellationTokenSource? cts;
        lock (_gate) { cts = _speechCts; _speaking = false; if (wasSpeaking) { _lastSpokeStamp = _time.GetTimestamp(); _everSpoke = true; } } // an interrupted reply still opens the follow-up window
        try { cts?.Cancel(); } catch (Exception) { }
        try { _voice?.Stop(); } catch (Exception) { }
        try { _avatar?.HaltLipSync(); } catch (Exception) { }
        if (wasSpeaking && _presence == PresenceState.Speaking) SetPresence(PresenceState.Idle);
    }

    /// <summary>Emergency stop: speech, listening, the lip sync and the in-flight turn.</summary>
    public void StopAll()
    {
        var old = Interlocked.Exchange(ref _turnCts, new CancellationTokenSource());
        try { old.Cancel(); } catch (Exception) { }
        StopSpeech();
        StopListening();
        SetPresence(PresenceState.Idle);
    }

    // ---- push-to-talk ----

    /// <summary>Starts recording. Stops Vaani's speech first when she is speaking (barge-in).</summary>
    public bool PushToTalkDown()
    {
        if (_mic is null) { Emit(VoiceFaultKind.MicUnavailable, _o.MicUnavailableReason ?? "No microphone / speech-to-text engine is available, so I cannot listen. You can type to me."); return false; }
        if (_disposed) return false;
        var t0 = _time.GetTimestamp();
        if (_speaking) { StopSpeech(); NoteBargeIn(t0); }
        (bool Started, string Detail) r;
        try { r = _mic.StartRecording(); } catch (Exception e) { r = (false, Short(e)); }
        if (!r.Started) { Emit(VoiceFaultKind.MicStartFailed, $"I could not start the microphone: {r.Detail}"); return false; }
        lock (_gate)
        {
            _pttStartStamp = _time.GetTimestamp();
            _mode = VoiceInputMode.PushToTalk; _vstate = VadState.Recording;
            var old = _listenCts; _listenCts = new CancellationTokenSource(); try { old.Cancel(); } catch (Exception) { }
        }
        SetPresence(PresenceState.Listening);
        SetListenPhase(VoiceListenPhase.Listening, null);
        return true;
    }

    /// <summary>Ends recording, transcribes, runs the turn and speaks the reply. Push-to-talk never needs the wake word.</summary>
    public async Task<VoiceTurnOutcome> PushToTalkUpAsync(CancellationToken ct = default)
    {
        lock (_gate) { if (_vstate != VadState.Recording) return new(VoiceTurnStatus.Empty, "", _preference, null, null); _vstate = VadState.Transcribing; }
        SetPresence(PresenceState.Thinking);
        try { return await ProcessRecordingAsync(requireWake: false, ct).ConfigureAwait(false); }
        finally { lock (_gate) { if (_vstate == VadState.Transcribing) _vstate = VadState.Idle; } SettlePhase(); }
    }

    // ---- hands-free: live blocks ----

    /// <summary>One live block of 16-bit mono PCM (called by the frame source; may be called by tests).</summary>
    public void OnFrame(short[] pcm)
    {
        if (_disposed || pcm is null || pcm.Length == 0) return;
        var level = EnergyVoiceActivity.Rms(pcm);
        bool speech;
        try { speech = _vad.IsSpeech(pcm); } catch (Exception) { speech = false; }
        var ms = pcm.Length * 1000.0 / Math.Max(1, _o.SampleRate);
        bool begin = false, finish = false, rawSpeech = false;
        VoiceLevel? lv = null;
        long onset = 0;
        short[]? utterance = null, preSnapshot = null;
        IStreamingUtterance? feedStream = null, finStream = null;
        double finMs = 0, finPeak = 0;
        lock (_gate)
        {
            if (_mode != VoiceInputMode.HandsFree) return;
            rawSpeech = speech;
            speech = ApplyEchoGate(speech, level);
            if (_vstate == VadState.Idle)
            {
                _preRoll.Enqueue(pcm); _preRollSamples += pcm.Length;
                var cap = _o.SampleRate * Math.Max(0, _o.PreRollMs) / 1000 + pcm.Length;
                while (_preRollSamples > cap && _preRoll.Count > 1) _preRollSamples -= _preRoll.Dequeue().Length;
            }
            lv = NoteLevel(level, rawSpeech);
            NoteSound(rawSpeech || _vstate != VadState.Idle);
            switch (_vstate)
            {
                case VadState.Idle:
                    if (!speech) { _candidateMs = 0; break; }
                    if (_candidateMs <= 0) _candidateStamp = _time.GetTimestamp();
                    _candidateMs += ms;
                    if (_candidateMs >= _o.StartSpeechMs)
                    {
                        _vstate = VadState.Recording; _recMs = _candidateMs; _silenceMs = 0; _candidateMs = 0;
                        begin = true; onset = _candidateStamp; _uttPeak = level;
                        _selfCapture = _frames is { ProvidesAudio: true };
                        _utt.Clear();
                        if (_selfCapture) foreach (var blk in _preRoll) _utt.AddRange(blk); // includes the speech blocks seen so far
                        if (_selfCapture) preSnapshot = _utt.ToArray();                   // what a live engine gets first
                        _preRoll.Clear(); _preRollSamples = 0;
                    }
                    break;
                case VadState.Recording:
                    if (_selfCapture) _utt.AddRange(pcm);
                    feedStream = _stream;
                    if (level > _uttPeak) _uttPeak = level;
                    _recMs += ms;
                    if (speech) _silenceMs = 0; else _silenceMs += ms;
                    if (_silenceMs >= _o.EndSilenceMs || _recMs >= _o.MaxUtteranceMs)
                    {
                        _vstate = VadState.Transcribing; finish = true; finMs = _recMs; finPeak = _uttPeak;
                        if (_selfCapture) { utterance = _utt.ToArray(); _utt.Clear(); }
                        finStream = _stream; _stream = null;
                    }
                    break;
            }
        }
        if (feedStream is not null) { try { feedStream.Feed(pcm); } catch (Exception) { /* only queues; never breaks the audio thread */ } }
        if (lv is not null) { var l = lv; Raise(() => Level?.Invoke(l)); }
        if (rawSpeech) ClearNoSound();
        CheckNoSound();
        if (begin) { VaaniLog.Info("voice.vad", new { state = "start" }); BeginUtterance(onset, preSnapshot); }
        if (finish) { VaaniLog.Info("voice.vad", new { state = "stop", speech_ms = (long)finMs, rms_peak = Math.Round(finPeak, 4) }); Track(FinishHandsFreeAsync(utterance, finStream, finPeak)); }
    }

    // ---- level (throttled), silence, phase ---- (NoteLevel / NoteSound run under _gate)
    private VoiceLevel? NoteLevel(double level, bool speech)
    {
        _levelPeak = Math.Max(_levelPeak, level); _levelSpeech |= speech;
        var now = _time.GetTimestamp();
        if (_lastLevelStamp != 0 && _time.GetElapsedTime(_lastLevelStamp, now) < TimeSpan.FromSeconds(1.0 / MaxLevelsPerSecond)) return null;
        var v = new VoiceLevel(_levelPeak, _levelSpeech, _time.GetUtcNow());
        _lastLevelStamp = now; _levelPeak = 0; _levelSpeech = false;
        return v;
    }

    private void NoteSound(bool sound)
    {
        if (sound || _speaking) _silentSinceStamp = _time.GetTimestamp();
    }

    private void ClearNoSound()
    {
        bool was;
        lock (_gate) { was = _noSoundRaised; _noSoundRaised = false; }
        if (was) SetListenPhase(VoiceListenPhase.Listening, null);
    }

    /// <summary>Raises NoSound (phase + fault, once per silent stretch) when only silence reached the microphone for NoSoundAfter. Called by frames and by a timer (a dead stream sends no frames).</summary>
    private void CheckNoSound()
    {
        string device;
        lock (_gate)
        {
            if (_mode != VoiceInputMode.HandsFree || _noSoundRaised || _vstate != VadState.Idle || _speaking) return;
            if (_time.GetElapsedTime(_silentSinceStamp) < NoSoundAfter) return;
            _noSoundRaised = true;
            device = string.IsNullOrWhiteSpace(InputDeviceName) ? "the default microphone" : InputDeviceName!;
        }
        SetListenPhase(VoiceListenPhase.NoSound, device);
        Emit(VoiceFaultKind.NoSound, $"No sound reached the microphone for {(int)NoSoundAfter.TotalSeconds} seconds (device: {device}).");
    }

    private void ArmSilenceTimer()
    {
        DisarmSilenceTimer();
        ITimer? t = null;
        t = _time.CreateTimer(_ => { try { CheckNoSound(); } catch (Exception) { } try { t?.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { } },
            null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        lock (_gate) _silenceTimer = t;
    }

    private void DisarmSilenceTimer()
    {
        ITimer? t;
        lock (_gate) { t = _silenceTimer; _silenceTimer = null; }
        try { t?.Dispose(); } catch (Exception) { }
    }

    private void SetListenPhase(VoiceListenPhase p, string? text)
    {
        lock (_gate)
        {
            if (_phase == p && p != VoiceListenPhase.Heard) return;
            _phase = p;
        }
        Raise(() => ListenPhase?.Invoke(p, text));
    }

    // after an utterance: hands-free keeps listening, everything else is off (never overwrites an utterance that is already running)
    private void SettlePhase()
    {
        VoiceInputMode m; VadState v;
        lock (_gate) { m = _mode; v = _vstate; }
        if (m == VoiceInputMode.HandsFree) { if (v == VadState.Idle) SetListenPhase(_noSoundRaised ? VoiceListenPhase.NoSound : VoiceListenPhase.Listening, _noSoundRaised ? (InputDeviceName ?? "the default microphone") : null); }
        else SetListenPhase(VoiceListenPhase.Off, null);
    }

    private long _gateLogAt;
    /// <summary>Owner 2026-12-19: a voice that the echo gate swallowed while she was speaking is logged (once a second): the level heard and the level it needed, so "she did not stop when I talked" can be read from the log.</summary>
    private void NoteGateBlock(string why, double level, double needed)
    {
        var now = Environment.TickCount64;
        if (now - _gateLogAt < 1000) return;
        _gateLogAt = now;
        VaaniLog.Info("voice.gate_block", new { why, level = Math.Round(level, 3), needed = Math.Round(needed, 3) });
    }

    // Level-based echo gate (see VoiceLoopOptions.EchoSuppression). Called under _gate. Not AEC.
    private bool ApplyEchoGate(bool speech, double level)
    {
        if (!_o.EchoSuppression) return speech;
        var now = _time.GetTimestamp();
        var ext = ExternalSpeechActive;
        var active = _speaking || ext || (_everSpoke && _time.GetElapsedTime(_lastEchoStamp, now) <= TimeSpan.FromMilliseconds(_o.EchoTailMs));
        if (!active) return speech;
        if ((_speaking || ext) && _o.EchoCalibrationMs > 0 && _time.GetElapsedTime(_speakStartStamp, now) < TimeSpan.FromMilliseconds(_o.EchoCalibrationMs))
        {
            _echoEst = Math.Max(_echoEst, level); // learning window: whatever the mic hears now is taken as echo
            if (speech) NoteGateBlock("calibrating", level, _echoEst);
            return false;
        }
        var gate = Math.Max(_echoEst * Math.Max(1.0, _o.EchoMargin), _o.EchoFloor);   // never below a floor: a quiet echo before the level is learned must not look like the person
        if (speech && level > gate) return true;
        if (speech) NoteGateBlock("below_gate", level, gate);
        _echoEst = Math.Max(level, _echoEst * 0.99);
        return false;
    }

    private long _overlapTick;   // when a mic utterance last STARTED while she was speaking (or right after): that audio may be her own voice
    private void BeginUtterance(long onset, short[]? preSnapshot = null)
    {
        if (_speaking || ExternalSpeechActive || (_everSpoke && _lastEchoStamp != 0 && _time.GetElapsedTime(_lastEchoStamp, _time.GetTimestamp()) <= TimeSpan.FromMilliseconds(1500))) Volatile.Write(ref _overlapTick, Environment.TickCount64);
        if (_speaking) { StopSpeech(); NoteBargeIn(onset); }
        else if (ExternalSpeechActive) { StopExternalSpeech(); NoteBargeIn(onset); }   // Live Mode is speaking: the person talks over her, she goes quiet (owner 2026-12-19: interrupting must always work)
        SetListenPhase(VoiceListenPhase.HearingSpeech, null);
        if (_selfCapture && Streaming is { IsStreamingActive: true } live) BeginStream(live, preSnapshot);
        if (_selfCapture) { SetPresence(PresenceState.Listening); return; } // audio comes from the live blocks, no second capture
        (bool Started, string Detail) r;
        try { r = _mic!.StartRecording(); } catch (Exception e) { r = (false, Short(e)); }
        if (!r.Started)
        {
            lock (_gate) _vstate = VadState.Idle;
            Emit(VoiceFaultKind.MicStartFailed, $"I could not start the microphone: {r.Detail}");
            SetListenPhase(VoiceListenPhase.Listening, null);
            return;
        }
        SetPresence(PresenceState.Listening);
    }

    // the live engine gets the pre-roll + the speech seen so far, then every block of the utterance (Feed only queues: never blocks this thread)
    private void BeginStream(IStreamingSpeechToText live, short[]? preSnapshot)
    {
        IStreamingUtterance? u = null;
        try
        {
            u = live.BeginUtterance(SttTag(_preference));
            u.Partial += OnPartial;
            if (preSnapshot is { Length: > 0 }) u.Feed(preSnapshot);
            lock (_gate)
            {
                if (_vstate == VadState.Recording && _selfCapture && _stream is null) { _stream = u; u = null; }
            }
        }
        catch (Exception) { /* no stream: the utterance is transcribed whole at its end, by the same engine */ }
        if (u is not null) { try { u.Partial -= OnPartial; u.Dispose(); } catch (Exception) { } }
    }

    private async Task FinishHandsFreeAsync(short[]? utterance, IStreamingUtterance? stream = null, double peak = 1)
    {
        if (_o.MinSpeechPeak > 0 && peak < _o.MinSpeechPeak)
        {
            VaaniLog.Info("voice.too_quiet", new { rms_peak = Math.Round(peak, 4), floor = _o.MinSpeechPeak });
            try { if (stream is not null) { stream.Partial -= OnPartial; stream.Dispose(); } } catch (Exception) { }
            lock (_gate) { if (_vstate == VadState.Transcribing) _vstate = VadState.Idle; }
            SetPresence(PresenceState.Idle); SettlePhase();
            return;
        }
        SetPresence(PresenceState.Thinking);
        _pttStartStamp = 0;
        try { await ProcessRecordingAsync(EffectiveRequireWake, _turnCts.Token, utterance, stream).ConfigureAwait(false); }
        finally { lock (_gate) { if (_vstate == VadState.Transcribing) _vstate = VadState.Idle; } SettlePhase(); }
    }

    // ---- one utterance ----

    private async Task<VoiceTurnOutcome> ProcessRecordingAsync(bool requireWake, CancellationToken ct, short[]? utterance = null, IStreamingUtterance? stream = null)
    {
        if (stream is null) return await ProcessRecordingCoreAsync(requireWake, ct, utterance, null).ConfigureAwait(false);
        try { return await ProcessRecordingCoreAsync(requireWake, ct, utterance, stream).ConfigureAwait(false); }
        finally { try { stream.Partial -= OnPartial; stream.Dispose(); } catch (Exception) { } }
    }

    private async Task<VoiceTurnOutcome> ProcessRecordingCoreAsync(bool requireWake, CancellationToken ct, short[]? utterance, IStreamingUtterance? stream)
    {
        VoiceTranscription stt;
        CancellationTokenSource listen;
        lock (_gate) listen = _listenCts;
        using var sttCts = CancellationTokenSource.CreateLinkedTokenSource(ct, listen.Token);   // StopListening / StopAll end the engine call at once
        // diagnostics: ONE turn scope for the whole spoken turn (the summary line shows where the time went)
        using var turn = VaaniLog.CurrentTurn is null ? VaaniLog.BeginTurn("voice") : null;
        double? audioSeconds = utterance is not null ? utterance.Length / (double)Math.Max(1, _o.SampleRate)
            : _pttStartStamp != 0 ? _time.GetElapsedTime(_pttStartStamp).TotalSeconds : null;
        if (audioSeconds is { } heard) VaaniLog.CurrentTurn?.Mark(TurnStages.Heard, (long)(heard * 1000));
        SetListenPhase(VoiceListenPhase.Transcribing, null);
        var sttSw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            stt = stream is not null
                ? await stream.FinishAsync(sttCts.Token).ConfigureAwait(false)   // the live engine already heard the utterance: only its tail is waited for
                : utterance is not null
                ? await _mic!.TranscribeWavAsync(WavBytes(utterance, _o.SampleRate), SttTag(_preference), "auto", sttCts.Token).ConfigureAwait(false)
                : await _mic!.StopAndTranscribeAsync(SttTag(_preference), "auto", sttCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (sttCts.IsCancellationRequested) { LogStt(sttSw, audioSeconds, null, "cancelled", stream?.Metrics); if (stream is not null) ClearPartialCaption(); SetPresence(PresenceState.Idle); return Finish(new(VoiceTurnStatus.Cancelled, "", _preference, null, null)); }
        catch (Exception e) { stt = new VoiceTranscription(false, "", 0, "", Short(e)); }
        var liveMetrics = stream?.Metrics ?? (IsVoiceMicLabel(stt.Engine) ? Streaming?.LastMetrics : null);
        LogStt(sttSw, audioSeconds, stt, null, liveMetrics);
        if (stream is not null) ClearPartialCaption();   // the tentative words go away; the final sentence (if addressed) is captioned below
        if (sttCts.IsCancellationRequested) { SetPresence(PresenceState.Idle); return Finish(new(VoiceTurnStatus.Cancelled, "", _preference, null, null)); } // listening was stopped meanwhile: no turn

        // speech-to-text is done: the ears are free again while the turn runs and Vaani speaks (barge-in, next utterance)
        lock (_gate) { if (_vstate == VadState.Transcribing) _vstate = VadState.Idle; }
        if (!stt.Succeeded)
        {
            var why = $"I could not turn what you said into text: {(string.IsNullOrWhiteSpace(stt.Error) ? "the speech engine failed" : stt.Error)}";
            Emit(IsNoSpeechError(stt.Error) ? VoiceFaultKind.SttEmpty : VoiceFaultKind.SttFailed, why);
            SetPresence(PresenceState.Idle);
            return Finish(new(VoiceTurnStatus.SttFailed, "", _preference, null, why));
        }
        var text = (stt.Transcript ?? "").Trim();
        if (IsGarbageTranscript(text))
        {
            Emit(VoiceFaultKind.SttEmpty, text.Length == 0
                ? "The speech engine returned no text for what it heard."
                : $"The speech engine returned no words, only a marker: \"{(text.Length > 60 ? text[..60] : text)}\".");
            SetPresence(PresenceState.Idle);
            return Finish(new(VoiceTurnStatus.Empty, "", _preference, null, null));
        }
        if (SupportMode.IsOn)
        {
            // support mode only: the recognised text next to the turn, and the audio of this utterance (last 20 takes)
            VaaniLog.SupportText("stt.text", new { chars = text.Length }, new Dictionary<string, string> { ["recognised"] = text });
            if (utterance is not null) VoiceTakes.Save(utterance, VaaniLog.CurrentTurn?.TurnId);
        }
        SetListenPhase(VoiceListenPhase.Heard, text);
        // EXC-07: the engine's confidence travels with the sentence (a non-finite / out-of-range value is "unknown" downstream)
        return await ProcessTranscriptAsync(text, requireWake, new VoiceHeard(stt.Confidence, stt.Engine), ct).ConfigureAwait(false);
    }

    /// <summary>One heard sentence as text (no speech-to-text confidence: it counts as UNKNOWN, so the runtime will not act on it).</summary>
    public Task<VoiceTurnOutcome> ProcessTranscriptAsync(string transcript, bool requireWake, CancellationToken ct = default) =>
        ProcessTranscriptAsync(transcript, requireWake, null, ct);

    /// <summary>One heard sentence as text: wake decision + language packet, then the turn, then the spoken reply. Never throws.
    /// <paramref name="heard"/> (speech-to-text confidence) is handed to the turn handler through <see cref="VoiceTurnContext"/>.</summary>
    public async Task<VoiceTurnOutcome> ProcessTranscriptAsync(string transcript, bool requireWake, VoiceHeard? heard, CancellationToken ct = default)
    {
        // owner 2026-12-18: the person sees "thinking" on the screen for the whole time a heard sentence is being worked on
        using var busy = VAANI.Wiring.LiveMode.LiveCompanionHub.BeginBusy();
        return await ProcessTranscriptCoreAsync(transcript, requireWake, heard, ct).ConfigureAwait(false);
    }

    private async Task<VoiceTurnOutcome> ProcessTranscriptCoreAsync(string transcript, bool requireWake, VoiceHeard? heard, CancellationToken ct)
    {
        heard ??= new VoiceHeard(null, null);
        using var ownTurn = VaaniLog.CurrentTurn is null ? VaaniLog.BeginTurn("voice") : null;   // diagnostics: a turn without audio (tests, tools)
        var text = (transcript ?? "").Trim();
        if (text.Length == 0) return Finish(new(VoiceTurnStatus.Empty, "", _preference, null, null));
        // owner QA 2026-12-18: "some time self words send to Vaani". No echo cancellation here, so her own voice came back through the mic as a sentence. A real speech recognition result
        // that is (nearly) only words she said in the last 25 s is her own echo: dropped, logged as voice.self_echo.
        // an utterance that started while she was speaking is judged harder: her own words (50 % is enough), or a short low-confidence scrap such as "वाणी, Mike."
        // the flag belongs to ONE utterance (consumed here), so the person's next sentence is never judged as echo. The STT may write her English voice in Devanagari ("क्या मैं टू?"), so for an
        // overlapped utterance words are not enough, so the Devanagari-under-English rule below catches those. A real barge-in ("stop", "ruko") keeps working: only her own words (75 %) or a 1-2 word scrap below 0.7 confidence is dropped.
        var ov = Interlocked.Exchange(ref _overlapTick, 0); var overlapped = ov != 0 && Environment.TickCount64 - ov <= 8_000;
        if (heard.Engine is not null && overlapped && !VAANI.Wiring.LiveMode.LiveController.IsStopLivePhrase(text) && !Is(PauseCmd, text) && !Is(ResumeCmd, text) && !Is(NavCmd, text) && (_echoGuard.IsEcho(text) || (WordCount(text) <= 2 && heard.SttConfidence is { } sc && sc < 0.7)))
        { VaaniLog.Info("voice.self_echo", new { chars = text.Length, overlapped = true }); return Finish(new(VoiceTurnStatus.Empty, "", _preference, null, null)); }
        // owner 2026-12-18: the language is English in Settings (the STT is told "en"), yet Whisper writes noise / her own English voice in Devanagari ("क्या मैं टू?"). No one speaking English produces that.
        if (heard.Engine is not null && SttTag(_preference) == "en" && DevanagariRx().IsMatch(VaaniNameDevanagariRx().Replace(text, " ")) && !VAANI.Wiring.LiveMode.LiveController.IsStopLivePhrase(text)) { VaaniLog.Info("voice.self_echo", new { chars = text.Length, why = "devanagari_under_english" }); return Finish(new(VoiceTurnStatus.Empty, "", _preference, null, null)); }
        // owner 2026-12-18: misheard command words are repaired by sound in all three languages (TranscriptCorrector); only heard speech, never typed text
        if (heard.Engine is not null)
        {
            var fixedText = VAANI.Brain.Reflex.TranscriptCorrector.Fix(text, out var corrections);
            if (corrections.Count > 0) { VaaniLog.Info("stt.corrected", new { n = corrections.Count, words = corrections.Select(c => c.To).ToArray() }); text = fixedText; }
        }
        // owner 2026-12-19: "pause" keeps her quiet (the rest is kept); "continue" / "speak now" goes on from the sentence she was in. Whole short sentences only; no model call.
        var hasName = Is(NameInText, text);
        if (Is(PauseCmd, text) && (_speaking || ExternalSpeechActive || _resumeText is not null) && (!requireWake || InFollowUpWindow() || hasName))
        {
            if (_speaking) StopSpeech(); else StopExternalSpeech();
            VaaniLog.Info("voice.pause", new { kept = _resumeText?.Length ?? 0 });
            Raise(() => Caption?.Invoke(new CaptionEvent(CaptionSpeaker.User, text, true, _preference, _time.GetUtcNow())));
            SetPresence(PresenceState.Idle);
            return Finish(new(VoiceTurnStatus.Handled, text, _preference, null, null));
        }
        if (Is(ResumeCmd, text) && _resumeText is { } rest && Environment.TickCount64 - _resumeAt <= 180_000 && (!requireWake || InFollowUpWindow() || hasName || _everSpoke))
        {
            _resumeText = null;
            VaaniLog.Info("voice.resume", new { chars = rest.Length });
            Raise(() => Caption?.Invoke(new CaptionEvent(CaptionSpeaker.User, text, true, _preference, _time.GetUtcNow())));
            var said = await SpeakAsync(new TurnHandlerResult(rest, _preference), ct).ConfigureAwait(false);
            return Finish(new(VoiceTurnStatus.Handled, text, _preference, said, null));
        }
        try
        {
            if (_speaking) StopSpeech(); else if (ExternalSpeechActive) StopExternalSpeech(); // the user is talking over Vaani: she goes quiet first
            var lang = _preference;   // the setting; never detected from the text
            if (_language is not null)
            {
                var understood = await _language.UnderstandAsync(text, ct).ConfigureAwait(false);
                var decision = LanguagePolicy.Decide(understood.Packet, understood.NameHit, _preference, text);
                lang = decision.ReplyLanguage;
                // EXC-04 / EXB-19: the follow-up window lets a name-free sentence through, but never one the model says is said to someone else
                var saidToSomeoneElse = understood.Packet is { } pk && pk.Addressed == VaaniAddressed.No;
                if (requireWake && !decision.AddressedToVaani && (saidToSomeoneElse || !InFollowUpWindow()))
                {
                    SetPresence(PresenceState.Idle);
                    return Finish(new(VoiceTurnStatus.NotAddressed, text, lang, null, null));
                }
                if (decision.NewPreference is { } np && np != _preference) SetLanguagePreference(np);
            }
            else if (requireWake)
            {
                Emit(VoiceFaultKind.WakeUnavailable, "Wake-word understanding is not available, so I did not act on what I heard.");
                SetPresence(PresenceState.Idle);
                return Finish(new(VoiceTurnStatus.NotAddressed, text, lang, null, "wake word understanding unavailable"));
            }

            Raise(() => Caption?.Invoke(new CaptionEvent(CaptionSpeaker.User, text, true, lang, _time.GetUtcNow())));
            SetPresence(PresenceState.Thinking);

            await _turnLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _turnCts.Token);
                TurnHandlerResult result;
                // owner 2026-12-19: a turn that takes long is never silent (one short line, then "still working" every few seconds); a line already started is finished before the real answer
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(turnCts.Token);
                var ackTask = _o.WorkingAcks && _voice is not null ? WorkingAcksAsync(lang, waitCts.Token, turnCts.Token) : Task.CompletedTask;
                try
                {
                    try
                    {
                        using (VoiceTurnContext.Begin(heard))
                            result = await _handler(text, lang, turnCts.Token).ConfigureAwait(false);
                    }
                    finally { waitCts.Cancel(); try { await ackTask.ConfigureAwait(false); } catch (Exception) { } }
                }
                catch (OperationCanceledException) { SetPresence(PresenceState.Idle); return Finish(new(VoiceTurnStatus.Cancelled, text, lang, null, null)); }
                catch (Exception e)
                {
                    var why = $"I could not finish that: {Short(e)}";
                    Emit(VoiceFaultKind.TurnFailed, why);
                    SetPresence(PresenceState.Idle);
                    return Finish(new(VoiceTurnStatus.TurnFailed, text, lang, null, why));
                }
                if (result is null) { SetPresence(PresenceState.Idle); return Finish(new(VoiceTurnStatus.TurnFailed, text, lang, null, "the turn returned nothing")); }

                if (result.StopAll) { StopAll(); return Finish(new(VoiceTurnStatus.Handled, text, result.ReplyLanguage, result.ReplyText, null)); }
                if (result.StopSpeech) StopSpeech();

                var spoken = await SpeakAsync(result, turnCts.Token).ConfigureAwait(false);
                if (_presence != PresenceState.Idle && !_speaking) SetPresence(PresenceState.Idle);
                return Finish(new(VoiceTurnStatus.Handled, text, result.ReplyLanguage, spoken, result.Error));
            }
            finally { _turnLock.Release(); }
        }
        catch (OperationCanceledException) { SetPresence(PresenceState.Idle); return Finish(new(VoiceTurnStatus.Cancelled, text, _preference, null, null)); }
        catch (Exception e)
        {
            var why = $"I could not finish that: {Short(e)}";
            Emit(VoiceFaultKind.TurnFailed, why);
            SetPresence(PresenceState.Idle);
            return Finish(new(VoiceTurnStatus.TurnFailed, text, _preference, null, why));
        }
    }

    // ---- speaking, sentence by sentence ----

    /// <summary>The "I am on it" lines while a turn is being worked on. <paramref name="waitCt"/> ends the waiting (the answer is ready); <paramref name="speakCt"/> (the turn) ends a line that already started.</summary>
    private async Task WorkingAcksAsync(LanguageCode lang, CancellationToken waitCt, CancellationToken speakCt)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(VAANI.Brain.Reflex.QuickAckProvider.QuickAckMs), _time, waitCt).ConfigureAwait(false);
            VaaniLog.Info("voice.working_ack", new { kind = "first", lang = lang.ToString() });
            await SpeakAsync(new TurnHandlerResult(new VAANI.Brain.Reflex.QuickAckProvider().Get(lang), lang), speakCt).ConfigureAwait(false);
            if (_o.StillWorkingEveryMs <= 0) return;
            while (true)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(_o.StillWorkingEveryMs), _time, waitCt).ConfigureAwait(false);
                VaaniLog.Info("voice.working_ack", new { kind = "still", lang = lang.ToString() });
                await SpeakAsync(new TurnHandlerResult(VAANI.Brain.Reflex.QuickAckProvider.StillWorking(lang), lang), speakCt).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { /* an acknowledgement never breaks the turn */ VaaniLog.Info("voice.working_ack_fault", new { e = e.GetType().Name, m = Short(e) }); }
    }

    // owner 2026-12-19 (teaching): the person can pause her, interrupt with a question, and say "continue" / "speak now": she goes on from the sentence she was in.
    private IReadOnlyList<string>? _curList; private volatile int _curIdx;     // the batch of sentences being spoken now and the one in the mouth
    private string? _extText; private long _extStart;                         // speech played by something else (Live Mode): its whole text and when it began
    private volatile string? _resumeText; private long _resumeAt;             // what was left when she was interrupted
    /// <summary>Measured: "Go back." said over her teaching (2 words, confidence under 0.7) was dropped as an echo scrap. A whole short sentence that is a navigation command is never judged as her echo.</summary>
    private static readonly System.Text.RegularExpressions.Regex NavCmd = new(@"^\W*(?:(?:ok(?:ay)?|please|vaani|vani|vaanee|वाणी|वानी|theek\s*hai|ठीक\s*है|accha|अच्छा|haan|हाँ|ji|जी)\W+)*(?:go\s+back|back|previous(?:\s+(?:page|part|one))?|next(?:\s+(?:page|part|one))?|again|repeat(?:\s+(?:that|it))?|explain\s+(?:it\s+)?again|say\s+(?:it\s+)?again|stop|पीछे(?:\s*जाओ)?|वापस(?:\s*जाओ)?|पिछला(?:\s*(?:पेज|पन्ना|भाग|हिस्सा))?|अगला(?:\s*(?:पेज|पन्ना|भाग|हिस्सा))?|आगे|peeche(?:\s*jao)?|pichla|agla|दोबारा|फिर\s*से(?:\s*(?:समझाओ|बताओ))?|dobara|phir\s*se(?:\s*(?:samjhao|batao))?)\W*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex PauseCmd = new(@"^\W*(?:(?:ok(?:ay)?|please|vaani|vani|vaanee|वाणी|वानी|theek\s*hai|ठीक\s*है|accha|अच्छा|haan|हाँ|ji|जी)\W+)*(?<c>pause|wait|hold\s*on|hold\s*it|stop\s+(?:for\s+)?a\s+(?:second|moment|minute)|just\s+a\s+(?:second|moment|minute)|one\s+(?:second|moment|minute|sec)|(?:ek|1|एक)\s*(?:minutes?|min|seconds?|sec|pal|मिनट|मिनिट|सेकंड|सेकेंड|पल)(?:\W*(?:ruko|रुको))?|thoda\s*ruko|थो(?:\u095c|\u0921\u093c)ा\s*रुको|thahro|thehro|ठहरो|ठहरिए|pause\s*karo|पॉज़?(?:\s*करो)?|पाउज़?(?:\s*करो)?)(?:\W+\k<c>)*\W*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex ResumeCmd = new(@"^\W*(?:(?:ok(?:ay)?|please|vaani|vani|vaanee|वाणी|वानी|theek\s*hai|ठीक\s*है|accha|अच्छा|haan|हाँ|ji|जी)\W+)*(?<c>continue|resume|carry\s*on|go\s*on|go\s*ahead|keep\s*going|speak(?:\s*now)?|you\s*can\s*(?:speak|go\s*on|continue)(?:\s*now)?|start\s*(?:again|speaking)|bolo|boliye|jaari\s*rakho|जारी\s*रखो|आगे\s*बोलो|a?b\s*b?olo|अब\s*बोलो|बोलो|बोलिए|बोलिये|aage\s*(?:bolo|badho|chalo)|आगे\s*(?:बढ़ो|चलो)|chalo|चलो|continue\s*karo|कंटिन्यू(?:\s*करो)?|आप\s*बोल\s*सकती\s*हो|अब\s*आप\s*बोलो)(?:\W+\k<c>)*\W*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex NameInText = new(@"vaani|vani|vaanee|वाणी|वानी", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static bool Is(System.Text.RegularExpressions.Regex rx, string t) { try { return rx.IsMatch(t); } catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return false; } }

    /// <summary>The sentences from the one that was in her mouth on (that sentence starts again, so nothing is lost).</summary>
    private static string? RestFrom(IReadOnlyList<string>? list, int idx) => list is null || list.Count == 0 ? null : string.Join(" ", list.Skip(Math.Clamp(idx, 0, list.Count - 1)));
    /// <summary>Speech played by something else (an estimate: about 11 characters a second): the text from the sentence she was in. Null when it had finished.</summary>
    private static string? RestByTime(string? text, long startTick)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var spoken = (Environment.TickCount64 - startTick) / 1000.0 * 11.0;
        if (spoken >= text.Length) return null;
        var start = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"[^.!?।\n]+[.!?।]*\s*"))
        {
            if (m.Index + m.Length > spoken) { start = m.Index; break; }
        }
        return text[start..].Trim();
    }
    private void KeepRest(string? rest)
    {
        if (string.IsNullOrWhiteSpace(rest)) return;
        _resumeText = rest; _resumeAt = Environment.TickCount64;
        VaaniLog.Info("voice.interrupted", new { chars = rest.Length });
    }

    /// <summary>Stops what Live Mode (or anything else outside this loop) is saying; the rest is kept for "continue".</summary>
    private void StopExternalSpeech()
    {
        if (!ExternalSpeechActive) return;
        KeepRest(RestByTime(_extText, _extStart));
        Volatile.Write(ref _externalUntilTick, 0);
        try { _voice?.Stop(); } catch (Exception) { }
        try { _avatar?.HaltLipSync(); } catch (Exception) { }
    }

    private readonly OwnEchoGuard _echoGuard = new();
    private long _externalUntilTick;
    private bool ExternalSpeechActive => Environment.TickCount64 < Volatile.Read(ref _externalUntilTick);
    /// <summary>Speech played by something other than this loop (Live Mode speaks on its own). Its words go into the echo guard and the echo gate treats the mic as "she is speaking" for the estimated length + a tail
    /// (owner QA 2026-12-18: Live Mode answered its own voice in an endless loop).</summary>
    public void NoteExternalSpeech(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _extText = text; _extStart = Environment.TickCount64; _resumeText = null;   // new words are being said: what was interrupted before is not "the rest" any more
        NoteSpoken(text);
        var seconds = Math.Clamp(text.Length / 11.0, 1.5, 60);   // about 11 characters a second (a slow estimate is the safe side)
        lock (_gate)
        {
            if (!ExternalSpeechActive) { _echoEst = 0; _speakStartStamp = _time.GetTimestamp(); }
            _lastEchoStamp = _time.GetTimestamp(); _everSpoke = true;
            Volatile.Write(ref _externalUntilTick, Math.Max(Volatile.Read(ref _externalUntilTick), Environment.TickCount64 + (long)(seconds * 1000) + _o.EchoTailMs));
        }
    }
    [System.Text.RegularExpressions.GeneratedRegex(@"[\u0900-\u097F]")] private static partial System.Text.RegularExpressions.Regex DevanagariRx();
    /// <summary>Measured: the English sentence "Vaani, start live mode" came back as "वाणी, start live mode" (her own name in Devanagari) and the Devanagari-under-English rule threw the whole sentence away. Her name is not evidence of noise.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"वा[णन][ीि]")] private static partial System.Text.RegularExpressions.Regex VaaniNameDevanagariRx();
    private static int WordCount(string t) => t.Split(new[] { ' ', '\t', '\r', '\n', ',', '.', '!', '?', '।' }, StringSplitOptions.RemoveEmptyEntries).Length;
    private void NoteSpoken(string sentence) => _echoGuard.Note(sentence);
    public bool IsOwnEcho(string heardText) => _echoGuard.IsEcho(heardText);

    private async Task<string?> SpeakAsync(TurnHandlerResult r, CancellationToken turnCt)
    {
        var lang = r.ReplyLanguage;
        var hasText = r.ReplyPieces is not null || !string.IsNullOrWhiteSpace(r.ReplyText);
        if (!hasText) return null;

        CancellationTokenSource cts;
        lock (_gate) { cts = _speechCts = CancellationTokenSource.CreateLinkedTokenSource(turnCt); }
        var sentences = new SentenceStream();
        var said = new System.Text.StringBuilder();
        var canSpeak = _voice is not null;
        IStreamingUtterance? pausedStream = null;
        if (canSpeak)
        {
            lock (_gate) { if (!_speaking) _echoEst = 0; _speaking = true; _speakStartStamp = _time.GetTimestamp(); _lastEchoStamp = _speakStartStamp; pausedStream = _stream; }
            // a live engine that is hearing an utterance must not transcribe Vaani's own voice: it ignores sound while she speaks
            try { pausedStream?.Pause(); } catch (Exception) { }
            SetPresence(PresenceState.Speaking);
        }
        else Emit(VoiceFaultKind.TtsUnavailable, _o.SpeechOutputUnavailableReason ?? "No speech engine is available, so I cannot speak. My answer is shown as text.");
        var failed = false;
        try
        {
            async Task SayAll(IEnumerable<string> list)
            {
                var all = list as IReadOnlyList<string> ?? list.ToList();
                for (int i = 0; i < all.Count; i++)
                {
                    var s = all[i];
                    if (cts.IsCancellationRequested || failed) return;
                    // a speech engine that synthesises (Piper) starts on the NEXT sentence while this one plays: no pause between sentences
                    if (canSpeak && i + 1 < all.Count && _voice is IVoiceOutputPrefetch prefetch)
                    {
                        try { prefetch.Prefetch(all[i + 1], new VoiceSpeakOptions(Language: lang)); } catch (Exception) { /* only a hint */ }
                    }
                    if (said.Length > 0) said.Append(' ');
                    said.Append(s);
                    _curList = all; _curIdx = i;
                    NoteSpoken(s);
                    Raise(() => Caption?.Invoke(new CaptionEvent(CaptionSpeaker.Vaani, said.ToString(), false, lang, _time.GetUtcNow())));
                    if (!canSpeak) continue;
                    bool ok;
                    try { ok = await _voice!.SpeakAsync(s, new VoiceSpeakOptions(Language: lang), cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    catch (Exception) { ok = false; }
                    if (!ok && !cts.IsCancellationRequested)
                    {
                        failed = true;
                        string? typed = null;
                        try { typed = (_voice as IVoiceFailureReason)?.LastFailureReason; } catch (Exception) { typed = null; }
                        Emit(VoiceFaultKind.TtsFailed, string.IsNullOrWhiteSpace(typed)
                            ? "The speech engine failed while I was speaking; the rest of my answer is shown as text."
                            : typed);
                    }
                }
            }

            if (r.ReplyPieces is not null)
            {
                try
                {
                    await foreach (var piece in r.ReplyPieces.WithCancellation(cts.Token).ConfigureAwait(false))
                    {
                        await SayAll(sentences.Feed(piece)).ConfigureAwait(false);
                        if (cts.IsCancellationRequested) break;
                    }
                }
                catch (OperationCanceledException) { }
            }
            else await SayAll(sentences.Feed(r.ReplyText)).ConfigureAwait(false);
            if (!cts.IsCancellationRequested) await SayAll(sentences.End()).ConfigureAwait(false);

            var final = said.ToString();
            if (failed || cts.IsCancellationRequested)
            {
                // the rest was not spoken: caption the whole reply so nothing is lost silently
                if (r.ReplyPieces is null && !string.IsNullOrWhiteSpace(r.ReplyText) && !cts.IsCancellationRequested) final = r.ReplyText!.Trim();
            }
            Raise(() => Caption?.Invoke(new CaptionEvent(CaptionSpeaker.Vaani, final, true, lang, _time.GetUtcNow())));
            return final;
        }
        finally
        {
            try { pausedStream?.Resume(); } catch (Exception) { }
            if (canSpeak && _speaking)
            {
                _speaking = false;
                _lastSpokeStamp = _time.GetTimestamp(); _everSpoke = true; _lastEchoStamp = _lastSpokeStamp;
                try { _avatar?.HaltLipSync(); } catch (Exception) { }
                if (_presence == PresenceState.Speaking) SetPresence(PresenceState.Idle);
            }
            lock (_gate) { if (ReferenceEquals(_speechCts, cts)) _speechCts = null; }
            cts.Dispose();
        }
    }

    private bool EffectiveRequireWake => _wakeSetting || !_windowActive;

    private bool InFollowUpWindow() =>
        _speaking || LiveActive?.Invoke() == true || (_everSpoke && _time.GetElapsedTime(_lastSpokeStamp) <= _o.FollowUpWindow);

    /// <summary>Owner QA 2026-12-18: while Live Mode is on every sentence meant for her is heard WITHOUT the name each time (the same window as right after she spoke); a sentence the model says is said to someone else still is not.</summary>
    public Func<bool>? LiveActive { get; set; }

    private void NoteBargeIn(long onset)
    {
        var latency = _time.GetElapsedTime(onset);
        LastBargeInLatency = latency;
        var ev = new BargeInEvent(latency, _time.GetUtcNow());
        Raise(() => BargeIn?.Invoke(ev));
    }

    // ---- avatar / events ----

    private void SetPresence(PresenceState s)
    {
        lock (_gate) { if (_presence == s) return; _presence = s; }
        try { _avatar?.SetPresence(s); } catch (Exception) { }
        Raise(() => PresenceChanged?.Invoke(s));
        Raise(() => Avatar?.Invoke(new AvatarEvent(s, null, 0f)));
    }

    private void OnViseme(VisemeFrame f)
    {
        if (!_speaking) return;
        try { _avatar?.PushViseme(f); } catch (Exception) { }
        Raise(() => Avatar?.Invoke(new AvatarEvent(_presence, f, 0f)));
    }

    private void OnUtteranceStarting(bool hasVisemeData) =>
        Raise(() => Avatar?.Invoke(new AvatarEvent(_presence, null, 0f) { VisemeData = hasVisemeData }));

    private void OnEnvelope(float e)
    {
        if (!_speaking) return;
        if (_o.EchoCoupling > 0) lock (_gate) _echoEst = Math.Max(_echoEst, e * _o.EchoCoupling);
        try { _avatar?.PushEnvelope(e); } catch (Exception) { }
        Raise(() => Avatar?.Invoke(new AvatarEvent(_presence, null, e) { EnvelopeFrame = true }));
    }

    private void OnPartial(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || _mode == VoiceInputMode.Off) return;
        var lang = _preference;
        Raise(() => Caption?.Invoke(new CaptionEvent(CaptionSpeaker.User, text.Trim(), false, lang, _time.GetUtcNow())));
    }

    private VoiceTurnOutcome Finish(VoiceTurnOutcome o)
    {
        VaaniLog.CurrentTurn?.Outcome(o.Status.ToString());
        Raise(() => TurnFinished?.Invoke(o));
        return o;
    }

    // one stt.call line per transcription: audio length, transcribe time, real-time factor, confidence, model, threads, result size (never the text)
    private void LogStt(System.Diagnostics.Stopwatch sw, double? audioSeconds, VoiceTranscription? r, string? forcedOutcome, StreamingSttMetrics? live = null)
    {
        try
        {
            sw.Stop();
            var ms = sw.ElapsedMilliseconds;
            VaaniLog.CurrentTurn?.Mark(TurnStages.Stt, ms);
            (string? Model, int? Threads) info = (null, null);
            try { if (SttInfo is { } f) info = f(); } catch (Exception) { }
            var outcome = forcedOutcome ?? (r is null ? "error" : r.Succeeded ? "ok" : IsNoSpeechError(r.Error) ? "no_speech" : "failed");
            if (live is not null || IsVoiceMicLabel(r?.Engine))
            {
                // voicemic (streamed): transcribe_ms is the wait AFTER the utterance ended (the engine worked while the user spoke);
                // final_ms = end of audio -> all final text, first_partial_ms = first audio -> first live text, pass_ms / lag_ms from the sidecar
                VaaniLog.Info("stt.call", new
                {
                    model = info.Model, engine = "voicemic", engine_label = r?.Engine, language_tag = SttTag(_preference),
                    audio_s = audioSeconds is { } a ? Math.Round(a, 2) : live is not null ? Math.Round(live.AudioSeconds, 2) : (double?)null,
                    transcribe_ms = ms, rtf = audioSeconds is > 0 ? Math.Round(ms / 1000.0 / audioSeconds.Value, 3) : (double?)null,
                    final_ms = live?.FinalMs, first_partial_ms = live?.FirstPartialMs, pass_ms = live?.MeanPassMs, pass_ms_max = live?.MaxPassMs,
                    lag_ms = live?.LastLagMs, lag_ms_max = live?.MaxLagMs, engine_rtf = live?.EngineRealtimeFactor, language = live?.Language,
                    partials = live?.Partials, finals = live?.Finals,
                    confidence = r is { Succeeded: true } ? Math.Round(r.Confidence, 3) : (double?)null, threads = info.Threads,
                    result_chars = r?.Transcript?.Trim().Length ?? 0, outcome, error = r is { Succeeded: false } && !IsNoSpeechError(r.Error) ? Short2(r.Error) : null,
                });
                return;
            }
            VaaniLog.Info("stt.call", new
            {
                model = info.Model, engine = r?.Engine, language_tag = SttTag(_preference), audio_s = audioSeconds is { } a2 ? Math.Round(a2, 2) : (double?)null,
                transcribe_ms = ms, rtf = audioSeconds is > 0 ? Math.Round(ms / 1000.0 / audioSeconds.Value, 3) : (double?)null,
                confidence = r is { Succeeded: true } ? Math.Round(r.Confidence, 3) : (double?)null, threads = info.Threads,
                result_chars = r?.Transcript?.Trim().Length ?? 0, outcome, error = r is { Succeeded: false } && !IsNoSpeechError(r.Error) ? Short2(r.Error) : null,
            });
        }
        catch (Exception) { /* logging never throws */ }
    }

    private static bool IsVoiceMicLabel(string? engine) => engine is not null && engine.StartsWith("voicemic", StringComparison.OrdinalIgnoreCase);

    private static string? Short2(string? s) => string.IsNullOrEmpty(s) ? s : s.Length > 200 ? s[..200] : s;

    private void Emit(VoiceFaultKind kind, string why)
    {
        var f = new VoiceFault(kind, why, _time.GetUtcNow());
        VaaniLog.Warn("voice.fault", new { kind = kind.ToString(), reason = Short2(why) });
        if (kind is VoiceFaultKind.MicStartFailed or VoiceFaultKind.MicUnavailable or VoiceFaultKind.HandsFreeUnavailable)
            VaaniLog.Error("voice.mic_error", new { kind = kind.ToString(), reason = Short2(why), device = InputDeviceName });
        Raise(() => Fault?.Invoke(f));
    }

    // a subscriber that throws never breaks the loop
    private static void Raise(Action a) { try { a(); } catch (Exception) { } }

    private void AbandonRecording()
    {
        // a recording was open when listening stopped: close it without running a turn
        Track(Task.Run(async () => { try { if (_mic is { IsRecording: true }) await _mic.StopAndTranscribeAsync(SttTag(_preference), "auto", CancellationToken.None).ConfigureAwait(false); } catch (Exception) { } }));
    }

    private void Track(Task t)
    {
        lock (_gate) { _work.RemoveAll(x => x.IsCompleted); _work.Add(t); }
        // EXL-01: nobody may await this task (hands-free utterances): its exception is observed here
        _ = t.ContinueWith(static x => _ = x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Completes when every started background utterance has finished (used by tests and by shutdown).</summary>
    public async Task WaitForIdleAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_gate) { pending = _work.Where(x => !x.IsCompleted).ToArray(); }
            if (pending.Length == 0) return;
            try { await Task.WhenAll(pending).ConfigureAwait(false); } catch (Exception) { }
        }
    }

    /// <summary>Minimal 16-bit mono PCM WAV (44-byte header) for the STT port.</summary>
    internal static byte[] WavBytes(short[] pcm, int sampleRate)
    {
        var data = pcm.Length * 2;
        var b = new byte[44 + data];
        void W(int at, string t) { for (var i = 0; i < t.Length; i++) b[at + i] = (byte)t[i]; }
        void I(int at, int v) => BitConverter.GetBytes(v).CopyTo(b, at);
        void H(int at, short v) => BitConverter.GetBytes(v).CopyTo(b, at);
        W(0, "RIFF"); I(4, 36 + data); W(8, "WAVE"); W(12, "fmt "); I(16, 16); H(20, 1); H(22, 1);
        I(24, sampleRate); I(28, sampleRate * 2); H(32, 2); H(34, 16); W(36, "data"); I(40, data);
        Buffer.BlockCopy(pcm, 0, b, 44, data);
        return b;
    }

    /// <summary>The speech-to-text language tag of the setting: hinglish / hi / en (never "auto"). The second argument of the STT calls ("auto")
    /// is the ENGINE choice (the selector picks Whisper or voicemic), not a language.</summary>
    public static string SttTag(LanguageCode l) => VaaniLanguage.SttTag(l);

    // the engine said "no speech recognised" (WhisperNetTranscriber) = an empty result, not a broken engine
    private static bool IsNoSpeechError(string? error) => error is not null && error.StartsWith("no speech recognised", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the text carries no words: empty, whitespace, only punctuation / music notes, or only engine markers such as [BLANK_AUDIO] or (music).</summary>
    public static bool IsGarbageTranscript(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        var stripped = System.Text.RegularExpressions.Regex.Replace(text, @"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|\{[^}]*\}", " ");
        foreach (var c in stripped) if (char.IsLetterOrDigit(c)) return false;
        return true;
    }

    private static string Short(Exception e) { var m = string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message; return m.Length > 200 ? m[..200] : m; }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        DisarmSilenceTimer();
        if (_frames is not null) _frames.Frame -= OnFrame;
        if (_mic is IPartialTranscriptSource p) p.PartialTranscript -= OnPartial;
        if (_voice is IVoiceOutputWithVisemes v) { v.Viseme -= OnViseme; v.Envelope -= OnEnvelope; v.UtteranceStarting -= OnUtteranceStarting; }
        StopAll();
        await WaitForIdleAsync().ConfigureAwait(false);
    }
}
