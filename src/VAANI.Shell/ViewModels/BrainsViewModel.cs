// BR 2026-12-19: the Brains page. One card per provider (OpenRouter, Gemini, Claude, OpenAI, Custom endpoint) with the enable switch, a masked key box (the text goes as a
// SecureString into the DPAPI secret store and is never shown back: only "key saved"), the model box with suggestions, a Test button (ONE tiny real call through the
// gateway code, typed result) and the priority order (up / down). The first working brain in the list answers; the next is the fallback.
using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Wiring;

namespace VAANI.Shell.ViewModels;

public sealed class BrainCardViewModel : ObservableBase
{
    private readonly BrainsViewModel _owner;
    private bool _enabled, _keySaved, _testing, _testOk, _loading;
    private string _model = "", _baseUrl = "", _status = "", _testText = "";
    private int _index;

    internal BrainCardViewModel(BrainsViewModel owner, BrainCardState s)
    {
        _owner = owner;
        Id = s.Id; Name = s.Name; IsCustom = s.IsCustom; KeyHint = s.KeyHint; ListedOn = s.ListedOn; Suggested = s.SuggestedModels.Where(m => !m.StartsWith("(")).ToList();
        TestCommand = new RelayCommand(() => _ = TestAsync(), () => !_testing);
        RemoveKeyCommand = new RelayCommand(() => _ = owner.RemoveKeyAsync(this), () => _keySaved);
        SaveModelCommand = new RelayCommand(() => _ = owner.SaveModelAsync(this), () => _model.Trim().Length > 0);
        SaveUrlCommand = new RelayCommand(() => _ = owner.SaveUrlAsync(this));
        UseSuggestionCommand = new RelayCommand(p => { if (p is string m) { Model = m; _ = owner.SaveModelAsync(this); } });
        MoveUpCommand = new RelayCommand(() => _ = owner.MoveAsync(this, -1));
        MoveDownCommand = new RelayCommand(() => _ = owner.MoveAsync(this, +1));
        Apply(s);
    }

    public string Id { get; }
    public string Name { get; }
    public bool IsCustom { get; }
    public string KeyHint { get; }
    public string ListedOn { get; }
    public IReadOnlyList<string> Suggested { get; }
    public string NoteText => UiText.Get("brains.card." + Id + ".note");
    public string KeyHintText => IsCustom ? UiText.Get("brains.key.optional") : UiText.Format("brains.key.hint", KeyHint);
    public string SuggestText => UiText.Format("brains.model.suggest", ListedOn);
    public string UrlHintText => UiText.Format("brains.url.hint", string.Join("  |  ", BrainCatalog.CustomExamples.Select(e => e.Name + " " + e.Url)));
    public bool HasSuggestions => Suggested.Count > 0;

    public RelayCommand TestCommand { get; }
    public RelayCommand RemoveKeyCommand { get; }
    public RelayCommand SaveModelCommand { get; }
    public RelayCommand SaveUrlCommand { get; }
    public RelayCommand UseSuggestionCommand { get; }
    public RelayCommand MoveUpCommand { get; }
    public RelayCommand MoveDownCommand { get; }

    public int Index { get => _index; internal set { if (Set(ref _index, value)) { Raise(nameof(PriorityText)); Raise(nameof(CanMoveUp)); Raise(nameof(CanMoveDown)); } } }
    public string PriorityText => UiText.Format("brains.priority", _index + 1);
    public bool CanMoveUp => _index > 0;
    public bool CanMoveDown => _index < _owner.Cards.Count - 1;
    internal void RaiseMoves() { Raise(nameof(CanMoveDown)); Raise(nameof(CanMoveUp)); }

    /// <summary>The enable switch. Writes through the port; a refusal (no key, no address ...) switches it back and says why.</summary>
    public bool Enabled
    {
        get => _enabled;
        set { if (Set(ref _enabled, value) && !_loading) _ = _owner.SetEnabledAsync(this, value); }
    }

    public bool KeySaved { get => _keySaved; internal set { if (Set(ref _keySaved, value)) { Raise(nameof(KeyStateText)); RemoveKeyCommand.RaiseCanExecuteChanged(); } } }
    public string KeyStateText => UiText.Get(_keySaved ? "brains.key.saved" : "brains.key.none");

    public string Model { get => _model; set { if (Set(ref _model, value ?? "")) { SaveModelCommand.RaiseCanExecuteChanged(); Raise(nameof(IsReasoning)); Raise(nameof(ReasoningBadge)); } } }
    public string BaseUrl { get => _baseUrl; set => Set(ref _baseUrl, value ?? ""); }

