using System.Collections.Concurrent;
using System.Diagnostics;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Agents;

public enum AgentMeshState
{
    Spawned,
    Holding,
    Running,
    Completed,
    Blocked,
    Failed,
    Cancelled
}

public sealed record AgentPeerMessage(
    string MessageId,
    string TenantId,
    string FromAgentId,
    string ToAgentId, // specific agentId or "broadcast"
    string Kind,      // request | handoff | hold | unblock | review | status
    string Content,
    DateTimeOffset SentAtUtc);

public sealed record AgentArtifact(
    string Key,
    string ProducerAgentId,
    string Content,
    DateTimeOffset PublishedAtUtc);

public sealed record DynamicAgentSpec(
    string AgentId,
    string Role,
    string TaskDescription,
    IReadOnlyList<string> DependsOnAgentIds,
    IReadOnlyList<string> RequiredArtifacts,
    PermissionTier MaxPermissionTier,
    Func<AgentMeshContext, CancellationToken, Task<string>> Executor);

public sealed record AgentMeshExecutionNode(
    string AgentId,
    string Role,
    AgentMeshState FinalState,
    bool HeldForDependencies,
    IReadOnlyList<string> WaitedOnDependencies,
    string Output,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    long ElapsedMs);

public sealed record TenantExecutionReport(
    string TenantId,
    string Goal,
    bool Succeeded,
    IReadOnlyList<AgentMeshExecutionNode> Agents,
    IReadOnlyList<AgentPeerMessage> Transcript,
    IReadOnlyDictionary<string, AgentArtifact> Artifacts,
    long TotalElapsedMs);

/// <summary>
/// Scoped runtime context handed to each dynamically spawned agent inside a tenant.
/// Strictly isolated to its own TenantId: cannot see or mutate other tenants' mailboxes or artifacts.
/// </summary>
public sealed class AgentMeshContext
{
    private readonly TenantWorkspace _workspace;
    public string TenantId => _workspace.TenantId;
    public string AgentId { get; }
    public string Role { get; }

    internal AgentMeshContext(TenantWorkspace workspace, string agentId, string role)
    {
        _workspace = workspace;
        AgentId = agentId;
        Role = role;
    }

    public AgentPeerMessage SendMessage(string toAgentId, string kind, string content)
        => _workspace.PostMessage(AgentId, toAgentId, kind, content);

    public IReadOnlyList<AgentPeerMessage> GetMessagesForMe()
        => _workspace.GetMessagesFor(AgentId);

    public AgentArtifact PublishArtifact(string key, string content)
        => _workspace.PublishArtifact(AgentId, key, content);

    public Task<AgentArtifact> WaitForArtifactAsync(string key, CancellationToken ct = default)
        => _workspace.WaitForArtifactAsync(AgentId, key, ct);
}

internal sealed class TenantWorkspace
{
    public string TenantId { get; }
    private readonly ConcurrentDictionary<string, DynamicAgentSpec> _agents = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<AgentPeerMessage> _messages = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<AgentArtifact>> _artifactGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, AgentArtifact> _publishedArtifacts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _completionGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, AgentMeshState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _tenantCts = new();

    public TenantWorkspace(string tenantId)
    {
        TenantId = tenantId;
    }

    public CancellationToken TenantToken => _tenantCts.Token;

    public void CancelTenant() => _tenantCts.Cancel();

