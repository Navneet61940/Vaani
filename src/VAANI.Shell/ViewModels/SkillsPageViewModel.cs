// SU 2026-12-14 (owner: "a place to add skills and plugins from multiple zip files or copy from skill pack"): the Settings > Skills & Plugins page,
// built against VAANI.Core.Skills.ISkillLibraryPort (the engine is SK's VAANI.Skills). Every port call runs off the UI thread (Task.Run / the
// port's own async methods); results come back through the post delegate. Large libraries (80+ packs, 1,000+ skills): the pack list is a flat
// filtered collection for a virtualising list, and a pack's skills are read only when its "see skills" expander opens.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using VAANI.Core.Skills;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

public sealed class SkillItemViewModel : ObservableBase
{
    private readonly Action<SkillItemViewModel, bool> _setEnabled;
    private bool _enabled;
    internal SkillItemViewModel(SkillInfo info, Action<SkillItemViewModel, bool> setEnabled) { Info = info; _enabled = info.Enabled; _setEnabled = setEnabled; }
    public SkillInfo Info { get; }
    public string Name => Info.Name;
    public string Description => Info.Description;
    public string KindText => UiText.Get("skills.kind." + (Info.Kind is "command" or "agent" ? Info.Kind : "skill"));
    public bool NeedsPermission => Info.NeedsPermissionToRunScripts;
    public string PermissionText => UiText.Get("skills.skill.asks");
    public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value)) _setEnabled(this, value); } }
    internal void SetQuietly(bool v) { if (_enabled == v) return; _enabled = v; Raise(nameof(Enabled)); }
    public string ToggleLabel => UiText.Format("skills.skill.toggle", Info.Name);
    public string AutomationId => "SkillToggle_" + Info.Id;
}

public sealed class SkillPackItemViewModel : ObservableBase
{
    private readonly SkillsPageViewModel _page;
    private bool _enabled, _expanded, _confirm, _loading;
    private string _skillsNote = "";

    internal SkillPackItemViewModel(SkillPackInfo info, SkillsPageViewModel page)
    {
        Info = info; _page = page; _enabled = info.Enabled;
        AskRemoveCommand = new RelayCommand(() => ConfirmingRemove = true);
        CancelRemoveCommand = new RelayCommand(() => ConfirmingRemove = false);
        ConfirmRemoveCommand = new RelayCommand(() => _ = _page.RemoveAsync(this));
    }

    public SkillPackInfo Info { get; internal set; }
    public string Id => Info.Id;
    public string Name => string.IsNullOrWhiteSpace(Info.Name) ? Info.Id : Info.Name;
    public string Version => string.IsNullOrWhiteSpace(Info.Version) ? "" : "v" + Info.Version.TrimStart('v', 'V');
    public string Description => string.IsNullOrWhiteSpace(Info.Description) ? UiText.Get("skills.pack.nodesc") : Info.Description;
    public string CountsText => SkillText.Counts(Info);
    public string RunnableText => SkillText.RunnableParts(Info);
    public bool HasRunnable => RunnableText.Length > 0;
    public string SourceText => UiText.Format("skills.pack.source", SkillText.IsFromSkillPack(Info.Source) ? "skill pack" : string.IsNullOrWhiteSpace(Info.Source) ? "-" : Path.GetFileName(Info.Source.TrimEnd('\\', '/')) is { Length: > 0 } f ? f : Info.Source);
    public string SizeText => SkillText.Size(Info.SizeBytes);
    public string TrustText => UiText.Get(Info.Trust switch { SkillTrust.Reviewed => "skills.trust.reviewed", SkillTrust.Imported => "skills.trust.imported", SkillTrust.Blocked => "skills.trust.blocked", _ => "skills.trust.unknown" });
    public string TrustTone => Info.Trust switch { SkillTrust.Reviewed => StatusTone.Ok, SkillTrust.Blocked => StatusTone.Bad, SkillTrust.Imported => StatusTone.Info, _ => StatusTone.Warn };
    public string HealthText => string.IsNullOrWhiteSpace(Info.Health) ? "" : UiText.Format("skills.pack.health", Info.Health);
    public bool IsBlocked => Info.Trust == SkillTrust.Blocked;

