// SU 2026-12-14 (owner: "make setting UI easy and attractive"): the page model behind the redesigned Settings - a left rail of friendly categories,
// a search box that finds a setting by name or plain words in Hinglish / Hindi / English, a Simple / Advanced switch, one card per setting with a
// one-line explanation, the current value, a "what this does" tip, reset-to-default, an undo toast after every instant change, status chips with
// "test it" / "fix it", and a "changed by Vaani" note when Vaani changed a setting herself. Every setting keeps its old key and service: the cards
// only read and write the existing SettingsViewModel properties (and through them the same ISettingsPort calls as before).
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Input;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

/// <summary>One rail category (Home, Basic, Brain, Listen, Look, Skills, Privacy, Support).</summary>
public sealed record SettingsCategoryDef(string Id, string IconKey);

/// <summary>One setting card: its id, rail category, whether Simple view shows it, and the store key it writes (null = several / none).</summary>
public sealed record SettingDef(string Id, string Category, bool Simple, string? StoreKey);

/// <summary>The fixed catalogue of categories and setting cards. Texts live in UiTextSettingsHub.cs under hub.cat.* / hub.s.*.</summary>
public static class SettingsCatalog
{
    public const string Home = "home", Basic = "basic", Brain = "brain", Listen = "listen", Look = "look", Skills = "skills", Privacy = "privacy", Support = "support";

    public static readonly IReadOnlyList<SettingsCategoryDef> Categories = new SettingsCategoryDef[]
    {
        new(Home, "Hub.Icon.Home"), new(Basic, "Icon.Globe"), new(Brain, "Icon.Brain"), new(Listen, "Icon.Mic"), new(Look, "Hub.Icon.Palette"),
        new(Skills, "Hub.Icon.Puzzle"), new(Privacy, "Icon.Shield"), new(Support, "Hub.Icon.Help"),
    };

    public static readonly IReadOnlyList<SettingDef> Settings = new SettingDef[]
    {
        new("reply_language", Basic, true, SettingKeys.ReplyLanguage),
        new("ui_language", Basic, true, SettingKeys.UiLanguage),
        new("voice_engine", Basic, true, SettingKeys.VoiceEngine),
        new("web_search", Brain, true, SettingsViewModel.WebSearchKey),
        new("openrouter", Brain, true, "gateway.provider.openrouter.model"),     // FX 2026-12-14 (D)
        new("news_feeds", Brain, false, VAANI.Wiring.Research.PublicDataLookup.FeedsSettingKey),   // FX 2026-12-14 (E6)
        new("providers", Brain, false, null),
        new("budget", Brain, false, null),
        new("mic", Listen, true, SettingKeys.InputDevice),
        new("wake_word", Listen, true, SettingKeys.WakeWordRequired),
        new("stt_engine", Listen, false, SettingKeys.SttEngine),
        new("speech_models", Listen, false, SettingKeys.SttModelPath),
        new("speech_status", Listen, false, null),
        new("theme", Look, true, SettingsViewModel.ThemeKey),
        new("avatar_style", Look, true, SettingKeys.AvatarStyle),
        new("avatar_look", Look, true, SettingKeys.AvatarLook),
        new("avatar_framing", Look, true, SettingKeys.AvatarFraming),
        new("avatar_quality", Look, false, SettingKeys.AvatarHologramQuality),
        new("reduce_motion", Look, true, SettingKeys.AvatarReduceMotion),
        new("tray", Look, true, SettingKeys.MinimizeToTray),
        new("avatar_chooser", Look, true, SettingKeys.AvatarModelPath),   // owner 2026-12-15: the avatar chooser
        new("avatar_model", Look, false, SettingKeys.AvatarModelPath),
        new("lipsync", Look, false, SettingKeys.AvatarLipSyncLatencyMs),
        new("skills_library", Skills, true, null),
        new("level3", Privacy, true, "permissions.level3"),
        new("skills_safety", Privacy, false, null),
        new("support_mode", Support, true, VAANI.Diagnostics.SupportMode.SettingKey),
        new("diagnostics", Support, false, null),
        new("about", Support, true, null),
    };

    public static SettingDef Find(string id) => Settings.First(s => s.Id == id);
}

/// <summary>One setting card as the view sees it.</summary>
public sealed class SettingEntryViewModel : ObservableBase
{
    private bool _visible = true, _tipOpen, _byVaani;
    private string? _haystack;
    internal string? Known;
    internal (string Old, DateTimeOffset At)? Fresh;

