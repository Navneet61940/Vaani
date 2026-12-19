// The rolling JSON-lines writer: line shape, rolling, retention, thread safety, never throws, redaction before the file, turn.summary numbers, support gating.
using System.Text.Json;
using VAANI.Diagnostics;
using Xunit;

namespace VAANI.Tests.Diagnostics;

[Collection(DiagnosticsGlobalCollection.Name)]
public class RollingJsonLogWriterTests
{
    private static async Task<List<JsonElement>> Written(RollingJsonLogWriter w, string dir)
    {
        await w.FlushAsync(TimeSpan.FromSeconds(10));
        return LogFiles.Lines(dir).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
    }

    [Fact]
    public async Task A_line_is_json_with_utc_local_level_event_pid_thread_and_fields()
    {
        using var t = new TempDir(); using var w = new RollingJsonLogWriter(t.Path);
        w.Write(KLogLevel.Warn, "stt.call", new { model = "ggml-small.bin", audio_s = 3.4, transcribe_ms = 2100 });
        var lines = await Written(w, t.Path);
        var l = Assert.Single(lines);
        Assert.Equal("warn", l.GetProperty("lvl").GetString());
        Assert.Equal("stt.call", l.GetProperty("ev").GetString());
        Assert.EndsWith("Z", l.GetProperty("t").GetString());
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}[+-]\d\d:\d\d$", l.GetProperty("lt").GetString());
        Assert.Equal(Environment.ProcessId, l.GetProperty("pid").GetInt32());
        Assert.True(l.GetProperty("th").GetInt32() > 0);
        Assert.Equal("ggml-small.bin", l.GetProperty("f").GetProperty("model").GetString());
        Assert.Equal(2100, l.GetProperty("f").GetProperty("transcribe_ms").GetInt32());
        Assert.False(l.TryGetProperty("turn", out _));
    }

    [Fact]
    public async Task The_file_name_follows_the_documented_pattern_and_the_level_filter_works()
    {
        using var t = new TempDir(); using var w = new RollingJsonLogWriter(t.Path) { MinLevel = KLogLevel.Warn };
        w.Write(KLogLevel.Info, "dropped.by.level"); w.Write(KLogLevel.Error, "kept");
        var lines = await Written(w, t.Path);
        Assert.Equal("kept", Assert.Single(lines).GetProperty("ev").GetString());
        Assert.Matches(@"^vaani-\d{8}-\d{6}-\d+\.jsonl$", Path.GetFileName(w.CurrentFile!));
        Assert.False(w.IsEnabled(KLogLevel.Info)); Assert.True(w.IsEnabled(KLogLevel.Warn));
    }

    [Fact]
    public async Task An_exception_is_written_with_type_redacted_message_hresult_and_stack()
    {
        using var t = new TempDir(); using var w = new RollingJsonLogWriter(t.Path);
        Exception? ex = null;
        try { throw new InvalidOperationException("failed with " + Sentinels.BearerKey); } catch (Exception e) { ex = e; }
        w.Write(KLogLevel.Error, "x.failed", null, ex);
        var l = Assert.Single(await Written(w, t.Path));
        var err = l.GetProperty("err");
        Assert.Equal("System.InvalidOperationException", err.GetProperty("type").GetString());
        Assert.StartsWith("0x", err.GetProperty("hresult").GetString());
        Assert.Contains("redacted", err.GetProperty("msg").GetString());
        Assert.DoesNotContain("SENTINEL", err.GetProperty("msg").GetString());
        Assert.False(string.IsNullOrEmpty(err.GetProperty("stack").GetString()));
    }

    [Fact]
    public async Task No_sentinel_secret_ever_reaches_a_log_file_whatever_field_carries_it()
    {
        using var t = new TempDir(); using var w = new RollingJsonLogWriter(t.Path);
        w.Write(KLogLevel.Info, "a.b " + Sentinels.Jwt, new
        {
            message = "headers " + Sentinels.CfAuthorization + " and " + Sentinels.CfAccessToken,
            token = Sentinels.Jwt, cookie = Sentinels.CfAuthorization, apiKey = Sentinels.ApiKey, password = "x",
            nested = new { note = Sentinels.BearerKey, mail = Sentinels.Email, list = new[] { Sentinels.Jwt, "fine" } },
            tokens_in = 12,
        });
        w.Write(KLogLevel.Error, "b.c", new { raw = "plain " + Sentinels.PlainPassword }, new Exception("boom " + Sentinels.Jwt));
        await w.FlushAsync();
        var text = LogFiles.AllText(t.Path);
        foreach (var f in Sentinels.Fragments) Assert.DoesNotContain(f, text);
        Assert.Empty(LogRedaction.Scan(text));
        var l = JsonDocument.Parse(LogFiles.Lines(t.Path)[0]).RootElement.GetProperty("f");
        Assert.Equal("<set>", l.GetProperty("token").GetString());          // a secret-named field is shown as <set> whatever it holds
        Assert.Equal("<set>", l.GetProperty("cookie").GetString());
        Assert.Equal("<set>", l.GetProperty("apiKey").GetString());
        Assert.Equal(12, l.GetProperty("tokens_in").GetInt32());            // negative: tokens_in is not a secret name
    }

    [Fact]
    public async Task A_secret_named_field_with_an_empty_value_is_shown_as_empty()
    {
        using var t = new TempDir(); using var w = new RollingJsonLogWriter(t.Path);
        w.Write(KLogLevel.Info, "settings.changed", new { name = "hosting.token", model_key = "", other = "plain" });
        var f = (await Written(w, t.Path))[0].GetProperty("f");
        Assert.Equal("<empty>", f.GetProperty("model_key").GetString());
        Assert.Equal("plain", f.GetProperty("other").GetString());
    }

    [Fact]
    public async Task The_file_rolls_at_the_size_limit_and_keeps_at_most_max_files()
    {
        using var t = new TempDir();
        var clock = new SettableClock(DateTimeOffset.UtcNow);
        using var w = new RollingJsonLogWriter(t.Path, new RollingLogOptions { MaxFileBytes = 2000, MaxFiles = 3, Time = clock });
        for (var i = 0; i < 60; i++) { w.Write(KLogLevel.Info, "fill.line", new { i, pad = new string('x', 120) }); if (i % 5 == 0) { clock.Advance(TimeSpan.FromSeconds(1)); await w.FlushAsync(); } }
        await w.FlushAsync();
        var files = new DirectoryInfo(t.Path).GetFiles("vaani-*.jsonl");
        Assert.True(files.Length <= 3, "files: " + files.Length);
        Assert.True(files.Length >= 2);
        Assert.All(files, f => Assert.True(f.Length <= 2000 + 400, f.Name + " " + f.Length));
    }

    [Fact]
    public async Task Files_older_than_the_retention_are_deleted_when_the_writer_rolls()
    {
        using var t = new TempDir();
        var old = t.File("vaani-20200101-000000-1.jsonl"); File.WriteAllText(old, "{}\n"); File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));
        var recent = t.File("vaani-20260101-000000-1.jsonl"); File.WriteAllText(recent, "{}\n"); File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddDays(-3));
        var foreign = t.File("notes.txt"); File.WriteAllText(foreign, "keep me"); File.SetLastWriteTimeUtc(foreign, DateTime.UtcNow.AddDays(-90));
        using var w = new RollingJsonLogWriter(t.Path);
        w.Write(KLogLevel.Info, "first"); await w.FlushAsync();
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(foreign));   // only vaani-*.jsonl files are ever deleted
    }

    [Fact]
    public async Task Many_threads_write_without_loss_corruption_or_blocking()
    {
        using var t = new TempDir(); using var w = new RollingJsonLogWriter(t.Path);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(th => Task.Run(() => { for (var i = 0; i < 250; i++) w.Write(KLogLevel.Info, "t.line", new { th, i }); })));
        Assert.True(sw.ElapsedMilliseconds < 5000, "callers were blocked: " + sw.ElapsedMilliseconds + " ms");
        var lines = await Written(w, t.Path);
        Assert.Equal(2000, lines.Count);   // every line is complete valid JSON
        Assert.Equal(2000, lines.Select(l => (l.GetProperty("f").GetProperty("th").GetInt32(), l.GetProperty("f").GetProperty("i").GetInt32())).Distinct().Count());
    }

    [Fact]
    public async Task A_full_queue_drops_the_oldest_lines_counts_them_and_says_so_in_the_log()
    {
        using var t = new TempDir();
        using var w = new RollingJsonLogWriter(t.Path, new RollingLogOptions { ChannelCapacity = 16 });
        for (var i = 0; i < 5000; i++) w.Write(KLogLevel.Info, "burst", new { i });
        await w.FlushAsync(TimeSpan.FromSeconds(10));
        var lines = LogFiles.Lines(t.Path);
        if (w.DroppedCount > 0) Assert.Contains(lines, l => l.Contains("\"log.dropped\""));
        Assert.True(lines.Count + w.DroppedCount >= 5000 - 1, $"written {lines.Count} dropped {w.DroppedCount}");
    }

    [Fact]
    public void Logging_never_throws_even_for_a_folder_that_cannot_exist_or_a_bad_object()
    {
        var bad = Path.Combine(Path.GetTempPath(), "vaani-diag-nul-" + Guid.NewGuid().ToString("N"), "a\0b");
        using var w = new RollingJsonLogWriter(bad);
        var ex = Record.Exception(() => { w.Write(KLogLevel.Info, "x", new { a = 1 }); w.WriteSupportText("y", null, new Dictionary<string, string> { ["a"] = "b" }); });
        Assert.Null(ex);
        var cyclic = new Dictionary<string, object?>(); cyclic["self"] = cyclic;
        Assert.Null(Record.Exception(() => w.Write(KLogLevel.Info, "cyclic", cyclic)));
        Assert.Null(Record.Exception(() => w.Write(KLogLevel.Info, null!, null)));
        Assert.Null(Record.Exception(() => w.BeginTurn("voice").Dispose()));
    }

    [Fact]
    public async Task A_disk_error_switches_writing_off_and_is_reported()
    {
        using var t = new TempDir();
        var blocker = t.File("logs"); File.WriteAllText(blocker, "i am a file, not a folder");   // the log folder path is a file
        using var w = new RollingJsonLogWriter(blocker);
        w.Write(KLogLevel.Info, "x"); await w.FlushAsync();
        for (var i = 0; i < 50 && !w.IsDisabled; i++) await Task.Delay(20);
        Assert.True(w.IsDisabled);
        Assert.False(string.IsNullOrEmpty(w.LastError));
        Assert.False(w.IsEnabled(KLogLevel.Fatal));
    }

    [Fact]
    public async Task A_turn_writes_exactly_one_summary_line_with_the_stage_numbers_and_the_turn_id_on_inner_lines()
    {
        using var t = new TempDir(); using var w = new RollingJsonLogWriter(t.Path);
        using (VaaniLog.Capture(w))
        {
            using (var turn = VaaniLog.BeginTurn("voice"))
            {
                turn.Mark(TurnStages.Heard, 1800); turn.Mark(TurnStages.Stt, 2100); turn.Mark(TurnStages.Brain, 400); turn.Mark(TurnStages.Brain, 600);
                using (turn.Time(TurnStages.Planning)) await Task.Delay(60);
                turn.Set("turn_kind", "Reply"); turn.Outcome("Handled");
                VaaniLog.Info("inside", new { a = 1 });
            }
            VaaniLog.Info("outside", new { a = 2 });
        }
        var lines = await Written(w, t.Path);
        var summary = Assert.Single(lines.Where(l => l.GetProperty("ev").GetString() == "turn.summary"));
        var f = summary.GetProperty("f");
        Assert.Equal("voice", f.GetProperty("kind").GetString());
        Assert.Equal("Handled", f.GetProperty("outcome").GetString());
        Assert.Equal(1800, f.GetProperty("heard_ms").GetInt64());
        Assert.Equal(2100, f.GetProperty("stt_ms").GetInt64());
        Assert.Equal(1000, f.GetProperty("brain_ms").GetInt64());      // two brain calls add up
        Assert.True(f.GetProperty("planning_ms").GetInt64() >= 50);
        Assert.Equal(0, f.GetProperty("tool_ms").GetInt64());
        Assert.Equal(0, f.GetProperty("tts_ms").GetInt64());
        Assert.True(f.GetProperty("total_ms").GetInt64() >= 50);
        Assert.Equal("Reply", f.GetProperty("turn_kind").GetString());
        var id = summary.GetProperty("turn").GetString();
        Assert.Matches(@"^t-[0-9a-f]{8}$", id);
        Assert.Equal(id, lines.Single(l => l.GetProperty("ev").GetString() == "inside").GetProperty("turn").GetString());
        Assert.False(lines.Single(l => l.GetProperty("ev").GetString() == "outside").TryGetProperty("turn", out _));
    }

    [Fact]
    public async Task Marks_after_the_turn_ended_are_ignored_and_a_second_dispose_writes_nothing()
    {
        using var t = new TempDir(); using var w = new RollingJsonLogWriter(t.Path);
        var turn = w.BeginTurn("typed");
        turn.Outcome("Handled"); turn.Dispose(); turn.Mark(TurnStages.Tts, 5000); turn.Dispose();
        var lines = await Written(w, t.Path);
        var f = Assert.Single(lines).GetProperty("f");
        Assert.Equal(0, f.GetProperty("tts_ms").GetInt64());
    }

    [Fact]
    public async Task Support_text_is_dropped_while_support_mode_is_off_and_written_when_it_is_on()
    {
        using var t = new TempDir(); using var w = new RollingJsonLogWriter(t.Path);
        SupportMode.Set(null);
        w.WriteSupportText("stt.text", new { chars = 5 }, new Dictionary<string, string> { ["recognised"] = "hello vaani" });
        Assert.Empty(await Written(w, t.Path));
        try
        {
            SupportMode.Set(DateTimeOffset.UtcNow.AddHours(1));
            w.WriteSupportText("stt.text", new { chars = 5 }, new Dictionary<string, string> { ["recognised"] = "hello vaani, mail " + Sentinels.Email });
            var l = Assert.Single(await Written(w, t.Path));
            Assert.True(l.GetProperty("support").GetBoolean());
            Assert.StartsWith("hello vaani, mail s***@e***.com", l.GetProperty("text").GetProperty("recognised").GetString());
            Assert.DoesNotContain(Sentinels.Email, LogFiles.AllText(t.Path));
        }
        finally { SupportMode.Set(null); }
    }
}
