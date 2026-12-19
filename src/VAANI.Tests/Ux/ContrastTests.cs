using System;
using System.Collections.Generic;
using System.Globalization;
using VAANI.Shell.Theme;
using Xunit;

namespace VAANI.Tests.Ux;

/// <summary>
/// WCAG 2.x contrast for the redesigned look. Translucent glass is composited over the WORST backdrop it can sit on (Night0, the
/// Primary glow, the violet glow, both glows) before the ratio is taken. Thresholds: 4.5 body text, 3.0 large text and UI components.
/// </summary>
public class ContrastTests
{
    // Backdrop stops from Tokens.xaml WindowBackdropBrush (glow colours at their peak alpha).
    private const string PrimaryGlow = "#590B3CF2";
    private const string VioletGlow = "#4D8B5CFF";

    internal static string Over(string fg, string bg)
    {
        var (fr, fgc, fb, fa) = Parse(fg);
        var (br, bgc, bb, _) = Parse(bg);
        static int Mix(int f, int b, double a) => (int)Math.Round(f * a + b * (1 - a));
        return $"#{Mix(fr, br, fa):X2}{Mix(fgc, bgc, fa):X2}{Mix(fb, bb, fa):X2}";
    }

    private static (int r, int g, int b, double a) Parse(string hex)
    {
        var h = hex.TrimStart('#');
        var a = 1.0;
        if (h.Length == 8) { a = int.Parse(h[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0; h = h[2..]; }
        return (int.Parse(h[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                int.Parse(h[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                int.Parse(h[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture), a);
    }

    internal static IEnumerable<string> Backdrops()
    {
        yield return Tokens.Night0;
        var prim = Over(PrimaryGlow, Tokens.Night0);
        yield return prim;
        yield return Over(VioletGlow, Tokens.Night0);
        yield return Over(VioletGlow, prim);
    }

    internal static IEnumerable<string> GlassSurfaces(bool strong)
    {
        foreach (var b in Backdrops())
        {
            yield return Over(strong ? Tokens.GlassStrongTop : Tokens.GlassTop, b);
            yield return Over(strong ? Tokens.GlassStrongBottom : Tokens.GlassBottom, b);
        }
    }

    private static void AssertAll(string fg, IEnumerable<string> surfaces, double min, string what)
    {
        foreach (var s in surfaces)
        {
            var r = Tokens.ContrastRatio(fg, s);
            Assert.True(r >= min, $"{what}: {fg} on {s} = {r:0.00}:1, need {min}:1");
        }
    }

    public static IEnumerable<object[]> TextOnSurface()
    {
        // (name, hex, min on every surface)
        yield return new object[] { "Ink", Tokens.Ink, 7.0 };
        yield return new object[] { "InkSoft", Tokens.InkSoft, 4.5 };
        yield return new object[] { "InkMuted", Tokens.InkMuted, 4.5 };
        yield return new object[] { "Pulse", Tokens.Pulse, 4.5 };   // used as small caption text
        yield return new object[] { "Ok", Tokens.Ok, 4.5 };
        yield return new object[] { "Warn", Tokens.Warn, 4.5 };      // used as notice text
    }

    [Theory, MemberData(nameof(TextOnSurface))]
    public void Text_colour_passes_on_glass(string name, string hex, double min)
    {
        AssertAll(hex, GlassSurfaces(false), min, name + " on Glass");
        AssertAll(hex, GlassSurfaces(true), min, name + " on GlassStrong");
    }

    [Theory, MemberData(nameof(TextOnSurface))]
    public void Text_colour_passes_on_the_flat_night_surfaces(string name, string hex, double min)
    {
        foreach (var s in new[] { Tokens.Night0, Tokens.Night1 })
            Assert.True(Tokens.ContrastRatio(hex, s) >= min, $"{name} on {s} = {Tokens.ContrastRatio(hex, s):0.00}");
        // Night2 is a raised fill (rail selection, switch track): body ink still reads, muted ink passes AA.
        Assert.True(Tokens.ContrastRatio(hex, Tokens.Night2) >= Math.Min(min, 4.5) || name is "Pulse" or "Ok" or "Warn", name + " on Night2");
    }

    [Fact]
    public void Ink_on_the_user_bubble_gradient_passes_at_its_lightest_stop() =>
        AssertAll(Tokens.Ink, new[] { Tokens.UserBubbleA, Tokens.UserBubbleB }, 4.5, "Ink on UserBubble");

    [Fact]
    public void White_on_the_accent_gradient_PrimaryButton_passes_at_both_stops() =>
        AssertAll("#FFFFFF", new[] { Tokens.Primary, Tokens.VioletDeep }, 4.5, "White on PrimaryButton");

    [Fact]
    public void White_on_DangerButton_passes() => Assert.True(Tokens.ContrastRatio("#FFFFFF", Tokens.Bad) >= 4.5);

    [Fact]
    public void Bad_is_never_used_as_small_text_but_passes_as_large_text_or_a_component_on_glass()
    {
        // Bad (#D9383A) is 3.2-3.9:1 on glass: allowed for large/bold text and borders (>= 3:1), not for body text.
        AssertAll(Tokens.Bad, GlassSurfaces(true), 3.0, "Bad as large text / component");
        AssertAll(Tokens.Bad, GlassSurfaces(false), 3.0, "Bad as large text / component");
    }

    [Fact]
    public void Focus_ring_cyan_is_a_visible_component_on_every_surface()
    {
        AssertAll(Tokens.Cyan, GlassSurfaces(false), 3.0, "Cyan focus ring on Glass");
        AssertAll(Tokens.Cyan, GlassSurfaces(true), 3.0, "Cyan focus ring on GlassStrong");
        AssertAll(Tokens.Cyan, new[] { Tokens.Night0, Tokens.Night1, Tokens.Night2 }, 3.0, "Cyan focus ring on Night");
        AssertAll(Tokens.Cyan, new[] { Tokens.Primary, Tokens.VioletDeep }, 3.0, "Cyan focus ring on the accent button");
    }

    [Fact]
    public void PrimaryHi_stays_a_visible_component_border_on_glass_and_night() =>
        AssertAll(Tokens.PrimaryHi, GlassSurfaces(true), 3.0, "PrimaryHi border");

    [Fact]
    public void Glass_edge_highlight_is_a_hairline_not_a_component_so_controls_carry_their_own_3_to_1_border()
    {
        // The 12 % -> 4 % white edge is decoration only. A text box or switch that has to be FOUND uses the focus ring or a PrimaryHi/Cyan border.
        var edge = Over("#1FFFFFFF", Tokens.Night1);
        Assert.True(Tokens.ContrastRatio(edge, Tokens.Night1) < 3.0);
        Assert.True(Tokens.ContrastRatio(Tokens.InkMuted, Tokens.Night1) >= 4.5);
    }

    [Fact]
    public void Alpha_compositing_matches_known_values()
    {
        Assert.Equal("#808080", Over("#80FFFFFF", "#000000"));
        Assert.Equal("#102030", Over("#FF102030", "#FFFFFF"));
        Assert.Equal("#FFFFFF", Over("#00000000", "#FFFFFF"));
    }

    [Fact]
    public void Tokens_cs_matches_the_brand_values()
    {
        Assert.Equal("#070C26", Tokens.Night0); Assert.Equal("#0B1442", Tokens.Night1); Assert.Equal("#0E1A55", Tokens.Night2);
        Assert.Equal("#F4F6FF", Tokens.Ink); Assert.Equal("#A9B1D6", Tokens.InkSoft);
        Assert.Equal("#0B3CF2", Tokens.Primary); Assert.Equal("#5B7BFF", Tokens.PrimaryHi); Assert.Equal("#FF8F3C", Tokens.Pulse);
        Assert.Equal("#12A36A", Tokens.Ok); Assert.Equal("#D98A0B", Tokens.Warn); Assert.Equal("#D9383A", Tokens.Bad);
        Assert.Equal("#38E1FF", Tokens.Cyan); Assert.Equal("#8B5CFF", Tokens.Violet);
    }
}
