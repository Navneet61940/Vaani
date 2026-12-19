// The self brain as a gateway provider (Kind = Local, loopback only; 2026-12-14): llama.cpp llama-server started by VAANI.Native's
// SelfBrainServer on 127.0.0.1 and a free port. Registered in the gateway AFTER the main brain and used only by the failure ladder (it is NOT in
// the default brain route, so the 8k planner prompt is never sent to the 2B). The request is the OpenAI chat wire plus what the SB bench
// measured: temperature from the request (the ladder uses 0), thinking OFF (chat_template_kwargs enable_thinking=false), the prompt cache
// (cache_prompt), and when the request carries a JSON schema, grammar-constrained decoding (response_format json_schema). The answer is read as
// a stream so the first-token time is measured; the caller gets the whole text. Logged: selfbrain.call (timings and token counts, never text).
// Never throws: every failure is a typed GatewayError (a server that cannot run = Transport with its reason, so the router logs it).
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using VAANI.Brain.SelfBrain;

namespace VAANI.Brain.Gateway.Http;

public sealed class SelfBrainProvider : IBrainProvider
{
    public const string ChatPath = "/v1/chat/completions";
    public static readonly TimeSpan DefaultCallTimeout = TimeSpan.FromSeconds(90);

    private readonly ISelfBrainEndpoint _endpoint;
    private readonly IHttpTransport _transport;
    private readonly TimeSpan _callTimeout;

