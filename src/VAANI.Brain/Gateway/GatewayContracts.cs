// Heavy-brain gateway contracts (PLAN_2026-12-12 section 9: one interface, many providers; section 10: big brain only for big work).
// Shapes informed by src/VAANI.AI/IRuntimeProvider.cs lines 16-53 (ChatTurn, ChatCompletionRequest/Response), but with a
// typed, closed error code instead of free-text ErrorCode strings, an explicit privacy label and a task category.
namespace VAANI.Brain.Gateway;

/// <summary>How a provider is reached. <see cref="Local"/> = an OpenAI-compatible server on THIS machine (llama-server, Ollama,
/// LM Studio, llama.cpp); it must use a loopback endpoint. Every other kind is external.</summary>
public enum BrainProviderKind
{
    Local,
    OpenAiCompatible,
    Anthropic,
    Gemini
}

/// <summary>Gateway-side privacy label. <see cref="Private"/> work never reaches a non-local provider.
/// (VAANI.Brain.Conversation defines its own PrivacyClass; the Commander maps the two.)</summary>
public enum GatewayPrivacy
{
    Private,
    Normal
}

/// <summary>Kind of work being sent (PLAN section 9: coding / long research / document / question / vision).</summary>
public enum GatewayTaskCategory
{
    Question,
    Coding,
    Research,
    Document,
    Reasoning,
    Vision,
    Other
}

public enum GatewayRole
{
    User,
    Assistant
}

public enum GatewayErrorCode
{
    ProviderDisabled,
    PrivacyBlocked,
    BudgetExceeded,
    MissingKey,
    NotLoopback,
    Transport,
    Http,
    BadResponse,
    Timeout,
    Cancelled,
    NoProvider
}

/// <summary>Typed gateway error. <see cref="Message"/> is always secret-free (redacted before construction).</summary>
public sealed record GatewayError(GatewayErrorCode Code, string Message, string? ProviderId = null, int? HttpStatus = null)
{
    /// <summary>Errors after which the router tries the next provider in the preferred order.</summary>
    public bool AllowsFallback => Code is GatewayErrorCode.Transport or GatewayErrorCode.Http or GatewayErrorCode.Timeout
        or GatewayErrorCode.BadResponse or GatewayErrorCode.MissingKey or GatewayErrorCode.NotLoopback;
}

public sealed record GatewayMessage(GatewayRole Role, string Content);

/// <summary>What a provider can do. <see cref="MaxContextTokens"/> is informational for the caller that fits history; the gateway does not trim content.</summary>
public sealed record ProviderCapabilities(bool Streaming = true, int? MaxContextTokens = null);

public sealed record GatewayRequest
{
    public required string RequestId { get; init; }
    public string System { get; init; } = string.Empty;
    public required IReadOnlyList<GatewayMessage> Messages { get; init; }
    public int MaxTokens { get; init; } = 1024;
    public double Temperature { get; init; } = 0.2;

    /// <summary>Model override. When null, each provider uses its configured default model. When set, every
    /// attempted provider receives this id, so leave it null for cross-provider fallback.</summary>
    public string? Model { get; init; }

    public GatewayPrivacy Privacy { get; init; } = GatewayPrivacy.Private;
    public GatewayTaskCategory Category { get; init; } = GatewayTaskCategory.Other;

    /// <summary>Stream tokens through <see cref="OnToken"/> when the provider supports streaming. A provider without
    /// streaming support answers in one piece and the whole text is delivered once through <see cref="OnToken"/>.</summary>
    public bool Stream { get; init; }

    public Func<string, Task>? OnToken { get; init; }

    /// <summary>2026-12-14: a JSON schema (raw JSON text) the answer must follow. Honoured by the self-brain provider (llama-server
    /// response_format json_schema = grammar-constrained decoding, SB bench: strict-valid 21.7 % -> 95 %); other providers ignore it. Null = free text.</summary>
    public string? JsonSchema { get; init; }

