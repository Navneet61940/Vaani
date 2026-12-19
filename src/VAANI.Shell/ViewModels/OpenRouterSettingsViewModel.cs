// FX 2026-12-14 (D, owner: "test with OpenRouter key ... able to select model too"): the OpenRouter card of Settings > Brain & internet.
//   - key box (PasswordBox in the view; the text goes as a SecureString into the DPAPI secret store, the box is cleared at once; never shown or logged)
//     + "Remove key";
//   - the model picker: the public list (live / 24 h cache / offline built-in), search, filters (free / cheap / long context / JSON / tools), sort by
//     recommended / price / name, rows with id, price per 1M tokens, context length and a "Recommended for Vaani" badge; "Use" chooses a model at once;
//   - "Test this model" (one tiny request through the app's provider code: latency + OK or a plain error);
//   - the owner switch "Use OpenRouter as Vaani's brain" (Normal-privacy turns only; private ones stay on this computer) and the privacy text.
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Wiring;

namespace VAANI.Shell.ViewModels;

/// <summary>One row of the model picker.</summary>
public sealed class OpenRouterModelRowViewModel : ObservableBase
{
    private bool _current;
    internal OpenRouterModelRowViewModel(OpenRouterModel m, Action<OpenRouterModelRowViewModel> use)
    {
        Model = m;
        UseCommand = new RelayCommand(() => use(this));
    }

    public OpenRouterModel Model { get; }
    public string Id => Model.Id;
    public string Name => Model.Name;
    public string PriceText => Price(Model);
    public string ContextText => Model.ContextLength is { } c ? UiText.Format("hub.or.context", c >= 1000 ? (c / 1000).ToString(CultureInfo.InvariantCulture) + "K" : c.ToString(CultureInfo.InvariantCulture)) : "";
    public bool Recommended => Model.Recommended;
    public bool Json => Model.SupportsJson;
    public bool Tools => Model.SupportsTools;
    public bool Free => Model.IsFree;
    public bool Thinking => Model.IsThinking;
    public string ThinkingText => Model.IsThinking ? UiText.Get("hub.or.thinking") : "";
    public bool IsCurrent { get => _current; internal set { if (Set(ref _current, value)) Raise(nameof(UseLabel)); } }
    public string UseLabel => UiText.Get(_current ? "hub.or.inuse" : "hub.or.use");
    public string UseAutomationName => UiText.Format("hub.or.use.label", Id);
    public string AutomationId => "OpenRouterModel_" + new string(Id.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
    public string UseAutomationId => "Use_" + AutomationId;
    public RelayCommand UseCommand { get; }

    /// <summary>"$0.024 in / $0.144 out per 1M tokens", "free", or "price unknown" (offline list).</summary>
    public static string Price(OpenRouterModel m)
    {
        if (m.IsFree) return UiText.Get("hub.or.free");
        if (m.PromptPerMillion is not { } i || m.CompletionPerMillion is not { } o) return UiText.Get("hub.or.price.unknown");
        return UiText.Format("hub.or.price", Usd(i), Usd(o));
    }

    private static string Usd(decimal d) => "$" + (d >= 10 ? d.ToString("0.##", CultureInfo.InvariantCulture) : d.ToString("0.###", CultureInfo.InvariantCulture));

    internal void RefreshTexts() { Raise(nameof(PriceText)); Raise(nameof(ContextText)); Raise(nameof(UseLabel)); Raise(nameof(UseAutomationName)); }
}

public sealed class OpenRouterSettingsViewModel : ObservableBase
{
    /// <summary>At most this many rows are shown at once (the search narrows the list).</summary>
    public const int MaxRows = 60;

    private readonly ISettingsPort _port;
    private readonly Action<Action> _post;
    private OpenRouterModelList? _list;
    private string _search = "", _model = OpenRouterModels.DefaultModel, _status = "", _keyStatus = "", _modelStatus = "", _testText = "", _brainStatus = "", _manualId = "";
    private bool _freeConsent;
    private bool _available, _keySaved, _brainOn, _free, _cheap, _long, _json, _tools, _loading, _testing, _testOk;
    private OpenRouterSort _sort = OpenRouterSort.Recommended;
    private int _total;

    public OpenRouterSettingsViewModel(ISettingsPort port, Action<Action>? post = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _post = post ?? (a => a());
        RefreshCommand = new RelayCommand(() => _ = LoadAsync(refreshList: true));
        TestCommand = new RelayCommand(() => _ = TestAsync(), () => !_testing && _available);
        RemoveKeyCommand = new RelayCommand(() => _ = RemoveKeyAsync(), () => _keySaved);
        UseTypedIdCommand = new RelayCommand(() => _ = UseAsync(_manualId), () => _manualId.Trim().Length > 0);
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
    }

