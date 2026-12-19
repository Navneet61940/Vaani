using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using VAANI.Diagnostics;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

/// <summary>The process-wide support-mode switch (default: <see cref="SupportMode"/>). A seam so the view-model tests never touch the static state.</summary>
public interface ISupportModeControl
{
    DateTimeOffset? ExpiresUtc { get; }
    /// <summary>Switches on until the given time (capped at 24 h by the implementation) or off (null). Returns the effective expiry.</summary>
    DateTimeOffset? Set(DateTimeOffset? untilUtc);
}

/// <summary>The real thing: the static <see cref="SupportMode"/> of VAANI.Diagnostics.</summary>
public sealed class StaticSupportModeControl : ISupportModeControl
{
    public DateTimeOffset? ExpiresUtc => SupportMode.ExpiresUtc;
    public DateTimeOffset? Set(DateTimeOffset? untilUtc) => SupportMode.Set(untilUtc);
}

/// <summary>One line of the Health check list: a coloured state, the title, the measured detail and what to do about it.</summary>
public sealed record HealthRowViewModel(HealthItem Item)
{
    public string Id => Item.Id;
    public string Title => UiText.Has(Item.TitleKey) ? UiText.Get(Item.TitleKey) : Item.Id;
    public string Detail => DiagnosticsUiText.Scrub(Item.Detail);
    public string Fix => Item.Status == HealthStatus.Green || string.IsNullOrEmpty(Item.FixKey) ? "" : UiText.Has(Item.FixKey!) ? UiText.Get(Item.FixKey!) : "";
    public string Tone => Item.Status switch { HealthStatus.Green => StatusTone.Ok, HealthStatus.Amber => StatusTone.Warn, _ => StatusTone.Bad };
    public string MarkText => UiText.Get(Item.Status switch { HealthStatus.Green => "diag.health.green", HealthStatus.Amber => "diag.health.amber", _ => "diag.health.red" });
}

public sealed record LogLevelOption(KLogLevel Value)
{
    public string Label => UiText.Get("diag.level." + DiagnosticsUiText.Lower(Value.ToString()));
}

/// <summary>One secret-like finding that BLOCKED an export, shown loudly (entry + rule + line; never the matched value).</summary>
public sealed record BlockedRowViewModel(string Entry, string Rule, int Line)
{
    public string Text => UiText.Format("diag.export.blocked.row", Entry, Rule, Line);
}

/// <summary>
/// Settings &gt; "Diagnostics" (DX-c): log folder + Open, log level, SUPPORT MODE (default off, red chip with expiry, persisted as
/// <see cref="SupportMode.SettingKey"/>), "Export diagnostics..." (shows the plan, ASKS before voice recordings / recognised text - both unticked -
/// then a native Save dialog, then the result or the BLOCKED list) and the Health check list. Codes against <see cref="IDiagnosticsService"/> only;
/// without a service every button says honestly that it is not available yet. Nothing here reads the log files or the data folder itself.
/// </summary>
public sealed class DiagnosticsSettingsViewModel : ObservableBase, IDisposable
{
    private readonly Func<IDiagnosticsService?> _source;
    private readonly ISettingsPort _settings;
    private readonly Action<Action> _post;
    private readonly ISupportModeControl _support;
    private readonly Func<string, string?> _pickSavePath;
    private readonly Action<string> _openFolder;
    private readonly TimeProvider _time;
    private IDiagnosticsService? _svc;
    private bool _loading, _supportOn, _exportOpen, _exporting, _healthRunning, _takes, _text, _hasTakes, _hasText;
    private string _folderStatus = "", _supportStatus = "", _exportStatus = "", _exportResult = "", _healthSummary = "";
    private ExportPlan? _plan;
    private IReadOnlyList<HealthItem> _healthItems = Array.Empty<HealthItem>();
    private KLogLevel _level = KLogLevel.Info;
    private Timer? _expiryWatch;
    private int _disposed;