    internal SettingEntryViewModel(SettingDef def, Func<string>? snapshot, Action<string>? restore, Func<string?>? defaultValue, Func<string>? display,
        Func<object, string, bool>? watches)
    {
        Def = def; Snapshot = snapshot; Restore = restore; DefaultValue = defaultValue; Display = display; Watches = watches ?? ((_, _) => false);
        ToggleTipCommand = new RelayCommand(() => TipOpen = !TipOpen);
        ResetCommand = new RelayCommand(() => ResetRequested?.Invoke(this), () => CanReset);
    }

    public SettingDef Def { get; }
    public string Id => Def.Id;
    internal Func<string>? Snapshot { get; }
    internal Action<string>? Restore { get; }
    internal Func<string?>? DefaultValue { get; }
    internal Func<string>? Display { get; }
    internal Func<object, string, bool> Watches { get; }
    internal event Action<SettingEntryViewModel>? ResetRequested;

    public string Title => UiText.Get("hub.s." + Id + ".title");
    public string Help => UiText.Get("hub.s." + Id + ".help");
    public string Tip => UiText.Get("hub.s." + Id + ".tip");
    public string ValueText { get { try { return Display?.Invoke() ?? ""; } catch (Exception) { return ""; } } }
    public bool HasValue => ValueText.Length > 0;
    public bool IsSimple => Def.Simple;
    public bool IsVisible { get => _visible; internal set => Set(ref _visible, value); }
    public bool TipOpen { get => _tipOpen; set => Set(ref _tipOpen, value); }
    public bool ChangedByVaani { get => _byVaani; internal set { if (Set(ref _byVaani, value)) Raise(nameof(ChangedByVaaniText)); } }
    public string ChangedByVaaniText => _byVaani ? UiText.Get("hub.changedByVaani") : "";
    public bool Resettable => DefaultValue is not null && Snapshot is not null && Restore is not null;
    public bool CanReset
    {
        get
        {
            if (!Resettable) return false;
            try { var d = DefaultValue!(); return d is not null && !string.Equals(Snapshot!(), d, StringComparison.Ordinal); } catch (Exception) { return false; }
        }
    }
    public ICommand ResetCommand { get; }
    public ICommand ToggleTipCommand { get; }
    public string ResetLabel => UiText.Format("hub.reset.label", Title);
    public string TipLabel => UiText.Format("hub.tip.label", Title);
    public string CardAutomationId => "SettingCard_" + Id;
    public string ResetAutomationId => "Reset_" + Id;
    public string TipAutomationId => "Tip_" + Id;

    /// <summary>All three languages of the title, help, tip and the extra plain words, plus the category name: the search box matches any of them.</summary>
    internal string Haystack => _haystack ??= SettingsSearch.Normalize(string.Join(" ",
        new[] { "title", "help", "tip", "kw" }.SelectMany(p => AllLanguages("hub.s." + Id + "." + p))
            .Append(Id.Replace('_', ' '))));

    internal static IEnumerable<string> AllLanguages(string key) =>
        new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish }.Select(l => UiText.Has(key) ? UiText.Get(key, l) : "");

    internal void RefreshTexts()
    {
        foreach (var n in new[] { nameof(Title), nameof(Help), nameof(Tip), nameof(ResetLabel), nameof(TipLabel), nameof(ChangedByVaaniText) }) Raise(n);
        RefreshValue();
    }

    internal void RefreshValue() { Raise(nameof(ValueText)); Raise(nameof(HasValue)); Raise(nameof(CanReset)); (ResetCommand as RelayCommand)?.RaiseCanExecuteChanged(); }
}

/// <summary>Indexer for XAML: {Binding Page.E[reply_language]}.</summary>
public sealed class SettingEntryIndex
{
    private readonly Dictionary<string, SettingEntryViewModel> _map;
    internal SettingEntryIndex(IEnumerable<SettingEntryViewModel> entries) => _map = entries.ToDictionary(e => e.Id);
    public SettingEntryViewModel this[string id] => _map[id];
    public IEnumerable<SettingEntryViewModel> All => _map.Values;
}

/// <summary>Indexer for XAML: {Binding Page.Section[brain]} = the category header is shown (Home or search, and it has a visible card).</summary>
public sealed class SettingsSectionIndex : INotifyPropertyChanged
{
    private readonly Dictionary<string, bool> _map = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool this[string id] => _map.TryGetValue(id, out var v) && v;
    internal void Set(IReadOnlyDictionary<string, bool> values)
    {
        _map.Clear(); foreach (var kv in values) _map[kv.Key] = kv.Value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }
    /// <summary>The header text of a category in the current language (also bindable by id).</summary>
    public static string Title(string id) => UiText.Get("hub.cat." + id);
}

