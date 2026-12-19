using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

/// <summary>One line in the Memory view: something she noted in this session.</summary>
public sealed record MemoryItemViewModel(string Text, string TimeText, string? Why, string? Id = null)
{
    /// <summary>Only a saved note (it has an id) can be edited or deleted; a line from this session's turns cannot.</summary>
    public bool CanChange => Id is not null;
}

/// <summary>One finished piece of background work with its result.</summary>
public sealed record ResearchItemViewModel(string Title, string Summary, string ElapsedText, string Outcome = "done")
{
    /// <summary>QA 2026-12-17 TC-RES-01: a failed or stopped item said "Poora hua" next to "yeh kaam poora nahi ho saka". The badge now follows the real outcome.</summary>
    public string StatusText => VAANI.Shell.Theme.UiText.Get(Outcome == "failed" ? "research.failed" : Outcome == "stopped" ? "research.stopped" : "research.done");
    public bool IsDone => Outcome == "done";
}

/// <summary>
/// Memory view data. With a notes port (the real runtime) it lists the SAVED notes, newest first, so they are still there after a restart (EXD-06).
/// Without one, or while the store cannot be read, it lists the "noted" (Remember) turns of this session and says why (<see cref="Notice"/>).
/// Pure logic, no WPF types.
/// </summary>
public sealed class MemoryViewModel : ObservableBase
{
    private readonly ConversationViewModel _conversation;
    private readonly IMemoryNotesPort? _notes;
    private readonly Action<Action> _post;
    private readonly object _gate = new();
    private int _ticket, _applied;
    private bool _storeKnown;
    private string _notice = "";

    public MemoryViewModel(ConversationViewModel conversation, IMemoryNotesPort? notes = null, Action<Action>? post = null)
    {
        _conversation = conversation; _notes = notes; _post = Poster(post);
        _conversation.Turns.CollectionChanged += OnTurns;
        if (_notes is not null) _notes.NotesMayHaveChanged += () => _ = SafeRefreshAsync();
        RebuildFromTurns();
    }

    public ObservableCollection<MemoryItemViewModel> Items { get; } = new();
    public bool IsEmpty => Items.Count == 0;

    private readonly List<MemoryItemViewModel> _all = new();
    private string _search = "";

    /// <summary>Owner 2026-12-17: filters the list (case-insensitive, any part of the note). Empty = all.</summary>
    public string SearchText { get => _search; set { if (Set(ref _search, value ?? "")) ApplyFilter(); } }
    /// <summary>True when notes exist but the search shows none (so the view says "no match", not "nothing noted").</summary>
    public bool NoMatch => _all.Count > 0 && Items.Count == 0;
    public bool HasNotes => _all.Count > 0;

