using VAANI.Wiring.Voice;
using Xunit;
namespace VAANI.Tests.Voice;

public class SileroVoiceActivityTests
{
    private static string Model()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "tools", "models", "silero_vad.onnx"))) d = d.Parent;
        return d is null ? "" : Path.Combine(d.FullName, "tools", "models", "silero_vad.onnx");
    }
    private static short[] Wav(string name)
    {
        var b = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
        var pcm = new short[(b.Length - 44) / 2]; Buffer.BlockCopy(b, 44, pcm, 0, pcm.Length * 2); return pcm;
    }
    private static (int speechBlocks, int blocks) Run(SileroVoiceActivity v, short[] pcm)
    {
        int s = 0, n = 0;
        for (var i = 0; i + 320 <= pcm.Length; i += 320) { n++; if (v.IsSpeech(pcm[i..(i + 320)])) s++; }
        return (s, n);
    }

    [Fact]
    public void A_missing_model_gives_null_so_the_loudness_detector_stays()
    {
        Assert.Null(SileroVoiceActivity.TryCreate(null));
        Assert.Null(SileroVoiceActivity.TryCreate(@"C:\no\such\model.onnx"));
    }

    [Fact]
    public void Silence_and_quiet_noise_are_not_speech()
    {
        using var v = SileroVoiceActivity.TryCreate(Model())!;
        var rnd = new Random(3); var noise = new short[16000 * 3];
        for (var i = 0; i < noise.Length; i++) noise[i] = (short)rnd.Next(-300, 300);
        var (s, n) = Run(v, noise);
        Assert.True(s * 20 < n, $"{s}/{n} blocks of noise were called speech");
        var (s2, n2) = Run(v, new short[16000 * 2]);
        Assert.Equal(0, s2);
    }

    [Fact]
    public void A_spoken_sentence_is_speech_even_when_it_is_recorded_very_quietly()
    {
        using var v = SileroVoiceActivity.TryCreate(Model())!;
        var pcm = Wav("speech_en_16k.wav");
        var (s, n) = Run(v, pcm);
        Assert.True(s * 100 >= n * 40, $"only {s}/{n} blocks were speech");
        using var q = SileroVoiceActivity.TryCreate(Model())!;
        var quiet = pcm.Select(x => (short)(x / 12)).ToArray();   // the remote-audio microphone measured peaks of 0.04 against 0.29
        var (sq, nq) = Run(q, quiet);
        Assert.True(sq * 100 >= nq * 30, $"quiet: only {sq}/{nq} blocks were speech (the loudness detector would find {quiet.Count(x => Math.Abs(x) > 650)} loud samples)");
    }
}
