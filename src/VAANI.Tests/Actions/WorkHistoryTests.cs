// Owner 2026-12-18: all working history, remembered 10 days, found by keyword / title / type. Pure search tests + the handler on a REAL database.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Wiring.Actions;
using Xunit;

namespace VAANI.Tests.Actions;

public class WorkHistorySearchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static HistoryItem H(double daysAgo, string kind, string title, string state = "done", string? words = null) =>
        new(Now - TimeSpan.FromDays(daysAgo), kind, title, state, words, null, "t");

    private static readonly HistoryItem[] All =
    {
        H(0.2, "app", "YouTube par Kesariya gaana chalaya", words: "kesariya gaana chala do"),
        H(1.1, "work", "sales q4 analysis summary", "Done"),
        H(2, "file", "7 files sorted in Downloads", words: "downloads organize karo"),
        H(9.5, "code", "buggy_calc.py fixed", "finished"),
        H(10.5, "work", "old report from eleven days ago", "Done"),
        H(30, "system", "cpu check long ago"),
    };

    [Fact]
    public void Only_the_last_ten_days_are_remembered_whatever_days_is_asked()
    {
        var hits = WorkHistory.Search(All, null, null, 99, Now);
        Assert.Equal(4, hits.Count);
        Assert.DoesNotContain(hits, h => h.Title.Contains("eleven days"));
        Assert.DoesNotContain(hits, h => h.Title.Contains("long ago"));
        Assert.Single(WorkHistory.Search(All, null, null, 1, Now));            // days 1 = the last 24 hours only (the 1.1-day-old item is out)
        Assert.Equal(3, WorkHistory.Search(All, null, null, 2, Now).Count);   // days 2 = the last 48 hours (an item exactly 2 days old is still in)
    }

    [Fact]
    public void Keyword_title_and_type_find_the_item_newest_first()
    {
        Assert.Equal("sales q4 analysis summary", Assert.Single(WorkHistory.Search(All, "sales", null, 10, Now)).Title);
        Assert.Equal("YouTube par Kesariya gaana chalaya", Assert.Single(WorkHistory.Search(All, "kesariya", null, 10, Now)).Title);
        Assert.Equal("buggy_calc.py fixed", Assert.Single(WorkHistory.Search(All, null, "code", 10, Now)).Title);
        Assert.Equal(new[] { "app", "work", "file", "code" }, WorkHistory.Search(All, null, null, 10, Now).Select(h => h.Kind));
    }

    [Fact]
    public void More_matching_words_rank_higher_and_a_nonmatching_query_finds_nothing()
    {
        var hits = WorkHistory.Search(All, "sales analysis downloads", null, 10, Now);
        Assert.Equal("sales q4 analysis summary", hits[0].Title);   // two of three words
        Assert.Empty(WorkHistory.Search(All, "zebra", null, 10, Now));
    }

    [Fact]
    public void An_unknown_kind_word_is_a_keyword_never_silently_dropped()
    {
        Assert.Equal("YouTube par Kesariya gaana chalaya", Assert.Single(WorkHistory.Search(All, null, "gaana", 10, Now)).Title);
    }

    [Theory]
    [InlineData("organize_folder", "file")] [InlineData("repo_fix.end", "code")] [InlineData("system_status", "system")] [InlineData("os_do", "system")]
    [InlineData("open_website", "app")] [InlineData("web_search", "research")] [InlineData("settings_set", "settings")] [InlineData("something_new", "other")]
    public void Every_action_has_a_type(string action, string kind) => Assert.Equal(kind, WorkHistory.KindOf(action));

    [Fact]
    public void Audit_rows_become_history_with_the_persons_own_words_and_internal_steps_are_left_out()
    {
        AuditLogEntry E(string action, string outcome, string detail) => new(1, Now.ToString("O"), "a", action, "Level1Read", outcome, detail, "p", "h");
        var rows = new[]
        {
            E("organize_folder", "done", "who=shell-agent; what=organize_folder; why=x; trigger=typed user words \"D:\\x organize karo\"; confirmed: typed \"haan\"; result=done; what=put 7 loose files of D:\\x into sub-folders by type; the person said yes"),
            E("organize_folder", "authorized", "who=shell-agent; trigger=typed user words \"D:\\x organize karo\"; result=authorized; what=x"),
            E("organize_folder", "held_for_yes", "x"), E("agent.dispatch", "Completed", "Completed task in 7ms."), E("work.start", "started", "x"),
            E("repo_fix.read_file", "done", "x"), E("repo_fix.end", "finished", "who=repo-agent; trigger=the person's yes to the folder grant; result=finished; changed=1"),
            E("os_do", "refused_cannot", "who=os-atlas; trigger=typed user words \"disk clean karo\"; result=refused"),
        };
        var items = WorkHistory.FromAudit(rows).ToList();
        Assert.Equal(3, items.Count);
        var org = items.Single(i => i.Kind == "file");
        Assert.Equal(@"D:\x organize karo", org.Words);
        Assert.Contains("put 7 loose files", org.Detail);
        Assert.Contains(items, i => i.Kind == "code");
        Assert.Contains(items, i => i.State == "Refused");
    }
}

