// Request shaping, response parsing and streaming parse of the three wires against canned JSON / canned SSE text.
// Malformed JSON, truncated streams and error bodies must come back as typed BadResponse / Http errors, never thrown.
using System.Text.Json;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using Xunit;

namespace VAANI.Tests.BrainGateway;

public sealed class OpenAiWireTests
{
    private static OpenAiCompatibleProvider Remote(ScriptedTransport t, Action<BrainProviderConfig>? _ = null, string maxField = "max_tokens") =>
        new(new BrainProviderConfig("openai", BrainProviderKind.OpenAiCompatible, ProviderDefaults.OpenAi, "gpt-x") { SecretName = "k", MaxTokensField = maxField },
            t, new FakeSecrets().Add("k", "key-1"));

    private static GatewayRequest Conversation(bool stream = false, Func<string, Task>? onToken = null) => new()
    {
        RequestId = "r1",
        System = "Be brief.",
        Messages = new[]
        {
            new GatewayMessage(GatewayRole.User, "namaste"),
            new GatewayMessage(GatewayRole.Assistant, "Namaste! Kya madad karun?"),
            new GatewayMessage(GatewayRole.User, "ek report ka outline do")
        },
        MaxTokens = 300,
        Temperature = 0.4,
        Privacy = GatewayPrivacy.Normal,
        Stream = stream,
        OnToken = onToken
    };

    [Fact]
    public async Task Shapes_chat_completions_request()
    {
        var t = ScriptedTransport.Respond(200, """{"choices":[{"message":{"content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1}}""");
        await Remote(t).CompleteAsync(Conversation());
        var req = Assert.Single(t.Requests);
        Assert.Equal("https://api.openai.com/v1/chat/completions", req.Url.ToString());
        Assert.Equal(HttpMethod.Post, req.Method);
        using var doc = JsonDocument.Parse(req.JsonBody!);
        var root = doc.RootElement;
        Assert.Equal("gpt-x", root.GetProperty("model").GetString());
        Assert.Equal(300, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.4, root.GetProperty("temperature").GetDouble());
        Assert.False(root.GetProperty("stream").GetBoolean());
        var msgs = root.GetProperty("messages").EnumerateArray().Select(m => (m.GetProperty("role").GetString(), m.GetProperty("content").GetString())).ToArray();
        Assert.Equal(new (string?, string?)[] { ("system", "Be brief."), ("user", "namaste"), ("assistant", "Namaste! Kya madad karun?"), ("user", "ek report ka outline do") }, msgs);
        Assert.Equal("Authorization", req.SecretHeaders.Single().Name);
        Assert.Equal("Bearer", req.SecretHeaders.Single().Scheme);
    }

    [Fact]
    public void Max_tokens_field_and_stream_options_are_configurable()
    {
        var body = OpenAiWire.BuildBody(Conversation(), "o-model", stream: true, maxTokensField: "max_completion_tokens");
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(300, doc.RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.False(doc.RootElement.TryGetProperty("max_tokens", out _));
        Assert.True(doc.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
    }

    [Fact]
    public async Task Parses_text_usage_finish_and_served_model()
    {
        var t = ScriptedTransport.Respond(200, """{"id":"x","model":"gpt-x-2026","choices":[{"index":0,"message":{"role":"assistant","content":"1. Intro\n2. Data"},"finish_reason":"stop"}],"usage":{"prompt_tokens":42,"completion_tokens":7,"total_tokens":49}}""");
        var r = await Remote(t).CompleteAsync(Conversation());
        Assert.True(r.Success);
        Assert.Equal("1. Intro\n2. Data", r.Text);
        Assert.Equal(42, r.TokensIn);
        Assert.Equal(7, r.TokensOut);
        Assert.False(r.UsageEstimated);
        Assert.Equal("stop", r.FinishReason);
        Assert.Equal("gpt-x-2026", r.Model);
    }

    [Fact]
    public async Task Missing_usage_is_estimated_and_flagged()
    {
        var r = await Remote(ScriptedTransport.Respond(200, """{"choices":[{"message":{"content":"hello world"}}]}""")).CompleteAsync(Conversation());
        Assert.True(r.Success);
        Assert.True(r.UsageEstimated);
        Assert.True(r.TokensIn > 0 && r.TokensOut > 0);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":42}}]}")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"trunc")]
    [InlineData("")]
    public async Task Malformed_bodies_are_BadResponse(string body)
    {
        var r = await Remote(ScriptedTransport.Respond(200, body)).CompleteAsync(Conversation());
        Assert.False(r.Success);
        Assert.Equal(GatewayErrorCode.BadResponse, r.Error!.Code);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(302)]
    public async Task Non_2xx_is_typed_Http_with_status_and_provider_message(int status)
    {
        var r = await Remote(ScriptedTransport.Respond(status, """{"error":{"message":"Rate limit reached","type":"requests"}}""")).CompleteAsync(Conversation());
        Assert.Equal(GatewayErrorCode.Http, r.Error!.Code);
        Assert.Equal(status, r.Error.HttpStatus);
        Assert.Contains("Rate limit reached", r.Error.Message);
    }

