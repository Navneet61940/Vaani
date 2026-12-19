using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

public sealed class WorkTrayViewModel : ObservableBase
{
    private readonly IWorkPort _port;
    private readonly Action<Action> _post;
    private string _emptyText = UiText.Get("work.empty");
    private string _notice = "";
    private readonly object _applyGate = new();
    private int _ticket, _applied;

    public WorkTrayViewModel(IWorkPort port, Action<Action>? post = null)
    {
        _port = port; _post = Poster(post);
        _port.JobsChanged += () => _post(() => Observe(RefreshAsync()));
    }

    /// <summary>The one lock under which Rows changes (and under which the Research list reads it): two refreshes can never edit the collection at the same time (EXL-01).</summary>
    internal object ApplyGate => _applyGate;

    /// <summary>A refresh nobody awaits: its fault is observed here instead of becoming an unobserved task exception (EXL-01).</summary>
    internal static void Observe(Task t) =>
        t.ContinueWith(x => { _ = x.Exception; }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    public ObservableCollection<WorkRowViewModel> Rows { get; } = new();
    public string EmptyText { get => _emptyText; private set => Set(ref _emptyText, value); }
    public bool HasActive => Rows.Any(r => !r.IsFinished);
    /// <summary>Words for the last unavailable/failed port call.</summary>
    public string Notice { get => _notice; private set => Set(ref _notice, value); }
    public event Action? ActivityChanged;

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        int ticket; lock (_applyGate) ticket = ++_ticket;
        var r = await _port.ListJobsAsync(ct).ConfigureAwait(false);
        _post(() =>
        {
            lock (_applyGate)
            {
                if (ticket < _applied) return;              // an older answer never overwrites a newer one
                _applied = ticket;
                if (!r.IsAvailable || r.Value is null)
                {
                    Notice = r.UnavailableReason; EmptyText = r.UnavailableReason;
                    return;
                }
                Notice = ""; EmptyText = UiText.Get("work.empty");
                var ids = r.Value.Select(j => j.JobId).ToHashSet();
                foreach (var gone in Rows.Where(x => !ids.Contains(x.JobId)).ToList()) Rows.Remove(gone);
                foreach (var j in r.Value)
                {
                    var row = Rows.FirstOrDefault(x => x.JobId == j.JobId);
                    if (row is null) Rows.Insert(0, new WorkRowViewModel(j, OnStop)); else row.Update(j);   // owner 2026-12-18: the NEWEST work on top, no scrolling to find it
                }
                Raise(nameof(HasActive));
            }
            ActivityChanged?.Invoke();
        });
    }

    private async void OnStop(WorkRowViewModel row)
    {
        row.IsStopRequested = true;
        var r = await _port.StopAsync(row.JobId, CancellationToken.None).ConfigureAwait(false);
        _post(() =>
        {
            if (!r.IsAvailable) { row.IsStopRequested = false; Notice = r.UnavailableReason; }
        });
    }

    public async Task StopAllAsync(CancellationToken ct = default)
    {
        var r = await _port.StopAllAsync(ct).ConfigureAwait(false);
        _post(() => Notice = r.IsAvailable ? "" : r.UnavailableReason);
    }
}