    /// <summary>Two-way with the pack switch: writes through the port off the UI thread; a refused change goes back.</summary>
    public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value)) _ = _page.SetPackEnabledAsync(this, value); } }
    internal void SetEnabledQuietly(bool v) { if (_enabled == v) return; _enabled = v; Raise(nameof(Enabled)); }

    /// <summary>The "see skills" expander: the skills are read from the port when it first opens.</summary>
    public bool IsExpanded { get => _expanded; set { if (Set(ref _expanded, value) && value && !SkillsLoaded && !_loading) _ = _page.LoadSkillsAsync(this); } }
    public bool SkillsLoaded { get; internal set; }
    public bool IsLoadingSkills { get => _loading; internal set => Set(ref _loading, value); }
    public ObservableCollection<SkillItemViewModel> SkillItems { get; } = new();
    public string SkillsNote { get => _skillsNote; internal set => Set(ref _skillsNote, value); }

    public bool ConfirmingRemove { get => _confirm; set => Set(ref _confirm, value); }
    public ICommand AskRemoveCommand { get; }
    public ICommand ConfirmRemoveCommand { get; }
    public ICommand CancelRemoveCommand { get; }

    public string ToggleLabel => UiText.Format("skills.pack.toggle", Name);
    public string ExpandLabel => UiText.Format("skills.pack.see", Name);
    public string RemoveLabel => UiText.Format("skills.pack.remove", Name);
    public string ConfirmText => UiText.Format("skills.pack.remove.ask", Name);
    public string ConfirmYesLabel => UiText.Format("skills.pack.remove.yes.label", Name);
    public string ConfirmNoLabel => UiText.Format("skills.pack.remove.no.label", Name);
    public string AutomationKey => Info.Id;

    internal bool Matches(IReadOnlyList<string> words)
    {
        if (words.Count == 0) return true;
        var hay = SettingsSearch.Normalize(Name + " " + Info.Id + " " + Info.Description + " " + Info.Source);
        return SettingsSearch.Matches(hay, words);
    }
}

public sealed record ImportResultRow(string Source, bool Ok, string Message, int SkillsAdded)
{
    public string Name => Path.GetFileName(Source.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Source;
    public string Tone => Ok ? StatusTone.Ok : StatusTone.Bad;
    public string Mark => UiText.Get(Ok ? "skills.result.ok" : "skills.result.fail");
    public string Text => Ok ? UiText.Format("skills.result.added", SkillsAdded) + (string.IsNullOrWhiteSpace(Message) ? "" : " - " + Message) : Message;
}

public sealed class SkillPackPackChoiceViewModel : ObservableBase
{
    private bool _selected;
    private readonly Action _changed;
    internal SkillPackPackChoiceViewModel(SkillPackInfo info, bool imported, Action changed) { Info = info; AlreadyImported = imported; _changed = changed; }
    public SkillPackInfo Info { get; }
    public string Name => string.IsNullOrWhiteSpace(Info.Name) ? Info.Id : Info.Name;
    public string CountsText => SkillText.Counts(Info);
    public string SizeText => SkillText.Size(Info.SizeBytes);
    public bool AlreadyImported { get; }
    public string ImportedText => AlreadyImported ? UiText.Get("skills.skillpack.already") : "";
    public bool IsSelected { get => _selected; set { if (Set(ref _selected, value)) _changed(); } }
    internal void SetQuietly(bool v) { if (_selected == v) return; _selected = v; Raise(nameof(IsSelected)); }
    public string SelectLabel => UiText.Format("skills.skillpack.pick", Name);
    public string AutomationId => "SkillPackPick_" + Info.Id;
}

/// <summary>"Copy from skill pack": the pack list of the skill-packs folder with search, select all and the already-imported marks.</summary>
public sealed class SkillPackPickerViewModel : ObservableBase
{
    private readonly List<SkillPackPackChoiceViewModel> _all = new();
    private string _search = "", _status = "";
    private bool _loading;

    internal SkillPackPickerViewModel()
    {
        SelectAllCommand = new RelayCommand(() => SetAll(true));
        SelectNoneCommand = new RelayCommand(() => SetAll(false));
    }

