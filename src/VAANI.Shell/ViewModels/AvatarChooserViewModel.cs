// AVATAR CHOOSER (owner 2026-12-15): Settings > Look shows the avatar catalogue (Presence/AvatarCatalogue.cs) as cards: name, short description,
// the licence line read from the model file's own meta (or "unknown"), whether it can be used now, and a Select button. Select stores
// avatar.model.path (cleared for Vaani's default look) through the same path as the Apply button and the rendered presence reloads it live; when
// no renderer is attached (placeholder orb) the choice is stored and the card says it shows at the next start. The cards re-check the disk on
// "Check again" and before every Select, so a model that appears later (the Vaani model being made in Blender) becomes selectable honestly.
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using VAANI.Shell.Presence;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

/// <summary>One avatar card.</summary>
public sealed class AvatarChoiceCardViewModel : ObservableBase
{
    private AvatarProbe _probe;
    private bool _current, _busy;

    internal AvatarChoiceCardViewModel(AvatarCatalogueEntry entry, AvatarProbe probe, Func<AvatarChoiceCardViewModel, Task> select)
    {
        Entry = entry; _probe = probe;
        SelectCommand = new RelayCommand(() => _ = select(this), () => CanSelect && !_current && !_busy);
    }

    public AvatarCatalogueEntry Entry { get; }
    public AvatarProbe Probe { get => _probe; internal set { _probe = value; RefreshTexts(); } }
    public string Id => Entry.Id;
    public ICommand SelectCommand { get; }
    public string CardAutomationId => "AvatarChoice_" + Id;
    public string SelectAutomationId => "AvatarChoiceSelect_" + Id;

    public bool IsCurrent { get => _current; internal set { if (Set(ref _current, value)) RefreshTexts(); } }
    internal bool Busy { get => _busy; set { _busy = value; (SelectCommand as RelayCommand)?.RaiseCanExecuteChanged(); } }
    public bool CanSelect => _probe.CanSelect;

    public string NameText => Text(Entry.NameKey, Entry.Name, Entry.Id);
    public string DescriptionText => Text(Entry.DescriptionKey, Entry.Description, "");
    public string ModelNameText => _probe.ModelName is { Length: > 0 } n ? UiText.Format("avatar.chooser.modelname", n) : "";

    public string LicenceText => UiText.Format("avatar.chooser.licence", AvatarChooserText.Licence(_probe.Licence));

    public string AvailabilityText => AvatarChooserText.Availability(Entry, _probe);

    /// <summary>ok / warn / bad / info: the colour of the availability pill.</summary>
    public string AvailabilityTone => _probe.Availability switch
    {
        AvatarAvailability.Ready => "ok",
        AvatarAvailability.DefaultClay => "info",
        AvatarAvailability.NotBuiltYet => "warn",
        AvatarAvailability.NeedsConversion => "warn",
        _ => "bad",
    };

    public string SelectText => UiText.Get(_current ? "avatar.chooser.inuse" : "avatar.chooser.select");
    public string SelectAutomationName => UiText.Format("avatar.chooser.select.automation", NameText);

    private static string Text(string? key, string? literal, string fallback) =>
        key is { Length: > 0 } && UiText.Has(key) ? UiText.Get(key) : !string.IsNullOrWhiteSpace(literal) ? literal! : fallback;

    internal void RefreshTexts()
    {
        foreach (var n in new[] { nameof(NameText), nameof(DescriptionText), nameof(ModelNameText), nameof(LicenceText), nameof(AvailabilityText), nameof(AvailabilityTone),
                     nameof(SelectText), nameof(SelectAutomationName), nameof(CanSelect), nameof(Probe) }) Raise(n);
        (SelectCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }
}

/// <summary>The chooser: loads the catalogue lazily (first time the cards are read), marks the one in use, selects.</summary>
public sealed class AvatarChooserViewModel : ObservableBase, IDisposable
{
    private readonly AvatarSettingsViewModel _avatar;
    private readonly Action<Action> _post;
    private Func<AvatarCatalogueSource> _source = AvatarCatalogueSource.Product;
    private AvatarCatalogueSource? _src;
    private readonly ObservableCollection<AvatarChoiceCardViewModel> _cards = new();
    private bool _loaded;
    private string _status = "", _warning = "";
    private int _disposed;

