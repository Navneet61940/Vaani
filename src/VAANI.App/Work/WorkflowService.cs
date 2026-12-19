// Ported from legacy the earlier prototype's IpcDispatcher.cs
//   workflow.list / workflow.run   lines 401-429
//   ExecuteTemplateWorkflowAsync   lines 1873-1976 (step switch: system.snapshot, audit.verify,
//                                  windows.writeHealthReport, memory.export, knowledge.search,
//                                  research.export, windows.launchNotepad)
// The JSON events (workflow.templates / workflow.result / toast) are gone: callers get typed records.
// Per-step PermissionManager check, retry (1 retry), cancellation and structured logs come from the
// imported VAANI.Automation.WorkflowEngine; this service adds a NonDestructiveGuard screen of the
// user-supplied topic and a pre-flight permission check of every step so nothing runs half-authorised.
// Behaviour changes vs legacy (bugs fixed): an unknown template id was silently ignored (now typed
// UnknownTemplate); an unknown step action type "succeeded" with "Executed '<x>'" (now a typed failure).
using VAANI.Automation;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.App.Work;

public enum WorkflowRunStatus
{
    Completed,
    Failed,
    /// <summary>PermissionManager said no (kill switch, tier, missing confirmation, PIN).</summary>
    Denied,
    /// <summary>NonDestructiveGuard refused the request text (destructive / injection wording).</summary>
    Refused,
    Cancelled,
    UnknownTemplate,
    UnknownAction
}

public sealed record WorkflowStepOutcome(bool Succeeded, bool VerifiedByVoe, string Evidence);

/// <summary>Per-run scratch state shared between steps (legacy kept it in closure variables).</summary>
public sealed class WorkflowRunContext
{
    public WorkflowRunContext(string runId, string workflowId, string topic)
    {
        RunId = runId;
        WorkflowId = workflowId;
        Topic = topic;
    }