    public string Folder { get; internal set; } = "";
    public ObservableCollection<SkillPackPackChoiceViewModel> Visible { get; } = new();
    public string SearchText { get => _search; set { if (Set(ref _search, value ?? "")) Filter(); } }
    public bool IsLoading { get => _loading; internal set => Set(ref _loading, value); }
    public string StatusText { get => _status; internal set => Set(ref _status, value); }
    public int SelectedCount => _all.Count(c => c.IsSelected);
    public string SelectedText => UiText.Format("skills.skillpack.selected", SelectedCount, _all.Count);
    public bool HasSelection => SelectedCount > 0;
    public bool HasList => _all.Count > 0;
    public ICommand SelectAllCommand { get; }
    public ICommand SelectNoneCommand { get; }
    public IReadOnlyList<string> SelectedIds => _all.Where(c => c.IsSelected).Select(c => c.Info.Id).ToList();
    public IReadOnlyList<SkillPackPackChoiceViewModel> All => _all;

    internal void Load(IReadOnlyList<SkillPackInfo> packs, ISet<string> imported)
    {
        _all.Clear();
        // new packs first, then the ones already in Vaani's library; each group by name
        foreach (var p in packs.OrderBy(p => imported.Contains(p.Id)).ThenBy(p => p.Name, NaturalNameComparer.Instance))
            _all.Add(new SkillPackPackChoiceViewModel(p, imported.Contains(p.Id), Changed));
        foreach (var c in _all) c.SetQuietly(!c.AlreadyImported);   // the new ones are ticked; nothing is copied until "Copy selected"
        Filter(); Changed(); Raise(nameof(HasList));
    }

    /// <summary>Select all / none applies to the packs the search shows.</summary>
    private void SetAll(bool on) { foreach (var c in Visible) c.SetQuietly(on); Changed(); }

    private void Filter()
    {
        var words = SettingsSearch.Words(_search);
        Visible.Clear();
        foreach (var c in _all)
            if (words.Count == 0 || SettingsSearch.Matches(SettingsSearch.Normalize(c.Name + " " + c.Info.Id), words)) Visible.Add(c);
    }

    private void Changed() { Raise(nameof(SelectedCount)); Raise(nameof(SelectedText)); Raise(nameof(HasSelection)); }
}

public sealed class SkillsPageViewModel : ObservableBase, IDisposable
{
    private readonly Action<Action> _post;
    private Func<ISkillLibraryPort?> _source;
    private ISkillLibraryPort? _port;
    private readonly List<SkillPackItemViewModel> _all = new();
    private string _search = "", _progressText = "", _status = "", _skillpackFolder = "", _readFail = "";
    private readonly object _applyGate = new();
    private bool _fEnabled, _fDisabled, _fScripts, _fMine, _busy, _pickerOpen, _disposed;
    private double _progress;
    private CancellationTokenSource? _cts;

