// Persistent, append-only trigger log (gate G12: every Act / Work / Remember row has trigger + why + summary + turn id).
// ITriggerLog over VaaniDatabase (SQLite). There is NO update or delete API, and SQLite triggers abort any UPDATE / DELETE on the table.
// Record() THROWS when the row cannot be written: the ConversationEngine then refuses to act (TurnResult.Error = trigger_log_failed).
// The turn id comes from the ambient turn scope (BeginTurn) because TriggerLogEntry has no turn id of its own; recording outside a scope throws.
using VAANI.Brain.Conversation;
using VAANI.Storage;
using Microsoft.Data.Sqlite;

namespace VAANI.Wiring.Persistence;

/// <summary>One stored row.</summary>
public sealed record TriggerLogRow(long Id, string TurnId, TriggerLogEntry Entry);

/// <summary>The runtime opens one scope per turn so rows carry the turn id.</summary>
public interface ITurnScopeSource
{
    IDisposable BeginTurn(string turnId);
}

public sealed class TriggerLogWriteException : Exception
{
    public TriggerLogWriteException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class PersistentTriggerLog : ITriggerLog, ITurnScopeSource
{
    private static readonly AsyncLocal<string?> CurrentTurn = new();
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
    private readonly string _cs;

    /// <summary>Creates the table (and the append-only guards) when missing. Throws if the database cannot be opened.</summary>
    public PersistentTriggerLog(VaaniDatabase db)
    {
        ArgumentNullException.ThrowIfNull(db);
        _cs = db.ConnectionString;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS trigger_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                turn_id TEXT NOT NULL,
                at_utc TEXT NOT NULL,
                kind TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                trigger_value TEXT NOT NULL,
                why TEXT NOT NULL,
                summary TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_trigger_log_turn ON trigger_log(turn_id);
            CREATE INDEX IF NOT EXISTS idx_trigger_log_at ON trigger_log(at_utc);
            CREATE TRIGGER IF NOT EXISTS trigger_log_no_update BEFORE UPDATE ON trigger_log
            BEGIN SELECT RAISE(ABORT, 'trigger_log is append-only'); END;
            CREATE TRIGGER IF NOT EXISTS trigger_log_no_delete BEFORE DELETE ON trigger_log
            BEGIN SELECT RAISE(ABORT, 'trigger_log is append-only'); END;
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Rows recorded on this async flow carry <paramref name="turnId"/>.</summary>
    public IDisposable BeginTurn(string turnId)
    {
        if (string.IsNullOrWhiteSpace(turnId)) throw new ArgumentException("turnId is required.", nameof(turnId));
        var previous = CurrentTurn.Value;
        CurrentTurn.Value = turnId;
        return new Scope(previous);
    }

    /// <summary>Appends one row. Throws <see cref="TriggerLogWriteException"/> on any failure (never silently drops a decision).</summary>
    public void Record(TriggerLogEntry entry)
    {
        if (entry is null) throw new TriggerLogWriteException("No entry to record.");
        var turn = CurrentTurn.Value;
        if (string.IsNullOrWhiteSpace(turn)) throw new TriggerLogWriteException("No turn is open; a decision cannot be recorded without its turn id.");
        if (string.IsNullOrWhiteSpace(entry.Trigger?.Value)) throw new TriggerLogWriteException("The trigger is empty; a decision needs the words or instruction it was based on.");
        if (string.IsNullOrWhiteSpace(entry.Why)) throw new TriggerLogWriteException("The reason (why) is empty.");
        if (string.IsNullOrWhiteSpace(entry.Summary)) throw new TriggerLogWriteException("The summary is empty.");
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO trigger_log (turn_id, at_utc, kind, trigger_source, trigger_value, why, summary)
                VALUES ($turn, $at, $kind, $src, $val, $why, $sum);
                """;
            cmd.Parameters.AddWithValue("$turn", turn);
            cmd.Parameters.AddWithValue("$at", entry.At.UtcDateTime.ToString(TimeFormat));
            cmd.Parameters.AddWithValue("$kind", entry.Kind.ToString());
            cmd.Parameters.AddWithValue("$src", entry.Trigger.Source.ToString());
            cmd.Parameters.AddWithValue("$val", VAANI.Security.SecretRedactor.Redact(entry.Trigger.Value));   // EXD-09 / Wave 7: no secret in vaani.db
            cmd.Parameters.AddWithValue("$why", VAANI.Security.SecretRedactor.Redact(entry.Why));
            cmd.Parameters.AddWithValue("$sum", VAANI.Security.SecretRedactor.Redact(entry.Summary));
            if (cmd.ExecuteNonQuery() != 1) throw new TriggerLogWriteException("The row was not stored.");
        }
        catch (TriggerLogWriteException) { throw; }
        catch (Exception ex)
        {
            throw new TriggerLogWriteException($"The trigger log could not be written ({ex.GetType().Name}).", ex);
        }
    }

    public IReadOnlyList<TriggerLogRow> ReadByTurn(string turnId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, turn_id, at_utc, kind, trigger_source, trigger_value, why, summary FROM trigger_log WHERE turn_id = $t ORDER BY id;";
        cmd.Parameters.AddWithValue("$t", turnId ?? "");
        return ReadAll(cmd);
    }

    /// <summary>Rows with from &lt;= at &lt; to (UTC), oldest first.</summary>
    public IReadOnlyList<TriggerLogRow> ReadRange(DateTimeOffset from, DateTimeOffset to)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, turn_id, at_utc, kind, trigger_source, trigger_value, why, summary FROM trigger_log WHERE at_utc >= $a AND at_utc < $b ORDER BY id;";
        cmd.Parameters.AddWithValue("$a", from.UtcDateTime.ToString(TimeFormat));
        cmd.Parameters.AddWithValue("$b", to.UtcDateTime.ToString(TimeFormat));
        return ReadAll(cmd);
    }

    public long Count()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM trigger_log;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_cs);
        conn.Open();
        return conn;
    }

    private static List<TriggerLogRow> ReadAll(SqliteCommand cmd)
    {
        var rows = new List<TriggerLogRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var at = DateTime.SpecifyKind(DateTime.ParseExact(r.GetString(2), TimeFormat, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);
            var kind = Enum.Parse<TurnKind>(r.GetString(3));
            var src = Enum.Parse<TriggerSource>(r.GetString(4));
            rows.Add(new TriggerLogRow(r.GetInt64(0), r.GetString(1),
                new TriggerLogEntry(new DateTimeOffset(at), kind, new Trigger(src, r.GetString(5)), r.GetString(6), r.GetString(7))));
        }
        return rows;
    }

    private sealed class Scope : IDisposable
    {
        private readonly string? _previous;
        private bool _done;
        public Scope(string? previous) => _previous = previous;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            CurrentTurn.Value = _previous;
        }
    }
}
