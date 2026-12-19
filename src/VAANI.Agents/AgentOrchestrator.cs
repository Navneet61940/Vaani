using System.Diagnostics;
using VAANI.AI;
using VAANI.Agents.Routing;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Agents;

public sealed record AgentRunResult(
    string RunId,
    string AgentId,
    string AgentName,
    string Status,
    string Output,
    long ElapsedMs,
    DateTimeOffset CompletedAtUtc);

public sealed record MultiAgentPlanResult(
    string PlanId,
    string Goal,
    bool Succeeded,
    IReadOnlyList<AgentRunResult> Steps,
    long TotalElapsedMs,
    string RoutedBy = "rules",
    string? RouteFailure = null,
    string? Deliverable = null,
    string? DeliverableAgentId = null);

public interface IAgentOrchestrator
{
    IReadOnlyList<AgentRunResult> GetRecentRuns();
    void CancelActiveRuns();

    Task<AgentRunResult> DispatchAsync(
        string agentId,
        string taskDescription,
        Func<AgentDefinition, CancellationToken, Task<string>> executor,
        bool explicitUserConfirmed = false,
        CancellationToken ct = default);

    Task<MultiAgentPlanResult> DecomposeAndRunAsync(
        string goal,
        Func<AgentDefinition, string, CancellationToken, Task<string>> executor,
        CancellationToken ct = default);
}

/// <summary>
/// Centralized Multi-Agent Orchestrator across all 10 specialized VAANI agents.
/// Enforces PermissionManager + AuditLogService on every single dispatch.
/// </summary>
public sealed class AgentOrchestrator : IAgentOrchestrator
{
    private readonly AgentRegistry _registry;
    private readonly PermissionManager _permissions;
    private readonly AuditLogService _audit;
    private readonly IAgentRouter _router;
    private readonly List<AgentRunResult> _recentRuns = [];
    private readonly object _sync = new();
    // Wave 7 (EXD-13): one cancellation source PER RUN. The old single field was replaced (and disposed) by the next run, so stopping one run cancelled
    // another and a run started later could not be reached at all. A run is stopped through the token its caller passed (per row) or, for "stop everything",
    // through CancelActiveRuns, which reaches every run that is still going.
    private readonly HashSet<CancellationTokenSource> _activeRuns = [];

    /// <summary>Backward-compatible: no model configured, so routing is the degraded rules router (By = "rules").</summary>
    public AgentOrchestrator(AgentRegistry registry, PermissionManager permissions, AuditLogService audit)
        : this(registry, permissions, audit, new RulesAgentRouter())
    {
    }

    /// <summary>Model configured: model router first, rules router only when the model is Unavailable.</summary>
    public AgentOrchestrator(AgentRegistry registry, PermissionManager permissions, AuditLogService audit,
        Func<string, CancellationToken, Task<string?>>? model)
        : this(registry, permissions, audit, model is null
            ? new RulesAgentRouter()
            : new FallbackAgentRouter(new ModelAgentRouter(model, registry.Agents), new RulesAgentRouter()))
    {
    }

    public AgentOrchestrator(AgentRegistry registry, PermissionManager permissions, AuditLogService audit, IAgentRouter router)
    {
        _registry = registry;
        _permissions = permissions;
        _audit = audit;
        _router = router;
    }

    public IReadOnlyList<AgentRunResult> GetRecentRuns()
    {
        lock (_sync) return _recentRuns.ToList().AsReadOnly();
    }

    public void CancelActiveRuns()
    {
        CancellationTokenSource[] runs;
        lock (_sync) runs = _activeRuns.ToArray();
        foreach (var r in runs)
        {
            try { r.Cancel(); } catch (ObjectDisposedException) { /* the run ended just now */ }
        }
    }