    [Fact]
    public async Task Streams_deltas_in_order_with_usage_chunk_and_done()
    {
        var t = ScriptedTransport.StreamLines(
            ": keep-alive",
            """data: {"model":"gpt-x","choices":[{"index":0,"delta":{"role":"assistant","content":""}}]}""", "",
            """data: {"choices":[{"index":0,"delta":{"content":"Haan, "}}]}""", "",
            """data: {"choices":[{"index":0,"delta":{"content":"ho gaya."},"finish_reason":"stop"}]}""", "",
            """data: {"choices":[],"usage":{"prompt_tokens":11,"completion_tokens":4}}""", "",
            "data: [DONE]", "");
        var tokens = new List<string>();
        var r = await Remote(t).CompleteAsync(Conversation(stream: true, onToken: s => { tokens.Add(s); return Task.CompletedTask; }));

        Assert.True(r.Success, r.Error?.Message);
        Assert.Equal(new[] { "Haan, ", "ho gaya." }, tokens);
        Assert.Equal("Haan, ho gaya.", r.Text);
        Assert.Equal(11, r.TokensIn);
        Assert.Equal(4, r.TokensOut);
        Assert.Equal("stop", r.FinishReason);
        Assert.True(r.PartialOutputEmitted);
        Assert.Contains(t.Requests.Single().Headers, h => h.Key == "Accept" && h.Value == "text/event-stream");
    }

    [Fact]
    public async Task Truncated_stream_without_done_is_BadResponse_with_partial_text()
    {
        var t = ScriptedTransport.StreamLines("""data: {"choices":[{"delta":{"content":"half "}}]}""", "", """data: {"choices":[{"delta":{"content":"ans""");
        var tokens = new List<string>();
        var r = await Remote(t).CompleteAsync(Conversation(stream: true, onToken: s => { tokens.Add(s); return Task.CompletedTask; }));
        Assert.False(r.Success);
        Assert.Equal(GatewayErrorCode.BadResponse, r.Error!.Code);
        Assert.Equal("half ", r.Text);
        Assert.True(r.PartialOutputEmitted);
    }

    [Fact]
    public async Task Stream_ending_cleanly_but_without_done_is_truncated()
    {
        var t = ScriptedTransport.StreamLines("""data: {"choices":[{"delta":{"content":"x"}}]}""", "");
        var r = await Remote(t).CompleteAsync(Conversation(stream: true, onToken: _ => Task.CompletedTask));
        Assert.Equal(GatewayErrorCode.BadResponse, r.Error!.Code);
        Assert.Contains("truncated", r.Error.Message);
    }

    [Fact]
    public async Task Stream_error_status_is_Http_and_error_chunk_is_BadResponse()
    {
        var t1 = new ScriptedTransport { OnStream = (_, _) => Task.FromResult(new HttpTransportStream(503, """{"error":{"message":"overloaded"}}""", null)) };
        var r1 = await Remote(t1).CompleteAsync(Conversation(stream: true, onToken: _ => Task.CompletedTask));
        Assert.Equal(GatewayErrorCode.Http, r1.Error!.Code);
        Assert.Equal(503, r1.Error.HttpStatus);

        var t2 = ScriptedTransport.StreamLines("""data: {"error":{"message":"server exploded"}}""", "");
        var r2 = await Remote(t2).CompleteAsync(Conversation(stream: true, onToken: _ => Task.CompletedTask));
        Assert.Equal(GatewayErrorCode.BadResponse, r2.Error!.Code);
        Assert.Contains("server exploded", r2.Error.Message);
    }

