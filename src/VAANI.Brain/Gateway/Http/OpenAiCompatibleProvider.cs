// OpenAI-compatible wire (/v1/chat/completions): OpenAI, OpenRouter, any remote server, and the LOCAL servers Ollama,
// LM Studio and llama.cpp (Kind = Local, loopback only).
// Request shaping: system first, then history, stream flag, Bearer key; response parsing: choices[0].message.content, usage.
// SSE: data: chunks with choices[0].delta.content, terminated by [DONE]; usage from the final chunk when stream_options.include_usage is honoured.
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VAANI.Brain.Gateway.Http;

public sealed class OpenAiCompatibleProvider : HttpBrainProvider
{
    public const string DefaultChatPath = "/v1/chat/completions";

    public OpenAiCompatibleProvider(BrainProviderConfig config, IHttpTransport transport, ISecretProvider? secrets = null, TimeProvider? time = null)
        : base(config, transport, secrets, time)
    {
        if (config.Kind is not (BrainProviderKind.Local or BrainProviderKind.OpenAiCompatible))
            throw new ArgumentException($"OpenAI-compatible adapter cannot serve kind {config.Kind}.", nameof(config));
    }

    protected override HttpTransportRequest BuildRequest(GatewayRequest request, string model, SecretValue? key, bool stream)
    {
        var headers = new List<KeyValuePair<string, string>>();
        if (stream) headers.Add(new("Accept", "text/event-stream"));
        var secrets = key is null ? Array.Empty<SecretHeader>() : new[] { new SecretHeader("Authorization", key, "Bearer") };
        var capped = Config.OpenRouterWire && (_level.Value >= 2 || Options.NeedsCappedReasoning(model));
        var floor = capped ? OpenRouterModelOptions.CappedMaxTokens : BrainProviderConfig.OpenRouterMinMaxTokens;
        var body = OpenAiWire.BuildBody(Config.OpenRouterWire && request.MaxTokens < floor
            ? request with { MaxTokens = floor } : request, model, stream, Config.MaxTokensField, Config.IncludeStreamUsage);
        if (Config.OpenRouterWire)
        {
            // per model: a known / learned reasoning model gets {effort:"minimal", exclude:true}; one that ignored that gets a hard cap on its thinking tokens;
            // an unknown model gets nothing extra (never effort "none")
            if (capped) body = OpenAiWire.WithObject(body, "reasoning", OpenRouterModelOptions.CappedReasoning());
            else if (_level.Value >= 1 || Options.ReasoningFor(model) is not null)
                body = OpenAiWire.WithObject(body, "reasoning", OpenRouterModelOptions.MinimalReasoning());
            headers.Add(new("HTTP-Referer", OpenRouterReferer));
            headers.Add(new("X-Title", OpenRouterTitle));
        }
        return new HttpTransportRequest(HttpMethod.Post, Endpoint(Config.ChatPath ?? DefaultChatPath), body)
        {
            Headers = headers,
            SecretHeaders = secrets
        };
    }

    private OpenRouterModelOptions? _ownOptions;
    /// <summary>0 = the model's normal options, 1 = minimal reasoning forced, 2 = thinking-token cap forced (this call chain only).</summary>
    private readonly AsyncLocal<int> _level = new();

    /// <summary>The per-model option table of the OpenRouter wire (the config's, or this provider's own in-memory table).</summary>
    public OpenRouterModelOptions Options => Config.ModelOptions ?? (_ownOptions ??= new OpenRouterModelOptions());

    /// <summary>An OpenRouter model that answers EMPTY text at finish=length (its hidden thinking ate the answer budget) is asked again, escalating once per step:
    /// (1) minimal reasoning (remembered for the model); (2) if it ignored that too, a hard cap on the thinking tokens and a larger answer budget (remembered).
    /// The second and third answers are returned as they are: a model that still answers nothing is reported by the caller as an unusable (empty) answer.</summary>
    public override async Task<GatewayResponse> CompleteAsync(GatewayRequest request, CancellationToken ct = default)
    {
        var r = await base.CompleteAsync(request, ct).ConfigureAwait(false);
        if (!Config.OpenRouterWire || request is null || !IsThinkingExhausted(r)) return r;
        var model = request.Model ?? Config.DefaultModel;
        var start = _level.Value;
        try
        {
            if (!Options.NeedsMinimalReasoning(model) && !Options.NeedsCappedReasoning(model) && start < 1)
            {
                Options.Learn(model);
                VAANI.Diagnostics.VaaniLog.Info("openrouter.reasoning_learned", new { model });
                _level.Value = 1;
                r = await base.CompleteAsync(request, ct).ConfigureAwait(false);
                if (!IsThinkingExhausted(r)) return r;
            }
            if (!Options.NeedsCappedReasoning(model) && start < 2)
            {
                Options.LearnCapped(model);
                VAANI.Diagnostics.VaaniLog.Info("openrouter.reasoning_capped", new { model });
                _level.Value = 2;
                r = await base.CompleteAsync(request, ct).ConfigureAwait(false);
            }
            return r;
        }
        finally { _level.Value = start; }
    }

