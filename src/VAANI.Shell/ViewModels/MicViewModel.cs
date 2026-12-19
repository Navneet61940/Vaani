using System;
using System.Collections.Generic;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

public enum MicState { Off, Listening, Heard }

/// <summary>
/// Mic state machine. Legal: Off->Listening, Listening->Heard, Listening->Off, Heard->Off, Heard->Listening.
/// VOICE HONESTY: the caption is always the truth (Listening / hearing you / Transcribing / Heard / cannot hear / Mic off - why); a fault that ends
/// listening leaves Listening at once; the exact fault reason is never replaced; a same-kind note is rate-limited, the caption never is.
/// </summary>
public sealed class MicViewModel : ObservableBase
{
    /// <summary>Minimum time between two notes (and two notice refreshes) of the SAME fault kind.</summary>
    public static readonly TimeSpan NoteInterval = TimeSpan.FromSeconds(30);

    // Names of the wiring fault kinds this VM reacts to by name (VoiceFaultNotice.Kind is the enum name).
    private const string KindSttNotInstalled = "SttNotInstalled", KindSttEmpty = "SttEmpty";

    private readonly TimeProvider _time;
    private readonly Dictionary<string, DateTimeOffset> _lastNoteAt = new(StringComparer.Ordinal);
    private MicState _state = MicState.Off;
    private string _heardText = "";
    private string _unavailableReason = "";
    private bool _hearing, _transcribing, _noSound;
    private string? _device;
    private double _level;
    private string _offFaultReason = "", _offFaultKind = "";
    private string _notice = "";
    private bool _noticeIsProblem;
    private bool _canListen = true;
    private string _cannotListenReason = "";
    private VoiceFaultNotice? _noticeFault;
    private string? _sttReason;   // raw reason of the speech-to-text preflight failure (re-localised on a language change)

    public MicViewModel(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        DismissNoticeCommand = new RelayCommand(ClearNotice);
    }

    public MicState State => _state;
    public string HeardText => _heardText;
    public string UnavailableReason { get => _unavailableReason; private set { if (Set(ref _unavailableReason, value)) RaiseLabel(); } }

    /// <summary>The button text and tooltip in the display language (EXD-14). The " - why" and ": words" separators are language-neutral (MicShortLabelConverter cuts on them).</summary>
    public string Label => ComputeLabel();

    /// <summary>Same text as <see cref="Label"/>; the name the XAML should bind to.</summary>
    public string MicStatusText => ComputeLabel();

    /// <summary>Live input level 0..1 (0 when the mic is off).</summary>
    public double MicLevel { get => _level; private set => Set(ref _level, value); }
    public bool IsHearingSpeech => _hearing && _state == MicState.Listening;
    public bool IsTranscribing => _transcribing && _state == MicState.Listening;

    /// <summary>Plain-words notice for the mic area: what happened, the exact reason, what to do. Empty = hide.</summary>
    public string MicNotice { get => _notice; private set => Set(ref _notice, value); }
    public bool MicNoticeIsProblem { get => _noticeIsProblem; private set => Set(ref _noticeIsProblem, value); }

    /// <summary>False when speech-to-text cannot work (preflight): the mic and push-to-talk buttons bind IsEnabled to it.</summary>
    public bool CanListen { get => _canListen; private set => Set(ref _canListen, value); }
    public string CannotListenReason { get => _cannotListenReason; private set => Set(ref _cannotListenReason, value); }
    public RelayCommand DismissNoticeCommand { get; }

