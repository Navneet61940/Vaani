using System.Windows;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using Xunit;

namespace VAANI.Tests.Shell.Presence;

public class AvatarHostTests
{
    [Fact]
    public void Spec_idle_breathes_1_6_seconds_and_working_is_tighter()
    {
        var idle = AvatarVisualSpec.For(AvatarState.Idle, false, true);
        var work = AvatarVisualSpec.For(AvatarState.Working, false, true);
        Assert.True(idle.Animated);
        Assert.Equal(1.6, idle.PulsePeriodSeconds);
        Assert.True(work.ScaleMax - work.ScaleMin < idle.ScaleMax - idle.ScaleMin);
    }

    [Fact]
    public void Spec_stopped_is_flat_and_reduced_motion_is_static()
    {
        var stopped = AvatarVisualSpec.For(AvatarState.Speaking, true, true);
        Assert.False(stopped.Animated); Assert.Equal(1.0, stopped.ScaleMin); Assert.Equal(1.0, stopped.ScaleMax);
        Assert.False(AvatarVisualSpec.For(AvatarState.Listening, false, false).Animated);
    }

    [Fact]
    public void Spec_every_state_has_a_distinct_name()
    {
        var names = Enum.GetValues<AvatarState>().Select(s => AvatarVisualSpec.For(s, false, true).StateName).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Fact]
    public void Host_is_honest_about_no_renderer_and_follows_state()
    {
        StaTestRunner.Run(() =>
        {
            var h = new AvatarHost();
            Assert.False(h.IsRendererAttached);
            Assert.Equal("avatar renderer not attached", AvatarVisualSpec.RendererNotAttachedText);
            Assert.Contains("avatar renderer not attached", System.Windows.Automation.AutomationProperties.GetName(h));
            h.State = AvatarState.Working;
            Assert.Equal("working", h.CurrentSpec.StateName);
            h.Stopped = true;
            Assert.Equal("stopped", h.CurrentSpec.StateName);
            h.Notice = "nothing attached";
            Assert.Equal("nothing attached", h.Notice);
            Assert.Contains("nothing attached", System.Windows.Automation.AutomationProperties.GetName(h));
        });
    }

    [Fact]
    public void Adapter_forwards_state_and_notice_and_reports_renderer()
    {
        StaTestRunner.Run(() =>
        {
            var h = new AvatarHost();
            var a = new AvatarHostPortAdapter(h, h.Dispatcher);
            a.Push(AvatarState.Speaking); a.SetNotice("n");
            Assert.Equal(AvatarState.Speaking, h.State);
            Assert.Equal("n", h.Notice);
            Assert.False(a.IsRendererAttached);
        });
    }

    [Fact]
    public void Default_factory_is_the_rendered_surface_seam()
    {
        StaTestRunner.Run(() =>
        {
            Assert.IsType<RenderedAvatarSurfaceFactory>(AvatarSurfaces.Default);
            var handle = new PlaceholderAvatarSurfaceFactory().Create();
            Assert.IsType<AvatarHost>(handle.Visual);
            Assert.False(handle.Surface.IsRendererAttached);
        });
    }
}