    [Fact]
    public async Task Failing_token_consumer_stops_the_stream_as_Cancelled()
    {
        var t = ScriptedTransport.StreamLines("""data: {"choices":[{"delta":{"content":"a"}}]}""", "", "data: [DONE]", "");
        var r = await Remote(t).CompleteAsync(Conversation(stream: true, onToken: _ => throw new InvalidOperationException("ui gone")));
        Assert.Equal(GatewayErrorCode.Cancelled, r.Error!.Code);
    }

    [Fact]
    public async Task Local_provider_without_streaming_answers_once_through_OnToken_with_bearer_key()
    {
        var t = ScriptedTransport.Respond(200, """{"choices":[{"message":{"content":"poora jawab"},"finish_reason":"stop"}],"usage":{"prompt_tokens":5,"completion_tokens":3}}""");
        var localProv = new OpenAiCompatibleProvider(new BrainProviderConfig("local", BrainProviderKind.Local, new Uri("http://127.0.0.1:8780"), "qwen4-35b-a3b")
        { SecretName = "local", Supports = new ProviderCapabilities(Streaming: false, MaxContextTokens: 8192) }, t, new FakeSecrets().Add("local", "local-key"));
        var tokens = new List<string>();
        var r = await localProv.CompleteAsync(Conversation(stream: true, onToken: s => { tokens.Add(s); return Task.CompletedTask; }) with { Privacy = GatewayPrivacy.Private });

        Assert.True(r.Success);
        Assert.Equal(new[] { "poora jawab" }, tokens);
        var req = t.Requests.Single();
        Assert.Equal("http://127.0.0.1:8780/v1/chat/completions", req.Url.ToString());
        Assert.False(JsonDocument.Parse(req.JsonBody!).RootElement.GetProperty("stream").GetBoolean());
    }

    [Fact]
    public async Task Local_ollama_needs_no_key()
    {
        var t = ScriptedTransport.Respond(200, """{"choices":[{"message":{"content":"ok"}}]}""");
        var p = new OpenAiCompatibleProvider(new BrainProviderConfig("ollama", BrainProviderKind.Local, ProviderDefaults.Ollama, "qwen3"), t);
        var r = await p.CompleteAsync(Conversation() with { Privacy = GatewayPrivacy.Private });
        Assert.True(r.Success);
        Assert.Empty(t.Requests.Single().SecretHeaders);
    }

    [Fact]
    public async Task Cancellation_by_caller_is_Cancelled_and_never_throws()
    {
        var t = new ScriptedTransport { OnSend = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new HttpTransportResponse(200, ""); } };
        using var cts = new CancellationTokenSource(30);
        var r = await Remote(t).CompleteAsync(Conversation(), cts.Token);
        Assert.Equal(GatewayErrorCode.Cancelled, r.Error!.Code);
    }
}

public sealed class AnthropicWireTests
{
    private static AnthropicProvider Make(ScriptedTransport t) =>
        new(new BrainProviderConfig("claude", BrainProviderKind.Anthropic, ProviderDefaults.Anthropic, "claude-model-x") { SecretName = "k" }, t, new FakeSecrets().Add("k", "a-key"));

    private static GatewayRequest Request(bool stream = false, Func<string, Task>? onToken = null, string system = "Tum Vaani ho.") => new()
    {
        RequestId = "r",
        System = system,
        Messages = new[] { new GatewayMessage(GatewayRole.User, "Hi"), new GatewayMessage(GatewayRole.Assistant, "Hello"), new GatewayMessage(GatewayRole.User, "Plan bata") },
        MaxTokens = 2000,
        Temperature = 0.1,
        Privacy = GatewayPrivacy.Normal,
        Stream = stream,
        OnToken = onToken
    };