    private string ComputeLabel()
    {
        switch (_state)
        {
            case MicState.Listening:
                if (_transcribing) return UiText.Get("mic.transcribing");
                if (_noSound) return string.IsNullOrWhiteSpace(_device) ? UiText.Get("mic.nosound.nodevice") : UiText.Format("mic.nosound", _device!);
                if (_hearing && _level > 0) return UiText.Get("mic.hearing");
                return UiText.Get("mic.listening");
            case MicState.Heard:
                return string.IsNullOrEmpty(_heardText) ? UiText.Get("mic.heard") : UiText.Format("mic.heard.words", _heardText);
            default:
                if (!string.IsNullOrEmpty(_unavailableReason)) return UiText.Format("mic.off.why", _unavailableReason);
                if (!string.IsNullOrEmpty(_offFaultReason)) return UiText.Format("mic.off.why", _offFaultReason);
                if (!string.IsNullOrEmpty(_cannotListenReason)) return UiText.Format("mic.off.why", _cannotListenReason);
                return UiText.Get("mic.off");
        }
    }

    private void RaiseLabel() { Raise(nameof(Label)); Raise(nameof(MicStatusText)); }

    /// <summary>Re-reads the label, the preflight text and the notice after the display language changed.</summary>
    public void RefreshLanguage()
    {
        if (!_canListen && _sttReason is not null) CannotListenReason = UiText.Format("voice.cannot.stt", _sttReason);
        RaiseLabel();
        if (_noticeFault is { } f && _notice.Length > 0) MicNotice = BuildNotice(f);
    }

    public static bool IsLegal(MicState from, MicState to) => (from, to) switch
    {
        (MicState.Off, MicState.Listening) => true,
        (MicState.Listening, MicState.Heard) => true,
        (MicState.Listening, MicState.Off) => true,
        (MicState.Heard, MicState.Off) => true,
        (MicState.Heard, MicState.Listening) => true,
        _ => false,
    };

    /// <summary>Returns false (state unchanged) for an illegal transition.</summary>
    public bool TryTransition(MicState to, string heardText = "")
    {
        if (!IsLegal(_state, to)) return false;
        _state = to;
        _heardText = to == MicState.Heard ? heardText ?? "" : "";
        _hearing = _transcribing = _noSound = false;
        if (to != MicState.Listening) MicLevel = 0;
        if (to != MicState.Off) UnavailableReason = "";
        if (to == MicState.Listening) { _offFaultReason = ""; _offFaultKind = ""; }
        Raise(nameof(State)); Raise(nameof(HeardText)); RaiseLabel();
        Raise(nameof(IsHearingSpeech)); Raise(nameof(IsTranscribing));
        return true;
    }

    public bool StartListening() => TryTransition(MicState.Listening);
    public bool Hear(string text) => TryTransition(MicState.Heard, text);
    public bool Stop() { _userStoppedAt = _time.GetUtcNow(); return TryTransition(MicState.Off); }
    private DateTimeOffset? _userStoppedAt;

    /// <summary>Shows why speech input is not available (the old label path); an available result clears it.</summary>
    public void MarkUnavailable(PortResult r) => UnavailableReason = r.IsAvailable ? "" : r.UnavailableReason;

    // ---------------------------------------------------------------- live level and phase (from the voice status)

    /// <summary>Input level 0..1; 0 while the mic is off. A non-finite value counts as 0.</summary>
    public void SetLevel(double rms)
    {
        var v = double.IsFinite(rms) ? Math.Clamp(rms, 0, 1) : 0;
        if (_state == MicState.Off) v = 0;
        var wasPositive = _level > 0;
        MicLevel = v;
        if (_hearing && wasPositive != v > 0) RaiseLabel();   // "hearing you" needs a non-flat level
    }

    /// <summary>What the ears are doing (from the runtime's phase events). The state machine stays legal: Heard is only entered from Listening.</summary>
    public void ApplyPhase(VoicePhase phase, string? text)
    {
        if (phase == VoicePhase.Off) { if (_state != MicState.Off) Stop(); _userStoppedAt = _time.GetUtcNow(); return; }
        // a phase event that was already on its way when the person switched the mic off must not switch it on again (the engine says "Off" right after)
        if (_state == MicState.Off && _userStoppedAt is { } t && _time.GetUtcNow() - t < TimeSpan.FromSeconds(2)) return;
        if (_state == MicState.Off) StartListening();
        if (_state == MicState.Heard && phase != VoicePhase.Heard) StartListening();
        switch (phase)
        {
            case VoicePhase.Listening: SetFlags(false, false, false, null); break;
            case VoicePhase.HearingSpeech: SetFlags(true, false, false, null); break;
            case VoicePhase.Transcribing: SetFlags(false, true, false, null); break;
            case VoicePhase.NoSound: SetFlags(false, false, true, text); break;
            case VoicePhase.Heard:
                if (_state == MicState.Heard) StartListening();
                Hear(text ?? "");
                break;
        }
    }

