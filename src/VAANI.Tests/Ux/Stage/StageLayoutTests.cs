using System;
using VAANI.Render;
using VAANI.Shell.Theme;
using Xunit;

namespace VAANI.Tests.Ux.Stage;

/// <summary>The Talk stage layout rules (pure StageLayout): avatar is the hero, nothing overlaps, minimum sizes, render size caps.</summary>
public sealed class StageLayoutTests
{
    // expanded rail (212) and icon rail (68) are the two RailView widths
    public static TheoryData<double, double, double> Sizes()
    {
        var d = new TheoryData<double, double, double>();
        foreach (var (w, h) in new[] { (1911.0, 993.0), (1280.0, 800.0), (1920.0, 1080.0), (900.0, 700.0) })
            foreach (var rail in new[] { 212.0, 68.0 })
                d.Add(w, h, rail);
        return d;
    }

    [Theory, MemberData(nameof(Sizes))]
    public void Avatar_area_is_at_least_60_percent_of_the_window_height(double w, double h, double rail)
    {
        var l = StageLayout.ForWindow(w, h, rail, collapsed: false);
        Assert.True(l.Avatar.Height >= 0.60 * h, $"{w}x{h} rail {rail}: avatar {l.Avatar.Height:0} < 60 % of {h}");
    }

    [Theory, MemberData(nameof(Sizes))]
    public void Stage_conversation_and_input_never_overlap(double w, double h, double rail)
    {
        var l = StageLayout.ForWindow(w, h, rail, collapsed: false);
        Assert.False(l.Stage.Overlaps(l.ConversationPanel), "stage overlaps the conversation panel");
        Assert.False(l.Avatar.Overlaps(l.ConversationPanel), "avatar overlaps the conversation panel");
        Assert.False(l.Stage.Overlaps(l.Input), "stage overlaps the input bar");
        Assert.False(l.Conversation.Overlaps(l.Input), "transcript overlaps the input bar");
        var (cw, ch) = StageLayout.DefaultChrome(w, rail).Content(w, h);
        foreach (var r in new[] { l.Stage, l.Avatar, l.Caption, l.Conversation, l.Input })
        {
            Assert.True(r.X >= -0.5 && r.Y >= -0.5 && r.Right <= cw + 0.5 && r.Bottom <= ch + 0.5, $"{r} leaves the {cw}x{ch} content area");
        }
    }

    [Theory]
    [InlineData(1911, 993)]
    [InlineData(1280, 800)]
    [InlineData(1920, 1080)]
    [InlineData(1100, 700)]
    public void Wide_stage_is_at_most_45_percent_and_conversation_at_least_420(double w, double h)
    {
        foreach (var rail in new[] { 212.0, 68.0 })
        {
            var l = StageLayout.ForWindow(w, h, rail, collapsed: false);
            Assert.Equal(StageMode.Wide, l.Mode);
            Assert.True(l.Stage.Width <= 0.45 * w + 0.5, $"stage {l.Stage.Width} > 45 % of {w}");
            Assert.True(l.Conversation.Width >= StageLayout.ConversationMinWidth, $"conversation {l.Conversation.Width} < 420");
            Assert.True(l.Stage.X < l.Conversation.X, "the stage sits left of the conversation");
            Assert.Equal(l.Stage.Height, l.ConversationPanel.Height, 3);     // both run the full content height
            Assert.Equal(AvatarFraming.FullBody, l.Framing);
        }
    }

    [Fact]
    public void Narrow_window_puts_the_stage_on_top_and_the_conversation_below_as_a_sheet()
    {
        var l = StageLayout.ForWindow(900, 700, 212, collapsed: false);
        Assert.Equal(StageMode.Narrow, l.Mode);
        var (cw, ch) = StageLayout.DefaultChrome(900, 212).Content(900, 700);
        Assert.Equal(cw, l.Stage.Width, 3);                                     // full width
        Assert.True(l.ConversationPanel.Y >= l.Stage.Bottom - 0.5);              // below, no overlap with the figure
        Assert.True(l.ConversationPanel.Height >= StageLayout.ConversationMinHeight, $"sheet {l.ConversationPanel.Height} < 200");
        Assert.Equal(ch, l.Input.Bottom, 3);                                     // input pinned to the bottom
        Assert.Equal(AvatarFraming.ThreeQuarter, l.Framing);
    }

