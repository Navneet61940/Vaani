// Open list item 3 (2026-12-17): a remembered overlay place on a SECOND monitor must survive a restart; a place on a monitor that is gone must not.
// Pure geometry in physical pixels; the real monitors are read by OverlayPlacement.WindowVisibleEnough on the owner's machine.
using VAANI.Shell.Overlay;
using Xunit;

namespace VAANI.Tests.Shell.Overlay;

public class OverlayPlacementTests
{
    private static readonly PixelRect Primary = new(0, 0, 1920, 1040);          // 1920x1080, taskbar at the bottom
    private static readonly PixelRect LeftMonitor = new(-2560, 0, 0, 1400);     // a 2560x1440 monitor LEFT of the primary (negative X)
    private static readonly PixelRect Above = new(0, -1080, 1920, 0);          // a monitor stacked above (negative Y)

    [Fact]
    public void A_place_on_a_monitor_left_of_the_primary_is_kept()
        => Assert.True(OverlayPlacement.VisibleEnough(new PixelRect(-900, 600, -600, 1000), new[] { Primary, LeftMonitor }));

    [Fact]
    public void A_place_on_a_monitor_above_the_primary_is_kept()
        => Assert.True(OverlayPlacement.VisibleEnough(new PixelRect(100, -700, 400, -300), new[] { Primary, Above }));

    [Fact]
    public void Negative_the_same_place_after_that_monitor_was_unplugged_is_dropped()
        => Assert.False(OverlayPlacement.VisibleEnough(new PixelRect(-900, 600, -600, 1000), new[] { Primary }));

    [Fact]
    public void Negative_a_sliver_on_the_edge_is_not_enough_to_find_her_again()
        => Assert.False(OverlayPlacement.VisibleEnough(new PixelRect(1900, 500, 2200, 900), new[] { Primary }));   // 20 px showing

    [Fact]
    public void Half_on_the_primary_is_kept()
        => Assert.True(OverlayPlacement.VisibleEnough(new PixelRect(1800, 500, 2100, 900), new[] { Primary }));

    [Fact]
    public void Negative_a_window_split_across_two_monitors_needs_enough_on_ONE_of_them()
    {
        // 30 px on each side of the seam: neither monitor shows enough of her
        var left = new PixelRect(-500, 0, 0, 1000); var right = new PixelRect(0, 0, 500, 1000);
        Assert.False(OverlayPlacement.VisibleEnough(new PixelRect(-30, 970, 30, 1100), new[] { left, right }));
    }

    [Fact]
    public void Negative_an_empty_window_or_no_monitors_is_never_visible()
    {
        Assert.False(OverlayPlacement.VisibleEnough(new PixelRect(10, 10, 10, 10), new[] { Primary }));
        Assert.False(OverlayPlacement.VisibleEnough(new PixelRect(10, 10, 300, 300), System.Array.Empty<PixelRect>()));
    }

    [Fact]
    public void No_window_handle_means_the_caller_keeps_its_old_check()
        => Assert.Null(OverlayPlacement.WindowVisibleEnough(System.IntPtr.Zero));
}
