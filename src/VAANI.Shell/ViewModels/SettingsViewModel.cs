using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

/// <summary>One engine line in the Speech section: its name and "ready" or the runtime's own reason.</summary>
public sealed record EngineRowViewModel(string Id, bool Available, string Reason)
{
    public string Label => UiText.Get(Id switch
    {
        "speech_to_text" => "settings.speech.engine.stt",
        "text_to_speech" => "settings.speech.engine.tts",
        _ => "settings.speech.engine.mic",
    });
    public string State => Available ? UiText.Get("settings.speech.engine.ready") : UiText.Format("settings.speech.engine.na", Reason);
}

/// <summary>One choice in the display-language box.</summary>
public sealed record UiLanguageOption(UiLanguage Value, string Label);

public sealed class SettingsViewModel : ObservableBase, IDisposable
{
    private readonly ISettingsPort _port;
    private readonly Action<Action> _post;
    private readonly Action<UiLanguage> _applyUiLanguage;
    private UserLanguage _lang = UserLanguage.Hinglish;
    private UiLanguage _uiLang;
    private bool _level3, _loading, _minToTray;
    private string _notice = "", _level3Notice = "", _capText = "", _sttPath = "", _embedPath = "", _pathsStatus = "", _capStatus = "", _uiStatus = "", _trayStatus = "";
    private decimal? _cap; private decimal _spent; private bool _detailsKnown;
    private ShellSettings? _lastSaved;          // the last provider / language state the store confirmed (EXD-17: a refused switch goes back to it)
    private SpeechStatus? _speech; private string _speechNote = "";
    // ---- speech section (VX-c) ----
    private readonly IFilePicker? _picker;
    private SttModelStatus? _sttStatus; private string _sttUnknownReason = "";
    private string _storedDevice = "", _selectedDevice = "", _devicesNote = "", _speechSettingStatus = "";
    private IReadOnlyList<string> _deviceNames = Array.Empty<string>();
    private List<InputDeviceInfo?> _deviceItems = new();      // parallel to _deviceNames; null = the default microphone
    private bool _wakeRequired, _testRunning, _testProblem;
    private string _testText = "";
    private Func<string>? _testRender;
    private CancellationTokenSource? _testCts;

    public SettingsViewModel(ISettingsPort port, Action<Action>? post = null, Action<UiLanguage>? applyUiLanguage = null, IFilePicker? filePicker = null,
        Func<VAANI.Diagnostics.IDiagnosticsService?>? diagnostics = null, TimeProvider? time = null, bool watchSupportExpiry = false,
        Func<VAANI.Core.Skills.ISkillLibraryPort?>? skills = null)
    {
        Skills = new SkillsPageViewModel(skills, post);
        _picker = filePicker;
        _port = port; _post = Poster(post);
        Diagnostics = new DiagnosticsSettingsViewModel(diagnostics ?? (() => null), port, post, time: time, watchExpiry: watchSupportExpiry);
        _applyUiLanguage = applyUiLanguage ?? (l => UiText.Language = l);
        _uiLang = UiText.Language;
        Avatar = new AvatarSettingsViewModel(port, post);
        OpenRouter = new OpenRouterSettingsViewModel(port, post);     // FX 2026-12-14 (D)
        News = new NewsFeedsSettingsViewModel(port, post);            // FX 2026-12-14 (E6)
        foreach (var n in port.ProviderNames) Providers.Add(new ProviderSwitchViewModel(n, false, "", OnChanged));
        UiText.LanguageChanged += OnUiLanguageChanged;
        SaveTermsCommand = new RelayCommand(p => { if (p is ProviderSwitchViewModel v) _ = SaveTermsAsync(v); });
        SaveCapCommand = new RelayCommand(() => _ = SaveCapAsync());
        SavePathsCommand = new RelayCommand(() => _ = SavePathsAsync());
        BrowseSttModelCommand = new RelayCommand(() => _ = BrowseSttModelAsync());
        TestSpeechCommand = new RelayCommand(() => _ = TestSpeechAsync(), () => !_testRunning);
        TestVoiceCommand = new RelayCommand(() => _ = TestVoiceAsync(), () => !_voiceTestRunning);
        CheckSttEngineCommand = new RelayCommand(() => _ = RefreshSttEngineStatusAsync(recheck: true));
        OpenMicLabCommand = new RelayCommand(OpenMicLab, () => MicLabPath is not null);
        RebuildDeviceList();
        Page = new SettingsPageViewModel(this, time);
        Page.SimpleChanged += simple => _ = SavePlainAsync(ViewKey, simple ? "simple" : "advanced", s => ViewStatus = s);
    }

    // ---------------- SU 2026-12-14: redesigned page (categories, search, simple/advanced, toasts) + Skills & Plugins ----------------

    /// <summary>"on"/"off" (default off): internet search without asking each time. Same key as VAANI.Wiring.ResearchWebWiring.SettingKey (read per search).</summary>
    public const string WebSearchKey = "research.web.enabled";
    /// <summary>"dark" (default) / "light": the colours of the Settings page.</summary>
    public const string ThemeKey = "ui.theme";
    /// <summary>"simple" (default) / "advanced": which settings the page shows.</summary>
    public const string ViewKey = "ui.settings.view";

    /// <summary>The page model: rail, search, Simple / Advanced, cards, toasts, status chips.</summary>
    public SettingsPageViewModel Page { get; }
    /// <summary>The Skills &amp; Plugins page (empty "not connected" state until the engine is attached).</summary>
    public SkillsPageViewModel Skills { get; }
    /// <summary>FX 2026-12-14 (D): the OpenRouter card (key, model picker, test, brain switch).</summary>
    public OpenRouterSettingsViewModel OpenRouter { get; }
    /// <summary>FX 2026-12-14 (E6): the news feeds and weather city card.</summary>
    public NewsFeedsSettingsViewModel News { get; }

    private bool _web, _light;
    private string _webStatus = "", _themeStatus = "", _viewStatus = "";

    public bool WebSearchEnabled { get => _web; set { if (Set(ref _web, value) && !_loading) _ = SavePlainAsync(WebSearchKey, value ? "on" : "off", s => WebSearchStatus = s); } }
    public string WebSearchStatus { get => _webStatus; private set => Set(ref _webStatus, value); }

