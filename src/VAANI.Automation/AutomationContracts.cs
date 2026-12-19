namespace VAANI.Automation;

public sealed record WorkflowStep(string StepId, string Name, string ActionType, bool RequiresConfirmation);

public sealed record WorkflowTemplate(string WorkflowId, string Title, string Description, IReadOnlyList<WorkflowStep> Steps);

public sealed record WorkflowRunResult(string WorkflowId, bool Succeeded, bool VerifiedByVoe, string Summary);

public interface IWorkflowEngine
{
    IReadOnlyList<WorkflowTemplate> GetBuiltInTemplates();

    Task<WorkflowRunResult> ExecuteAsync(string workflowId, IReadOnlyList<WorkflowStep> steps, CancellationToken ct = default);

    Task<WorkflowRunResult> ExecuteAsync(
        string workflowId,
        IReadOnlyList<WorkflowStep> steps,
        Func<WorkflowStep, CancellationToken, Task<(bool Succeeded, bool VerifiedByVoe, string Evidence)>>? stepExecutor,
        bool explicitUserConfirmed = false,
        CancellationToken ct = default);
}