    /// <summary>The typed model id looks like a reasoning ("thinking") model: slow for chat.</summary>
    public bool IsReasoning => BrainCatalog.LooksLikeReasoning(_model);
    public string ReasoningBadge => UiText.Get("brains.badge.reasoning");
    public string ReasoningTip => UiText.Get("brains.badge.reasoning.tip");

    public string Status { get => _status; internal set => Set(ref _status, value); }
    public string TestResultText { get => _testText; internal set => Set(ref _testText, value); }
    public bool TestOk { get => _testOk; internal set => Set(ref _testOk, value); }
    public bool IsTesting { get => _testing; internal set { if (Set(ref _testing, value)) { TestCommand.RaiseCanExecuteChanged(); Raise(nameof(TestLabel)); } } }
    public string TestLabel => UiText.Get(_testing ? "brains.testing" : "brains.test");

    internal void Apply(BrainCardState s)
    {
        _loading = true;
        try { Enabled = s.Enabled; KeySaved = s.KeySaved; if (!IsCustom || s.BaseUrl.Length > 0 || _baseUrl.Length == 0) BaseUrl = s.BaseUrl; Model = s.Model; }
        finally { _loading = false; }
    }

    internal void SilentEnabled(bool on) { _loading = true; try { Enabled = on; } finally { _loading = false; } }

    internal void RefreshTexts()
    {
        foreach (var n in new[] { nameof(NoteText), nameof(KeyHintText), nameof(SuggestText), nameof(UrlHintText), nameof(KeyStateText), nameof(PriorityText), nameof(ReasoningBadge), nameof(ReasoningTip), nameof(TestLabel) }) Raise(n);
    }

