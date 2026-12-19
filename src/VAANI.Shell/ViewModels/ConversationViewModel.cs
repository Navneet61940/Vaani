using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Wiring.Models;

namespace VAANI.Shell.ViewModels;

/// <summary>
/// Turn list + input. The VM never inspects what the text means: it transports the words and the
/// user's explicit language override to the engine port and shows what comes back unchanged.
/// </summary>
public sealed class ConversationViewModel : ObservableBase
{
    private readonly IConversationPort _port;
    private readonly IVoicePort _voice;
    private readonly LanguageChipViewModel _lang;
    private readonly Action<Action> _post;
    private readonly Func<DateTimeOffset> _now;
    private string _input = "", _status = "";
    private bool _busy;
    private readonly BrainNoteGate _brainGate;

    public ConversationViewModel(IConversationPort port, IVoicePort voice, MicViewModel mic, LanguageChipViewModel lang,
        Action<Action>? post = null, Func<DateTimeOffset>? now = null, TimeProvider? time = null)
    {
        _port = port; _voice = voice; Mic = mic; _lang = lang; _post = Poster(post); _now = now ?? (() => DateTimeOffset.Now);
        _brainGate = new BrainNoteGate(time);
        SendCommand = new RelayCommand(() => _ = SendAsync(), () => !_busy && !string.IsNullOrWhiteSpace(_input));
        MicCommand = new RelayCommand(() => _ = ToggleMicAsync());
        // owner 2026-12-15: attach a file or a folder path to the message (the person picks it; the path goes into the text, nothing is read here)
        AttachFileCommand = new RelayCommand(() => AttachPath(PickFile?.Invoke()));
        AttachFolderCommand = new RelayCommand(() => AttachPath(PickFolder?.Invoke()));
        _port.TurnArrived += t => _post(() => AddEngineTurn(t));
        _voice.Faulted += n => _post(() => OnVoiceFault(n));
        _voice.LevelChanged += v => _post(() => Mic.SetLevel(v));
        _voice.PhaseChanged += (p, text) => _post(() => { if (p is VoicePhase.HearingSpeech or VoicePhase.Heard or VoicePhase.Off) _pressedAwaitingSpeech = false; Mic.ApplyPhase(p, text); });
        // FX 2026-12-14 (acceptance run 3): Vaani changed the language herself -> the chip (sent with every turn) follows at once
        if (port is ILanguageSettingSource src) src.LanguageSettingChanged += l => _post(() => _lang.SetOverride(l));
    }

    private const string KindNoSound = "NoSound";
    /// <summary>The person pressed the mic button (listening started by hand) and has not been heard since.</summary>
    private bool _pressedAwaitingSpeech;

    /// <summary>Shows one voice problem: the mic caption and notice always follow it; the conversation gets a system note (at most one per fault kind per 30 s).
    /// NoSound (15 s of silence) is NOT a conversation turn while the person simply is not talking to an always-on microphone: the mic status in the ribbon
    /// already says "I cannot hear anything" (the loop logged voice.fault). It becomes a note only when the person pressed the mic and then said nothing.</summary>
    public void OnVoiceFault(VoiceFaultNotice fault)
    {
        if (fault.Kind == KindNoSound && !_pressedAwaitingSpeech) { Mic.OnFault(fault); return; }   // the mic status / notice only, no chat bubble
        if (fault.Kind == KindNoSound) _pressedAwaitingSpeech = false;
        var note = Mic.OnFault(fault);
        if (note is not null) AddTurn(new TurnViewModel(TurnKind.Reply, note, null, false, _now(), isSystemNote: true));
    }

    // ObservableCollection is not thread-safe and refuses a change made while its CollectionChanged handlers run ("Cannot change ObservableCollection during a
    // CollectionChanged event"). Turns come from the typed path, the voice loop and finished work, and a dispatcher that runs inline lets two of them meet:
    // the second Add threw and its turn (for example "work finished") was silently lost. One gate makes every add wait its turn (the lock is re-entrant).
    private readonly object _turnsGate = new();
    private void AddTurn(TurnViewModel turn) { lock (_turnsGate) Turns.Add(turn); }

    public ObservableCollection<TurnViewModel> Turns { get; } = new();
    public MicViewModel Mic { get; }
    public RelayCommand SendCommand { get; }
    public RelayCommand MicCommand { get; }
    public RelayCommand AttachFileCommand { get; }
    public RelayCommand AttachFolderCommand { get; }