    public void RegisterAgent(DynamicAgentSpec spec)
    {
        _agents[spec.AgentId] = spec;
        _states[spec.AgentId] = AgentMeshState.Spawned;
        _completionGates.GetOrAdd(spec.AgentId, _ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    public void ResetRunGates()
    {
        foreach (var key in _agents.Keys)
        {
            _states[key] = AgentMeshState.Spawned;
            _completionGates[key] = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public IReadOnlyList<DynamicAgentSpec> GetSpawnedAgents() => _agents.Values.ToList();

    public void SetState(string agentId, AgentMeshState state) => _states[agentId] = state;

    public AgentMeshState GetState(string agentId)
        => _states.TryGetValue(agentId, out var s) ? s : AgentMeshState.Spawned;

    public AgentPeerMessage PostMessage(string fromAgentId, string toAgentId, string kind, string content)
    {
        var msg = new AgentPeerMessage(
            Guid.NewGuid().ToString("N")[..12],
            TenantId,
            fromAgentId,
            toAgentId,
            kind,
            content,
            DateTimeOffset.UtcNow);
        _messages.Enqueue(msg);
        return msg;
    }

    public IReadOnlyList<AgentPeerMessage> GetAllMessages() => _messages.ToArray();

    public IReadOnlyList<AgentPeerMessage> GetMessagesFor(string agentId) => _messages
        .Where(m => string.Equals(m.ToAgentId, agentId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.ToAgentId, "broadcast", StringComparison.OrdinalIgnoreCase))
        .ToList();

    public AgentArtifact PublishArtifact(string producerAgentId, string key, string content)
    {
        var artifact = new AgentArtifact(key, producerAgentId, content, DateTimeOffset.UtcNow);
        _publishedArtifacts[key] = artifact;
        var gate = _artifactGates.GetOrAdd(key, _ => new TaskCompletionSource<AgentArtifact>(TaskCreationOptions.RunContinuationsAsynchronously));
        gate.TrySetResult(artifact);
        PostMessage(producerAgentId, "broadcast", "handoff", $"Published artifact '{key}' ({content.Length} chars).");
        return artifact;
    }

    public async Task<AgentArtifact> WaitForArtifactAsync(string waiterAgentId, string key, CancellationToken ct)
    {
        var gate = _artifactGates.GetOrAdd(key, _ => new TaskCompletionSource<AgentArtifact>(TaskCreationOptions.RunContinuationsAsynchronously));
        if (!gate.Task.IsCompleted)
        {
            SetState(waiterAgentId, AgentMeshState.Holding);
            PostMessage(waiterAgentId, "broadcast", "hold", $"Holding for required artifact '{key}'.");
        }
        using var reg = ct.Register(() => gate.TrySetCanceled(ct));
        var artifact = await gate.Task.ConfigureAwait(false);
        SetState(waiterAgentId, AgentMeshState.Running);
        return artifact;
    }

    public async Task WaitForAgentCompletionAsync(string waiterAgentId, string upstreamAgentId, CancellationToken ct)
    {
        var gate = _completionGates.GetOrAdd(upstreamAgentId, _ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        if (!gate.Task.IsCompleted)
        {
            SetState(waiterAgentId, AgentMeshState.Holding);
            PostMessage(waiterAgentId, upstreamAgentId, "hold", $"Holding until agent '{upstreamAgentId}' completes.");
        }
        using var reg = ct.Register(() => gate.TrySetCanceled(ct));
        var ok = await gate.Task.ConfigureAwait(false);
        if (!ok)
        {
            throw new InvalidOperationException($"Upstream dependency agent '{upstreamAgentId}' failed or was blocked.");
        }
    }

    public void SignalAgentCompleted(string agentId, bool succeeded)
    {
        var gate = _completionGates.GetOrAdd(agentId, _ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        gate.TrySetResult(succeeded);
    }

    public IReadOnlyDictionary<string, AgentArtifact> GetArtifactsSnapshot()
        => new Dictionary<string, AgentArtifact>(_publishedArtifacts, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Multi-Tenant Dynamic Agent Mesh for VAANI.
/// Supports:
/// 1) Isolated multi-tenant workspaces (zero cross-tenant leakage or cancellation interference).
/// 2) Dynamic self-spawning of custom agents (e.g., Designer, Frontend, Backend, QA).
/// 3) Peer-to-peer inter-agent message bus &amp; artifact handoff.
/// 4) Parallel DAG execution with explicit HOLDING barriers (wait for Designer -> unblock Frontend &amp; Backend in parallel -> unblock QA).
/// 5) Mandatory PermissionManager + SHA-256 AuditLogService governance on every spawned agent.
/// </summary>
public sealed class MultiTenantAgentMesh
{
    private readonly PermissionManager _permissions;
    private readonly AuditLogService _audit;
    private readonly ConcurrentDictionary<string, TenantWorkspace> _tenants = new(StringComparer.OrdinalIgnoreCase);

    public MultiTenantAgentMesh(PermissionManager permissions, AuditLogService audit)
    {
        _permissions = permissions;
        _audit = audit;
    }

    public string CreateOrGetTenant(string tenantId)
    {
        var id = string.IsNullOrWhiteSpace(tenantId) ? $"tenant-{Guid.NewGuid():N}"[..16] : tenantId.Trim();
        _tenants.GetOrAdd(id, key => new TenantWorkspace(key));
        return id;
    }

    public void CancelTenant(string tenantId)
    {
        if (_tenants.TryGetValue(tenantId, out var ws))
        {
            ws.CancelTenant();
        }
    }

    public DynamicAgentSpec SpawnAgent(
        string tenantId,
        string agentId,
        string role,
        string taskDescription,
        Func<AgentMeshContext, CancellationToken, Task<string>> executor,
        IReadOnlyList<string>? dependsOnAgentIds = null,
        IReadOnlyList<string>? requiredArtifacts = null,
        PermissionTier maxPermissionTier = PermissionTier.Level2Assist)
    {
        var ws = _tenants.GetOrAdd(tenantId, key => new TenantWorkspace(key));
        var spec = new DynamicAgentSpec(
            agentId.Trim(),
            role.Trim(),
            taskDescription,
            dependsOnAgentIds ?? Array.Empty<string>(),
            requiredArtifacts ?? Array.Empty<string>(),
            maxPermissionTier,
            executor);
        ws.RegisterAgent(spec);
        ws.PostMessage("vaani-coordinator", spec.AgentId, "status", $"Spawned '{spec.AgentId}' ({spec.Role}) in tenant '{tenantId}'.");
        return spec;
    }

    public IReadOnlyList<AgentPeerMessage> GetTenantTranscript(string tenantId)
        => _tenants.TryGetValue(tenantId, out var ws) ? ws.GetAllMessages() : Array.Empty<AgentPeerMessage>();

    public IReadOnlyDictionary<string, AgentArtifact> GetTenantArtifacts(string tenantId)
        => _tenants.TryGetValue(tenantId, out var ws) ? ws.GetArtifactsSnapshot() : new Dictionary<string, AgentArtifact>();

    public async Task<TenantExecutionReport> RunTenantTeamAsync(
        string tenantId,
        string goal,
        bool explicitUserConfirmed = false,
        CancellationToken ct = default,
        string? secondaryPin = null)
    {
        if (!_tenants.TryGetValue(tenantId, out var ws))
        {
            return new TenantExecutionReport(tenantId, goal, false, Array.Empty<AgentMeshExecutionNode>(),
                Array.Empty<AgentPeerMessage>(), new Dictionary<string, AgentArtifact>(), 0);
        }

        var specs = ws.GetSpawnedAgents();
        var knownIds = new HashSet<string>(specs.Select(s => s.AgentId), StringComparer.OrdinalIgnoreCase);
        var missingDeps = specs
            .SelectMany(s => s.DependsOnAgentIds.Where(d => !knownIds.Contains(d)).Select(d => $"{s.AgentId}->{d}"))
            .ToList();
        if (missingDeps.Count > 0)
        {
            ws.PostMessage("vaani-coordinator", "broadcast", "status",
                $"Blocked execution: missing upstream dependency agent(s): {string.Join(", ", missingDeps)}.");
            return new TenantExecutionReport(tenantId, goal, false, Array.Empty<AgentMeshExecutionNode>(),
                ws.GetAllMessages(), ws.GetArtifactsSnapshot(), 0);
        }

        if (HasDependencyCycle(specs))
        {
            ws.PostMessage("vaani-coordinator", "broadcast", "status", "Blocked execution: circular agent dependency cycle detected.");
            return new TenantExecutionReport(tenantId, goal, false, Array.Empty<AgentMeshExecutionNode>(),
                ws.GetAllMessages(), ws.GetArtifactsSnapshot(), 0);
        }

        ws.ResetRunGates();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, ws.TenantToken);
        var token = linkedCts.Token;
        var totalSw = Stopwatch.StartNew();

        // Launch ALL agents concurrently; agents with dependencies HOLD asynchronously until upstream signals!
        var tasks = specs.Select(spec => ExecuteSingleAgentAsync(ws, spec, explicitUserConfirmed, secondaryPin, token)).ToArray();
        var nodes = await Task.WhenAll(tasks).ConfigureAwait(false);
        totalSw.Stop();

        var succeeded = nodes.Length > 0 && nodes.All(n => n.FinalState == AgentMeshState.Completed);
        return new TenantExecutionReport(
            tenantId,
            goal,
            succeeded,
            nodes,
            ws.GetAllMessages(),
            ws.GetArtifactsSnapshot(),
            totalSw.ElapsedMilliseconds);
    }

    private async Task<AgentMeshExecutionNode> ExecuteSingleAgentAsync(
        TenantWorkspace ws,
        DynamicAgentSpec spec,
        bool explicitUserConfirmed,
        string? secondaryPin,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var startedAt = DateTimeOffset.UtcNow;
        var waitedOn = new List<string>();
        bool held = false;

        // 1. Mandatory centralized security check (no dynamically spawned agent can bypass PermissionManager)
        var decision = _permissions.Authorize(
            actor: $"tenant:{ws.TenantId}/agent:{spec.AgentId}",
            actionDescription: spec.TaskDescription,
            tier: spec.MaxPermissionTier,
            explicitUserConfirmed: explicitUserConfirmed,
            isVoiceInput: false,
            asrConfidence: null,
            secondaryPin: secondaryPin);

        if (!decision.Allowed)
        {
            ws.SetState(spec.AgentId, AgentMeshState.Blocked);
            ws.SignalAgentCompleted(spec.AgentId, succeeded: false);
            await _audit.RecordAsync($"tenant:{ws.TenantId}/agent:{spec.AgentId}", "mesh.execute", spec.MaxPermissionTier, "Blocked", decision.Reason, ct).ConfigureAwait(false);
            sw.Stop();
            return new AgentMeshExecutionNode(spec.AgentId, spec.Role, AgentMeshState.Blocked, false, waitedOn, decision.Reason, startedAt, DateTimeOffset.UtcNow, sw.ElapsedMilliseconds);
        }

        try
        {
            // 2. HOLD barrier on upstream agents
            foreach (var depAgent in spec.DependsOnAgentIds)
            {
                held = true;
                waitedOn.Add($"agent:{depAgent}");
                await ws.WaitForAgentCompletionAsync(spec.AgentId, depAgent, ct).ConfigureAwait(false);
            }

            // 3. HOLD barrier on required peer artifacts (e.g., Designer's "design-tokens")
            foreach (var reqArtifact in spec.RequiredArtifacts)
            {
                held = true;
                waitedOn.Add($"artifact:{reqArtifact}");
                _ = await ws.WaitForArtifactAsync(spec.AgentId, reqArtifact, ct).ConfigureAwait(false);
            }

            if (held)
            {
                ws.PostMessage(spec.AgentId, "broadcast", "unblock", $"All dependencies satisfied ({string.Join(", ", waitedOn)}); starting work.");
            }

            ws.SetState(spec.AgentId, AgentMeshState.Running);
            var ctx = new AgentMeshContext(ws, spec.AgentId, spec.Role);
            var output = await spec.Executor(ctx, ct).ConfigureAwait(false);

            ws.SetState(spec.AgentId, AgentMeshState.Completed);
            ws.SignalAgentCompleted(spec.AgentId, succeeded: true);
            sw.Stop();

            await _audit.RecordAsync($"tenant:{ws.TenantId}/agent:{spec.AgentId}", "mesh.execute", spec.MaxPermissionTier, "Completed",
                $"Completed in {sw.ElapsedMilliseconds}ms (held={held}).", ct).ConfigureAwait(false);

            return new AgentMeshExecutionNode(spec.AgentId, spec.Role, AgentMeshState.Completed, held, waitedOn, output, startedAt, DateTimeOffset.UtcNow, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            ws.SetState(spec.AgentId, AgentMeshState.Cancelled);
            ws.SignalAgentCompleted(spec.AgentId, succeeded: false);
            sw.Stop();
            return new AgentMeshExecutionNode(spec.AgentId, spec.Role, AgentMeshState.Cancelled, held, waitedOn, "Cancelled.", startedAt, DateTimeOffset.UtcNow, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            ws.SetState(spec.AgentId, AgentMeshState.Failed);
            ws.SignalAgentCompleted(spec.AgentId, succeeded: false);
            sw.Stop();
            await _audit.RecordAsync($"tenant:{ws.TenantId}/agent:{spec.AgentId}", "mesh.execute", spec.MaxPermissionTier, "Failed", ex.Message, ct).ConfigureAwait(false);
            return new AgentMeshExecutionNode(spec.AgentId, spec.Role, AgentMeshState.Failed, held, waitedOn, ex.Message, startedAt, DateTimeOffset.UtcNow, sw.ElapsedMilliseconds);
        }
    }

    private static bool HasDependencyCycle(IReadOnlyList<DynamicAgentSpec> specs)
    {
        var map = specs.ToDictionary(s => s.AgentId, s => s.DependsOnAgentIds, StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool Dfs(string id)
        {
            if (visiting.Contains(id)) return true;
            if (visited.Contains(id)) return false;
            visiting.Add(id);
            if (map.TryGetValue(id, out var deps))
            {
                foreach (var d in deps)
                {
                    if (map.ContainsKey(d) && Dfs(d)) return true;
                }
            }
            visiting.Remove(id);
            visited.Add(id);
            return false;
        }

        return specs.Any(s => Dfs(s.AgentId));
    }
}
