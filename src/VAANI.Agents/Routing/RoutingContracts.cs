namespace VAANI.Agents.Routing;

/// <summary>What a conversational turn turns into. No "mission" objects for everyday requests.</summary>
public enum ConversationTurnKind { Reply, Act, Work, Remember }

/// <summary>Plan produced by an <see cref="IConversationMind"/> for one turn. <c>By</c> is "model" or "rules".</summary>
public sealed record ConversationPlan(
    ConversationTurnKind Kind,
    string Content,
    string Emotion,
    string Intent,
    string By);

/// <summary>Turn in, plan out (reply | act | work | remember).</summary>
public interface IConversationMind
{
    /// <summary>"model" for a language-model mind, "rules" for the degraded offline fallback.</summary>
    string By { get; }

    ConversationPlan Plan(ConversationMindContext context);
}

public enum RouteFailureKind
{
    /// <summary>No model reachable (not configured, threw, returned nothing). The only kind that allows the rules fallback.</summary>
    Unavailable,
    /// <summary>The model answered but the packet is malformed, names an unknown agent or has an out-of-range confidence.</summary>
    Invalid,
    /// <summary>The packet is valid but confidence is below the threshold.</summary>
    LowConfidence
}

public sealed record RouteFailure(RouteFailureKind Kind, string Message);

/// <summary>
/// Result of routing a task. Either <see cref="Failure"/> is null and <see cref="Agents"/> is non-empty,
/// or <see cref="Failure"/> is set. <see cref="By"/> is "model" or "rules" (degraded fallback).
/// </summary>
public sealed record AgentRouteResult(
    string By,
    IReadOnlyList<string> Agents,
    double Confidence,
    string Reason,
    RouteFailure? Failure = null)
{
    public bool Succeeded => Failure is null;

    public static AgentRouteResult Fail(string by, RouteFailureKind kind, string message) =>
        new(by, Array.Empty<string>(), 0, message, new RouteFailure(kind, message));
}

public interface IAgentRouter
{
    string By { get; }

    Task<AgentRouteResult> RouteAsync(string taskText, CancellationToken ct = default);
}