    public async Task<MultiAgentPlanResult> DecomposeAndRunAsync(
        string goal,
        Func<AgentDefinition, string, CancellationToken, Task<string>> executor,
        CancellationToken ct = default)
    {
        var planId = Guid.NewGuid().ToString("D");
        var sw = Stopwatch.StartNew();

        var own = new CancellationTokenSource();
        lock (_sync) _activeRuns.Add(own);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, own.Token);
        try
        {
            return await RunPlanAsync(planId, goal, executor, linked, sw).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync) _activeRuns.Remove(own);
            linked.Dispose();
            own.Dispose();
        }
    }

    private async Task<MultiAgentPlanResult> RunPlanAsync(
        string planId,
        string goal,
        Func<AgentDefinition, string, CancellationToken, Task<string>> executor,
        CancellationTokenSource linked,
        Stopwatch sw)
    {

        // Route the goal: model first; rules only as the labelled degraded fallback when no model is available.
        var results = new List<AgentRunResult>();
        AgentRouteResult route;
        try
        {
            route = await _router.RouteAsync(goal ?? string.Empty, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new MultiAgentPlanResult(planId, goal ?? string.Empty, false, results, sw.ElapsedMilliseconds, _router.By, "Cancelled");
        }
        if (!route.Succeeded)
        {
            return new MultiAgentPlanResult(planId, goal ?? string.Empty, false, results, sw.ElapsedMilliseconds,
                route.By, $"{route.Failure!.Kind}: {route.Failure.Message}");
        }
        var selectedIds = BuildSteps(route, goal ?? string.Empty);

        {
            // DEPENDENCY DECISION (Wave-2 defect 2): the router contract (AgentRouteResult) carries no
            // dependency graph, so routed steps are treated as SEQUENTIALLY DEPENDENT: a step that follows a
            // Failed routed step is not run, it is recorded as Skipped with the typed reason
            // "DependencyFailed:<failedAgentId>". The policy-appended security review (IsPolicyStep) takes only the
            // goal, not earlier output, so it is independent and still runs. Blocked/Cancelled still stop the plan.
            // 2026-12-14 (FW work class, owner acceptance run2: a report request showed the appended security review "Rakshak Security Audit Report,
            // APPROVED" as the work result): the LAST routed step (never the policy-appended review) writes the DELIVERABLE the person asked for, with the
            // earlier agents' notes; its output is returned as Deliverable. The review still runs and is recorded, it is never the result.
            // (a security review the router chose itself is a review too: the deliverable is the last other routed step when there is one)
            var deliverableIndex = selectedIds.FindLastIndex(s => !s.IsPolicyStep && s.AgentId != "security");
            if (deliverableIndex < 0) deliverableIndex = selectedIds.FindLastIndex(s => !s.IsPolicyStep);
            string? failedDependency = null;
            string? deliverable = null, deliverableAgent = null;
            var notes = new List<(string Agent, string Output)>();
            for (var index = 0; index < selectedIds.Count; index++)
            {
                var (agentId, baseTask, isPolicyStep) = selectedIds[index];
                if (failedDependency is not null && !isPolicyStep)
                {
                    results.Add(await RecordSkippedAsync(agentId, failedDependency).ConfigureAwait(false));
                    continue;
                }
                var subTask = index == deliverableIndex ? DeliverableTask(goal ?? string.Empty, notes) : baseTask;
                // FX 2026-12-14 (acceptance run 3: "build me a to-do web app" ended "a step (Vela) needed Level 3" after 6 s): every step of a plan WRITES TEXT
                // (the executor is a model call; nothing is run, installed or launched), so it is authorized at Level 2 - the agent's own maximum (Level 3 for
                // the coding agent's real builds, git, browser) stays for its tools, which ask the person themselves
                var res = await DispatchCoreAsync(
                    agentId,
                    subTask,
                    (agent, token) => executor(agent, subTask, token),
                    explicitUserConfirmed: false,
                    linked.Token,
                    textOnly: true).ConfigureAwait(false);
                results.Add(res);
                if (res.Status == "Completed" && !isPolicyStep)
                {
                    if (index == deliverableIndex) { deliverable = res.Output; deliverableAgent = res.AgentId; }
                    else notes.Add((res.AgentName, res.Output));
                }
                if (res.Status is "Blocked" or "Cancelled") break;
                if (res.Status == "Failed" && !isPolicyStep) failedDependency ??= res.AgentId;
            }

            sw.Stop();
            var ok = results.Count > 0 && results.All(r => r.Status == "Completed");
            return new MultiAgentPlanResult(planId, goal ?? string.Empty, ok, results, sw.ElapsedMilliseconds, route.By,
                Deliverable: string.IsNullOrWhiteSpace(deliverable) ? null : deliverable, DeliverableAgentId: deliverableAgent);
        }
    }

    /// <summary>Marks the sub-task of the step that writes the deliverable (the executor may give it a larger answer budget).</summary>
    public const string DeliverablePrefix = "Write the finished deliverable the person asked for";

    public const int NoteChars = 3000;

    /// <summary>The deliverable step's task: the person's goal, done completely (not a plan, not a review), using the earlier agents' notes.</summary>
    public static string DeliverableTask(string goal, IReadOnlyList<(string Agent, string Output)> notes)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(DeliverablePrefix).Append(" - the complete result itself, ready to use (not a plan of how to do it, not a review, not a safety audit): ").Append(goal);
        foreach (var (agent, output) in notes.Where(n => !string.IsNullOrWhiteSpace(n.Output)))
        {
            var t = output.Length <= NoteChars ? output : output[..(char.IsHighSurrogate(output[NoteChars - 1]) ? NoteChars - 1 : NoteChars)];
            sb.Append("\n\nNotes from ").Append(agent).Append(":\n").Append(t);
        }
        return sb.ToString();
    }

    private static List<(string AgentId, string SubTask, bool IsPolicyStep)> BuildSteps(AgentRouteResult route, string goal)
    {
        var ids = route.Agents.ToList();
        // Security review is a policy invariant, not an understanding step.
        var appended = !ids.Contains("security");
        if (appended) ids.Add("security");
        return ids.Select(id => (id, SubTaskFor(id, goal), appended && id == "security")).ToList();
    }

    private async Task<AgentRunResult> RecordSkippedAsync(string agentId, string failedDependency)
    {
        var agent = _registry.Agents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.OrdinalIgnoreCase));
        var reason = $"DependencyFailed:{failedDependency}";
        if (agent is not null)
            await _audit.RecordAsync($"agent:{agent.Id}", "agent.dispatch", agent.MaxPermissionTier, "Skipped", reason, CancellationToken.None).ConfigureAwait(false);
        return RecordRun(new AgentRunResult(Guid.NewGuid().ToString("D"), agent?.Id ?? agentId, agent?.Name ?? agentId,
            "Skipped", reason, 0, DateTimeOffset.UtcNow));
    }

    private static string SubTaskFor(string agentId, string goal) => agentId switch
    {
        "coding" => $"Analyze repository code & propose safe changes for: {goal}",
        "research" => $"Synthesize grounded facts and open questions for: {goal}",
        "learning" => $"Create a structured explanation/quiz for: {goal}",
        "data" => $"Analyze structured metrics for: {goal}",
        "security" => $"Audit safety & non-destructive policy compliance for: {goal}",
        _ => $"Handle your part of: {goal}"
    };

    // Audit rows are written with CancellationToken.None on purpose: the run's token may already be cancelled
    // (that is exactly the Cancelled case) and an audit write must never be lost to it.
    public Task<AgentRunResult> DispatchAsync(
        string agentId,
        string taskDescription,
        Func<AgentDefinition, CancellationToken, Task<string>> executor,
        bool explicitUserConfirmed = false,
        CancellationToken ct = default)
        => DispatchCoreAsync(agentId, taskDescription, executor, explicitUserConfirmed, ct, textOnly: false);

    /// <summary>The tier of a plan step that only WRITES TEXT (a model answer: a plan, code shown as text, a report). Running, installing or launching
    /// anything is not a plan step: those tools keep their own Level 3 permission check.</summary>
    public const PermissionTier TextOnlyTier = PermissionTier.Level2Assist;

    private async Task<AgentRunResult> DispatchCoreAsync(
        string agentId,
        string taskDescription,
        Func<AgentDefinition, CancellationToken, Task<string>> executor,
        bool explicitUserConfirmed,
        CancellationToken ct,
        bool textOnly)
    {
        var runId = Guid.NewGuid().ToString("D");
        var sw = Stopwatch.StartNew();

        var agent = _registry.Agents.FirstOrDefault(a =>
            string.Equals(a.Id, agentId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.Name, agentId, StringComparison.OrdinalIgnoreCase));

        if (agent is null)
        {
            return RecordRun(new AgentRunResult(runId, agentId, agentId, "Failed",
                $"Unknown agent '{agentId}'.", 0, DateTimeOffset.UtcNow));
        }

        // Centralized security guard â€” no agent can ever bypass PermissionManager
        var tier = textOnly && agent.MaxPermissionTier > TextOnlyTier ? TextOnlyTier : agent.MaxPermissionTier;
        var decision = _permissions.Authorize(
            actor: $"agent:{agent.Id}",
            actionDescription: taskDescription,
            tier: tier,
            explicitUserConfirmed: explicitUserConfirmed);

        if (!decision.Allowed)
        {
            sw.Stop();
            await _audit.RecordAsync($"agent:{agent.Id}", "agent.dispatch", tier, "Blocked", decision.Reason, CancellationToken.None).ConfigureAwait(false);
            return RecordRun(new AgentRunResult(runId, agent.Id, agent.Name, "Blocked", decision.Reason, sw.ElapsedMilliseconds, DateTimeOffset.UtcNow));
        }

        try
        {
            var output = await executor(agent, ct).ConfigureAwait(false);
            sw.Stop();
            await _audit.RecordAsync($"agent:{agent.Id}", "agent.dispatch", tier, "Completed",
                $"Completed task in {sw.ElapsedMilliseconds}ms.", CancellationToken.None).ConfigureAwait(false);
            return RecordRun(new AgentRunResult(runId, agent.Id, agent.Name, "Completed", output, sw.ElapsedMilliseconds, DateTimeOffset.UtcNow));
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            await _audit.RecordAsync($"agent:{agent.Id}", "agent.dispatch", tier, "Cancelled",
                "Cancelled by user or barge-in.", CancellationToken.None).ConfigureAwait(false);
            return RecordRun(new AgentRunResult(runId, agent.Id, agent.Name, "Cancelled", "Cancelled.", sw.ElapsedMilliseconds, DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            sw.Stop();
            await _audit.RecordAsync($"agent:{agent.Id}", "agent.dispatch", tier, "Failed", ex.Message, CancellationToken.None).ConfigureAwait(false);
            return RecordRun(new AgentRunResult(runId, agent.Id, agent.Name, "Failed", ex.Message, sw.ElapsedMilliseconds, DateTimeOffset.UtcNow));
        }
    }

    private AgentRunResult RecordRun(AgentRunResult res)
    {
        lock (_sync)
        {
            _recentRuns.Insert(0, res);
            if (_recentRuns.Count > 50) _recentRuns.RemoveAt(_recentRuns.Count - 1);
        }
        return res;
    }
}
