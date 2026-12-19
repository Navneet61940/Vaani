// Ported from the earlier prototype's IpcDispatcher.cs lines 197-227
// (focus.add / focus.toggle / focus.delete). Legacy ignored blank titles/ids and unknown ids silently;
// here they return typed errors. After every change the fresh list is returned (legacy "focus.updated").
using VAANI.Core.Models;
using VAANI.Storage;

namespace VAANI.App.Core;

public sealed class FocusService
{
    private readonly FocusTaskRepository _repo;

    public FocusService(FocusTaskRepository repo) => _repo = repo ?? throw new ArgumentNullException(nameof(repo));

    public Task<IReadOnlyList<FocusTask>> ListAsync(CancellationToken ct = default) => _repo.ListAsync(ct);

    public async Task<A1bOutcome<IReadOnlyList<FocusTask>>> AddAsync(string? title, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title))
            return A1bOutcome<IReadOnlyList<FocusTask>>.Fail(A1bError.EmptyText, "Focus task title is empty.");
        await _repo.AddAsync(title, ct).ConfigureAwait(false);
        return A1bOutcome<IReadOnlyList<FocusTask>>.Ok(await _repo.ListAsync(ct).ConfigureAwait(false));
    }

    public async Task<A1bOutcome<IReadOnlyList<FocusTask>>> ToggleAsync(string? id, CancellationToken ct = default)
    {
        var check = await CheckIdAsync(id, ct).ConfigureAwait(false);
        if (check is not null) return check;
        await _repo.ToggleAsync(id!, ct).ConfigureAwait(false);
        return A1bOutcome<IReadOnlyList<FocusTask>>.Ok(await _repo.ListAsync(ct).ConfigureAwait(false));
    }

    public async Task<A1bOutcome<IReadOnlyList<FocusTask>>> DeleteAsync(string? id, CancellationToken ct = default)
    {
        var check = await CheckIdAsync(id, ct).ConfigureAwait(false);
        if (check is not null) return check;
        await _repo.DeleteAsync(id!, ct).ConfigureAwait(false);
        return A1bOutcome<IReadOnlyList<FocusTask>>.Ok(await _repo.ListAsync(ct).ConfigureAwait(false));
    }

    private async Task<A1bOutcome<IReadOnlyList<FocusTask>>?> CheckIdAsync(string? id, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id))
            return A1bOutcome<IReadOnlyList<FocusTask>>.Fail(A1bError.MissingId, "Focus task id is missing.");
        var all = await _repo.ListAsync(ct).ConfigureAwait(false);
        if (!all.Any(t => t.Id == id))
            return A1bOutcome<IReadOnlyList<FocusTask>>.Fail(A1bError.NotFound, $"No focus task with id '{id}'.");
        return null;
    }
}
