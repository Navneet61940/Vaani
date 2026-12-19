using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using VAANI.Shell.Theme;
using Xunit;

namespace VAANI.Tests.Shell.Theme;

public class TokenContrastTests
{
    [Fact] public void InkSoft_on_Night1_is_at_least_4_5() => Assert.True(Tokens.ContrastRatio(Tokens.InkSoft, Tokens.Night1) >= 4.5);
    [Fact] public void Ink_on_Night1_is_at_least_7() => Assert.True(Tokens.ContrastRatio(Tokens.Ink, Tokens.Night1) >= 7);
    [Fact] public void Ink_on_Night0_is_at_least_7() => Assert.True(Tokens.ContrastRatio(Tokens.Ink, Tokens.Night0) >= 7);
    [Fact] public void Pulse_on_Night1_is_at_least_3() => Assert.True(Tokens.ContrastRatio(Tokens.Pulse, Tokens.Night1) >= 3);
    [Fact] public void InkSoft_on_Night2_is_at_least_4_5() => Assert.True(Tokens.ContrastRatio(Tokens.InkSoft, Tokens.Night2) >= 4.5);
    [Fact] public void PrimaryHi_on_Night1_is_at_least_3_for_focus_ring() => Assert.True(Tokens.ContrastRatio(Tokens.PrimaryHi, Tokens.Night1) >= 3);
    [Fact] public void White_on_Danger_button_is_at_least_4_5() => Assert.True(Tokens.ContrastRatio("#FFFFFF", Tokens.Bad) >= 4.5);

    [Fact]
    public void ContrastRatio_matches_known_values_and_is_symmetric()
    {
        Assert.Equal(21.0, Tokens.ContrastRatio("#000000", "#FFFFFF"), 3);
        Assert.Equal(1.0, Tokens.ContrastRatio("#123456", "#123456"), 6);
        Assert.Equal(Tokens.ContrastRatio(Tokens.Ink, Tokens.Night1), Tokens.ContrastRatio(Tokens.Night1, Tokens.Ink), 9);
    }

    [Theory]
    [InlineData("")]
    [InlineData("F4F6FF")]
    [InlineData("#FFF")]
    public void ContrastRatio_rejects_malformed_colours(string bad) =>
        Assert.Throws<FormatException>(() => Tokens.ContrastRatio(bad, Tokens.Night1));

    [Fact]
    public void Theme_xaml_carries_exactly_the_token_values()
    {
        StaTestRunner.Run(() =>
        {
            var d = ThemeLoader.Load();
            var expected = new Dictionary<string, string>
            {
                ["Night0Color"] = Tokens.Night0, ["Night1Color"] = Tokens.Night1, ["Night2Color"] = Tokens.Night2,
                ["LineColor"] = Tokens.Line, ["InkColor"] = Tokens.Ink, ["InkSoftColor"] = Tokens.InkSoft,
                ["PrimaryColor"] = Tokens.Primary, ["PrimaryHiColor"] = Tokens.PrimaryHi, ["PulseColor"] = Tokens.Pulse,
                ["OkColor"] = Tokens.Ok, ["WarnColor"] = Tokens.Warn, ["BadColor"] = Tokens.Bad,
            };
            foreach (var (key, hex) in expected)
            {
                var c = Assert.IsType<Color>(d[key]);
                var want = (Color)ColorConverter.ConvertFromString(hex);
                Assert.True(want == c, $"{key}: xaml {c} != Tokens {hex}");
            }
            Assert.Equal(12.0, (double)d["CaptionSize"]);
            Assert.Equal(15.0, (double)d["BodySize"]);
            Assert.Equal(17.0, (double)d["CardTitleSize"]);
            Assert.Equal(22.0, (double)d["PresenceSize"]);
            Assert.Equal(15 * Tokens.LineHeightFactor, (double)d["BodyLineHeight"], 2);
        });
    }

    [Fact]
    public void Theme_defines_brushes_styles_and_a_font_chain_with_Nirmala_for_Devanagari()
    {
        StaTestRunner.Run(() =>
        {
            var d = ThemeLoader.Load();
            foreach (var key in new[] { "Night0Brush", "Night1Brush", "Night2Brush", "LineBrush", "InkBrush", "InkSoftBrush", "PrimaryBrush", "PrimaryHiBrush", "PulseBrush", "OkBrush", "WarnBrush", "BadBrush", "UiFont" })
                Assert.True(d.Contains(key), "missing resource " + key);
            foreach (var key in new[] { "GhostButton", "PrimaryButton", "DangerButton", "SwitchToggle", "ChipToggle", "FocusRing", "RailButton" })
                Assert.IsType<Style>(d[key]);
            foreach (var t in new[] { typeof(System.Windows.Controls.Button), typeof(System.Windows.Controls.Primitives.ToggleButton),
                typeof(System.Windows.Controls.TextBox), typeof(System.Windows.Controls.Primitives.ScrollBar), typeof(System.Windows.Controls.ToolTip),
                typeof(System.Windows.Controls.CheckBox), typeof(System.Windows.Controls.ComboBox) })
                Assert.True(d.Contains(t), "no implicit style for " + t.Name);
            var font = Assert.IsType<FontFamily>(d["UiFont"]);
            Assert.Contains("Nirmala UI", font.Source);
            Assert.StartsWith("Segoe UI Variable Text", font.Source);
        });
    }
}

internal static class ThemeLoader
{
    public const string Uri = "pack://application:,,,/Vaani;component/Theme/Theme.Dark.xaml";

    public static ResourceDictionary Load()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle); // registers pack:// without an Application instance
        return new ResourceDictionary { Source = new System.Uri(Uri, UriKind.Absolute) };
    }
}
