using VAANI.Shell.Presence;
using VAANI.Shell.Theme;
using Xunit;

namespace VAANI.Tests.Shell.Views;

public class PresenceLayoutTests
{
    [Theory]
    [InlineData(700)]
    [InlineData(760)]
    [InlineData(800)]
    public void Short_window_presence_zone_is_about_22_percent(double h)
    {
        var zone = PresenceLayout.ZoneHeight(PresenceLayout.HostHeight(h)) / h;
        Assert.InRange(zone, 0.20, 0.30);   // floor of the avatar height may lift it above 22 % on the shortest windows
    }

    [Fact]
    public void Window_of_800_is_close_to_22_percent()
    {
        var zone = PresenceLayout.ZoneHeight(PresenceLayout.HostHeight(800)) / 800;
        Assert.InRange(zone, 0.215, 0.235);
    }

    [Fact]
    public void Short_zone_is_smaller_than_the_old_rule_and_never_below_the_minimum()
    {
        Assert.True(PresenceLayout.HostHeight(640) < 190);   // old rule never went under 190
        Assert.Equal(PresenceLayout.MinHostHeight, PresenceLayout.HostHeight(500));
    }

    [Theory]
    [InlineData(900, 243.0)]
    [InlineData(1080, 291.6)]
    public void Tall_window_keeps_27_percent_avatar(double h, double expected) => Assert.Equal(expected, PresenceLayout.HostHeight(h), 1);

    [Fact] public void Tall_avatar_is_capped() => Assert.Equal(PresenceLayout.MaxHostHeight, PresenceLayout.HostHeight(4000));
    [Fact] public void Bad_height_gives_a_safe_default() { Assert.Equal(190, PresenceLayout.HostHeight(0)); Assert.Equal(190, PresenceLayout.HostHeight(double.NaN)); }

    [Fact]
    public void Height_grows_monotonically_without_a_cliff_at_the_threshold()
    {
        var below = PresenceLayout.HostHeight(PresenceLayout.ShortWindowHeight - 1);
        var at = PresenceLayout.HostHeight(PresenceLayout.ShortWindowHeight);
        Assert.True(at >= below);
    }

    [Theory]
    [InlineData("Mic off - not available yet: no speech engine", "Mic off")]
    [InlineData("Mic off", "Mic off")]
    [InlineData("Listening...", "Listening...")]
    [InlineData("Heard: kal ki meeting", "Heard")]
    [InlineData("Heard", "Heard")]
    [InlineData("", "")]
    public void Mic_short_label_keeps_only_the_state(string full, string expected) => Assert.Equal(expected, MicShortLabelConverter.Short(full));

    [Fact]
    public void Suspend_link_ignores_surfaces_that_cannot_suspend_and_drives_the_rendered_one()
    {
        StaTestRunner.Run(() =>
        {
            Assert.False(PresenceSuspendLink.Apply(new AvatarHost(), true));
            using var s = new RenderedAvatarSurface(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vaani-no-such-model.glb"));
            Assert.False(s.IsSuspended);
            Assert.True(PresenceSuspendLink.Apply(s, true));
            Assert.True(s.IsSuspended);
            PresenceSuspendLink.Apply(s, false);
            Assert.False(s.IsSuspended);
        });
    }

    [Fact]
    public void Suspend_link_follows_the_view_model_collapse_state()
    {
        StaTestRunner.Run(() =>
        {
            var vm = VAANI.Shell.ShellComposition.Create();
            using var s = new RenderedAvatarSurface(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vaani-no-such-model.glb"));
            using var link = (System.IDisposable)PresenceSuspendLink.Attach(vm, s);
            vm.IsPresenceCollapsed = true;
            Assert.True(s.IsSuspended);
            vm.IsPresenceCollapsed = false;
            Assert.False(s.IsSuspended);
            link.Dispose();
            vm.IsPresenceCollapsed = true;
            Assert.False(s.IsSuspended);        // unsubscribed
        });
    }
}
