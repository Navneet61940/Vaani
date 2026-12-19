using System.Security.Cryptography;
using System.Text;
using VAANI.Core.Models;
using Microsoft.Data.Sqlite;

namespace VAANI.Security;

public sealed record AuditLogEntry(
    long Id,
    string TimestampUtc,
    string Actor,
    string Action,
    string PermissionTier,
    string Outcome,
    string Detail,
    string PrevHash,
    string EntryHash);

public sealed record AuditSnapshot(
    bool ChainIntact,
    int TotalEntries,
    IReadOnlyList<AuditLogEntry> Entries);

/// <summary>
/// Tamper-evident SHA-256 hash-chained SQLite audit log.
/// </summary>
public sealed class AuditLogService
{
    private const string GenesisHash = "0000000000000000000000000000000000000000000000000000000000000000";
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public AuditLogService(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<AuditLogEntry> RecordAsync(
        string actor,
        string action,
        PermissionTier tier,
        string outcome,
        string detail,
        CancellationToken ct = default)
    {
        // Wave 7 (EXB-23 / SEC-14): a key, token or password in the detail text never reaches vaani.db. The hash chain covers the
        // redacted text, i.e. exactly what is stored, so verification stays intact. Actor / action / outcome are fixed vocabulary.
        detail = SecretRedactor.Redact(detail);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            var prevHash = GenesisHash;
            await using (var lastCmd = conn.CreateCommand())
            {
                lastCmd.CommandText = "SELECT entry_hash FROM audit_logs ORDER BY id DESC LIMIT 1;";
                var scalar = await lastCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (scalar is string s && !string.IsNullOrEmpty(s))
                {
                    prevHash = s;
                }
            }

            var ts = DateTimeOffset.UtcNow.ToString("O");
            var tierName = tier.ToString();
            var entryHash = ComputeHash(prevHash, ts, actor, action, tierName, outcome, detail);

            await using var ins = conn.CreateCommand();
            ins.CommandText = """
                INSERT INTO audit_logs (timestamp_utc, actor, action, permission_tier, outcome, detail, prev_hash, entry_hash)
                VALUES ($ts, $actor, $action, $tier, $outcome, $detail, $prev, $hash);
                SELECT last_insert_rowid();
                """;
            ins.Parameters.AddWithValue("$ts", ts);
            ins.Parameters.AddWithValue("$actor", actor);
            ins.Parameters.AddWithValue("$action", action);
            ins.Parameters.AddWithValue("$tier", tierName);
            ins.Parameters.AddWithValue("$outcome", outcome);
            ins.Parameters.AddWithValue("$detail", detail);
            ins.Parameters.AddWithValue("$prev", prevHash);
            ins.Parameters.AddWithValue("$hash", entryHash);

            var id = (long)(await ins.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
            return new AuditLogEntry(id, ts, actor, action, tierName, outcome, detail, prevHash, entryHash);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Read only: the entries written on or after <paramref name="sinceUtc"/>, newest first (the work-history window). Never changes or removes
    /// an entry, so the hash chain is untouched. Timestamps are ISO-8601 UTC text, so the comparison is a plain string compare.</summary>
    public async Task<IReadOnlyList<AuditLogEntry>> ListSinceAsync(DateTimeOffset sinceUtc, int limit = 5000, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, actor, action, permission_tier, outcome, detail, prev_hash, entry_hash
            FROM audit_logs WHERE timestamp_utc >= $since ORDER BY id DESC LIMIT $n;
            """;
        cmd.Parameters.AddWithValue("$since", sinceUtc.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$n", Math.Clamp(limit, 1, 20000));
        var rows = new List<AuditLogEntry>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            rows.Add(new AuditLogEntry(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8)));
        return rows;
    }

    public async Task<AuditSnapshot> GetSnapshotAsync(int limit = 25, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var allRows = new List<AuditLogEntry>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id, timestamp_utc, actor, action, permission_tier, outcome, detail, prev_hash, entry_hash
                FROM audit_logs
                ORDER BY id ASC;
                """;
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                allRows.Add(new AuditLogEntry(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    reader.GetString(8)));
            }
        }

        var intact = VerifyEntries(allRows);
        var recent = allRows.OrderByDescending(e => e.Id).Take(Math.Max(1, limit)).ToList();
        return new AuditSnapshot(intact, allRows.Count, recent);
    }

    private static bool VerifyEntries(IReadOnlyList<AuditLogEntry> orderedAscending)
    {
        var expectedPrev = GenesisHash;
        foreach (var entry in orderedAscending)
        {
            if (!string.Equals(entry.PrevHash, expectedPrev, StringComparison.Ordinal))
            {
                return false;
            }

            var recomputed = ComputeHash(
                entry.PrevHash,
                entry.TimestampUtc,
                entry.Actor,
                entry.Action,
                entry.PermissionTier,
                entry.Outcome,
                entry.Detail);

            if (!string.Equals(entry.EntryHash, recomputed, StringComparison.Ordinal))
            {
                return false;
            }

            expectedPrev = entry.EntryHash;
        }

        return true;
    }

    public static string ComputeHash(
        string prevHash,
        string timestampUtc,
        string actor,
        string action,
        string permissionTier,
        string outcome,
        string detail)
    {
        var payload = $"{prevHash}|{timestampUtc}|{actor}|{action}|{permissionTier}|{outcome}|{detail}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
