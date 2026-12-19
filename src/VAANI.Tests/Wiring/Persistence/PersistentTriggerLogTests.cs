// W4Aa: persistent, append-only trigger log (G12) + the engine's refuse-to-act behaviour on a failing database.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Storage;
using VAANI.Wiring.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Wiring.Persistence;

public class PersistentTriggerLogTests
{
    private static TriggerLogEntry Entry(DateTimeOffset at, TurnKind k = TurnKind.Act, string words = "open notepad", string why = "the user asked", string sum = "act window_state notepad") =>
        new(at, k, new Trigger(TriggerSource.UserWords, words), why, sum);

    [Fact]
    public async Task Rows_carry_turn_id_and_survive_a_restart()
    {
        using var t = new W4aTemp();
        var path = t.Path_("vaani.db");
        var at = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
        var db = await W4aKit.NewDbAsync(path);
        var log = new PersistentTriggerLog(db);
        using (log.BeginTurn("turn-1")) log.Record(Entry(at));
        using (log.BeginTurn("turn-2")) { log.Record(Entry(at.AddMinutes(1), TurnKind.Work, "kal ka report banao", "user asked for a report", "work research/large: report")); log.Record(Entry(at.AddMinutes(2), TurnKind.Remember, "मेरा नाम राहुल है", "user asked to remember", "remember [name] Rahul")); }
        Assert.Equal(3, log.Count());

        SqliteConnection.ClearAllPools();
        var log2 = new PersistentTriggerLog(await W4aKit.NewDbAsync(path)); // reopened = restart
        Assert.Equal(3, log2.Count());
        var t2 = log2.ReadByTurn("turn-2");
        Assert.Equal(2, t2.Count);
        Assert.All(t2, r => { Assert.Equal("turn-2", r.TurnId); Assert.False(string.IsNullOrWhiteSpace(r.Entry.Why)); Assert.False(string.IsNullOrWhiteSpace(r.Entry.Summary)); Assert.False(string.IsNullOrWhiteSpace(r.Entry.Trigger.Value)); });
        Assert.Equal("मेरा नाम राहुल है", t2[1].Entry.Trigger.Value); // Devanagari round trip
        Assert.Equal("kal ka report banao", t2[0].Entry.Trigger.Value); // Hinglish
        Assert.Equal(TurnKind.Remember, t2[1].Entry.Kind);
        var range = log2.ReadRange(at.AddSeconds(30), at.AddMinutes(2));
        Assert.Single(range);
        Assert.Equal(TurnKind.Work, range[0].Entry.Kind);
        Assert.Equal(at, log2.ReadByTurn("turn-1")[0].Entry.At);
    }

    [Fact]
    public async Task Record_without_a_turn_or_with_empty_fields_throws()
    {
        using var t = new W4aTemp();
        var log = new PersistentTriggerLog(await W4aKit.NewDbAsync(t.Path_("k.db")));
        var at = DateTimeOffset.UtcNow;
        Assert.Throws<TriggerLogWriteException>(() => log.Record(Entry(at)));           // no turn scope
        using (log.BeginTurn("x"))
        {
            Assert.Throws<TriggerLogWriteException>(() => log.Record(Entry(at, why: " ")));
            Assert.Throws<TriggerLogWriteException>(() => log.Record(Entry(at, words: "")));
            Assert.Throws<TriggerLogWriteException>(() => log.Record(Entry(at, sum: "")));
            Assert.Throws<TriggerLogWriteException>(() => log.Record(null!));
        }
        Assert.Equal(0, log.Count());
    }

    [Fact]
    public async Task Table_is_append_only_in_the_database_itself()
    {
        using var t = new W4aTemp();
        var db = await W4aKit.NewDbAsync(t.Path_("k.db"));
        var log = new PersistentTriggerLog(db);
        using (log.BeginTurn("a")) log.Record(Entry(DateTimeOffset.UtcNow));
        using var conn = new SqliteConnection(db.ConnectionString);
        conn.Open();
        foreach (var sql in new[] { "UPDATE trigger_log SET why='changed'", "DELETE FROM trigger_log" })
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            var ex = Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
            Assert.Contains("append-only", ex.Message);
        }
        Assert.Equal(1, log.Count());
    }

    [Fact]
    public async Task Failing_database_throws_and_the_engine_refuses_to_act_in_three_languages()
    {
        using var t = new W4aTemp();
        var db = await W4aKit.NewDbAsync(t.Path_("k.db"));
        var log = new PersistentTriggerLog(db);
        using (var conn = new SqliteConnection(db.ConnectionString))
        {
            conn.Open();
            using var drop = conn.CreateCommand();
            drop.CommandText = "DROP TRIGGER trigger_log_no_delete; DROP TABLE trigger_log;";
            drop.ExecuteNonQuery();
        }
        using (log.BeginTurn("t")) Assert.Throws<TriggerLogWriteException>(() => log.Record(Entry(DateTimeOffset.UtcNow)));

        foreach (var (lang, wire, text) in new[] { (LanguageCode.English, "english", "open notepad"), (LanguageCode.Hindi, "hindi", "नोटपैड खोलो"), (LanguageCode.Hinglish, "hinglish", "notepad kholo") })
        {
            var engine = new ConversationEngine(new ModelConversationPlanner((_, _) => Task.FromResult(
                global::VAANI.Tests.BrainConversation.W4aKitBridge.Act(wire, "window_state", "notepad"))), log);
            TurnResult r;
            using (log.BeginTurn("t-" + wire)) r = await engine.TurnAsync(text, ConversationContext.Empty);
            Assert.Equal(ConversationErrors.TriggerLogFailed, r.Error);
            Assert.Equal(TurnKind.Reply, r.Kind);   // the act is NOT returned
            Assert.Null(r.Action);
            Assert.True(r.Degraded);
        }
    }
}
