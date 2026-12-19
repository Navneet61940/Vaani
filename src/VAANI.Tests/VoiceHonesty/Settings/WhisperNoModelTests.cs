// VX-c: the REAL WhisperNetTranscriber with no model (nothing is loaded, no microphone, no network).
using VAANI.Native.Stt;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.VoiceHonesty.Settings;

public class WhisperNoModelTests
{
    private readonly ITestOutputHelper _out;
    public WhisperNoModelTests(ITestOutputHelper o) => _out = o;

    private static WhisperNetTranscriber T(string? path, bool runtimeFound = true) =>
        new(k => k == WhisperNetTranscriber.SettingModelPath ? path : null, () => new WhisperRuntimeProbe(runtimeFound, runtimeFound ? "fake whisper.dll" : "no whisper.dll in the app folder"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_setting_is_NotConfigured_and_transcription_is_a_typed_failure(string? path)
    {
        using var t = T(path);
        Assert.Equal(SttProbeKind.NotConfigured, t.Probe().Kind);
        Assert.Contains("stt.model.path", t.Probe().Reason);
        var r = await t.TranscribeSamplesAsync(new float[16000], "en");
        Assert.False(r.Succeeded); Assert.Contains("speech model not installed", r.Error); Assert.Contains("'stt.model.path' is empty", r.Error);
    }

    [Fact]
    public async Task A_path_that_does_not_exist_is_ModelMissing_with_the_path_in_the_reason()
    {
        var path = Path.Combine(Path.GetTempPath(), "vxc-nope-" + Guid.NewGuid().ToString("N"), "ggml-small.bin");
        using var t = T(path);
        var p = t.Probe();
        Assert.Equal(SttProbeKind.ModelMissing, p.Kind); Assert.Contains(path, p.Reason); Assert.Equal(path, p.ModelPath);
        var r = await t.TranscribeSamplesAsync(new float[16000], "hi");
        Assert.False(r.Succeeded); Assert.Contains("speech model not installed", r.Error); Assert.Contains(path, r.Error);
    }

    [Fact]
    public void Both_the_model_less_self_test_and_the_wav_path_stay_honest()
    {
        using var t = T(null);
        var (ok, detail) = t.SelfTestAsync().GetAwaiter().GetResult();
        Assert.True(ok, detail); Assert.Contains("model missing reported honestly", detail);
    }

    [Fact]
    public void A_truncated_or_foreign_file_is_ModelInvalid_never_Installed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vxc-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var tiny = Path.Combine(dir, "tiny.bin"); File.WriteAllBytes(tiny, new byte[10]);
            Assert.Equal(SttProbeKind.ModelInvalid, T(tiny).Probe().Kind);
            var junk = Path.Combine(dir, "junk.bin"); File.WriteAllBytes(junk, new byte[2 * 1024 * 1024]);
            var pj = T(junk).Probe(); Assert.Equal(SttProbeKind.ModelInvalid, pj.Kind); Assert.Contains("magic", pj.Reason);
            var gguf = Path.Combine(dir, "x.gguf"); var b = new byte[2 * 1024 * 1024]; "GGUF"u8.CopyTo(b); File.WriteAllBytes(gguf, b);
            Assert.Contains("GGUF", T(gguf).Probe().Reason);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_good_header_with_no_native_runtime_is_RuntimeMissing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vxc-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var f = Path.Combine(dir, "ggml-base.bin"); var b = new byte[2 * 1024 * 1024];
            BitConverter.GetBytes(WhisperNetTranscriber.GgmlMagic).CopyTo(b, 0); BitConverter.GetBytes(51865).CopyTo(b, 4);
            BitConverter.GetBytes(1500).CopyTo(b, 8); BitConverter.GetBytes(512).CopyTo(b, 12);
            File.WriteAllBytes(f, b);
            Assert.Equal(SttProbeKind.Installed, T(f, runtimeFound: true).Probe().Kind);
            var p = T(f, runtimeFound: false).Probe();
            Assert.Equal(SttProbeKind.RuntimeMissing, p.Kind); Assert.Contains("no whisper.dll", p.Reason);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Reports (not hides) what the native probe says on THIS machine. Whisper.net.Runtime is not referenced by any project, so a build output has no whisper.dll.</summary>
    [Fact]
    public void The_real_native_probe_agrees_with_the_files_on_disk_and_is_reported()
    {
        var rt = WhisperNetTranscriber.ProbeRuntime();
        var onDisk = Directory.EnumerateFiles(AppContext.BaseDirectory, "whisper.dll", SearchOption.AllDirectories).FirstOrDefault();
        _out.WriteLine($"ProbeRuntime: Found={rt.Found} Detail={rt.Detail}");
        _out.WriteLine($"whisper.dll under {AppContext.BaseDirectory}: {onDisk ?? "(none)"}");
        Assert.Equal(onDisk is not null || File.Exists(Whisper.net.LibraryLoader.RuntimeOptions.LibraryPath ?? ""), rt.Found);
        if (!rt.Found) Assert.Contains("whisper.dll", rt.Detail);
    }
}
