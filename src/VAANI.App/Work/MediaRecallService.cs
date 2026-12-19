// Port of legacy media.recall
//   the earlier prototype's IpcDispatcher.cs lines 774-781
// Legacy: RecallMediaKnowledgeAsync(query, 6) on MultimodalMediaUnderstandingService (VAANI.Vision): media_memory
// items + RAG hits. Typed here; read-only (Level1Read), so no destructive screening is applied to a search query.
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Vision;

namespace VAANI.App.Work;

public interface IMediaRecallBackend
{
    Task<MediaKnowledgeRecallResult> RecallAsync(string query, int limit, CancellationToken ct);
}

public sealed class VisionMediaRecallBackend : IMediaRecallBackend
{
    private readonly MultimodalMediaUnderstandingService _media;
    public VisionMediaRecallBackend(MultimodalMediaUnderstandingService media) => _media = media;
    public Task<MediaKnowledgeRecallResult> RecallAsync(string query, int limit, CancellationToken ct)
        => _media.RecallMediaKnowledgeAsync(query, limit, ct);
}

public sealed record MediaRecallOutcome(
    bool Succeeded,
    GuardedRefusalKind Refusal,
    string Query,
    MediaKnowledgeRecallResult? Recall,
    string Detail);

public sealed class MediaRecallService
{
    public const int DefaultLimit = 6; // legacy line 778
    private readonly IMediaRecallBackend _backend;
    private readonly PermissionManager _permissions;

    public MediaRecallService(IMediaRecallBackend backend, PermissionManager permissions)
    {
        _backend = backend;
        _permissions = permissions;
    }

    public async Task<MediaRecallOutcome> RecallAsync(string query, int limit = DefaultLimit, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new(false, GuardedRefusalKind.InvalidInput, query ?? "", null, "Recall query is empty.");

        var d = _permissions.Authorize("media-recall", "Recall media knowledge", PermissionTier.Level1Read);
        if (!d.Allowed)
            return new(false, GuardedRefusalKind.PermissionDenied, query, null, d.Reason);

        try
        {
            var r = await _backend.RecallAsync(query, Math.Clamp(limit, 1, 50), ct).ConfigureAwait(false);
            return new(true, GuardedRefusalKind.None, query, r, $"{r.MemoryHits.Count} memory hit(s), {r.RagHits.Count} document hit(s).");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new(false, GuardedRefusalKind.BackendFailed, query, null, $"Media recall failed: {ex.Message}");
        }
    }
}
