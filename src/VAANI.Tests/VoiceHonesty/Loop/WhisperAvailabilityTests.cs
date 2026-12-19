// VX-a: the speech-to-text preflight of WhisperNetTranscriber (no model is loaded, no download, no microphone).
using VAANI.App.Interact;
using VAANI.Native.Mic;
using VAANI.Native.Stt;
using VAANI.Wiring.Voice;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.VoiceHonesty.Loop;

public class WhisperAvailabilityTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-vx-" + Guid.NewGuid().ToString("N"));
    public WhisperAvailabilityTests(ITestOutputHelper o) { _out = o; Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private static readonly Func<WhisperRuntimeProbe> RuntimeThere = () => new(true, "C:\\app\\runtimes\\win-x64\\whisper.dll");
    private static WhisperNetTranscriber With(string? path, Func<WhisperRuntimeProbe>? rt = null)
        => new(k => k == WhisperNetTranscriber.SettingModelPath ? path : null, rt);

    /// <summary>A file with a genuine ggml header (magic, n_vocab 51865, n_audio_ctx 1500, n_audio_state 384) padded to <paramref name="size"/>.</summary>
    private string Ggml(string name, long size = 2 * 1024 * 1024, uint magic = WhisperNetTranscriber.GgmlMagic, int vocab = 51865, int audioState = 384)
    {
        var p = Path.Combine(_dir, name);
        using var fs = File.Create(p);
        var h = new byte[48];
        BitConverter.GetBytes(magic).CopyTo(h, 0); BitConverter.GetBytes(vocab).CopyTo(h, 4);
        BitConverter.GetBytes(1500).CopyTo(h, 8); BitConverter.GetBytes(audioState).CopyTo(h, 12);
        fs.Write(h, 0, h.Length); fs.SetLength(size);
        return p;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_setting_is_NotConfigured_with_the_REAL_runtime_probe(string? setting)
    {
        var r = With(setting).Probe();                           // default constructor path: real ProbeRuntime
        Assert.Equal(SttProbeKind.NotConfigured, r.Kind);
        Assert.Contains("stt.model.path", r.Reason);
        Assert.Null(r.ModelPath);
    }

    [Fact]
    public void A_missing_file_is_ModelMissing_with_the_REAL_runtime_probe_and_names_the_path()
    {
        var p = Path.Combine(_dir, "ggml-none.bin");
        var r = With(p).Probe();
        Assert.Equal(SttProbeKind.ModelMissing, r.Kind);
        Assert.Contains(p, r.Reason); Assert.Equal(p, r.ModelPath);
    }

    [Fact]
    public void What_the_real_runtime_probe_finds_on_this_machine_is_reported_honestly()
    {
        var probe = WhisperNetTranscriber.ProbeRuntime();
        _out.WriteLine($"Whisper native runtime probe on this machine: Found={probe.Found}; {probe.Detail}");
        var t = With(Ggml("ggml-real-header.bin"));              // a valid model file, real runtime probe
        var r = t.Probe();
        _out.WriteLine($"Probe with a valid ggml header file: {r.Kind}: {r.Reason}");
        if (probe.Found) Assert.Equal(SttProbeKind.Installed, r.Kind);
        else
        {
            Assert.Equal(SttProbeKind.RuntimeMissing, r.Kind);
            Assert.Contains("Whisper.net.Runtime", r.Reason);
            Assert.Contains("whisper.dll", r.Reason);
        }
    }

    [Fact]
    public void A_valid_model_and_a_found_runtime_is_Installed()
    {
        var p = Ggml("ggml-ok.bin");
        var r = With(p, RuntimeThere).Probe();
        Assert.Equal(SttProbeKind.Installed, r.Kind); Assert.Null(r.Reason); Assert.Equal(p, r.ModelPath);
    }

    [Fact]
    public void A_valid_model_without_the_native_library_is_RuntimeMissing()
    {
        var r = With(Ggml("ggml-ok.bin"), () => new(false, "whisper.dll not found")).Probe();
        Assert.Equal(SttProbeKind.RuntimeMissing, r.Kind); Assert.Equal("whisper.dll not found", r.Reason);
    }

    [Fact]
    public void A_model_problem_is_reported_before_a_runtime_problem()
    {
        var r = With(Path.Combine(_dir, "nope.bin"), () => new(false, "no runtime")).Probe();
        Assert.Equal(SttProbeKind.ModelMissing, r.Kind);
    }

    [Fact]
    public void Garbage_zero_bytes_are_ModelInvalid()
    {
        var p = Path.Combine(_dir, "zeros.bin"); File.WriteAllBytes(p, new byte[2 * 1024 * 1024]);
        var r = With(p, RuntimeThere).Probe();
        Assert.Equal(SttProbeKind.ModelInvalid, r.Kind); Assert.Contains("wrong magic", r.Reason);
    }

    [Fact]
    public void A_tiny_or_truncated_file_is_ModelInvalid()
    {
        var p = Path.Combine(_dir, "tiny.bin"); File.WriteAllBytes(p, new byte[10]);
        var r = With(p, RuntimeThere).Probe();
        Assert.Equal(SttProbeKind.ModelInvalid, r.Kind); Assert.Contains("cut off", r.Reason);
        var empty = Path.Combine(_dir, "empty.bin"); File.WriteAllBytes(empty, Array.Empty<byte>());
        Assert.Equal(SttProbeKind.ModelInvalid, With(empty, RuntimeThere).Probe().Kind);
    }

    [Fact]
    public void A_GGUF_file_is_refused_because_Whisper_net_loads_ggml_files_only()
    {
        var r = With(Ggml("model.gguf", magic: 0x46554747), RuntimeThere).Probe();
        Assert.Equal(SttProbeKind.ModelInvalid, r.Kind); Assert.Contains("GGUF", r.Reason);
    }

    [Fact]
    public void A_ggml_file_of_another_kind_of_model_is_ModelInvalid()
    {
        var r = With(Ggml("llama.bin", vocab: 32000), RuntimeThere).Probe();    // a llama-sized vocabulary is not a Whisper model
        Assert.Equal(SttProbeKind.ModelInvalid, r.Kind); Assert.Contains("n_vocab 32000", r.Reason);
    }

    [Fact]
    public void The_result_is_cached_on_path_length_and_write_time_and_the_runtime_is_probed_once()
    {
        var probes = 0;
        var p = Ggml("ggml-c.bin");
        var t = With(p, () => { probes++; return new(true, "x"); });
        for (var i = 0; i < 5; i++) Assert.Equal(SttProbeKind.Installed, t.Probe().Kind);
        Assert.Equal(1, probes);
        File.Delete(p);                                           // the file vanished: the cache must not hide it
        Assert.Equal(SttProbeKind.ModelMissing, t.Probe().Kind);
        File.WriteAllBytes(p, new byte[3 * 1024 * 1024]);          // replaced by garbage of another length
        Assert.Equal(SttProbeKind.ModelInvalid, t.Probe().Kind);
        Ggml("ggml-c.bin", size: 4 * 1024 * 1024);                 // and by a good one again
        Assert.Equal(SttProbeKind.Installed, t.Probe().Kind);
        Assert.Equal(1, probes);
        t.Recheck();
        Assert.Equal(2, probes);
    }

    [Fact]
    public void Changing_the_setting_is_seen_at_once()
    {
        var path = Path.Combine(_dir, "a.bin"); string? current = null;
        var t = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? current : null, RuntimeThere);
        Assert.Equal(SttProbeKind.NotConfigured, t.Probe().Kind);
        current = path; Assert.Equal(SttProbeKind.ModelMissing, t.Probe().Kind);
        Ggml("a.bin"); Assert.Equal(SttProbeKind.Installed, t.Probe().Kind);
    }

    [Fact]
    public void The_wiring_adapter_passes_kind_and_reason_through()
    {
        var a = new WhisperSttAvailability(With(Path.Combine(_dir, "none.bin")));
        Assert.Equal(SttAvailabilityKind.ModelMissing, a.Availability.Kind);
        Assert.Contains("does not exist", a.Availability.Reason);
        Assert.False(a.Availability.IsAvailable);
        var ok = new WhisperSttAvailability(With(Ggml("ok.bin"), RuntimeThere));
        Assert.True(ok.Availability.IsAvailable);
        Assert.Equal(SttAvailabilityKind.RuntimeMissing, new WhisperSttAvailability(With(Ggml("ok2.bin"), () => new(false, "gone"))).Recheck().Kind);
    }

    [Fact]
    public async Task Transcribing_without_a_model_still_fails_honestly_through_the_wav_interface()
    {
        IWavTranscriber t = With(null);
        var wav = WavAudio.EncodePcm16(new float[16000], 16000);
        var r = await t.TranscribeWavAsync(wav, "en", "auto", CancellationToken.None);
        Assert.False(r.Succeeded);
        Assert.StartsWith("speech model not installed:", r.Error);
    }

    [Fact]
    public void The_microphone_gets_one_engine_and_never_silently_loses_it()
    {
        var mic = new NAudioMicrophoneInput();
        Assert.False(mic.HasTranscriber);
        Assert.True(mic.AttachTranscriber(With(null)));
        Assert.True(mic.HasTranscriber);
        Assert.False(mic.AttachTranscriber(With(null)));
    }

    [Theory]
    [InlineData("en", "en", "lang=en")]
    [InlineData("hi", "hi", "lang=hi")]
    [InlineData("hinglish", "hi", "lang=hi;hinglish-best-effort")]
    [InlineData("hi-Latn", "hi", "lang=hi;hinglish-best-effort")]
    public void The_three_languages_map_to_whisper_codes_and_hinglish_is_labelled_best_effort(string tag, string whisper, string label)
    {
        var (w, l) = WhisperNetTranscriber.MapLanguage(tag);
        Assert.Equal(whisper, w); Assert.Equal(label, l);
    }
}
