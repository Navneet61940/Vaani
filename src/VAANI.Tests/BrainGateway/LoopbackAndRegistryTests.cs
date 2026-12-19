// Loopback-only rule for local providers + registry default-off switches (PLAN section 9 rule 1).
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using Xunit;

namespace VAANI.Tests.BrainGateway;

public sealed class LoopbackEndpointTests
{
    [Theory]
    [InlineData("http://127.0.0.1:8780")]
    [InlineData("http://127.0.0.1:8780/v1")]
    [InlineData("http://localhost:11434")]
    [InlineData("http://LOCALHOST:1234")]
    [InlineData("https://127.0.0.5:8443")]
    [InlineData("http://[::1]:8080")]
    [InlineData("http://[::ffff:127.0.0.1]:8080")]
    public void Accepts_real_loopback(string url) => Assert.True(LoopbackEndpoint.IsLoopback(url), url);

    [Theory]
    [InlineData("http://localhost.evil.com:8780")]
    [InlineData("http://127.0.0.1.nip.io:8780")]
    [InlineData("http://127.0.0.1@evil.com")]
    [InlineData("http://localhost:8780@evil.com")]
    [InlineData("http://user:pass@127.0.0.1:8780")]
    [InlineData("http://evil.com#@127.0.0.1")]
    [InlineData("http://evil.com/?h=127.0.0.1")]
    [InlineData("http://evil.com/127.0.0.1")]
    [InlineData("http://localhost.:8780")]
    [InlineData("http://local-host:8780")]
    [InlineData("http://mylocalhost:8780")]
    [InlineData("http://10.0.0.5:8780")]
    [InlineData("http://192.168.1.10:11434")]
    [InlineData("http://169.254.1.1")]
    [InlineData("http://0.0.0.0:8780")]
    [InlineData("http://[::]:8780")]
    [InlineData("http://[::2]:8780")]
    [InlineData("http://[::ffff:10.0.0.1]:8080")]
    [InlineData("ftp://127.0.0.1/")]
    [InlineData("file:///C:/models/x")]
    [InlineData("127.0.0.1:8780")]
    [InlineData("")]
    public void Rejects_lookalikes_and_non_loopback(string url) => Assert.False(LoopbackEndpoint.IsLoopback(url), url);
}

public sealed class ProviderRegistryTests
{
    [Fact]
    public void External_providers_default_off_local_on()
    {
        var reg = new ProviderRegistry();
        Assert.Null(reg.Register(new FakeProvider("local", BrainProviderKind.Local, "http://127.0.0.1:8780")));
        Assert.Null(reg.Register(new FakeProvider("openai", BrainProviderKind.OpenAiCompatible, "https://api.openai.com")));
        Assert.Null(reg.Register(new FakeProvider("claude", BrainProviderKind.Anthropic, "https://api.anthropic.com")));
        Assert.Null(reg.Register(new FakeProvider("gemini", BrainProviderKind.Gemini, "https://generativelanguage.googleapis.com/v1beta")));

        Assert.True(reg.IsEnabled("local"));
        Assert.False(reg.IsEnabled("openai"));
        Assert.False(reg.IsEnabled("claude"));
        Assert.False(reg.IsEnabled("gemini"));

        Assert.Null(reg.SetEnabled("claude", true));
        Assert.True(reg.IsEnabled("claude"));
        Assert.Null(reg.SetEnabled("local", false));
        Assert.False(reg.IsEnabled("local"));
        Assert.Equal(GatewayErrorCode.NoProvider, reg.SetEnabled("nope", true)!.Code);
        Assert.Equal(new[] { "local", "openai", "claude", "gemini" }, reg.List().Select(s => s.Id));
    }

    [Fact]
    public void A_key_alone_never_enables_an_external_provider()
    {
        var reg = new ProviderRegistry();
        var secrets = new FakeSecrets().Add("openai_key", "abc");
        var p = BrainProviderFactory.Create(new BrainProviderConfig("openai", BrainProviderKind.OpenAiCompatible, ProviderDefaults.OpenAi, "gpt-x") { SecretName = "openai_key" },
            new ScriptedTransport(), secrets);
        Assert.Null(reg.Register(p));
        Assert.False(reg.IsEnabled("openai"));
    }

    [Theory]
    [InlineData("http://localhost.evil.com:8780")]
    [InlineData("http://127.0.0.1.nip.io:8780")]
    [InlineData("http://127.0.0.1@evil.com")]
    [InlineData("http://10.0.0.5:11434")]
    [InlineData("https://api.openai.com")]
    public void Local_provider_off_loopback_is_refused_NotLoopback(string url)
    {
        var reg = new ProviderRegistry();
        var err = reg.Register(new FakeProvider("ollama", BrainProviderKind.Local, url));
        Assert.NotNull(err);
        Assert.Equal(GatewayErrorCode.NotLoopback, err!.Code);
        Assert.False(reg.IsRegistered("ollama"));
    }

    [Fact]
    public void Local_http_adapter_with_lookalike_url_returns_NotLoopback_and_sends_nothing()
    {
        var transport = new ScriptedTransport();
        var p = new OpenAiCompatibleProvider(new BrainProviderConfig("ollama", BrainProviderKind.Local, new Uri("http://localhost.evil.com:11434"), "qwen"), transport);
        var r = p.CompleteAsync(Req.Make(GatewayPrivacy.Private)).GetAwaiter().GetResult();
        Assert.False(r.Success);
        Assert.Equal(GatewayErrorCode.NotLoopback, r.Error!.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public void Duplicate_id_throws()
    {
        var reg = new ProviderRegistry();
        reg.Register(new FakeProvider("local", BrainProviderKind.Local));
        Assert.Throws<InvalidOperationException>(() => reg.Register(new FakeProvider("LOCAL", BrainProviderKind.Local)));
    }

    [Fact]
    public void External_config_without_secret_name_is_rejected_at_construction()
    {
        Assert.Throws<ArgumentException>(() => new AnthropicProvider(
            new BrainProviderConfig("claude", BrainProviderKind.Anthropic, ProviderDefaults.Anthropic, "claude-x"), new ScriptedTransport()));
        Assert.Throws<ArgumentException>(() => new GeminiProvider(
            new BrainProviderConfig("gemini", BrainProviderKind.Gemini, new Uri("https://generativelanguage.googleapis.com/v1beta?key=abc"), "g") { SecretName = "k" },
            new ScriptedTransport()));
    }
}