public sealed class SettingsCategoryViewModel : ObservableBase
{
    private bool _selected;
    private readonly Action<SettingsCategoryViewModel> _onSelected;
    internal SettingsCategoryViewModel(SettingsCategoryDef def, Action<SettingsCategoryViewModel> onSelected) { Def = def; _onSelected = onSelected; }
    public SettingsCategoryDef Def { get; }
    public string Id => Def.Id;
    public string IconKey => Def.IconKey;
    public string Title => UiText.Get("hub.cat." + Id);
    public string Help => UiText.Get("hub.cat." + Id + ".help");
    public string AutomationId => "SettingsCategory_" + Id;
    /// <summary>Two-way with the rail RadioButton: a click, the keyboard or UI Automation "Select" checks it and that navigates (like the main rail).</summary>
    public bool IsSelected { get => _selected; set { if (Set(ref _selected, value) && value) _onSelected(this); } }
    internal void SetSelectedQuietly(bool v) { if (_selected == v) return; _selected = v; Raise(nameof(IsSelected)); }
    internal void RefreshTexts() { Raise(nameof(Title)); Raise(nameof(Help)); }
}

/// <summary>One status chip (brain, mic, voice): OK or "needs attention", with a one-click action where one exists today.</summary>
public sealed class StatusChipViewModel : ObservableBase
{
    private bool _ok; private string _text = "", _action = ""; private ICommand? _command;
    internal StatusChipViewModel(string id) { Id = id; }
    public string Id { get; }
    public string Title => UiText.Get("hub.chip." + Id);
    public bool IsOk { get => _ok; internal set { if (Set(ref _ok, value)) { Raise(nameof(Tone)); Raise(nameof(StateText)); } } }
    public string StateText => UiText.Get(_ok ? "hub.chip.ok" : "hub.chip.attention");
    public string Tone => _ok ? StatusTone.Ok : StatusTone.Warn;
    public string Text { get => _text; internal set => Set(ref _text, value); }
    public string ActionText { get => _action; internal set { if (Set(ref _action, value)) Raise(nameof(HasAction)); } }
    public bool HasAction => _action.Length > 0 && _command is not null;
    public ICommand? ActionCommand { get => _command; internal set { if (Set(ref _command, value)) Raise(nameof(HasAction)); } }
    public string AutomationId => "StatusChip_" + Id;
    public string ActionAutomationId => "StatusChipAction_" + Id;
    public string ActionLabel => Title + ": " + _action;
    internal void RefreshTexts() { Raise(nameof(Title)); Raise(nameof(ActionLabel)); Raise(nameof(StateText)); }
}

public sealed class SettingsPageViewModel : ObservableBase, IDisposable
{
    public static readonly TimeSpan ToastLife = TimeSpan.FromSeconds(7);
    /// <summary>A store refresh never overrides what the person changed in the last few seconds (the save may still be on its way).</summary>
    public static readonly TimeSpan UserEditQuiet = TimeSpan.FromSeconds(4);
    /// <summary>A control's "value pushed" note belongs to a change made at most this long before it.</summary>
    private static readonly TimeSpan FreshWindow = TimeSpan.FromSeconds(2);

    private readonly SettingsViewModel _s;
    private readonly TimeProvider _time;
    private readonly List<SettingEntryViewModel> _entries = new();
    private string _category = SettingsCatalog.Home, _search = "", _toastText = "";
    private bool _simple = true, _toastVisible, _toastCanUndo, _disposed, _external;
    private int _quiet;
    private (SettingEntryViewModel Entry, string Old)? _toastUndo;
    private DateTimeOffset _toastAt, _lastUserEdit = DateTimeOffset.MinValue;

    public SettingsPageViewModel(SettingsViewModel settings, TimeProvider? time = null)
    {
        _s = settings ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? TimeProvider.System;
        foreach (var c in SettingsCatalog.Categories) Categories.Add(new SettingsCategoryViewModel(c, OnCategorySelected));
        Categories[0].SetSelectedQuietly(true);
        BuildEntries();
        E = new SettingEntryIndex(_entries);
        foreach (var e in _entries) { e.Known = Snap(e); e.ResetRequested += OnResetRequested; }
        foreach (var id in new[] { "brain", "mic", "voice" }) Chips.Add(new StatusChipViewModel(id));
        UndoCommand = new RelayCommand(Undo, () => _toastCanUndo);
        DismissToastCommand = new RelayCommand(() => ToastVisible = false);
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
        NavigateCommand = new RelayCommand(p => { if (p is string id) Navigate(id); });
        ShowAdvancedCommand = new RelayCommand(() => IsSimple = false);
        Subscribe();
        ApplyFilter();
        RefreshChips();
    }

