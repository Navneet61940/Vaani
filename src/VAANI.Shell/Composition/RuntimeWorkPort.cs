using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Wiring;

namespace VAANI.Shell.Composition;

/// <summary>
/// IWorkPort over IVaaniRuntime.WorkItems: the natural progress sentence, elapsed time and result of each item.
/// A row's Stop goes through IVaaniRuntime.StopWorkAsync(id): only that item is cancelled. When no such running item exists the row says so in words.
/// </summary>
public sealed class RuntimeWorkPort : RuntimePortBase, IWorkPort
{
    public const string NoActiveItem = "this task is not running any more (it may have just finished)";

    private readonly WorkLanguageBook _book;

    public RuntimeWorkPort(RuntimeHost host, IUiDispatcher ui, WorkLanguageBook? book = null) : base(host, ui) { _book = book ?? new WorkLanguageBook(); Start(); }

    public event Action? JobsChanged;

    protected override void Subscribe(IVaaniRuntime rt) => rt.WorkChanged += OnWork;
    protected override void Unsubscribe(IVaaniRuntime rt) => rt.WorkChanged -= OnWork;
    protected override void HostStateChanged() => JobsChanged?.Invoke();

    private void OnWork(WorkItemView _) => Ui.Post(() => JobsChanged?.Invoke());

    public Task<PortResult<IReadOnlyList<WorkJobInfo>>> ListJobsAsync(CancellationToken ct)
    {
        if (NotReady<IReadOnlyList<WorkJobInfo>>() is { } nr) return Task.FromResult(nr);
        try
        {
            IReadOnlyList<WorkJobInfo> jobs = Host.Runtime!.WorkItems.Select(w => Map(w, _book.Resolve(w))).ToList();
            return Task.FromResult(PortResult<IReadOnlyList<WorkJobInfo>>.Ok(jobs));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new PortResult<IReadOnlyList<WorkJobInfo>>(false, "the work list could not be read - " + RuntimeText.Describe(ex), default));
        }
    }

    public static WorkJobInfo Map(WorkItemView w) => Map(w, VAANI.Shell.Theme.UiText.Language);

    /// <summary>A work row in the language the work was asked for in (EXD-02 / EXD-03). A failed row says in a sentence that it failed and keeps the engine reason only as short detail.</summary>
    public static WorkJobInfo Map(WorkItemView w, VAANI.Shell.Theme.UiLanguage lang)
    {
        var finished = w.State is WorkItemState.Done or WorkItemState.Failed or WorkItemState.Cancelled;
        var progress = !string.IsNullOrWhiteSpace(w.ProgressSentence) ? w.ProgressSentence
            : w.State == WorkItemState.Queued ? WorkSentences.RowWaiting(lang) : w.State == WorkItemState.Running ? WorkSentences.RowWorking(lang) : "";
        string? result = w.Result;
        if (w.State == WorkItemState.Failed) result = WorkSentences.RowFailed(lang, w.Result);
        if (w.State == WorkItemState.Cancelled && string.IsNullOrWhiteSpace(result)) result = WorkSentences.RowStopped(lang);
        return new WorkJobInfo(w.Id, w.Title, finished ? "" : progress, w.Elapsed, finished, finished ? result : null, w.State == WorkItemState.Failed ? "failed" : w.State == WorkItemState.Cancelled ? "stopped" : "done");
    }

    /// <summary>Stops exactly this item through the runtime (StopWorkAsync); the other items keep running.</summary>
    public async Task<PortResult> StopAsync(string jobId, CancellationToken ct)
    {
        if (NotReady() is { } nr) return nr;
        try
        {
            return await Host.Runtime!.StopWorkAsync(jobId, ct).ConfigureAwait(false)
                ? PortResult.Ok()
                : new PortResult(false, NoActiveItem);
        }
        catch (OperationCanceledException) { return new PortResult(false, "the stop order was cancelled"); }
        catch (Exception ex) { return new PortResult(false, "the stop order failed - " + RuntimeText.Describe(ex)); }
    }

    public async Task<PortResult> StopAllAsync(CancellationToken ct)
    {
        if (NotReady() is { } nr) return nr;
        try { await Host.Runtime!.StopAllAsync().ConfigureAwait(false); return PortResult.Ok(); }
        catch (Exception ex) { return new PortResult(false, "the stop order failed - " + RuntimeText.Describe(ex)); }
    }
}
