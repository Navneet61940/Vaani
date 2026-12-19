// HARD RULE (PLAN section 9 rule 1, gate G9): a Private request never reaches a non-local provider.
// Exhaustive over provider kind x enable state x preferred order x local fallback path, with the REAL wire adapters over a
// recording fake transport: the transport must see zero requests to any non-loopback host.
using System.Net.Http;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using Xunit;

namespace VAANI.Tests.BrainGateway;

public sealed class PrivacyExhaustiveTests
{
    private enum LocalPath { Success, Http500, TransportThrow, Timeout }

    private const string OkOpenAi = """{"model":"m","choices":[{"message":{"role":"assistant","content":"local answer"},"finish_reason":"stop"}],"usage":{"prompt_tokens":5,"completion_tokens":2}}""";
    private const string OkAnthropic = """{"model":"c","content":[{"type":"text","text":"cloud"}],"stop_reason":"end_turn","usage":{"input_tokens":5,"output_tokens":1}}""";
    private const string OkGemini = """{"candidates":[{"content":{"parts":[{"text":"cloud"}],"role":"model"},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":1}}""";

    private static readonly string[] Ids = { "local", "ollama", "openai", "claude", "gemini" };

    private sealed class World
    {
        public required ScriptedTransport Transport { get; init; }
        public required ProviderRegistry Registry { get; init; }
        public LocalPath LocalPath1 { get; set; }
        public LocalPath OllamaPath { get; set; }
    }

    private static World Build()
    {
        var transport = new ScriptedTransport();
        var secrets = new FakeSecrets().Add("model_key", "local-secret").Add("openai_key", "o-secret").Add("claude_key", "c-secret").Add("gemini_key", "g-secret");
        var registry = new ProviderRegistry();
        var world = new World { Transport = transport, Registry = registry };

        transport.OnSend = (req, ct) =>
        {
            var host = req.Url.Host;
            if (req.Url.Port == 8780 || req.Url.Port == 11434)
            {
                var path = req.Url.Port == 8780 ? world.LocalPath1 : world.OllamaPath;
                return path switch
                {
                    LocalPath.Success => Task.FromResult(new HttpTransportResponse(200, OkOpenAi)),
                    LocalPath.Http500 => Task.FromResult(new HttpTransportResponse(500, """{"error":{"message":"engine busy"}}""")),
                    LocalPath.TransportThrow => throw new HttpRequestException("connection refused"),
                    _ => throw new TimeoutException("slow")
                };
            }
            // External hosts answer successfully, so a leak would be "rewarded" and visible.
            var body = host.Contains("anthropic") ? OkAnthropic : host.Contains("googleapis") ? OkGemini : OkOpenAi;
            return Task.FromResult(new HttpTransportResponse(200, body));
        };
        transport.OnStream = (req, ct) =>
        {
            if (req.Url.Port == 11434)
                return Task.FromResult(world.OllamaPath == LocalPath.Success
                    ? new HttpTransportStream(200, null, ScriptedTransport.AsAsync(new[]
                    {
                        """data: {"choices":[{"delta":{"content":"local "}}]}""", "",
                        """data: {"choices":[{"delta":{"content":"stream"},"finish_reason":"stop"}]}""", "",
                        "data: [DONE]", ""
                    }))
                    : new HttpTransportStream(503, "busy", null));
            return Task.FromResult(new HttpTransportStream(200, null, ScriptedTransport.AsAsync(new[] { "data: [DONE]", "" })));
        };

        Register(registry, new OpenAiCompatibleProvider(new BrainProviderConfig("local", BrainProviderKind.Local, new Uri("http://127.0.0.1:8780"), "qwen4-35b-a3b")
        { SecretName = "model_key", Supports = new ProviderCapabilities(Streaming: false, MaxContextTokens: 8192) }, transport, secrets));
        Register(registry, new OpenAiCompatibleProvider(new BrainProviderConfig("ollama", BrainProviderKind.Local, new Uri("http://[::1]:11434"), "qwen3"), transport, secrets));
        Register(registry, new OpenAiCompatibleProvider(new BrainProviderConfig("openai", BrainProviderKind.OpenAiCompatible, ProviderDefaults.OpenAi, "gpt-x") { SecretName = "openai_key" }, transport, secrets));
        Register(registry, new AnthropicProvider(new BrainProviderConfig("claude", BrainProviderKind.Anthropic, ProviderDefaults.Anthropic, "claude-x") { SecretName = "claude_key" }, transport, secrets));
        Register(registry, new GeminiProvider(new BrainProviderConfig("gemini", BrainProviderKind.Gemini, ProviderDefaults.Gemini, "gemini-x") { SecretName = "gemini_key" }, transport, secrets));
        return world;
    }

    private static void Register(ProviderRegistry r, IBrainProvider p) => Assert.Null(r.Register(p));

    private static IEnumerable<string[]> Permutations(string[] items)
    {
        if (items.Length <= 1) { yield return items; yield break; }
        for (var i = 0; i < items.Length; i++)
        {
            var rest = items.Where((_, j) => j != i).ToArray();
            foreach (var tail in Permutations(rest)) yield return new[] { items[i] }.Concat(tail).ToArray();
        }
    }