    private static bool IsThinkingExhausted(GatewayResponse r) =>
        r.Success && string.IsNullOrWhiteSpace(r.Text) && string.Equals(r.FinishReason, "length", StringComparison.OrdinalIgnoreCase);

    /// <summary>OpenRouter's optional app attribution (no secret, no personal data).</summary>
    public const string OpenRouterReferer = "https://vaani.local", OpenRouterTitle = "Vaani";

    protected override WireParse ParseResponse(string body) => OpenAiWire.Parse(body);

    protected override WireStreamState CreateStreamState() => new OpenAiWire.StreamState();
}

public static class OpenAiWire
{
    /// <summary>Serializer options that keep non-ASCII text as it is (a Devanagari line is not turned into escape sequences).</summary>
    public static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string BuildBody(GatewayRequest request, string model, bool stream, string maxTokensField = "max_tokens", bool includeStreamUsage = true)
    {
        var messages = new JsonArray();
        if (!string.IsNullOrWhiteSpace(request.System))
            messages.Add(new JsonObject { ["role"] = "system", ["content"] = request.System });
        foreach (var m in request.Messages)
            messages.Add(new JsonObject { ["role"] = m.Role == GatewayRole.Assistant ? "assistant" : "user", ["content"] = m.Content });

        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages,
            [string.IsNullOrWhiteSpace(maxTokensField) ? "max_tokens" : maxTokensField] = Math.Max(1, request.MaxTokens),
            ["temperature"] = request.Temperature,
            ["stream"] = stream
        };
        if (stream && includeStreamUsage)
            body["stream_options"] = new JsonObject { ["include_usage"] = true };
        return body.ToJsonString();
    }

    /// <summary>The serialized body with one more top-level field (the input when it is not a JSON object).</summary>
    public static string WithField(string json, string name, bool value)
    {
        try
        {
            if (JsonNode.Parse(json) is JsonObject o) { o[name] = value; return o.ToJsonString(Relaxed); }
        }
        catch (JsonException) { }
        return json;
    }

    /// <summary>The serialized body with one more top-level object field (the input when it is not a JSON object).</summary>
    public static string WithObject(string json, string name, JsonObject value)
    {
        try
        {
            if (JsonNode.Parse(json) is JsonObject o) { o[name] = value; return o.ToJsonString(Relaxed); }
        }
        catch (JsonException) { }
        return json;
    }

    public static WireParse Parse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return WireParse.Bad("body is not a JSON object");
            if (root.TryGetProperty("error", out var err) && err.ValueKind != JsonValueKind.Null)
                return WireParse.Bad("error object in a 2xx body: " + HttpBrainProvider.DescribeErrorBody(body));
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return WireParse.Bad("missing choices[]");
            var choice = choices[0];
            if (!choice.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
                return WireParse.Bad("missing choices[0].message");

            string text;
            if (!message.TryGetProperty("content", out var content) || content.ValueKind == JsonValueKind.Null) text = string.Empty;
            else if (content.ValueKind == JsonValueKind.String) text = content.GetString() ?? string.Empty;
            else return WireParse.Bad("choices[0].message.content is not a string");

            var finish = choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String ? fr.GetString() : null;
            var model = root.TryGetProperty("model", out var md) && md.ValueKind == JsonValueKind.String ? md.GetString() : null;
            ReadUsage(root, out var tin, out var tout);
            return WireParse.Ok(new WireResult(text, tin, tout, finish, model));
        }
        catch (JsonException)
        {
            return WireParse.Bad("malformed JSON");
        }
    }

    internal static void ReadUsage(JsonElement root, out int? tokensIn, out int? tokensOut)
    {
        tokensIn = tokensOut = null;
        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            if (usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt32(out var pv)) tokensIn = pv;
            if (usage.TryGetProperty("completion_tokens", out var c) && c.TryGetInt32(out var cv)) tokensOut = cv;
        }
    }

    public sealed class StreamState : WireStreamState
    {
        protected override string? OnEvent(SseEvent ev)
        {
            var data = ev.Data.Trim();
            if (data.Length == 0) return null;
            if (data == "[DONE]")
            {
                Done = true;
                return null;
            }

            try
            {
                using var doc = JsonDocument.Parse(data);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    Error = "stream chunk is not a JSON object";
                    return null;
                }
                if (root.TryGetProperty("error", out var err) && err.ValueKind != JsonValueKind.Null)
                {
                    Error = HttpBrainProvider.DescribeErrorBody(data);
                    return null;
                }
                if (root.TryGetProperty("model", out var md) && md.ValueKind == JsonValueKind.String) Model = md.GetString();
                ReadUsage(root, out var tin, out var tout);
                if (tin is not null) TokensIn = tin;
                if (tout is not null) TokensOut = tout;

                if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                {
                    var choice = choices[0];
                    if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String) FinishReason = fr.GetString();
                    if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object &&
                        delta.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
                        return c.GetString();
                }
                return null;
            }
            catch (JsonException)
            {
                Error = "malformed JSON in stream chunk";
                return null;
            }
        }
    }
}
