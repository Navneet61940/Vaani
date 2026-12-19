using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using VAANI.Shell.Theme;
using Xunit;

namespace VAANI.Tests.Avatar.Shell;

public class AvatarDiagnosticsTests
{
    [Fact]
    public void About_line_names_the_model_and_licence_exactly()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.Equal("Avatar: Seed-san (VRM) - VRM Public License 1.0", AvatarDiagnostics.AboutLine(FakeAvatarControl.Seed()));
    }

    [Fact]
    public void About_line_without_a_vrm_is_the_honest_clay_bust_label()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var line = AvatarDiagnostics.AboutLine(AvatarModelInfo.ClayBust);
        Assert.Contains("clay bust", line); Assert.Contains("no VRM model loaded", line);
        Assert.DoesNotContain("(VRM) -", line);
    }

    [Fact]
    public void A_model_without_a_stated_licence_says_so_instead_of_inventing_one()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.Contains("licence not stated by the model", AvatarDiagnostics.AboutLine(FakeAvatarControl.Seed(licence: "")));
    }

    [Fact]
    public void Attribution_appears_only_when_the_loaded_models_meta_asks_for_it()
    {
        Assert.Equal("Seed-san by VirtualCast, Inc., VRM Public License 1.0", AvatarDiagnostics.Attribution(FakeAvatarControl.Seed()));
        Assert.Equal("", AvatarDiagnostics.Attribution(FakeAvatarControl.Seed(attribution: null)));
        Assert.Equal("", AvatarDiagnostics.Attribution(FakeAvatarControl.Seed(attribution: "   ")));
        Assert.Equal("", AvatarDiagnostics.Attribution(AvatarModelInfo.ClayBust));
        // never hard-coded to a model name: another model's attribution is shown as that model states it
        Assert.Equal("Rin by Someone, CC BY 4.0", AvatarDiagnostics.Attribution(FakeAvatarControl.Seed(attribution: " Rin by Someone, CC BY 4.0 ")));
    }

    [Fact]
    public void Diagnostics_line_says_approximate_lip_sync_when_there_is_no_viseme_data()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var line = AvatarDiagnostics.Line(FakeAvatarControl.Seed(visemes: false));
        Assert.Contains("lip-sync: approximate (no viseme data)", line);
        Assert.Contains(AvatarDiagnostics.ApproximateLipSync, line);
        Assert.DoesNotContain("viseme timeline", line);
    }

    [Fact]
    public void Diagnostics_line_with_viseme_data_never_claims_approximate_and_lists_expression_gaps_and_failure()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var info = FakeAvatarControl.Seed(visemes: true, gaps: new[] { "sad", "surprised" }) with { Failure = "file is empty" };
        var line = AvatarDiagnostics.Line(info);
        Assert.Contains("lip-sync: viseme timeline", line); Assert.DoesNotContain("approximate", line);
        Assert.Contains("expressions missing in this model: sad, surprised", line);
        Assert.Contains("model not used: file is empty", line);
        Assert.Contains("Warp (test)", line);
        Assert.DoesNotContain("\n", line);                        // one line
    }

    [Fact]
    public void Every_avatar_phrase_exists_in_english_hindi_and_hinglish_with_no_leaked_keys()
    {
        var info = FakeAvatarControl.Seed(visemes: false, gaps: new[] { "sad" }) with { Failure = "x" };
        foreach (var lang in new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish })
        {
            using var _ = UiText.OverrideForCurrentThread(lang);
            foreach (var s in new[] { AvatarDiagnostics.AboutLine(info), AvatarDiagnostics.AboutLine(AvatarModelInfo.ClayBust), AvatarDiagnostics.Line(info), AvatarDiagnostics.Line(AvatarModelInfo.ClayBust) })
                Assert.DoesNotContain("[", s);                    // a missing key is rendered as [key]
        }
        foreach (var key in new[] { "settings.avatar.model.title", "settings.avatar.model.browse", "settings.avatar.model.clear", "settings.avatar.latency.label",
                     "settings.avatar.quality.label", "settings.avatar.quality.low", "settings.avatar.quality.medium", "settings.avatar.quality.high", "settings.avatar.reduce",
                     "about.avatar.vrm", "about.avatar.clay", "avatar.diag.lipsync.approx", "avatar.diag.lipsync.real", "avatar.diag.gaps" })
        {
            Assert.True(UiText.Has(key), key);
            Assert.NotEqual("", UiText.Hindi(key));
            Assert.NotEqual("", UiText.HinglishText(key));
        }
        using (UiText.OverrideForCurrentThread(UiLanguage.Hindi)) Assert.Contains("अवतार", AvatarDiagnostics.AboutLine(info));
        using (UiText.OverrideForCurrentThread(UiLanguage.Hinglish)) Assert.Contains("Avatar", AvatarDiagnostics.AboutLine(AvatarModelInfo.ClayBust));
    }
}
