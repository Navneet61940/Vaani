// Wave 7 (EXD-05): background work records survive a restart. Before this the executor kept them in memory only, so after a restart a job that was
// running when Vaani closed was simply gone ("Nothing is running right now") with no record that it had been interrupted.
// A record is written when an item is created and on every state change. At start the runtime calls MarkInterruptedAsync: every item that was still
// Queued or Running is closed as "Interrupted" (it is NEVER resumed silently). Text fields go through <see cref="Sanitizer"/> (secrets are redacted).
using Microsoft.Data.Sqlite;

namespace VAANI.Storage;

/// <summary>One persisted work item. <see cref="State"/> is the wire name of the executor state (Queued, Running, Done, Failed, Cancelled) or "Interrupted".</summary>
public sealed record WorkRecord(
    long Rowid, string RunId, string ItemId, string Title, string State, string Progress, string? Result, string Language,
    DateTimeOffset StartedUtc, DateTimeOffset? EndedUtc)
{
    public const string Interrupted = "Interrupted";
    public bool IsTerminal => State is "Done" or "Failed" or "Cancelled" or Interrupted;
}

public sealed class WorkRecordStore
{
    public const int MaxTextChars = 100_000;
    private readonly string _cs;
    private readonly SemaphoreSlim _init = new(1, 1);
    private bool _ready;

    public WorkRecordStore(VaaniDatabase db) => _cs = db.ConnectionString;

    /// <summary>Applied to title, progress sentence and result before they are written (the runtime sets VAANI.Security.SecretRedactor.Redact; this project does not reference it).</summary>
    public Func<string, string>? Sanitizer { get; init; }

    private string Clean(string? text)
    {
        var t = text ?? "";
        if (Sanitizer is { } f) t = f(t);
        return t.Length <= MaxTextChars ? t : t[..MaxTextChars];
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        if (_ready) return conn;
        await _init.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_ready)
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS work_records (
                        rowid_ INTEGER PRIMARY KEY AUTOINCREMENT,
                        run_id TEXT NOT NULL,
                        item_id TEXT NOT NULL,
                        title TEXT NOT NULL,
                        state TEXT NOT NULL,
                        progress TEXT NOT NULL,
                        result TEXT,
                        language TEXT NOT NULL,
                        started_utc TEXT NOT NULL,
                        ended_utc TEXT,
                        updated_utc TEXT NOT NULL,
                        UNIQUE (run_id, item_id)
                    );
                    """;
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                _ready = true;
            }
        }
        finally { _init.Release(); }
        return conn;
    }

    /// <summary>Inserts or updates the record of one item of one run.</summary>
    public async Task UpsertAsync(string runId, string itemId, string title, string state, string progress, string? result, string language,
        DateTimeOffset startedUtc, DateTimeOffset? endedUtc, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO work_records (run_id, item_id, title, state, progress, result, language, started_utc, ended_utc, updated_utc)
            VALUES ($run, $item, $title, $state, $progress, $result, $lang, $started, $ended, $now)
            ON CONFLICT (run_id, item_id) DO UPDATE SET
                title = excluded.title, state = excluded.state, progress = excluded.progress, result = excluded.result,
                ended_utc = excluded.ended_utc, updated_utc = excluded.updated_utc;
            """;
        cmd.Parameters.AddWithValue("$run", runId);
        cmd.Parameters.AddWithValue("$item", itemId);
        cmd.Parameters.AddWithValue("$title", Clean(title));
        cmd.Parameters.AddWithValue("$state", state);
        cmd.Parameters.AddWithValue("$progress", Clean(progress));
        cmd.Parameters.AddWithValue("$result", result is null ? DBNull.Value : Clean(result));
        cmd.Parameters.AddWithValue("$lang", language);
        cmd.Parameters.AddWithValue("$started", startedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$ended", endedUtc is null ? DBNull.Value : endedUtc.Value.ToString("O"));
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The most recent records, oldest first (so they list in the order the work was started).</summary>
    public async Task<IReadOnlyList<WorkRecord>> ListRecentAsync(int limit = 20, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT rowid_, run_id, item_id, title, state, progress, result, language, started_utc, ended_utc
            FROM work_records ORDER BY rowid_ DESC LIMIT $n;
            """;
        cmd.Parameters.AddWithValue("$n", Math.Clamp(limit, 1, 500));
        var list = new List<WorkRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new WorkRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6), r.GetString(7), DateTimeOffset.Parse(r.GetString(8)),
                r.IsDBNull(9) ? null : DateTimeOffset.Parse(r.GetString(9))));
        list.Reverse();
        return list;
    }

    /// <summary>Every record started on or after <paramref name="sinceUtc"/> (work history window), newest first. Read only.</summary>
    public async Task<IReadOnlyList<WorkRecord>> ListSinceAsync(DateTimeOffset sinceUtc, int limit = 1000, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT rowid_, run_id, item_id, title, state, progress, result, language, started_utc, ended_utc
            FROM work_records WHERE started_utc >= $since ORDER BY rowid_ DESC LIMIT $n;
            """;
        cmd.Parameters.AddWithValue("$since", sinceUtc.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$n", Math.Clamp(limit, 1, 5000));
        var list = new List<WorkRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new WorkRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6), r.GetString(7), DateTimeOffset.Parse(r.GetString(8)),
                r.IsDBNull(9) ? null : DateTimeOffset.Parse(r.GetString(9))));
        return list;
    }

    /// <summary>
    /// Closes every record of an EARLIER run that is still Queued or Running as <see cref="WorkRecord.Interrupted"/> (the process ended before the work did).
    /// Nothing is resumed. <paramref name="interruptedSentence"/> gives the sentence stored with the record, in that item's own language.
    /// Returns the records that were closed.
    /// </summary>
    public async Task<IReadOnlyList<WorkRecord>> MarkInterruptedAsync(string currentRunId, Func<string, string> interruptedSentence, CancellationToken ct = default)
    {
        var open = (await ListRecentAsync(500, ct).ConfigureAwait(false)).Where(w => !w.IsTerminal && w.RunId != currentRunId).ToList();
        var closed = new List<WorkRecord>();
        foreach (var w in open)
        {
            var sentence = interruptedSentence(w.Language);
            var ended = DateTimeOffset.UtcNow;
            await using var conn = await OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE work_records SET state = $s, progress = $p, ended_utc = $e, updated_utc = $e WHERE rowid_ = $id AND state IN ('Queued','Running');";
            cmd.Parameters.AddWithValue("$s", WorkRecord.Interrupted);
            cmd.Parameters.AddWithValue("$p", Clean(sentence));
            cmd.Parameters.AddWithValue("$e", ended.ToString("O"));
            cmd.Parameters.AddWithValue("$id", w.Rowid);
            if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0) closed.Add(w with { State = WorkRecord.Interrupted, Progress = sentence, EndedUtc = ended });
        }
        return closed;
    }
}
