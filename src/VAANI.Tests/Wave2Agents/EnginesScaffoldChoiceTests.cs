using VAANI.Agents;
using VAANI.Core.Voe;
using VAANI.Security;
using VAANI.Storage;
using Xunit;

namespace VAANI.Tests.Wave2Agents;

/// <summary>Wave-2 defect 4: what the user wants (framework/preset) is understood by a model; rules are a labelled degraded fallback.</summary>
public sealed class EnginesScaffoldChoiceTests : IAsyncLifetime
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"vaani-w2eng-{Guid.NewGuid():N}.db");
    private VaaniDatabase _database = null!;
    private AuditLogService _audit = null!;
    private AutonomousDevEngine _dev = null!;

    public async Task InitializeAsync()
    {
        _database = new VaaniDatabase(_db);
        await _database.InitializeAsync();
        var perms = new PermissionManager(new NonDestructiveGuard());
        _audit = new AuditLogService(_database.ConnectionString);
        _dev = new AutonomousDevEngine(new CodingAssistantService(perms, new VoeVerifier(), _audit), perms, _audit);
    }

    public Task DisposeAsync()
    {
        try { if (File.Exists(_db)) File.Delete(_db); } catch { }
        return Task.CompletedTask;
    }

    private FullStackWebSkillEngine Engine(ScaffoldChoiceModel? model) => new(_dev, _audit, model);

    [Theory]
    [InlineData("Build me a Next.js shop")]
    [InlineData("मुझे नेक्स्ट जे एस वाली दुकान चाहिए")]
    [InlineData("mujhe nextjs wali dukaan banao")]
    public async Task ModelPath_IsUsed_InAllThreeLanguages(string request)
    {
        var calls = 0;
        var e = Engine((r, _) => { calls++; return Task.FromResult<ScaffoldChoicePacket?>(new("nextjs", "neo-saas", 0.9, "model read it")); });
        var c = await e.ResolveScaffoldChoiceAsync(request);
        Assert.True(c.Succeeded);
        Assert.Equal("model", c.By);
        Assert.Equal("nextjs", c.Framework);
        Assert.Equal("neo-saas", c.Preset);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ModelUnavailable_NullOrThrows_FallsBackToRules_Labelled()
    {
        foreach (var model in new ScaffoldChoiceModel?[] { null, (_, _) => Task.FromResult<ScaffoldChoicePacket?>(null), (_, _) => throw new InvalidOperationException("down") })
        {
            var c = await Engine(model).ResolveScaffoldChoiceAsync("angular");
            Assert.True(c.Succeeded);
            Assert.Equal("rules", c.By);
            Assert.Equal("angular", c.Framework);
        }
    }

    [Theory]
    [InlineData("should I use nextjs or angular?")]
    [InlineData("he said he wants angular but I am not sure")]
    [InlineData("kya mujhe nextjs lena chahiye?")]
    [InlineData("क्या मुझे angular इस्तेमाल करना चाहिए?")]
    [InlineData("usne kaha flutter chahiye, par main nahi janta")]
    [InlineData("build a landing page")]
    public async Task RulesFallback_NeverTriggersOnQuestionsReportedSpeechOrSentences(string request)
    {
        var c = await Engine(null).ResolveScaffoldChoiceAsync(request);
        Assert.False(c.Succeeded);
        Assert.Equal("rules", c.By);
        Assert.Equal(ChoiceFailureKind.Unavailable, c.Failure!.Kind);
    }

    [Fact]
    public async Task InvalidModelAnswer_IsHonestFailure_NotRulesFallback()
    {
        var c = await Engine((_, _) => Task.FromResult<ScaffoldChoicePacket?>(new("cobol", "glass-cyber", 0.9, null))).ResolveScaffoldChoiceAsync("angular");
        Assert.False(c.Succeeded);
        Assert.Equal("model", c.By);
        Assert.Equal(ChoiceFailureKind.Invalid, c.Failure!.Kind);
    }

    [Fact]
    public async Task LowConfidence_IsHonestFailure_NotRulesFallback()
    {
        var c = await Engine((_, _) => Task.FromResult<ScaffoldChoicePacket?>(new("nextjs", "glass-cyber", 0.2, null))).ResolveScaffoldChoiceAsync("angular");
        Assert.False(c.Succeeded);
        Assert.Equal(ChoiceFailureKind.LowConfidence, c.Failure!.Kind);
    }

    [Fact]
    public async Task UnknownFramework_IsRefusedHonestly_NoSilentSubstitution()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vaani-w2fw-{Guid.NewGuid():N}");
        try
        {
            var r = await Engine(null).ScaffoldFrameworkProjectAsync(dir, "cobol", "X", explicitUserApproved: true);
            Assert.False(r.Succeeded);
            Assert.Empty(r.VerifiedFiles);
            var r2 = await Engine(null).ScaffoldFrameworkProjectAsync(dir, "nextjs", "X", "no-such-preset", explicitUserApproved: true);
            Assert.False(r2.Succeeded);
        }
        finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
    }
}