    public ObservableCollection<OpenRouterModelRowViewModel> Rows { get; } = new();
    public RelayCommand RefreshCommand { get; }
    public RelayCommand TestCommand { get; }
    public RelayCommand RemoveKeyCommand { get; }
    public RelayCommand UseTypedIdCommand { get; }
    public RelayCommand ClearSearchCommand { get; }

    public bool IsAvailable { get => _available; private set { if (Set(ref _available, value)) TestCommand.RaiseCanExecuteChanged(); } }
    public string ListStatus { get => _status; private set => Set(ref _status, value); }
    public string KeyStatus { get => _keyStatus; private set => Set(ref _keyStatus, value); }
    public string ModelStatus { get => _modelStatus; private set => Set(ref _modelStatus, value); }
    public string BrainStatus { get => _brainStatus; private set => Set(ref _brainStatus, value); }
    public string TestResultText { get => _testText; private set => Set(ref _testText, value); }
    public bool TestOk { get => _testOk; private set => Set(ref _testOk, value); }
    public bool IsTesting { get => _testing; private set { if (Set(ref _testing, value)) TestCommand.RaiseCanExecuteChanged(); } }
    public bool KeySaved { get => _keySaved; private set { if (Set(ref _keySaved, value)) { Raise(nameof(KeyStateText)); RemoveKeyCommand.RaiseCanExecuteChanged(); } } }
    public string KeyStateText => UiText.Get(_keySaved ? "hub.or.key.saved" : "hub.or.key.none");
    public string SelectedModel { get => _model; private set { if (Set(ref _model, value)) { foreach (var r in Rows) r.IsCurrent = string.Equals(r.Id, value, StringComparison.OrdinalIgnoreCase); Raise(nameof(SelectedModelText)); Raise(nameof(IsFreeSelected)); } } }
    public string SelectedModelText => UiText.Format("hub.or.current", _model);
    public string ShownText => _total > Rows.Count ? UiText.Format("hub.or.shown", Rows.Count, _total) : UiText.Format("hub.or.count", _total);
    public string ManualId { get => _manualId; set { if (Set(ref _manualId, value ?? "")) UseTypedIdCommand.RaiseCanExecuteChanged(); } }

    /// <summary>The owner switch "Use OpenRouter as Vaani's brain" (default off). Writes through the port; a refusal (no key) goes back.</summary>
    public bool BrainOn
    {
        get => _brainOn;
        set { if (Set(ref _brainOn, value) && !_loading) _ = SetBrainAsync(value); }
    }

    /// <summary>The extra consent for FREE models (their serving provider's data policy is unknown); default off.</summary>
    public bool FreeConsent
    {
        get => _freeConsent;
        set { if (Set(ref _freeConsent, value) && !_loading) _ = SetFreeConsentAsync(value); }
    }

    /// <summary>True when the chosen model is a free one (the free-model privacy note and consent are shown).</summary>
    public bool IsFreeSelected => CloudBrainRoute.IsFreeModel(_model);

