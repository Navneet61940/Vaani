using VAANI.Agents;
using VAANI.Agents.Routing;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.BrainRouting;

public sealed class BrainRoutingTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vaani-route-" + Guid.NewGuid().ToString("N"));
    private readonly AgentRegistry _registry = new();

    public BrainRoutingTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private ModelAgentRouter Router(Func<string, CancellationToken, Task<string?>>? model, double min = 0.5) =>
        new(model, _registry.Agents, min);

    private static Func<string, CancellationToken, Task<string?>> Says(string json) =>
        (_, _) => Task.FromResult<string?>(json);

    private async Task<AgentOrchestrator> OrchestratorAsync(Func<string, CancellationToken, Task<string?>>? model)
    {
        var db = new VaaniDatabase(Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".db"));
        await db.InitializeAsync();
        return new AgentOrchestrator(_registry, TestGrants.L3(new PermissionManager(new NonDestructiveGuard())),
            new AuditLogService(db.ConnectionString), model);
    }

    [Fact]
    public async Task Model_valid_packet_is_accepted_and_labelled_model()
    {
        var r = await Router(Says("```json\n{\"agents\":[\"Coding\",\"data\"],\"confidence\":0.9,\"reason\":\"code + csv\"}\n```"))
            .RouteAsync("fix the bug in my csv importer");
        Assert.True(r.Succeeded);
        Assert.Equal("model", r.By);
        Assert.Equal(new[] { "coding", "data" }, r.Agents);
        Assert.Equal(0.9, r.Confidence, 3);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"agents\":[\"coding\"],\"confidence\":\"high\"}")]
    [InlineData("{\"agents\":\"coding\",\"confidence\":0.9}")]
    [InlineData("{\"agents\":[],\"confidence\":0.9}")]
    [InlineData("{\"agents\":[\"coding\",,],\"confidence\":0.9}")]
    public async Task Malformed_packet_is_Invalid(string json)
    {
        var r = await Router(Says(json)).RouteAsync("anything");
        Assert.Equal(RouteFailureKind.Invalid, r.Failure?.Kind);
    }

    [Fact]
    public async Task Unknown_agent_id_is_Invalid()
    {
        var r = await Router(Says("{\"agents\":[\"coding\",\"hacker\"],\"confidence\":0.9,\"reason\":\"x\"}")).RouteAsync("x");
        Assert.Equal(RouteFailureKind.Invalid, r.Failure?.Kind);
        Assert.Contains("hacker", r.Failure!.Message);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("-0.1")]
    public async Task Confidence_out_of_range_is_Invalid(string conf)
    {
        var r = await Router(Says("{\"agents\":[\"research\"],\"confidence\":" + conf + ",\"reason\":\"x\"}")).RouteAsync("x");
        Assert.Equal(RouteFailureKind.Invalid, r.Failure?.Kind);
    }

    [Fact]
    public async Task Low_confidence_is_LowConfidence_failure()
    {
        var r = await Router(Says("{\"agents\":[\"research\"],\"confidence\":0.2,\"reason\":\"unsure\"}")).RouteAsync("x");
        Assert.Equal(RouteFailureKind.LowConfidence, r.Failure?.Kind);
        Assert.False(r.Succeeded);
    }

    [Fact]
    public async Task Null_delegate_null_answer_and_throw_are_Unavailable()
    {
        Assert.Equal(RouteFailureKind.Unavailable, (await Router(null).RouteAsync("x")).Failure?.Kind);
        Assert.Equal(RouteFailureKind.Unavailable,
            (await Router((_, _) => Task.FromResult<string?>(null)).RouteAsync("x")).Failure?.Kind);
        Assert.Equal(RouteFailureKind.Unavailable,
            (await Router((_, _) => throw new InvalidOperationException("down")).RouteAsync("x")).Failure?.Kind);
    }

    [Fact]
    public async Task Unavailable_model_falls_back_to_rules_labelled_rules()
    {
        var router = new FallbackAgentRouter(Router(null), new RulesAgentRouter());
        var r = await router.RouteAsync("please refactor this code");
        Assert.True(r.Succeeded);
        Assert.Equal("rules", r.By);
        Assert.Contains("coding", r.Agents);
        Assert.Contains("security", r.Agents);
    }

    [Theory]
    [InlineData("{\"agents\":[\"nope\"],\"confidence\":0.9}", RouteFailureKind.Invalid)]
    [InlineData("{\"agents\":[\"research\"],\"confidence\":0.1}", RouteFailureKind.LowConfidence)]
    public async Task Rules_are_never_used_on_Invalid_or_LowConfidence(string json, RouteFailureKind expected)
    {
        var router = new FallbackAgentRouter(Router(Says(json)), new RulesAgentRouter());
        var r = await router.RouteAsync("refactor the code and fix the bug");
        Assert.Equal(expected, r.Failure?.Kind);
        Assert.Equal("model", r.By);
    }

    [Theory]
    [InlineData("please refactor this code and fix the bug")]
    [InlineData("इस कोड को refactor करो और bug ठीक करो")]
    [InlineData("is code ka bug theek karo aur refactor karo")]
    public async Task Working_model_always_wins_over_keywords_in_all_three_languages(string text)
    {
        // The model decides "learning" although the text contains coding keywords: rules must not override it.
        var router = new FallbackAgentRouter(
            Router(Says("{\"agents\":[\"learning\"],\"confidence\":0.8,\"reason\":\"wants to be taught\"}")),
            new RulesAgentRouter());
        var r = await router.RouteAsync(text);
        Assert.Equal("model", r.By);
        Assert.Equal(new[] { "learning" }, r.Agents);
        Assert.DoesNotContain("coding", r.Agents);
    }

    [Theory]
    [InlineData("He said my name is Ravi, please research his company")]
    [InlineData("उसने कहा मेरा नाम रवि है, उसकी कंपनी पर रिसर्च करो")]
    [InlineData("usne kaha mera naam Ravi hai, uski company par research karo")]
    public async Task Reported_speech_is_sent_whole_to_the_model_and_not_keyword_handled(string text)
    {
        string? seenPrompt = null;
        var router = new FallbackAgentRouter(
            Router((p, _) => { seenPrompt = p; return Task.FromResult<string?>("{\"agents\":[\"research\"],\"confidence\":0.9,\"reason\":\"asks research\"}"); }),
            new RulesAgentRouter());
        var r = await router.RouteAsync(text);
        Assert.Equal("model", r.By);
        Assert.Equal(new[] { "research" }, r.Agents);
        Assert.Contains(text, seenPrompt);
    }

    [Theory]
    [InlineData("He said my name is Ravi.")]
    [InlineData("usne kaha mera naam Ravi hai")]
    public void Rules_mind_does_not_store_a_reported_name(string text)
    {
        var plan = new BuiltInConversationMind().Plan(Ctx(text));
        Assert.Equal("rules", plan.By);
        Assert.NotEqual("intro", plan.Intent);
        Assert.NotEqual(ConversationTurnKind.Remember, plan.Kind);
    }

    [Theory]
    [InlineData("My name is Ravi.", LanguageCode.English)]
    [InlineData("Hi, mera naam Ravi hai.", LanguageCode.Hinglish)]
    [InlineData("mera naam Ravi.", LanguageCode.Hindi)]
    public void Rules_mind_still_remembers_a_genuine_self_introduction(string text, LanguageCode lang)
    {
        var plan = new BuiltInConversationMind().Plan(Ctx(text, lang));
        Assert.Equal(ConversationTurnKind.Remember, plan.Kind);
        Assert.Equal("rules", plan.By);
        Assert.Contains("Ravi", plan.Content);
    }

    [Fact]
    public void Rules_mind_marks_plain_replies_as_Reply()
    {
        var plan = new BuiltInConversationMind().Plan(Ctx("Hi how are you"));
        Assert.Equal(ConversationTurnKind.Reply, plan.Kind);
    }

    [Fact]
    public async Task Orchestrator_surfaces_model_label_and_runs_validated_agents()
    {
        var orch = await OrchestratorAsync(Says("{\"agents\":[\"data\"],\"confidence\":0.9,\"reason\":\"csv\"}"));
        var res = await orch.DecomposeAndRunAsync("analyse sales.csv", (a, t, _) => Task.FromResult(a.Id));
        Assert.Equal("model", res.RoutedBy);
        Assert.Null(res.RouteFailure);
        Assert.Equal(new[] { "data", "security" }, res.Steps.Select(s => s.AgentId));
        Assert.True(res.Succeeded);
    }

    [Fact]
    public async Task Orchestrator_without_model_labels_rules()
    {
        var orch = await OrchestratorAsync(null);
        var res = await orch.DecomposeAndRunAsync("fix the bug", (a, t, _) => Task.FromResult(a.Id));
        Assert.Equal("rules", res.RoutedBy);
        Assert.Equal(new[] { "coding", "security" }, res.Steps.Select(s => s.AgentId));
    }

    [Fact]
    public async Task Orchestrator_with_throwing_model_falls_back_to_rules()
    {
        var orch = await OrchestratorAsync((_, _) => throw new IOException("offline"));
        var res = await orch.DecomposeAndRunAsync("fix the bug", (a, t, _) => Task.FromResult(a.Id));
        Assert.Equal("rules", res.RoutedBy);
        Assert.True(res.Succeeded);
    }

    [Fact]
    public async Task Orchestrator_surfaces_invalid_model_answer_as_failure_without_running_agents()
    {
        var orch = await OrchestratorAsync(Says("{\"agents\":[\"ghost\"],\"confidence\":0.9}"));
        var ran = 0;
        var res = await orch.DecomposeAndRunAsync("fix the bug", (a, t, _) => { ran++; return Task.FromResult("x"); });
        Assert.False(res.Succeeded);
        Assert.Equal("model", res.RoutedBy);
        Assert.StartsWith("Invalid", res.RouteFailure);
        Assert.Equal(0, ran);
        Assert.Empty(res.Steps);
    }

    private static ConversationMindContext Ctx(string text, LanguageCode lang = LanguageCode.English) =>
        new(text, lang, Array.Empty<MemoryItem>(), Array.Empty<FocusTask>(), Array.Empty<ExtensionSelectionMatch>(),
            0, Array.Empty<ConversationKnowledgeSnippet>());
}