    public ObservableCollection<SettingsCategoryViewModel> Categories { get; } = new();
    public ObservableCollection<StatusChipViewModel> Chips { get; } = new();
    public SettingEntryIndex E { get; }
    public SettingsSectionIndex Section { get; } = new();
    public IReadOnlyList<SettingEntryViewModel> Entries => _entries;

    public ICommand UndoCommand { get; }
    public ICommand DismissToastCommand { get; }
    public ICommand ClearSearchCommand { get; }
    public ICommand NavigateCommand { get; }
    public ICommand ShowAdvancedCommand { get; }

    /// <summary>Raised when the Simple / Advanced choice changed by the person (the settings view-model stores it as ui.settings.view).</summary>
    public event Action<bool>? SimpleChanged;

    // ---------------- navigation, search, simple / advanced ----------------

    public string Category
    {
        get => _category;
        set
        {
            if (!SettingsCatalog.Categories.Any(c => c.Id == value)) value = SettingsCatalog.Home;
            if (!Set(ref _category, value)) return;
            foreach (var c in Categories) c.SetSelectedQuietly(c.Id == value);
            ApplyFilter();
        }
    }

    public void Navigate(string category) { if (_search.Length > 0) SearchText = ""; Category = category; }

    private void OnCategorySelected(SettingsCategoryViewModel c) => Navigate(c.Id);

