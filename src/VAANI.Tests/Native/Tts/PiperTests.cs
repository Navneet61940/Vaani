using System.IO;
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Native.Tts;
using Xunit;

namespace VAANI.Tests.Native.Tts;

/// <summary>The optional Piper Hindi female voice: where it is looked for, how it is called and what happens when it fails. No process is started here: a fake launcher stands in for piper.exe.</summary>
public sealed class PiperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vaani-piper-test-" + Guid.NewGuid().ToString("N"));
    public PiperTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Install(bool exe = true, bool model = true, bool config = true)
    {
        var models = Path.Combine(_root, "models");
        Directory.CreateDirectory(Path.GetDirectoryName(PiperLocator.ExpectedExe(models))!);
        Directory.CreateDirectory(Path.GetDirectoryName(PiperLocator.ExpectedModel(models))!);
        if (exe) File.WriteAllText(PiperLocator.ExpectedExe(models), "x");
        if (model) File.WriteAllText(PiperLocator.ExpectedModel(models), "x");
        if (config) File.WriteAllText(PiperLocator.ExpectedModel(models) + ".json", "{}");
        return models;
    }

    // ---- locator ----

    [Fact]
    public void The_voice_is_found_only_under_the_documented_layout_in_the_models_folder()
    {
        var models = Install();
        var w = PiperLocator.Locate(models);
        Assert.True(w.Available);
        Assert.Equal(Path.Combine(models, "piper", "piper", "piper.exe"), w.ExePath);
        Assert.Equal(Path.Combine(models, "piper", "voices", "hi_IN-priyamvada-medium.onnx"), w.ModelPath);
        Assert.Equal(w.ModelPath + ".json", w.ConfigPath);
        Assert.Equal("", w.Reason);
    }

    [Theory]
    [InlineData(false, true, true, "piper.exe")]
    [InlineData(true, false, true, "hi_IN-priyamvada-medium.onnx")]
    [InlineData(true, true, false, ".onnx.json")]
    public void A_missing_part_is_a_typed_not_installed_state_that_says_what_is_missing(bool exe, bool model, bool config, string named)
    {
        var w = PiperLocator.Locate(Install(exe, model, config));
        Assert.False(w.Available);
        Assert.Null(w.ExePath);
        Assert.StartsWith("not installed", w.Reason);
        Assert.Contains(named, w.Reason);
        Assert.Contains("-WithPiperVoice", w.Reason);
    }

    [Fact]
    public void An_empty_models_folder_is_not_installed_and_never_throws()
    {
        Assert.False(PiperLocator.Locate(Path.Combine(_root, "nothing")).Available);
        Assert.Equal("Piper (Hindi, female)", PiperLocator.DisplayName);
    }

    // ---- engine ----

    private sealed class FakeRunner : IPiperProcessRunner
    {
        public readonly List<PiperRunSpec> Specs = new();
        public int ExitCode; public string StdErr = ""; public bool WriteWav = true; public bool Throw; public TaskCompletionSource? Block;
        public bool Cancelled;
        public async Task<PiperRunResult> RunAsync(PiperRunSpec spec, CancellationToken ct)
        {
            Specs.Add(spec);
            if (Throw) throw new System.ComponentModel.Win32Exception("no such file");
            if (Block is { } b)
            {
                try { await b.Task.WaitAsync(ct); }
                catch (OperationCanceledException) { Cancelled = true; throw; }
            }
            if (WriteWav && ExitCode == 0) await File.WriteAllBytesAsync(spec.OutputFile, PcmWavData.Build(Enumerable.Range(0, 2205).Select(i => (short)(i % 200 * 100)).ToArray(), 22050), ct);
            return new PiperRunResult(ExitCode, StdErr);
        }
    }

    private PiperEngine Engine(FakeRunner r, bool installed = true) =>
        new(PiperLocator.Locate(installed ? Install() : Path.Combine(_root, "none")), r, Path.Combine(_root, "tmp"));

    [Fact]
    public async Task Synthesis_passes_the_model_the_text_on_one_line_and_the_rate_as_a_length_scale_and_returns_the_wav()
    {
        var r = new FakeRunner();
        var e = Engine(r);
        var o = await e.SynthesizeAsync("नमस्ते,\nthis is Vaani.", 1.25, default);
        var spec = Assert.Single(r.Specs);
        Assert.Equal("नमस्ते, this is Vaani.", spec.Text);
        Assert.Equal(e.Location.ExePath, spec.Exe);
        Assert.Contains("--model", spec.Args); Assert.Equal(e.Location.ModelPath, spec.Args[spec.Args.ToList().IndexOf("--model") + 1]);
        Assert.Equal(e.Location.ConfigPath, spec.Args[spec.Args.ToList().IndexOf("--config") + 1]);
        Assert.Equal("0.8", spec.Args[spec.Args.ToList().IndexOf("--length_scale") + 1]);
        var pcm = PcmWavData.TryParse(o.Wav)!;
        Assert.Equal(22050, pcm.SampleRate);
        Assert.Equal(LipSyncSource.ApproximateEnvelope, o.LipSync);
        Assert.False(File.Exists(spec.OutputFile));          // the temp file is removed
    }

    [Theory]
    [InlineData(0.1, "2")]
    [InlineData(10, "0.5")]
    [InlineData(1, "1")]
    public void The_speaking_rate_is_clamped_to_a_sane_length_scale(double rate, string expected)
    {
        var args = Engine(new FakeRunner()).BuildArgs("out.wav", rate);
        Assert.Equal(expected, args[args.ToList().IndexOf("--length_scale") + 1]);
    }

    [Fact]
    public void PrepareText_joins_lines_drops_control_characters_and_keeps_Devanagari_and_English()
    {
        Assert.Equal("मेरा नाम वाणी है. My name is Vaani.", PiperEngine.PrepareText("  मेरा नाम\tवाणी है.\r\n\r\nMy name\u0007 is   Vaani.  "));
        Assert.Equal("", PiperEngine.PrepareText("  \r\n\t "));
        Assert.Equal("", PiperEngine.PrepareText(null));
    }

    [Fact]
    public async Task Not_installed_empty_text_a_failed_start_a_bad_exit_and_no_audio_are_each_a_typed_failure()
    {
        var none = await Assert.ThrowsAsync<PiperException>(() => Engine(new FakeRunner(), installed: false).SynthesizeAsync("hello", 1, default));
        Assert.Equal(PiperFailure.NotInstalled, none.Failure);

        var empty = await Assert.ThrowsAsync<PiperException>(() => Engine(new FakeRunner()).SynthesizeAsync("  \n ", 1, default));
        Assert.Equal(PiperFailure.EmptyText, empty.Failure);

        var start = await Assert.ThrowsAsync<PiperException>(() => Engine(new FakeRunner { Throw = true }).SynthesizeAsync("hello", 1, default));
        Assert.Equal(PiperFailure.StartFailed, start.Failure);

        var exit = await Assert.ThrowsAsync<PiperException>(() => Engine(new FakeRunner { ExitCode = 3, StdErr = "model is broken" }).SynthesizeAsync("hello", 1, default));
        Assert.Equal(PiperFailure.ExitCode, exit.Failure);
        Assert.Contains("3", exit.Message); Assert.Contains("model is broken", exit.Message);

        var silent = await Assert.ThrowsAsync<PiperException>(() => Engine(new FakeRunner { WriteWav = false }).SynthesizeAsync("hello", 1, default));
        Assert.Equal(PiperFailure.NoAudio, silent.Failure);
    }

    [Fact]
    public async Task Cancelling_reaches_the_runner_which_kills_the_process_and_the_engine_throws_cancelled()
    {
        var r = new FakeRunner { Block = new TaskCompletionSource() };
        using var cts = new CancellationTokenSource();
        var run = Engine(r).SynthesizeAsync("a long sentence", 1, cts.Token);
        await Task.Delay(50);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.True(r.Cancelled);
    }

    // ---- voice output (Piper first, Windows voice as the announced fallback) ----

    private sealed class Eng(TtsEngineKind k) : ISpeechSynthEngine
    {
        public int Calls; public TtsEngineKind Kind => k;
        public Task<SynthOutput> SynthesizeAsync(VoiceInfo v, string t, double r, CancellationToken ct)
        { Calls++; return Task.FromResult(new SynthOutput(PcmWavData.Build(new short[1600], 16000), Array.Empty<TtsTimingEvent>())); }
    }
    private sealed class Cat : IVoiceCatalog
    {
        public VoiceInventory Probe() => new(new[] { new VoiceInfo(TtsEngineKind.OneCore, "id-1", "Microsoft Kalpana", "hi-IN", "Female"), new VoiceInfo(TtsEngineKind.OneCore, "id-2", "Microsoft Zira", "en-US", "Female") });
    }
    private sealed class Player : IWavPlayer
    {
        public readonly List<byte[]> Played = new(); public int Stops; public PlayEnd End = PlayEnd.Finished;
        public Task<PlayResult> PlayAsync(byte[] w, double v, Action<double>? p, CancellationToken ct) { Played.Add(w); p?.Invoke(1.0); return Task.FromResult(new PlayResult(End, null)); }
        public void Stop() => Stops++;
    }

    private (PiperVoiceOutput V, Eng Windows, Player P, List<string> Notices) Output(VoiceEngineChoice choice, Func<PiperEngine?> source)
    {
        var win = new Eng(TtsEngineKind.OneCore); var p = new Player();
        var v = new PiperVoiceOutput(new WindowsVoiceOutput(new Cat(), new[] { win }, p), p, () => choice, source);
        var notices = new List<string>(); v.EngineNotice += notices.Add;
        return (v, win, p, notices);
    }

    [Theory]
    [InlineData("piper", VoiceEngineChoice.Piper)]
    [InlineData(" Piper ", VoiceEngineChoice.Piper)]
    [InlineData("windows", VoiceEngineChoice.Windows)]
    [InlineData("", VoiceEngineChoice.Windows)]
    [InlineData(null, VoiceEngineChoice.Windows)]
    [InlineData("unknown-voice", VoiceEngineChoice.Windows)]
    public void The_setting_value_picks_the_engine_and_anything_unknown_is_the_Windows_voice(string? raw, VoiceEngineChoice expected) =>
        Assert.Equal(expected, PiperVoiceOutput.ParseChoice(raw));

    [Fact]
    public async Task With_the_Windows_choice_Piper_is_never_started()
    {
        var r = new FakeRunner();
        var (v, win, _, notices) = Output(VoiceEngineChoice.Windows, () => Engine(r));
        Assert.True(await v.SpeakAsync("hello", new VoiceSpeakOptions(Language: LanguageCode.English)));
        Assert.Empty(r.Specs); Assert.Equal(1, win.Calls); Assert.Empty(notices);
    }

    [Fact]
    public async Task With_the_Piper_choice_the_piper_audio_is_played_and_the_Windows_voice_stays_silent()
    {
        var r = new FakeRunner();
        var (v, win, p, notices) = Output(VoiceEngineChoice.Piper, () => Engine(r));
        var rep = await v.SpeakDetailedAsync("नमस्ते", new VoiceSpeakOptions(Language: LanguageCode.Hindi), default);
        Assert.True(rep.Ok); Assert.Equal("Piper", rep.Engine); Assert.Null(rep.NoticeCode);
        Assert.Single(r.Specs); Assert.Equal(0, win.Calls); Assert.Single(p.Played); Assert.Empty(notices);
        Assert.Equal(22050, PcmWavData.TryParse(p.Played[0])!.SampleRate);
    }

    [Fact]
    public async Task When_Piper_is_not_installed_the_Windows_voice_speaks_and_the_person_is_told_once_not_silently_swapped()
    {
        var (v, win, _, notices) = Output(VoiceEngineChoice.Piper, () => null);
        var rep = await v.SpeakDetailedAsync("hello", new VoiceSpeakOptions(Language: LanguageCode.English), default);
        Assert.True(rep.Ok); Assert.Equal("Windows", rep.Engine);
        Assert.Equal("piper:notinstalled:windows", rep.NoticeCode);
        Assert.StartsWith("not installed", rep.Reason);
        Assert.Equal(1, win.Calls);
        await v.SpeakAsync("again", new VoiceSpeakOptions(Language: LanguageCode.English));
        Assert.Equal(new[] { "piper:notinstalled:windows" }, notices);       // the same notice is not repeated for every sentence
        Assert.NotNull(v.LastFailureReason);
    }

    [Fact]
    public async Task A_failing_piper_run_falls_back_to_the_Windows_voice_with_the_failure_in_the_notice()
    {
        var (v, win, _, notices) = Output(VoiceEngineChoice.Piper, () => Engine(new FakeRunner { ExitCode = 1, StdErr = "boom" }));
        var rep = await v.SpeakDetailedAsync("hello", new VoiceSpeakOptions(Language: LanguageCode.English), default);
        Assert.Equal("piper:exitcode:windows", rep.NoticeCode);
        Assert.Contains("boom", rep.Reason);
        Assert.Equal(1, win.Calls); Assert.Equal(new[] { "piper:exitcode:windows" }, notices);
    }

    [Fact]
    public async Task Stop_kills_the_running_piper_process_stops_the_player_and_reports_stopped_not_failed()
    {
        var r = new FakeRunner { Block = new TaskCompletionSource() };
        var (v, win, p, notices) = Output(VoiceEngineChoice.Piper, () => Engine(r));
        var speak = v.SpeakDetailedAsync("a long sentence", new VoiceSpeakOptions(Language: LanguageCode.English), default);
        await Task.Delay(50);
        v.Stop();
        var rep = await speak.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(r.Cancelled);
        Assert.True(rep.Stopped); Assert.False(rep.Ok);
        Assert.Equal(0, win.Calls); Assert.Empty(notices);          // a stop is not a failure: no fallback voice, no notice
        Assert.True(p.Stops >= 1);
    }

    /// <summary>Real piper.exe, only when the person installed it (VAANI_MODELS_DIR or the default models folder has the Piper layout); otherwise this test has nothing to prove and returns.</summary>
    [Fact]
    public async Task Installed_piper_speaks_hindi_and_mixed_text_for_real()
    {
        var where = PiperLocator.Locate(Environment.GetEnvironmentVariable("VAANI_PIPER_TEST_MODELS"));
        if (!where.Available) return;
        var engine = new PiperEngine(where);
        foreach (var text in new[] { "नमस्ते, मेरा नाम वाणी है।", "आज का मौसम अच्छा है, today is a good day." })
        {
            var o = await engine.SynthesizeAsync(text, 1.0, default);
            var pcm = PcmWavData.TryParse(o.Wav)!;
            Assert.True(pcm.Seconds > 1.0, text);
            Assert.True(pcm.Samples.Max(s => Math.Abs((int)s)) > 2000, "silent audio");
        }
    }
}