    private async Task SetFreeConsentAsync(bool on)
    {
        PortResult r;
        try { r = await _port.SetOpenRouterFreeConsentAsync(on, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { r = new PortResult(false, ex.GetType().Name); }
        _post(() => { if (!r.IsAvailable) { BrainStatus = UiText.Format("hub.or.brain.failed", r.UnavailableReason); _loading = true; try { FreeConsent = !on; } finally { _loading = false; } } });
    }

    public string SearchText { get => _search; set { if (Set(ref _search, value ?? "")) ApplyFilter(); } }
    public bool FilterFree { get => _free; set { if (Set(ref _free, value)) ApplyFilter(); } }
    public bool FilterCheap { get => _cheap; set { if (Set(ref _cheap, value)) ApplyFilter(); } }
    public bool FilterLongContext { get => _long; set { if (Set(ref _long, value)) ApplyFilter(); } }
    public bool FilterJson { get => _json; set { if (Set(ref _json, value)) ApplyFilter(); } }
    public bool FilterTools { get => _tools; set { if (Set(ref _tools, value)) ApplyFilter(); } }
    public bool SortRecommended { get => _sort == OpenRouterSort.Recommended; set { if (value) SetSort(OpenRouterSort.Recommended); } }
    public bool SortPrice { get => _sort == OpenRouterSort.PriceLowFirst; set { if (value) SetSort(OpenRouterSort.PriceLowFirst); } }
    public bool SortName { get => _sort == OpenRouterSort.Name; set { if (value) SetSort(OpenRouterSort.Name); } }

    private void SetSort(OpenRouterSort s)
    {
        if (_sort == s) return;
        _sort = s;
        Raise(nameof(SortRecommended)); Raise(nameof(SortPrice)); Raise(nameof(SortName));
        ApplyFilter();
    }

    private int _loadStarted;

    /// <summary>Loads once, when the card is first shown (no store read or network call while the card is hidden).</summary>
    public void EnsureLoaded()
    {
        if (System.Threading.Interlocked.Exchange(ref _loadStarted, 1) == 0) _ = LoadAsync();
    }

    public async Task LoadAsync(bool refreshList = false, CancellationToken ct = default)
    {
        System.Threading.Interlocked.Exchange(ref _loadStarted, 1);
        PortResult<OpenRouterCardState> r;
        try { r = await _port.LoadOpenRouterAsync(refreshList, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { r = new(false, "the OpenRouter card could not load (" + ex.GetType().Name + ")", null); }
        _post(() => Apply(r));
    }

    /// <summary>Shows a loaded state (public for the screenshot self-test and tests).</summary>
    public void Apply(PortResult<OpenRouterCardState> r)
    {
        if (!r.IsAvailable || r.Value is null) { IsAvailable = false; ListStatus = r.UnavailableReason; return; }
        var s = r.Value;
        IsAvailable = true;
        _list = s.List;
        KeySaved = s.KeySaved;
        _loading = true;
        try { BrainOn = s.BrainOn; FreeConsent = s.FreeConsent; } finally { _loading = false; }
        _model = s.Model; Raise(nameof(SelectedModelText)); Raise(nameof(IsFreeSelected));
        ListStatus = s.List.Source switch
        {
            OpenRouterListSource.Live => UiText.Format("hub.or.list.live", s.List.Models.Count),
            OpenRouterListSource.Cache => UiText.Format("hub.or.list.cache", s.List.Models.Count, s.List.FetchedAt?.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture) ?? "?"),
            _ => UiText.Get("hub.or.list.offline"),
        } + (s.List.Problem is { Length: > 0 } p && s.List.Source != OpenRouterListSource.Live ? " (" + p + ")" : "");
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (_list is null) return;
        var all = OpenRouterModels.Filter(_list.Models, new OpenRouterFilter(_search, _free, _cheap, _long, _json, _tools, _sort));
        _total = all.Count;
        Rows.Clear();
        foreach (var m in all.Take(MaxRows))
            Rows.Add(new OpenRouterModelRowViewModel(m, row => _ = UseAsync(row.Id)) { IsCurrent = string.Equals(m.Id, _model, StringComparison.OrdinalIgnoreCase) });
        Raise(nameof(ShownText));
    }

    /// <summary>Chooses a model (live: the gateway reloads with it).</summary>
    public async Task UseAsync(string id)
    {
        PortResult r;
        try { r = await _port.SetOpenRouterModelAsync(id, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { r = new PortResult(false, ex.GetType().Name); }
        _post(() =>
        {
            if (r.IsAvailable) { SelectedModel = OpenRouterModels.NormalizeId(id) ?? id.Trim(); ModelStatus = UiText.Format("hub.or.model.saved", SelectedModel); TestResultText = ""; }
            else ModelStatus = UiText.Format("hub.or.model.failed", r.UnavailableReason);
        });
    }

    /// <summary>The key, as a SecureString from the PasswordBox (ownership passes here; disposed after the call).</summary>
    public async Task SaveKeyAsync(SecureString key)
    {
        using (key)
        {
            if (key.Length == 0) { _post(() => KeyStatus = UiText.Get("hub.or.key.empty")); return; }
            PortResult r;
            try { r = await _port.SaveOpenRouterKeyAsync(key, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { r = new PortResult(false, ex.GetType().Name); }
            _post(() => { if (r.IsAvailable) KeySaved = true; KeyStatus = r.IsAvailable ? UiText.Get("hub.or.key.stored") : UiText.Format("hub.or.key.failed", r.UnavailableReason); });
        }
    }

    public async Task RemoveKeyAsync()
    {
        PortResult r;
        try { r = await _port.RemoveOpenRouterKeyAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { r = new PortResult(false, ex.GetType().Name); }
        _post(() =>
        {
            if (r.IsAvailable) { KeySaved = false; _loading = true; try { BrainOn = false; } finally { _loading = false; } }
            KeyStatus = r.IsAvailable ? UiText.Get("hub.or.key.removed") : UiText.Format("hub.or.key.failed", r.UnavailableReason);
        });
    }

    private async Task SetBrainAsync(bool on)
    {
        PortResult r;
        try { r = await _port.SetOpenRouterBrainAsync(on, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { r = new PortResult(false, ex.GetType().Name); }
        _post(() =>
        {
            if (r.IsAvailable) { BrainStatus = UiText.Get(on ? "hub.or.brain.on" : "hub.or.brain.off"); return; }
            BrainStatus = UiText.Format("hub.or.brain.failed", r.UnavailableReason);
            _loading = true; try { BrainOn = !on; } finally { _loading = false; }   // a refused switch goes back
        });
    }

    public async Task TestAsync()
    {
        var model = _model;
        _post(() => { IsTesting = true; TestResultText = UiText.Format("hub.or.test.running", model); TestOk = false; });
        PortResult<OpenRouterTestResult> r;
        try { r = await _port.TestOpenRouterModelAsync(model, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { r = new(false, ex.GetType().Name, null); }
        _post(() =>
        {
            IsTesting = false;
            if (!r.IsAvailable || r.Value is null) { TestOk = false; TestResultText = UiText.Format("hub.or.test.failed", model, r.UnavailableReason); return; }
            TestOk = r.Value.Ok;
            TestResultText = r.Value.Ok ? UiText.Format("hub.or.test.ok", r.Value.Model, r.Value.LatencyMs) : UiText.Format("hub.or.test.failed", model, r.Value.Error ?? "?");
        });
    }

    internal void RefreshTexts()
    {
        foreach (var r in Rows) r.RefreshTexts();
        foreach (var n in new[] { nameof(KeyStateText), nameof(SelectedModelText), nameof(ShownText) }) Raise(n);
    }
}

/// <summary>FX 2026-12-14 (E6): the news feeds and the weather city of Settings > Brain &amp; internet (settings news.feeds / weather.city).</summary>
public sealed class NewsFeedsSettingsViewModel : ObservableBase
{
    private readonly ISettingsPort _port;
    private readonly Action<Action> _post;
    private string _feeds = "", _city = "", _status = "";

    public NewsFeedsSettingsViewModel(ISettingsPort port, Action<Action>? post = null)
    {
        _port = port; _post = post ?? (a => a());
        SaveCommand = new RelayCommand(() => _ = SaveAsync());
        ResetCommand = new RelayCommand(() => FeedsText = string.Join("\n", VAANI.Wiring.Research.PublicDataLookup.DefaultFeeds));
    }

    public RelayCommand SaveCommand { get; }
    public RelayCommand ResetCommand { get; }
    public string FeedsText { get => _feeds; set => Set(ref _feeds, value ?? ""); }
    public string CityText { get => _city; set => Set(ref _city, value ?? ""); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public int FeedCount => VAANI.Wiring.Research.PublicDataLookup.ParseFeeds(_feeds).Count;

    private int _loadStarted;

    /// <summary>Loads once, when the card is first shown (no store read while the card is hidden).</summary>
    public void EnsureLoaded()
    {
        if (System.Threading.Interlocked.Exchange(ref _loadStarted, 1) == 0) _ = LoadAsync();
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        System.Threading.Interlocked.Exchange(ref _loadStarted, 1);
        var f = await _port.ReadSettingAsync(VAANI.Wiring.Research.PublicDataLookup.FeedsSettingKey, ct).ConfigureAwait(false);
        var c = await _port.ReadSettingAsync(VAANI.Wiring.Research.PublicDataLookup.CitySettingKey, ct).ConfigureAwait(false);
        _post(() =>
        {
            FeedsText = f.IsAvailable && !string.IsNullOrWhiteSpace(f.Value) ? f.Value! : string.Join("\n", VAANI.Wiring.Research.PublicDataLookup.DefaultFeeds);
            if (c.IsAvailable) CityText = c.Value ?? "";
        });
    }

    public async Task SaveAsync()
    {
        var a = await _port.SaveSettingAsync(VAANI.Wiring.Research.PublicDataLookup.FeedsSettingKey, _feeds, CancellationToken.None).ConfigureAwait(false);
        var b = a.IsAvailable ? await _port.SaveSettingAsync(VAANI.Wiring.Research.PublicDataLookup.CitySettingKey, _city.Trim(), CancellationToken.None).ConfigureAwait(false) : a;
        _post(() => Status = a.IsAvailable && b.IsAvailable ? UiText.Format("hub.news.saved", FeedCount) : UiText.Format("hub.news.failed", (a.IsAvailable ? b : a).UnavailableReason));
    }
}
