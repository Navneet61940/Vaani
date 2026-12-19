using VAANI.MicLab.Core;
using VAANI.Native.Stt;
using Xunit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Tests.MicLab.Core;

internal static class ModelFiles
{
    /// <summary>A file that passes the ggml header check (magic, n_vocab, n_audio_state, >= 1 MiB) but is NOT a loadable model: it is never loaded by these tests.</summary>
    public static string HeaderOnlyModel(TempDir t, string name = "ggml-fake.bin")
    {
        var b = new byte[1024 * 1024 + 64];
        BitConverter.GetBytes(WhisperNetTranscriber.GgmlMagic).CopyTo(b, 0);
        BitConverter.GetBytes(51865).CopyTo(b, 4);
        BitConverter.GetBytes(1500).CopyTo(b, 8);
        BitConverter.GetBytes(512).CopyTo(b, 12);
        var p = t.File(name); File.WriteAllBytes(p, b); return p;
    }

    public static string Garbage(TempDir t, string name = "ggml-garbage.bin", long size = 2 * 1024 * 1024)
    {
        var b = new byte[size]; new Random(7).NextBytes(b);
        b[0] = 1; b[1] = 2; b[2] = 3; b[3] = 4; // not "ggml"
        var p = t.File(name); File.WriteAllBytes(p, b); return p;
    }

    public static WhisperNetTranscriber Transcriber(string path, bool runtimeFound = true)
        => new(k => k == WhisperNetTranscriber.SettingModelPath ? path : null, () => new WhisperRuntimeProbe(runtimeFound, runtimeFound ? "fake whisper.dll" : "whisper.dll missing (test)"));
}

/// <summary>The additive WhisperNetTranscriber option: the old behaviour must be unchanged when options are null.</summary>
public class WhisperDecodeOptionsTests
{
    private static float[] Audio(double sec) => new float[(int)(16000 * sec)];

    [Fact]
    public void Options_record_defaults_are_null()
    {
        var o = new WhisperDecodeOptions();
        Assert.Null(o.Prompt); Assert.Null(o.Temperature); Assert.Null(o.BeamSize);
    }

    [Fact]
    public async Task Missing_model_message_is_identical_with_and_without_options()
    {
        var path = Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N") + ".bin");
        using var t = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? path : null);
        var old = await t.TranscribeSamplesAsync(Audio(1), "hi");
        var nul = await t.TranscribeSamplesAsync(Audio(1), "hi", null, CancellationToken.None);
        var withPrompt = await t.TranscribeSamplesAsync(Audio(1), "hinglish", new WhisperDecodeOptions("Haan, main Vaani hoon.", 0.2f, 5), CancellationToken.None);
        Assert.False(old.Succeeded); Assert.Contains("speech model not installed", old.Error);
        Assert.Equal(old, nul);
        Assert.False(withPrompt.Succeeded);
        Assert.Equal(old.Error, withPrompt.Error);   // the honest model-missing error, with a prompt too
        Assert.Equal(0, t.LastModelLoadMs);
    }

    [Fact]
    public async Task Empty_setting_message_is_unchanged_with_options()
    {
        using var t = new WhisperNetTranscriber(_ => null);
        var r = await t.TranscribeSamplesAsync(Audio(1), "en", new WhisperDecodeOptions("p"), CancellationToken.None);
        Assert.Contains("setting 'stt.model.path' is empty", r.Error);
    }

    [Fact]
    public async Task Too_short_audio_is_unchanged_with_and_without_options_and_loads_nothing()
    {
        using var td = new TempDir();
        var model = ModelFiles.HeaderOnlyModel(td);
        using var t = ModelFiles.Transcriber(model);
        var a = await t.TranscribeSamplesAsync(Audio(0.1), "en");
        var b = await t.TranscribeSamplesAsync(Audio(0.1), "en", null, CancellationToken.None);
        var c = await t.TranscribeSamplesAsync(Audio(0.1), "en", new WhisperDecodeOptions("prompt", 0f, 3), CancellationToken.None);
        Assert.Equal("audio too short to transcribe", a.Error);
        Assert.Equal(a, b); Assert.Equal(a, c);
        Assert.Equal(0, t.LastModelLoadMs);
    }

    [Fact]
    public void Language_mapping_is_untouched()
    {
        Assert.Equal("hi", WhisperNetTranscriber.MapLanguage("hinglish").WhisperLang);
        Assert.Equal("hi", WhisperNetTranscriber.MapLanguage("").WhisperLang);   // owner 2026-12-13: an empty tag is Hinglish (hi), never auto-detect
        Assert.Equal("auto", WhisperNetTranscriber.MapLanguage(WhisperNetTranscriber.LabAutoDetectTag).WhisperLang);   // only the Mic Lab experiment tag
    }
}

