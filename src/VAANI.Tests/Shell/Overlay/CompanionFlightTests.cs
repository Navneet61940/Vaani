// Owner 2026-12-17 (Skydive style): the companion flies to the control Vaani is about to click. Geometry + the target centre; nothing here needs a window.
using VAANI.Brain.Screen;
using VAANI.Shell.Overlay;
using VAANI.Wiring.LiveMode;
using Xunit;

namespace VAANI.Tests.Shell.Overlay;

public class CompanionFlightTests
{
    [Fact] public void She_lands_left_of_the_target_when_there_is_room()
    {
        var (l, t) = CompanionPlacement.Land(1000, 500, 320, 460, 0, 0, 1920, 1080);
        Assert.Equal(1000 - CompanionPlacement.Gap - 320, l, 3); Assert.Equal(500 - 460 * 0.55, t, 3);
    }
    [Fact] public void She_lands_right_of_the_target_near_the_left_edge() => Assert.Equal(100 + CompanionPlacement.Gap, CompanionPlacement.Land(100, 500, 320, 460, 0, 0, 1920, 1080).Left, 3);
    [Fact] public void She_never_leaves_the_screen_box()
    {
        var (l, t) = CompanionPlacement.Land(1915, 1075, 320, 460, 0, 0, 1920, 1080);
        Assert.InRange(l, 0, 1920 - 320); Assert.InRange(t, 0, 1080 - 460);
    }
    [Fact] public void A_second_monitor_with_negative_coordinates_works()
    {
        var (l, _) = CompanionPlacement.Land(-1500, 300, 320, 460, -2560, 0, 1920, 1080);
        Assert.InRange(l, -2560, 1920 - 320);
    }

    private static ScreenContext Ctx(params ScreenItem[] items) => new(new ScreenWindow("Notepad", "notepad", new ScreenRect(0, 0, 800, 600)), items);

    [Fact] public void A_click_item_step_points_at_the_centre_of_that_item()
    {
        var ctx = Ctx(new ScreenItem("u1", "Save", new ScreenRect(100, 200, 60, 20), "button", ScreenItem.SrcUia));
        Assert.Equal((130, 210), LiveController.TargetCentre(new LiveStep("click_item", Item: "u1"), ctx));
    }
    [Fact] public void A_click_named_step_finds_the_item_by_its_text()
    {
        var ctx = Ctx(new ScreenItem("u1", "Save", new ScreenRect(100, 200, 60, 20), "button", ScreenItem.SrcUia));
        Assert.Equal((130, 210), LiveController.TargetCentre(new LiveStep("click_named", Name: "save"), ctx));
    }
    [Theory] [InlineData("type")] [InlineData("hotkey")] [InlineData("scroll")] [InlineData("open_app")]
    public void Steps_without_a_target_do_not_move_her(string what)
        => Assert.Null(LiveController.TargetCentre(new LiveStep(what, Text: "x", Chord: "ctrl+s", App: "notepad"), Ctx(new ScreenItem("u1", "Save", new ScreenRect(1, 1, 5, 5), "button"))));
    [Fact] public void An_unknown_item_or_an_empty_rect_does_not_move_her()
    {
        Assert.Null(LiveController.TargetCentre(new LiveStep("click_item", Item: "zz"), Ctx(new ScreenItem("u1", "Save", new ScreenRect(1, 1, 5, 5), "button"))));
        Assert.Null(LiveController.TargetCentre(new LiveStep("click_item", Item: "u1"), Ctx(new ScreenItem("u1", "Save", new ScreenRect(1, 1, 0, 0), "button"))));
    }
}
