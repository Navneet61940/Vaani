using System.Text.Json;
using System.Text.RegularExpressions;
using VAANI.Core.Models;
using VAANI.Storage;
using VAANI.Storage.Text;
using Microsoft.Data.Sqlite;

namespace VAANI.Memory;

/// <summary>
/// Persistent SQLite memory store with explicit provenance tags.
/// Never silently promotes ai_inferred guesses to user_explicit facts.
/// </summary>
public sealed class MemoryService
{
    private readonly string _cs;

    public MemoryService(VaaniDatabase db) => _cs = db.ConnectionString;

    /// <summary>
    /// Wave 7 (EXD-09): applied to the key and the content of every note before it is written to vaani.db. The runtime sets it to
    /// VAANI.Security.SecretRedactor.Redact (this project does not reference VAANI.Security), so a key or password typed into a "remember" sentence is
    /// stored as "[redacted]", never in plain text. Null = nothing is changed (unit tests of the store itself).
    /// </summary>
    public Func<string, string>? Sanitizer { get; init; }

    private string Clean(string text) => Sanitizer is { } f ? f(text) : text;

    private static readonly Regex WordRegex = new(@"[\p{L}\p{M}\p{Nd}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<IReadOnlyList<MemoryItem>> ListAsync(string? query = null, CancellationToken ct = default)
    {
        var list = new List<MemoryItem>();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        // the query is applied in code (literal text + cross-script words), never as a SQL pattern: "%" and "_" are ordinary characters (EXD-08)
        cmd.CommandText = """
            SELECT id, key, content, layer, source, created_at_utc, updated_at_utc
            FROM memory_items
            ORDER BY updated_at_utc DESC;
            """;
        var q = query?.Trim();

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var queryWords = string.IsNullOrEmpty(q) ? null : Words(q);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var item = new MemoryItem(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                DateTimeOffset.Parse(reader.GetString(5)),
                DateTimeOffset.Parse(reader.GetString(6)));
            if (string.IsNullOrEmpty(q) || Matches(item, q, queryWords!)) list.Add(item);
        }

        return list;
    }

    /// <summary>
    /// A note matches when the query is a literal substring of its key, content or layer, OR every query word is found among the words of the
    /// note either exactly or as a spelling variant, including the same word in the other script (Devanagari vs Roman; the same phonetic keys the
    /// document search uses, VAANI.Storage.Text.PhoneticKey) (EXD-07).
    /// </summary>
    internal static bool Matches(MemoryItem item, string query, IReadOnlyList<string> queryWords)
    {
        // key and content are text the person wrote (literal substring). The layer is an internal category name ("user_preference"): it matches by its
        // whole name or one of its "_" parts, never by a stray character such as "_" (EXD-08).
        if (item.Key.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Content.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.Layer.Equals(query, StringComparison.OrdinalIgnoreCase)
            || item.Layer.Split('_', StringSplitOptions.RemoveEmptyEntries).Any(part => part.Equals(query, StringComparison.OrdinalIgnoreCase))) return true;
        if (queryWords.Count == 0) return false;
        var noteWords = Words(item.Key + " " + item.Content);
        foreach (var qw in queryWords)
            if (!noteWords.Any(nw => string.Equals(nw, qw, StringComparison.Ordinal) || PhoneticKey.AreVariants(qw, nw))) return false;
        return true;
    }

    private static List<string> Words(string text) =>
        WordRegex.Matches(text).Select(m => m.Value.ToLowerInvariant()).Where(w => w.Length >= 2).Distinct(StringComparer.Ordinal).ToList();

    public async Task<MemoryItem> AddAsync(
        string key,
        string content,
        string layer,
        MemorySource source,
        CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var item = new MemoryItem(
            Guid.NewGuid().ToString("D"),
            Clean(key.Trim()),
            Clean(content.Trim()),
            string.IsNullOrWhiteSpace(layer) ? "user_preference" : layer.Trim(),
            MemorySourceNames.ToWire(source),
            now,
            now);

        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO memory_items (id, key, content, layer, source, created_at_utc, updated_at_utc)
            VALUES ($id, $key, $content, $layer, $source, $created, $updated);
            """;
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$key", item.Key);
        cmd.Parameters.AddWithValue("$content", item.Content);
        cmd.Parameters.AddWithValue("$layer", item.Layer);
        cmd.Parameters.AddWithValue("$source", item.Source);
        cmd.Parameters.AddWithValue("$created", item.CreatedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$updated", item.UpdatedAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        return item;
    }

    public async Task<MemoryItem?> UpdateAsync(
        string id,
        string key,
        string content,
        string layer,
        CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE memory_items
            SET key = $key, content = $content, layer = $layer, updated_at_utc = $updated
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$key", Clean(key.Trim()));
        cmd.Parameters.AddWithValue("$content", Clean(content.Trim()));
        cmd.Parameters.AddWithValue("$layer", string.IsNullOrWhiteSpace(layer) ? "user_preference" : layer.Trim());
        cmd.Parameters.AddWithValue("$updated", now.ToString("O"));
        var rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (rows == 0) return null;

        var all = await ListAsync(null, ct).ConfigureAwait(false);
        return all.FirstOrDefault(m => m.Id == id);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM memory_items WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<string> ExportJsonAsync(CancellationToken ct = default)
    {
        var items = await ListAsync(null, ct).ConfigureAwait(false);
        return JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Restores memory items from JSON backup while strictly preserving provenance tags.
    /// Never promotes ai_inferred items to user_explicit.
    /// </summary>
    public async Task<int> ImportJsonAsync(string json, CancellationToken ct = default)
    {
        var incoming = JsonSerializer.Deserialize<List<MemoryItem>>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        if (incoming is null || incoming.Count == 0) return 0;

        var existing = await ListAsync(null, ct).ConfigureAwait(false);
        var seen = new HashSet<string>(
            existing.Select(x => $"{x.Key}||{x.Content}"),
            StringComparer.OrdinalIgnoreCase);

        var imported = 0;
        foreach (var item in incoming)
        {
            if (string.IsNullOrWhiteSpace(item.Key) || string.IsNullOrWhiteSpace(item.Content)) continue;
            var sig = $"{item.Key.Trim()}||{item.Content.Trim()}";
            if (!seen.Add(sig)) continue;

            var parsedSource = MemorySourceNames.Parse(item.Source);
            await AddAsync(item.Key, item.Content, item.Layer, parsedSource, ct).ConfigureAwait(false);
            imported++;
        }

        return imported;
    }
}
