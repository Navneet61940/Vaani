using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

public sealed class MainViewModel : ObservableBase, IDisposable, IVaaniSettingsNavigator
{
    public static readonly string[] Sections = { "Talk", "Research", "Screen", "Memory", "Brains", "Settings" };

    private readonly IStatusPort _status;
    private readonly IVoicePort _voice;
    private readonly IAvatarHostPort? _avatar;
    private readonly Action<Action> _post;
    private string _section = "Talk", _caption = "", _lensText = "", _notice = "";
    private bool _firstRun, _lens, _speaking, _presenceCollapsed, _runtimeListening;
    private string _sampleBadge = "";
    private AvatarState _presence = AvatarState.Idle;
    // ---- layout state (UX-b): rail collapse, work drawer, stage subtitle ----
    private bool _railCollapsed, _workPinned, _workDismissed;
    private int _runningWork;
    private string _latestReply = "";

    public MainViewModel(IConversationPort conversation, IWorkPort work, IStatusPort status, IVoicePort voice,
        ISettingsPort settings, IAvatarHostPort? avatar = null, bool showFirstRun = false,
        Action<Action>? post = null, Func<DateTimeOffset>? now = null, IMemoryNotesPort? memoryNotes = null, TimeProvider? time = null,
        Func<VAANI.Diagnostics.IDiagnosticsService?>? diagnostics = null)
    {
        _status = status; _voice = voice; _avatar = avatar; _post = Poster(post); _firstRun = showFirstRun;
        Language = new LanguageChipViewModel();
        Mic = new MicViewModel(time);
        UiText.LanguageChanged += OnUiLanguageChanged;     // the mic button text follows the display language (EXD-14); unsubscribed in Dispose
        Conversation = new ConversationViewModel(conversation, voice, Mic, Language, post, now, time);
        WorkTray = new WorkTrayViewModel(work, post);
        StopAllCommand = new RelayCommand(() => _ = StopAllAsync());
        Ribbon = new RibbonViewModel(status, StopAllCommand, post, () => Language.Override switch
        {
            UserLanguage.Hindi => UiLanguage.Hindi,
            UserLanguage.Hinglish => UiLanguage.Hinglish,
            UserLanguage.English => UiLanguage.English,
            _ => UiText.Language,
        });
        Settings = new SettingsViewModel(settings, post, diagnostics: diagnostics, watchSupportExpiry: diagnostics is not null);
        Settings.SpeechModelSaved += () => _ = RecheckSpeechAsync();   // VX-c: a saved model path re-reads the mic preflight
        Settings.Avatar.Attach(avatar?.ModelControl);   // AV-d: Settings/About show and change the loaded avatar model
        WireBrainReasons();
        Settings.VoiceMicQuestionRaised += () => _post(AddVoiceMicQuestionNote);

        NavigateCommand = new RelayCommand(p => Navigate(p as string));
        ToggleScreenLensCommand = new RelayCommand(() => ScreenLensOn = !ScreenLensOn);
        DismissFirstRunCommand = new RelayCommand(() => ShowFirstRun = false);
        TogglePresenceCommand = new RelayCommand(() => IsPresenceCollapsed = !IsPresenceCollapsed);
        Research = new ResearchViewModel(WorkTray);
        Memory = new MemoryViewModel(Conversation, memoryNotes, post);
        Brains = new BrainsViewModel(settings, post);

        // Settings language and the chip are one value: the person's language setting (Hinglish / Hindi / English, default Hinglish; no Auto).
        Settings.Changed += () => { if (Language.Override != Settings.SelectedLanguage) Language.SetOverride(Settings.SelectedLanguage); };
        Language.OverrideChanged += l => { if (Settings.SelectedLanguage != l) Settings.SelectedLanguage = l; };
        // QA TC-LANG-01 (owner 2026-12-17): clicking the chip also switches the menus and labels (applied at once, stored as ui.language)
        Language.UserChose += l => { var ui = ChipToUi(l); if (Settings.SelectedUiLanguage != ui) Settings.SelectedUiLanguage = ui; };

        Mic.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MicViewModel.State)) RecomputePresence(); };
        Conversation.BusyChanged += RecomputePresence;
        WorkTray.ActivityChanged += RecomputePresence;

        ToggleRailCommand = new RelayCommand(() => IsRailCollapsed = !IsRailCollapsed);
        ToggleWorkDrawerCommand = new RelayCommand(ToggleWorkDrawer);
        WorkTray.ActivityChanged += RecomputeWorkDrawer;
        WorkTray.Rows.CollectionChanged += (_, _) => RecomputeWorkDrawer();
        Conversation.Turns.CollectionChanged += (_, _) => RecomputeLatestReply();
        RecomputeWorkDrawer(); RecomputeLatestReply();

        voice.PartialHeard += t => _post(() => LiveCaption = t);
        voice.FinalHeard += t =>
        {
            _post(() => LiveCaption = "");
            if (voice.EngineRunsVoiceTurns) Conversation.OnVoiceHeardHandled(t); else _ = Conversation.OnVoiceHeard(t);
        };

        if (avatar is not null && !avatar.IsRendererAttached)
            AvatarNotice = "not available yet: the avatar renderer is not attached";
        avatar?.SetNotice(AvatarNotice);
    }

    // ---------------------------------------------------------------- why no brain answered (note, chip) ----------------------------------------------------------------

    private void WireBrainReasons()
    {
        Conversation.BrainActions = new BrainActions(this);
        // the ribbon chip names the reason class while no brain answers ("brain: not answering (timeout)")
        Conversation.BrainReasonSeen += r => Ribbon.SetBrainReason(() => BrainNoteText.Chip(r));
    }

    // ---------------------------------------------------------------- one-time "use the live speech engine (voicemic)?" ----------------------------------------------------------------

    private TurnViewModel? _voiceMicNote;

    /// <summary>The installer set voicemic up and stt.engine was never chosen: ONE note in the chat with [Yes] [Not now]. Nothing changes without Yes.</summary>
    private void AddVoiceMicQuestionNote()
    {
        if (!Settings.ShowVoiceMicQuestion || _voiceMicNote is not null) return;
        var lang = UiText.Language;
        TurnViewModel? note = null;
        note = Conversation.AddSystemNote(UiText.Get("voicemic.question.text", lang), "voicemic_question",
            new NoteActionViewModel("yes", UiText.Get("voicemic.btn.yes", lang), () => _ = AnswerVoiceMicFromChatAsync(note!, true, lang), primary: true),
            new NoteActionViewModel("not_now", UiText.Get("voicemic.btn.notnow", lang), () => _ = AnswerVoiceMicFromChatAsync(note!, false, lang)));
        _voiceMicNote = note;
    }

    private async Task AnswerVoiceMicFromChatAsync(TurnViewModel note, bool yes, UiLanguage lang)
    {
        note.SetNoteActions();   // one click: the buttons go away at once
        string? status;
        try { status = await Settings.AnswerVoiceMicQuestionAsync(yes).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { status = ex.GetType().Name; }
        _post(() => note.NoteStatus = !yes ? UiText.Get("voicemic.status.stays_whisper", lang) : UiText.Format("voicemic.status.chosen", lang, status ?? ""));
        if (yes) await RecheckSpeechAsync().ConfigureAwait(false);   // the mic label follows the new engine
    }

    /// <summary>The note buttons over the existing Settings view-models (never a silent change).</summary>
    private sealed class BrainActions : IBrainNoteActions
    {
        private readonly MainViewModel _m;
        public BrainActions(MainViewModel m) => _m = m;
        public void OpenSettings() => _m.Navigate("Brains");
    }

    public void Dispose()
    {
        UiText.LanguageChanged -= OnUiLanguageChanged;
        Settings.Dispose();
    }

    private void OnUiLanguageChanged() => _post(Mic.RefreshLanguage);

    public static UiLanguage ChipToUi(UserLanguage l) => l switch { UserLanguage.Hindi => UiLanguage.Hindi, UserLanguage.English => UiLanguage.English, _ => UiLanguage.Hinglish };

    public ConversationViewModel Conversation { get; }
    public WorkTrayViewModel WorkTray { get; }
    public RibbonViewModel Ribbon { get; }
    public SettingsViewModel Settings { get; }
    public MicViewModel Mic { get; }
    public LanguageChipViewModel Language { get; }
    public ResearchViewModel Research { get; }
    public MemoryViewModel Memory { get; }
    public BrainsViewModel Brains { get; }

    public RelayCommand NavigateCommand { get; }
    public RelayCommand StopAllCommand { get; }
    public RelayCommand ToggleScreenLensCommand { get; }
    public RelayCommand DismissFirstRunCommand { get; }
    /// <summary>Collapse/expand the presence zone (button and Ctrl+Shift+P).</summary>
    public RelayCommand TogglePresenceCommand { get; }

    /// <summary>Collapse/expand the left rail (icons only when collapsed). The window layout may also set it at narrow widths.</summary>
    public RelayCommand ToggleRailCommand { get; }
    /// <summary>Pins the work drawer open, or closes it (see <see cref="IsWorkDrawerOpen"/>).</summary>
    public RelayCommand ToggleWorkDrawerCommand { get; }

    public string CurrentSection { get => _section; private set => Set(ref _section, value); }
    public bool ShowFirstRun { get => _firstRun; set => Set(ref _firstRun, value); }
    public AvatarState PresenceState { get => _presence; private set => Set(ref _presence, value); }
    public string LiveCaption { get => _caption; private set => Set(ref _caption, value); }
    public bool ScreenLensOn { get => _lens; set { if (Set(ref _lens, value)) ScreenLensToggled?.Invoke(value); } }
    public string ScreenLensLastExplanation { get => _lensText; set => Set(ref _lensText, value); }
    public string AvatarNotice { get => _notice; private set => Set(ref _notice, value); }
    public event Action<bool>? ScreenLensToggled;

    /// <summary>
    /// PRESENCE COLLAPSE CONTRACT (for the avatar host / renderer): true while the presence zone is shrunk to an orb.
    /// The window then sets the presence visual's Visibility to Collapsed, so a renderer can stop drawing frames either by
    /// watching this property / <see cref="PresenceCollapsedChanged"/> or by observing UIElement.IsVisibleChanged on its visual.
    /// Not persisted yet (starts expanded every launch).
    /// </summary>
    public bool IsPresenceCollapsed
    {
        get => _presenceCollapsed;
        set { if (Set(ref _presenceCollapsed, value)) PresenceCollapsedChanged?.Invoke(value); }
    }
    public event Action<bool>? PresenceCollapsedChanged;

    /// <summary>True while the left rail shows icons only. Not persisted (starts expanded; the layout may collapse it at narrow widths).</summary>
    public bool IsRailCollapsed { get => _railCollapsed; set => Set(ref _railCollapsed, value); }

    /// <summary>The user pinned the work drawer open (Work button in the rail). Independent of running jobs.</summary>
    public bool IsWorkDrawerPinned { get => _workPinned; private set { if (Set(ref _workPinned, value)) RaiseOpen(); } }

    /// <summary>Number of work rows that are not finished. Shown as the badge on the rail's Work button.</summary>
    public int RunningWorkCount { get => _runningWork; private set => Set(ref _runningWork, value); }

    /// <summary>
    /// WORK DRAWER CONTRACT: open = pinned OR (at least one job running AND the user has not dismissed the drawer for the current work).
    /// Toggle while closed: pin it (and clear any dismissal). Toggle while open: unpin it, and when jobs are still running remember a dismissal so it
    /// stays closed. The dismissal is cleared when MORE jobs are running than before (new work started) or when nothing runs any more.
    /// Finished rows alone never open the drawer; they are visible when the user pins it.
    /// </summary>
    public bool IsWorkDrawerOpen => _workPinned || (_runningWork > 0 && !_workDismissed);

    /// <summary>The text of the newest Vaani reply turn (TurnKind.Reply, not the user's own), or "" when there is none. The stage subtitle.</summary>
    public string LatestReply { get => _latestReply; private set => Set(ref _latestReply, value); }

    private void ToggleWorkDrawer()
    {
        if (IsWorkDrawerOpen) { _workDismissed = _runningWork > 0; IsWorkDrawerPinned = false; RaiseOpen(); }
        else { _workDismissed = false; IsWorkDrawerPinned = true; RaiseOpen(); }
    }

    private void RecomputeWorkDrawer()
    {
        var running = WorkTray.Rows.Count(r => !r.IsFinished);
        if (running > _runningWork || running == 0) _workDismissed = false;
        RunningWorkCount = running;
        RaiseOpen();
    }

    private bool _lastOpen;
    private void RaiseOpen()
    {
        var open = IsWorkDrawerOpen;
        if (open == _lastOpen && _openRaisedOnce) return;
        _lastOpen = open; _openRaisedOnce = true;
        Raise(nameof(IsWorkDrawerOpen));
    }
    private bool _openRaisedOnce;

    private void RecomputeLatestReply()
    {
        var newest = Conversation.Turns.LastOrDefault(t => t.Kind == TurnKind.Reply && !t.IsUser && !t.IsSystemNote);
        LatestReply = newest?.Text ?? "";
    }

    /// <summary>Non-empty only in screenshot self-test mode: a visible "sample data" label so a PNG is never mistaken for live data.</summary>
    public string SampleBadge { get => _sampleBadge; set => Set(ref _sampleBadge, value); }

    /// <summary>FX 2026-12-14 (E2): Vaani opens one of her own Settings pages for the person ("Mic ki settings khol do" -> Listen &amp; talk). Must run on the
    /// UI thread. True only when the Settings section with that category is really shown now; an unknown category opens nothing.</summary>
    public bool OpenSettingsCategory(string categoryId)
    {
        if (!SettingsCatalog.Categories.Any(c => c.Id == categoryId)) return false;
        Navigate("Settings");
        Settings.Page.Navigate(categoryId);
        return CurrentSection == "Settings" && Settings.Page.Category == categoryId;
    }

    /// <summary>Unknown section names are ignored (no guessing).</summary>
    public void Navigate(string? section)
    {
        var match = Sections.FirstOrDefault(s => string.Equals(s, section, StringComparison.Ordinal));
        if (match is not null) CurrentSection = match;
    }

    /// <summary>The App layer tells the shell when speech output starts/stops.</summary>
    public void SetSpeaking(bool speaking) { _speaking = speaking; RecomputePresence(); }

    /// <summary>The runtime tells the shell it is listening (hands-free or push-to-talk started elsewhere), so the avatar shows it.</summary>
    public void SetRuntimeListening(bool listening) { if (_runtimeListening == listening) return; _runtimeListening = listening; RecomputePresence(); }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await Settings.LoadAsync(ct).ConfigureAwait(false);
        try { await Settings.OfferVoiceMicQuestionAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* never asked: nothing changes */ }
        await Ribbon.RefreshAsync(ct).ConfigureAwait(false);
        await WorkTray.RefreshAsync(ct).ConfigureAwait(false);
        await Memory.RefreshAsync(ct).ConfigureAwait(false);
        await Brains.LoadAsync(ct).ConfigureAwait(false);
        await RefreshVoiceAvailabilityAsync().ConfigureAwait(false);
    }

    /// <summary>Re-reads whether speech input is available (the runtime can finish starting after the window opened) and updates the mic label.</summary>
    public Task RefreshVoiceAvailabilityAsync()
    {
        _post(() =>
        {
            var a = _voice.Availability; Mic.MarkUnavailable(a);
            if (a.IsAvailable) Mic.ApplyPreflight(_voice.SpeechToTextAvailability);
        });
        return Task.CompletedTask;
    }

    /// <summary>Re-reads whether speech-to-text is installed (Settings calls it after the model path was saved; also when the window comes back to the front).</summary>
    public void RecheckSpeech()
    {
        var stt = _voice.RecheckSpeechToText();
        _post(() => Mic.ApplyPreflight(stt));
    }

    /// <summary>Same as <see cref="RecheckSpeech"/>, but waits until the saved settings are read, so a model path saved a moment ago is seen by this very call (no second click).</summary>
    public async Task RecheckSpeechAsync()
    {
        PortResult stt;
        try { stt = await _voice.RecheckSpeechToTextAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { stt = new PortResult(false, "the speech-to-text check failed - " + RuntimeText.Describe(ex)); }
        _post(() => Mic.ApplyPreflight(stt));
    }

    /// <summary>
    /// The window gained or lost the foreground (the View calls this from Activated / Deactivated / StateChanged / tray hide-show).
    /// The voice loop needs it: when the window is not focused or is in the tray the wake word is always required.
    /// </summary>
    public void OnWindowActiveChanged(bool active)
    {
        _voice.SetWindowActive(active);
        if (active && !Mic.CanListen) _ = RecheckSpeechAsync();
    }

    /// <summary>Esc: stops the speech (runtime and engine) and clears the speaking state at once.</summary>
    public async Task StopSpeechAsync()
    {
        try { await _voice.StopSpeakingAsync(CancellationToken.None).ConfigureAwait(false); }
        finally { _post(() => SetSpeaking(false)); }
    }

    /// <summary>
    /// E-stop first (nothing new starts), then stop every job, then stop speech. A status port that already stops work, speech and listening
    /// itself (the runtime adapter) is not asked twice. The result is shown in words in the ribbon: what stopped here, whether the server side was reached.
    /// </summary>
    public async Task StopAllAsync()
    {
        EStopOutcome outcome;
        try { outcome = await _status.EmergencyStopAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { outcome = new EStopOutcome(false, "The stop order failed (" + ex.GetType().Name + "): nothing is confirmed stopped.", ""); }
        if (!_status.StopCoversWorkAndSpeech)
        {
            await WorkTray.StopAllAsync().ConfigureAwait(false);
            await _voice.StopSpeakingAsync(CancellationToken.None).ConfigureAwait(false);
        }
        _post(() => { _speaking = false; _runtimeListening = false; if (Mic.State == MicState.Listening) Mic.Stop(); RecomputePresence(); });
        Ribbon.ShowStopOutcome(outcome);
        await Ribbon.RefreshAsync().ConfigureAwait(false);
        await WorkTray.RefreshAsync().ConfigureAwait(false);
    }

    private void RecomputePresence()
    {
        var s = _speaking ? AvatarState.Speaking
            : Mic.State == MicState.Listening || _runtimeListening ? AvatarState.Listening
            : Conversation.IsBusy ? AvatarState.Thinking
            : WorkTray.HasActive ? AvatarState.Working
            : AvatarState.Idle;
        PresenceState = s;
        _avatar?.Push(s);
    }
}
