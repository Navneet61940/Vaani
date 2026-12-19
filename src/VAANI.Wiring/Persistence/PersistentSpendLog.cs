// The cost ledger is in-memory, so a monthly cap would reset at every restart. This sink stores every CALLED + SUCCESSFUL gateway
// attempt (provider, tokens, no prompt text, no secrets) and replays the current month into a fresh CostLedger at start-up.
// A write failure never breaks a model call; it sets LastWriteError so the status ribbon can flag "spend log failed".
using VAANI.Brain.Gateway;
using VAANI.Storage;
using Microsoft.Data.Sqlite;

namespace VAANI.Wiring.Persistence;

public sealed class PersistentSpendLog : IGatewayAttemptSink
{
    private readonly string _cs;
    private volatile string? _lastError;

    public PersistentSpendLog(VaaniDatabase db)
    {
        ArgumentNullException.ThrowIfNull(db);
        _cs = db.ConnectionString;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS gateway_spend (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                request_id TEXT NOT NULL,
                provider_id TEXT NOT NULL,
                kind TEXT NOT NULL,
                model TEXT,
                tokens_in INTEGER NOT NULL,
                tokens_out INTEGER NOT NULL,
                estimated INTEGER NOT NULL,
                month TEXT NOT NULL,
                at_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_gateway_spend_month ON gateway_spend(month);
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Plain-words reason of the last failed write, or null.</summary>
    public string? LastWriteError => _lastError;

    public void Record(GatewayAttempt a)
    {
        if (!a.Called || !a.Success || a.Kind is null) return;
        try
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO gateway_spend (request_id, provider_id, kind, model, tokens_in, tokens_out, estimated, month, at_utc)
                VALUES ($r, $p, $k, $m, $ti, $to, $e, $mo, $at);
                """;
            cmd.Parameters.AddWithValue("$r", a.RequestId);
            cmd.Parameters.AddWithValue("$p", a.ProviderId);
            cmd.Parameters.AddWithValue("$k", a.Kind.Value.ToString());
            cmd.Parameters.AddWithValue("$m", (object?)a.Model ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ti", a.TokensIn);
            cmd.Parameters.AddWithValue("$to", a.TokensOut);
            cmd.Parameters.AddWithValue("$e", a.UsageEstimated ? 1 : 0);
            cmd.Parameters.AddWithValue("$mo", CostLedger.MonthKey(a.At));
            cmd.Parameters.AddWithValue("$at", a.At.UtcDateTime.ToString("O"));
            cmd.ExecuteNonQuery();
            _lastError = null;
        }
        catch (Exception ex)
        {
            _lastError = $"spend log write failed ({ex.GetType().Name})";
        }
    }

    /// <summary>Replays this month's stored calls into <paramref name="ledger"/> (cost is computed from the CURRENT prices).</summary>
    public int ReplayInto(CostLedger ledger, DateTimeOffset now)
    {
        var month = CostLedger.MonthKey(now);
        var n = 0;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT request_id, provider_id, kind, model, tokens_in, tokens_out, estimated FROM gateway_spend WHERE month = $m ORDER BY id;";
        cmd.Parameters.AddWithValue("$m", month);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!Enum.TryParse<BrainProviderKind>(r.GetString(2), out var kind)) continue;
            ledger.Record(r.GetString(0), r.GetString(1), kind, r.IsDBNull(3) ? null : r.GetString(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6) != 0);
            n++;
        }
        return n;
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_cs);
        conn.Open();
        return conn;
    }
}
