using VAANI.Agents;
using VAANI.Agents.Routing;
using VAANI.Security;
using VAANI.Storage;
using Xunit;

namespace VAANI.Tests.Wave2Agents;

public sealed class OrchestratorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"vaani-w2ba-{Guid.NewGuid():N}");

    public OrchestratorTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class ScriptedRouter(params string[] agents) : IAgentRouter
    {
        public string By => "scripted";
        public Task<AgentRouteResult> RouteAsync(string taskText, CancellationToken ct = default)
            => Task.FromResult(new AgentRouteResult("scripted", agents, 1.0, "scripted"));
    }

    private async Task<(AgentOrchestrator orch, AuditLogService audit)> MakeAsync(params string[] routed)
    {
        var db = new VaaniDatabase(Path.Combine(_dir, $"o-{Guid.NewGuid():N}.db"));
        await db.InitializeAsync();
        var audit = new AuditLogService(db.ConnectionString);
        var orch = new AgentOrchestrator(new AgentRegistry(), new PermissionManager(new NonDestructiveGuard()), audit, new ScriptedRouter(routed));
        return (orch, audit);
    }

    [Fact]
    public async Task Cancel_mid_run_is_recorded_as_Cancelled_in_run_and_audit()
    {
        var (orch, audit) = await MakeAsync();
        using var cts = new CancellationTokenSource();
        var res = await orch.DispatchAsync("research", "summarise the topic", async (_, token) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            return "unreachable";
        }, ct: cts.Token);

        Assert.Equal("Cancelled", res.Status);
        Assert.Equal("Cancelled", orch.GetRecentRuns()[0].Status);
        var snap = await audit.GetSnapshotAsync(50);
        Assert.Contains(snap.Entries, e => e.Action == "agent.dispatch" && e.Outcome == "Cancelled");
    }

    [Fact]
    public async Task Failure_after_cancel_token_is_still_audited()
    {
        var (orch, audit) = await MakeAsync();
        using var cts = new CancellationTokenSource();
        var res = await orch.DispatchAsync("research", "summarise the topic", (_, _) =>
        {
            cts.Cancel();
            throw new InvalidOperationException("model offline");
        }, ct: cts.Token);

        Assert.Equal("Failed", res.Status);
        var snap = await audit.GetSnapshotAsync(50);
        Assert.Contains(snap.Entries, e => e.Outcome == "Failed" && e.Detail.Contains("model offline"));
    }

    [Fact]
    public async Task Failed_step_skips_dependent_steps_with_typed_reason()
    {
        var (orch, audit) = await MakeAsync("research", "data");
        var ran = new List<string>();
        var plan = await orch.DecomposeAndRunAsync("plan the quarterly report", (agent, _, _) =>
        {
            ran.Add(agent.Id);
            if (agent.Id == "research") throw new InvalidOperationException("model offline");
            return Task.FromResult("ok");
        });

        Assert.False(plan.Succeeded);
        Assert.DoesNotContain("data", ran);
        var data = plan.Steps.Single(s => s.AgentId == "data");
        Assert.Equal("Skipped", data.Status);
        Assert.StartsWith("DependencyFailed:research", data.Output);
        var snap = await audit.GetSnapshotAsync(50);
        Assert.Contains(snap.Entries, e => e.Outcome == "Skipped" && e.Actor == "agent:data");
    }

    [Fact]
    public async Task Independent_policy_security_review_still_runs_after_failed_step()
    {
        var (orch, _) = await MakeAsync("research");
        var ran = new List<string>();
        var plan = await orch.DecomposeAndRunAsync("plan the quarterly report", (agent, _, _) =>
        {
            ran.Add(agent.Id);
            if (agent.Id == "research") throw new InvalidOperationException("model offline");
            return Task.FromResult("ok");
        });

        Assert.False(plan.Succeeded);
        Assert.Equal(new[] { "research", "security" }, ran);
        Assert.Equal("Completed", plan.Steps.Single(s => s.AgentId == "security").Status);
    }

    [Fact]
    public async Task All_steps_complete_when_none_fail()
    {
        var (orch, _) = await MakeAsync("research", "data");
        var plan = await orch.DecomposeAndRunAsync("plan", (_, _, _) => Task.FromResult("ok"));
        Assert.True(plan.Succeeded);
        Assert.Equal(3, plan.Steps.Count);
    }
}