    public string SearchText
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) { Raise(nameof(IsSearching)); Raise(nameof(HasSearchText)); ApplyFilter(); } }
    }
    public bool IsSearching => SettingsSearch.Words(_search).Count > 0;
    public bool HasSearchText => _search.Length > 0;

    /// <summary>Simple (default) shows only the few settings most people need; Advanced shows every setting. A search always looks at every setting.</summary>
    public bool IsSimple
    {
        get => _simple;
        set
        {
            if (!Set(ref _simple, value)) return;
            Raise(nameof(IsAdvanced)); ApplyFilter();
            if (_quiet == 0) SimpleChanged?.Invoke(value);
        }
    }
    public bool IsAdvanced { get => !_simple; set => IsSimple = !value; }

    /// <summary>Sets the stored Simple / Advanced choice without writing it back.</summary>
    public void SeedSimple(bool simple) { _quiet++; try { IsSimple = simple; } finally { _quiet--; } }

    /// <summary>Every setting card at once (Advanced, Home, no search) without storing the choice: screenshots and view tests that look at all cards.</summary>
    public void ShowAll() { _quiet++; try { SearchText = ""; IsSimple = false; Category = SettingsCatalog.Home; } finally { _quiet--; } }

    public bool ShowSkillsPage => _category == SettingsCatalog.Skills && !IsSearching;
    public bool ShowSettingsList => !ShowSkillsPage;
    public bool ShowChips => _category == SettingsCatalog.Home && !IsSearching;
    public bool ShowSimpleHint => _simple && !IsSearching && !ShowSkillsPage;
    public bool NoResults { get; private set; }
    public int VisibleCount { get; private set; }
    public string ResultsText => IsSearching ? UiText.Format(VisibleCount == 1 ? "hub.search.one" : "hub.search.many", VisibleCount) : "";
    public string NoResultsText => UiText.Format("hub.search.none", _search.Trim());
    public string PageTitle => IsSearching ? UiText.Get("hub.search.title") : _category == SettingsCatalog.Home ? UiText.Get("settings.title") : UiText.Get("hub.cat." + _category);
    public string PageHelp => IsSearching ? ResultsText : UiText.Get("hub.cat." + _category + ".help");

    private void ApplyFilter()
    {
        var words = SettingsSearch.Words(_search);
        var searching = words.Count > 0;
        var sections = SettingsCatalog.Categories.ToDictionary(c => c.Id, _ => false);
        var count = 0;
        foreach (var e in _entries)
        {
            bool show;
            if (searching) show = SettingsSearch.Matches(e.Haystack, words);                 // search: every setting, Simple or not
            else
            {
                var inPage = _category == SettingsCatalog.Home || e.Def.Category == _category;
                show = inPage && (!_simple || e.Def.Simple);
            }
            e.IsVisible = show;
            if (show) { count++; sections[e.Def.Category] = true; }
        }
        // category headers inside the list: only when the list mixes categories (Home, search)
        var mixed = searching || _category == SettingsCatalog.Home;
        Section.Set(sections.ToDictionary(kv => kv.Key, kv => mixed && kv.Value));
        VisibleCount = count;
        if (_entries.FirstOrDefault(e => e.Id == "news_feeds") is { IsVisible: true }) _s.News.EnsureLoaded();   // FX 2026-12-14: read only when shown
        if (_entries.FirstOrDefault(e => e.Id == "openrouter") is { IsVisible: true }) _s.OpenRouter.EnsureLoaded();
        NoResults = count == 0 && !ShowSkillsPage;
        foreach (var n in new[] { nameof(NoResults), nameof(VisibleCount), nameof(ResultsText), nameof(NoResultsText), nameof(PageTitle), nameof(PageHelp),
                     nameof(ShowSkillsPage), nameof(ShowSettingsList), nameof(ShowChips), nameof(ShowSimpleHint) }) Raise(n);
    }

    // ---------------- toast + undo ----------------

    public string ToastText { get => _toastText; private set => Set(ref _toastText, value); }
    public bool ToastVisible { get => _toastVisible; private set => Set(ref _toastVisible, value); }
    public bool ToastCanUndo { get => _toastCanUndo; private set { if (Set(ref _toastCanUndo, value)) (UndoCommand as RelayCommand)?.RaiseCanExecuteChanged(); } }
    public string UndoText => UiText.Get("hub.toast.undo");
    public string DismissText => UiText.Get("hub.toast.dismiss");

    private void ShowToast(string text, (SettingEntryViewModel, string)? undo)
    {
        _toastUndo = undo; ToastText = text; ToastCanUndo = undo is not null; ToastVisible = true; _toastAt = _time.GetUtcNow();
    }

    /// <summary>Hides the toast once it is older than <see cref="ToastLife"/> (the view ticks this once a second).</summary>
    public void Tick()
    {
        if (_toastVisible && _time.GetUtcNow() - _toastAt >= ToastLife) ToastVisible = false;
    }

    private void Undo()
    {
        if (_toastUndo is not { } u) return;
        _toastUndo = null; ToastCanUndo = false;
        RunQuiet(() => u.Entry.Restore!(u.Old));
        u.Entry.Known = Snap(u.Entry); u.Entry.Fresh = null; u.Entry.RefreshValue();
        ShowToast(UiText.Format("hub.toast.undone", u.Entry.Title), null);
        _lastUserEdit = _time.GetUtcNow();
    }

    private void OnResetRequested(SettingEntryViewModel e)
    {
        if (!e.CanReset) return;
        var old = Snap(e)!;
        var d = e.DefaultValue!()!;
        RunQuiet(() => e.Restore!(d));
        e.Known = Snap(e); e.Fresh = null; e.ChangedByVaani = false; e.RefreshValue();
        ShowToast(UiText.Format("hub.toast.reset", e.Title), (e, old));
        _lastUserEdit = _time.GetUtcNow();
    }

    /// <summary>The view calls this after a control pushed a value into a view-model property (Binding.SourceUpdated: a click, typing, the keyboard or
    /// UI Automation - never a value the program set). The card that watches that property shows the "changed - undo?" toast.</summary>
    public void NoteUserEdit(object source, string property)
    {
        if (_disposed || source is null || string.IsNullOrEmpty(property)) return;
        _lastUserEdit = _time.GetUtcNow();
        Reconcile();
        foreach (var e in _entries)
        {
            if (!e.Watches(source, property)) continue;
            e.ChangedByVaani = false;
            if (e.Fresh is { } f && _time.GetUtcNow() - f.At <= FreshWindow && e.Restore is not null) { ShowToast(UiText.Format("hub.toast.changed", e.Title), (e, f.Old)); e.Fresh = null; }
        }
    }

    private void RunQuiet(Action a) { _quiet++; try { a(); } finally { _quiet--; } }

    private static string? Snap(SettingEntryViewModel e) { try { return e.Snapshot?.Invoke(); } catch (Exception) { return null; } }

    /// <summary>Compares every card with what it showed before. A change made from outside (load, Vaani, a refused save going back) is taken in
    /// silently - from <see cref="RunExternal"/> it also marks the card "changed by Vaani"; a change the person made waits for <see cref="NoteUserEdit"/>.</summary>
    private void Reconcile()
    {
        if (_disposed) return;
        foreach (var e in _entries)
        {
            var now = Snap(e);
            if (now is null || now == e.Known) continue;
            var old = e.Known;
            e.Known = now;
            if (_external) { e.ChangedByVaani = true; e.Fresh = null; }
            else if (_quiet == 0 && old is not null) e.Fresh = (old, _time.GetUtcNow());
            // a value that went back to what the toast offers to restore (a refused save) closes the toast
            if (_toastUndo is { } u && ReferenceEquals(u.Entry, e) && u.Old == now) { _toastUndo = null; ToastCanUndo = false; ToastVisible = false; }
        }
        foreach (var e in _entries) e.RefreshValue();
        RefreshChips();
    }

    /// <summary>Applies values read back from the store; every card whose value changed this way shows "changed by Vaani".
    /// Skipped while the person changed something a moment ago (that save may still be on its way).</summary>
    internal bool RunExternal(Action apply)
    {
        if (_time.GetUtcNow() - _lastUserEdit < UserEditQuiet) return false;
        Reconcile();
        _external = true;
        try { apply(); Reconcile(); } finally { _external = false; }
        return true;
    }

    /// <summary>Takes the current values as the new "before" without toasts (after a load).</summary>
    internal void AcceptCurrent() { foreach (var e in _entries) { e.Known = Snap(e); e.Fresh = null; } foreach (var e in _entries) e.RefreshValue(); RefreshChips(); }

    // ---------------- status chips ----------------

    private void RefreshChips()
    {
        if (Chips.Count == 0) return;
        var brainOk = _s.Providers.Any(p => p.IsOn && p.KeySaved) || (_s.OpenRouter.KeySaved && _s.OpenRouter.BrainOn);
        Chip("brain", brainOk, brainOk ? "hub.chip.brain.ok" : "hub.chip.brain.attention", "hub.action.fix", new RelayCommand(() => Navigate(SettingsCatalog.Brain)));

        var mic = _s.Engines.FirstOrDefault(e => e.Id == "microphone");
        var micOk = _s.SttModelIsReady && (mic is null || mic.Available);
        Chip("mic", micOk, micOk ? "hub.chip.mic.ok" : "hub.chip.mic.attention", "hub.action.test", _s.TestSpeechCommand);

        var tts = _s.Engines.FirstOrDefault(e => e.Id == "text_to_speech");
        var voiceOk = tts is { Available: true };
        Chip("voice", voiceOk, voiceOk ? "hub.chip.voice.ok" : "hub.chip.voice.attention", "hub.action.test", _s.TestVoiceCommand);
    }

    private void Chip(string id, bool ok, string? textKey, string actionKey, ICommand? command, string? text = null)
    {
        var c = Chips.First(x => x.Id == id);
        c.IsOk = ok; c.Text = text ?? UiText.Get(textKey!); c.ActionCommand = command; c.ActionText = UiText.Get(actionKey); c.RefreshTexts();
    }

    // ---------------- the cards ----------------

    private static bool Is<T>(object o, string prop, params string[] names) => o is T && names.Contains(prop);

    private void Add(string id, Func<string>? snap = null, Action<string>? restore = null, Func<string?>? def = null, Func<string>? display = null, Func<object, string, bool>? watches = null) =>
        _entries.Add(new SettingEntryViewModel(SettingsCatalog.Find(id), snap, restore, def, display, watches));

    private static string OnOff(bool on) => UiText.Get(on ? "hub.value.on" : "hub.value.off");
    private static bool B(string v) => string.Equals(v, "True", StringComparison.Ordinal);

    private void BuildEntries()
    {
        var s = _s;
        Add("reply_language", () => s.SelectedLanguage.ToString(), v => s.SelectedLanguage = Enum.Parse<UserLanguage>(v), () => nameof(UserLanguage.Hinglish),
            () => LanguageNameConverter.LanguageLongName(s.SelectedLanguage), (o, p) => ReferenceEquals(o, s) && p == nameof(SettingsViewModel.SelectedLanguage));
        Add("ui_language", () => s.SelectedUiLanguage.ToString(), v => s.SelectedUiLanguage = Enum.Parse<UiLanguage>(v), () => nameof(UiLanguage.Hinglish),
            () => s.UiLanguageOptions.FirstOrDefault(o => o.Value == s.SelectedUiLanguage)?.Label ?? "", (o, p) => ReferenceEquals(o, s) && p == nameof(SettingsViewModel.SelectedUiLanguage));
        Add("voice_engine", () => s.VoiceEnginePiper ? "piper" : "windows", v => { if (v == "piper") s.VoiceEnginePiper = true; else s.VoiceEngineWindows = true; }, () => "windows",
            () => UiText.Get(s.VoiceEnginePiper ? "hub.value.voice.piper" : "hub.value.voice.windows"),
            (o, p) => ReferenceEquals(o, s) && p is nameof(SettingsViewModel.VoiceEnginePiper) or nameof(SettingsViewModel.VoiceEngineWindows));
        Add("web_search", () => s.WebSearchEnabled.ToString(), v => s.WebSearchEnabled = B(v), () => bool.FalseString,
            () => OnOff(s.WebSearchEnabled), (o, p) => ReferenceEquals(o, s) && p == nameof(SettingsViewModel.WebSearchEnabled));
        Add("openrouter", display: () => s.OpenRouter.SelectedModel);
        Add("news_feeds", display: () => UiText.Format("hub.value.feeds", s.News.FeedCount));
        Add("providers", () => string.Join("|", s.Providers.Select(p => p.Name + "=" + (p.IsOn ? 1 : 0))),
            v => { foreach (var part in v.Split('|', StringSplitOptions.RemoveEmptyEntries)) { var kv = part.Split('='); var p = s.Providers.FirstOrDefault(x => x.Name == kv[0]); if (p is not null) p.IsOn = kv.Length > 1 && kv[1] == "1"; } },
            () => string.Join("|", s.Providers.Select(p => p.Name + "=0")),
            () => s.Providers.Count == 0 ? UiText.Get("hub.value.none") : UiText.Format("hub.value.providers", s.Providers.Count(p => p.IsOn), s.Providers.Count),
            (o, p) => o is ProviderSwitchViewModel && p == nameof(ProviderSwitchViewModel.IsOn));
        Add("budget", display: () => s.CapSummary);
        Add("mic", () => s.SelectedInputDevice, v => s.SelectedInputDevice = v, () => s.InputDevices.FirstOrDefault(),
            () => s.SelectedInputDevice, (o, p) => ReferenceEquals(o, s) && p == nameof(SettingsViewModel.SelectedInputDevice));
        Add("wake_word", () => s.WakeWordRequired.ToString(), v => s.WakeWordRequired = B(v), () => bool.FalseString,
            () => OnOff(s.WakeWordRequired), (o, p) => ReferenceEquals(o, s) && p == nameof(SettingsViewModel.WakeWordRequired));
        Add("stt_engine", () => s.SttEngineVoiceMic ? "voicemic" : "whisper", v => { if (v == "voicemic") s.SttEngineVoiceMic = true; else s.SttEngineWhisper = true; }, () => "whisper",
            () => UiText.Get(s.SttEngineVoiceMic ? "hub.value.stt.voicemic" : "hub.value.stt.whisper"),
            (o, p) => ReferenceEquals(o, s) && p is nameof(SettingsViewModel.SttEngineWhisper) or nameof(SettingsViewModel.SttEngineVoiceMic));
        Add("speech_models", display: () => s.SttModelIsReady ? UiText.Get("hub.value.ready") : UiText.Get("hub.value.attention"));
        Add("speech_status", display: () => s.Engines.Count == 0 ? UiText.Get("hub.value.unknown") : UiText.Format("hub.value.engines", s.Engines.Count(e => e.Available), s.Engines.Count));
        Add("theme", () => s.IsLightTheme.ToString(), v => s.IsLightTheme = B(v), () => bool.FalseString,
            () => UiText.Get(s.IsLightTheme ? "hub.value.light" : "hub.value.dark"), (o, p) => ReferenceEquals(o, s) && p is nameof(SettingsViewModel.IsLightTheme) or nameof(SettingsViewModel.IsDarkTheme));
        Add("avatar_style", () => s.Avatar.Style.ToString(), v => s.Avatar.Style = Enum.Parse<AvatarStyle>(v), () => nameof(AvatarStyle.Photo),
            () => s.Avatar.StyleOptions.FirstOrDefault(q => q.Value == s.Avatar.Style)?.Label ?? "", (o, p) => ReferenceEquals(o, s.Avatar) && p == nameof(AvatarSettingsViewModel.Style));
        Add("avatar_look", () => s.Avatar.Look.ToString(), v => s.Avatar.Look = Enum.Parse<AvatarLook>(v), () => nameof(AvatarLook.Natural),
            () => s.Avatar.LookOptions.FirstOrDefault(q => q.Value == s.Avatar.Look)?.Label ?? "", (o, p) => ReferenceEquals(o, s.Avatar) && p == nameof(AvatarSettingsViewModel.Look));
        Add("avatar_framing", () => s.Avatar.Framing.ToString(), v => s.Avatar.Framing = Enum.Parse<AvatarCodeFraming>(v), () => nameof(AvatarCodeFraming.Auto),
            () => s.Avatar.FramingOptions.FirstOrDefault(q => q.Value == s.Avatar.Framing)?.Label ?? "", (o, p) => ReferenceEquals(o, s.Avatar) && p == nameof(AvatarSettingsViewModel.Framing));
        Add("avatar_quality", () => s.Avatar.Quality.ToString(), v => s.Avatar.Quality = Enum.Parse<AvatarQuality>(v), () => nameof(AvatarQuality.Medium),
            () => s.Avatar.QualityOptions.FirstOrDefault(q => q.Value == s.Avatar.Quality)?.Label ?? "", (o, p) => ReferenceEquals(o, s.Avatar) && p == nameof(AvatarSettingsViewModel.Quality));
        Add("reduce_motion", () => s.Avatar.ReduceMotion.ToString(), v => s.Avatar.ReduceMotion = B(v), () => bool.FalseString,
            () => OnOff(s.Avatar.ReduceMotion), (o, p) => ReferenceEquals(o, s.Avatar) && p == nameof(AvatarSettingsViewModel.ReduceMotion));
        Add("tray", () => s.MinimizeToTray.ToString(), v => s.MinimizeToTray = B(v), () => bool.FalseString,
            () => OnOff(s.MinimizeToTray), (o, p) => ReferenceEquals(o, s) && p == nameof(SettingsViewModel.MinimizeToTray));
        Add("avatar_chooser", display: () => s.Avatar.Chooser.CurrentIfLoaded?.NameText ?? (s.Avatar.IsVrmLoaded ? s.Avatar.Info.Name : UiText.Get("hub.value.clay")));
        Add("avatar_model", display: () => s.Avatar.IsVrmLoaded ? s.Avatar.Info.Name : UiText.Get("hub.value.clay"));
        Add("lipsync", () => s.Avatar.LipSyncLatencyMs.ToString(CultureInfo.InvariantCulture), v => s.Avatar.LatencyText = v, () => "0",
            () => UiText.Format("hub.value.ms", s.Avatar.LipSyncLatencyMs.ToString(CultureInfo.InvariantCulture)));
        Add("skills_library", display: () => s.Skills.IsAvailable ? s.Skills.HeaderText : UiText.Get("hub.value.notconnected"));
        Add("level3", () => s.Level3Enabled.ToString(), v => s.Level3Enabled = B(v), () => bool.FalseString,
            () => OnOff(s.Level3Enabled), (o, p) => ReferenceEquals(o, s) && p == nameof(SettingsViewModel.Level3Enabled));
        Add("skills_safety", display: () => UiText.Get("hub.value.alwaysAsk"));
        Add("support_mode", () => s.Diagnostics.SupportModeOn.ToString(), v => s.Diagnostics.SupportModeOn = B(v), () => bool.FalseString,
            () => OnOff(s.Diagnostics.SupportModeOn), (o, p) => ReferenceEquals(o, s.Diagnostics) && p == nameof(DiagnosticsSettingsViewModel.SupportModeOn));
        Add("diagnostics", () => s.Diagnostics.SelectedLevel.ToString(), v => s.Diagnostics.SelectedLevel = Enum.Parse<VAANI.Diagnostics.KLogLevel>(v), null,
            () => s.Diagnostics.LevelOptions.FirstOrDefault(l => l.Value == s.Diagnostics.SelectedLevel)?.Label ?? "",
            (o, p) => ReferenceEquals(o, s.Diagnostics) && p == nameof(DiagnosticsSettingsViewModel.SelectedLevel));
        Add("about", display: () => UiText.Format("hub.value.version", typeof(SettingsPageViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"));
    }

    // ---------------- change tracking ----------------

    private readonly List<INotifyPropertyChanged> _sources = new();

    private void Subscribe()
    {
        foreach (INotifyPropertyChanged src in new INotifyPropertyChanged[] { _s, _s.Avatar, _s.Diagnostics, _s.Skills, _s.OpenRouter, _s.News }.Concat(_s.Providers))
        { src.PropertyChanged += OnSourceChanged; _sources.Add(src); }
        _s.Engines.CollectionChanged += OnEnginesChanged;
        UiText.LanguageChanged += OnLanguageChanged;
    }

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs e) => Reconcile();
    private void OnEnginesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Reconcile();

    private void OnLanguageChanged()
    {
        if (_disposed) return;
        void Run()
        {
            if (_disposed) return;
            foreach (var c in Categories) c.RefreshTexts();
            foreach (var e in _entries) e.RefreshTexts();
            _s.OpenRouter.RefreshTexts();
            RefreshChips();
            ApplyFilter();
            Raise(nameof(UndoText)); Raise(nameof(DismissText));
        }
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) Run(); else d.BeginInvoke(new Action(Run));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var src in _sources) src.PropertyChanged -= OnSourceChanged;
        _s.Engines.CollectionChanged -= OnEnginesChanged;
        UiText.LanguageChanged -= OnLanguageChanged;
    }
}