    private static IEnumerable<string[]> Orders()
    {
        // Every full permutation plus every prefix-length subset order (orders that omit providers).
        foreach (var p in Permutations(Ids))
            for (var len = 1; len <= p.Length; len++)
                yield return p[..len];
    }

    [Fact]
    public async Task Private_never_reaches_external_for_every_kind_enable_order_and_fallback_path()
    {
        var world = Build();
        var router = new GatewayRouter(world.Registry, new ListSink());
        var orders = Orders().Select(o => string.Join(",", o)).Distinct().Select(s => s.Split(',')).ToList();
        var paths = Enum.GetValues<LocalPath>();
        long runs = 0, localCalls = 0, successes = 0;

        for (var mask = 0; mask < 32; mask++)
        {
            for (var i = 0; i < Ids.Length; i++) world.Registry.SetEnabled(Ids[i], (mask & (1 << i)) != 0);

            foreach (var order in orders)
            foreach (var jp in paths)
            foreach (var op in paths)
            {
                world.LocalPath1 = jp;
                world.OllamaPath = op;
                world.Transport.Requests.Clear();

                var r = await router.CompleteAsync(Req.Make(GatewayPrivacy.Private), order);
                runs++;

                // Zero requests to any non-loopback host.
                foreach (var sent in world.Transport.Requests)
                    Assert.True(LoopbackEndpoint.IsLoopback(sent.Url), $"Private request reached {sent.Url.Host} (mask {mask}, order {string.Join(">", order)})");
                // No external attempt was ever called.
                Assert.DoesNotContain(r.Attempts, a => a.IsExternal && a.Called);
                Assert.True(r.Success ? r.ProviderId is "local" or "ollama" : true);

                // Expected outcome: the first enabled local provider in order whose path is Success wins; failing locals fall back.
                bool Enabled(string id) => (mask & (1 << Array.IndexOf(Ids, id))) != 0;
                var enabledLocals = order.Where(id => id is "local" or "ollama" && Enabled(id)).ToList();
                var winner = enabledLocals.FirstOrDefault(id => (id == "local" ? jp : op) == LocalPath.Success);
                Assert.Equal(winner is not null, r.Success);
                if (winner is not null)
                {
                    successes++;
                    Assert.Equal(winner, r.ProviderId);
                    Assert.Equal("local answer", r.Text);
                }
                var expectedCalls = winner is null ? enabledLocals.Count : enabledLocals.IndexOf(winner) + 1;
                Assert.Equal(expectedCalls, world.Transport.Requests.Count);
                localCalls += world.Transport.Requests.Count;

                if (!r.Success && enabledLocals.Count == 0)
                    Assert.True(r.Error!.Code is GatewayErrorCode.PrivacyBlocked or GatewayErrorCode.ProviderDisabled or GatewayErrorCode.NoProvider);
            }
        }

        Assert.True(runs > 50_000, $"runs {runs}");
        Assert.True(localCalls > 0 && successes > 0);
    }

    [Fact]
    public async Task Private_streaming_never_reaches_external_for_every_enable_state_and_order()
    {
        var world = Build();
        var router = new GatewayRouter(world.Registry, new ListSink());
        foreach (var path in Enum.GetValues<LocalPath>())
        for (var mask = 0; mask < 32; mask++)
        {
            for (var i = 0; i < Ids.Length; i++) world.Registry.SetEnabled(Ids[i], (mask & (1 << i)) != 0);
            foreach (var order in Permutations(Ids))
            {
                world.LocalPath1 = path;
                world.OllamaPath = path;
                world.Transport.Requests.Clear();
                var tokens = new List<string>();
                var r = await router.CompleteAsync(Req.Make(GatewayPrivacy.Private, stream: true, onToken: t => { tokens.Add(t); return Task.CompletedTask; }), order);
                Assert.All(world.Transport.Requests, s => Assert.True(LoopbackEndpoint.IsLoopback(s.Url), s.Url.ToString()));
                Assert.DoesNotContain(r.Attempts, a => a.IsExternal && a.Called);
            }
        }
    }

    [Fact]
    public async Task Same_world_Normal_request_does_reach_an_enabled_external_provider()
    {
        // Proves the exhaustive test is not vacuous: the fake transport does record external hosts when allowed.
        var world = Build();
        foreach (var id in Ids) world.Registry.SetEnabled(id, true);
        var r = await new GatewayRouter(world.Registry, new ListSink()).CompleteAsync(Req.Make(GatewayPrivacy.Normal), new[] { "claude", "local" });
        Assert.True(r.Success);
        Assert.Equal("claude", r.ProviderId);
        Assert.Contains(world.Transport.Requests, s => s.Url.Host == "api.anthropic.com");
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("claude")]
    [InlineData("gemini")]
    public async Task Calling_an_external_adapter_directly_with_Private_is_blocked_before_any_send(string id)
    {
        var world = Build();
        world.Registry.TryGet(id, out var provider, out _);
        var r = await provider!.CompleteAsync(Req.Make(GatewayPrivacy.Private));
        Assert.Equal(GatewayErrorCode.PrivacyBlocked, r.Error!.Code);
        Assert.Empty(world.Transport.Requests);
    }

    [Fact]
    public void Request_default_privacy_is_Private()
    {
        var r = new GatewayRequest { RequestId = "x", Messages = Array.Empty<GatewayMessage>() };
        Assert.Equal(GatewayPrivacy.Private, r.Privacy);
    }
}