    public SelfBrainProvider(ISelfBrainEndpoint endpoint, IHttpTransport transport, TimeSpan? callTimeout = null)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _callTimeout = callTimeout is { } t && t > TimeSpan.Zero ? t : DefaultCallTimeout;
    }

    public string Id => SelfBrainNames.ProviderId;
    public BrainProviderKind Kind => BrainProviderKind.Local;
    public ProviderCapabilities Supports { get; } = new(Streaming: true, MaxContextTokens: 8192);

    /// <summary>The loopback host the server binds (the port is chosen when it starts; the router's loopback check sees this address).</summary>
    public Uri BaseUrl { get; } = new("http://127.0.0.1/");

    /// <summary>The request body (OpenAI chat + llama-server fields). Pure, tested.</summary>
    public static string BuildBody(GatewayRequest request)
    {
        var messages = new JsonArray();
        if (!string.IsNullOrWhiteSpace(request.System)) messages.Add(new JsonObject { ["role"] = "system", ["content"] = request.System });
        foreach (var m in request.Messages)
            messages.Add(new JsonObject { ["role"] = m.Role == GatewayRole.Assistant ? "assistant" : "user", ["content"] = m.Content });
        var body = new JsonObject
        {
            ["messages"] = messages,
            ["max_tokens"] = Math.Max(1, request.MaxTokens),
            ["temperature"] = request.Temperature,
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
            ["cache_prompt"] = true,
            ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
        };
        if (!string.IsNullOrWhiteSpace(request.JsonSchema))
        {
            JsonNode? schema;
            try { schema = JsonNode.Parse(request.JsonSchema); } catch (JsonException) { schema = null; }
            if (schema is not null)
                body["response_format"] = new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject { ["name"] = "vaani_selfbrain", ["schema"] = schema },
                };
        }
        return body.ToJsonString();
    }

    public async Task<GatewayResponse> CompleteAsync(GatewayRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sw = Stopwatch.StartNew();
        SelfBrainEndpointInfo ep;
        try { ep = await _endpoint.EnsureReadyAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return Fail(GatewayErrorCode.Cancelled, "Request cancelled."); }
        catch (SelfBrainUnavailableException e) { return Fail(GatewayErrorCode.Transport, $"The self brain cannot run ({e.Kind}): {e.Message}"); }
        catch (Exception e) { return Fail(GatewayErrorCode.Transport, $"The self brain could not be started ({e.GetType().Name})."); }
        var readyMs = sw.ElapsedMilliseconds;

        var http = new HttpTransportRequest(HttpMethod.Post, new Uri(ep.BaseUrl, ChatPath), BuildBody(request))
        {
            Headers = new[] { new KeyValuePair<string, string>("Accept", "text/event-stream") },
            Timeout = _callTimeout,
        };
        var text = new System.Text.StringBuilder();
        long? firstMs = null;
        string? finish = null;
        int? tin = null, tout = null, cacheN = null;
        try
        {
            await using var stream = await _transport.OpenStreamAsync(http, ct).ConfigureAwait(false);
            if (!stream.IsSuccess)
                return Fail(GatewayErrorCode.Http, $"The self brain answered HTTP {stream.StatusCode}: {HttpBrainProvider.DescribeErrorBody(stream.ErrorBody ?? "")}", stream.StatusCode, sw.ElapsedMilliseconds);
            await foreach (var line in stream.Lines.WithCancellation(ct).ConfigureAwait(false))
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line[5..].Trim();
                if (data.Length == 0) continue;
                if (data == "[DONE]") break;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(data); } catch (JsonException) { return Fail(GatewayErrorCode.BadResponse, "malformed JSON in the self brain stream", null, sw.ElapsedMilliseconds); }
                using (doc)
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    if (root.TryGetProperty("error", out var err) && err.ValueKind != JsonValueKind.Null)
                        return Fail(GatewayErrorCode.BadResponse, "the self brain reported an error: " + HttpBrainProvider.DescribeErrorBody(data), null, sw.ElapsedMilliseconds);
                    OpenAiWire.ReadUsage(root, out var ui, out var uo);
                    tin = ui ?? tin; tout = uo ?? tout;
                    if (root.TryGetProperty("timings", out var tm) && tm.ValueKind == JsonValueKind.Object && tm.TryGetProperty("cache_n", out var cn) && cn.TryGetInt32(out var cnv)) cacheN = cnv;
                    if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                    {
                        var c0 = choices[0];
                        if (c0.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String) finish = fr.GetString();
                        if (c0.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object
                            && delta.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() is { Length: > 0 } piece)
                        {
                            firstMs ??= sw.ElapsedMilliseconds;
                            text.Append(piece);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return Fail(GatewayErrorCode.Cancelled, "Request cancelled.", null, sw.ElapsedMilliseconds); }
        catch (OperationCanceledException) { return Fail(GatewayErrorCode.Timeout, $"The self brain did not finish within {_callTimeout.TotalSeconds:0} s.", null, sw.ElapsedMilliseconds); }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException)
        {
            return Fail(GatewayErrorCode.Transport, $"The self brain could not be reached ({e.GetType().Name}).", null, sw.ElapsedMilliseconds);
        }

        var total = sw.ElapsedMilliseconds;
        VAANI.Diagnostics.VaaniLog.Info("selfbrain.call", new
        {
            ready_ms = readyMs, first_token_ms = firstMs, total_ms = total, tokens_in = tin, tokens_out = tout, cache_n = cacheN, finish_reason = finish,
            grammar = request.JsonSchema is not null, pid = ep.ProcessId,
        });
        var turn = VAANI.Diagnostics.VaaniLog.CurrentTurn;
        turn?.Set("selfbrain_first_token_ms", firstMs);
        turn?.Set("selfbrain_total_ms", total);
        var outText = text.ToString();
        return new GatewayResponse
        {
            Success = true, ProviderId = Id, Model = SelfBrainNames.ModelLabel, Text = outText,
            TokensIn = tin ?? TokenEstimator.EstimatePrompt(request), TokensOut = tout ?? Math.Max(1, outText.Length / 4), UsageEstimated = tin is null || tout is null,
            FinishReason = finish, LatencyMs = total,
        };
    }

    private GatewayResponse Fail(GatewayErrorCode code, string message, int? status = null, long latency = 0) =>
        GatewayResponse.Fail(Id, new GatewayError(code, message, Id, status), SelfBrainNames.ModelLabel, latency);
}
