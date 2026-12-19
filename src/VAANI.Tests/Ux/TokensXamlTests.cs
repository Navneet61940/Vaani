using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using VAANI.Shell.Theme;
using VAANI.Tests.Shell;
using VAANI.Tests.Shell.Theme;
using Xunit;

namespace VAANI.Tests.Ux;

/// <summary>Tokens.xaml / Icons.xaml / Theme.Dark.xaml carry the keys other views code against, and agree with Tokens.cs.</summary>
public class TokensXamlTests
{
    private static readonly string[] Brushes =
    {
        "Night0Brush", "Night1Brush", "Night2Brush", "InkBrush", "InkSoftBrush", "InkMutedBrush", "LineBrush", "PrimaryBrush", "PrimaryHiBrush",
        "PulseBrush", "OkBrush", "WarnBrush", "BadBrush", "CyanBrush", "VioletBrush", "WindowBackdropBrush", "GlassBrush", "GlassStrongBrush",
        "GlassBorderBrush", "AccentGradientBrush", "UserBubbleBrush", "StageVignetteBrush", "FocusRingBrush",
    };
    private static readonly string[] Radii = { "RadiusS", "RadiusM", "RadiusL", "RadiusPill" };
    private static readonly string[] Spaces = { "Space1", "Space2", "Space3", "Space4", "Space5", "Space6" };
    private static readonly string[] Fonts = { "FontCaption", "FontBody", "FontBodyL", "FontTitle", "FontDisplay", "FontSubtitle" };
    private static readonly string[] Icons =
    {
        "Talk", "Research", "Screen", "Memory", "Settings", "Mic", "MicOff", "Send", "Stop", "Lock", "Brain", "Cloud", "Wallet", "Power", "Collapse",
        "Expand", "Work", "Globe", "Menu", "Close", "Info", "Speaker", "Shield", "Sparkle", "Folder",
    };
    private static readonly string[] Styles =
    {
        "Text.Caption", "Text.Body", "Text.BodyLarge", "Text.Title", "Text.Display", "Text.Subtitle", "Text.Overline", "GlassPanel", "GlassCard",
        "IconButton", "PillButton", "PrimaryButton", "DangerButton", "ChipButton", "StatusChip", "RoundTextBox", "SectionHeader", "SwitchToggle",
        "IconPath", "IconPath16", "IconPath24", "RailButton", "ChipToggle", "PanelBorder", "CaptionText", "PresenceText", "FocusRing",
    };

    [Fact]
    public void Every_documented_key_exists_with_the_right_type()
    {
        StaTestRunner.Run(() =>
        {
            var d = ThemeLoader.Load();
            foreach (var k in Brushes) Assert.IsAssignableFrom<Brush>(d[k] ?? throw new Xunit.Sdk.XunitException("missing " + k));
            foreach (var k in Radii) Assert.IsType<CornerRadius>(d[k]);
            foreach (var k in Spaces) Assert.IsType<double>(d[k]);
            foreach (var k in Fonts) Assert.IsType<double>(d[k]);
            Assert.IsType<FontFamily>(d["UiFont"]);
            foreach (var k in new[] { "ShadowSoft", "GlowCyan" }) Assert.IsAssignableFrom<DropShadowEffect>(d[k]);
            foreach (var k in new[] { "Motion.Fast", "Motion.Base", "Motion.Slow" }) Assert.IsType<Duration>(d[k]);
            foreach (var k in Styles) Assert.IsType<Style>(d[k] ?? throw new Xunit.Sdk.XunitException("missing style " + k));
        });
    }

    [Fact]
    public void Values_follow_the_spec()
    {
        StaTestRunner.Run(() =>
        {
            var d = ThemeLoader.Load();
            Assert.Equal(new CornerRadius(8), d["RadiusS"]); Assert.Equal(new CornerRadius(12), d["RadiusM"]);
            Assert.Equal(new CornerRadius(20), d["RadiusL"]); Assert.Equal(new CornerRadius(999), d["RadiusPill"]);
            Assert.Equal(new[] { 4.0, 8, 16, 24, 32, 48 }, Spaces.Select(k => (double)d[k]).ToArray());
            Assert.Equal(new[] { 12.0, 15, 17, 20, 28, 24 }, Fonts.Select(k => (double)d[k]).ToArray());
            Assert.Equal(TimeSpan.FromMilliseconds(150), ((Duration)d["Motion.Fast"]).TimeSpan);
            Assert.Equal(TimeSpan.FromMilliseconds(200), ((Duration)d["Motion.Base"]).TimeSpan);
            Assert.Equal(TimeSpan.FromMilliseconds(250), ((Duration)d["Motion.Slow"]).TimeSpan);
            Assert.Contains("Nirmala UI", ((FontFamily)d["UiFont"]).Source);
        });
    }

    [Fact]
    public void Tokens_cs_colours_equal_the_xaml_colours()
    {
        StaTestRunner.Run(() =>
        {
            var d = ThemeLoader.Load();
            var map = new Dictionary<string, string>
            {
                ["Night0Color"] = Tokens.Night0, ["Night1Color"] = Tokens.Night1, ["Night2Color"] = Tokens.Night2, ["InkColor"] = Tokens.Ink,
                ["InkSoftColor"] = Tokens.InkSoft, ["InkMutedColor"] = Tokens.InkMuted, ["PrimaryColor"] = Tokens.Primary, ["PrimaryHiColor"] = Tokens.PrimaryHi,
                ["PulseColor"] = Tokens.Pulse, ["OkColor"] = Tokens.Ok, ["WarnColor"] = Tokens.Warn, ["BadColor"] = Tokens.Bad, ["CyanColor"] = Tokens.Cyan,
                ["VioletColor"] = Tokens.Violet, ["VioletDeepColor"] = Tokens.VioletDeep, ["LineColor"] = Tokens.Line,
            };
            foreach (var (key, hex) in map)
                Assert.True((Color)ColorConverter.ConvertFromString(hex) == (Color)d[key], $"{key}: xaml {d[key]} != Tokens {hex}");
        });
    }

