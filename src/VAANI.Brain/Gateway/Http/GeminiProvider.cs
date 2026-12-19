// Gemini wire (models/{model}:generateContent and :streamGenerateContent?alt=sse).
// Ported from src/VAANI.Connectors/CloudApiProviderManager.cs lines 251-276 (CallGeminiAsync) with these fixes: the API key
// goes in the x-goog-api-key HEADER (legacy line 166 put it in the URL query, where it lands in logs and exception text);
// the system prompt is sent as systemInstruction (legacy glued it into the user text); history is sent as contents[] with
// user/model roles; all parts[].text are joined; usageMetadata.promptTokenCount/candidatesTokenCount are read; a blocked
// prompt (promptFeedback.blockReason, no candidates) is a typed BadResponse. The SSE stream has no end marker: it is complete
// only when a candidate reported finishReason before the stream closed.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VAANI.Brain.Gateway.Http;

public sealed class GeminiProvider : HttpBrainProvider
{
    public GeminiProvider(BrainProviderConfig config, IHttpTransport transport, ISecretProvider? secrets = null, TimeProvider? time = null)
        : base(config, transport, secrets, time)
    {
        if (config.Kind != BrainProviderKind.Gemini)
            throw new ArgumentException($"Gemini adapter cannot serve kind {config.Kind}.", nameof(config));
    }

    protected override HttpTransportRequest BuildRequest(GatewayRequest request, string model, SecretValue? key, bool stream)
    {
        var path = stream
            ? $"/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse"
            : $"/models/{Uri.EscapeDataString(model)}:generateContent";
        var headers = new List<KeyValuePair<string, string>>();
        if (stream) headers.Add(new("Accept", "text/event-stream"));
        return new HttpTransportRequest(HttpMethod.Post, Endpoint(path), GeminiWire.BuildBody(request))
        {
            Headers = headers,
            SecretHeaders = key is null ? Array.Empty<SecretHeader>() : new[] { new SecretHeader("x-goog-api-key", key) }
        };
    }

    protected override WireParse ParseResponse(string body) => GeminiWire.Parse(body);

    protected override WireStreamState CreateStreamState() => new GeminiWire.StreamState();
}

public static class GeminiWire
{
    public static string BuildBody(GatewayRequest request)
    {
        var contents = new JsonArray();
        foreach (var m in request.Messages)
        {
            contents.Add(new JsonObject
            {
                ["role"] = m.Role == GatewayRole.Assistant ? "model" : "user",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = m.Content })
            });
        }

        var body = new JsonObject
        {
            ["contents"] = contents,
            ["generationConfig"] = new JsonObject
            {
                ["maxOutputTokens"] = Math.Max(1, request.MaxTokens),
                ["temperature"] = request.Temperature
            }
        };
        if (!string.IsNullOrWhiteSpace(request.System))
            body["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = request.System }) };
        return body.ToJsonString();
    }

    /// <summary>Reads one GenerateContentResponse object (the whole body, or one SSE chunk).</summary>
    internal static string? ReadChunk(JsonElement root, out string? finish, out int? tokensIn, out int? tokensOut, out string? model, out string? error)
    {
        finish = null;
        tokensIn = tokensOut = null;
        model = root.TryGetProperty("modelVersion", out var mv) && mv.ValueKind == JsonValueKind.String ? mv.GetString() : null;
        error = null;

        if (root.TryGetProperty("usageMetadata", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            if (usage.TryGetProperty("promptTokenCount", out var p) && p.TryGetInt32(out var pv)) tokensIn = pv;
            if (usage.TryGetProperty("candidatesTokenCount", out var c) && c.TryGetInt32(out var cv)) tokensOut = cv;
        }

        if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() == 0)
        {
            if (root.TryGetProperty("promptFeedback", out var pf) && pf.ValueKind == JsonValueKind.Object &&
                pf.TryGetProperty("blockReason", out var br) && br.ValueKind == JsonValueKind.String)
                error = $"prompt blocked by provider ({br.GetString()})";
            return null;
        }

        var cand = candidates[0];
        if (cand.TryGetProperty("finishReason", out var fr) && fr.ValueKind == JsonValueKind.String) finish = fr.GetString();
        if (!cand.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object ||
            !content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
            return null;

        var text = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                text.Append(t.GetString());
        }
        return text.ToString();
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

            var text = ReadChunk(root, out var finish, out var tin, out var tout, out var model, out var error);
            if (error is not null) return WireParse.Bad(error);
            if (text is null)
            {
                if (!root.TryGetProperty("candidates", out var c) || c.ValueKind != JsonValueKind.Array || c.GetArrayLength() == 0)
                    return WireParse.Bad("missing candidates[]");
                if (finish is null) return WireParse.Bad("missing candidates[0].content.parts[]");
                text = string.Empty; // e.g. finishReason MAX_TOKENS / SAFETY with no parts
            }
            return WireParse.Ok(new WireResult(text, tin, tout, finish, model));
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
            try
            {
                using var doc = JsonDocument.Parse(ev.Data);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    Error = "stream chunk is not a JSON object";
                    return null;
                }
                if (root.TryGetProperty("error", out var err) && err.ValueKind != JsonValueKind.Null)
                {
                    Error = HttpBrainProvider.DescribeErrorBody(ev.Data);
                    return null;
                }

                var text = ReadChunk(root, out var finish, out var tin, out var tout, out var model, out var error);
                if (error is not null)
                {
                    Error = error;
                    return null;
                }
                if (model is not null) Model = model;
                if (tin is not null) TokensIn = tin;
                if (tout is not null) TokensOut = tout;
                if (finish is not null) FinishReason = finish;
                return text;
            }
            catch (JsonException)
            {
                Error = "malformed JSON in stream chunk";
                return null;
            }
        }

        /// <summary>No [DONE] marker on this wire: complete only if a finishReason arrived.</summary>
        public override void OnEndOfStream()
        {
            if (FinishReason is not null) Done = true;
        }
    }
}
