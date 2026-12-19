// Native port of legacy IpcDispatcher "learning.list" / "learning.create" / "learning.progress"
// Legacy source: the earlier prototype's IpcDispatcher.cs lines 1395-1431 (read-only reference).
// Typed requests/results over VAANI.Agents.LearningEngine; no JSON events.
//
// Behaviour fixes against the legacy handler (reported to Commander):
//  * legacy invented a quiz score of 80 when none was sent; here Score is required (0-100).
//  * legacy updated 0 rows silently for an unknown path id; here that is a typed NotFound error.
//  * legacy silently ignored an empty topic; here that is a typed InvalidRequest error.
using VAANI.Agents;

namespace VAANI.App.Interact;

public enum LearningErrorCode
{
    None,
    InvalidRequest,
    NotFound
}

public sealed record LearningCreateRequest(string Topic, string Level = "Beginner", string Language = "hinglish", int Modules = 5);

public sealed record LearningProgressRequest(string PathId, int Score);

public sealed record LearningListResult(IReadOnlyList<LearningPath> Paths);

public sealed record LearningResult(bool Succeeded, LearningErrorCode ErrorCode, string? Error, LearningPath? Path, IReadOnlyList<LearningPath> Paths);

public sealed class LearningService
{
    private readonly LearningEngine _engine;

    public LearningService(LearningEngine engine) => _engine = engine ?? throw new ArgumentNullException(nameof(engine));

    /// <summary>learning.list (legacy 1395-1401).</summary>
    public async Task<LearningListResult> ListAsync(CancellationToken ct = default)
        => new(await _engine.ListPathsAsync(ct).ConfigureAwait(false));

    /// <summary>learning.create (legacy 1403-1417). Legacy defaults: level Beginner, language hinglish, 5 modules.</summary>
    public async Task<LearningResult> CreateAsync(LearningCreateRequest request, CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Topic))
            return new(false, LearningErrorCode.InvalidRequest, "topic is required.", null, []);
        if (request.Modules < 1 || request.Modules > 100)
            return new(false, LearningErrorCode.InvalidRequest, "modules must be between 1 and 100.", null, []);

        var lang = NormalizeLanguage(request.Language);
        if (lang is null)
            return new(false, LearningErrorCode.InvalidRequest, $"Unsupported language '{request.Language}' (use en, hi or hinglish).", null, []);

        var path = await _engine.CreatePathAsync(request.Topic, request.Level, lang, request.Modules, ct).ConfigureAwait(false);
        var all = await _engine.ListPathsAsync(ct).ConfigureAwait(false);
        return new(true, LearningErrorCode.None, null, path, all);
    }

    /// <summary>learning.progress (legacy 1419-1431).</summary>
    public async Task<LearningResult> ProgressAsync(LearningProgressRequest request, CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.PathId))
            return new(false, LearningErrorCode.InvalidRequest, "path id is required.", null, []);
        if (request.Score < 0 || request.Score > 100)
            return new(false, LearningErrorCode.InvalidRequest, "score must be between 0 and 100.", null, []);

        var id = request.PathId.Trim();
        var before = await _engine.ListPathsAsync(ct).ConfigureAwait(false);
        if (!before.Any(p => p.Id == id))
            return new(false, LearningErrorCode.NotFound, $"Learning path '{id}' not found.", null, before);

        await _engine.RecordQuizProgressAsync(id, request.Score, ct).ConfigureAwait(false);
        var all = await _engine.ListPathsAsync(ct).ConfigureAwait(false);
        return new(true, LearningErrorCode.None, null, all.First(p => p.Id == id), all);
    }

    private static string? NormalizeLanguage(string? l) => (l ?? "hinglish").Trim().ToLowerInvariant() switch
    {
        "" or "hinglish" => "hinglish",
        "en" or "english" => "en",
        "hi" or "hindi" => "hi",
        _ => null
    };
}