    [Fact]
    public async Task Shapes_messages_request_with_top_level_system_and_headers()
    {
        var t = ScriptedTransport.Respond(200, """{"content":[{"type":"text","text":"ok"}],"usage":{"input_tokens":1,"output_tokens":1}}""");
        await Make(t).CompleteAsync(Request());
        var req = t.Requests.Single();
        Assert.Equal("https://api.anthropic.com/v1/messages", req.Url.ToString());
        Assert.Contains(req.Headers, h => h.Key == "anthropic-version" && h.Value == "2023-06-01");
        Assert.Equal("x-api-key", req.SecretHeaders.Single().Name);
        Assert.Null(req.SecretHeaders.Single().Scheme);
        var root = JsonDocument.Parse(req.JsonBody!).RootElement;
        Assert.Equal("claude-model-x", root.GetProperty("model").GetString());
        Assert.Equal("Tum Vaani ho.", root.GetProperty("system").GetString());
        Assert.Equal(2000, root.GetProperty("max_tokens").GetInt32());
        var roles = root.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("role").GetString()).ToArray();
        Assert.Equal(new[] { "user", "assistant", "user" }, roles);
        Assert.DoesNotContain(root.GetProperty("messages").EnumerateArray(), m => m.GetProperty("role").GetString() == "system");
        Assert.False(root.TryGetProperty("stream", out _));
    }

    [Fact]
    public void Empty_system_is_omitted()
    {
        var root = JsonDocument.Parse(AnthropicWire.BuildBody(Request(system: ""), "m", stream: true)).RootElement;
        Assert.False(root.TryGetProperty("system", out _));
        Assert.True(root.GetProperty("stream").GetBoolean());
    }

    [Fact]
    public async Task Parses_all_text_blocks_and_usage()
    {
        var body = """{"id":"msg_1","type":"message","role":"assistant","model":"claude-model-x-2026","content":[{"type":"text","text":"Part one. "},{"type":"tool_use","id":"t","name":"x","input":{}},{"type":"text","text":"Part two."}],"stop_reason":"end_turn","usage":{"input_tokens":120,"output_tokens":9}}""";
        var r = await Make(ScriptedTransport.Respond(200, body)).CompleteAsync(Request());
        Assert.True(r.Success);
        Assert.Equal("Part one. Part two.", r.Text);
        Assert.Equal(120, r.TokensIn);
        Assert.Equal(9, r.TokensOut);
        Assert.Equal("end_turn", r.FinishReason);
        Assert.Equal("claude-model-x-2026", r.Model);
    }

    [Theory]
    [InlineData("{\"type\":\"message\"}")]
    [InlineData("{\"content\":\"not-array\"}")]
    [InlineData("<html>gateway</html>")]
    [InlineData("{\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}")]
    public async Task Malformed_or_error_bodies_are_BadResponse(string body)
    {
        var r = await Make(ScriptedTransport.Respond(200, body)).CompleteAsync(Request());
        Assert.Equal(GatewayErrorCode.BadResponse, r.Error!.Code);
    }

    [Fact]
    public async Task Http_error_carries_provider_message()
    {
        var r = await Make(ScriptedTransport.Respond(529, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""")).CompleteAsync(Request());
        Assert.Equal(GatewayErrorCode.Http, r.Error!.Code);
        Assert.Equal(529, r.Error.HttpStatus);
        Assert.Contains("Overloaded", r.Error.Message);
    }

    [Fact]
    public async Task Streams_text_deltas_and_usage_from_message_events()
    {
        var t = ScriptedTransport.StreamLines(
            "event: message_start",
            """data: {"type":"message_start","message":{"id":"m","model":"claude-model-x","usage":{"input_tokens":25,"output_tokens":1}}}""", "",
            "event: content_block_start",
            """data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""", "",
            "event: ping", """data: {"type":"ping"}""", "",
            "event: content_block_delta",
            """data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Theek "}}""", "",
            "event: content_block_delta",
            """data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"hai."}}""", "",
            "event: content_block_stop", """data: {"type":"content_block_stop","index":0}""", "",
            "event: message_delta",
            """data: {"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":6}}""", "",
            "event: message_stop", """data: {"type":"message_stop"}""", "");
        var tokens = new List<string>();
        var r = await Make(t).CompleteAsync(Request(stream: true, onToken: s => { tokens.Add(s); return Task.CompletedTask; }));
        Assert.True(r.Success, r.Error?.Message);
        Assert.Equal(new[] { "Theek ", "hai." }, tokens);
        Assert.Equal(25, r.TokensIn);
        Assert.Equal(6, r.TokensOut);
        Assert.Equal("end_turn", r.FinishReason);
    }

    [Fact]
    public async Task Stream_without_message_stop_is_truncated_and_error_event_is_BadResponse()
    {
        var t1 = ScriptedTransport.StreamLines("event: content_block_delta",
            """data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"abc"}}""", "");
        var r1 = await Make(t1).CompleteAsync(Request(stream: true, onToken: _ => Task.CompletedTask));
        Assert.Equal(GatewayErrorCode.BadResponse, r1.Error!.Code);
        Assert.Equal("abc", r1.Text);

        var t2 = ScriptedTransport.StreamLines("event: error", """data: {"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""", "");
        var r2 = await Make(t2).CompleteAsync(Request(stream: true, onToken: _ => Task.CompletedTask));
        Assert.Equal(GatewayErrorCode.BadResponse, r2.Error!.Code);
        Assert.Contains("Overloaded", r2.Error.Message);

        var t3 = ScriptedTransport.StreamLines("event: content_block_delta", "data: {not json", "");
        Assert.Equal(GatewayErrorCode.BadResponse, (await Make(t3).CompleteAsync(Request(stream: true, onToken: _ => Task.CompletedTask))).Error!.Code);
    }
}