    [Fact]
    public void Glass_and_bubble_gradient_stops_equal_the_colours_the_contrast_test_uses()
    {
        StaTestRunner.Run(() =>
        {
            var d = ThemeLoader.Load();
            void Stops(string key, string a, string b)
            {
                var g = Assert.IsType<LinearGradientBrush>(d[key]);
                Assert.Equal((Color)ColorConverter.ConvertFromString(a), g.GradientStops.First().Color);
                Assert.Equal((Color)ColorConverter.ConvertFromString(b), g.GradientStops.Last().Color);
            }
            Stops("GlassBrush", Tokens.GlassTop, Tokens.GlassBottom);
            Stops("GlassStrongBrush", Tokens.GlassStrongTop, Tokens.GlassStrongBottom);
            Stops("UserBubbleBrush", Tokens.UserBubbleA, Tokens.UserBubbleB);
            Stops("AccentGradientBrush", Tokens.Primary, Tokens.VioletDeep);
            // Glass alpha: ~80 % and ~92 %.
            Assert.InRange(((LinearGradientBrush)d["GlassBrush"]).GradientStops[0].Color.A / 255.0, 0.78, 0.82);
            Assert.InRange(((LinearGradientBrush)d["GlassStrongBrush"]).GradientStops[0].Color.A / 255.0, 0.90, 0.94);
        });
    }

    [Fact]
    public void All_25_icons_exist_parse_and_have_a_24_grid_extent()
    {
        StaTestRunner.Run(() =>
        {
            var d = ThemeLoader.Load();
            foreach (var n in Icons)
            {
                var g = Assert.IsAssignableFrom<Geometry>(d["Icon." + n]);
                var b = g.Bounds;
                Assert.False(b.IsEmpty, n);
                Assert.True(b.Left >= -0.01 && b.Top >= -0.01 && b.Right <= 24.01 && b.Bottom <= 24.01, $"Icon.{n} leaves the 24 grid: {b}");
                Assert.True(b.Width >= 8 && b.Height >= 8, $"Icon.{n} is too small to read: {b}");
            }
        });
    }

    [Fact]
    public void IconPath_renders_at_16_20_and_24_and_follows_the_foreground()
    {
        StaTestRunner.Run(() =>
        {
            var d = ThemeLoader.Load();
            foreach (var (style, px) in new[] { ("IconPath16", 16.0), ("IconPath", 20.0), ("IconPath24", 24.0) })
            {
                var path = new System.Windows.Shapes.Path { Data = (Geometry)d["Icon.Talk"], Style = (Style)d[style] };
                var host = new Button { Content = path, Foreground = Brushes_Red() };
                host.Resources.MergedDictionaries.Add(d);
                var w = new Window { Content = host, Width = 100, Height = 100, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
                w.Show(); VAANI.Tests.Shell.Views.ViewTestHost.Settle(w);
                // ActualWidth is the 24 grid; the LayoutTransform scales what the parent sees.
                Assert.Equal(24.0, path.ActualWidth, 1);
                var seen = path.TransformToAncestor(w).TransformBounds(new Rect(0, 0, path.ActualWidth, path.ActualHeight));
                Assert.Equal(px, seen.Width, 1);
                Assert.Equal(px, seen.Height, 1);
                var stroke = Assert.IsAssignableFrom<SolidColorBrush>(path.Stroke);
                Assert.Equal(Colors.Red, stroke.Color);
                w.Close();
            }
        });

        static SolidColorBrush Brushes_Red() => new(Colors.Red);
    }

    [Fact]
    public void Implicit_text_styles_use_the_UI_font_chain()
    {
        StaTestRunner.Run(() =>
        {
            var d = ThemeLoader.Load();
            var tb = new TextBlock { Text = "नमस्ते Vaani", Style = (Style)d["Text.Body"] };
            tb.Resources.MergedDictionaries.Add(d);
            tb.Measure(new Size(400, 100));
            Assert.Equal(((FontFamily)d["UiFont"]).Source, tb.FontFamily.Source);
            Assert.True(tb.DesiredSize.Height >= 15 * 1.4, "line height must leave room for Devanagari matras");
        });
    }

    [Fact]
    public void ReduceMotion_override_and_FadeInOnLoad_are_skipped_when_reduced()
    {
        StaTestRunner.Run(() =>
        {
            try
            {
                Motion.ReduceMotion = true;
                Assert.True(Motion.ReduceMotion);
                var el = new Border { Opacity = 0.2 };
                Motion.SetFadeInOnLoad(el, true);
                var w = new Window { Content = el, Width = 50, Height = 50, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
                w.Show(); VAANI.Tests.Shell.Views.ViewTestHost.Settle(w);
                Assert.Equal(1.0, el.Opacity);          // reduced: shown at once
                Assert.Null(el.RenderTransform as TranslateTransform); // no slide
                w.Close();

                Motion.ReduceMotion = false;
                var el2 = new Border();
                Motion.SetFadeInOnLoad(el2, true);
                var w2 = new Window { Content = el2, Width = 50, Height = 50, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
                w2.Show(); VAANI.Tests.Shell.Views.ViewTestHost.Settle(w2);
                Assert.IsType<TranslateTransform>(el2.RenderTransform); // animated entrance armed
                w2.Close();
            }
            finally { Motion.ResetReduceMotion(); }
        });
    }
}
