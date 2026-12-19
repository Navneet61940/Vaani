using VAANI.Shell.Overlay;
using Xunit;

namespace VAANI.Tests.Shell.Overlay;

public class OverlayStylesDpiTests
{
    [Fact]
    public void Apply_sets_all_four_flags_and_keeps_existing()
    {
        const long existing = 0x00000100L;
        var r = OverlayWindowStyles.Apply(existing);
        Assert.True(OverlayWindowStyles.IsClickThrough(r));
        Assert.Equal(existing, r & existing);
        Assert.Equal(0x20L, OverlayWindowStyles.WS_EX_TRANSPARENT);
        Assert.Equal(0x80000L, OverlayWindowStyles.WS_EX_LAYERED);
        Assert.Equal(0x80L, OverlayWindowStyles.WS_EX_TOOLWINDOW);
        Assert.Equal(0x08000000L, OverlayWindowStyles.WS_EX_NOACTIVATE);
    }

    [Fact]
    public void Remove_clears_only_overlay_flags_and_missing_flag_is_not_click_through()
    {
        var r = OverlayWindowStyles.Remove(OverlayWindowStyles.Apply(0x100));
        Assert.Equal(0x100L, r);
        Assert.False(OverlayWindowStyles.IsClickThrough(OverlayWindowStyles.WS_EX_TRANSPARENT | OverlayWindowStyles.WS_EX_LAYERED));
    }

    [Fact]
    public void ApplyTo_zero_handle_reports_false()
        => Assert.False(OverlayWindowStyles.ApplyTo(IntPtr.Zero));

    [Theory]
    [InlineData(96, 1.0)]
    [InlineData(144, 1.5)]
    [InlineData(192, 2.0)]
    public void Converter_scales_physical_to_dip(double dpi, double scale)
    {
        var c = OverlayDpiConverter.FromDpi(dpi, dpi);
        Assert.Equal(300 / scale, c.X(300), 6);
        Assert.Equal(150 / scale, c.W(150), 6);
        Assert.Equal(300, c.ToPhysicalX(c.X(300)), 6);
    }

    [Fact]
    public void Converter_subtracts_monitor_origin_including_negative_monitors()
    {
        var c = OverlayDpiConverter.FromDpi(144, 144, -1920, 100);
        Assert.Equal(0, c.X(-1920), 6);
        Assert.Equal((-1800 + 1920) / 1.5, c.X(-1800), 6);
        Assert.Equal(50 / 1.5, c.Y(150), 6);
        Assert.Equal(-1800, c.ToPhysicalX(c.X(-1800)), 6);
    }

    [Fact]
    public void Converter_rejects_nonpositive_dpi()
        => Assert.Throws<ArgumentOutOfRangeException>(() => OverlayDpiConverter.FromDpi(0, 96));
}