public sealed class GeminiWireTests
{
    private static GeminiProvider Make(ScriptedTransport t) =>
        new(new BrainProviderConfig("gemini", BrainProviderKind.Gemini, ProviderDefaults.Gemini, "gemini-model-x") { SecretName = "k" }, t, new FakeSecrets().Add("k", "g-key"));

    private static GatewayRequest Request(bool stream = false, Func<string, Task>? onToken = null) => new()
    {
        RequestId = "r",
        System = "Hindi mein jawab do.",
        Messages = new[] { new GatewayMessage(GatewayRole.User, "मौसम?"), new GatewayMessage(GatewayRole.Assistant, "धूप है।"), new GatewayMessage(GatewayRole.User, "कल?") },
        MaxTokens = 512,
        Temperature = 0.7,
        Privacy = GatewayPrivacy.Normal,
        Stream = stream,
        OnToken = onToken
    };

    [Fact]
    public async Task Shapes_generateContent_with_systemInstruction_roles_and_header_key()
    {
        var t = ScriptedTransport.Respond(200, """{"candidates":[{"content":{"parts":[{"text":"ok"}]},"finishReason":"STOP"}]}""");
        await Make(t).CompleteAsync(Request());
        var req = t.Requests.Single();
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-model-x:generateContent", req.Url.ToString());
        Assert.True(string.IsNullOrEmpty(req.Url.Query));
        Assert.Equal("x-goog-api-key", req.SecretHeaders.Single().Name);
        var root = JsonDocument.Parse(req.JsonBody!).RootElement;
        Assert.Equal("Hindi mein jawab do.", root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        var roles = root.GetProperty("contents").EnumerateArray().Select(c => c.GetProperty("role").GetString()).ToArray();
        Assert.Equal(new[] { "user", "model", "user" }, roles);
        Assert.Equal("कल?", root.GetProperty("contents")[2].GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal(512, root.GetProperty("generationConfig").GetProperty("maxOutputTokens").GetInt32());
    }

    [Fact]
    public async Task Stream_url_uses_streamGenerateContent_alt_sse()
    {
        var t = ScriptedTransport.StreamLines("""data: {"candidates":[{"content":{"parts":[{"text":"a"}]},"finishReason":"STOP"}]}""", "");
        await Make(t).CompleteAsync(Request(stream: true, onToken: _ => Task.CompletedTask));
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-model-x:streamGenerateContent?alt=sse", t.Requests.Single().Url.ToString());
    }

    [Fact]
    public async Task Parses_parts_and_usageMetadata()
    {
        var body = """{"candidates":[{"content":{"parts":[{"text":"कल "},{"text":"बारिश।"}],"role":"model"},"finishReason":"STOP","index":0}],"usageMetadata":{"promptTokenCount":31,"candidatesTokenCount":5,"totalTokenCount":36},"modelVersion":"gemini-model-x-001"}""";
        var r = await Make(ScriptedTransport.Respond(200, body)).CompleteAsync(Request());
        Assert.True(r.Success);
        Assert.Equal("कल बारिश।", r.Text);
        Assert.Equal(31, r.TokensIn);
        Assert.Equal(5, r.TokensOut);
        Assert.Equal("STOP", r.FinishReason);
        Assert.Equal("gemini-model-x-001", r.Model);
    }

    [Theory]
    [InlineData("""{"promptFeedback":{"blockReason":"SAFETY"}}""")]
    [InlineData("""{"candidates":[]}""")]
    [InlineData("""{"candidates":[{"content":{}}]}""")]
    [InlineData("""{"candidates":[{"content":{"parts":[{"text":"x"}]""")]
    [InlineData("""{"error":{"code":400,"message":"bad"}}""")]
    public async Task Blocked_malformed_or_error_bodies_are_BadResponse(string body)
    {
        var r = await Make(ScriptedTransport.Respond(200, body)).CompleteAsync(Request());
        Assert.Equal(GatewayErrorCode.BadResponse, r.Error!.Code);
    }

    [Fact]
    public async Task Http_error_is_typed()
    {
        var r = await Make(ScriptedTransport.Respond(403, """{"error":{"code":403,"message":"API key not valid","status":"PERMISSION_DENIED"}}""")).CompleteAsync(Request());
        Assert.Equal(GatewayErrorCode.Http, r.Error!.Code);
        Assert.Equal(403, r.Error.HttpStatus);
        Assert.Contains("API key not valid", r.Error.Message);
    }

    [Fact]
    public async Task Streams_chunks_and_completes_on_finishReason()
    {
        var t = ScriptedTransport.StreamLines(
            """data: {"candidates":[{"content":{"parts":[{"text":"कल "}],"role":"model"}}],"usageMetadata":{"promptTokenCount":31}}""", "",
            """data: {"candidates":[{"content":{"parts":[{"text":"बारिश।"}],"role":"model"},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":31,"candidatesTokenCount":5}}""", "");
        var tokens = new List<string>();
        var r = await Make(t).CompleteAsync(Request(stream: true, onToken: s => { tokens.Add(s); return Task.CompletedTask; }));
        Assert.True(r.Success, r.Error?.Message);
        Assert.Equal(new[] { "कल ", "बारिश।" }, tokens);
        Assert.Equal(31, r.TokensIn);
        Assert.Equal(5, r.TokensOut);
    }

    [Fact]
    public async Task Stream_closed_without_finishReason_is_truncated()
    {
        var t = ScriptedTransport.StreamLines("""data: {"candidates":[{"content":{"parts":[{"text":"कल "}]}}]}""", "");
        var r = await Make(t).CompleteAsync(Request(stream: true, onToken: _ => Task.CompletedTask));
        Assert.Equal(GatewayErrorCode.BadResponse, r.Error!.Code);
        Assert.Equal("कल ", r.Text);
    }

    [Fact]
    public async Task Model_id_cannot_redirect_the_call_to_another_host()
    {
        var t = ScriptedTransport.Respond(200, "{}");
        var r = await Make(t).CompleteAsync(Request() with { Model = "//evil.example/x" });
        // Escaped into the path: still the configured host.
        Assert.All(t.Requests, q => Assert.Equal("generativelanguage.googleapis.com", q.Url.Host));
        Assert.False(r.Success);
    }
}

public sealed class SseLineParserTests
{
    [Fact]
    public void Parses_events_multiline_data_comments_and_flush()
    {
        var p = new SseLineParser();
        Assert.Null(p.Accept(": comment"));
        Assert.Null(p.Accept("event: x"));
        Assert.Null(p.Accept("data: a"));
        Assert.Null(p.Accept("data:b"));
        var ev = p.Accept("");
        Assert.Equal(new SseEvent("x", "a\nb"), ev);
        Assert.Null(p.Accept(""));
        Assert.Null(p.Accept("data: tail"));
        Assert.Equal(new SseEvent(null, "tail"), p.Flush());
        Assert.Null(p.Flush());
    }
}
