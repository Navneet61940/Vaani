using System;
using System.IO;
using VAANI.Native.Stt;
using Xunit;

namespace VAANI.Tests.VoiceHonesty.Settings;

/// <summary>A ggml model dropped into the app's models folder is found without a setting; an explicit setting always wins; no folder = the honest "not configured" answer.</summary>
public class DefaultModelFolderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-defmodel-" + Guid.NewGuid().ToString("N"));
    public DefaultModelFolderTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static string WriteGgml(string path, int extra = 2 * 1024 * 1024)
    {
        var b = new byte[extra];
        BitConverter.GetBytes(WhisperNetTranscriber.GgmlMagic).CopyTo(b, 0);
        BitConverter.GetBytes(51866).CopyTo(b, 4);   // n_vocab
        BitConverter.GetBytes(1280).CopyTo(b, 12);   // n_audio_state
        File.WriteAllBytes(path, b);
        return path;
    }
    private static WhisperRuntimeProbe RuntimeOk() => new(true, "fake whisper.dll");

    [Fact]
    public void Empty_setting_and_a_model_in_the_default_folder_is_installed()
    {
        var m = WriteGgml(Path.Combine(_dir, "ggml-test.bin"));
        using var t = new WhisperNetTranscriber(_ => null, RuntimeOk, new[] { _dir });
        var p = t.Probe();
        Assert.Equal(SttProbeKind.Installed, p.Kind);
        Assert.Equal(m, p.ModelPath);
    }

    [Fact]
    public void Explicit_setting_wins_over_the_default_folder()
    {
        WriteGgml(Path.Combine(_dir, "ggml-default.bin"));
        var other = Path.Combine(_dir, "elsewhere.bin");   // not a model: the explicit choice is judged on its own, never swapped
        File.WriteAllBytes(other, new byte[10]);
        using var t = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? other : null, RuntimeOk, new[] { _dir });
        var p = t.Probe();
        Assert.Equal(SttProbeKind.ModelInvalid, p.Kind);
        Assert.Equal(other, p.ModelPath);
    }

    [Fact]
    public void Empty_folder_or_no_folders_stays_not_configured_with_the_honest_reason()
    {
        using var t1 = new WhisperNetTranscriber(_ => null, RuntimeOk, new[] { _dir });
        Assert.Equal(SttProbeKind.NotConfigured, t1.Probe().Kind);
        using var t2 = new WhisperNetTranscriber(_ => null, RuntimeOk);
        Assert.Equal(SttProbeKind.NotConfigured, t2.Probe().Kind);
        using var t3 = new WhisperNetTranscriber(_ => null, RuntimeOk, new[] { Path.Combine(_dir, "does-not-exist") });
        Assert.Equal(SttProbeKind.NotConfigured, t3.Probe().Kind);
    }
}
