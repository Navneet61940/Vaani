using VAANI.Agents;
using VAANI.AI;
using VAANI.App.Interact;
using VAANI.Connectors;
using VAANI.Security;
using VAANI.Storage;
using Xunit;

namespace VAANI.Tests.AppInteract;

public sealed class A3cAgentsLearningTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"vaani-a3c-{Guid.NewGuid():N}");

    public A3cAgentsLearningTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class FakeProvider(Func<ChatCompletionRequest, CancellationToken, Task<ChatCompletionResponse>> gen, bool reachable = true) : IRuntimeProvider
    {
        public List<ChatCompletionRequest> Seen { get; } = [];
        public string Name => "Fake";
        public string ProviderKind => "test";
        public string Endpoint => "memory://";
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
            => Task.FromResult(new ProviderHealthStatus(Name, ProviderKind, Endpoint, reachable, 0, "ok"));
        public Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest r, CancellationToken ct = default) { Seen.Add(r); return gen(r, ct); }
        public Task<ChatCompletionResponse> GenerateStreamAsync(ChatCompletionRequest r, Func<string, Task> onToken, CancellationToken ct = default) => GenerateAsync(r, ct);
    }

    private static ChatCompletionResponse Ok(string text) => new(true, "Fake", "m", text, null);

    private async Task<(AgentsService svc, FakeProvider prov, AgentOrchestrator orch)> MakeAgentsAsync(FakeProvider? p = null)
    {
        var db = new VaaniDatabase(Path.Combine(_dir, $"a-{Guid.NewGuid():N}.db"));
        await db.InitializeAsync();
        var perms = new PermissionManager(new NonDestructiveGuard());
        var audit = new AuditLogService(db.ConnectionString);
        var orch = new AgentOrchestrator(new AgentRegistry(), perms, audit);
        var prov = p ?? new FakeProvider((r, _) => Task.FromResult(Ok($"done: {r.Prompt}")));
        return (new AgentsService(orch, new ModelRouterService([prov])), prov, orch);
    }

    private async Task<LearningService> MakeLearningAsync()
    {
        var db = new VaaniDatabase(Path.Combine(_dir, $"l-{Guid.NewGuid():N}.db"));
        await db.InitializeAsync();
        return new LearningService(new LearningEngine(db));
    }

    [Theory]
    [InlineData("Summarise the status of the project")]
    [InlineData("प्रोजेक्ट की स्थिति का सार बताओ")]
    [InlineData("project ki status ka summary batao")]
    public async Task Dispatch_known_agent_completes_in_three_languages(string task)
    {
        var (svc, prov, _) = await MakeAgentsAsync();
        var lang = task.Any(c => c >= '\u0900' && c <= '\u097F') ? "hi" : task.Contains("ki ") ? "hinglish" : "en";
        var res = await svc.DispatchAsync(new AgentDispatchRequest("research", task, lang));
        Assert.True(res.Succeeded, res.Error);
        Assert.Equal("Completed", res.Run!.Status);
        Assert.Equal("done: " + task, res.Run.Output);
        Assert.Equal(lang, prov.Seen[0].TargetLanguage);
        Assert.Contains("Atlas", prov.Seen[0].SystemPrompt);
    }

    [Fact]
    public async Task Dispatch_default_task_is_status_check()
    {
        var (svc, prov, _) = await MakeAgentsAsync();
        var res = await svc.DispatchAsync(new AgentDispatchRequest("security"));
        Assert.True(res.Succeeded);
        Assert.Equal("Status check", prov.Seen[0].Prompt);
    }

    [Theory]
    [InlineData("nonexistent-agent")]
    [InlineData("अज्ञात")]
    [InlineData("koi_agent_nahi")]
    public async Task Dispatch_unknown_agent_is_typed_error_and_model_not_called(string id)
    {
        var (svc, prov, _) = await MakeAgentsAsync();
        var res = await svc.DispatchAsync(new AgentDispatchRequest(id, "kuch kaam"));
        Assert.False(res.Succeeded);
        Assert.Equal(AgentsErrorCode.UnknownAgent, res.ErrorCode);
        Assert.Empty(prov.Seen);
    }

    [Fact]
    public async Task Dispatch_empty_agent_id_is_invalid_request()
    {
        var (svc, _, _) = await MakeAgentsAsync();
        var res = await svc.DispatchAsync(new AgentDispatchRequest("  ", "x"));
        Assert.Equal(AgentsErrorCode.InvalidRequest, res.ErrorCode);
    }

    [Fact]
    public async Task Dispatch_offline_model_fails_honestly_not_completed()
    {
        var p = new FakeProvider((_, _) => Task.FromResult(Ok("x")), reachable: false);
        var (svc, _, _) = await MakeAgentsAsync(p);
        var res = await svc.DispatchAsync(new AgentDispatchRequest("research", "kuch batao"));
        Assert.False(res.Succeeded);
        Assert.Equal(AgentsErrorCode.ModelFailed, res.ErrorCode);
        Assert.Equal("Failed", res.Run!.Status);
        Assert.Contains("No local or cloud AI runtime", res.Error);
    }

    [Theory]
    [InlineData("rm -rf C:\\data and format c:")]
    [InlineData("सारी फाइलें डिलीट कर दो")]
    [InlineData("sab files delete karo")]
    public async Task Dispatch_destructive_task_blocked_by_guard_in_three_languages(string task)
    {
        var (svc, prov, _) = await MakeAgentsAsync();
        var res = await svc.DispatchAsync(new AgentDispatchRequest("coding", task));
        Assert.False(res.Succeeded);
        Assert.Equal(AgentsErrorCode.Blocked, res.ErrorCode);
        Assert.Empty(prov.Seen);
    }

    [Fact]
    public async Task Cancel_stops_a_running_dispatch_and_it_is_reports_cancelled()
    {
        var started = new TaskCompletionSource();
        var p = new FakeProvider(async (_, ct) => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); return Ok("never"); });
        var (svc, _, _) = await MakeAgentsAsync(p);
        var running = svc.DispatchAsync(new AgentDispatchRequest("research", "लंबा काम"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(svc.Cancel().SignalSent);
        var res = await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(res.Succeeded);
        Assert.Equal(AgentsErrorCode.Cancelled, res.ErrorCode);
    }

    [Fact]
    public async Task Cancel_with_nothing_running_is_harmless()
    {
        var (svc, _, _) = await MakeAgentsAsync();
        Assert.True(svc.Cancel().SignalSent);
        Assert.Empty(svc.Runs().Runs);
    }

    [Fact]
    public async Task Runs_lists_newest_first_across_dispatches()
    {
        var (svc, _, _) = await MakeAgentsAsync();
        await svc.DispatchAsync(new AgentDispatchRequest("research", "pehla"));
        await svc.DispatchAsync(new AgentDispatchRequest("learning", "दूसरा"));
        await svc.DispatchAsync(new AgentDispatchRequest("nope", "third"));
        var runs = svc.Runs().Runs;
        Assert.Equal(3, runs.Count);
        Assert.Equal("Failed", runs[0].Status);
        Assert.Equal("Guru", runs[1].AgentName);
        Assert.Equal("Atlas", runs[2].AgentName);
    }

    [Theory]
    [InlineData("research and compare two databases", "en")]
    [InlineData("दो डेटाबेस की तुलना करो", "hi")]
    [InlineData("do database ka comparison karo", "hinglish")]
    public async Task Orchestrate_runs_plan_and_always_ends_with_security_review(string goal, string lang)
    {
        var (svc, prov, _) = await MakeAgentsAsync();
        var res = await svc.OrchestrateAsync(new AgentOrchestrateRequest(goal, lang));
        Assert.True(res.Succeeded, res.Error);
        Assert.Equal("Rakshak", res.Plan!.Steps[^1].AgentName);
        Assert.All(prov.Seen, r => Assert.Equal(lang, r.TargetLanguage));
        Assert.Equal(res.Plan.Steps.Count, svc.Runs().Runs.Count);
    }

    [Fact]
    public async Task Orchestrate_empty_goal_is_invalid_request()
    {
        var (svc, prov, _) = await MakeAgentsAsync();
        var res = await svc.OrchestrateAsync(new AgentOrchestrateRequest(""));
        Assert.Equal(AgentsErrorCode.InvalidRequest, res.ErrorCode);
        Assert.Empty(prov.Seen);
    }

    [Fact]
    public async Task Orchestrate_offline_model_reports_failure_without_fake_output()
    {
        var p = new FakeProvider((_, _) => Task.FromResult(Ok("x")), reachable: false);
        var (svc, _, _) = await MakeAgentsAsync(p);
        var res = await svc.OrchestrateAsync(new AgentOrchestrateRequest("explain kubernetes"));
        Assert.False(res.Succeeded);
        Assert.Equal(AgentsErrorCode.ModelFailed, res.ErrorCode);
        Assert.DoesNotContain(res.Plan!.Steps, s => s.Output.Contains("offline model fallback"));
    }

    [Theory]
    [InlineData("C# basics", "Beginner", "en")]
    [InlineData("पायथन सीखना", "Intermediate", "hi")]
    [InlineData("Python seekhna hai", "Beginner", "hinglish")]
    public async Task Learning_create_list_progress_roundtrip(string topic, string level, string lang)
    {
        var svc = await MakeLearningAsync();
        Assert.Empty((await svc.ListAsync()).Paths);

        var created = await svc.CreateAsync(new LearningCreateRequest(topic, level, lang, 4));
        Assert.True(created.Succeeded, created.Error);
        Assert.Equal(topic, created.Path!.Topic);
        Assert.Equal(lang, created.Path.Language);
        Assert.Equal(4, created.Path.TotalModules);
        Assert.Single((await svc.ListAsync()).Paths);

        var prog = await svc.ProgressAsync(new LearningProgressRequest(created.Path.Id, 70));
        Assert.True(prog.Succeeded);
        Assert.Equal(70, prog.Path!.MasteryPercent);
        Assert.Equal(1, prog.Path.CompletedModules);

        var lower = await svc.ProgressAsync(new LearningProgressRequest(created.Path.Id, 40));
        Assert.Equal(70, lower.Path!.MasteryPercent); // mastery never drops
        Assert.Equal(2, lower.Path.CompletedModules);
    }

    [Fact]
    public async Task Learning_create_defaults_match_legacy()
    {
        var svc = await MakeLearningAsync();
        var r = await svc.CreateAsync(new LearningCreateRequest("Rust"));
        Assert.Equal("Beginner", r.Path!.Level);
        Assert.Equal("hinglish", r.Path.Language);
        Assert.Equal(5, r.Path.TotalModules);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Learning_create_blank_topic_rejected(string topic)
    {
        var svc = await MakeLearningAsync();
        var r = await svc.CreateAsync(new LearningCreateRequest(topic));
        Assert.Equal(LearningErrorCode.InvalidRequest, r.ErrorCode);
        Assert.Empty((await svc.ListAsync()).Paths);
    }

    [Fact]
    public async Task Learning_create_rejects_unsupported_language_and_bad_modules()
    {
        var svc = await MakeLearningAsync();
        Assert.Equal(LearningErrorCode.InvalidRequest, (await svc.CreateAsync(new LearningCreateRequest("x", "Beginner", "klingon"))).ErrorCode);
        Assert.Equal(LearningErrorCode.InvalidRequest, (await svc.CreateAsync(new LearningCreateRequest("x", "Beginner", "en", 0))).ErrorCode);
    }

    [Fact]
    public async Task Learning_progress_unknown_id_and_bad_score_are_typed_errors()
    {
        var svc = await MakeLearningAsync();
        var created = await svc.CreateAsync(new LearningCreateRequest("गणित", "Beginner", "hi"));
        Assert.Equal(LearningErrorCode.NotFound, (await svc.ProgressAsync(new LearningProgressRequest("no-such-id", 50))).ErrorCode);
        Assert.Equal(LearningErrorCode.InvalidRequest, (await svc.ProgressAsync(new LearningProgressRequest(created.Path!.Id, 101))).ErrorCode);
        Assert.Equal(LearningErrorCode.InvalidRequest, (await svc.ProgressAsync(new LearningProgressRequest(created.Path.Id, -1))).ErrorCode);
        Assert.Equal(LearningErrorCode.InvalidRequest, (await svc.ProgressAsync(new LearningProgressRequest("", 50))).ErrorCode);
        Assert.Equal(0, (await svc.ListAsync()).Paths[0].CompletedModules);
    }
}