    // Prompt text is not printed by ToString (logs must not carry private content by accident).
    public override string ToString() =>
        $"GatewayRequest {{ RequestId = {RequestId}, Messages = {Messages.Count}, MaxTokens = {MaxTokens}, Privacy = {Privacy}, Category = {Category}, Stream = {Stream}, Model = {Model ?? "(default)"} }}";
}

public sealed record GatewayResponse
{
    public required bool Success { get; init; }
    public required string ProviderId { get; init; }
    public string Model { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public int TokensIn { get; init; }
    public int TokensOut { get; init; }

    /// <summary>True when the provider reported no usage and the token counts are the gateway's estimate.</summary>
    public bool UsageEstimated { get; init; }

    public string? FinishReason { get; init; }
    public GatewayError? Error { get; init; }
    public long LatencyMs { get; init; }

    /// <summary>True when tokens were already delivered through OnToken before a failure (no fallback then:
    /// a second provider would repeat text the user already heard).</summary>
    public bool PartialOutputEmitted { get; init; }

    /// <summary>Cost booked in the ledger for this response (router only); null when unpriced or no ledger.</summary>
    public decimal? Cost { get; init; }

    /// <summary>Every attempt the router made or skipped for this request (router only).</summary>
    public IReadOnlyList<GatewayAttempt> Attempts { get; init; } = Array.Empty<GatewayAttempt>();

    public static GatewayResponse Fail(string providerId, GatewayError error, string model = "", long latencyMs = 0) =>
        new() { Success = false, ProviderId = providerId, Model = model, Error = error, LatencyMs = latencyMs };

    public override string ToString() =>
        $"GatewayResponse {{ Success = {Success}, ProviderId = {ProviderId}, Model = {Model}, TokensIn = {TokensIn}, TokensOut = {TokensOut}, Error = {Error?.Code.ToString() ?? "none"}, LatencyMs = {LatencyMs} }}";
}

/// <summary>One provider behind the gateway.</summary>
public interface IBrainProvider
{
    string Id { get; }
    BrainProviderKind Kind { get; }
    ProviderCapabilities Supports { get; }

    /// <summary>Base endpoint; the registry and router check it is loopback for <see cref="BrainProviderKind.Local"/>.</summary>
    Uri BaseUrl { get; }

    /// <summary>Never throws: every failure comes back as a typed <see cref="GatewayError"/>.</summary>
    Task<GatewayResponse> CompleteAsync(GatewayRequest request, CancellationToken ct = default);
}

/// <summary>Optional: a provider that can tell WITHOUT a call that its API key is not configured. The router then skips it (no attempt, no
/// latency; logged once per turn as gateway.skip reason=missing_key) instead of calling it only to get MissingKey back (tester PC 2026-12-13:
/// the local provider was "called" three times every turn for nothing).</summary>
public interface IProviderKeyState
{
    /// <summary>True when the provider needs a key and none is stored right now. Must be cheap and never throw.</summary>
    bool KeyMissing { get; }
}

/// <summary>One routing step, logged for every provider considered (called or skipped). Holds no prompt text and no secrets.
/// <see cref="Called"/> = the provider was actually invoked (G9 proof: Private requests have Called == false for every
/// external provider).</summary>
public sealed record GatewayAttempt(
    string RequestId,
    int Index,
    string ProviderId,
    BrainProviderKind? Kind,
    string? Model,
    bool Called,
    bool Success,
    GatewayErrorCode? ErrorCode,
    string? ErrorMessage,
    int TokensIn,
    int TokensOut,
    bool UsageEstimated,
    decimal? Cost,
    long LatencyMs,
    GatewayPrivacy Privacy,
    GatewayTaskCategory Category,
    DateTimeOffset At)
{
    public bool IsExternal => Kind is not null and not BrainProviderKind.Local;
}

public interface IGatewayAttemptSink
{
    void Record(GatewayAttempt attempt);
}
