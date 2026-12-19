namespace VAANI.Agents.Routing;

/// <summary>
/// DEGRADED FALLBACK (<c>By = "rules"</c>): the legacy keyword agent selection, extracted unchanged from
/// AgentOrchestrator.SelectAgentsForGoal. It does not understand language; it is used ONLY when the model
/// router reports <see cref="RouteFailureKind.Unavailable"/>, never on Invalid or LowConfidence.
/// Security review is always appended, as before.
/// </summary>
public sealed class RulesAgentRouter : IAgentRouter
{
    public string By => "rules";

    public Task<AgentRouteResult> RouteAsync(string taskText, CancellationToken ct = default)
    {
        var lower = (taskText ?? string.Empty).ToLowerInvariant();
        var ids = new List<string>();

        if (lower.Contains("code") || lower.Contains("bug") || lower.Contains("refactor") || lower.Contains("build"))
            ids.Add("coding");
        if (lower.Contains("research") || lower.Contains("compare") || lower.Contains("explain") || ids.Count == 0)
            ids.Add("research");
        if (lower.Contains("learn") || lower.Contains("study") || lower.Contains("teach"))
            ids.Add("learning");
        if (lower.Contains("data") || lower.Contains("csv") || lower.Contains("chart"))
            ids.Add("data");
        ids.Add("security");

        return Task.FromResult(new AgentRouteResult(By, ids, 0.3,
            "Degraded keyword fallback: no model was available."));
    }
}

/// <summary>
/// Model first; the rules router runs only when the model router is Unavailable. Invalid and LowConfidence
/// surface as honest failures.
/// </summary>
public sealed class FallbackAgentRouter : IAgentRouter
{
    private readonly IAgentRouter _primary;
    private readonly IAgentRouter _fallback;

    public FallbackAgentRouter(IAgentRouter primary, IAgentRouter fallback)
    {
        _primary = primary;
        _fallback = fallback;
    }

    public string By => _primary.By;

    public async Task<AgentRouteResult> RouteAsync(string taskText, CancellationToken ct = default)
    {
        var result = await _primary.RouteAsync(taskText, ct).ConfigureAwait(false);
        if (result.Failure?.Kind == RouteFailureKind.Unavailable)
            return await _fallback.RouteAsync(taskText, ct).ConfigureAwait(false);
        return result;
    }
}
