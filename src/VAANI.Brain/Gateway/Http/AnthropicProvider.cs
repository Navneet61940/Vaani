// Anthropic Messages wire (POST /v1/messages, x-api-key + anthropic-version headers, system as a top-level field).
// Ported from src/VAANI.Connectors/CloudApiProviderManager.cs lines 217-249 (CallAnthropicAsync), with these fixes:
// all text blocks of content[] are joined (legacy read only content[0]), usage.input_tokens/output_tokens are read, the
// legacy 64..4096 max_tokens clamp and invented default system prompt are removed (the request's values are sent as given),
// and streaming is supported: message_start (input usage), content_block_delta text_delta, message_delta (output usage,
// stop_reason), message_stop (end), error events.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VAANI.Brain.Gateway.Http;

public sealed class AnthropicProvider : HttpBrainProvider
{
    public const string DefaultChatPath = "/v1/messages";

    public AnthropicProvider(BrainProviderConfig config, IHttpTransport transport, ISecretProvider? secrets = null, TimeProvider? time = null)
        : base(config, transport, secrets, time)
    {
        if (config.Kind != BrainProviderKind.Anthropic)
            throw new ArgumentException($"Anthropic adapter cannot serve kind {config.Kind}.", nameof(config));
    }

    protected override HttpTransportRequest BuildRequest(GatewayRequest request, string model, SecretValue? key, bool stream)
    {
        var headers = new List<KeyValuePair<string, string>> { new("anthropic-version", Config.AnthropicVersion) };
        if (stream) headers.Add(new("Accept", "text/event-stream"));
        return new HttpTransportRequest(HttpMethod.Post, Endpoint(Config.ChatPath ?? DefaultChatPath), AnthropicWire.BuildBody(request, model, stream))
        {
            Headers = headers,
            SecretHeaders = key is null ? Array.Empty<SecretHeader>() : new[] { new SecretHeader("x-api-key", key) }
        };
    }

    protected override WireParse ParseResponse(string body) => AnthropicWire.Parse(body);

    protected override WireStreamState CreateStreamState() => new AnthropicWire.StreamState();
}

public static class AnthropicWire
{
    public static string BuildBody(GatewayRequest request, string model, bool stream)
    {
        var messages = new JsonArray();
        foreach (var m in request.Messages)
            messages.Add(new JsonObject { ["role"] = m.Role == GatewayRole.Assistant ? "assistant" : "user", ["content"] = m.Content });

        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = Math.Max(1, request.MaxTokens),
            ["messages"] = messages,
            ["temperature"] = request.Temperature
        };
        if (!string.IsNullOrWhiteSpace(request.System)) body["system"] = request.System;
        if (stream) body["stream"] = true;
        return body.ToJsonString();
    }

    public static WireParse Parse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return WireParse.Bad("body is not a JSON object");
            if (root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "error")
                return WireParse.Bad("error object in a 2xx body: " + HttpBrainProvider.DescribeErrorBody(body));
            if (!root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                return WireParse.Bad("missing content[]");

            var text = new StringBuilder();
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object &&
                    block.TryGetProperty("type", out var bt) && bt.ValueKind == JsonValueKind.String && bt.GetString() == "text" &&
                    block.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                    text.Append(tx.GetString());
            }

            int? tin = null, tout = null;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("input_tokens", out var i) && i.TryGetInt32(out var iv)) tin = iv;
                if (usage.TryGetProperty("output_tokens", out var o) && o.TryGetInt32(out var ov)) tout = ov;
            }
            var stop = root.TryGetProperty("stop_reason", out var sr) && sr.ValueKind == JsonValueKind.String ? sr.GetString() : null;
            var model = root.TryGetProperty("model", out var md) && md.ValueKind == JsonValueKind.String ? md.GetString() : null;
            return WireParse.Ok(new WireResult(text.ToString(), tin, tout, stop, model));
        }
        catch (JsonException)
        {
            return WireParse.Bad("malformed JSON");
        }
    }

    public sealed class StreamState : WireStreamState
    {
        protected override string? OnEvent(SseEvent ev)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(ev.Data);
            }
            catch (JsonException)
            {
                Error = "malformed JSON in stream event";
                return null;
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    Error = "stream event is not a JSON object";
                    return null;
                }
                var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : ev.Event;

                switch (type)
                {
                    case "message_start":
                        if (root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object)
                        {
                            if (msg.TryGetProperty("model", out var md) && md.ValueKind == JsonValueKind.String) Model = md.GetString();
                            if (msg.TryGetProperty("usage", out var u0) && u0.ValueKind == JsonValueKind.Object)
                            {
                                if (u0.TryGetProperty("input_tokens", out var i0) && i0.TryGetInt32(out var iv0)) TokensIn = iv0;
                                if (u0.TryGetProperty("output_tokens", out var o0) && o0.TryGetInt32(out var ov0)) TokensOut = ov0;
                            }
                        }
                        return null;
                    case "content_block_delta":
                        if (root.TryGetProperty("delta", out var d) && d.ValueKind == JsonValueKind.Object &&
                            d.TryGetProperty("type", out var dt) && dt.ValueKind == JsonValueKind.String && dt.GetString() == "text_delta" &&
                            d.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                            return tx.GetString();
                        return null;
                    case "message_delta":
                        if (root.TryGetProperty("delta", out var md2) && md2.ValueKind == JsonValueKind.Object &&
                            md2.TryGetProperty("stop_reason", out var sr) && sr.ValueKind == JsonValueKind.String)
                            FinishReason = sr.GetString();
                        if (root.TryGetProperty("usage", out var u1) && u1.ValueKind == JsonValueKind.Object)
                        {
                            if (u1.TryGetProperty("output_tokens", out var o1) && o1.TryGetInt32(out var ov1)) TokensOut = ov1;
                            if (u1.TryGetProperty("input_tokens", out var i1) && i1.TryGetInt32(out var iv1)) TokensIn = iv1;
                        }
                        return null;
                    case "message_stop":
                        Done = true;
                        return null;
                    case "error":
                        Error = HttpBrainProvider.DescribeErrorBody(ev.Data);
                        return null;
                    default:
                        return null; // ping, content_block_start, content_block_stop
                }
            }
        }
    }
}
