// Sentinel-key leak tests (PLAN section 9 rule 2): the key must never appear in a log line, GatewayError, response,
// attempt, ledger entry, transport request ToString, SecretValue ToString / JSON - on every error path of every wire.
using System.Net.Http;
using System.Text.Json;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using Xunit;

namespace VAANI.Tests.BrainGateway;

public sealed class SecretLeakTests
{
    private const string Sentinel = "sk-SENTINEL-9f8e7d6c5b4a3210-LEAKCHECK";
    private const string SentinelCore = "9f8e7d6c5b4a3210";

    public static IEnumerable<object[]> Kinds() => new[]
    {
        new object[] { "local" }, new object[] { "openai" }, new object[] { "claude" }, new object[] { "gemini" }
    };

    private static HttpBrainProvider Make(string id, ScriptedTransport t, TimeSpan? timeout = null)
    {
        var secrets = new FakeSecrets().Add(id + "_key", Sentinel);
        var cfg = id switch
        {
            "local" => new BrainProviderConfig(id, BrainProviderKind.Local, new Uri("http://127.0.0.1:8780"), "qwen4-35b-a3b"),
            "openai" => new BrainProviderConfig(id, BrainProviderKind.OpenAiCompatible, ProviderDefaults.OpenAi, "gpt-x"),
            "claude" => new BrainProviderConfig(id, BrainProviderKind.Anthropic, ProviderDefaults.Anthropic, "claude-x"),
            _ => new BrainProviderConfig(id, BrainProviderKind.Gemini, ProviderDefaults.Gemini, "gemini-x")
        };
        cfg = cfg with { SecretName = id + "_key", Timeout = timeout ?? TimeSpan.FromSeconds(30) };
        return BrainProviderFactory.Create(cfg, t, secrets);
    }

