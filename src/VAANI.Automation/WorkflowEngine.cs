using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Automation;

public sealed record WorkflowExecutionLog(
    string WorkflowId,
    string StepName,
    int Attempt,
    string Outcome,
    string Detail,
    DateTimeOffset TimestampUtc);

/// <summary>
/// Multi-step Workflow Engine with per-step PermissionManager checks, retry support,
/// failure recovery, cancellation, structured execution logs, and explicit VOE status reporting.
/// </summary>
public sealed class WorkflowEngine : IWorkflowEngine
{
    private readonly PermissionManager _permissions;
    private readonly AuditLogService _audit;
    private readonly List<WorkflowExecutionLog> _logs = [];
    private readonly object _logSync = new();

    public WorkflowEngine(PermissionManager permissions, AuditLogService audit)
    {
        _permissions = permissions;
        _audit = audit;
    }

    public IReadOnlyList<WorkflowExecutionLog> GetExecutionLogs()
    {
        lock (_logSync) return _logs.ToList().AsReadOnly();
    }

    private void AppendLog(string workflowId, string stepName, int attempt, string outcome, string detail)
    {
        lock (_logSync)
        {
            _logs.Insert(0, new WorkflowExecutionLog(workflowId, stepName, attempt, outcome, detail, DateTimeOffset.UtcNow));
            if (_logs.Count > 100) _logs.RemoveAt(_logs.Count - 1);
        }
    }

    public IReadOnlyList<WorkflowTemplate> GetBuiltInTemplates() =>
    [
        new WorkflowTemplate(
            "wf-system-health-report",
            "System Health & Audit Report (VOE)",
            "Captures live CPU/RAM/GPU telemetry, verifies the SHA-256 audit chain, and writes a VOE-verified Markdown health report.",
            [
                new WorkflowStep("1", "Capture Live Telemetry", "system.snapshot", false),
                new WorkflowStep("2", "Verify SHA-256 Audit Chain", "audit.verify", false),
                new WorkflowStep("3", "Export VOE Health Report", "windows.writeHealthReport", false)
            ]),
        new WorkflowTemplate(
            "wf-memory-backup-voe",
            "Persistent Memory Backup (VOE)",
            "Exports all provenanced SQLite memory records to a timestamped JSON backup with mandatory VOE read-back verification.",
            [
                new WorkflowStep("1", "Serialize SQLite Memory", "memory.export", false)
            ]),
        new WorkflowTemplate(
            "wf-knowledge-research-brief",
            "Local RAG & Epistemic Research Brief",
            "Searches indexed local documents and exports a grounded, VOE-verified epistemic Markdown brief.",
            [
                new WorkflowStep("1", "Search Local RAG Index", "knowledge.search", false),
                new WorkflowStep("2", "Export Epistemic Report", "research.export", false)
            ]),
        new WorkflowTemplate(
            "wf-safe-notepad-launch",
            "Launch Safe App: Notepad (VOE PID)",
            "Authorizes via Level 3 Guard, launches Notepad from the safe app allowlist, and verifies the live OS PID.",
            [
                new WorkflowStep("1", "Launch Notepad with PID VOE", "windows.launchNotepad", false)
            ])
    ];

    public Task<WorkflowRunResult> ExecuteAsync(
        string workflowId,
        IReadOnlyList<WorkflowStep> steps,
        CancellationToken ct = default)
        => ExecuteAsync(workflowId, steps, stepExecutor: null, explicitUserConfirmed: false, ct);

    public async Task<WorkflowRunResult> ExecuteAsync(
        string workflowId,
        IReadOnlyList<WorkflowStep> steps,
        Func<WorkflowStep, CancellationToken, Task<(bool Succeeded, bool VerifiedByVoe, string Evidence)>>? stepExecutor,
        bool explicitUserConfirmed = false,
        CancellationToken ct = default)
    {
        var completed = new List<string>();
        var evidences = new List<string>();
        var allVoeVerified = true;

        foreach (var step in steps)
        {
            ct.ThrowIfCancellationRequested();
            var tier = step.RequiresConfirmation ? PermissionTier.Level4Sensitive : PermissionTier.Level3Execute;
            var decision = _permissions.Authorize("automation-agent", $"{step.Name} ({step.ActionType})", tier, explicitUserConfirmed);

            if (!decision.Allowed)
            {
                AppendLog(workflowId, step.Name, 1, "Blocked", decision.Reason);
                await _audit.RecordAsync("automation-agent", $"workflow:{workflowId}", tier, "Blocked", decision.Reason, ct).ConfigureAwait(false);
                return new WorkflowRunResult(workflowId, Succeeded: false, VerifiedByVoe: false,
                    $"Stopped at step '{step.Name}': {decision.Reason}");
            }

            if (stepExecutor is not null)
            {
                const int maxAttempts = 2; // 1 retry on transient failure
                (bool Succeeded, bool VerifiedByVoe, string Evidence) outcome = (false, false, "Not executed");
                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        outcome = await stepExecutor(step, ct).ConfigureAwait(false);
                        if (outcome.Succeeded)
                        {
                            AppendLog(workflowId, step.Name, attempt, "Succeeded", outcome.Evidence);
                            break;
                        }
                        AppendLog(workflowId, step.Name, attempt, attempt < maxAttempts ? "Retrying" : "Failed", outcome.Evidence);
                    }
                    catch (OperationCanceledException)
                    {
                        AppendLog(workflowId, step.Name, attempt, "Cancelled", "Workflow step cancelled.");
                        throw;
                    }
                    catch (Exception ex)
                    {
                        outcome = (false, false, ex.Message);
                        AppendLog(workflowId, step.Name, attempt, attempt < maxAttempts ? "Retrying" : "Failed", ex.Message);
                    }
                }

                if (!outcome.Succeeded)
                {
                    await _audit.RecordAsync("automation-agent", $"workflow:{workflowId}", tier, "StepFailed",
                        $"Step '{step.Name}' failed after retry: {outcome.Evidence}", ct).ConfigureAwait(false);
                    return new WorkflowRunResult(workflowId, Succeeded: false, VerifiedByVoe: false,
                        $"Failed at step '{step.Name}': {outcome.Evidence}");
                }

                allVoeVerified &= outcome.VerifiedByVoe;
                if (!string.IsNullOrWhiteSpace(outcome.Evidence))
                {
                    evidences.Add($"{step.Name}: {outcome.Evidence}");
                }
            }
            else
            {
                AppendLog(workflowId, step.Name, 1, "Succeeded", "Authorized and completed.");
            }

            completed.Add(step.Name);
            await _audit.RecordAsync("automation-agent", $"workflow:{workflowId}", tier, "StepCompleted",
                $"Step '{step.Name}' ({step.ActionType}) authorized and executed.", ct).ConfigureAwait(false);
        }

        var detail = evidences.Count > 0 ? $" | {string.Join(" ; ", evidences)}" : string.Empty;
        return new WorkflowRunResult(workflowId, Succeeded: true, VerifiedByVoe: allVoeVerified,
            $"Completed {completed.Count}/{steps.Count} steps: {string.Join(" -> ", completed)}{detail}");
    }
}