    /// <summary>Shows the file picker and returns the chosen full path, or null when cancelled (the view sets the real dialog; tests a fake).</summary>
    public Func<string?>? PickFile { get; set; }
    /// <summary>Shows the folder picker and returns the chosen full path, or null when cancelled.</summary>
    public Func<string?>? PickFolder { get; set; }

    /// <summary>Puts a chosen path into the message: after what is already typed, separated by a space; a cancel (null / blank) changes nothing.</summary>
    public void AttachPath(string? path)
    {
        var p = path?.Trim();
        if (string.IsNullOrEmpty(p)) return;
        var current = (_input ?? "").TrimEnd();
        InputText = current.Length == 0 ? p + " " : current + " " + p + " ";
    }
    public string InputText { get => _input; set { if (Set(ref _input, value)) SendCommand.RaiseCanExecuteChanged(); } }
    public string StatusLine { get => _status; private set => Set(ref _status, value); }
    public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) { SendCommand.RaiseCanExecuteChanged(); BusyChanged?.Invoke(); } } }
    public event Action? BusyChanged;

    /// <summary>Sends the typed text (unchanged apart from trimming the ends).</summary>
    public Task SendAsync() => SubmitAsync(_input, InputSource.Typed, clearInput: true);

    /// <summary>Entry point for recognised speech.</summary>
    public Task OnVoiceHeard(string text)
    {
        _post(() => Mic.Hear(text));
        return SubmitAsync(text, InputSource.Voice, clearInput: false);
    }

    /// <summary>A sentence the runtime's voice loop already runs as a turn: show what was said (user line + mic state) without sending it again.
    /// The answer arrives through the port's TurnArrived.</summary>
    public void OnVoiceHeardHandled(string text)
    {
        var t = text?.Trim() ?? "";
        if (t.Length == 0) return;
        _post(() =>
        {
            if (Mic.State == MicState.Off) Mic.StartListening();
            Mic.Hear(t);
            AddTurn(new TurnViewModel(TurnKind.Reply, t, null, false, _now(), isUser: true));
        });
    }

    private async Task SubmitAsync(string raw, InputSource source, bool clearInput)
    {
        var text = raw?.Trim() ?? "";
        if (text.Length == 0) return;
        if (clearInput) InputText = "";
        AddTurn(new TurnViewModel(TurnKind.Reply, text, null, false, _now(), isUser: true));
        IsBusy = true; StatusLine = "";
        try
        {
            var r = await _port.SendAsync(new SendRequest(text, source, _lang.Override), CancellationToken.None).ConfigureAwait(false);
            _post(() =>
            {
                if (!r.IsAvailable || r.Value is null)
                {
                    StatusLine = r.UnavailableReason;
                    AddTurn(new TurnViewModel(TurnKind.Reply, r.UnavailableReason, null, false, _now()));
                }
                else foreach (var t in r.Value) AddEngineTurn(t);
            });
        }
        catch (Exception ex)
        {
            _post(() =>
            {
                var msg = "could not reach the conversation engine: " + ex.Message;
                StatusLine = msg; AddTurn(new TurnViewModel(TurnKind.Reply, msg, null, false, _now()));
            });
        }
        finally { _post(() => IsBusy = false); }
    }

    private void AddEngineTurn(ConversationTurn t)
    {
        if (t.Language is { } l) _lang.SetDetected(l);
        var turn = new TurnViewModel(TurnViewModel.Map(t.Kind), t.Text, t.Why, t.CanUndo && t.UndoToken is not null,
            t.At ?? _now(), false, t.UndoToken, t.WorkJobId, OnUndo);
        AddTurn(turn);
        // no brain answered: ONE note with the real reason and the fix, directly under the degraded line (the voice speaks only the short line)
        if (t.BrainUnavailable is { } why) AddBrainNote(why, BrainNoteText.LanguageOf(t.Language), turn);
    }

    // ---------------------------------------------------------------- "why no brain answered" ----------------------------------------------------------------

    /// <summary>What the note buttons do (set by <see cref="MainViewModel"/>). Null = the note is shown with no buttons that would need it.</summary>
    public IBrainNoteActions? BrainActions { get; set; }

    /// <summary>Raised for every turn that carries a reason (also when the note itself is rate-limited): the ribbon chip shows the reason class.</summary>
    public event Action<BrainUnavailable>? BrainReasonSeen;

    /// <summary>Adds the note for <paramref name="why"/> unless the same reason was shown within the last 60 s. Returns the note, or null when rate-limited.
    /// The note is attached under <paramref name="under"/> (default: the newest line of Vaani); with no such line it is added as its own system note.</summary>
    public TurnViewModel? AddBrainNote(BrainUnavailable why, UiLanguage lang, TurnViewModel? under = null)
    {
        ArgumentNullException.ThrowIfNull(why);
        try { BrainReasonSeen?.Invoke(why); } catch (Exception) { /* a listener must not stop the note */ }
        if (!_brainGate.Allow(why.Code)) return null;
        var note = new TurnViewModel(TurnKind.Reply, BrainNoteText.Note(why, lang), null, false, _now(), isSystemNote: true) { NoteReasonCode = why.Code };
        note.SetNoteActions(BrainNoteActions(note, why, lang));
        TurnViewModel? host;
        lock (_turnsGate) host = under ?? (Turns.Count > 0 && !Turns[^1].IsUser && !Turns[^1].IsSystemNote ? Turns[^1] : null);
        if (host is not null) host.AttachedNote = note; else AddTurn(note);
        return note;
    }

    /// <summary>Adds a system note with buttons (the one-time brain question uses it).</summary>
    public TurnViewModel AddSystemNote(string text, string? reasonCode, params NoteActionViewModel[] actions)
    {
        var note = new TurnViewModel(TurnKind.Reply, text, null, false, _now(), isSystemNote: true) { NoteReasonCode = reasonCode };
        note.SetNoteActions(actions);
        AddTurn(note);
        return note;
    }

    private NoteActionViewModel[] BrainNoteActions(TurnViewModel note, BrainUnavailable why, UiLanguage lang)
    {
        var a = BrainActions;
        if (a is null) return Array.Empty<NoteActionViewModel>();
        string L(string key) => UiText.Get(key, lang);
        return why.Class == BrainReasonClass.Unknown
            ? new[] { new NoteActionViewModel("diagnostics", L("brain.btn.diagnostics"), () => { a.OpenSettings(); note.NoteStatus = L("brain.status.opened_settings"); }, primary: true) }
            : new[] { new NoteActionViewModel("settings", L("brain.btn.settings"), () => { a.OpenSettings(); note.NoteStatus = L("brain.status.opened_settings"); }, primary: true) };
    }

    private async void OnUndo(TurnViewModel turn)
    {
        if (turn.UndoToken is null) return;
        var r = await _port.UndoAsync(turn.UndoToken, CancellationToken.None).ConfigureAwait(false);
        _post(() =>
        {
            if (r.IsAvailable) turn.CanUndo = false; else StatusLine = r.UnavailableReason;
        });
    }

    // QA 2026-12-17 TC-VOX-01/04: a second click while the first was still starting (STT re-check, device open) saw "Off" and started a SECOND listen, so the mic never switched off.
    // Clicks are now served one after the other; the second one sees the real state and stops.
    private readonly SemaphoreSlim _micGate = new(1, 1);

    private async Task ToggleMicAsync()
    {
        await _micGate.WaitAsync().ConfigureAwait(false);
        try { await ToggleMicCoreAsync().ConfigureAwait(false); }
        finally { _micGate.Release(); }
    }

    private async Task ToggleMicCoreAsync()
    {
        if (Mic.State == MicState.Listening)
        {
            _post(() => Mic.Stop());   // the caption follows the person's click at once; the engine stops right after
            await _voice.StopListeningAsync(CancellationToken.None).ConfigureAwait(false);
            return;
        }
        // Preflight: when the microphone path itself is fine but speech-to-text cannot work, do not enter Listening (it would listen for nothing).
        // A blocked mic re-checks first (the person may have installed the model since).
        if (_voice.Availability.IsAvailable)
        {
            var stt = Mic.CanListen ? _voice.SpeechToTextAvailability : await _voice.RecheckSpeechToTextAsync(CancellationToken.None).ConfigureAwait(false);
            Mic.ApplyPreflight(stt);
            if (!stt.IsAvailable)
            {
                StatusLine = Mic.CannotListenReason;
                OnVoiceFault(new VoiceFaultNotice("SttNotInstalled", stt.UnavailableReason, true, _now()));
                return;
            }
        }
        var r = await _voice.StartListeningAsync(CancellationToken.None).ConfigureAwait(false);
        _post(() =>
        {
            if (r.IsAvailable) { if (Mic.State == MicState.Heard) Mic.Stop(); Mic.StartListening(); StatusLine = ""; _pressedAwaitingSpeech = true; }
            else { Mic.MarkUnavailable(r); StatusLine = r.UnavailableReason; }
        });
    }
}