public sealed class WorkHistoryHandlerTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-hist-" + Guid.NewGuid().ToString("N")[..8]);
    private VaaniDatabase _db = null!;
    private WorkRecordStore _work = null!;
    private AuditLogService _audit = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _db = new VaaniDatabase(Path.Combine(_dir, "k.db"));
        await _db.InitializeAsync(default);
        _work = new WorkRecordStore(_db);
        _audit = new AuditLogService(_db.ConnectionString);
    }
    public Task DisposeAsync() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(_dir, true); } catch (Exception) { } return Task.CompletedTask; }

    private static ActionRequest Req(string? target = "", params (string, string)[] args) => new("work_history", target ?? "", args.ToDictionary(a => a.Item1, a => a.Item2));

    [Fact]
    public async Task Finds_recorded_work_and_acts_by_keyword_title_or_type_and_quotes_the_original_words()
    {
        await _work.UpsertAsync("run1", "w1", "sales q4 analysis summary", "Done", "finished", "saved", "hinglish", DateTimeOffset.UtcNow.AddHours(-30), DateTimeOffset.UtcNow.AddHours(-29));
        await _audit.RecordAsync("shell-agent", "organize_folder", PermissionTier.Level3Execute, "done",
            "who=shell-agent; what=organize_folder; why=x; trigger=typed user words \"downloads organize karo\"; result=done; what=put 7 loose files of Downloads into sub-folders by type");
        await _audit.RecordAsync("agent:coding", "agent.dispatch", PermissionTier.Level2Assist, "Completed", "Completed task in 5ms.");
        var h = new WorkHistoryHandler(_work, _audit);

        var bySales = await h.RunAsync(Req("sales"), false, LanguageCode.English, default);
        Assert.True(bySales.Succeeded);
        Assert.Contains("1 item(s)", bySales.Spoken); Assert.Contains("sales q4 analysis summary", bySales.Spoken); Assert.Contains("[work]", bySales.Spoken);

        var byType = await h.RunAsync(Req("", ("kind", "file")), false, LanguageCode.English, default);
        Assert.Contains("[file]", byType.Spoken);
        Assert.Contains("Your words then were: \"downloads organize karo\"", byType.Spoken); Assert.Contains("Shall I do that again?", byType.Spoken);

        var all = await h.RunAsync(Req(""), false, LanguageCode.Hinglish, default);
        Assert.Contains("2 item", all.Spoken); Assert.DoesNotContain("agent.dispatch", all.Spoken);
        Assert.Contains("Pichhle 10 dinon mein", all.Spoken);
    }

    [Fact]
    public async Task Nothing_found_is_said_honestly_and_a_missing_store_is_not_connected()
    {
        var none = await new WorkHistoryHandler(_work, _audit).RunAsync(Req("zebra"), false, LanguageCode.English, default);
        Assert.True(none.Succeeded); Assert.Contains("found nothing", none.Spoken); Assert.Contains("10 days", none.Spoken);
        Assert.False((await new WorkHistoryHandler(null, null).RunAsync(Req(""), false, LanguageCode.English, default)).Succeeded);
    }

    [Fact]
    public void It_is_a_level1_read_only_catalogue_entry_that_never_asks()
    {
        var spec = ActionCatalog.Find("work_history")!;
        Assert.Equal(PermissionTier.Level1Read, spec.Tier);
        Assert.Equal(spec.Tier, new WorkHistoryHandler(null, null).Tier);
        Assert.False(spec.ConfirmsFirst);
    }

    [Fact]
    public async Task Reading_history_changes_no_row_and_the_audit_chain_stays_intact()
    {
        await _audit.RecordAsync("a", "organize_folder", PermissionTier.Level1Read, "done", "x");
        var before = await _audit.GetSnapshotAsync(10);
        await new WorkHistoryHandler(_work, _audit).RunAsync(Req(""), false, LanguageCode.English, default);
        var after = await _audit.GetSnapshotAsync(10);
        Assert.Equal(before.TotalEntries, after.TotalEntries);
        Assert.True(after.ChainIntact);
    }
}