    private async Task TestAsync()
    {
        IsTesting = true; TestResultText = ""; TestOk = false;
        PortResult<BrainTestResult> r;
        try { r = await _owner.Port.TestBrainAsync(Id, _model, _baseUrl, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { r = new PortResult<BrainTestResult>(false, ex.GetType().Name, null); }
        _owner.Post(() =>
        {
            IsTesting = false;
            if (!r.IsAvailable || r.Value is null) { TestOk = false; TestResultText = UiText.Format("brains.test.other", r.UnavailableReason); return; }
            TestOk = r.Value.Ok;
            TestResultText = BrainsViewModel.Describe(r.Value);
        });
    }
}

public sealed class BrainsViewModel : ObservableBase
{
    private readonly ISettingsPort _port;
    private readonly Action<Action> _post;
    private bool _anyOn = true;
    private string _notice = "";

    public BrainsViewModel(ISettingsPort port, Action<Action>? post = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _post = Poster(post);
        UiText.LanguageChanged += () => _post(() => { foreach (var c in Cards) c.RefreshTexts(); Raise(nameof(NoneText)); });
    }

    internal ISettingsPort Port => _port;
    internal void Post(Action a) => _post(a);

    public ObservableCollection<BrainCardViewModel> Cards { get; } = new();
    public string Notice { get => _notice; private set => Set(ref _notice, value); }
    public bool NoneOn { get => !_anyOn; }
    public string NoneText => UiText.Get("brains.none");

    public async Task LoadAsync(CancellationToken ct = default)
    {
        PortResult<BrainsState> r;
        try { r = await _port.LoadBrainsAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { r = new PortResult<BrainsState>(false, ex.GetType().Name, null); }
        _post(() =>
        {
            if (!r.IsAvailable || r.Value is null) { Notice = UiText.Format("brains.status.unavailable", r.UnavailableReason); return; }
            Notice = "";
            foreach (var s in r.Value.Cards)
            {
                var existing = Cards.FirstOrDefault(c => c.Id == s.Id);
                if (existing is null) Cards.Add(new BrainCardViewModel(this, s)); else existing.Apply(s);
            }
            // keep the stored order
            for (var i = 0; i < r.Value.Cards.Count; i++)
            {
                var at = Cards.ToList().FindIndex(c => c.Id == r.Value.Cards[i].Id);
                if (at != i && at >= 0) Cards.Move(at, i);
            }
            Reindex();
        });
    }

    private void Reindex()
    {
        for (var i = 0; i < Cards.Count; i++) Cards[i].Index = i;
        foreach (var c in Cards) c.RaiseMoves();
        var any = Cards.Any(c => c.Enabled);
        if (any != _anyOn) { _anyOn = any; Raise(nameof(NoneOn)); }
    }

    internal static string Describe(BrainTestResult t) => t.Kind switch
    {
        BrainTestKind.Ok when t.Slow => UiText.Format("brains.test.slow", (t.LatencyMs / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), t.Model),
        BrainTestKind.Ok => UiText.Format("brains.test.ok", t.LatencyMs, t.Model),
        BrainTestKind.EmptyAnswer => UiText.Format("brains.test.empty", t.LatencyMs),
        BrainTestKind.BadKey => UiText.Format("brains.test.badkey", t.HttpStatus?.ToString() ?? "-"),
        BrainTestKind.Busy => UiText.Get("brains.test.busy"),
        BrainTestKind.Network => UiText.Get("brains.test.network"),
        BrainTestKind.ModelNotFound => UiText.Format("brains.test.model", t.HttpStatus?.ToString() ?? "-"),
        BrainTestKind.Timeout => UiText.Get("brains.test.timeout"),
        BrainTestKind.MissingKey => UiText.Get("brains.test.nokey"),
        BrainTestKind.NoModel => UiText.Get("brains.test.nomodel"),
        BrainTestKind.BadAddress => UiText.Format("brains.test.address", t.Detail ?? ""),
        BrainTestKind.Refused => UiText.Format("brains.test.refused", t.Detail ?? ""),
        _ => UiText.Format("brains.test.other", (t.HttpStatus is { } s ? "HTTP " + s + ": " : "") + (t.Detail ?? "")),
    };

    private void Result(BrainCardViewModel c, PortResult r) =>
        _post(() => c.Status = r.IsAvailable ? UiText.Get("brains.status.saved") : UiText.Format("brains.status.failed", r.UnavailableReason));

    /// <summary>Saves the key typed in the card's PasswordBox. The box is cleared by the view before this call; the SecureString is disposed here.</summary>
    public async Task SaveKeyAsync(BrainCardViewModel c, SecureString key)
    {
        PortResult r;
        using (key)
        {
            if (key.Length == 0) { _post(() => c.Status = UiText.Format("brains.status.failed", "the key is empty")); return; }
            try { r = await _port.SaveBrainKeyAsync(c.Id, key, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { r = new PortResult(false, ex.GetType().Name); }
        }
        if (r.IsAvailable) _post(() => c.KeySaved = true);
        Result(c, r);
    }

    internal async Task RemoveKeyAsync(BrainCardViewModel c)
    {
        var r = await _port.RemoveBrainKeyAsync(c.Id, CancellationToken.None).ConfigureAwait(false);
        if (r.IsAvailable) _post(() => { c.KeySaved = false; c.SilentEnabled(false); Reindex(); });
        Result(c, r);
    }

    internal async Task SetEnabledAsync(BrainCardViewModel c, bool on)
    {
        // an address typed but not saved yet is saved first (the custom endpoint)
        if (on && c.IsCustom) await _port.SetBrainBaseUrlAsync(c.Id, c.BaseUrl, CancellationToken.None).ConfigureAwait(false);
        if (on) await _port.SetBrainModelAsync(c.Id, c.Model, CancellationToken.None).ConfigureAwait(false);
        var r = await _port.SetBrainEnabledAsync(c.Id, on, CancellationToken.None).ConfigureAwait(false);
        _post(() =>
        {
            if (!r.IsAvailable) { c.SilentEnabled(!on); c.Status = UiText.Format("brains.status.failed", r.UnavailableReason); }
            else c.Status = UiText.Get("brains.status.saved");
            Reindex();
        });
    }

    internal async Task SaveModelAsync(BrainCardViewModel c) => Result(c, await _port.SetBrainModelAsync(c.Id, c.Model, CancellationToken.None).ConfigureAwait(false));

    internal async Task SaveUrlAsync(BrainCardViewModel c) => Result(c, await _port.SetBrainBaseUrlAsync(c.Id, c.BaseUrl, CancellationToken.None).ConfigureAwait(false));

    internal async Task MoveAsync(BrainCardViewModel c, int delta)
    {
        var from = Cards.IndexOf(c); var to = from + delta;
        if (from < 0 || to < 0 || to >= Cards.Count) return;
        _post(() => { Cards.Move(from, to); Reindex(); });
        var r = await _port.SetBrainOrderAsync(Cards.Select(x => x.Id).ToList(), CancellationToken.None).ConfigureAwait(false);
        Result(c, r);
    }
}
