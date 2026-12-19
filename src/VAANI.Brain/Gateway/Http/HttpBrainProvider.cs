// Shared flow of the three HTTP wire adapters: privacy + loopback guards, key lookup, request, typed error mapping, streaming.
// Error/timeout handling ported in spirit from src/VAANI.Connectors/RuntimeConnectors.cs lines 148-204 (linked timeout CTS,
// status check, parse) and 245-332 (SSE loop), with two leak fixes: raw exception text and error bodies are redacted before
// they reach any GatewayError, and nothing ever throws out of CompleteAsync.
using System.Text.Json;

namespace VAANI.Brain.Gateway.Http;

/// <summary>Configuration of one HTTP provider. Model ids and base URLs come from config; no secrets here, only the
/// secret's NAME in the <see cref="ISecretProvider"/>.</summary>
public sealed record BrainProviderConfig(string Id, BrainProviderKind Kind, Uri BaseUrl, string DefaultModel)
{
    /// <summary>Name of the API key in the secret provider. Required for external kinds; optional for local (a local server may use a
    /// bearer key, Ollama / LM Studio / llama.cpp none).</summary>
    public string? SecretName { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);
    public ProviderCapabilities Supports { get; init; } = new();

    /// <summary>Path appended to <see cref="BaseUrl"/> (OpenAI-compatible / Anthropic). Null = wire default.</summary>
    public string? ChatPath { get; init; }

    /// <summary>OpenAI-compatible: name of the max-token field ("max_tokens"; newer OpenAI models use "max_completion_tokens").</summary>
    public string MaxTokensField { get; init; } = "max_tokens";

    /// <summary>OpenAI-compatible: ask for a final usage chunk when streaming (stream_options.include_usage).</summary>
    public bool IncludeStreamUsage { get; init; } = true;

    /// <summary>Anthropic Messages API version header.</summary>
    public string AnthropicVersion { get; init; } = "2023-06-01";

    /// <summary>FX 2026-12-14 (OpenRouter, tester OR: deepseek-v4-flash returned EMPTY content at finish=length because its thinking ate the 640-token
    /// planner budget): the OpenRouter wire. The body carries reasoning {effort: low, exclude: true}, the answer budget is at least
    /// <see cref="OpenRouterMinMaxTokens"/> (generation stops at the end of the JSON object, so a short answer costs nothing more), and the optional
    /// attribution headers HTTP-Referer / X-Title (no secret) are sent.</summary>
    public bool OpenRouterWire { get; init; }

    /// <summary>The per-model options of the OpenRouter wire (known / learned reasoning models). Null = a fresh in-memory table.</summary>
    public OpenRouterModelOptions? ModelOptions { get; init; }

    public const int OpenRouterMinMaxTokens = 2048;
}

/// <summary>Documented default base URLs (no secrets). Model ids always come from config.</summary>
public static class ProviderDefaults
{
    public static readonly Uri OpenAi = new("https://api.openai.com");
    public static readonly Uri OpenRouter = new("https://openrouter.ai/api");
    public static readonly Uri Anthropic = new("https://api.anthropic.com");
    public static readonly Uri Gemini = new("https://generativelanguage.googleapis.com/v1beta");
    public static readonly Uri Ollama = new("http://127.0.0.1:11434");
    public static readonly Uri LmStudio = new("http://127.0.0.1:1234");
    public static readonly Uri LlamaCpp = new("http://127.0.0.1:8080");
}

public sealed record WireResult(string Text, int? TokensIn, int? TokensOut, string? FinishReason, string? Model = null);

/// <summary>Result of parsing a non-streamed body: either <see cref="Result"/> or an (unredacted) <see cref="Error"/>.</summary>
public sealed record WireParse(WireResult? Result, string? Error)
{
    public static WireParse Ok(WireResult r) => new(r, null);
    public static WireParse Bad(string error) => new(null, error);
}

public abstract class HttpBrainProvider : IBrainProvider, IProviderKeyState
{
    private const int MaxErrorDetail = 300;

    private readonly IHttpTransport _transport;
    private readonly ISecretProvider? _secrets;
    private readonly TimeProvider _time;

