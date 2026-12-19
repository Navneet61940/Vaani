using VAANI.Core.Models;
using Microsoft.Data.Sqlite;

namespace VAANI.Storage;

public sealed class ConversationRepository
{
    private readonly string _cs;

    public ConversationRepository(VaaniDatabase db) => _cs = db.ConnectionString;

    public async Task<Conversation> GetOrCreateActiveAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, title, created_at_utc, updated_at_utc FROM conversations ORDER BY updated_at_utc DESC LIMIT 1;";
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return new Conversation(
                    reader.GetString(0),
                    reader.GetString(1),
                    DateTimeOffset.Parse(reader.GetString(2)),
                    DateTimeOffset.Parse(reader.GetString(3)));
            }
        }

        return await CreateConversationAsync("Active Session", ct).ConfigureAwait(false);
    }

    public async Task<Conversation> CreateConversationAsync(string title, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var conv = new Conversation(Guid.NewGuid().ToString("D"), title, now, now);

        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO conversations (id, title, created_at_utc, updated_at_utc)
            VALUES ($id, $title, $created, $updated);
            """;
        cmd.Parameters.AddWithValue("$id", conv.Id);
        cmd.Parameters.AddWithValue("$title", conv.Title);
        cmd.Parameters.AddWithValue("$created", conv.CreatedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$updated", conv.UpdatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        return conv;
    }

    public async Task<ChatMessage> AppendMessageAsync(
        string conversationId,
        string role,
        string content,
        string detectedLanguage,
        string emotion = "neutral",
        CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var msg = new ChatMessage(Guid.NewGuid().ToString("D"), conversationId, role, content, detectedLanguage, emotion, now);

        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO messages (id, conversation_id, role, content, detected_language, emotion, created_at_utc)
            VALUES ($id, $conv, $role, $content, $lang, $emo, $created);
            UPDATE conversations SET updated_at_utc = $created WHERE id = $conv;
            """;
        cmd.Parameters.AddWithValue("$id", msg.Id);
        cmd.Parameters.AddWithValue("$conv", msg.ConversationId);
        cmd.Parameters.AddWithValue("$role", msg.Role);
        cmd.Parameters.AddWithValue("$content", msg.Content);
        cmd.Parameters.AddWithValue("$lang", msg.DetectedLanguage);
        cmd.Parameters.AddWithValue("$emo", msg.Emotion);
        cmd.Parameters.AddWithValue("$created", msg.CreatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        return msg;
    }

    public async Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(string conversationId, int limit = 100, CancellationToken ct = default)
    {
        var list = new List<ChatMessage>();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, conversation_id, role, content, detected_language, emotion, created_at_utc
            FROM messages
            WHERE conversation_id = $conv
            ORDER BY created_at_utc ASC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$conv", conversationId);
        cmd.Parameters.AddWithValue("$limit", limit);

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new ChatMessage(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                DateTimeOffset.Parse(reader.GetString(6))));
        }

        return list;
    }
}

public sealed class FocusTaskRepository
{
    private readonly string _cs;

    public FocusTaskRepository(VaaniDatabase db) => _cs = db.ConnectionString;

    public async Task<IReadOnlyList<FocusTask>> ListAsync(CancellationToken ct = default)
    {
        var list = new List<FocusTask>();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, title, is_done, created_at_utc FROM focus_tasks ORDER BY created_at_utc ASC;";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new FocusTask(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2) != 0,
                DateTimeOffset.Parse(reader.GetString(3))));
        }

        return list;
    }

    public async Task<FocusTask> AddAsync(string title, CancellationToken ct = default)
    {
        var task = new FocusTask(Guid.NewGuid().ToString("D"), title.Trim(), false, DateTimeOffset.UtcNow);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO focus_tasks (id, title, is_done, created_at_utc) VALUES ($id, $title, 0, $created);";
        cmd.Parameters.AddWithValue("$id", task.Id);
        cmd.Parameters.AddWithValue("$title", task.Title);
        cmd.Parameters.AddWithValue("$created", task.CreatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        return task;
    }

    public async Task ToggleAsync(string id, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE focus_tasks SET is_done = CASE WHEN is_done = 0 THEN 1 ELSE 0 END WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM focus_tasks WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

public sealed class SettingsRepository
{
    private readonly string _cs;

    public SettingsRepository(VaaniDatabase db) => _cs = db.ConnectionString;

    public async Task<Dictionary<string, string>> GetAllAsync(CancellationToken ct = default)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT key, value FROM settings;";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            dict[reader.GetString(0)] = reader.GetString(1);
        }

        return dict;
    }

    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings (key, value, updated_at_utc)
            VALUES ($k, $v, $now)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at_utc = excluded.updated_at_utc;
            """;
        cmd.Parameters.AddWithValue("$k", key.Trim());
        cmd.Parameters.AddWithValue("$v", value);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