public class ModelCatalogTests
{
    [Fact]
    public void Default_folders_are_the_app_folder_and_the_models_folder()
    {
        var f = ModelCatalog.DefaultFolders;
        Assert.Contains(WhisperNetTranscriber.StandardModelDir, f);
        Assert.Contains(@"%LOCALAPPDATA%\Vaani\models\whisper-ggml", f);
        Assert.Equal(f.Count, new ModelCatalog().Folders.Count);
    }

    [Fact]
    public void Finds_only_ggml_bin_files_skips_missing_folders_and_sorts_by_name()
    {
        using var a = new TempDir(); using var b = new TempDir();
        File.WriteAllText(a.File("ggml-small.bin"), "x"); File.WriteAllText(a.File("ggml-base.bin"), "x");
        File.WriteAllText(a.File("notes.txt"), "x"); File.WriteAllText(a.File("model.bin"), "x");
        File.WriteAllText(b.File("ggml-large-v3.bin"), "x");
        var cat = new ModelCatalog(new[] { a.Path, Path.Combine(a.Path, "nope"), b.Path });
        Assert.Equal(new[] { "ggml-base.bin", "ggml-large-v3.bin", "ggml-small.bin" }, cat.FindModels().Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void Nothing_found_is_an_empty_list_and_browsed_files_are_added()
    {
        using var a = new TempDir(); using var b = new TempDir();
        var cat = new ModelCatalog(new[] { a.Path });
        Assert.Empty(cat.FindModels());
        var browsed = b.File("ggml-custom.bin"); File.WriteAllText(browsed, "x");
        cat.AddBrowsed(browsed); cat.AddBrowsed(browsed);
        Assert.Equal(new[] { browsed }, cat.FindModels().ToArray());
        File.Delete(browsed);
        Assert.Empty(cat.FindModels());
    }
}

public class WhisperLabTranscriberTests
{
    private static TranscribeSettings S(string path, LabLanguage l = LabLanguage.Hinglish, int threads = 6) => new(path, l, threads);

    [Fact]
    public void Hinglish_uses_language_hi_and_the_roman_prompt_unless_the_settings_have_their_own()
    {
        Assert.Equal("hinglish", WhisperLabTranscriber.LanguageTag(LabLanguage.Hinglish));
        Assert.Equal("hi", WhisperNetTranscriber.MapLanguage(WhisperLabTranscriber.LanguageTag(LabLanguage.Hinglish)).WhisperLang);
        Assert.Equal(HinglishPrompt.Default, WhisperLabTranscriber.BuildOptions(S("m")).Prompt);
        Assert.Equal("my prompt", WhisperLabTranscriber.BuildOptions(S("m") with { Prompt = "my prompt" }).Prompt);
        Assert.Null(WhisperLabTranscriber.BuildOptions(S("m", LabLanguage.English)).Prompt);
        Assert.Null(WhisperLabTranscriber.BuildOptions(S("m", LabLanguage.Hindi)).Prompt);
        var o = WhisperLabTranscriber.BuildOptions(S("m") with { Temperature = 0.3f, BeamSize = 5 });
        Assert.Equal(0.3f, o.Temperature); Assert.Equal(5, o.BeamSize);
        Assert.Equal("hi", WhisperLabTranscriber.LanguageTag(LabLanguage.Hindi)); Assert.Equal("en", WhisperLabTranscriber.LanguageTag(LabLanguage.English)); Assert.Equal(WhisperNetTranscriber.LabAutoDetectTag, WhisperLabTranscriber.LanguageTag(LabLanguage.Auto));   // Mic Lab Auto = the explicit lab experiment tag
        Assert.Contains("Vaani", HinglishPrompt.Default); Assert.False(DevanagariTransliterator.ContainsDevanagari(HinglishPrompt.Default));
    }

    [Theory]
    [InlineData("detected=hi", "hi")]
    [InlineData("whisper.net:ggml-small.bin;lang=hi;hinglish-best-effort;detected=en", "en")]
    [InlineData("whisper.net:ggml-small.bin;lang=auto;detected=hi;x", "hi")]
    [InlineData("whisper.net:ggml-small.bin;lang=hi", null)]
    [InlineData("", null)]
    public void Detected_language_is_parsed_from_the_engine_label(string engine, string? expected)
        => Assert.Equal(expected, WhisperLabTranscriber.ParseDetected(engine));

    [Fact]
    public async Task No_model_chosen_is_an_honest_failure()
    {
        using var t = new WhisperLabTranscriber(p => ModelFiles.Transcriber(p));
        var r = await t.TranscribeAsync(Pcm.Tone(1000), S(""), CancellationToken.None, 1200, 700);
        Assert.False(r.Ok); Assert.Contains("no model chosen", r.Error);
        Assert.Equal(1200, r.Timings.RecordMs); Assert.Equal(700, r.Timings.VadTailMs);
    }

    [Fact]
    public async Task Missing_model_file_reports_the_path()
    {
        using var td = new TempDir();
        var missing = td.File("ggml-gone.bin");
        using var t = new WhisperLabTranscriber(p => ModelFiles.Transcriber(p));
        var r = await t.TranscribeAsync(Pcm.Tone(1000), S(missing), CancellationToken.None);
        Assert.False(r.Ok); Assert.Contains("does not exist", r.Error); Assert.Contains(missing, r.Error);
    }

    [Fact]
    public async Task Corrupt_model_file_is_refused_with_the_header_reason_and_never_loaded()
    {
        using var td = new TempDir();
        var bad = ModelFiles.Garbage(td);
        using var t = new WhisperLabTranscriber(p => ModelFiles.Transcriber(p));
        var r = await t.TranscribeAsync(Pcm.Tone(1000), S(bad), CancellationToken.None);
        Assert.False(r.Ok); Assert.Contains("not a Whisper ggml model", r.Error); Assert.Contains("wrong magic", r.Error);
        Assert.Equal(0, r.Timings.ModelLoadMs);
    }

    [Fact]
    public async Task Gguf_file_gets_the_gguf_explanation()
    {
        using var td = new TempDir();
        var b = new byte[2 * 1024 * 1024]; "GGUF"u8.CopyTo(b); var p = td.File("ggml-x.bin"); File.WriteAllBytes(p, b);
        using var t = new WhisperLabTranscriber(f => ModelFiles.Transcriber(f));
        var r = await t.TranscribeAsync(Pcm.Tone(1000), S(p), CancellationToken.None);
        Assert.Contains("GGUF", r.Error);
    }

    [Fact]
    public async Task Too_short_audio_keeps_the_engines_message_and_times_are_filled()
    {
        using var td = new TempDir();
        var model = ModelFiles.HeaderOnlyModel(td);
        using var t = new WhisperLabTranscriber(p => ModelFiles.Transcriber(p));
        var r = await t.TranscribeAsync(Pcm.Tone(100), S(model), CancellationToken.None, 300, 50);
        Assert.False(r.Ok); Assert.Equal("audio too short to transcribe", r.Error);
        Assert.Equal(0.1, r.AudioSeconds, 3); Assert.Equal(300, r.Timings.RecordMs); Assert.Equal(0, r.Timings.ModelLoadMs);
        Assert.True(r.Timings.TranscribeMs >= 0);
        Assert.Equal(model, r.Settings.ModelPath);
    }

    [Fact]
    public async Task Missing_native_runtime_is_reported_before_any_load()
    {
        using var td = new TempDir();
        var model = ModelFiles.HeaderOnlyModel(td);
        using var t = new WhisperLabTranscriber(p => ModelFiles.Transcriber(p, runtimeFound: false));
        var r = await t.TranscribeAsync(Pcm.Tone(1000), S(model), CancellationToken.None);
        Assert.False(r.Ok); Assert.Contains("whisper.dll missing (test)", r.Error);
    }

    [Fact]
    public async Task A_cancelled_token_gives_a_cancelled_result()
    {
        using var td = new TempDir();
        var model = ModelFiles.HeaderOnlyModel(td);
        using var t = new WhisperLabTranscriber(p => ModelFiles.Transcriber(p));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var r = await t.TranscribeAsync(Pcm.Tone(1000), S(model), cts.Token);
        Assert.True(r.Cancelled); Assert.False(r.Ok);
    }

    [Fact]
    public void Thread_count_is_clamped_to_the_settings_range()
    {
        Assert.Equal(2, TranscribeSettings.MinThreads); Assert.Equal(14, TranscribeSettings.MaxThreads);
    }

    [Fact]
    public void DescribeModel_gives_size_sha_prefix_and_usable_for_a_header_valid_file()
    {
        using var td = new TempDir();
        var model = ModelFiles.HeaderOnlyModel(td);
        using var t = new WhisperLabTranscriber(p => ModelFiles.Transcriber(p));
        var i = t.DescribeModel(model);
        Assert.True(i.Usable); Assert.Null(i.Problem);
        Assert.Equal(new FileInfo(model).Length, i.SizeBytes);
        Assert.Matches("^[0-9a-f]{12}$", i.Sha256Prefix);
        Assert.Equal(i.Sha256Prefix, t.DescribeModel(model).Sha256Prefix); // deterministic
    }

    [Fact]
    public void DescribeModel_of_a_corrupt_file_is_not_usable_with_the_reason()
    {
        using var td = new TempDir();
        var i = new WhisperLabTranscriber(p => ModelFiles.Transcriber(p)).DescribeModel(ModelFiles.Garbage(td));
        Assert.False(i.Usable); Assert.Contains("wrong magic", i.Problem); Assert.Equal(12, i.Sha256Prefix.Length);
    }

    [Fact]
    public void DescribeModel_of_a_tiny_or_missing_file_is_not_usable()
    {
        using var td = new TempDir();
        var tiny = td.File("ggml-tiny.bin"); File.WriteAllText(tiny, "hello");
        var t = new WhisperLabTranscriber(p => ModelFiles.Transcriber(p));
        Assert.Contains("cut off", t.DescribeModel(tiny).Problem);
        var miss = t.DescribeModel(td.File("nope.bin"));
        Assert.False(miss.Usable); Assert.Contains("does not exist", miss.Problem);
        Assert.False(t.DescribeModel("").Usable);
    }
}

public class CompareEngineTests
{
    private static readonly TranscribeSettings Base = new(@"C:\m\ggml-small.bin", LabLanguage.Hinglish, 6);

    [Fact]
    public void Grid_is_the_cross_product_with_baseline_values_for_missing_axes()
    {
        var g = CompareEngine.Grid(Base, new[] { 4, 8 }, new[] { @"C:\m\ggml-small.bin", @"C:\m\ggml-base.bin" }, new[] { LabLanguage.Hindi, LabLanguage.English });
        Assert.Equal(8, g.Count);
        Assert.Equal(new[] { 4, 8, 4, 8, 4, 8, 4, 8 }, g.Select(x => x.Threads).ToArray());
        Assert.Equal(4, g.Count(x => x.ModelPath.EndsWith("base.bin")));
        Assert.Single(CompareEngine.Grid(Base, null, null, null));
        Assert.Equal(Base, CompareEngine.Grid(Base, null, Array.Empty<string>(), Array.Empty<LabLanguage>())[0]);
        Assert.Equal(2, CompareEngine.Grid(Base, new[] { 1, 99 }, null, null).Select(x => x.Threads).Distinct().Count()); // clamped to 2 and 14
        Assert.Equal(new[] { 2, 14 }, CompareEngine.Grid(Base, new[] { 1, 99 }, null, null).Select(x => x.Threads).ToArray());
    }

    private static Take MakeTake() => FakeLabAudio.MakeTake(Pcm.Cat(Pcm.Tone(800), Pcm.Silence(200)));

    [Fact]
    public async Task Run_gives_one_row_per_variant_with_wer_when_a_reference_is_given_and_reports_progress()
    {
        var ft = new FakeTranscriber
        {
            Handler = (_, s) => FakeTranscriber.Ok(s.Language == LabLanguage.English ? "open the file" : "open a file", s),
        };
        var variants = CompareEngine.Grid(Base, null, null, new[] { LabLanguage.English, LabLanguage.Hindi });
        var seen = new List<CompareRow>();
        var table = await new CompareEngine(ft).RunAsync(MakeTake(), variants, new ReferenceSentence("en-01", LabLanguage.English, "Open the file", "x", false),
            new Progress<CompareRow>(seen.Add), CancellationToken.None);
        for (int i = 0; i < 200 && seen.Count < 2; i++) await Task.Delay(10); // Progress<T> posts to the pool
        Assert.Equal("take-001", table.TakeId); Assert.Equal(2, table.Rows.Count);
        Assert.Equal(0, table.Rows[0].Wer!.Rate); Assert.Equal(1 / 3.0, table.Rows[1].Wer!.Rate, 6);
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public async Task Failed_variant_has_the_error_and_no_wer_and_without_a_reference_nothing_is_scored()
    {
        var ft = new FakeTranscriber
        {
            Handler = (_, s) => s.Threads == 4
                ? new TranscribeResult(false, "", null, 0, 1, new StageTimings(0, 0, 0, 0), 0, "whisper.net", "the model file 'x' does not exist", s)
                : FakeTranscriber.Ok("hi", s),
        };
        var variants = CompareEngine.Grid(Base, new[] { 4, 8 }, null, null);
        var t1 = await new CompareEngine(ft).RunAsync(MakeTake(), variants, new ReferenceSentence("r", LabLanguage.English, "hi", "x", false), null, CancellationToken.None);
        Assert.False(t1.Rows[0].Result.Ok); Assert.Null(t1.Rows[0].Wer); Assert.NotNull(t1.Rows[1].Wer);
        var t2 = await new CompareEngine(ft).RunAsync(MakeTake(), variants, null, null, CancellationToken.None);
        Assert.All(t2.Rows, r => Assert.Null(r.Wer));
    }

    [Fact]
    public async Task Cancel_stops_the_run_and_keeps_the_finished_rows()
    {
        using var cts = new CancellationTokenSource();
        var n = 0;
        var ft = new FakeTranscriber { Handler = (_, s) => { if (++n == 2) cts.Cancel(); return FakeTranscriber.Ok("x", s); } };
        var table = await new CompareEngine(ft).RunAsync(MakeTake(), CompareEngine.Grid(Base, new[] { 2, 4, 6, 8 }, null, null), null, null, cts.Token);
        Assert.Equal(2, table.Rows.Count);
    }
}

public class StreamingExperimentTests
{
    private static readonly TranscribeSettings S = new("m", LabLanguage.Hinglish, 6);

    [Fact]
    public async Task Partial_that_covers_all_speech_is_reused_and_the_saving_is_measured()
    {
        var time = new ManualTime();
        short[] current = Pcm.Tone(2000);
        var ft = new FakeTranscriber { Handler = (pcm, s) => { time.Advance(300); return FakeTranscriber.Ok($"partial {pcm.Length / 16000.0:F1}", s, pcm.Length / 16000.0, 300); } };
        using var exp = new StreamingExperiment(ft, () => current, S, 2000, time);
        var got = new List<PartialResult>(); var tcs = new TaskCompletionSource<PartialResult>(); exp.Partial += p => { got.Add(p); tcs.TrySetResult(p); };

        time.Set(2000); Assert.True(exp.Tick()); await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitIdle(exp);
        tcs = new TaskCompletionSource<PartialResult>();
        current = Pcm.Tone(3200);
        time.Set(3400); Assert.True(exp.Tick()); await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));   // finishes at 3700 ms
        await WaitIdle(exp);

        var take = new Take("take-001", time.T0, Pcm.Tone(3700), StopReason.Silence, "d", 3700, 700, 3000, false, false, null);
        var final = FakeTranscriber.Ok("final text", S, 3.7, 900);
        var sum = await exp.FinishAsync(take, final);
        Assert.Equal(2, sum.Partials); Assert.Equal(300, sum.MeanPartialLatencyMs, 0);
        Assert.Equal(900, sum.FinalLatencyMs);
        Assert.Equal(0, sum.StreamingFinalLatencyMs, 0);  // the second partial was ready exactly at the stop
        Assert.Equal(900, sum.SavedMs, 0);
        Assert.Contains("covered all speech", sum.Note);
    }

    private static async Task WaitIdle(StreamingExperiment e)
    {
        for (int i = 0; i < 500 && e.IsBusy; i++) await Task.Delay(10);
        Assert.False(e.IsBusy);
    }

    [Fact]
    public async Task Partial_that_does_not_cover_the_speech_falls_back_to_the_full_transcription()
    {
        var time = new ManualTime(); short[] current = Pcm.Tone(2000);
        var ft = new FakeTranscriber { Handler = (pcm, s) => { time.Advance(300); return FakeTranscriber.Ok("p", s, 2, 300); } };
        using var exp = new StreamingExperiment(ft, () => current, S, 2000, time);
        var tcs = new TaskCompletionSource<PartialResult>(); exp.Partial += p => tcs.TrySetResult(p);
        Assert.True(exp.Tick()); await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var take = new Take("take-001", time.T0, Pcm.Tone(4000), StopReason.Silence, "d", 4000, 700, 3300, false, false, null);
        var sum = await exp.FinishAsync(take, FakeTranscriber.Ok("final", S, 4, 900));
        Assert.Equal(1, sum.Partials); Assert.Equal(900, sum.StreamingFinalLatencyMs); Assert.Equal(0, sum.SavedMs);
        Assert.Contains("full transcription", sum.Note);
    }

    [Fact]
    public async Task No_partial_at_all_is_stated_and_uses_the_final()
    {
        var ft = new FakeTranscriber();
        using var exp = new StreamingExperiment(ft, () => Pcm.Tone(100), S, 2000, new ManualTime()); // too little audio: tick is skipped
        Assert.False(exp.Tick());
        var take = FakeLabAudio.MakeTake(Pcm.Tone(1000));
        var sum = await exp.FinishAsync(take, FakeTranscriber.Ok("f", S, 1, 400));
        Assert.Equal(0, sum.Partials); Assert.Equal(0, sum.MeanPartialLatencyMs); Assert.Equal(400, sum.StreamingFinalLatencyMs); Assert.Equal(0, sum.SavedMs);
        Assert.Contains("No partial", sum.Note);
        Assert.Equal(0, ft.Calls);
    }

    [Fact]
    public async Task One_partial_at_a_time_a_tick_while_busy_is_skipped()
    {
        var gate = new TaskCompletionSource();
        var ft = new FakeTranscriber { Gate = async ct => await gate.Task.WaitAsync(ct) };
        using var exp = new StreamingExperiment(ft, () => Pcm.Tone(2000), S, 2000, new ManualTime());
        Assert.True(exp.Tick());
        Assert.False(exp.Tick()); Assert.False(exp.Tick());
        gate.SetResult();
        await exp.StopAsync();
        Assert.Equal(1, ft.Calls);
    }

    [Fact]
    public async Task Failed_partials_are_counted_not_hidden()
    {
        var ft = new FakeTranscriber { Handler = (_, s) => new TranscribeResult(false, "", null, 0, 2, new StageTimings(0, 0, 0, 0), 0, "e", "engine broke", s) };
        using var exp = new StreamingExperiment(ft, () => Pcm.Tone(2000), S, 2000, new ManualTime());
        exp.Tick(); await Task.Delay(100);
        var sum = await exp.FinishAsync(FakeLabAudio.MakeTake(Pcm.Tone(2000)), FakeTranscriber.Ok("f", S, 2, 500));
        Assert.Equal(0, sum.Partials); Assert.Contains("engine broke", sum.Note);
    }
}
