using VAANI.MicLab.Core;
using VAANI.Native.Stt;
using Xunit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace VAANI.Tests.MicLab.Core;

public class SessionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 20, 30, TimeSpan.FromHours(5.5));
    private static TranscribeSettings S(string model = "C:\\models\\ggml-small.bin", LabLanguage l = LabLanguage.Hinglish) => new(model, l, 6, null, null, null);

    private static Take MakeTake(string id, short[] pcm) => new(id, Now, pcm, StopReason.Silence, "Microphone (Test)", 2100, 700, 1400, false, false, null);

    private static TranscribeResult Res(string text, TranscribeSettings s, bool ok = true, string? error = null)
        => new(ok, text, "hi", 0.87, 2.0, new StageTimings(2100, 700, 350, 900), 0.45, "whisper.net:ggml-small.bin;lang=hi;hinglish-best-effort;detected=hi", error, s);

    [Fact]
    public void Store_creates_a_timestamped_folder_with_takes_subfolder_and_log()
    {
        using var t = new TempDir();
        var s = new SessionStore(t.Path).CreateSession(Now);
        Assert.Equal(Path.Combine(t.Path, "20261213-102030"), s.Folder);
        Assert.True(Directory.Exists(Path.Combine(s.Folder, "takes")));
        Assert.True(File.Exists(s.LogPath)); Assert.EndsWith("miclab.log", s.LogPath);
        Assert.NotEqual(s.Folder, new SessionStore(t.Path).CreateSession(Now).Folder); // same second: a suffix, never an overwrite
    }

    [Fact]
    public void Default_root_is_documents_vaanimiclab_sessions()
        => Assert.EndsWith(Path.Combine("Documents", "VaaniMicLab", "sessions"), SessionStore.DefaultRoot);

    [Fact]
    public void Take_wav_is_exact_16k_mono_pcm16()
    {
        using var t = new TempDir();
        var s = new SessionStore(t.Path).CreateSession(Now);
        var pcm = new short[] { 0, 1, -1, 32767, -32768, 1234 };
        var path = s.SaveTakeWav(MakeTake("take-007", pcm));
        Assert.EndsWith(Path.Combine("takes", "take-007.wav"), path);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(44 + pcm.Length * 2, bytes.Length);
        var f = WavAudio.DecodeMono(bytes, out var info);
        Assert.Equal(16000, info.SampleRate); Assert.Equal(1, info.Channels); Assert.Equal(16, info.BitsPerSample);
        for (int i = 0; i < pcm.Length; i++) Assert.Equal(pcm[i] / 32768.0, f[i], 6);
    }

    [Fact]
    public void Report_round_trips_through_results_json_including_devanagari()
    {
        using var t = new TempDir();
        var s = new SessionStore(t.Path).CreateSession(Now);
        var take = MakeTake("take-001", new short[16000]);
        s.SaveTakeWav(take);
        var refr = new ReferenceSentence("hi-01", LabLanguage.Hindi, "मैं घर जा रहा हूँ", "daily", false);
        var res = Res("main ghar jaa rahaa hoon", S(l: LabLanguage.Hindi));
        var item = AccuracyScorer.Score(refr, res.Text, take.Id, true, res);
        s.RecordResult(take, res, refr, item);
        var s2 = MakeTake("take-002", new short[8000]);
        s.RecordResult(s2, Res("", S(), false, "no speech recognised"), null, null);
        var summary = AccuracyScorer.Summarize(new[] { item });
        var comp = new CompareTable("take-001", new[] { new CompareRow(S(), res, item.Wer, item.Cer) });
        var stream = new StreamingSummary(3, 410, 1200, 150, 1050, "reused");

        var paths = s.WriteReport(summary, new[] { comp }, new[] { stream });
        Assert.Equal(3, paths.Count);
        foreach (var p in paths) Assert.True(File.Exists(p), p);

        var d = SessionStore.Load(s.Folder);
        Assert.Equal(2, d.Rows.Count);
        var r0 = d.Rows[0];
        Assert.Equal("take-001", r0.TakeId); Assert.Equal("takes/take-001.wav", r0.WavFile);
        Assert.Equal("hi-01", r0.ReferenceId); Assert.Equal("मैं घर जा रहा हूँ", r0.ReferenceText);
        Assert.Equal(LabLanguage.Hindi, r0.ReferenceLanguage); Assert.True(r0.Synthetic);
        Assert.Equal(0, r0.Wer!.Rate); Assert.Equal(5, r0.Wer.RefCount);
        Assert.Equal(res.Text, r0.Result.Text); Assert.Equal(350, r0.Result.Timings.ModelLoadMs); Assert.Equal(900, r0.Result.Timings.TranscribeMs);
        Assert.Equal(LabLanguage.Hindi, r0.Result.Settings.Language); Assert.Equal(StopReason.Silence, r0.StopReason);
        Assert.False(d.Rows[1].Result.Ok); Assert.Equal("no speech recognised", d.Rows[1].Result.Error);
        Assert.Single(d.PerLanguage); Assert.Equal(0.0, d.OverallWer!.Value);
        Assert.Equal("take-001", Assert.Single(d.Compares).TakeId);
        Assert.Equal(1050, Assert.Single(d.Streaming).SavedMs);
        Assert.Contains("मैं घर जा रहा हूँ", File.ReadAllText(Path.Combine(s.Folder, "results.json"), Encoding.UTF8)); // not \u-escaped
    }

    [Fact]
    public void Results_files_are_kept_current_after_every_result()
    {
        using var t = new TempDir();
        var s = new SessionStore(t.Path).CreateSession(Now);
        s.RecordResult(MakeTake("take-001", new short[16000]), Res("kal subah", S()), null, null);
        Assert.Single(SessionStore.Load(s.Folder).Rows);
        Assert.Contains("kal subah", File.ReadAllText(Path.Combine(s.Folder, "results.csv"), Encoding.UTF8));
    }

    [Fact]
    public void Load_reports_missing_and_corrupt_files()
    {
        using var t = new TempDir();
        Assert.Throws<FileNotFoundException>(() => SessionStore.Load(t.Path));
        File.WriteAllText(t.File("results.json"), "{ this is not json");
        var e = Assert.Throws<InvalidDataException>(() => SessionStore.Load(t.Path));
        Assert.Contains("not readable", e.Message);
    }

    [Fact]
    public void Csv_has_header_one_line_per_take_and_escapes_commas_quotes_and_newlines()
    {
        var take = MakeTake("take-001", new short[16000]);
        var res = Res("hello, \"world\"\nsecond line", S());
        var row = new SessionRow(take.Id, take.StartedAt, take.DeviceName, take.StopReason, take.RecordMs, take.VadTailMs, take.SpeechEndOffsetMs, false, false, "takes/take-001.wav",
            res, "en-01", LabLanguage.English, "hello world", "hello world", "hello world", new EditResult(1, 0, 0, 2), new EditResult(0, 0, 0, 10), false, "Roman/Latin");
        var csv = ReportWriter.Csv(new[] { row });
        Assert.StartsWith("take_id,started_at,device,stop_reason,record_ms,vad_tail_ms,model_load_ms,transcribe_ms", csv);
        Assert.Contains("\"hello, \"\"world\"\"\nsecond line\"", csv);
        Assert.Contains(",0.5,", csv);   // WER 1/2
        Assert.Equal(2, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length); // header + 1 record (the quoted text holds a bare newline inside one record)
        var headerCols = ReportWriter.CsvHeader.Split(',').Length;
        Assert.Equal(38, headerCols);
    }

    [Fact]
    public void Markdown_has_all_sections_and_no_html()
    {
        using var t = new TempDir();
        var s = new SessionStore(t.Path).CreateSession(Now);
        var refs = new[]
        {
            new ReferenceSentence("en-01", LabLanguage.English, "open the file", "x", false),
            new ReferenceSentence("en-02", LabLanguage.English, "close the door now", "x", true),
        };
        var items = new List<AccuracyItem>();
        int n = 0;
        foreach (var (r, hyp) in new[] { (refs[0], "open the file"), (refs[1], "close a door") })
        {
            var take = MakeTake($"take-00{++n}", new short[16000]);
            var res = Res(hyp, S(l: LabLanguage.English));
            var it = AccuracyScorer.Score(r, hyp, take.Id, false, res); items.Add(it);
            s.RecordResult(take, res, r, it);
        }
        var sum = AccuracyScorer.Summarize(items);
        s.WriteReport(sum, new[] { new CompareTable("take-001", new[] { new CompareRow(S(), items[0].Result!, items[0].Wer, items[0].Cer) }) },
            new[] { new StreamingSummary(2, 300, 900, 100, 800, "note | with pipe") });
        var md = File.ReadAllText(Path.Combine(s.Folder, "summary.md"), Encoding.UTF8);
        foreach (var h in new[] { "## Settings used", "## Accuracy (per language)", "## Worst sentences", "## Stage timings", "## Streaming experiment", "## A/B comparisons", "### Take take-001" })
            Assert.Contains(h, md);
        Assert.Contains("ggml-small.bin", md);
        Assert.Contains("| English | 2 |", md);
        Assert.Contains("close the door now", md); // worst sentence
        Assert.Contains("note \\| with pipe", md);
        Assert.DoesNotContain("<table", md); Assert.DoesNotContain("<div", md); Assert.DoesNotContain("<br", md);
    }

    [Fact]
    public void Empty_session_report_is_honest_not_blank()
    {
        using var t = new TempDir();
        var s = new SessionStore(t.Path).CreateSession(Now);
        s.WriteReport(null, Array.Empty<CompareTable>(), Array.Empty<StreamingSummary>());
        var md = File.ReadAllText(Path.Combine(s.Folder, "summary.md"));
        Assert.Contains("No takes were recorded", md); Assert.Contains("Not used in this session", md);
    }

    [Fact]
    public void Log_lines_are_appended_with_a_timestamp()
    {
        using var t = new TempDir();
        var s = new SessionStore(t.Path).CreateSession(Now);
        s.Log("first"); s.Log("second");
        var lines = File.ReadAllLines(s.LogPath);
        Assert.EndsWith("first", lines[^2]); Assert.EndsWith("second", lines[^1]);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} ", lines[^1]);
    }
}

