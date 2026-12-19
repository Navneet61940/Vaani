// Replaces the earlier prototype's IpcDispatcher.cs lines 387-399 (sidecar.embed).
// The Python sidecar is NOT ported. No native embedding engine exists yet, so the only implementation
// fails honestly with a typed exception. Nothing returns fake vectors.
namespace VAANI.App.Core;

public sealed record EmbeddingResult(float[] Vector, string Detail);

public interface IEmbeddingService
{
    /// <summary>Embeds text. Null text uses the legacy probe sentence.</summary>
    Task<EmbeddingResult> EmbedAsync(string? text, int dimensions = 64, CancellationToken ct = default);
}

public sealed class EmbeddingUnavailableException : Exception
{
    public EmbeddingUnavailableException(string message) : base(message) { }
}

public sealed class UnavailableEmbeddingService : IEmbeddingService
{
    public const string ProbeText = "VAANI local semantic embedding probe";

    public Task<EmbeddingResult> EmbedAsync(string? text, int dimensions = 64, CancellationToken ct = default)
        => throw new EmbeddingUnavailableException("native embedding engine is not installed");
}