    protected HttpBrainProvider(BrainProviderConfig config, IHttpTransport transport, ISecretProvider? secrets, TimeProvider? time)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(config.Id)) throw new ArgumentException("Provider id is required.", nameof(config));
        if (string.IsNullOrWhiteSpace(config.DefaultModel)) throw new ArgumentException($"Provider '{config.Id}' needs a default model id.", nameof(config));
        if (config.BaseUrl is null || !config.BaseUrl.IsAbsoluteUri ||
            (config.BaseUrl.Scheme != Uri.UriSchemeHttp && config.BaseUrl.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException($"Provider '{config.Id}' base URL must be an absolute http(s) URL.", nameof(config));
        if (!string.IsNullOrEmpty(config.BaseUrl.Query) || !string.IsNullOrEmpty(config.BaseUrl.Fragment))
            throw new ArgumentException($"Provider '{config.Id}' base URL must not carry a query or fragment (keys go in headers).", nameof(config));
        if (config.Kind != BrainProviderKind.Local && !string.IsNullOrEmpty(config.BaseUrl.UserInfo))
            throw new ArgumentException($"Provider '{config.Id}' base URL must not carry user info.", nameof(config));
        if (config.Kind != BrainProviderKind.Local && string.IsNullOrWhiteSpace(config.SecretName))
            throw new ArgumentException($"External provider '{config.Id}' needs a secret name for its API key.", nameof(config));

        Config = config;
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _secrets = secrets;
        _time = time ?? TimeProvider.System;
    }

    public BrainProviderConfig Config { get; }
    public string Id => Config.Id;
    public BrainProviderKind Kind => Config.Kind;
    public ProviderCapabilities Supports => Config.Supports;
    public Uri BaseUrl => Config.BaseUrl;

    protected abstract HttpTransportRequest BuildRequest(GatewayRequest request, string model, SecretValue? key, bool stream);
    protected abstract WireParse ParseResponse(string body);
    protected abstract WireStreamState CreateStreamState();

    /// <summary>Joins the base URL path and a wire path ("/v1/chat/completions").</summary>
    protected Uri Endpoint(string pathAndQuery) =>
        new(Config.BaseUrl.GetLeftPart(UriPartial.Path).TrimEnd('/') + pathAndQuery, UriKind.Absolute);

    /// <summary>True when this provider needs a key (<see cref="BrainProviderConfig.SecretName"/>) and the secret provider has none (or an empty one).
    /// The router skips such a provider without calling it. Never throws (a failing secret store counts as "missing").</summary>
    public virtual bool KeyMissing
    {
        get
        {
            if (Config.SecretName is not { Length: > 0 } name) return false;
            try { return _secrets is null || !_secrets.TryGetSecret(name, out var k) || k is null || k.IsEmpty; }
            catch (Exception) { return true; }
        }
    }

    /// <summary>True only for a provider the owner explicitly allowed to receive Private requests (default false: Private never leaves the machine).</summary>
    protected virtual bool PrivateAllowed => false;

    public virtual async Task<GatewayResponse> CompleteAsync(GatewayRequest request, CancellationToken ct = default)
    {
        var started = _time.GetTimestamp();
        var model = request?.Model ?? Config.DefaultModel;
        SecretValue? key = null;
        var emitted = false;
        var partial = string.Empty;

        GatewayResponse Fail(GatewayErrorCode code, string message, int? status = null) =>
            new()
            {
                Success = false,
                ProviderId = Id,
                Model = model,
                Text = partial,
                PartialOutputEmitted = emitted,
                LatencyMs = Elapsed(started),
                Error = new GatewayError(code, SecretRedactor.Redact(message, key), Id, status)
            };

        try
        {
            if (request is null) return Fail(GatewayErrorCode.BadResponse, "No request.");

            // Defence in depth: the router already filters, but a direct caller must hit the same walls.
            if (request.Privacy == GatewayPrivacy.Private && Kind != BrainProviderKind.Local && !PrivateAllowed)
                return Fail(GatewayErrorCode.PrivacyBlocked, $"Private request not sent to external provider '{Id}'.");
            if (Kind == BrainProviderKind.Local && LoopbackEndpoint.Check(BaseUrl) is { } notLoop)
                return Fail(GatewayErrorCode.NotLoopback, $"Local provider '{Id}' refused: {notLoop}.");
            if (request.Messages is null || request.Messages.Count == 0)
                return Fail(GatewayErrorCode.BadResponse, "Request has no messages; nothing was sent.");

            if (Config.SecretName is { Length: > 0 } secretName)
            {
                if (_secrets is null || !_secrets.TryGetSecret(secretName, out key) || key is null || key.IsEmpty)
                {
                    key = null;
                    return Fail(GatewayErrorCode.MissingKey, $"No API key configured for provider '{Id}' (secret '{secretName}').");
                }
            }

            var stream = request.Stream && request.OnToken is not null && Supports.Streaming;
            var http = BuildRequest(request, model, key, stream) with { Timeout = Config.Timeout };

            // The final URL must stay on the configured host (a model id cannot redirect the call), and loopback for local.
            if (!string.Equals(http.Url.GetLeftPart(UriPartial.Authority), BaseUrl.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
                return Fail(GatewayErrorCode.NotLoopback, $"Request URL for provider '{Id}' left the configured host; refused.");
            if (Kind == BrainProviderKind.Local && !LoopbackEndpoint.IsLoopback(http.Url))
                return Fail(GatewayErrorCode.NotLoopback, $"Local provider '{Id}' request URL is not loopback.");

            using var timeoutCts = new CancellationTokenSource(Config.Timeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            var token = linked.Token;

            if (!stream)
            {
                var resp = await _transport.SendAsync(http, token).ConfigureAwait(false);
                if (!resp.IsSuccess)
                    return Fail(GatewayErrorCode.Http, $"HTTP {resp.StatusCode} from provider '{Id}': {DescribeErrorBody(resp.Body, key)}", resp.StatusCode);

                var parsed = ParseResponse(SecretRedactor.RedactExact(resp.Body, key));
                if (parsed.Result is null)
                    return Fail(GatewayErrorCode.BadResponse, $"Provider '{Id}' returned an unusable body: {parsed.Error}");

                var r = parsed.Result;
                if (request.Stream && request.OnToken is not null && r.Text.Length > 0)
                {
                    // Provider without streaming: the whole answer is delivered once.
                    if (!await Deliver(request.OnToken, r.Text).ConfigureAwait(false))
                        return Fail(GatewayErrorCode.Cancelled, "Token consumer failed; response discarded.");
                    emitted = true;
                }
                return Success(request, model, r.Text, r.TokensIn, r.TokensOut, r.FinishReason, r.Model, started);
            }

            await using var s = await _transport.OpenStreamAsync(http, token).ConfigureAwait(false);
            if (!s.IsSuccess)
                return Fail(GatewayErrorCode.Http, $"HTTP {s.StatusCode} from provider '{Id}': {DescribeErrorBody(s.ErrorBody ?? string.Empty, key)}", s.StatusCode);

            var state = CreateStreamState();
            var parser = new SseLineParser();
            await foreach (var line in s.Lines.WithCancellation(token).ConfigureAwait(false))
            {
                var ev = parser.Accept(SecretRedactor.RedactExact(line, key));
                if (ev is null) continue;
                if (!await Handle(ev).ConfigureAwait(false)) break;
            }
            if (state.Error is null && !state.Done && parser.Flush() is { } last)
                await Handle(last).ConfigureAwait(false);
            if (state.Error is null && !state.Done) state.OnEndOfStream();

            partial = state.Text;
            if (state.Error is not null)
                return Fail(GatewayErrorCode.BadResponse, $"Provider '{Id}' stream failed: {state.Error}");
            if (!state.Done)
                return Fail(GatewayErrorCode.BadResponse, $"Provider '{Id}' stream ended before completion (truncated).");

            return Success(request, model, state.Text, state.TokensIn, state.TokensOut, state.FinishReason, state.Model, started) with
            {
                PartialOutputEmitted = emitted
            };

            async Task<bool> Handle(SseEvent ev)
            {
                var delta = state.Accept(ev);
                partial = state.Text;
                if (!string.IsNullOrEmpty(delta))
                {
                    if (!await Deliver(request.OnToken!, delta).ConfigureAwait(false))
                        throw new TokenConsumerException();
                    emitted = true;
                }
                return state.Error is null && !state.Done;
            }
        }
        catch (TokenConsumerException)
        {
            return Fail(GatewayErrorCode.Cancelled, "Token consumer failed; stream stopped.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Fail(GatewayErrorCode.Cancelled, $"Request to provider '{Id}' cancelled.");
        }
        catch (OperationCanceledException)
        {
            return Fail(GatewayErrorCode.Timeout, $"Provider '{Id}' did not answer within {Config.Timeout.TotalSeconds:0.#} s.");
        }
        catch (TimeoutException)
        {
            return Fail(GatewayErrorCode.Timeout, $"Provider '{Id}' timed out.");
        }
        catch (Exception ex)
        {
            // Exception text may carry a URL or echo a header: redacted by Fail (known key + key-like query params).
            return Fail(GatewayErrorCode.Transport, $"Transport failure contacting provider '{Id}': {ex.GetType().Name}: {Truncate(SecretRedactor.Redact(ex.Message, key))}");
        }
    }

    private GatewayResponse Success(GatewayRequest request, string model, string text, int? tokensIn, int? tokensOut,
        string? finish, string? servedModel, long started)
    {
        var estimated = tokensIn is null || tokensOut is null;
        return new GatewayResponse
        {
            Success = true,
            ProviderId = Id,
            Model = string.IsNullOrWhiteSpace(servedModel) ? model : servedModel!,
            Text = text,
            TokensIn = tokensIn ?? TokenEstimator.EstimatePrompt(request),
            TokensOut = tokensOut ?? TokenEstimator.Estimate(text),
            UsageEstimated = estimated,
            FinishReason = finish,
            LatencyMs = Elapsed(started)
        };
    }

    private static async Task<bool> Deliver(Func<string, Task> onToken, string text)
    {
        try
        {
            await onToken(text).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private long Elapsed(long started) => (long)_time.GetElapsedTime(started).TotalMilliseconds;

    /// <summary>Provider error bodies share the shape {"error":{"message":...}} (OpenAI, Anthropic, Gemini); else a
    /// truncated raw body. Redacted BEFORE truncation so a cut can never leave half a key behind.</summary>
    public static string DescribeErrorBody(string body, SecretValue? key = null)
    {
        body = SecretRedactor.Redact(body, key);
        if (string.IsNullOrWhiteSpace(body)) return "(empty body)";
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) root = root[0];
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                    return Truncate(m.GetString() ?? string.Empty);
                if (err.ValueKind == JsonValueKind.String)
                    return Truncate(err.GetString() ?? string.Empty);
            }
        }
        catch (JsonException)
        {
        }
        return Truncate(body);
    }

    private static string Truncate(string s) => s.Length <= MaxErrorDetail ? s : s[..MaxErrorDetail] + "...";

    private sealed class TokenConsumerException : Exception
    {
    }
}