    private static IEnumerable<(string name, ScriptedTransport transport, bool stream)> ErrorPaths()
    {
        yield return ("401 json echo", ScriptedTransport.Respond(401, $$$"""{"error":{"message":"Incorrect API key provided: {{{Sentinel}}}","type":"invalid_request_error"}}"""), false);
        yield return ("401 raw echo at truncation edge", ScriptedTransport.Respond(401, new string('x', 290) + Sentinel + " tail"), false);
        yield return ("403 raw url-encoded echo", ScriptedTransport.Respond(403, "denied for " + Uri.EscapeDataString(Sentinel + "+/=")), false);
        yield return ("200 error object echo", ScriptedTransport.Respond(200, $$$"""{"error":{"message":"bad key {{{Sentinel}}}"}}"""), false);
        yield return ("transport ex with key in URL", new ScriptedTransport
        {
            OnSend = (_, _) => throw new HttpRequestException($"Connection failed: https://generativelanguage.googleapis.com/v1beta/models/x:generateContent?key={Sentinel}&alt=json")
        }, false);
        yield return ("transport ex with bearer + raw key", new ScriptedTransport
        {
            OnSend = (_, _) => throw new HttpRequestException($"proxy rejected header Authorization: Bearer {Sentinel}; x-api-key={Sentinel}")
        }, false);
        yield return ("transport ex inner", new ScriptedTransport
        {
            OnSend = (_, _) => throw new InvalidOperationException("outer", new Exception(Sentinel))
        }, false);
        yield return ("stream 401 echo", new ScriptedTransport
        {
            OnStream = (_, _) => Task.FromResult(new HttpTransportStream(401, $$$"""{"error":{"message":"key {{{Sentinel}}} invalid"}}""", null))
        }, true);
        yield return ("stream error event echo", ScriptedTransport.StreamLines(
            "event: error", $$$"""data: {"type":"error","error":{"type":"authentication_error","message":"key {{{Sentinel}}} revoked"}}""", ""), true);
        yield return ("stream open throws", new ScriptedTransport
        {
            OnStream = (_, _) => throw new HttpRequestException($"reset while sending ?key={Sentinel}")
        }, true);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Sentinel_key_never_leaks_on_any_error_path(string id)
    {
        foreach (var (name, transport, stream) in ErrorPaths())
        {
            var provider = Make(id, transport);
            var reg = new ProviderRegistry();
            Assert.Null(reg.Register(provider));
            reg.SetEnabled(id, true);
            var sink = new ListSink();
            var logger = new CapturingLogger();
            var ledger = new CostLedger(new Dictionary<string, ProviderPrice> { [id] = new(1m, 1m) }, 100m);
            var router = new GatewayRouter(reg, new FanOutSink(sink, new LoggerAttemptSink(logger)), ledger);

            var r = await router.CompleteAsync(Req.Make(GatewayPrivacy.Normal, stream, stream ? _ => Task.CompletedTask : null), new[] { id });

            Assert.False(r.Success);
            Assert.NotNull(r.Error);
            var texts = Collect(r, sink, logger, ledger, transport);
            foreach (var t in texts)
            {
                Assert.DoesNotContain(Sentinel, t);
                Assert.DoesNotContain(SentinelCore, t);
            }
            Assert.True(texts.Count > 3, name);
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Sentinel_never_leaks_on_success_or_timeout_and_key_travels_only_in_a_secret_header(string id)
    {
        var okBody = id switch
        {
            "claude" => """{"content":[{"type":"text","text":"hi"}],"usage":{"input_tokens":3,"output_tokens":1}}""",
            "gemini" => """{"candidates":[{"content":{"parts":[{"text":"hi"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":3,"candidatesTokenCount":1}}""",
            _ => """{"choices":[{"message":{"content":"hi"},"finish_reason":"stop"}],"usage":{"prompt_tokens":3,"completion_tokens":1}}"""
        };
        var transport = ScriptedTransport.Respond(200, okBody);
        var provider = Make(id, transport);
        var reg = new ProviderRegistry();
        reg.Register(provider);
        reg.SetEnabled(id, true);
        var sink = new ListSink();
        var logger = new CapturingLogger();
        var ledger = new CostLedger(new Dictionary<string, ProviderPrice> { [id] = new(1m, 1m) }, 100m);
        var r = await new GatewayRouter(reg, new FanOutSink(sink, new LoggerAttemptSink(logger)), ledger).CompleteAsync(Req.Make(GatewayPrivacy.Normal), new[] { id });

        Assert.True(r.Success, r.Error?.Message);
        var sent = Assert.Single(transport.Requests);
        Assert.DoesNotContain(Sentinel, sent.Url.ToString());
        Assert.DoesNotContain(Sentinel, sent.JsonBody);
        Assert.DoesNotContain(sent.Headers, h => h.Value.Contains(Sentinel));
        var secretHeader = Assert.Single(sent.SecretHeaders);
        Assert.True(secretHeader.Value.Matches(Sentinel));
        var expectedHeader = id switch { "claude" => "x-api-key", "gemini" => "x-goog-api-key", _ => "Authorization" };
        Assert.Equal(expectedHeader, secretHeader.Name);
        foreach (var t in Collect(r, sink, logger, ledger, transport)) Assert.DoesNotContain(Sentinel, t);

        // Timeout path.
        var slow = new ScriptedTransport { OnSend = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); } };
        var tp = Make(id, slow, TimeSpan.FromMilliseconds(50));
        var tr = await tp.CompleteAsync(Req.Make(GatewayPrivacy.Normal));
        Assert.Equal(GatewayErrorCode.Timeout, tr.Error!.Code);
        Assert.DoesNotContain(Sentinel, tr.Error.ToString());
    }

    [Fact]
    public void SecretValue_never_prints_or_serialises_its_value()
    {
        var s = new SecretValue(Sentinel);
        Assert.Equal("***", s.ToString());
        Assert.Equal("***", $"{s}");
        Assert.DoesNotContain(Sentinel, JsonSerializer.Serialize(s));
        Assert.DoesNotContain(Sentinel, new SecretHeader("x-api-key", s).ToString());
        var req = new HttpTransportRequest(HttpMethod.Post, new Uri("https://api.anthropic.com/v1/messages"), "{}")
        {
            SecretHeaders = new[] { new SecretHeader("x-api-key", s) }
        };
        Assert.DoesNotContain(Sentinel, req.ToString());
        Assert.True(s.Matches(Sentinel));
        Assert.False(s.Matches(Sentinel + "x"));
        var attrs = typeof(SecretValue).GetCustomAttributes(typeof(System.Diagnostics.DebuggerDisplayAttribute), false);
        Assert.Equal("***", ((System.Diagnostics.DebuggerDisplayAttribute)attrs.Single()).Value);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Missing_key_is_a_typed_MissingKey_error_and_nothing_is_sent(string id)
    {
        var transport = ScriptedTransport.Respond(200, "{}");
        var cfg = Make(id, transport).Config;
        var provider = BrainProviderFactory.Create(cfg, transport, new FakeSecrets());
        var r = await provider.CompleteAsync(Req.Make(GatewayPrivacy.Normal));
        Assert.Equal(GatewayErrorCode.MissingKey, r.Error!.Code);
        Assert.Empty(transport.Requests);

        var empty = BrainProviderFactory.Create(cfg, transport, new FakeSecrets().Add(id + "_key", "   "));
        Assert.Equal(GatewayErrorCode.MissingKey, (await empty.CompleteAsync(Req.Make(GatewayPrivacy.Normal))).Error!.Code);
        Assert.Empty(transport.Requests);
    }

    private static List<string> Collect(GatewayResponse r, ListSink sink, CapturingLogger logger, CostLedger ledger, ScriptedTransport transport)
    {
        var texts = new List<string> { r.ToString(), r.Error?.ToString() ?? "", r.Error?.Message ?? "", r.Text, JsonSerializer.Serialize(r.Error) };
        texts.AddRange(r.Attempts.Select(a => a.ToString()));
        texts.AddRange(r.Attempts.Select(a => JsonSerializer.Serialize(a)));
        texts.AddRange(sink.Attempts.Select(a => a.ToString()));
        texts.AddRange(logger.Lines);
        texts.AddRange(ledger.Entries().Select(e => e.ToString()));
        texts.AddRange(transport.Requests.Select(q => q.ToString()));
        texts.AddRange(transport.Requests.SelectMany(q => q.SecretHeaders.Select(h => h.ToString())));
        return texts;
    }

    private sealed class FanOutSink : IGatewayAttemptSink
    {
        private readonly IGatewayAttemptSink[] _sinks;
        public FanOutSink(params IGatewayAttemptSink[] sinks) { _sinks = sinks; }
        public void Record(GatewayAttempt attempt) { foreach (var s in _sinks) s.Record(attempt); }
    }
}
