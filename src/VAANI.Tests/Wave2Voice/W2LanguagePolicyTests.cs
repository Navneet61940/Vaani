using VAANI.Core.Language;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests.Wave2Voice;

public class W2LanguagePolicyTests
{
    private static LanguagePacket P(VaaniAddressed a, double c, LanguageSwitchRequest sw = LanguageSwitchRequest.None, SpokenLanguage l = SpokenLanguage.English) =>
        new(l, sw, a, c, "model");

    private static WakeNameHit Hit(string text) => WakeNameMatcher.Find(text);

    [Theory]
    [InlineData("hey vaani what is the time")]
    [InlineData("हे वाणी समय बताओ")]
    [InlineData("vaani ji samay batao")]
    public void Addressed_Yes_HighConfidence_WithName_Fires(string text)
    {
        var d = LanguagePolicy.Decide(P(VaaniAddressed.Yes, 0.9), Hit(text), LanguageCode.Auto, text);
        Assert.True(d.AddressedToVaani);
        Assert.Equal("model", d.By);
    }

    [Fact]
    public void Addressed_Yes_ExactlyAtThreshold_Fires_JustBelow_DoesNot()
    {
        const string t = "hey vaani";
        Assert.True(LanguagePolicy.Decide(P(VaaniAddressed.Yes, LanguagePolicy.AddressedThreshold), Hit(t), LanguageCode.Auto, t).AddressedToVaani);
        Assert.False(LanguagePolicy.Decide(P(VaaniAddressed.Yes, LanguagePolicy.AddressedThreshold - 0.01), Hit(t), LanguageCode.Auto, t).AddressedToVaani);
    }

    [Theory]
    [InlineData("what is the time")]
    [InlineData("आज का मौसम बताओ")]
    [InlineData("mera status batao")]
    [InlineData("hey country, what time is it")]
    public void Addressed_Yes_WithoutName_NeverFires(string text)
    {
        var d = LanguagePolicy.Decide(P(VaaniAddressed.Yes, 1.0), Hit(text), LanguageCode.Auto, text);
        Assert.False(d.AddressedToVaani);
        Assert.Contains("wake name was not heard", d.Reason);
    }

    [Theory]
    [InlineData(VaaniAddressed.Unsure)]
    [InlineData(VaaniAddressed.No)]
    [InlineData((VaaniAddressed)42)]
    public void NotYes_NeverFires(VaaniAddressed a)
    {
        Assert.False(LanguagePolicy.Decide(P(a, 1.0), Hit("hey vaani"), LanguageCode.Auto, "hey vaani").AddressedToVaani);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteConfidence_CountsAsZero(double c)
    {
        var d = LanguagePolicy.Decide(P(VaaniAddressed.Yes, c, LanguageSwitchRequest.Hindi), Hit("hey vaani"), LanguageCode.Auto, "hey vaani");
        Assert.False(d.AddressedToVaani);
        Assert.False(d.SwitchApplied);
    }

    [Theory]
    [InlineData(LanguageSwitchRequest.English, LanguageCode.English)]
    [InlineData(LanguageSwitchRequest.Hindi, LanguageCode.Hindi)]
    [InlineData(LanguageSwitchRequest.Hinglish, LanguageCode.Hinglish)]
    public void Switch_Applies_AndWinsOverPreference(LanguageSwitchRequest sw, LanguageCode expected)
    {
        var d = LanguagePolicy.Decide(P(VaaniAddressed.Yes, 0.9, sw), Hit("vaani"), LanguageCode.English == expected ? LanguageCode.Hindi : LanguageCode.English, "x");
        Assert.True(d.SwitchApplied);
        Assert.Equal(expected, d.ReplyLanguage);
        Assert.Equal(expected, d.NewPreference);
    }

    [Fact]
    public void Switch_SaidToSomeoneElse_IsIgnored()
    {
        var d = LanguagePolicy.Decide(P(VaaniAddressed.No, 0.95, LanguageSwitchRequest.Hindi), WakeNameHit.None, LanguageCode.English, "beta hindi mein bolo");
        Assert.False(d.SwitchApplied);
        Assert.Equal(LanguageCode.English, d.ReplyLanguage);
        Assert.Null(d.NewPreference);
    }

    [Fact]
    public void Switch_LowConfidence_IsIgnored_UnsureWithHighConfidence_Applies()
    {
        Assert.False(LanguagePolicy.Decide(P(VaaniAddressed.Yes, LanguagePolicy.SwitchThreshold - 0.01, LanguageSwitchRequest.Hindi), WakeNameHit.None, LanguageCode.Auto, "x").SwitchApplied);
        Assert.True(LanguagePolicy.Decide(P(VaaniAddressed.Unsure, 0.8, LanguageSwitchRequest.Hindi), WakeNameHit.None, LanguageCode.Auto, "x").SwitchApplied);
    }

    [Fact]
    public void Switch_OutOfRangeEnum_IsNone()
    {
        Assert.False(LanguagePolicy.Decide(P(VaaniAddressed.Yes, 0.9, (LanguageSwitchRequest)99), WakeNameHit.None, LanguageCode.Auto, "x").SwitchApplied);
    }

    // Owner decision 2026-12-13 (no language auto-detect): the reply language is the person's setting. The packet's language and the marker
    // detector only describe the sentence; they never pick the reply. Was: ReplyLanguage_FromPacket_WhenNoPreference (packet language won
    // when the preference was Auto) and ReplyLanguage_PreferenceIsSticky_LowConfidenceUsesDetector (detector fallback).
    [Theory]
    [InlineData(SpokenLanguage.English)]
    [InlineData(SpokenLanguage.Hindi)]
    [InlineData(SpokenLanguage.Hinglish)]
    public void ReplyLanguage_IsNeverTakenFromThePacket_NoSettingMeansHinglish(SpokenLanguage l)
    {
        Assert.Equal(LanguageCode.Hinglish, LanguagePolicy.Decide(P(VaaniAddressed.Unsure, 0.6, l: l), WakeNameHit.None, LanguageCode.Auto, "zzz").ReplyLanguage);
        Assert.Equal(LanguageCode.English, LanguagePolicy.Decide(P(VaaniAddressed.Unsure, 0.99, l: l), WakeNameHit.None, LanguageCode.English, "zzz").ReplyLanguage);
    }

    [Fact]
    public void ReplyLanguage_PreferenceIsSticky_AndNoDetectorIsUsed()
    {
        Assert.Equal(LanguageCode.Hindi, LanguagePolicy.Decide(P(VaaniAddressed.Yes, 0.9, l: SpokenLanguage.English), WakeNameHit.None, LanguageCode.Hindi, "hello").ReplyLanguage);
        var low = LanguagePolicy.Decide(P(VaaniAddressed.Yes, 0.2, l: SpokenLanguage.English), WakeNameHit.None, LanguageCode.Auto, "आज मौसम कैसा है");
        Assert.Equal(LanguageCode.Hinglish, low.ReplyLanguage);   // Devanagari text, no setting given: still the default, not the detector's Hindi
        Assert.DoesNotContain("marker detector", low.Reason);
    }

    [Fact]
    public void NullPacket_NotAddressed_NoSwitch_ByNone()
    {
        var d = LanguagePolicy.Decide(null, Hit("hey vaani"), LanguageCode.Auto, "hey vaani hindi mein bolo");
        Assert.False(d.AddressedToVaani);
        Assert.False(d.SwitchApplied);
        Assert.Equal("none", d.By);
    }
}