    /// <param name="pickSavePath">Shows the native Save dialog for the suggested file name; null = cancelled. Default: the Windows dialog.</param>
    /// <param name="openFolder">Opens a folder in Explorer. Default: explorer.exe.</param>
    /// <param name="watchExpiry">Re-checks the support-mode expiry every 30 s so the red chip disappears by itself (the app turns it on, tests leave it off).</param>
    public DiagnosticsSettingsViewModel(Func<IDiagnosticsService?> source, ISettingsPort settings, Action<Action>? post = null, ISupportModeControl? support = null,
        Func<string, string?>? pickSavePath = null, Action<string>? openFolder = null, TimeProvider? time = null, bool watchExpiry = false)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _post = Poster(post); _support = support ?? new StaticSupportModeControl(); _time = time ?? TimeProvider.System;
        _pickSavePath = pickSavePath ?? DefaultPickSavePath; _openFolder = openFolder ?? DefaultOpenFolder;
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder, () => IsAvailable);
        ExportCommand = new RelayCommand(() => _ = BeginExportAsync(), () => IsAvailable && !_exporting);
        ConfirmExportCommand = new RelayCommand(() => _ = ConfirmExportAsync(), () => _exportOpen && !_exporting);
        CancelExportCommand = new RelayCommand(CancelExport, () => _exportOpen && !_exporting);
        HealthCheckCommand = new RelayCommand(() => _ = RunHealthAsync(), () => IsAvailable && !_healthRunning);
        UiText.LanguageChanged += OnLanguageChanged;
        if (watchExpiry) _expiryWatch = new Timer(_ => _post(RefreshSupportMode), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        Rebind();
        RefreshSupportMode();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        UiText.LanguageChanged -= OnLanguageChanged;
        _expiryWatch?.Dispose();
    }

    public IReadOnlyList<LogLevelOption> LevelOptions { get; } =
        new[] { KLogLevel.Trace, KLogLevel.Debug, KLogLevel.Info, KLogLevel.Warn, KLogLevel.Error }.Select(l => new LogLevelOption(l)).ToList();

    public ICommand OpenLogFolderCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand ConfirmExportCommand { get; }
    public ICommand CancelExportCommand { get; }
    public ICommand HealthCheckCommand { get; }

    // ---------------------------------------------------------------- service ----------------------------------------------------------------

    /// <summary>Picks up the service (built after the window opened) and reads its level. Safe to call again.</summary>
    public void Rebind()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try { _svc = _source(); } catch (Exception) { _svc = null; }
        _loading = true;
        try { if (_svc is not null) SelectedLevel = _svc.MinLevel; } finally { _loading = false; }
        foreach (var n in new[] { nameof(IsAvailable), nameof(UnavailableText), nameof(LogFolderLine) }) Raise(n);
        ((RelayCommand)OpenLogFolderCommand).RaiseCanExecuteChanged(); ((RelayCommand)ExportCommand).RaiseCanExecuteChanged(); ((RelayCommand)HealthCheckCommand).RaiseCanExecuteChanged();
    }

    public bool IsAvailable => _svc is not null;
    public string UnavailableText => IsAvailable ? "" : UiText.Get("diag.na");

    // ---------------------------------------------------------------- log folder and level ----------------------------------------------------------------

    public string LogFolderLine => _svc is null ? UiText.Get("diag.logfolder.na") : UiText.Format("diag.logfolder", _svc.LogFolder);
    public string FolderStatus { get => _folderStatus; private set => Set(ref _folderStatus, value); }

    public void OpenLogFolder()
    {
        var svc = _svc; if (svc is null) return;
        var path = svc.LogFolder;
        try
        {
            if (!Directory.Exists(path)) { FolderStatus = UiText.Format("diag.openfolder.missing", path); return; }
            _openFolder(path); FolderStatus = "";
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { FolderStatus = UiText.Format("diag.openfolder.fail", ex.GetType().Name); }
    }

    public KLogLevel SelectedLevel
    {
        get => _level;
        set
        {
            if (!Set(ref _level, value)) return;
            if (!_loading && _svc is not null) { try { _svc.MinLevel = value; } catch (Exception) { /* logging settings never break the window */ } }
        }
    }

    // ---------------------------------------------------------------- support mode ----------------------------------------------------------------

    public string SupportStatus { get => _supportStatus; private set => Set(ref _supportStatus, value); }
    public bool SupportChipVisible => _support.ExpiresUtc is not null;
    public string SupportChipText => _support.ExpiresUtc is { } until ? UiText.Format("diag.support.chip", FormatLocal(until)) : "";

    /// <summary>The support-mode switch. On = keeps spoken text and the last voice recordings for up to 24 h; the expiry is persisted and restored at start.</summary>
    public bool SupportModeOn
    {
        get => _supportOn;
        set { if (Set(ref _supportOn, value) && !_loading) _ = ApplySupportModeAsync(value); }
    }

    /// <summary>Re-reads the switch and the chip from the process-wide state (the expiry may have passed, or the app restored it at start).</summary>
    public void RefreshSupportMode()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _loading = true;
        try { SupportModeOn = _support.ExpiresUtc is not null; } finally { _loading = false; }
        Raise(nameof(SupportChipVisible)); Raise(nameof(SupportChipText));
    }

    private string FormatLocal(DateTimeOffset utc)
    {
        var local = TimeZoneInfo.ConvertTime(utc, _time.LocalTimeZone);
        var today = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).Date;
        return local.Date == today ? local.ToString("HH:mm", CultureInfo.InvariantCulture) : local.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture);
    }

    private async Task ApplySupportModeAsync(bool on)
    {
        var until = on ? _support.Set(_time.GetUtcNow() + SupportMode.MaxDuration) : _support.Set(null);
        _post(() => { Raise(nameof(SupportChipVisible)); Raise(nameof(SupportChipText)); });
        var value = until is { } u ? u.ToString("o", CultureInfo.InvariantCulture) : "";
        PortResult r;
        try { r = await _settings.SaveSettingAsync(SupportMode.SettingKey, value, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { r = new PortResult(false, ex.GetType().Name); }
        _post(() => SupportStatus = r.IsAvailable ? "" : UiText.Format("diag.support.fail", r.UnavailableReason));
    }

    /// <summary>At start: reads the stored expiry through the settings port and switches support mode on again while it is still in the future
    /// (it never extends beyond what was stored). Does nothing when the mode is already on or nothing is stored.</summary>
    public async Task RestoreSupportModeAsync(CancellationToken ct = default)
    {
        if (_support.ExpiresUtc is not null) { _post(RefreshSupportMode); return; }
        PortResult<string> r;
        try { r = await _settings.ReadSettingAsync(SupportMode.SettingKey, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return; }
        if (!r.IsAvailable || string.IsNullOrWhiteSpace(r.Value)) { _post(RefreshSupportMode); return; }
        if (DateTimeOffset.TryParse(r.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var until) && until > _time.GetUtcNow())
            _support.Set(until);
        _post(RefreshSupportMode);
    }

    // ---------------------------------------------------------------- export ----------------------------------------------------------------

    public bool ExportPanelOpen { get => _exportOpen; private set { if (Set(ref _exportOpen, value)) RaiseExportCommands(); } }
    public bool IsExporting { get => _exporting; private set { if (Set(ref _exporting, value)) RaiseExportCommands(); } }
    public string ExportStatus { get => _exportStatus; private set => Set(ref _exportStatus, value); }
    public ObservableCollection<string> PlanEntries { get; } = new();
    public string PlanSummary => _plan is null ? "" : UiText.Format("diag.export.plan.summary", _plan.LogFiles, DiagnosticsUiText.Size(_plan.LogBytes), _plan.VoiceTakes);
    public bool HasVoiceTakes { get => _hasTakes; private set => Set(ref _hasTakes, value); }
    public bool HasSupportText { get => _hasText; private set => Set(ref _hasText, value); }
    public string VoiceTakesLabel => UiText.Format("diag.export.takes", _plan?.VoiceTakes ?? 0);
    public string VoiceTakesNote => _plan is not null && !_hasTakes ? UiText.Get("diag.export.none.takes") : "";
    public string SupportTextNote => _plan is not null && !_hasText ? UiText.Get("diag.export.none.text") : "";

    /// <summary>Unticked by default; only the person ticks them. They are applied only when the plan says such a thing exists on this PC.</summary>
    public bool IncludeVoiceTakes { get => _takes; set => Set(ref _takes, value && _hasTakes); }
    public bool IncludeSupportText { get => _text; set => Set(ref _text, value && _hasText); }

    public bool ExportOk { get; private set; }
    public bool ExportBlocked => Blocked.Count > 0;
    public string ExportResultText { get => _exportResult; private set => Set(ref _exportResult, value); }
    public ObservableCollection<BlockedRowViewModel> Blocked { get; } = new();
    public string BlockedTitle => UiText.Get("diag.export.blocked.title");
    public string BlockedText => UiText.Get("diag.export.blocked.text");
    public string ExportedPath { get; private set; } = "";

    private void RaiseExportCommands()
    {
        ((RelayCommand)ExportCommand).RaiseCanExecuteChanged(); ((RelayCommand)ConfirmExportCommand).RaiseCanExecuteChanged(); ((RelayCommand)CancelExportCommand).RaiseCanExecuteChanged();
    }

    /// <summary>Step 1: shows what the zip will contain and ASKS about voice recordings and recognised text (both off). Nothing is written yet.</summary>
    public async Task BeginExportAsync()
    {
        var svc = _svc; if (svc is null || _exporting) return;
        ClearResult();
        ExportPlan? plan = null; string? failure = null;
        try { plan = await Task.Run(() => svc.PlanExport()).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { failure = ex.GetType().Name; }
        _post(() =>
        {
            if (plan is null) { ExportStatus = UiText.Format("diag.export.plan.fail", failure ?? "-"); return; }
            ExportStatus = ""; _plan = plan;
            PlanEntries.Clear(); foreach (var e in plan.Entries) PlanEntries.Add(e);
            HasVoiceTakes = plan.VoiceTakes > 0; HasSupportText = plan.HasSupportText;
            _takes = false; _text = false; Raise(nameof(IncludeVoiceTakes)); Raise(nameof(IncludeSupportText));
            foreach (var n in new[] { nameof(PlanSummary), nameof(VoiceTakesLabel), nameof(VoiceTakesNote), nameof(SupportTextNote) }) Raise(n);
            ExportPanelOpen = true;
        });
    }

    public void CancelExport() { ExportPanelOpen = false; ExportStatus = ""; }

    /// <summary>Step 2: native Save dialog, then the export with exactly the ticks the person made. Cancelling the dialog keeps the panel open.</summary>
    public async Task ConfirmExportAsync()
    {
        var svc = _svc; if (svc is null || !_exportOpen || _exporting) return;
        var name = "vaani-diagnostics-" + _time.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip";
        string? path;
        try { path = _pickSavePath(name); }
        catch (Exception ex) when (ex is not OperationCanceledException) { ExportStatus = UiText.Format("diag.export.fail", ex.GetType().Name); return; }
        if (string.IsNullOrWhiteSpace(path)) return;                    // cancelled: nothing is written, the panel stays
        IsExporting = true; ExportStatus = UiText.Get("diag.export.running"); ClearResult();
        var options = new ExportOptions(path!, _takes, _text);
        ExportResult? res = null; string? failure = null;
        try { res = await svc.ExportAsync(options, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { failure = ex.GetType().Name + ": " + ex.Message; }
        _post(() =>
        {
            IsExporting = false; ExportStatus = "";
            if (res is null) { ShowExportError(failure ?? "-"); return; }
            if (res.Blocked.Count > 0)
            {
                foreach (var b in res.Blocked) Blocked.Add(new BlockedRowViewModel(b.Entry, b.Rule, b.Line));
                ExportOk = false; Raise(nameof(ExportOk)); Raise(nameof(ExportBlocked));
                ExportResultText = ""; ExportPanelOpen = false; return;
            }
            if (!res.Ok) { ShowExportError(res.Error ?? "-"); return; }
            ExportOk = true; ExportedPath = res.ZipPath ?? path!; Raise(nameof(ExportOk)); Raise(nameof(ExportedPath));
            ExportResultText = UiText.Format("diag.export.ok", ExportedPath, DiagnosticsUiText.Size(res.ZipBytes), res.Entries.Count);
            ExportPanelOpen = false;
        });
    }

    private void ShowExportError(string why) { ExportOk = false; Raise(nameof(ExportOk)); ExportResultText = UiText.Format("diag.export.fail", DiagnosticsUiText.Scrub(why)); }

    private void ClearResult()
    {
        ExportOk = false; ExportResultText = ""; Blocked.Clear(); ExportedPath = "";
        Raise(nameof(ExportOk)); Raise(nameof(ExportBlocked)); Raise(nameof(ExportedPath));
    }

    // ---------------------------------------------------------------- health check ----------------------------------------------------------------

    public ObservableCollection<HealthRowViewModel> HealthRows { get; } = new();
    public string HealthSummary { get => _healthSummary; private set => Set(ref _healthSummary, value); }
    public string HealthSummaryTone { get; private set; } = StatusTone.Muted;
    public bool HealthRunning { get => _healthRunning; private set { if (Set(ref _healthRunning, value)) { ((RelayCommand)HealthCheckCommand).RaiseCanExecuteChanged(); Raise(nameof(HealthRunningText)); } } }
    public string HealthRunningText => _healthRunning ? UiText.Get("diag.health.running") : "";

    public async Task RunHealthAsync()
    {
        var svc = _svc; if (svc is null || _healthRunning) return;
        HealthRunning = true;
        IReadOnlyList<HealthItem>? items = null; string? failure = null;
        try { items = await svc.RunHealthCheckAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { failure = ex.GetType().Name; }
        _post(() =>
        {
            HealthRunning = false;
            if (items is null) { HealthRows.Clear(); _healthItems = Array.Empty<HealthItem>(); HealthSummary = UiText.Format("diag.health.fail", failure ?? "-"); HealthSummaryTone = StatusTone.Bad; Raise(nameof(HealthSummaryTone)); return; }
            _healthItems = items; BuildHealth();
        });
    }

    private void BuildHealth()
    {
        HealthRows.Clear();
        foreach (var i in _healthItems) HealthRows.Add(new HealthRowViewModel(i));
        var g = _healthItems.Count(i => i.Status == HealthStatus.Green); var a = _healthItems.Count(i => i.Status == HealthStatus.Amber); var r = _healthItems.Count(i => i.Status == HealthStatus.Red);
        HealthSummary = _healthItems.Count == 0 ? UiText.Get("diag.health.empty") : UiText.Format("diag.health.summary", g, a, r);
        HealthSummaryTone = r > 0 ? StatusTone.Bad : a > 0 ? StatusTone.Warn : _healthItems.Count == 0 ? StatusTone.Muted : StatusTone.Ok;
        Raise(nameof(HealthSummaryTone));
    }

    // ---------------------------------------------------------------- language ----------------------------------------------------------------

    private void OnLanguageChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _post(() =>
        {
            foreach (var n in new[]
            {
                nameof(UnavailableText), nameof(LogFolderLine), nameof(SupportChipText), nameof(VoiceTakesLabel), nameof(VoiceTakesNote), nameof(SupportTextNote), nameof(PlanSummary),
                nameof(BlockedTitle), nameof(BlockedText), nameof(HealthRunningText), nameof(LevelOptions),
            }) Raise(n);
            if (_healthItems.Count > 0) BuildHealth();
            var blocked = Blocked.ToList(); Blocked.Clear(); foreach (var b in blocked) Blocked.Add(b);
        });
    }

    // ---------------------------------------------------------------- defaults (native dialogs / explorer) ----------------------------------------------------------------

    private static string? DefaultPickSavePath(string suggested)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = UiText.Get("diag.export.saveas.title"), FileName = suggested, DefaultExt = ".zip", AddExtension = true,
            Filter = UiText.Get("diag.export.saveas.filter"), OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    private static void DefaultOpenFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = false })?.Dispose();
}
