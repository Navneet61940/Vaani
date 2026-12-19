using VAANI.Brain.Screen;
using VAANI.Shell.Overlay;
using Xunit;

namespace VAANI.Tests.Shell.Overlay;

public class ScreenLensWindowTests
{
    [Fact]
    public void Constructs_with_overlay_properties_and_is_not_shown()
    {
        StaTestRunner.Run(() =>
        {
            var w = new ScreenLensWindow();
            Assert.True(w.AllowsTransparency);
            Assert.True(w.Topmost);
            Assert.False(w.ShowActivated);
            Assert.False(w.ShowInTaskbar);
            Assert.Equal(System.Windows.WindowStyle.None, w.WindowStyle);
            Assert.False(w.IsVisible);
            Assert.Empty(w.LastPrimitives);
        });
    }

    [Fact]
    public void Canvas_renderer_draws_primitives_without_showing_a_window()
    {
        StaTestRunner.Run(() =>
        {
            var canvas = new System.Windows.Controls.Canvas();
            var prims = OverlayShapeMapper.Map(new OverlayShape[]
            {
                new OverlayRect(10, 10, 100, 30, OverlayTone.Highlight, "a"), new OverlayBadge(5, 5, 1),
                new OverlayNote(50, 50, 200, 60, new[] { "नमस्ते" }, OverlayTone.Note, 0, null),
                new OverlayArrow(0, 0, 40, 40, "l", "a", "b"),
            }, OverlayDpiConverter.FromDpi(96, 96));
            OverlayCanvasRenderer.Render(canvas, prims);
            Assert.Equal(prims.Count, canvas.Children.Count);
            OverlayCanvasRenderer.Render(canvas, Array.Empty<OverlayPrimitive>());
            Assert.Empty(canvas.Children);
        });
    }
}