    public SkillsPageViewModel(Func<ISkillLibraryPort?>? source = null, Action<Action>? post = null)
    {
        _source = source ?? (() => null);
        _post = post ?? (a => a());
        ChooseZipsCommand = new RelayCommand(() => { var picked = PickZips?.Invoke(); if (picked is { Count: > 0 }) _ = ImportPathsAsync(picked); }, () => IsAvailable && !_busy);
        OpenSkillPackCommand = new RelayCommand(() => _ = OpenSkillPackPickerAsync(), () => HasSkillPack && !_busy);
        ImportSkillPackSelectedCommand = new RelayCommand(() => _ = ImportFromSkillPackAsync(SkillPack.SelectedIds), () => !_busy && SkillPack.HasSelection);
        CloseSkillPackCommand = new RelayCommand(() => SkillPackPickerOpen = false);
        CancelCommand = new RelayCommand(() => { try { _cts?.Cancel(); } catch (ObjectDisposedException) { } }, () => _busy);
        ClearResultsCommand = new RelayCommand(() => { Results.Clear(); Raise(nameof(HasResults)); });
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
        SkillPack.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SkillPackPickerViewModel.HasSelection)) (ImportSkillPackSelectedCommand as RelayCommand)?.RaiseCanExecuteChanged(); };
    }

    /// <summary>Wiring (SK) sets the engine: <c>Settings.Skills.Attach(() => runtime.Skills)</c>; the page re-reads at once.</summary>
    public void Attach(Func<ISkillLibraryPort?> source) { _source = source ?? (() => null); _ = RebindAsync(); }

    /// <summary>The multi-select zip picker (the view sets a Win32 OpenFileDialog; tests set a fake). Null result = cancelled.</summary>
    public Func<IReadOnlyList<string>?>? PickZips { get; set; }

    public ICommand ChooseZipsCommand { get; }
    public ICommand OpenSkillPackCommand { get; }
    public ICommand ImportSkillPackSelectedCommand { get; }
    public ICommand CloseSkillPackCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ClearResultsCommand { get; }
    public ICommand ClearSearchCommand { get; }

    public bool IsAvailable => _port is not null;
    public string UnavailableText => IsAvailable ? "" : UiText.Get("skills.na");
    public ObservableCollection<SkillPackItemViewModel> Visible { get; } = new();
    public IReadOnlyList<SkillPackItemViewModel> AllPacks => _all;
    public ObservableCollection<ImportResultRow> Results { get; } = new();
    public bool HasResults => Results.Count > 0;
    public SkillPackPickerViewModel SkillPack { get; } = new();

    public int PackCount => _all.Count;
    public int SkillCount => _all.Sum(p => p.Info.Skills);
    public int EnabledCount => _all.Count(p => p.Enabled);
    public string HeaderText => UiText.Format("skills.header.counts", PackCount, SkillCount, EnabledCount);
    public bool IsEmpty => IsAvailable && _all.Count == 0;
    public bool HasPacks => _all.Count > 0;
    public bool NoMatches => _all.Count > 0 && Visible.Count == 0;
    public string StatusText { get => _status; private set => Set(ref _status, value); }

    public string SearchText { get => _search; set { if (Set(ref _search, value ?? "")) ApplyFilter(); } }
    public bool FilterEnabled { get => _fEnabled; set { if (Set(ref _fEnabled, value)) ApplyFilter(); } }
    public bool FilterDisabled { get => _fDisabled; set { if (Set(ref _fDisabled, value)) ApplyFilter(); } }
    public bool FilterHasScripts { get => _fScripts; set { if (Set(ref _fScripts, value)) ApplyFilter(); } }
    public bool FilterImportedByMe { get => _fMine; set { if (Set(ref _fMine, value)) ApplyFilter(); } }

    public bool HasSkillPack => _skillpackFolder.Length > 0;
    public string SkillPackFolder => _skillpackFolder;
    public bool SkillPackPickerOpen { get => _pickerOpen; set => Set(ref _pickerOpen, value); }

    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (!Set(ref _busy, value)) return;
            foreach (var c in new[] { ChooseZipsCommand, OpenSkillPackCommand, ImportSkillPackSelectedCommand, CancelCommand }) (c as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }
    public double ProgressValue { get => _progress; private set => Set(ref _progress, value); }
    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }

    // ---------------- reading ----------------

    /// <summary>Picks up the engine (it may arrive after the window), finds the SkillPack folder and reads the library, all off the UI thread.</summary>
    public async Task RebindAsync()
    {
        ISkillLibraryPort? now;
        try { now = _source(); } catch (Exception) { now = null; }
        if (!ReferenceEquals(now, _port))
        {
            if (_port is not null) _port.Changed -= OnPortChanged;
            _port = now;
            if (now is not null) now.Changed += OnPortChanged;
        }
        string? skillpack = null;
        if (now is not null) { try { skillpack = await Task.Run(now.FindSkillPackSkillsFolder).ConfigureAwait(false); } catch (Exception) { skillpack = null; } }
        _post(() =>
        {
            _skillpackFolder = skillpack ?? "";
            foreach (var n in new[] { nameof(IsAvailable), nameof(UnavailableText), nameof(HasSkillPack), nameof(SkillPackFolder) }) Raise(n);
            (ChooseZipsCommand as RelayCommand)?.RaiseCanExecuteChanged(); (OpenSkillPackCommand as RelayCommand)?.RaiseCanExecuteChanged();
        });
        await RefreshAsync().ConfigureAwait(false);
    }

    private void OnPortChanged(object? sender, EventArgs e) { if (!_disposed) _ = RefreshAsync(); }

    /// <summary>Re-reads the pack list (off the UI thread) and rebuilds the visible list, keeping open expanders and their skills.</summary>
    public async Task RefreshAsync()
    {
        var port = _port;
        IReadOnlyList<SkillPackInfo> packs;
        string why = "";
        if (port is null) packs = Array.Empty<SkillPackInfo>();
        else
        {
            try { packs = await Task.Run(port.Packs).ConfigureAwait(false); }
            catch (Exception ex) { packs = Array.Empty<SkillPackInfo>(); why = ex.Message; }
        }
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            try
            {
                if (_disposed) return;
                lock (_applyGate)     // in the app every apply runs on the UI thread; this keeps a synchronous poster (tests) safe too
                {
                    var old = new Dictionary<string, SkillPackItemViewModel>(StringComparer.Ordinal);
                    foreach (var p in _all) old[p.Id] = p;
                    _all.Clear();
                    foreach (var info in packs)
                    {
                        if (old.TryGetValue(info.Id, out var keep)) { keep.Info = info; keep.SetEnabledQuietly(info.Enabled); _all.Add(keep); }
                        else _all.Add(new SkillPackItemViewModel(info, this));
                    }
                    // a read failure is shown; a later good read clears only that message (never the result of an import or a removal)
                    if (why.Length > 0) { _readFail = UiText.Format("skills.readfail", why); StatusText = _readFail; }
                    else if (_readFail.Length > 0 && StatusText == _readFail) { _readFail = ""; StatusText = ""; }
                    ApplyFilter();
                }
            }
            finally { done.TrySetResult(); }
        });
        await done.Task.ConfigureAwait(false);
    }

    private void ApplyFilter()
    {
        lock (_applyGate) ApplyFilterCore();
    }

    private void ApplyFilterCore()
    {
        var words = SettingsSearch.Words(_search);
        var list = _all.Where(p => p.Matches(words)
                                   && (!(_fEnabled ^ _fDisabled) || (_fEnabled ? p.Enabled : !p.Enabled))
                                   && (!_fScripts || p.Info.Scripts + p.Info.Hooks + p.Info.McpServers > 0)
                                   && (!_fMine || !SkillText.IsFromSkillPack(p.Info.Source)))
                       .OrderBy(p => p.Name, NaturalNameComparer.Instance).ToList();
        if (!list.SequenceEqual(Visible))
        {
            Visible.Clear();
            foreach (var p in list) Visible.Add(p);
        }
        foreach (var n in new[] { nameof(PackCount), nameof(SkillCount), nameof(EnabledCount), nameof(HeaderText), nameof(IsEmpty), nameof(HasPacks), nameof(NoMatches) }) Raise(n);
    }

    public async Task LoadSkillsAsync(SkillPackItemViewModel pack)
    {
        var port = _port;
        if (port is null) return;
        _post(() => pack.IsLoadingSkills = true);
        IReadOnlyList<SkillInfo> skills; string why = "";
        try { skills = await Task.Run(() => port.Skills(pack.Id)).ConfigureAwait(false); }
        catch (Exception ex) { skills = Array.Empty<SkillInfo>(); why = ex.Message; }
        _post(() =>
        {
            pack.SkillItems.Clear();
            foreach (var s in skills) pack.SkillItems.Add(new SkillItemViewModel(s, (item, on) => _ = SetSkillEnabledAsync(item, on)));
            pack.SkillsLoaded = why.Length == 0; pack.IsLoadingSkills = false;
            pack.SkillsNote = why.Length > 0 ? UiText.Format("skills.readfail", why) : skills.Count == 0 ? UiText.Get("skills.pack.noskills") : "";
        });
    }

    // ---------------- changes ----------------

    public async Task SetPackEnabledAsync(SkillPackItemViewModel pack, bool on)
    {
        var port = _port;
        string? why = port is null ? UiText.Get("skills.na") : null;
        if (port is not null) { try { await Task.Run(() => port.SetPackEnabled(pack.Id, on)).ConfigureAwait(false); } catch (Exception ex) { why = ex.Message; } }
        _post(() =>
        {
            if (why is not null) { pack.SetEnabledQuietly(!on); StatusText = UiText.Format("skills.changefail", why); }
            else StatusText = UiText.Format(on ? "skills.pack.turnedon" : "skills.pack.turnedoff", pack.Name);
            ApplyFilter();
        });
    }

    public async Task SetSkillEnabledAsync(SkillItemViewModel skill, bool on)
    {
        var port = _port;
        string? why = port is null ? UiText.Get("skills.na") : null;
        if (port is not null) { try { await Task.Run(() => port.SetSkillEnabled(skill.Info.Id, on)).ConfigureAwait(false); } catch (Exception ex) { why = ex.Message; } }
        if (why is not null) _post(() => { skill.SetQuietly(!on); StatusText = UiText.Format("skills.changefail", why); });
    }

    public async Task RemoveAsync(SkillPackItemViewModel pack)
    {
        var port = _port;
        if (port is null) return;
        string? why = null;
        try { await Task.Run(() => port.RemovePack(pack.Id)).ConfigureAwait(false); } catch (Exception ex) { why = ex.Message; }
        _post(() =>
        {
            pack.ConfirmingRemove = false;
            StatusText = why is null ? UiText.Format("skills.pack.removed", pack.Name) : UiText.Format("skills.changefail", why);
        });
        await RefreshAsync().ConfigureAwait(false);
    }

    // ---------------- import ----------------

    /// <summary>Zips and folders dropped on the page (or picked): a folder adds the .zip files inside it (its top level and one level down);
    /// a folder without zips and a file that is not a .zip are reported in plain words, never silently skipped.</summary>
    public static (IReadOnlyList<string> Zips, IReadOnlyList<ImportResultRow> Refused) ExpandDropped(IEnumerable<string> paths)
    {
        var zips = new List<string>(); var refused = new List<ImportResultRow>();
        foreach (var raw in paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(raw))
            {
                List<string> found;
                try
                {
                    found = Directory.EnumerateFiles(raw, "*.zip", SearchOption.TopDirectoryOnly)
                        .Concat(Directory.EnumerateDirectories(raw).SelectMany(d => SafeZips(d))).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { refused.Add(new ImportResultRow(raw, false, UiText.Format("skills.drop.unreadable", ex.Message), 0)); continue; }
                if (found.Count == 0) refused.Add(new ImportResultRow(raw, false, UiText.Get("skills.drop.nozips"), 0));
                zips.AddRange(found);
            }
            else if (File.Exists(raw) && string.Equals(Path.GetExtension(raw), ".zip", StringComparison.OrdinalIgnoreCase)) zips.Add(raw);
            else if (File.Exists(raw)) refused.Add(new ImportResultRow(raw, false, UiText.Get("skills.drop.notzip"), 0));
            else refused.Add(new ImportResultRow(raw, false, UiText.Get("skills.drop.missing"), 0));
        }
        return (zips.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), refused);

        static IEnumerable<string> SafeZips(string d)
        {
            try { return Directory.EnumerateFiles(d, "*.zip", SearchOption.TopDirectoryOnly).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
        }
    }

    /// <summary>Imports several zips (and the zips inside dropped folders) in one go, with progress, a per-item result list and cancel.</summary>
    public async Task ImportPathsAsync(IReadOnlyList<string> paths)
    {
        var port = _port;
        if (port is null || _busy) return;
        var (zips, refused) = await Task.Run(() => ExpandDropped(paths)).ConfigureAwait(false);
        await RunImportAsync(refused, zips.Count, (progress, ct) => zips.Count == 0 ? Task.FromResult(new ImportReport(Array.Empty<ImportItemResult>())) : port.ImportZipsAsync(zips, progress, ct)).ConfigureAwait(false);
    }

    public async Task OpenSkillPackPickerAsync()
    {
        var port = _port; var folder = _skillpackFolder;
        if (port is null || folder.Length == 0) return;
        _post(() => { SkillPack.Folder = folder; SkillPack.IsLoading = true; SkillPack.StatusText = UiText.Get("skills.skillpack.reading"); SkillPackPickerOpen = true; });
        IReadOnlyList<SkillPackInfo>? list; string why = "";
        try { list = await port.ListSkillPackPacksAsync(folder, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { list = null; why = ex.Message; }
        var imported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _post(() =>
        {
            foreach (var p in _all) imported.Add(p.Id);
            SkillPack.IsLoading = false;
            if (list is null) { SkillPack.Load(Array.Empty<SkillPackInfo>(), imported); SkillPack.StatusText = UiText.Format("skills.skillpack.readfail", why.Length > 0 ? why : folder); }
            else { SkillPack.Load(list, imported); SkillPack.StatusText = list.Count == 0 ? UiText.Get("skills.skillpack.empty") : ""; }
            (ImportSkillPackSelectedCommand as RelayCommand)?.RaiseCanExecuteChanged();
        });
    }

    public async Task ImportFromSkillPackAsync(IReadOnlyList<string> packIds)
    {
        var port = _port; var folder = _skillpackFolder;
        if (port is null || folder.Length == 0 || _busy || packIds.Count == 0) return;
        _post(() => SkillPackPickerOpen = false);
        await RunImportAsync(Array.Empty<ImportResultRow>(), packIds.Count, (progress, ct) => port.ImportFromSkillPackAsync(folder, packIds, progress, ct)).ConfigureAwait(false);
    }

    private sealed class PostProgress(Action<ImportProgress> report) : IProgress<ImportProgress> { public void Report(ImportProgress value) => report(value); }

    private async Task RunImportAsync(IReadOnlyList<ImportResultRow> refused, int total, Func<IProgress<ImportProgress>, CancellationToken, Task<ImportReport>> run)
    {
        var cts = new CancellationTokenSource();
        _cts = cts;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            Results.Clear(); foreach (var r in refused) Results.Add(r); Raise(nameof(HasResults));
            IsBusy = true; ProgressValue = 0; ProgressText = total == 0 ? "" : UiText.Format("skills.progress.start", total); StatusText = "";
            started.TrySetResult();
        });
        await started.Task.ConfigureAwait(false);
        var progress = new PostProgress(p => _post(() =>
        {
            ProgressValue = p.Total <= 0 ? 0 : Math.Clamp((double)p.Done / p.Total, 0, 1);
            ProgressText = UiText.Format("skills.progress.item", p.Done, p.Total, Path.GetFileName(p.Current.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : p.Current);
        }));
        ImportReport? report = null; string? fail = null; var cancelled = false;
        try { report = await run(progress, cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { cancelled = true; }
        catch (Exception ex) { fail = ex.Message; }
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            if (report is not null) foreach (var i in report.Items) Results.Add(new ImportResultRow(i.Source, i.Ok, i.Message, i.SkillsAdded));
            Raise(nameof(HasResults));
            var ok = Results.Count(r => r.Ok); var bad = Results.Count(r => !r.Ok);
            StatusText = cancelled ? UiText.Get("skills.import.cancelled") : fail is not null ? UiText.Format("skills.import.fail", fail) : UiText.Format("skills.import.done", ok, bad);
            IsBusy = false; ProgressValue = cancelled || fail is not null ? ProgressValue : 1; ProgressText = "";
            shown.TrySetResult();
        });
        await shown.Task.ConfigureAwait(false);
        cts.Dispose(); if (ReferenceEquals(_cts, cts)) _cts = null;
        await RefreshAsync().ConfigureAwait(false);
    }

    internal void RefreshTexts()
    {
        foreach (var n in new[] { nameof(HeaderText), nameof(UnavailableText) }) Raise(n);
        var list = _all.ToList(); _all.Clear(); Visible.Clear();     // the pack texts are computed: rebuild the items so their labels follow the language
        foreach (var p in list) { var item = new SkillPackItemViewModel(p.Info, this); item.SetEnabledQuietly(p.Enabled); _all.Add(item); }
        ApplyFilter();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_port is not null) _port.Changed -= OnPortChanged;
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }
}