    public string RunId { get; }
    public string WorkflowId { get; }
    public string Topic { get; }
    public Dictionary<string, object> State { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Executes the concrete work of a step action. The real implementation wires SystemWatch, audit,
/// memory, knowledge, research and the Windows executor; tests use a fake.
/// </summary>
public interface IWorkflowStepActions
{
    bool Supports(string actionType);

    Task<WorkflowStepOutcome> ExecuteAsync(string actionType, WorkflowRunContext context, CancellationToken ct);
}

public sealed record WorkflowRunRequest(
    string WorkflowId,
    string? Topic = null,
    bool IsVoiceInput = false,
    double? AsrConfidence = null,
    bool ExplicitUserConfirmed = false,
    string? RunId = null);

public sealed record WorkflowListResult(IReadOnlyList<WorkflowTemplate> Templates);

public sealed record WorkflowRunOutcome(
    string RunId,
    string WorkflowId,
    WorkflowRunStatus Status,
    bool VerifiedByVoe,
    string Summary,
    IReadOnlyList<WorkflowExecutionLog> Logs)
{
    public bool Succeeded => Status == WorkflowRunStatus.Completed;
}

public sealed record WorkflowCancelResult(string RunId, bool WasRunning);

public sealed class WorkflowService
{
    public const string DefaultTopic = "VAANI architecture"; // legacy IpcDispatcher.cs:412

    private readonly WorkflowEngine _engine;
    private readonly IWorkflowStepActions _actions;
    private readonly NonDestructiveGuard _guard;
    private readonly PermissionManager _permissions;
    private readonly Dictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public WorkflowService(
        WorkflowEngine engine,
        IWorkflowStepActions actions,
        NonDestructiveGuard guard,
        PermissionManager permissions)
    {
        _engine = engine;
        _actions = actions;
        _guard = guard;
        _permissions = permissions;
    }

    public WorkflowListResult ListTemplates() => new(_engine.GetBuiltInTemplates());

    public IReadOnlyList<WorkflowExecutionLog> GetLogs(string? workflowId = null)
    {
        var all = _engine.GetExecutionLogs();
        return string.IsNullOrWhiteSpace(workflowId)
            ? all
            : all.Where(l => string.Equals(l.WorkflowId, workflowId, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public WorkflowCancelResult CancelRun(string runId)
    {
        CancellationTokenSource? cts;
        lock (_sync) _running.TryGetValue(runId ?? string.Empty, out cts);
        if (cts is null) return new WorkflowCancelResult(runId ?? string.Empty, false);
        try { cts.Cancel(); } catch (ObjectDisposedException) { return new WorkflowCancelResult(runId!, false); }
        return new WorkflowCancelResult(runId!, true);
    }

    public async Task<WorkflowRunOutcome> RunAsync(WorkflowRunRequest request, CancellationToken ct = default)
    {
        var runId = string.IsNullOrWhiteSpace(request.RunId) ? Guid.NewGuid().ToString("N") : request.RunId!;
        var wfId = request.WorkflowId ?? string.Empty;
        var template = _engine.GetBuiltInTemplates()
            .FirstOrDefault(t => string.Equals(t.WorkflowId, wfId, StringComparison.OrdinalIgnoreCase));
        if (template is null)
        {
            return Outcome(runId, wfId, WorkflowRunStatus.UnknownTemplate, false, $"No built-in workflow '{wfId}'.");
        }

        var topic = string.IsNullOrWhiteSpace(request.Topic) ? DefaultTopic : request.Topic!.Trim();

        // 1. NonDestructiveGuard on everything the user typed/said (English / Hindi / Hinglish rules live in the guard).
        var guard = _guard.EvaluateInput($"{template.Title} {topic}", request.IsVoiceInput, request.AsrConfidence);
        if (guard.IsBlocked)
        {
            return Outcome(runId, template.WorkflowId, WorkflowRunStatus.Refused, false, $"[{guard.RuleId}] {guard.Reason}");
        }

        // 2. Pre-flight permission check of every step (engine re-checks each step at run time).
        foreach (var step in template.Steps)
        {
            var tier = step.RequiresConfirmation ? PermissionTier.Level4Sensitive : PermissionTier.Level3Execute;
            var d = _permissions.Authorize("automation-agent", $"{step.Name} ({step.ActionType})", tier, request.ExplicitUserConfirmed);
            if (!d.Allowed)
            {
                return Outcome(runId, template.WorkflowId, WorkflowRunStatus.Denied, false, $"Stopped at step '{step.Name}': {d.Reason}");
            }
        }

        // 3. Every step action must be known to the host (legacy silently "succeeded" on unknown actions).
        foreach (var step in template.Steps)
        {
            if (!_actions.Supports(step.ActionType))
            {
                return Outcome(runId, template.WorkflowId, WorkflowRunStatus.UnknownAction, false,
                    $"Step '{step.Name}' uses action '{step.ActionType}' which this host cannot execute.");
            }
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_sync) _running[runId] = cts;
        var startedAt = DateTimeOffset.UtcNow;
        var context = new WorkflowRunContext(runId, template.WorkflowId, topic);
        try
        {
            var result = await _engine.ExecuteAsync(
                template.WorkflowId,
                template.Steps,
                async (step, token) =>
                {
                    var o = await _actions.ExecuteAsync(step.ActionType, context, token).ConfigureAwait(false);
                    return (o.Succeeded, o.VerifiedByVoe, o.Evidence);
                },
                request.ExplicitUserConfirmed,
                cts.Token).ConfigureAwait(false);

            var logs = RunLogs(template.WorkflowId, startedAt);
            var blocked = logs.Any(l => l.Outcome == "Blocked");
            var status = result.Succeeded ? WorkflowRunStatus.Completed
                : blocked ? WorkflowRunStatus.Denied
                : WorkflowRunStatus.Failed;
            return new WorkflowRunOutcome(runId, result.WorkflowId, status, result.VerifiedByVoe, result.Summary, logs);
        }
        catch (OperationCanceledException)
        {
            return new WorkflowRunOutcome(runId, template.WorkflowId, WorkflowRunStatus.Cancelled, false,
                "Workflow cancelled.", RunLogs(template.WorkflowId, startedAt));
        }
        finally
        {
            lock (_sync) _running.Remove(runId);
        }
    }

    private List<WorkflowExecutionLog> RunLogs(string workflowId, DateTimeOffset since)
        => _engine.GetExecutionLogs()
            .Where(l => l.WorkflowId == workflowId && l.TimestampUtc >= since)
            .OrderBy(l => l.TimestampUtc)
            .ToList();

    private static WorkflowRunOutcome Outcome(string runId, string wfId, WorkflowRunStatus s, bool voe, string summary)
        => new(runId, wfId, s, voe, summary, Array.Empty<WorkflowExecutionLog>());
}
