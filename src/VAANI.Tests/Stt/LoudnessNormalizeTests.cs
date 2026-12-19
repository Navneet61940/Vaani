using VAANI.Native.Stt;
using Xunit;

namespace VAANI.Tests.Stt;

public sealed class LoudnessNormalizeTests
{
    [Fact] public void A_quiet_clip_is_raised_to_about_half_scale()
    {
        var q = Enumerable.Range(0, 1600).Select(i => 0.05f * MathF.Sin(i / 10f)).ToArray();
        var n = WhisperNetTranscriber.NormalizeLoudness(q);
        Assert.InRange(n.Max(), 0.45f, 0.55f); Assert.True(n.All(v => Math.Abs(v) < 1f));
    }
    [Fact] public void A_loud_clip_and_near_silence_are_left_alone()
    {
        var loud = new[] { 0.6f, -0.5f, 0.1f }; var hiss = new[] { 0.004f, -0.003f };
        Assert.Same(loud, WhisperNetTranscriber.NormalizeLoudness(loud)); Assert.Same(hiss, WhisperNetTranscriber.NormalizeLoudness(hiss));
    }
}