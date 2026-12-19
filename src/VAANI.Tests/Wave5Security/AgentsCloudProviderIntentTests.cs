using VAANI.Agents.Routing;
using Xunit;

namespace VAANI.Tests.Wave5Security;

/// <summary>SEC-08: cloud-provider intent comes from a validated model packet; the rules fallback never picks a provider.</summary>
public sealed class AgentsCloudProviderIntentTests
{
    private static CloudProviderIntentModel Scripted(string? provider, double conf, string? reason = "r") =>
        (_, _) => Task.FromResult<CloudProviderPacket?>(new CloudProviderPacket(provider, conf, reason));

    [Theory]
    [InlineData("openai", CloudProviderChoice.OpenAi, "openai")]
    [InlineData("anthropic", CloudProviderChoice.Anthropic, "claude")]
    [InlineData("gemini", CloudProviderChoice.Gemini, "gemini")]
    [InlineData("local", CloudProviderChoice.Local, "")]
    [InlineData("none", CloudProviderChoice.None, null)]
    [InlineData("OpenAI", CloudProviderChoice.OpenAi, "openai")]
    public async Task EveryEnumValue_IsAccepted_FromTheModel(string wire, CloudProviderChoice expected, string? connectorId)
    {
        var r = await new CloudProviderIntentResolver(Scripted(wire, 0.9)).ResolveAsync("anything");
        Assert.Equal("model", r.By);
        Assert.Equal(expected, r.Provider);
        Assert.Equal(connectorId, r.ConnectorProviderId);
        Assert.Null(r.Failure);
    }

    [Theory]
    [InlineData("openrouter")]
    [InlineData("gpt-5")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("openai; drop table")]
    public async Task UnknownEnum_BecomesNone_WithTypedFailure(string? wire)
    {
        var r = await new CloudProviderIntentResolver(Scripted(wire, 0.99)).ResolveAsync("use gpt");
        Assert.Equal(CloudProviderChoice.None, r.Provider);
        Assert.Equal(CloudProviderFailureKind.Invalid, r.Failure!.Kind);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.59)]
    [InlineData(double.NaN)]
    [InlineData(-1)]
    [InlineData(1.5)]
    public async Task LowOrInvalidConfidence_BecomesNone(double conf)
    {
        var r = await new CloudProviderIntentResolver(Scripted("openai", conf)).ResolveAsync("use gpt");
        Assert.Equal(CloudProviderChoice.None, r.Provider);
        Assert.NotNull(r.Failure);
    }

    [Fact]
    public async Task ModelReturnsNull_IsNone_Unavailable()
    {
        var r = await new CloudProviderIntentResolver((_, _) => Task.FromResult<CloudProviderPacket?>(null)).ResolveAsync("x");
        Assert.Equal(CloudProviderChoice.None, r.Provider);
        Assert.Equal(CloudProviderFailureKind.Unavailable, r.Failure!.Kind);
    }

    [Fact]
    public async Task DelegateThrows_FallsBackToRules_AndRulesPickNothing()
    {
        var r = await new CloudProviderIntentResolver((_, _) => throw new InvalidOperationException("model down")).ResolveAsync("use gpt for coding");
        Assert.Equal("rules", r.By);
        Assert.Equal(CloudProviderChoice.None, r.Provider);
        Assert.Null(r.ConnectorProviderId);
    }

    [Fact]
    public async Task NoModel_IsRulesFallback_None()
    {
        var r = await new CloudProviderIntentResolver(null).ResolveAsync("switch to gemini now");
        Assert.Equal("rules", r.By);
        Assert.Equal(CloudProviderChoice.None, r.Provider);
    }

    [Fact]
    public async Task Cancellation_IsNotSwallowed()
    {
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var resolver = new CloudProviderIntentResolver((_, ct) => { ct.ThrowIfCancellationRequested(); return Task.FromResult<CloudProviderPacket?>(null); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => resolver.ResolveAsync("x", cts.Token));
    }

    [Theory]
    // English: question / reported speech
    [InlineData("did he use gpt?")]
    [InlineData("he said use gpt for this")]
    [InlineData("should we use claude or gemini?")]
    [InlineData("I never use openai")]
    [InlineData("use gpt")]
    [InlineData("switch to gemini now")]
    // Hindi (Devanagari)
    [InlineData("क्या उसने जीपीटी इस्तेमाल किया?")]
    [InlineData("उसने कहा जेमिनी इस्तेमाल करो")]
    [InlineData("क्लॉड का उपयोग करो")]
    // Hinglish
    [InlineData("kya usne gpt use kiya?")]
    [InlineData("usne kaha gemini use karo")]
    [InlineData("claude pe switch kar do")]
    public async Task RulesFallback_NeverPicksAProvider_FromAnySentence(string sentence)
    {
        foreach (var resolver in new[]
        {
            new CloudProviderIntentResolver(null),
            new CloudProviderIntentResolver((_, _) => throw new TimeoutException())
        })
        {
            var r = await resolver.ResolveAsync(sentence);
            Assert.Equal("rules", r.By);
            Assert.Equal(CloudProviderChoice.None, r.Provider);
            Assert.Null(r.ConnectorProviderId);
        }
    }

    [Fact]
    public async Task Prompt_GoesToTheModel_AndCarriesTheUserText_NotARuleDecision()
    {
        string? seen = null;
        var r = await new CloudProviderIntentResolver((t, _) => { seen = t; return Task.FromResult<CloudProviderPacket?>(new CloudProviderPacket("none", 0.9, null)); })
            .ResolveAsync("kya usne gpt use kiya?");
        Assert.Equal("kya usne gpt use kiya?", seen);
        Assert.Equal(CloudProviderChoice.None, r.Provider);
    }

    [Fact]
    public void KeywordDetector_NoLongerExistsOnTheConnector()
    {
        var m = typeof(VAANI.Connectors.CloudApiProviderManager).GetMethod("DetectRequestedCloudProvider");
        Assert.Null(m);
    }
}