    private void SetFlags(bool hearing, bool transcribing, bool noSound, string? device)
    {
        _hearing = hearing; _transcribing = transcribing; _noSound = noSound;
        if (noSound) _device = string.IsNullOrWhiteSpace(device) ? null : device;
        RaiseLabel(); Raise(nameof(IsHearingSpeech)); Raise(nameof(IsTranscribing));
    }

    // ---------------------------------------------------------------- faults and notice

    /// <summary>
    /// Shows one voice fault. The state always follows the truth: a fault that ends listening leaves Listening at once and the caption becomes
    /// "Mic off - reason". Returns the system-note text for the conversation, or null when a note of the same kind was already made in the last
    /// 30 s (the notice follows the same rule). The exact reason is part of the notice and the note, never replaced.
    /// </summary>
    public string? OnFault(VoiceFaultNotice fault)
    {
        if (fault.EndsListening)
        {
            if (_state != MicState.Off) Stop();
            _offFaultReason = fault.Reason; _offFaultKind = fault.Kind;
            if (fault.Kind == KindSttNotInstalled)
            {
                CanListen = false; _sttReason = fault.Reason;
                CannotListenReason = UiText.Format("voice.cannot.stt", fault.Reason);
            }
            RaiseLabel();
        }
        var now = _time.GetUtcNow();
        if (_lastNoteAt.TryGetValue(fault.Kind, out var last) && now >= last && now - last < NoteInterval) return null;
        _lastNoteAt[fault.Kind] = now;
        _noticeFault = fault;
        MicNotice = BuildNotice(fault);
        MicNoticeIsProblem = fault.Kind != KindSttEmpty;
        return UiText.Format("voice.note", Title(fault.Kind), fault.Reason);
    }

    private static bool Known(string kind) => UiText.Has("voice.fault." + kind + ".title");
    private static string Title(string kind) => UiText.Get(Known(kind) ? "voice.fault." + kind + ".title" : "voice.fault.unknown.title");
    private static string Advice(string kind) => UiText.Get(Known(kind) ? "voice.fault." + kind + ".advice" : "voice.fault.unknown.advice");

    private static string BuildNotice(VoiceFaultNotice f)
    {
        var text = Title(f.Kind) + "\n" + f.Reason + "\n" + Advice(f.Kind);
        if (f.Kind == KindSttEmpty && UiText.Language == UiLanguage.Hinglish) text += "\n" + UiText.Get("voice.fault.SttEmpty.hinglish");
        return text;
    }

    private void ClearNotice() { _noticeFault = null; MicNotice = ""; MicNoticeIsProblem = false; }

    // ---------------------------------------------------------------- preflight

    /// <summary>
    /// Applies the speech-to-text preflight. Not available: CanListen is false, CannotListenReason = "Speech-to-text is not installed: reason", the caption says
    /// "Mic off - ...". Available (after a re-check): the preflight text and the speech-to-text notice are cleared.
    /// </summary>
    public void ApplyPreflight(PortResult stt)
    {
        if (stt.IsAvailable)
        {
            CanListen = true; CannotListenReason = ""; _sttReason = null;
            if (_offFaultKind == KindSttNotInstalled) { _offFaultReason = ""; _offFaultKind = ""; }
            if (_noticeFault?.Kind == KindSttNotInstalled) ClearNotice();
        }
        else
        {
            CanListen = false; _sttReason = stt.UnavailableReason;
            CannotListenReason = UiText.Format("voice.cannot.stt", stt.UnavailableReason);
        }
        RaiseLabel();
    }
}
