// Native port of legacy handlers "knowledge.index" and "knowledge.search".
// Legacy: the earlier prototype's IpcDispatcher.cs lines ~1314-1332
//   index: IndexApprovedFolderAsync(folder, 200); search: SearchAsync(query, 5).
// Native differences: typed requests/results; the legacy silently ignored empty input and
// reported "Indexed 0 files" for a missing folder - here those are explicit typed statuses.
using VAANI.Storage;

namespace VAANI.App.Interact;

/// <summary>MaxFiles null = every file of the folder (owner 2026-12-15: no cap).</summary>
public sealed record KnowledgeIndexRequest(string FolderPath, int? MaxFiles = null);

public enum KnowledgeStatus
{
    Ok,
    /// <summary>Folder path / query was empty or whitespace.</summary>
    EmptyInput,
    FolderNotFound,
    /// <summary>Index ran but found no supported, non-empty files.</summary>
    NothingIndexed,
    /// <summary>Search ran but the library has no match (also covers an empty index).</summary>
    NoResults,
    Failed,
    Cancelled
}

public sealed record KnowledgeIndexResult(
    KnowledgeStatus Status,
    string FolderPath,
    int FilesIndexed,
    int ChunksStored,
    string? ErrorMessage)
{
    public bool Succeeded => Status == KnowledgeStatus.Ok;
}

public sealed record KnowledgeSearchRequest(string Query, int TopK = 5);

public sealed record KnowledgeSearchResult(
    KnowledgeStatus Status,
    IReadOnlyList<KnowledgeSearchHit> Hits,
    string? ErrorMessage)
{
    public bool Succeeded => Status == KnowledgeStatus.Ok;
}

/// <summary>Search seam so ResearchService can be tested with fakes.</summary>
public interface IKnowledgeSearch
{
    Task<KnowledgeSearchResult> SearchAsync(KnowledgeSearchRequest request, CancellationToken ct = default);
}

public sealed class KnowledgeService : IKnowledgeSearch
{
    private readonly KnowledgeLibraryService _library;

    public KnowledgeService(KnowledgeLibraryService library)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
    }

    public async Task<KnowledgeIndexResult> IndexAsync(KnowledgeIndexRequest request, CancellationToken ct = default)
    {
        var folder = request?.FolderPath?.Trim();
        if (string.IsNullOrWhiteSpace(folder))
            return new KnowledgeIndexResult(KnowledgeStatus.EmptyInput, "", 0, 0, "No folder path was given.");
        if (!Directory.Exists(folder))
            return new KnowledgeIndexResult(KnowledgeStatus.FolderNotFound, folder, 0, 0, $"Folder not found: {folder}");

        try
        {
            var sum = await _library.IndexApprovedFolderAsync(folder, request!.MaxFiles is { } m ? Math.Max(1, m) : null, ct).ConfigureAwait(false);
            return sum.FilesIndexed == 0
                ? new KnowledgeIndexResult(KnowledgeStatus.NothingIndexed, folder, 0, 0, "No supported, non-empty files were found in the folder.")
                : new KnowledgeIndexResult(KnowledgeStatus.Ok, folder, sum.FilesIndexed, sum.ChunksStored, null);
        }
        catch (OperationCanceledException)
        {
            return new KnowledgeIndexResult(KnowledgeStatus.Cancelled, folder, 0, 0, "Indexing cancelled.");
        }
        catch (Exception ex)
        {
            return new KnowledgeIndexResult(KnowledgeStatus.Failed, folder, 0, 0, $"Indexing failed: {ex.Message}");
        }
    }

    public async Task<KnowledgeSearchResult> SearchAsync(KnowledgeSearchRequest request, CancellationToken ct = default)
    {
        var q = request?.Query?.Trim();
        if (string.IsNullOrWhiteSpace(q))
            return new KnowledgeSearchResult(KnowledgeStatus.EmptyInput, Array.Empty<KnowledgeSearchHit>(), "No query was given.");
        try
        {
            var hits = await _library.SearchAsync(q, request!.TopK, ct).ConfigureAwait(false);
            return hits.Count == 0
                ? new KnowledgeSearchResult(KnowledgeStatus.NoResults, hits, null)
                : new KnowledgeSearchResult(KnowledgeStatus.Ok, hits, null);
        }
        catch (OperationCanceledException)
        {
            return new KnowledgeSearchResult(KnowledgeStatus.Cancelled, Array.Empty<KnowledgeSearchHit>(), "Search cancelled.");
        }
        catch (Exception ex)
        {
            return new KnowledgeSearchResult(KnowledgeStatus.Failed, Array.Empty<KnowledgeSearchHit>(), $"Search failed: {ex.Message}");
        }
    }
}