    public bool IsLightTheme
    {
        get => _light;
        set { if (!Set(ref _light, value)) return; Raise(nameof(IsDarkTheme)); if (!_loading) _ = SavePlainAsync(ThemeKey, value ? "light" : "dark", s => ThemeStatus = s); }
    }
    public bool IsDarkTheme { get => !_light; set => IsLightTheme = !value; }
    public string ThemeStatus { get => _themeStatus; private set => Set(ref _themeStatus, value); }
    public string ViewStatus { get => _viewStatus; private set => Set(ref _viewStatus, value); }

    private async Task SavePlainAsync(string key, string value, Action<string> status)
    {
        PortResult r;
        try { r = await _port.SaveSettingAsync(key, value, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { r = new PortResult(false, ex.GetType().Name + ": " + ex.Message); }
        _post(() => status(r.IsAvailable ? "" : UiText.Format("settings.saved.fail", r.UnavailableReason)));
    }

    /// <summary>Reads the page's own keys (web search, colours, simple/advanced). A key that cannot be read keeps its default.</summary>
    private async Task LoadPageKeysAsync(CancellationToken ct)
    {
        var web = await SafeRead(WebSearchKey, ct).ConfigureAwait(false);
        var theme = await SafeRead(ThemeKey, ct).ConfigureAwait(false);
        var view = await SafeRead(ViewKey, ct).ConfigureAwait(false);
        _post(() =>
        {
            if (System.Threading.Volatile.Read(ref _disposed) != 0) return;
            var was = _loading; _loading = true;
            try
            {
                if (web is not null) WebSearchEnabled = SettingKeys.ParseOn(web);
                if (theme is not null) IsLightTheme = string.Equals(theme.Trim(), "light", StringComparison.OrdinalIgnoreCase);
            }
            finally { _loading = was; }
            if (view is not null && view.Trim().Length > 0) Page.SeedSimple(!string.Equals(view.Trim(), "advanced", StringComparison.OrdinalIgnoreCase));
            Page.AcceptCurrent();
        });
    }

    private async Task<string?> SafeRead(string key, CancellationToken ct)
    {
        try { var r = await _port.ReadSettingAsync(key, ct).ConfigureAwait(false); return r.IsAvailable ? r.Value ?? "" : null; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
    }

    private string _storedSttPath = "";

    /// <summary>Re-reads the settings Vaani can change herself (language, screen language, voice, speech engine, wake word, web search, the voice address,
    /// the speech model, hosting brain, support mode) and shows what changed with a "changed by Vaani" note. Text a person is typing is only replaced
    /// when the stored value itself changed. Returns false when skipped (a change by the person a moment ago) or nothing could be read.</summary>
    public async Task<bool> RefreshFromStoreAsync(CancellationToken ct = default)
    {
        if (System.Threading.Volatile.Read(ref _disposed) != 0) return false;
        PortResult<ShellSettings> s; PortResult<SettingsDetails> d;
        try { s = await _port.LoadAsync(ct).ConfigureAwait(false); d = await _port.LoadDetailsAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
        var web = await SafeRead(WebSearchKey, ct).ConfigureAwait(false);
        if (!s.IsAvailable && !d.IsAvailable && web is null) return false;
        var applied = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            if (System.Threading.Volatile.Read(ref _disposed) != 0) { applied.TrySetResult(false); return; }
            var ok = Page.RunExternal(() =>
            {
                var was = _loading; _loading = true;
                try
                {
                    if (s is { IsAvailable: true, Value: not null }) { SelectedLanguage = s.Value.Language; Level3Enabled = s.Value.Level3Enabled; foreach (var p in Providers) p.IsOn = s.Value.ProvidersOn.TryGetValue(p.Name, out var on) && on; _lastSaved = s.Value; }
                    if (d is { IsAvailable: true, Value: not null } dv)
                    {
                        var v = dv.Value;
                        if (UiText.Parse(v.UiLanguageCode) is { } ui && ui != _uiLang) { _uiLang = ui; _applyUiLanguage(ui); Raise(nameof(SelectedUiLanguage)); }
                        PiperAvailable = v.PiperAvailable; PiperUnavailableReason = v.PiperUnavailableReason;
                        SetVoiceEngine(string.Equals(v.VoiceEngine, "piper", StringComparison.OrdinalIgnoreCase) && v.PiperAvailable);
                        SetSttEngine(string.Equals(v.SttEngine, "voicemic", StringComparison.OrdinalIgnoreCase));
                        WakeWordRequired = v.WakeWordRequired;
                        _loading = true; try { SpeakTypedReplies = v.SpeakTypedReplies; } finally { _loading = false; }
                        MinimizeToTray = v.MinimizeToTray;
                        if (!string.Equals(v.SttModelPath, _storedSttPath, StringComparison.Ordinal)) { SttModelPath = v.SttModelPath; _storedSttPath = v.SttModelPath; }
                    }
                    if (web is not null) WebSearchEnabled = SettingKeys.ParseOn(web);
                }
                finally { _loading = was; }
                Diagnostics.RefreshSupportMode();
            });
            applied.TrySetResult(ok);
        });
        return await applied.Task.ConfigureAwait(false);
    }

    // ---------------- Mic Lab (the separate microphone test bench, VaaniMicLab.exe next to Vaani.exe) ----------------

    public ICommand OpenMicLabCommand { get; }
    /// <summary>VaaniMicLab.exe next to the app, or null (then the button is hidden).</summary>
    public string? MicLabPath => _micLabPath ??= FindMicLab();
    private string? _micLabPath;
    public bool HasMicLab => MicLabPath is not null;
    private static string? FindMicLab()
    {
        try { var p = Path.Combine(AppContext.BaseDirectory, "VaaniMicLab.exe"); return File.Exists(p) ? p : null; } catch (Exception) { return null; }
    }
    private string _micLabStatus = "";
    public string MicLabStatus { get => _micLabStatus; private set => Set(ref _micLabStatus, value); }
    private void OpenMicLab()
    {
        if (MicLabPath is not { } p) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p) { UseShellExecute = true }); MicLabStatus = ""; }
        catch (Exception ex) { MicLabStatus = UiText.Format("hub.miclab.fail", ex.Message); }
    }

    /// <summary>The avatar items of Settings and About (model, lip-sync timing, quality, reduce motion, loaded model facts).</summary>
    public AvatarSettingsViewModel Avatar { get; }

    /// <summary>The "Diagnostics" section (log folder, support mode, export, health check) and the support-mode chip (DX-c).</summary>
    public DiagnosticsSettingsViewModel Diagnostics { get; }

    public ObservableCollection<ProviderSwitchViewModel> Providers { get; } = new();
    public bool NoProviders => Providers.Count == 0;
    public ObservableCollection<EngineRowViewModel> Engines { get; } = new();
    /// <summary>Exactly three choices (owner decision 2026-12-13): Hinglish (default), Hindi, English. No "Auto".</summary>
    public IReadOnlyList<UserLanguage> LanguageOptions { get; } = UserLanguages.All;
    public IReadOnlyList<UiLanguageOption> UiLanguageOptions { get; } = new[]
    {
        new UiLanguageOption(UiLanguage.English, "English"), new UiLanguageOption(UiLanguage.Hindi, "à¤¹à¤¿à¤¨à¥à¤¦à¥€ (Hindi)"), new UiLanguageOption(UiLanguage.Hinglish, "Hinglish"),
    };

    public ICommand SaveTermsCommand { get; }
    public ICommand SaveCapCommand { get; }
    public ICommand SavePathsCommand { get; }
    public ICommand BrowseSttModelCommand { get; }
    public ICommand TestSpeechCommand { get; }
    public ICommand TestVoiceCommand { get; }
    public ICommand CheckSttEngineCommand { get; }

    // ---- speech recognition engine (Whisper / voicemic) ----
    private bool _sttVoiceMic, _sttStatusProblem;
    private string _sttEngineStatus = "";

    /// <summary>stt.engine = whisper (default): Whisper transcribes the whole sentence after it was spoken.</summary>
    public bool SttEngineWhisper
    {
        get => !_sttVoiceMic;
        set { if (value) SetSttEngine(false); }
    }
    /// <summary>stt.engine = voicemic: the voicemic sidecar transcribes while the user speaks (live text under the stage).</summary>
    public bool SttEngineVoiceMic
    {
        get => _sttVoiceMic;
        set { if (value) SetSttEngine(true); }
    }
    private void SetSttEngine(bool voicemic)
    {
        if (_sttVoiceMic == voicemic) return;
        _sttVoiceMic = voicemic; Raise(nameof(SttEngineWhisper)); Raise(nameof(SttEngineVoiceMic));
        if (!_loading) _ = SaveSttEngineAsync(voicemic);
    }
    /// <summary>The chosen engine's state ("Running (process 1234, model loaded in 120 ms ...)" or the exact reason it cannot run).</summary>
    public string SttEngineStatusText { get => _sttEngineStatus; private set => Set(ref _sttEngineStatus, value); }
    public bool SttEngineStatusIsProblem { get => _sttStatusProblem; private set => Set(ref _sttStatusProblem, value); }

    private async Task SaveSttEngineAsync(bool voicemic)
    {
        var r = await _port.SaveSettingAsync(SettingKeys.SttEngine, voicemic ? "voicemic" : "whisper", CancellationToken.None).ConfigureAwait(false);
        if (!r.IsAvailable) { _post(() => { SttEngineStatusText = UiText.Format("settings.saved.fail", r.UnavailableReason); SttEngineStatusIsProblem = true; }); return; }
        await RefreshSttEngineStatusAsync(recheck: true).ConfigureAwait(false);
    }

    /// <summary>Reads the chosen engine's state from the port (recheck = forget a sticky sidecar fault first).</summary>
    public async Task RefreshSttEngineStatusAsync(bool recheck = false)
    {
        PortResult<SttEngineStatus> r;
        try { r = await _port.GetSttEngineStatusAsync(recheck, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { r = new PortResult<SttEngineStatus>(false, ex.GetType().Name + ": " + ex.Message, null); }
        _post(() =>
        {
            if (!r.IsAvailable || r.Value is null) { SttEngineStatusText = UiText.Format("settings.stt.engine.status.unknown", r.UnavailableReason); SttEngineStatusIsProblem = true; return; }
            SttEngineStatusText = UiText.Format(r.Value.Ready ? "settings.stt.engine.status.ok" : "settings.stt.engine.status.fail", r.Value.Detail);
            SttEngineStatusIsProblem = !r.Value.Ready;
        });
    }

    // ---- one-time question: use the live speech engine (voicemic) the installer set up? ----
    private bool _voiceMicQuestion;

    /// <summary>True while the question "Use the live speech engine (voicemic) for the microphone? [Yes] [Not now]" is open. It is offered once
    /// (stt.voicemic.offered = yes), only while stt.engine was never set and the voicemic venv, model and engine library are installed.
    /// Nothing changes until the person presses Yes.</summary>
    public bool ShowVoiceMicQuestion { get => _voiceMicQuestion; private set => Set(ref _voiceMicQuestion, value); }
    /// <summary>Raised once when the question is offered (the chat shows it as a note with the two buttons).</summary>
    public event Action? VoiceMicQuestionRaised;

    /// <summary>At app start: offers the question when stt.engine is unset, it was never offered and voicemic is installed. Returns true when offered.
    /// Every read that fails means "do not ask" (never a guess).</summary>
    public async Task<bool> OfferVoiceMicQuestionAsync(CancellationToken ct = default)
    {
        try
        {
            if (ShowVoiceMicQuestion) return false;
            var engine = await _port.ReadSettingAsync(SettingKeys.SttEngine, ct).ConfigureAwait(false);
            if (!engine.IsAvailable || !string.IsNullOrWhiteSpace(engine.Value)) return false;
            var offered = await _port.ReadSettingAsync(SettingKeys.SttVoiceMicOffered, ct).ConfigureAwait(false);
            if (!offered.IsAvailable || SettingKeys.ParseOn(offered.Value)) return false;
            var installed = await _port.IsVoiceMicInstalledAsync(ct).ConfigureAwait(false);
            if (!installed.IsAvailable || !installed.Value) return false;
            var mark = await _port.SaveSettingAsync(SettingKeys.SttVoiceMicOffered, "yes", ct).ConfigureAwait(false);
            if (!mark.IsAvailable) return false;   // cannot remember that it was asked: do not ask at every start
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
        var raised = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            ShowVoiceMicQuestion = true;
            try { VoiceMicQuestionRaised?.Invoke(); } catch (Exception) { /* the property is still set */ }
            raised.TrySetResult(true);
        });
        return await raised.Task.ConfigureAwait(false);
    }

    /// <summary>Yes = stt.engine = voicemic, then the existing "Check engine" (recheck); returns the engine line to show (or the save failure).
    /// Not now = nothing changes (Whisper stays) and null is returned. Either way the question closes for good.</summary>
    public async Task<string?> AnswerVoiceMicQuestionAsync(bool yes)
    {
        var wasOpen = false;
        var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() => { wasOpen = ShowVoiceMicQuestion; ShowVoiceMicQuestion = false; closed.TrySetResult(true); });
        await closed.Task.ConfigureAwait(false);
        if (!wasOpen || !yes) return null;
        var r = await _port.SaveSettingAsync(SettingKeys.SttEngine, "voicemic", CancellationToken.None).ConfigureAwait(false);
        if (!r.IsAvailable)
        {
            var why = UiText.Format("settings.saved.fail", r.UnavailableReason);
            _post(() => { SttEngineStatusText = why; SttEngineStatusIsProblem = true; });
            return why;
        }
        var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            _sttVoiceMic = true; Raise(nameof(SttEngineWhisper)); Raise(nameof(SttEngineVoiceMic));   // already saved above: no second save
            shown.TrySetResult(true);
        });
        await shown.Task.ConfigureAwait(false);
        await RefreshSttEngineStatusAsync(recheck: true).ConfigureAwait(false);
        var text = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() => text.TrySetResult(SttEngineStatusText));   // same queue as the refresh's post: FIFO
        return await text.Task.ConfigureAwait(false);
    }

    // ---- voice engine (Windows voice / Piper voice) ----
    private bool _voicePiper, _voiceTestRunning, _voiceTestProblem, _piperAvailable;
    private string _voiceStatus = "", _voiceTestText = "", _piperReason = "";
    private Func<string>? _voiceTestRender;

    /// <summary>voice.engine = windows (default): the Windows voices speak.</summary>
    public bool VoiceEngineWindows
    {
        get => !_voicePiper;
        set { if (value) SetVoiceEngine(false); }
    }
    /// <summary>voice.engine = piper: the optional Piper Hindi female voice speaks (only offered while piper.exe and the voice model are installed).</summary>
    public bool VoiceEnginePiper
    {
        get => _voicePiper;
        set { if (value) SetVoiceEngine(true); }
    }
    /// <summary>True when piper.exe and the voice model were found (see docs/VOICES.md); the Piper choice is only enabled then.</summary>
    public bool PiperAvailable { get => _piperAvailable; private set { if (Set(ref _piperAvailable, value)) Raise(nameof(PiperNotInstalled)); } }
    public bool PiperNotInstalled => !_piperAvailable;
    /// <summary>Why Piper is not offered ("not installed ..."), empty when it is available.</summary>
    public string PiperUnavailableReason { get => _piperReason; private set => Set(ref _piperReason, value ?? ""); }
    private void SetVoiceEngine(bool piper)
    {
        if (_voicePiper == piper) return;
        _voicePiper = piper; Raise(nameof(VoiceEngineWindows)); Raise(nameof(VoiceEnginePiper));
        if (!_loading) _ = SaveVoiceEngineAsync(piper);
    }
    /// <summary>Save result of the engine choice (empty when nothing to say).</summary>
    public string VoiceEngineStatus { get => _voiceStatus; private set => Set(ref _voiceStatus, value); }
    public bool VoiceTestIsRunning { get => _voiceTestRunning; private set { if (Set(ref _voiceTestRunning, value)) (TestVoiceCommand as RelayCommand)?.RaiseCanExecuteChanged(); } }
    /// <summary>"Spoken by: Windows voice. First sound after 640 ms" or the exact reason it was not spoken.</summary>
    public string VoiceTestResultText { get => _voiceTestText; private set => Set(ref _voiceTestText, value); }
    public bool VoiceTestIsProblem { get => _voiceTestProblem; private set => Set(ref _voiceTestProblem, value); }

    private async Task SaveVoiceEngineAsync(bool piper)
    {
        var r = await _port.SaveSettingAsync(SettingKeys.VoiceEngine, piper ? "piper" : "windows", CancellationToken.None).ConfigureAwait(false);
        _post(() => VoiceEngineStatus = r.IsAvailable ? "" : UiText.Format("settings.saved.fail", r.UnavailableReason));
    }

    /// <summary>Speaks a short line with the chosen engine; the result line names the engine and the measured first-audio time, or the exact reason.</summary>
    public async Task TestVoiceAsync()
    {
        if (_voiceTestRunning) return;
        VoiceTestIsRunning = true; ShowVoiceTest(() => UiText.Get("settings.voice.test.running"), false);
        PortResult<VoiceTestOutcome> r;
        try { r = await _port.TestVoiceAsync(UiText.Get("settings.voice.test.line"), UiText.Language switch { UiLanguage.Hindi => UserLanguage.Hindi, UiLanguage.Hinglish => UserLanguage.Hinglish, _ => UserLanguage.English }, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { r = new PortResult<VoiceTestOutcome>(false, ex.GetType().Name + ": " + ex.Message, null); }
        _post(() =>
        {
            VoiceTestIsRunning = false;
            if (!r.IsAvailable || r.Value is null) { var why = r.UnavailableReason; ShowVoiceTest(() => UiText.Format("settings.voice.test.fail", why), true); return; }
            var o = r.Value;
            var engine = o.Engine;
            var first = o.FirstAudioMs?.ToString(CultureInfo.InvariantCulture) ?? "-";
            ShowVoiceTest(() => UiText.Format("settings.voice.test.ok", engine, first, o.TotalMs.ToString(CultureInfo.InvariantCulture)), false);
        });
    }

    private void ShowVoiceTest(Func<string> render, bool problem) { _voiceTestRender = render; VoiceTestResultText = render(); VoiceTestIsProblem = problem; }

    /// <summary>The reply-language override (Auto / English / Hindi / Hinglish); shared with the language chip.</summary>
    public UserLanguage SelectedLanguage { get => _lang; set { if (!Enum.IsDefined(value)) value = UserLanguage.Hinglish; if (Set(ref _lang, value)) OnChanged(); } }

    /// <summary>The language of the menus and labels. Applies at once (UiText) and is stored as ui.language.</summary>
    public UiLanguage SelectedUiLanguage
    {
        get => _uiLang;
        set
        {
            if (!Set(ref _uiLang, value)) return;
            _applyUiLanguage(value);
            if (!_loading) _ = SaveUiLanguageAsync(value);
        }
    }

    /// <summary>ui.minimizeToTray (default off): closing the window hides it to the tray. Read live by the close policy.</summary>
    public bool MinimizeToTray
    {
        get => _minToTray;
        set { if (Set(ref _minToTray, value) && !_loading) _ = SaveMinimizeToTrayAsync(value); }
    }
    /// <summary>Sets the value read from the store at startup (before the runtime exists) without writing it back.</summary>
    public void SeedMinimizeToTray(bool on)
    {
        var was = _loading; _loading = true;
        try { MinimizeToTray = on; } finally { _loading = was; }
    }
    public string MinimizeToTrayStatus { get => _trayStatus; private set => Set(ref _trayStatus, value); }

    public bool Level3Enabled { get => _level3; set { if (Set(ref _level3, value)) OnLevel3Changed(); } }
    public string Level3Notice { get => _level3Notice; private set => Set(ref _level3Notice, value); }

    public string AboutText => UiText.Get("settings.about.text");
    public string InterimAvatarLabel => UiText.Get("settings.about.interim");
    public string AvatarCapabilityText => UiText.Get("settings.avatar.capability");
    public string UnavailableNotice { get => _notice; private set => Set(ref _notice, value); }
    public string UiLanguageStatus { get => _uiStatus; private set => Set(ref _uiStatus, value); }
    public event Action? Changed;

    // ---- monthly cap / spend ----
    public string MonthlyCapText { get => _capText; set => Set(ref _capText, value ?? ""); }
    public string CapStatus { get => _capStatus; private set => Set(ref _capStatus, value); }
    public string CapSummary => !_detailsKnown ? "" : _cap is null ? UiText.Get("settings.cap.none") : UiText.Format("settings.cap.value", Money(_cap.Value));
    public string SpendSummary => !_detailsKnown ? "" : UiText.Format("settings.cap.spent", Money(_spent));
    private static string Money(decimal d) => d.ToString("0.00", CultureInfo.InvariantCulture);

    // ---- speech / models ----
    public string SttModelPath { get => _sttPath; set => Set(ref _sttPath, value ?? ""); }
    public string EmbeddingsModelPath { get => _embedPath; set => Set(ref _embedPath, value ?? ""); }
    public string PathsStatus { get => _pathsStatus; private set => Set(ref _pathsStatus, value); }
    public string SpeechStatusNote { get => _speechNote; private set => Set(ref _speechNote, value); }
    public string VoicesText => _speech is null ? "" : _speech.Voices.Count > 0 ? string.Join(", ", _speech.Voices) : UiText.Get("settings.speech.voices.none");

    /// <summary>Raised on the UI thread after stt.model.path was saved and re-checked: the shell re-reads the mic preflight (MainViewModel.RecheckSpeech).</summary>
    public event Action? SpeechModelSaved;

    /// <summary>The model line: installed / missing / invalid / runtime missing, with the exact reason of the check (never a guess).</summary>
    public string SttModelStatusText => _sttStatus is null
        ? UiText.Format("settings.speech.model.unknown", string.IsNullOrWhiteSpace(_sttUnknownReason) ? "-" : _sttUnknownReason)
        : _sttStatus.Kind switch
        {
            SttModelKind.Installed => UiText.Format("settings.speech.model.installed", string.IsNullOrWhiteSpace(_sttStatus.ModelPath) ? "?" : Path.GetFileName(_sttStatus.ModelPath)),
            SttModelKind.NotConfigured or SttModelKind.ModelMissing => UiText.Format("settings.speech.model.missing", Why(_sttStatus)),
            SttModelKind.ModelInvalid => UiText.Format("settings.speech.model.invalid", Why(_sttStatus)),
            SttModelKind.RuntimeMissing or SttModelKind.NoTranscriber => UiText.Format("settings.speech.model.runtime", Why(_sttStatus)),
            _ => UiText.Format("settings.speech.model.unknown", Why(_sttStatus)),
        };
    private static string Why(SttModelStatus s) => string.IsNullOrWhiteSpace(s.Reason) ? s.Kind.ToString() : s.Reason!;
    public bool SttModelIsReady => _sttStatus?.IsReady == true;
    public string SttRecommendedModelText => UiText.Get("settings.speech.model.recommended");

    public IReadOnlyList<string> InputDevices { get => _deviceNames; private set => Set(ref _deviceNames, value); }
    public string SelectedInputDevice
    {
        get => _selectedDevice;
        set
        {
            value ??= "";
            if (!Set(ref _selectedDevice, value)) return;
            if (!_loading) _ = SaveInputDeviceAsync(value);
        }
    }
    public string InputDevicesNote { get => _devicesNote; private set => Set(ref _devicesNote, value); }
    /// <summary>Failure line for the microphone / wake-word choices (empty when they were saved).</summary>
    public string SpeechSettingStatus { get => _speechSettingStatus; private set => Set(ref _speechSettingStatus, value); }

    public bool WakeWordRequired
    {
        get => _wakeRequired;
        set { if (Set(ref _wakeRequired, value) && !_loading) _ = SaveWakeWordAsync(value); }
    }
    public string WakeWordHelpText => UiText.Get("settings.speech.wake.help");

    private bool _speakTyped;
    /// <summary>Owner QA 2026-12-17 (TC-VOX-05): typed replies were never spoken because speak.typedReplies had no switch. This is that switch.</summary>
    public bool SpeakTypedReplies
    {
        get => _speakTyped;
        set { if (Set(ref _speakTyped, value) && !_loading) _ = SaveSpeakTypedAsync(value); }
    }
    private async Task SaveSpeakTypedAsync(bool on)
    {
        var r = await _port.SaveSettingAsync(SettingKeys.SpeakTypedReplies, on ? "on" : "off", CancellationToken.None).ConfigureAwait(false);
        _post(() => SpeechSettingStatus = r.IsAvailable ? "" : UiText.Format("settings.speech.wake.savefail", r.UnavailableReason));
    }

    public bool TestSpeechIsRunning { get => _testRunning; private set { if (Set(ref _testRunning, value)) (TestSpeechCommand as RelayCommand)?.RaiseCanExecuteChanged(); } }
    public string TestSpeechResultText { get => _testText; private set => Set(ref _testText, value); }
    public bool TestSpeechIsProblem { get => _testProblem; private set => Set(ref _testProblem, value); }

    public ShellSettings Snapshot() =>
        new(Providers.ToDictionary(p => p.Name, p => p.IsOn), _lang, _level3);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        _post(() => { Diagnostics.Rebind(); });
        _ = Diagnostics.RestoreSupportModeAsync(ct);
        _ = Skills.RebindAsync();
        await LoadPageKeysAsync(ct).ConfigureAwait(false);
        var r = await _port.LoadAsync(ct).ConfigureAwait(false);
        _post(() =>
        {
            if (System.Threading.Volatile.Read(ref _disposed) != 0) return;     // a finished window never applies a late load to the process
            if (!r.IsAvailable || r.Value is null) { UnavailableNotice = r.UnavailableReason; return; }
            UnavailableNotice = "";
            _lastSaved = r.Value;
            _loading = true;
            try
            {
                foreach (var p in Providers) p.IsOn = r.Value.ProvidersOn.TryGetValue(p.Name, out var on) && on;
                SelectedLanguage = r.Value.Language; Level3Enabled = r.Value.Level3Enabled;
            }
            finally { _loading = false; }
            Changed?.Invoke();
        });

        var d = await _port.LoadDetailsAsync(ct).ConfigureAwait(false);
        var sp = await _port.GetSpeechStatusAsync(ct).ConfigureAwait(false);
        var stt = await _port.GetSttModelStatusAsync(false, ct).ConfigureAwait(false);
        var devs = await _port.ListInputDevicesAsync(ct).ConfigureAwait(false);
        _post(() =>
        {
            if (System.Threading.Volatile.Read(ref _disposed) != 0) return;
            if (d.IsAvailable && d.Value is not null) ApplyDetails(d.Value);
            ApplySpeech(sp);
            ApplySttStatus(stt);
            ApplyDevices(devs);
            Page.AcceptCurrent();      // what the store holds is the new "before": no toast, no "changed by Vaani" for a load
        });
        // FX 2026-12-14 (D, E6): the news feeds and the OpenRouter card are NOT loaded here: each reads the store (and the model list may need the
        // network once a day) only when its card is first shown (EnsureLoaded, called by SettingsPageViewModel), so opening the app starts no
        // background store reads or network calls for cards nobody looks at
    }

    private void ApplyDetails(SettingsDetails d)
    {
        _detailsKnown = true; _cap = d.MonthlyCap; _spent = d.SpentThisMonth;
        _storedSttPath = d.SttModelPath;
        MonthlyCapText = d.MonthlyCap?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
        SttModelPath = d.SttModelPath; EmbeddingsModelPath = d.EmbeddingsModelPath;
        foreach (var pd in d.Providers) Providers.FirstOrDefault(p => p.Name == pd.Name)?.ApplyDetail(pd);
        if (UiText.Parse(d.UiLanguageCode) is { } stored)
        {
            _loading = true;
            try { SelectedUiLanguage = stored; } finally { _loading = false; }
        }
        _loading = true;
        try { MinimizeToTray = d.MinimizeToTray; } finally { _loading = false; }
        Avatar.Seed(d.Avatar);
        _loading = true;
        try { WakeWordRequired = d.WakeWordRequired; SpeakTypedReplies = d.SpeakTypedReplies; } finally { _loading = false; }
        _loading = true;
        try { PiperAvailable = d.PiperAvailable; PiperUnavailableReason = d.PiperUnavailableReason; SetVoiceEngine(string.Equals(d.VoiceEngine, "piper", StringComparison.OrdinalIgnoreCase) && d.PiperAvailable); } finally { _loading = false; }
        _loading = true;
        try { SetSttEngine(string.Equals(d.SttEngine, "voicemic", StringComparison.OrdinalIgnoreCase)); } finally { _loading = false; }
        _ = RefreshSttEngineStatusAsync();
        _storedDevice = d.InputDevice ?? "";
        RebuildDeviceList();
        Raise(nameof(CapSummary)); Raise(nameof(SpendSummary));
    }

    private void ApplySpeech(PortResult<SpeechStatus> r)
    {
        Engines.Clear();
        if (!r.IsAvailable || r.Value is null)
        {
            _speech = null; SpeechStatusNote = UiText.Get("settings.speech.status.unknown");
            Raise(nameof(VoicesText)); return;
        }
        _speech = r.Value; SpeechStatusNote = "";
        foreach (var e in r.Value.Engines) Engines.Add(new EngineRowViewModel(e.Id, e.Available, e.Reason));
        Raise(nameof(VoicesText));
    }

    /// <summary>Stores a provider key. The SecureString is disposed here whatever happens; the status line never contains the key.</summary>
    public async Task SaveProviderKeyAsync(ProviderSwitchViewModel provider, SecureString? key, CancellationToken ct = default)
    {
        using (key)
        {
            if (key is null || key.Length == 0) { provider.KeyStatus = UiText.Get("settings.provider.key.empty"); return; }
            var r = await _port.SaveProviderKeyAsync(provider.Name, key, ct).ConfigureAwait(false);
            _post(() =>
            {
                if (r.IsAvailable) { provider.MarkKeySaved(); provider.KeyStatus = UiText.Get("settings.provider.key.saved"); }
                else provider.KeyStatus = UiText.Format("settings.secret.fail", r.UnavailableReason);
            });
        }
    }

    public async Task SaveTermsAsync(ProviderSwitchViewModel p)
    {
        if (!ProviderSwitchViewModel.IsValidModelId(p.Model)) { p.TermsStatus = UiText.Get("settings.provider.model.bad"); return; }   // EXD-18
        if (!p.TryReadTerms(out var terms)) { p.TermsStatus = UiText.Get("settings.provider.terms.bad"); return; }
        var r = await _port.SaveProviderTermsAsync(terms, CancellationToken.None).ConfigureAwait(false);
        var d = r.IsAvailable ? await _port.LoadDetailsAsync(CancellationToken.None).ConfigureAwait(false) : null;
        _post(() =>
        {
            p.TermsStatus = r.IsAvailable ? UiText.Get("settings.provider.terms.saved") : UiText.Format("settings.saved.fail", r.UnavailableReason);
            if (d is { IsAvailable: true, Value: not null }) ApplyDetails(d.Value);
        });
    }

    public async Task SaveCapAsync()
    {
        if (!ProviderSwitchViewModel.TryDec(_capText, out var cap)) { CapStatus = UiText.Get("settings.cap.bad"); return; }
        var r = await _port.SaveMonthlyCapAsync(cap, CancellationToken.None).ConfigureAwait(false);
        var d = r.IsAvailable ? await _port.LoadDetailsAsync(CancellationToken.None).ConfigureAwait(false) : null;
        _post(() =>
        {
            CapStatus = r.IsAvailable ? UiText.Get("settings.cap.saved") : UiText.Format("settings.saved.fail", r.UnavailableReason);
            if (d is { IsAvailable: true, Value: not null }) ApplyDetails(d.Value);
        });
    }

    /// <summary>Saves stt.model.path and embeddings.model.path. A non-empty path must exist as a file; an empty one clears the setting.</summary>
    public async Task SavePathsAsync()
    {
        foreach (var path in new[] { _sttPath.Trim(), _embedPath.Trim() })
            if (path.Length > 0 && !File.Exists(path)) { PathsStatus = UiText.Format("settings.speech.path.bad", path); return; }
        var a = await _port.SaveSettingAsync(SettingKeys.SttModelPath, _sttPath.Trim(), CancellationToken.None).ConfigureAwait(false);
        var b = a.IsAvailable ? await _port.SaveSettingAsync(SettingKeys.EmbeddingsModelPath, _embedPath.Trim(), CancellationToken.None).ConfigureAwait(false) : a;
        var savedPath = _sttPath.Trim();
        _post(() => { PathsStatus = b.IsAvailable ? UiText.Get("settings.speech.path.saved") : UiText.Format("settings.saved.fail", b.UnavailableReason); if (b.IsAvailable) _storedSttPath = savedPath; });
        if (!b.IsAvailable) return;
        // the path changed: ask the engine again (file, header, native runtime), show the answer and let the shell refresh the mic
        var stt = await _port.GetSttModelStatusAsync(true, CancellationToken.None).ConfigureAwait(false);
        _post(() => { ApplySttStatus(stt); SpeechModelSaved?.Invoke(); });
    }

    private void ApplySttStatus(PortResult<SttModelStatus> r)
    {
        if (r.IsAvailable && r.Value is not null) { _sttStatus = r.Value; _sttUnknownReason = ""; }
        else { _sttStatus = null; _sttUnknownReason = r.UnavailableReason; }
        Raise(nameof(SttModelStatusText)); Raise(nameof(SttModelIsReady));
    }

    private async Task BrowseSttModelAsync()
    {
        string? chosen;
        try
        {
            var picker = _picker ?? new VAANI.Shell.Composition.WpfFilePicker();
            chosen = picker.PickFile(UiText.Get("settings.speech.model.filter"), _sttPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PathsStatus = UiText.Format("settings.speech.model.pickfail", ex.GetType().Name + ": " + ex.Message); return;
        }
        if (string.IsNullOrWhiteSpace(chosen)) return;      // cancelled: nothing changes
        SttModelPath = chosen!;
        await SavePathsAsync().ConfigureAwait(false);
    }

    // ---- microphone list ----
    private void ApplyDevices(PortResult<IReadOnlyList<InputDeviceInfo>> r)
    {
        if (!r.IsAvailable || r.Value is null)
        {
            _deviceItems = new(); InputDevicesNote = UiText.Format("settings.speech.device.readfail", r.UnavailableReason);
        }
        else
        {
            _deviceItems = r.Value.Select(x => (InputDeviceInfo?)x).ToList();
            InputDevicesNote = r.Value.Count == 0 ? UiText.Get("settings.speech.device.none") : "";
        }
        RebuildDeviceList();
    }

    /// <summary>"Default microphone" first, then the system's devices; a stored device that is no longer listed is shown as such (never silently replaced).</summary>
    private void RebuildDeviceList()
    {
        var def = UiText.Get("settings.speech.device.default");
        var names = new List<string> { def }; var items = new List<InputDeviceInfo?> { null };
        foreach (var d in _deviceItems) { var n = names.Contains(d!.Name) ? $"{d.Name} ({d.Index})" : d.Name; names.Add(n); items.Add(d); }
        var sel = def;
        if (int.TryParse(_storedDevice, out var idx) && idx >= 0)
        {
            var at = items.FindIndex(i => i is not null && i.Index == idx);
            if (at >= 0) sel = names[at];
            else { sel = UiText.Format("settings.speech.device.notfound", idx); names.Add(sel); items.Add(new InputDeviceInfo(idx, sel)); }
        }
        _allDeviceItems = items;
        var was = _loading; _loading = true;
        try { InputDevices = names; SelectedInputDevice = sel; } finally { _loading = was; }
    }
    private List<InputDeviceInfo?> _allDeviceItems = new() { null };

    private int? SelectedDeviceIndex()
    {
        var i = _deviceNames.ToList().IndexOf(_selectedDevice);
        return i >= 0 && i < _allDeviceItems.Count ? _allDeviceItems[i]?.Index : null;
    }

    private async Task SaveInputDeviceAsync(string choice)
    {
        var idx = SelectedDeviceIndex();
        var value = idx is null ? "" : idx.Value.ToString(CultureInfo.InvariantCulture);
        var r = await _port.SaveSettingAsync(SettingKeys.InputDevice, value, CancellationToken.None).ConfigureAwait(false);
        _post(() =>
        {
            SpeechSettingStatus = r.IsAvailable ? "" : UiText.Format("settings.speech.device.savefail", r.UnavailableReason);
            if (r.IsAvailable) _storedDevice = value;
        });
    }

    private async Task SaveWakeWordAsync(bool on)
    {
        var r = await _port.SaveSettingAsync(SettingKeys.WakeWordRequired, on ? "on" : "off", CancellationToken.None).ConfigureAwait(false);
        _post(() => SpeechSettingStatus = r.IsAvailable ? "" : UiText.Format("settings.speech.wake.savefail", r.UnavailableReason));
    }

    // ---- test speech ----
    /// <summary>Length of the test recording.</summary>
    public static readonly TimeSpan TestDuration = TimeSpan.FromSeconds(3);

    /// <summary>Records 3 s from the chosen microphone and transcribes them locally. The result line is the heard text or the exact typed failure.</summary>
    public async Task TestSpeechAsync()
    {
        if (_testRunning) return;
        var cts = new CancellationTokenSource(); _testCts = cts;
        TestSpeechIsRunning = true; ShowTest(() => UiText.Get("settings.speech.test.recording"), false);
        PortResult<SpeechTestOutcome> r;
        try { r = await _port.TestSpeechAsync(SelectedDeviceIndex(), TestDuration, cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { _post(() => { TestSpeechIsRunning = false; ShowTest(() => "", false); }); return; }
        catch (Exception ex) { r = new PortResult<SpeechTestOutcome>(false, ex.GetType().Name + ": " + ex.Message, null); }
        _post(() =>
        {
            TestSpeechIsRunning = false;
            if (!r.IsAvailable || r.Value is null) { var why = r.UnavailableReason; ShowTest(() => UiText.Format("settings.speech.test.fail", why), true); return; }
            var o = r.Value;
            switch (o.Kind)
            {
                case SpeechHeardKind.Heard: ShowTest(() => UiText.Format("settings.speech.test.heard", o.Text), false); break;
                case SpeechHeardKind.LowConfidence:
                    ShowTest(() => UiText.Format("settings.speech.test.low", o.Text, o.Confidence.ToString("0.00", CultureInfo.InvariantCulture)), true); break;
                default: ShowTest(() => UiText.Get("settings.speech.test.nospeech"), true); break;
            }
        });
    }

    private void ShowTest(Func<string> render, bool problem) { _testRender = render; TestSpeechResultText = render(); TestSpeechIsProblem = problem; }

    public static string UiLanguageCode(UiLanguage l) => l switch { UiLanguage.Hindi => "hi", UiLanguage.Hinglish => "hinglish", _ => "en" };

    private async Task SaveUiLanguageAsync(UiLanguage l)
    {
        var r = await _port.SaveSettingAsync(SettingKeys.UiLanguage, UiLanguageCode(l), CancellationToken.None).ConfigureAwait(false);
        _post(() => UiLanguageStatus = r.IsAvailable ? "" : UiText.Format("settings.saved.fail", r.UnavailableReason));
    }

    private async Task SaveMinimizeToTrayAsync(bool on)
    {
        var r = await _port.SaveSettingAsync(SettingKeys.MinimizeToTray, on ? "on" : "off", CancellationToken.None).ConfigureAwait(false);
        _post(() => MinimizeToTrayStatus = r.IsAvailable ? "" : UiText.Format("settings.saved.fail", r.UnavailableReason));
    }

    private int _disposed;
    /// <summary>Unsubscribes from the static UiText.LanguageChanged so a finished view-model is never touched again.</summary>
    public void Dispose()
    {
        if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0) { UiText.LanguageChanged -= OnUiLanguageChanged; try { _testCts?.Cancel(); } catch (ObjectDisposedException) { } Avatar.Dispose(); Diagnostics.Dispose(); Page.Dispose(); Skills.Dispose(); }
    }

    private void OnUiLanguageChanged()
    {
        if (System.Threading.Volatile.Read(ref _disposed) != 0) return;
        _post(OnUiLanguageChangedCore);
    }

    private void OnUiLanguageChangedCore()
    {
        if (_testRender is not null) TestSpeechResultText = _testRender();
        if (_voiceTestRender is not null) VoiceTestResultText = _voiceTestRender();
        if (_sttEngineStatus.Length > 0) _ = RefreshSttEngineStatusAsync();
        RebuildDeviceList();
        foreach (var n in new[] { nameof(SttModelStatusText), nameof(SttRecommendedModelText), nameof(WakeWordHelpText) }) Raise(n);
        foreach (var n in new[] { nameof(AboutText), nameof(InterimAvatarLabel), nameof(AvatarCapabilityText), nameof(CapSummary), nameof(SpendSummary), nameof(VoicesText) }) Raise(n);
        foreach (var p in Providers) p.RefreshLanguage();
        Skills.RefreshTexts();
        foreach (var e in Engines.ToList()) { var i = Engines.IndexOf(e); Engines[i] = new EngineRowViewModel(e.Id, e.Available, e.Reason); }
        if (UiText.Language != _uiLang) { _uiLang = UiText.Language; Raise(nameof(SelectedUiLanguage)); }
    }

    private async void OnChanged()
    {
        if (_loading) return;
        Changed?.Invoke();
        var snapshot = Snapshot();
        PortResult r;
        try { r = await _port.SaveAsync(snapshot, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { r = new PortResult(false, ex.GetType().Name + ": " + ex.Message); }
        _post(() =>
        {
            if (System.Threading.Volatile.Read(ref _disposed) != 0) return;
            UnavailableNotice = r.IsAvailable ? "" : UiText.Format("settings.saved.fail", r.UnavailableReason);
            if (r.IsAvailable) _lastSaved = snapshot; else RevertToLastSaved();
        });
    }

    /// <summary>EXD-17: a change the store refused is not shown as if it had worked. The switches (and the reply language) go back to what the store holds;
    /// with nothing known yet every provider goes back to OFF, the safe default.</summary>
    private void RevertToLastSaved()
    {
        var was = _loading; _loading = true;
        try
        {
            foreach (var p in Providers) p.IsOn = _lastSaved is not null && _lastSaved.ProvidersOn.TryGetValue(p.Name, out var on) && on;
            if (_lastSaved is not null) SelectedLanguage = _lastSaved.Language;
        }
        finally { _loading = was; }
        Changed?.Invoke();
    }

    private async void OnLevel3Changed()
    {
        if (_loading) return;
        Changed?.Invoke();
        var saved = await _port.SaveAsync(Snapshot(), CancellationToken.None).ConfigureAwait(false);
        var r = await _port.SetLevel3Async(_level3, CancellationToken.None).ConfigureAwait(false);
        _post(() =>
        {
            UnavailableNotice = saved.IsAvailable ? "" : UiText.Format("settings.saved.fail", saved.UnavailableReason);
            Level3Notice = r.IsAvailable ? "" : UiText.Format("settings.level3.failed", r.UnavailableReason);
        });
    }
}