    public AvatarChooserViewModel(AvatarSettingsViewModel avatar, Action<Action>? post = null)
    {
        _avatar = avatar ?? throw new ArgumentNullException(nameof(avatar));
        _post = Poster(post);
        RefreshCommand = new RelayCommand(() => Refresh());
        _avatar.PropertyChanged += OnAvatarChanged;
        UiText.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>Tests (and a second profile) point the chooser at another catalogue / override / avatar folder. Re-reads on next access.</summary>
    public void UseSource(Func<AvatarCatalogueSource> source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _loaded = false; _src = null;
        Refresh();
    }

    public ObservableCollection<AvatarChoiceCardViewModel> Cards { get { EnsureLoaded(); return _cards; } }
    public ICommand RefreshCommand { get; }
    public string StatusText { get => _status; private set => Set(ref _status, value); }
    /// <summary>The override file could not be read (shown, never hidden): the default list is used.</summary>
    public string WarningText { get => _warning; private set => Set(ref _warning, value); }
    public string Title => UiText.Get("avatar.chooser.title");
    public string Intro => UiText.Get(AvatarCatalogue.IsSaleBuild ? "avatar.chooser.intro.sale" : "avatar.chooser.intro");

    private void EnsureLoaded() { if (!_loaded) Refresh(); }

    /// <summary>Reads the catalogue and looks at every entry on disk again.</summary>
    public void Refresh()
    {
        _loaded = true;
        try { _src = _source(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _cards.Clear(); WarningText = UiText.Format("avatar.chooser.catalogue.fail", ex.Message); return;
        }
        AvatarCatalogueLoad load;
        try { load = AvatarCatalogue.Load(_src); }
        catch (FormatException ex) { _cards.Clear(); WarningText = UiText.Format("avatar.chooser.catalogue.fail", ex.Message); return; }
        WarningText = load.OverrideWarning is { } w ? UiText.Format("avatar.chooser.override.fail", w) : "";
        _cards.Clear();
        foreach (var e in load.Entries)
        {
            var p = AvatarCatalogue.Probe(e, _src);
            if (!AvatarCatalogue.Shown(e, p, _src.SaleBuild)) continue;
            _cards.Add(new AvatarChoiceCardViewModel(e, p, SelectAsync));
        }
        MarkCurrent();
        Raise(nameof(Cards));
    }

    /// <summary>The card whose model is the stored avatar.model.path (empty = the default card). A path chosen by Browse that is no card marks none.</summary>
    private void MarkCurrent()
    {
        var stored = _avatar.StoredModelPath.Trim().Trim('"');
        string? full = null;
        if (stored.Length > 0) { try { full = Path.GetFullPath(stored); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { full = stored; } }
        foreach (var c in _cards)
            c.IsCurrent = stored.Length == 0
                ? c.Entry.Kind == AvatarEntryKind.Default
                : c.Probe.ModelFile is { } f && string.Equals(f, full, StringComparison.OrdinalIgnoreCase);
    }

    public AvatarChoiceCardViewModel? Current => Cards.FirstOrDefault(c => c.IsCurrent);
    /// <summary>The card in use when the cards were already read (no disk access; null before the first read).</summary>
    public AvatarChoiceCardViewModel? CurrentIfLoaded => _loaded ? _cards.FirstOrDefault(c => c.IsCurrent) : null;

    /// <summary>Selects a card: re-checks it on disk (it may have appeared or gone), stores and applies. The status line says what happened.</summary>
    public async Task SelectAsync(AvatarChoiceCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (_src is null) return;
        card.Probe = AvatarCatalogue.Probe(card.Entry, _src);
        if (!card.CanSelect) { StatusText = UiText.Format("avatar.chooser.status.cannot", card.NameText, card.AvailabilityText); return; }
        var path = card.Entry.Kind == AvatarEntryKind.Default ? "" : card.Probe.ModelFile ?? "";
        card.Busy = true;
        string? error;
        try { error = await _avatar.SelectModelAsync(path); }
        finally { card.Busy = false; }
        _post(() =>
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (error is not null) { StatusText = UiText.Format("avatar.chooser.status.failed", card.NameText, error); return; }
            MarkCurrent();
            StatusText = UiText.Format(_avatar.HasControl ? "avatar.chooser.status.live" : "avatar.chooser.status.restart", card.NameText);
            Raise(nameof(Current));
        });
    }

    private void OnAvatarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AvatarSettingsViewModel.StoredModelPath) && _loaded) MarkCurrent();
    }

    private void OnLanguageChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _post(() => { foreach (var c in _cards) c.RefreshTexts(); Raise(nameof(Title)); Raise(nameof(Intro)); });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _avatar.PropertyChanged -= OnAvatarChanged;
        UiText.LanguageChanged -= OnLanguageChanged;
    }
}

/// <summary>The chooser's localised lines (pure; unit tested).</summary>
public static class AvatarChooserText
{
    /// <summary>The licence as the model file states it: name, permissions, authors; "unknown" when no file meta states one; "Vaani's own" for the clay bust.</summary>
    public static string Licence(AvatarLicence l)
    {
        if (!l.Known) return UiText.Get("avatar.chooser.licence.unknown");
        if (l.IsBuiltIn) return UiText.Get("avatar.chooser.licence.builtin");
        var parts = new System.Collections.Generic.List<string> { l.Name.Length > 0 ? l.Name : UiText.Get("avatar.chooser.licence.unnamed") };
        foreach (var (k, v) in l.Permissions) parts.Add(UiText.Format("avatar.chooser.perm." + k, v));
        if (l.Authors.Length > 0) parts.Add(UiText.Format("avatar.chooser.licence.by", l.Authors));
        return string.Join(" · ", parts);
    }

    public static string Availability(AvatarCatalogueEntry e, AvatarProbe p) => p.Availability switch
    {
        AvatarAvailability.Ready => UiText.Get(e.Kind == AvatarEntryKind.Default ? "avatar.chooser.avail.default" : "avatar.chooser.avail.ready"),
        AvatarAvailability.DefaultClay => UiText.Get("avatar.chooser.avail.clay"),
        AvatarAvailability.NotBuiltYet => UiText.Get("avatar.chooser.avail.notbuilt"),
        AvatarAvailability.Missing => UiText.Format("avatar.chooser.avail.missing", p.Detail ?? ""),
        AvatarAvailability.NeedsConversion => UiText.Format("avatar.chooser.avail.convert", p.Detail ?? ""),
        _ => UiText.Format("avatar.chooser.avail.unusable", p.Detail ?? ""),
    };
}
