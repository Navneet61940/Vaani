using VAANI.Native.Stt;
using Xunit;

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace VAANI.Tests.Native.Stt;

public class WavAudioTests
{
    private static float[] Tone(int rate, double hz, double sec, double amp = 0.5)
    {
        var a = new float[(int)(rate * sec)];
        for (int i = 0; i < a.Length; i++) a[i] = (float)(amp * Math.Sin(2 * Math.PI * hz * i / rate));
        return a;
    }

    [Fact]
    public void Pcm16_mono_16k_roundtrips_without_resampling()
    {
        var src = Tone(16000, 300, 0.5);
        var back = WavAudio.ToWhisperInput(WavAudio.EncodePcm16(src, 16000), out var info);
        Assert.Equal(16000, info.SampleRate); Assert.Equal(1, info.Channels);
        Assert.Equal(src.Length, back.Length);
        for (int i = 0; i < src.Length; i += 97) Assert.InRange(back[i] - src[i], -0.001, 0.001);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(8000)]
    [InlineData(22050)]
    public void Resamples_any_rate_to_16k_with_right_length_and_energy(int rate)
    {
        var s = WavAudio.ToWhisperInput(WavAudio.EncodePcm16(Tone(rate, 200, 1.0), rate), out var info);
        Assert.Equal(rate, info.SampleRate);
        Assert.InRange(s.Length, 15998, 16002);
        double rms = Math.Sqrt(s.Sum(v => (double)v * v) / s.Length);
        Assert.InRange(rms, 0.30, 0.40);
    }

    [Fact]
    public void Stereo_is_averaged_to_mono()
    {
        var st = new float[2000];
        for (int i = 0; i < 1000; i++) { st[2 * i] = 0.8f; st[2 * i + 1] = 0.2f; }
        var m = WavAudio.DecodeMono(WavAudio.EncodePcm16(st, 16000, 2), out var info);
        Assert.Equal(2, info.Channels); Assert.Equal(1000, m.Length);
        Assert.InRange(m[10], 0.499, 0.501);
    }

    [Fact]
    public void Garbage_bytes_are_rejected_with_typed_error()
    {
        Assert.Throws<WavFormatException>(() => WavAudio.DecodeMono(new byte[100], out _));
        Assert.Throws<WavFormatException>(() => WavAudio.DecodeMono(new byte[10], out _));
    }
}

public class WhisperNetTranscriberTests
{
    private static WhisperNetTranscriber With(string? path)
        => new(k => k == WhisperNetTranscriber.SettingModelPath ? path : null);

    private static byte[] Wav(double sec = 1.0)
    {
        var a = new float[(int)(16000 * sec)];
        for (int i = 0; i < a.Length; i++) a[i] = (float)(0.3 * Math.Sin(i * 0.1));
        return WavAudio.EncodePcm16(a, 16000);
    }

    [Fact]
    public async Task Missing_model_file_fails_honestly_with_expected_path()
    {
        var p = Path.Combine(Path.GetTempPath(), "vaani-no-such-model-" + Guid.NewGuid().ToString("N") + ".bin");
        var r = await With(p).TranscribeWavAsync(Wav(), "en");
        Assert.False(r.Succeeded); Assert.Equal("", r.Transcript); Assert.Equal(0, r.Confidence);
        Assert.StartsWith("speech model not installed:", r.Error);
        Assert.Contains(p, r.Error);
    }

    [Fact]
    public async Task Empty_setting_fails_honestly_and_names_the_setting()
    {
        var r = await With(null).TranscribeWavAsync(Wav(), "hi");
        Assert.False(r.Succeeded);
        Assert.Contains("stt.model.path", r.Error);
    }

    [Fact]
    public async Task Unreadable_audio_is_reported_not_faked()
    {
        var r = await With(null).TranscribeWavAsync(new byte[200], "en");
        Assert.False(r.Succeeded);
        Assert.StartsWith("audio not readable", r.Error);
    }

    [Fact]
    public async Task Garbage_model_file_reports_engine_failure_not_text()
    {
        var f = Path.Combine(Path.GetTempPath(), "vaani-fake-" + Guid.NewGuid().ToString("N") + ".bin");
        await File.WriteAllBytesAsync(f, new byte[4096]);
        try
        {
            var r = await With(f).TranscribeWavAsync(Wav(), "en");
            Assert.False(r.Succeeded); Assert.Equal("", r.Transcript);
            Assert.StartsWith("speech engine failed to run", r.Error);
        }
        finally { File.Delete(f); }
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("en-US", "en")]
    [InlineData("hi", "hi")]
    [InlineData("hi-IN", "hi")]
    [InlineData("hinglish", "hi")]
    [InlineData("auto", "hi")]   // owner 2026-12-13: no auto-detect, "auto" / empty / unknown = Hinglish (hi)
    [InlineData("", "hi")]
    [InlineData("fr", "hi")]
    public void Language_tags_map_to_whisper_codes(string tag, string expected)
        => Assert.Equal(expected, WhisperNetTranscriber.MapLanguage(tag).WhisperLang);

    [Fact]
    public void Hinglish_is_labelled_best_effort_and_en_hi_are_not()
    {
        Assert.Contains("hinglish-best-effort", WhisperNetTranscriber.MapLanguage("hinglish").Label);
        Assert.DoesNotContain("hinglish", WhisperNetTranscriber.MapLanguage("hi").Label);
    }

    [Fact]
    public async Task Too_short_audio_is_refused_when_model_exists()
    {
        var f = Path.Combine(Path.GetTempPath(), "vaani-fake-" + Guid.NewGuid().ToString("N") + ".bin");
        await File.WriteAllBytesAsync(f, new byte[16]);
        try
        {
            var r = await With(f).TranscribeSamplesAsync(new float[100], "en");
            Assert.False(r.Succeeded); Assert.Contains("too short", r.Error);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public async Task SelfTest_passes_without_a_model()
    {
        var (ok, detail) = await With(Path.Combine(Path.GetTempPath(), "vaani-absent.bin")).SelfTestAsync();
        Assert.True(ok, detail);
    }
}