    public static bool Matches(string text, string search) => string.IsNullOrWhiteSpace(search) || text.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);

    private void ApplyFilter()
    {
        Items.Clear();
        foreach (var i in _all.Where(i => Matches(i.Text, _search))) Items.Add(i);
        Raise(nameof(IsEmpty)); Raise(nameof(NoMatch)); Raise(nameof(HasNotes));
    }

    /// <summary>Edits one saved note. Returns the words to show when it failed, "" when it worked.</summary>
    public async Task<string> EditAsync(MemoryItemViewModel item, string newText, CancellationToken ct = default)
    {
        if (_notes is null || item.Id is null) return UiText.Get("memory.cannot");
        if (string.IsNullOrWhiteSpace(newText)) return UiText.Get("memory.empty.note");
        var r = await _notes.UpdateAsync(item.Id, newText.Trim(), ct).ConfigureAwait(false);
        if (!r.IsAvailable) return UiText.Format("memory.unavailable", r.UnavailableReason);
        await SafeRefreshAsync().ConfigureAwait(false);
        return r.Value ? "" : UiText.Get("memory.gone");
    }

    /// <summary>Deletes one saved note (the person's own click). Returns the words to show when it failed, "" when it worked.</summary>
    public async Task<string> DeleteAsync(MemoryItemViewModel item, CancellationToken ct = default)
    {
        if (_notes is null || item.Id is null) return UiText.Get("memory.cannot");
        var r = await _notes.DeleteAsync(item.Id, ct).ConfigureAwait(false);
        if (!r.IsAvailable) return UiText.Format("memory.unavailable", r.UnavailableReason);
        await SafeRefreshAsync().ConfigureAwait(false);
        return r.Value ? "" : UiText.Get("memory.gone");
    }
    /// <summary>Words when the saved notes could not be read (the list then shows this session only). Empty when all is well.</summary>
    public string Notice { get => _notice; set => Set(ref _notice, value); }

    private void OnTurns(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (_storeKnown) { _ = SafeRefreshAsync(); return; }
        RebuildFromTurns();
        if (_notes is not null && e.NewItems?.Cast<TurnViewModel>().Any(t => t.Kind == TurnKind.Remember) == true) _ = SafeRefreshAsync();
    }

    /// <summary>Reads the saved notes (no-op without a notes port). A failure becomes <see cref="Notice"/>; it never throws.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (_notes is null) return;
        int ticket; lock (_gate) ticket = ++_ticket;
        PortResult<IReadOnlyList<StoredMemoryNote>> r;
        try { r = await _notes.ListAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { r = new PortResult<IReadOnlyList<StoredMemoryNote>>(false, ex.GetType().Name + ": " + ex.Message, default); }
        _post(() =>
        {
            lock (_gate) { if (ticket < _applied) return; _applied = ticket; }
            if (!r.IsAvailable || r.Value is null)
            {
                // starting / not connected: stay on this session's turns; only a real failure is worth a sentence
                Notice = string.Equals(r.UnavailableReason, RuntimeText.Starting, StringComparison.Ordinal) ? "" : UiText.Format("memory.unavailable", r.UnavailableReason);
                _storeKnown = false; RebuildFromTurns();
                return;
            }
            Notice = ""; _storeKnown = true;
            _all.Clear();
            foreach (var n in r.Value.OrderByDescending(n => n.UpdatedAt)) _all.Add(new MemoryItemViewModel(n.Text, n.UpdatedAt.ToLocalTime().ToString("dd MMM HH:mm", CultureInfo.InvariantCulture), null, n.Id));
            ApplyFilter();
        });
    }

    private async Task SafeRefreshAsync()
    {
        try { await RefreshAsync().ConfigureAwait(false); }
        catch (Exception ex) { _post(() => Notice = UiText.Format("memory.unavailable", ex.GetType().Name)); }
    }

    private void RebuildFromTurns()
    {
        lock (_gate)
        {
            _all.Clear();
            foreach (var t in _conversation.Turns.Where(t => t.Kind == TurnKind.Remember).Reverse())
                _all.Add(new MemoryItemViewModel(t.Text, t.TimeText, t.Why));
        }
        ApplyFilter();
    }
}

/// <summary>Research view data: finished work rows of the current session (title + result). No saved library is connected yet.</summary>
public sealed class ResearchViewModel : ObservableBase
{
    private readonly WorkTrayViewModel _tray;

    public ResearchViewModel(WorkTrayViewModel tray)
    {
        _tray = tray;
        _tray.Rows.CollectionChanged += OnRows;
        Rebuild();
    }

    public ObservableCollection<ResearchItemViewModel> Items { get; } = new();
    public bool IsEmpty => Items.Count == 0;

    private void OnRows(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null) foreach (WorkRowViewModel r in e.NewItems) r.PropertyChanged += OnRow;
        Rebuild();
    }

    private void OnRow(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkRowViewModel.IsFinished) or nameof(WorkRowViewModel.Outcome) or nameof(WorkRowViewModel.ResultSummary)) Rebuild();
    }

    private void Rebuild()
    {
        lock (_tray.ApplyGate)         // the tray edits Rows under this gate; reading it here without it threw ArgumentOutOfRangeException (EXL-01)
        {
            Items.Clear();
            foreach (var r in _tray.Rows.ToList().Where(r => r.IsFinished))
                Items.Add(new ResearchItemViewModel(r.Title, r.ResultSummary, r.ElapsedText, r.Outcome));
        }
        Raise(nameof(IsEmpty));
    }
}
