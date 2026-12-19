using VAANI.Storage;
using Microsoft.Data.Sqlite;

namespace VAANI.Agents;

public sealed record LearningPath(
    string Id,
    string Topic,
    string Level,
    string Language,
    int MasteryPercent,
    int CompletedModules,
    int TotalModules,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Interactive Learning Mode persisted in SQLite: tracks structured learning paths,
/// mastery percentages, and active language (EN / HI / Hinglish).
/// </summary>
public sealed class LearningEngine
{
    private readonly string _cs;

    public LearningEngine(VaaniDatabase db) => _cs = db.ConnectionString;

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS learning_paths (
                id TEXT PRIMARY KEY,
                topic TEXT NOT NULL,
                level TEXT NOT NULL,
                language TEXT NOT NULL,
                mastery_percent INTEGER NOT NULL DEFAULT 0,
                completed_modules INTEGER NOT NULL DEFAULT 0,
                total_modules INTEGER NOT NULL DEFAULT 5,
                updated_at_utc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<LearningPath> CreatePathAsync(string topic, string level, string language, int totalModules = 5, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var path = new LearningPath(
            Guid.NewGuid().ToString("D"),
            topic.Trim(),
            string.IsNullOrWhiteSpace(level) ? "Beginner" : level.Trim(),
            string.IsNullOrWhiteSpace(language) ? "hinglish" : language.Trim(),
            0, 0, Math.Max(1, totalModules),
            DateTimeOffset.UtcNow);

        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO learning_paths (id, topic, level, language, mastery_percent, completed_modules, total_modules, updated_at_utc)
            VALUES ($id, $topic, $level, $lang, 0, 0, $total, $now);
            """;
        cmd.Parameters.AddWithValue("$id", path.Id);
        cmd.Parameters.AddWithValue("$topic", path.Topic);
        cmd.Parameters.AddWithValue("$level", path.Level);
        cmd.Parameters.AddWithValue("$lang", path.Language);
        cmd.Parameters.AddWithValue("$total", path.TotalModules);
        cmd.Parameters.AddWithValue("$now", path.UpdatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return path;
    }

    public async Task RecordQuizProgressAsync(string pathId, int quizScorePercent, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE learning_paths
            SET completed_modules = MIN(total_modules, completed_modules + 1),
                mastery_percent = MIN(100, MAX(mastery_percent, $score)),
                updated_at_utc = $now
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", pathId);
        cmd.Parameters.AddWithValue("$score", Math.Clamp(quizScorePercent, 0, 100));
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LearningPath>> ListPathsAsync(CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var list = new List<LearningPath>();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, topic, level, language, mastery_percent, completed_modules, total_modules, updated_at_utc FROM learning_paths ORDER BY updated_at_utc DESC;";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new LearningPath(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6), DateTimeOffset.Parse(reader.GetString(7))));
        }
        return list;
    }
}