    [Theory]
    [InlineData(1911, 993)]
    [InlineData(1280, 800)]
    [InlineData(900, 700)]
    public void Collapsed_stage_is_a_180_to_220_strip_with_bust_framing(double w, double h)
    {
        var l = StageLayout.ForWindow(w, h, 212, collapsed: true);
        Assert.Equal(StageMode.Collapsed, l.Mode);
        Assert.InRange(l.Stage.Height, 180, 220);
        Assert.Equal(AvatarFraming.Bust, l.Framing);
        Assert.False(l.Stage.Overlaps(l.ConversationPanel));
        Assert.True(l.ConversationPanel.Height > l.Stage.Height, "the conversation takes the space");
        Assert.False(l.Avatar.Overlaps(l.Caption), "caption sits beside the bust medallion");
    }

    [Theory, MemberData(nameof(Sizes))]
    public void Render_size_keeps_the_avatar_aspect_and_stays_within_the_caps(double w, double h, double rail)
    {
        foreach (var collapsed in new[] { false, true })
        {
            var l = StageLayout.ForWindow(w, h, rail, collapsed);
            Assert.Equal(0, l.RenderWidth % 8); Assert.Equal(0, l.RenderHeight % 8);
            Assert.InRange(l.RenderWidth, StageLayout.MinRenderSide, StageLayout.MaxRenderWidth);
            Assert.InRange(l.RenderHeight, StageLayout.MinRenderSide, StageLayout.MaxRenderHeight);
            Assert.True((double)l.RenderWidth * l.RenderHeight <= StageLayout.MaxRenderPixels);
            var aspect = l.Avatar.Width / l.Avatar.Height;
            var renderAspect = (double)l.RenderWidth / l.RenderHeight;
            Assert.True(Math.Abs(aspect - renderAspect) / aspect < 0.03, $"render aspect {renderAspect:0.000} vs avatar {aspect:0.000}");
        }
    }

    [Fact]
    public void Render_size_never_upscales_and_scales_for_high_dpi_within_caps()
    {
        Assert.Equal((200, 296), StageLayout.RenderSize(200.5, 300));
        var big = StageLayout.RenderSize(2000, 3000);
        Assert.True(big.Width <= 720 && big.Height <= 1280 && big.Width * big.Height <= 1_000_000);
        var l1 = StageLayout.ForWindow(1280, 800, 212, false, dpiScale: 1.0);
        var l2 = StageLayout.ForWindow(1280, 800, 212, false, dpiScale: 1.5);
        Assert.True(l2.RenderWidth >= l1.RenderWidth);
        Assert.Equal((64, 64), StageLayout.RenderSize(double.NaN, 10));
    }

    [Fact]
    public void Bad_inputs_give_an_empty_but_valid_layout()
    {
        var l = StageLayout.Compute(double.NaN, -5, 0, double.PositiveInfinity, false);
        Assert.True(l.RenderWidth >= 64 && l.RenderHeight >= 64);
        Assert.False(double.IsNaN(l.Stage.Width));
    }

    [Theory]
    [InlineData(1911, 993)]
    [InlineData(1920, 1080)]
    public void Open_work_drawer_gets_its_own_column_on_wide_windows(double w, double h)
    {
        var (cw, ch) = StageLayout.DefaultChrome(w, 212).Content(w, h);
        var l = StageLayout.Compute(cw, ch, w, h, false, 1.0, 360);
        Assert.False(l.DrawerOverlaps);
        Assert.False(l.Drawer.Overlaps(l.ConversationPanel));
        Assert.False(l.Drawer.Overlaps(l.Stage));
        Assert.True(l.Conversation.Width >= StageLayout.ConversationMinWidth);
        Assert.True(l.Avatar.Height >= 0.6 * h);
    }

    [Fact]
    public void Floating_work_drawer_never_covers_the_input_bar_or_the_figure()
    {
        // 1280: no room for a column -> floats above the input bar
        var (cw, ch) = StageLayout.DefaultChrome(1280, 212).Content(1280, 800);
        var l = StageLayout.Compute(cw, ch, 1280, 800, false, 1.0, 360);
        Assert.True(l.DrawerOverlaps);
        Assert.False(l.Drawer.Overlaps(l.Input));
        Assert.False(l.Drawer.Overlaps(l.Avatar));
        // narrow: the drawer takes the stage's right side and the figure moves left
        var (nw, nh) = StageLayout.DefaultChrome(900, 68).Content(900, 700);
        var n = StageLayout.Compute(nw, nh, 900, 700, false, 1.0, 360);
        Assert.Equal(StageMode.Narrow, n.Mode);
        Assert.False(n.Drawer.Overlaps(n.Avatar));
        Assert.False(n.Drawer.Overlaps(n.ConversationPanel));
        Assert.True(n.Avatar.Height >= 0.6 * 700);
        // closed drawer: nothing reserved
        Assert.True(StageLayout.Compute(cw, ch, 1280, 800, false, 1.0, 0).Drawer.IsEmpty);
    }
}