public class HistoryAndErrorLogTests
{
    private static Take T(string id) => new(id, DateTimeOffset.UnixEpoch, new short[16], StopReason.User, "d", 1, 0, null, false, false, null);
    private static TranscribeResult R() => FakeTranscriber.Ok("x", new TranscribeSettings("m", LabLanguage.English, 4));

    [Fact]
    public void History_is_newest_first_raises_Changed_and_is_bounded()
    {
        var h = new TakeHistory(); var changed = 0; h.Changed += () => changed++;
        for (int i = 1; i <= TakeHistory.MaxEntries + 5; i++) h.Add(T($"take-{i:000}"), R());
        Assert.Equal(TakeHistory.MaxEntries + 5, changed);
        Assert.Equal(TakeHistory.MaxEntries, h.Entries.Count);
        Assert.Equal($"take-{TakeHistory.MaxEntries + 5:000}", h.Entries[0].Take.Id);
    }

    [Fact]
    public void Error_log_keeps_the_last_50_verbatim_newest_first_and_writes_to_the_session_log()
    {
        var sess = new FakeSession(); var log = new LabErrorLog(sess);
        for (int i = 1; i <= 55; i++) log.Add($"error {i}: C:\\models\\ggml-small.bin: the file is not a Whisper ggml model (wrong magic 0x00000000)");
        Assert.Equal(50, log.Recent.Count);
        Assert.StartsWith("error 55:", log.Recent[0]); Assert.StartsWith("error 6:", log.Recent[^1]);
        Assert.Contains("wrong magic 0x00000000)", log.Recent[0]);
        Assert.Equal(55, sess.Logs.Count(l => l.StartsWith("ERROR error ")));
    }

    [Fact]
    public void Error_log_formats_exceptions_with_type_and_message()
    {
        var log = new LabErrorLog(); log.Add(new InvalidOperationException("boom"), "saving WAV");
        Assert.Equal("saving WAV: InvalidOperationException: boom", log.Recent.Single());
    }
}

public class DiagnosticsInfoTests
{
    [Fact]
    public void Collects_cpu_cores_threads_runtime_and_model_without_throwing()
    {
        var d = DiagnosticsInfo.Collect(new ModelInfo(@"C:\m\ggml-small.bin", 487_000_000, "0123456789ab", true, null), 6);
        Assert.False(string.IsNullOrWhiteSpace(d.CpuName));
        Assert.Equal(Environment.ProcessorCount, d.LogicalCores); Assert.Equal(6, d.ThreadsUsed);
        Assert.Equal("0123456789ab", d.ModelSha256Prefix); Assert.Equal("usable", d.ModelStatus);
        Assert.Contains("whisper.dll", d.ToText());
    }

    [Fact]
    public void No_model_is_stated()
        => Assert.Equal("no model chosen", DiagnosticsInfo.Collect(null, 4).ModelStatus);
}
