// Ported from legacy the earlier prototype's IpcDispatcher.cs
//   tasks.list    lines 479-485
//   tasks.enqueue lines 487-500 (priority/maxRetries literal 2 kept)
//   tasks.cancel  lines 527-538
// over VAANI.Automation.PersistentTaskQueueService (SQLite). Typed results replace the JSON events.
// Behaviour changes vs legacy (bugs fixed / hardening): empty title or unknown task id were silently
// ignored (now typed Invalid / NotFound; legacy cancel wrote a "Cancelled" audit row for ids that do
// not exist); title and type text is screened by NonDestructiveGuard and enqueue needs Level3 authorisation
// through PermissionManager (legacy dispatcher did neither). Cancel is a stop action: guard-screened,
// Level1 (not blocked by the kill switch, so a running task can always be stopped).
using VAANI.Automation;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.App.Work;

public enum TaskOutcome
{
    Succeeded,
    Invalid,
    NotFound,
    Denied,
    Refused
}

public sealed record TaskEnqueueRequest(
    string? Title,
    string? TaskType = null,
    bool IsVoiceInput = false,
    double? AsrConfidence = null,
    bool ExplicitUserConfirmed = false);

public sealed record TaskListResult(IReadOnlyList<BackgroundTaskRecord> Tasks);

public sealed record TaskCommandResult(
    TaskOutcome Outcome,
    string Detail,
    BackgroundTaskRecord? Task,
    IReadOnlyList<BackgroundTaskRecord> Tasks)
{
    public bool Succeeded => Outcome == TaskOutcome.Succeeded;
}

public sealed class TaskQueueService
{
    public const string DefaultTaskType = "research"; // legacy IpcDispatcher.cs:491
    public const int DefaultMaxRetries = 2;           // legacy IpcDispatcher.cs:494

    private readonly PersistentTaskQueueService _queue;
    private readonly NonDestructiveGuard _guard;
    private readonly PermissionManager _permissions;

    public TaskQueueService(PersistentTaskQueueService queue, NonDestructiveGuard guard, PermissionManager permissions)
    {
        _queue = queue;
        _guard = guard;
        _permissions = permissions;
    }

    public async Task<TaskListResult> ListAsync(CancellationToken ct = default)
        => new(await _queue.ListTasksAsync(ct).ConfigureAwait(false));

    public async Task<TaskCommandResult> EnqueueAsync(TaskEnqueueRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            return await Result(TaskOutcome.Invalid, "A task needs a non-empty title.", null, ct).ConfigureAwait(false);
        }

        var title = request.Title!.Trim();
        var type = string.IsNullOrWhiteSpace(request.TaskType) ? DefaultTaskType : request.TaskType!.Trim();

        var g = _guard.EvaluateInput($"{title} {type}", request.IsVoiceInput, request.AsrConfidence);
        if (g.IsBlocked)
        {
            return await Result(TaskOutcome.Refused, $"[{g.RuleId}] {g.Reason}", null, ct).ConfigureAwait(false);
        }

        var d = _permissions.Authorize("task-queue", $"enqueue background task '{title}'", PermissionTier.Level3Execute,
            request.ExplicitUserConfirmed, request.IsVoiceInput, request.AsrConfidence);
        if (!d.Allowed)
        {
            return await Result(TaskOutcome.Denied, d.Reason, null, ct).ConfigureAwait(false);
        }

        var task = await _queue.EnqueueAsync(title, type, DefaultMaxRetries, ct).ConfigureAwait(false);
        return await Result(TaskOutcome.Succeeded, $"Queued persistent background task '{task.Title}'.", task, ct).ConfigureAwait(false);
    }

    public async Task<TaskCommandResult> CancelAsync(string? taskId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return await Result(TaskOutcome.Invalid, "A task id is required to cancel.", null, ct).ConfigureAwait(false);
        }

        var existing = (await _queue.ListTasksAsync(ct).ConfigureAwait(false)).FirstOrDefault(t => t.Id == taskId);
        if (existing is null)
        {
            return await Result(TaskOutcome.NotFound, $"No task with id '{taskId}'.", null, ct).ConfigureAwait(false);
        }

        var d = _permissions.Authorize("task-queue", $"stop.task: cancel background task '{existing.Title}'", PermissionTier.Level1Read);
        if (!d.Allowed)
        {
            return await Result(TaskOutcome.Denied, d.Reason, existing, ct).ConfigureAwait(false);
        }

        await _queue.CancelTaskAsync(taskId, ct).ConfigureAwait(false);
        var after = (await _queue.ListTasksAsync(ct).ConfigureAwait(false)).FirstOrDefault(t => t.Id == taskId);
        return await Result(TaskOutcome.Succeeded, $"Cancelled task '{existing.Title}'.", after, ct).ConfigureAwait(false);
    }

    private async Task<TaskCommandResult> Result(TaskOutcome o, string detail, BackgroundTaskRecord? task, CancellationToken ct)
        => new(o, detail, task, await _queue.ListTasksAsync(ct).ConfigureAwait(false));
}
