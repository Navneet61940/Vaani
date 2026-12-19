using System;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using VAANI.Shell.Theme;
using Xunit;

namespace VAANI.Tests.Ux.Stage;

/// <summary>Pure rules of the stage subtitle, the breathing glow and the mic level ring; plus the stage strings in all three languages.</summary>
public sealed class StageCaptionAndGlowTests
{
    [Theory]
    [InlineData("", 6.0)]
    [InlineData("Yes, I am here.", 6.0)]
    [InlineData("A reply that is exactly sixty characters long, give or take.", 7.0)]
    public void Subtitle_holds_6_to_8_seconds_by_length(string text, double expected) =>
        Assert.Equal(expected, StageCaptionRules.HoldFor(text).TotalSeconds, 1);

    [Fact]
    public void Long_subtitle_hold_is_capped_at_8_seconds() =>
        Assert.Equal(8.0, StageCaptionRules.HoldFor(new string('x', 900)).TotalSeconds, 3);

    [Fact]
    public void Fades_are_within_the_150_to_250_ms_motion_band()
    {
        Assert.InRange(StageCaptionRules.FadeIn.TotalMilliseconds, 150, 250);
        Assert.InRange(StageCaptionRules.FadeOut.TotalMilliseconds, 150, 250);
    }

    [Theory]
    [InlineData("kal ka", "Hello", true, StageCaptionSource.Live)]      // the user's live words win
    [InlineData("kal ka", "", false, StageCaptionSource.Live)]
    [InlineData("", "Hello", true, StageCaptionSource.Reply)]
    [InlineData("  ", "Hello", true, StageCaptionSource.Reply)]
    [InlineData("", "Hello", false, StageCaptionSource.None)]           // hold ran out
    [InlineData("", "", true, StageCaptionSource.None)]
    [InlineData(null, null, true, StageCaptionSource.None)]
    public void Caption_shows_live_words_then_the_reply_then_nothing(string? live, string? reply, bool hold, StageCaptionSource expected) =>
        Assert.Equal(expected, StageCaptionRules.Decide(live, reply, hold));

    [Fact]
    public void Glow_tempo_and_brightness_follow_the_presence_state()
    {
        var idle = StageGlowSpec.For(AvatarState.Idle, false);
        var listening = StageGlowSpec.For(AvatarState.Listening, false);
        var thinking = StageGlowSpec.For(AvatarState.Thinking, false);
        var speaking = StageGlowSpec.For(AvatarState.Speaking, false);
        var stopped = StageGlowSpec.For(AvatarState.Speaking, true);
        Assert.True(listening.MaxOpacity > idle.MaxOpacity, "listening is brighter than idle");
        Assert.True(thinking.PeriodSeconds < idle.PeriodSeconds, "thinking breathes tighter than idle");
        Assert.True(thinking.Violet > idle.Violet, "thinking leans violet");
        Assert.True(speaking.FollowsSpeech && !idle.FollowsSpeech);
        Assert.True(stopped.MaxOpacity < idle.MinOpacity && stopped.PeriodSeconds == 0, "E-STOP: dim and still");
        foreach (AvatarState s in Enum.GetValues(typeof(AvatarState)))
        {
            var g = StageGlowSpec.For(s, false);
            Assert.InRange(g.MinOpacity, 0, g.MaxOpacity); Assert.InRange(g.MaxOpacity, 0, 1);
        }
    }

    [Fact]
    public void Glow_follows_the_speech_envelope_and_clamps_bad_levels()
    {
        var s = StageGlowSpec.For(AvatarState.Speaking, false);
        Assert.Equal(s.MinOpacity, s.ForEnvelope(0), 6);
        Assert.Equal(s.MaxOpacity, s.ForEnvelope(1), 6);
        Assert.True(s.ForEnvelope(0.5) > s.ForEnvelope(0.1));
        Assert.Equal(s.MinOpacity, s.ForEnvelope(double.NaN), 6);
        Assert.Equal(s.MaxOpacity, s.ForEnvelope(7), 6);
    }

    [Fact]
    public void Mic_level_ring_grows_with_the_level_and_clamps()
    {
        Assert.Equal(1.0, MicLevelToScaleConverter.Scale(0), 6);
        Assert.Equal(1.0 + MicLevelToScaleConverter.MaxGrow, MicLevelToScaleConverter.Scale(1), 6);
        Assert.Equal(1.0, MicLevelToScaleConverter.Scale(double.NaN), 6);
        Assert.Equal(1.0 + MicLevelToScaleConverter.MaxGrow, MicLevelToScaleConverter.Scale(3), 6);
        Assert.True(MicLevelToOpacityConverter.Opacity(0.6) > MicLevelToOpacityConverter.Opacity(0.1));
        Assert.Equal(PulseMode.Working, new MicStateToPulseConverter().Convert(VAANI.Shell.ViewModels.MicState.Listening, typeof(PulseMode), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(PulseMode.Stopped, new MicStateToPulseConverter().Convert(VAANI.Shell.ViewModels.MicState.Off, typeof(PulseMode), null!, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("stage.ai")]
    [InlineData("stage.model.none")]
    [InlineData("stage.state.idle")]
    [InlineData("stage.state.listening")]
    [InlineData("stage.state.thinking")]
    [InlineData("stage.state.speaking")]
    [InlineData("stage.state.working")]
    [InlineData("talk.empty.hint")]
    public void Stage_strings_exist_in_English_Hindi_and_Hinglish(string key)
    {
        Assert.True(UiText.Has(key));
        Assert.False(string.IsNullOrWhiteSpace(UiText.Get(key, UiLanguage.English)));
        Assert.False(string.IsNullOrWhiteSpace(UiText.Hindi(key)));
        Assert.False(string.IsNullOrWhiteSpace(UiText.HinglishText(key)));
        foreach (AvatarState s in Enum.GetValues(typeof(AvatarState)))
            Assert.True(UiText.Has("stage.state." + s.ToString().ToLowerInvariant()), "missing stage.state for " + s);
    }

    [Fact]
    public void Hindi_state_words_are_Devanagari()
    {
        foreach (var key in new[] { "stage.state.listening", "stage.state.thinking", "talk.empty.hint" })
            Assert.Contains(UiText.Hindi(key), ch => ch >= 'ऀ' && ch <= 'ॿ');
    }
}
