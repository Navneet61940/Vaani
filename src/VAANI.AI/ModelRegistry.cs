using System.Diagnostics;

namespace VAANI.AI;

public sealed record ModelRouteEntry(
    ModelRole Role,
    string PreferredProvider,
    string ModelId,
    string FallbackProvider);

public sealed record BenchmarkResult(
    string ProviderName,
    string ModelId,
    bool Succeeded,
    long TtftMs,
    long TurnaroundMs,
    double TokensPerSecond,
    int CompletionTokens,
    string? Error,
    DateTimeOffset MeasuredAtUtc);

/// <summary>
/// Provider-independent Model Registry & Task Router across all 9 VAANI model roles.
/// </summary>
public sealed class ModelRegistry
{
    private readonly Dictionary<ModelRole, ModelRouteEntry> _routes = new()
    {
        [ModelRole.GeneralChat] = new(ModelRole.GeneralChat, "Local model", "qwen4-35b-a3b", "Ollama"),
        [ModelRole.Reasoning]   = new(ModelRole.Reasoning,   "Local model", "qwen4-35b-a3b", "Ollama"),
        [ModelRole.Coding]      = new(ModelRole.Coding,      "Local model", "qwen4-35b-a3b", "LM Studio"),
        [ModelRole.Vision]      = new(ModelRole.Vision,      "Local model", "qwen4-35b-a3b", "Ollama"),
        [ModelRole.Research]    = new(ModelRole.Research,    "Local model", "qwen4-35b-a3b", "Ollama"),
        [ModelRole.Embeddings]  = new(ModelRole.Embeddings,  "VAANI.Sidecar (Local)",      "local-tfidf-onnx", "SQLite BM25"),
        [ModelRole.Reranker]    = new(ModelRole.Reranker,    "VAANI.Sidecar (Local)",      "local-reranker", "SQLite BM25"),
        [ModelRole.Stt]         = new(ModelRole.Stt,         "VAANI.Sidecar (Local)",      "faster-whisper / vosk", "Windows Speech"),
        [ModelRole.Tts]         = new(ModelRole.Tts,         "VAANI.Voice (Native)",       "Windows SAPI / Piper", "Web Speech")
    };

    public IReadOnlyList<ModelRouteEntry> GetRoutes() => _routes.Values.ToList();

    public void SetRoute(ModelRole role, string preferredProvider, string modelId, string fallbackProvider)
    {
        _routes[role] = new ModelRouteEntry(role, preferredProvider, modelId, fallbackProvider);
    }

    public async Task<BenchmarkResult> BenchmarkProviderAsync(IRuntimeProvider provider, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        long? ttft = null;
        var resp = await provider.GenerateStreamAsync(
            new ChatCompletionRequest(
                Prompt: "Count from 1 to 10 separated by commas.",
                SystemPrompt: "Be concise.",
                TargetLanguage: "en",
                Role: ModelRole.GeneralChat,
                MaxTokens: 48,
                Temperature: 0.0),
            onToken: _ =>
            {
                ttft ??= sw.ElapsedMilliseconds;
                return Task.CompletedTask;
            },
            ct).ConfigureAwait(false);
        sw.Stop();

        if (!resp.Succeeded)
        {
            return new BenchmarkResult(provider.Name, resp.ModelId, false, -1, sw.ElapsedMilliseconds, 0, 0, resp.ErrorMessage, DateTimeOffset.UtcNow);
        }

        var turnaround = resp.Metrics?.TurnaroundMs ?? sw.ElapsedMilliseconds;
        var measuredTtft = resp.Metrics?.TtftMs ?? ttft ?? turnaround;
        var tokens = resp.Metrics?.CompletionTokens ?? Math.Max(1, resp.Content.Length / 4);
        var tokSec = resp.Metrics?.TokensPerSecond ?? Math.Round(tokens / Math.Max(0.05, turnaround / 1000.0), 1);

        return new BenchmarkResult(provider.Name, resp.ModelId, true, measuredTtft, turnaround, tokSec, tokens, null, DateTimeOffset.UtcNow);
    }
}
