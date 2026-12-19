// G1 (docs/PLAN_WORKTRAIL_WINDOWDESK_2026-12-15.md): the pure layout math, no screen. Every rule has a negative test.
using VAANI.Native.Screen;
using Xunit;

namespace VAANI.Tests.WindowDesk;

public class LayoutMathTests
{
    private static readonly DeskRect Work = new(0, 0, 1920, 1040);          // 1920x1080 minus a 40 px taskbar
    private static readonly DeskRect Left2 = new(-1920, 0, 1920, 1080);     // a second monitor to the LEFT: negative coordinates

    private static long Covered(IEnumerable<DeskRect> rects) => rects.Sum(r => r.Area);

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(5)] [InlineData(7)]
    public void Left_right_covers_the_work_area_exactly_with_no_overlap(int n)
    {
        var p = LayoutMath.Plan(DeskLayout.LeftRight, n, Work)!;
        Assert.Equal(n, p.Count);
        Assert.Equal(Work.Area, Covered(p));
        for (var i = 1; i < n; i++) Assert.Equal(p[i - 1].Right, p[i].X);
        Assert.Equal(Work.Right, p[^1].Right);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(9)]
    public void Grid_fills_the_work_area_exactly_even_when_the_last_row_is_short(int n)
    {
        var p = LayoutMath.Plan(DeskLayout.Grid, n, Work)!;
        Assert.Equal(n, p.Count);
        Assert.Equal(Work.Area, Covered(p));
        Assert.All(p, r => Assert.True(r.X >= Work.X && r.Right <= Work.Right && r.Y >= Work.Y && r.Bottom <= Work.Bottom));
    }

    [Fact]
    public void Grid_of_four_is_two_by_two()
    {
        var p = LayoutMath.Plan(DeskLayout.Grid, 4, Work)!;
        Assert.Equal(new DeskRect(0, 0, 960, 520), p[0]);
        Assert.Equal(new DeskRect(960, 520, 960, 520), p[3]);
    }

    [Fact]
    public void Top_bottom_stacks_in_order()
    {
        var p = LayoutMath.Plan(DeskLayout.TopBottom, 2, Work)!;
        Assert.Equal(new DeskRect(0, 0, 1920, 520), p[0]);
        Assert.Equal(new DeskRect(0, 520, 1920, 520), p[1]);
    }

    [Fact]
    public void A_gap_is_left_between_windows_and_the_total_still_fits()
    {
        var p = LayoutMath.Plan(DeskLayout.LeftRight, 3, Work, gap: 10)!;
        Assert.Equal(p[0].Right + 10, p[1].X);
        Assert.Equal(p[1].Right + 10, p[2].X);
        Assert.Equal(Work.Right, p[2].Right);
    }

    [Fact]
    public void A_work_area_that_starts_at_a_negative_offset_is_respected()
    {
        var p = LayoutMath.Plan(DeskLayout.LeftRight, 2, Left2)!;
        Assert.Equal(-1920, p[0].X);
        Assert.Equal(0, p[1].Right);
    }

    [Fact]
    public void The_taskbar_strip_is_never_covered()
    {
        var p = LayoutMath.Plan(DeskLayout.Grid, 6, Work)!;
        Assert.All(p, r => Assert.True(r.Bottom <= 1040));
    }

    [Fact]
    public void Halves_hold_exactly_one_window()
    {
        Assert.Equal(new DeskRect(0, 0, 960, 1040), LayoutMath.Plan(DeskLayout.Left, 1, Work)![0]);
        Assert.Equal(new DeskRect(960, 0, 960, 1040), LayoutMath.Plan(DeskLayout.Right, 1, Work)![0]);
        Assert.Null(LayoutMath.Plan(DeskLayout.Left, 2, Work));
        Assert.Null(LayoutMath.Plan(DeskLayout.Center, 3, Work));
    }

    [Fact]
    public void Cascade_steps_each_window_and_stays_inside()
    {
        var p = LayoutMath.Plan(DeskLayout.Cascade, 4, Work)!;
        for (var i = 1; i < 4; i++) { Assert.Equal(p[i - 1].X + LayoutMath.CascadeStep, p[i].X); Assert.Equal(p[i - 1].Y + LayoutMath.CascadeStep, p[i].Y); }
        Assert.All(p, r => Assert.True(r.Right <= Work.Right && r.Bottom <= Work.Bottom));
    }

    [Fact]
    public void Too_many_windows_for_the_screen_is_refused_not_squeezed_to_nothing()
    {
        Assert.Null(LayoutMath.Plan(DeskLayout.LeftRight, 40, Work));          // 48 px wide each
        Assert.Null(LayoutMath.Plan(DeskLayout.LeftRight, 0, Work));
        Assert.Null(LayoutMath.Plan(DeskLayout.LeftRight, 2, new DeskRect(0, 0, 0, 0)));
        Assert.Null(LayoutMath.Plan(DeskLayout.LeftRight, 2, Work, gap: -1));
    }

    [Theory]
    [InlineData("left_right", DeskLayout.LeftRight)] [InlineData("Side-by-Side", DeskLayout.LeftRight)] [InlineData("grid", DeskLayout.Grid)]
    [InlineData("top bottom", DeskLayout.TopBottom)] [InlineData("centre", DeskLayout.Center)]
    public void Layout_names_of_the_closed_set_parse(string name, DeskLayout expected) => Assert.Equal(expected, LayoutMath.Parse(name));

    [Theory]
    [InlineData("")] [InlineData(null)] [InlineData("diagonal")] [InlineData("left_right; rm -rf")] [InlineData("please arrange my windows")]
    public void Anything_outside_the_closed_set_is_not_a_layout(string? name) => Assert.Null(LayoutMath.Parse(name));

    [Fact]
    public void A_window_belongs_to_the_monitor_holding_most_of_it_else_the_primary()
    {
        var mons = new[] { new DeskMonitor(1, Left2, Left2, false), new DeskMonitor(2, new DeskRect(0, 0, 1920, 1080), Work, true) };
        Assert.Equal(1, LayoutMath.MonitorOf(new DeskRect(-1500, 100, 800, 600), mons)!.Index);
        Assert.Equal(2, LayoutMath.MonitorOf(new DeskRect(-100, 100, 800, 600), mons)!.Index);     // 700 of 800 px are on monitor 2
        Assert.Equal(2, LayoutMath.MonitorOf(new DeskRect(9000, 9000, 100, 100), mons)!.Index);    // on no screen: the primary
        Assert.Null(LayoutMath.MonitorOf(new DeskRect(0, 0, 10, 10), Array.Empty<DeskMonitor>()));
    }
}
