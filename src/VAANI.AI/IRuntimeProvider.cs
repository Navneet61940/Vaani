namespace VAANI.AI;

public enum ModelRole
{
    GeneralChat,
    Reasoning,
    Coding,
    Vision,
    Research,
    Embeddings,
    Reranker,
    Stt,
    Tts
}

public sealed record ChatTurn(string Role, string Content);

public sealed record ProviderHealthStatus(
    string Name,
    string ProviderKind,
    string Endpoint,
    bool IsReachable,
    long LatencyMs,
    string StatusDetail,
    string? ActiveModel = null);

public sealed record InferenceMetrics(
    long TtftMs,
    long TurnaroundMs,
    long QueueWaitMs,
    int CompletionTokens,
    int TotalTokens,
    double TokensPerSecond,
    string? FinishReason,
    string? TimingLabel);

public sealed record ChatCompletionRequest(
    string Prompt,
    string SystemPrompt,
    string TargetLanguage,
    ModelRole Role = ModelRole.GeneralChat,
    IReadOnlyList<ChatTurn>? History = null,
    int MaxTokens = 1024,
    double Temperature = 0.2);

public sealed record ChatCompletionResponse(
    bool Succeeded,
    string ProviderName,
    string ModelId,
    string Content,
    string? ErrorMessage,
    string? ErrorCode = null,
    InferenceMetrics? Metrics = null);

/// <summary>
/// Versioned provider-independent AI runtime contract (IRuntimeProvider v1.1).
/// </summary>
public interface IRuntimeProvider
{
    string ContractVersion => "1.1";
    string Name { get; }
    string ProviderKind { get; }
    string Endpoint { get; }

    Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default);
    Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest request, CancellationToken ct = default);

    Task<ChatCompletionResponse> GenerateStreamAsync(
        ChatCompletionRequest request,
        Func<string, Task> onToken,
        CancellationToken ct = default);
}
