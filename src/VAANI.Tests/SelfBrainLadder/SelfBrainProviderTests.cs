// The self brain as a gateway provider (fake endpoint + fake llama-server stream): the request carries what the SB bench measured (thinking off,
// prompt cache, grammar via json_schema), the answer is assembled from the stream, every failure is a typed GatewayError, the router treats it
// as a LOCAL loopback provider (Private work allowed), and the log line has timings only - never the prompt or the answer.
using System.Text.Json.Nodes;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using VAANI.Brain.SelfBrain;
using VAANI.Tests.Diagnostics;
using Xunit;

namespace VAANI.Tests.SelfBrainLadder;

public class SelfBrainProviderTests
{
    private static GatewayRequest Req(string? schema = "{\"type\":\"object\"}", string system = "SYS", string user = "mera secret sentence") => new()
    {
        RequestId = "r1", System = system, Messages = new[] { new GatewayMessage(GatewayRole.User, user) }, MaxTokens = 220, Temperature = 0,
        Privacy = GatewayPrivacy.Private, JsonSchema = schema,
    };

    [Fact]
    public void The_body_turns_thinking_off_uses_the_prompt_cache_and_streams()
    {
        var b = JsonNode.Parse(SelfBrainProvider.BuildBody(Req()))!;
        Assert.False((bool)b["chat_template_kwargs"]!["enable_thinking"]!);
        Assert.True((bool)b["cache_prompt"]!);
        Assert.True((bool)b["stream"]!);
        Assert.Equal(220, (int)b["max_tokens"]!);
        Assert.Equal(0.0, (double)b["temperature"]!);
        Assert.Equal("system", (string)b["messages"]![0]!["role"]!);
        Assert.Equal("user", (string)b["messages"]![1]!["role"]!);
    }

    [Fact]
    public void A_schema_becomes_grammar_constrained_json_and_no_schema_means_free_text()
    {
        var withSchema = JsonNode.Parse(SelfBrainProvider.BuildBody(Req(SelfBrainPrompt.Schema)))!;
        Assert.Equal("json_schema", (string)withSchema["response_format"]!["type"]!);
        Assert.Equal("object", (string)withSchema["response_format"]!["json_schema"]!["schema"]!["type"]!);
        var plain = JsonNode.Parse(SelfBrainProvider.BuildBody(Req(null)))!;
        Assert.Null(plain["response_format"]);
        var broken = JsonNode.Parse(SelfBrainProvider.BuildBody(Req("{not json")))!;
        Assert.Null(broken["response_format"]);
    }

    [Fact]
    public async Task The_answer_is_read_from_the_stream_and_posted_to_the_loopback_server()
    {
        var t = new SseTransport { Answer = _ => "{\"kind\":\"reply\"}" };
        var p = new SelfBrainProvider(new FakeEndpoint { Port = 50111 }, t);
        var r = await p.CompleteAsync(Req());
        Assert.True(r.Success, r.Error?.Message);
        Assert.Equal("{\"kind\":\"reply\"}", r.Text);
        Assert.Equal("stop", r.FinishReason);
        Assert.Equal(812, r.TokensIn);
        Assert.Equal(41, r.TokensOut);
        Assert.Equal(SelfBrainNames.ModelLabel, r.Model);
        var sent = Assert.Single(t.Requests);
        Assert.Equal(new Uri("http://127.0.0.1:50111/v1/chat/completions"), sent.Url);
        Assert.True(sent.Url.IsLoopback);
        Assert.Empty(sent.SecretHeaders);
    }

    [Theory]
    [InlineData(SelfBrainFaultKind.FilesMissing)]
    [InlineData(SelfBrainFaultKind.NotEnoughMemory)]
    [InlineData(SelfBrainFaultKind.Crashed)]
    [InlineData(SelfBrainFaultKind.BackingOff)]
    public async Task A_server_that_cannot_run_is_a_typed_transport_error_never_an_exception(SelfBrainFaultKind kind)
    {
        var t = new SseTransport();
        var p = new SelfBrainProvider(new FakeEndpoint { Fault = new(kind, "reason " + kind) }, t);
        var r = await p.CompleteAsync(Req());
        Assert.False(r.Success);
        Assert.Equal(GatewayErrorCode.Transport, r.Error!.Code);
        Assert.Contains(kind.ToString(), r.Error.Message);
        Assert.Empty(t.Requests);
    }

    [Fact]
    public async Task Http_error_stream_error_transport_and_timeout_are_typed()
    {
        var ep = new FakeEndpoint();
        Assert.Equal(GatewayErrorCode.Http, (await new SelfBrainProvider(ep, new SseTransport { Status = 503 }).CompleteAsync(Req())).Error!.Code);
        Assert.Equal(GatewayErrorCode.BadResponse, (await new SelfBrainProvider(ep, new SseTransport { ErrorChunk = true }).CompleteAsync(Req())).Error!.Code);
        Assert.Equal(GatewayErrorCode.Transport, (await new SelfBrainProvider(ep, new SseTransport { Throw = new HttpRequestException("refused") }).CompleteAsync(Req())).Error!.Code);
        Assert.Equal(GatewayErrorCode.Timeout, (await new SelfBrainProvider(ep, new SseTransport { Throw = new TaskCanceledException("slow") }).CompleteAsync(Req())).Error!.Code);
        using var cts = new CancellationTokenSource(); cts.Cancel();
        Assert.Equal(GatewayErrorCode.Cancelled, (await new SelfBrainProvider(ep, new SseTransport { Throw = new OperationCanceledException(cts.Token) }).CompleteAsync(Req(), cts.Token)).Error!.Code);
    }

    [Fact]
    public async Task The_router_treats_it_as_a_local_loopback_provider_so_private_work_may_use_it()
    {
        var reg = new ProviderRegistry();
        Assert.Null(reg.Register(new SelfBrainProvider(new FakeEndpoint(), new SseTransport())));
        var attempts = new List<GatewayAttempt>();
        var router = new GatewayRouter(reg, new ListSink(attempts));
        var r = await router.CompleteAsync(Req(), new[] { SelfBrainNames.ProviderId });
        Assert.True(r.Success);
        var a = Assert.Single(attempts);
        Assert.True(a.Called);
        Assert.False(a.IsExternal);
        Assert.Equal(BrainProviderKind.Local, a.Kind);
    }

    [Fact]
    public async Task The_call_log_has_timings_only_never_the_prompt_or_the_answer()
    {
        var log = new RecordingLog();
        using (VAANI.Diagnostics.VaaniLog.Capture(log))
        {
            var t = new SseTransport { Answer = _ => "{\"reply\":\"mera bank password hai 1234\"}" };
            await new SelfBrainProvider(new FakeEndpoint(), t).CompleteAsync(Req(user: "mera bank password 1234 hai"));
        }
        var line = Assert.Single(log.Named("selfbrain.call"));
        var json = line.Fields!.ToJsonString();
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1234", json);
        Assert.NotNull(line.Fields!["first_token_ms"]);
        Assert.NotNull(line.Fields!["total_ms"]);
        Assert.Equal(790, (int)line.Fields!["cache_n"]!);
    }

    private sealed class ListSink(List<GatewayAttempt> list) : IGatewayAttemptSink
    {
        public void Record(GatewayAttempt attempt) { lock (list) list.Add(attempt); }
    }
}
