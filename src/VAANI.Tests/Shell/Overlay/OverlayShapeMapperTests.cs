using VAANI.Brain.Screen;
using VAANI.Shell.Overlay;
using Xunit;

namespace VAANI.Tests.Shell.Overlay;

public class OverlayShapeMapperTests
{
    private static readonly OverlayDpiConverter Dpi96 = OverlayDpiConverter.FromDpi(96, 96);
    private static readonly OverlayDpiConverter Dpi192 = OverlayDpiConverter.FromDpi(192, 192, 100, 50);

    [Fact]
    public void Rect_maps_to_one_framed_rectangle_with_tone_colour()
    {
        var p = OverlayShapeMapper.Map(new OverlayShape[] { new OverlayRect(10, 20, 200, 40, OverlayTone.Step, "i1") }, Dpi96);
        var r = Assert.IsType<PrimRect>(Assert.Single(p));
        Assert.Equal((10, 20, 200, 40), (r.X, r.Y, r.W, r.H));
        Assert.Equal(OverlayShapeMapper.Pulse, r.Stroke);
        Assert.Equal(OverlayShapeMapper.Clear, r.Fill);
        Assert.Equal("rect:i1", r.Tag);
    }

    [Fact]
    public void Rect_is_dpi_converted()
    {
        var r = Assert.IsType<PrimRect>(Assert.Single(OverlayShapeMapper.Map(new OverlayShape[] { new OverlayRect(300, 250, 400, 100, OverlayTone.Highlight, "a") }, Dpi192)));
        Assert.Equal((300 - 100) / 2.0, r.X, 6);
        Assert.Equal((250 - 50) / 2.0, r.Y, 6);
        Assert.Equal(200, r.W, 6);
        Assert.Equal(50, r.H, 6);
    }

    [Fact]
    public void Badge_maps_to_circle_plus_number()
    {
        var p = OverlayShapeMapper.Map(new OverlayShape[] { new OverlayBadge(5, 6, 3) }, Dpi96);
        Assert.Equal(2, p.Count);
        Assert.IsType<PrimEllipse>(p[0]);
        Assert.Equal("3", Assert.IsType<PrimText>(p[1]).Text);
    }

    [Fact]
    public void Note_maps_to_box_link_and_one_text_per_line_incl_devanagari()
    {
        var note = new OverlayNote(100, 100, 270, 80, new[] { "यह बटन सेव करता है", "Hinglish: yeh button save karta hai" }, OverlayTone.Note, 0, new OverlayLink(10, 10, 100, 130));
        var p = OverlayShapeMapper.Map(new OverlayShape[] { note }, Dpi96);
        Assert.Single(p.OfType<PrimLine>());
        Assert.Single(p.OfType<PrimRect>());
        var texts = p.OfType<PrimText>().Select(t => t.Text).ToList();
        Assert.Equal(new[] { "यह बटन सेव करता है", "Hinglish: yeh button save karta hai" }, texts);
        Assert.Contains("Nirmala UI", OverlayShapeMapper.FontFamily);
    }

    [Fact]
    public void General_note_without_link_has_no_line()
    {
        var p = OverlayShapeMapper.Map(new OverlayShape[] { new OverlayNote(0, 0, 100, 40, new[] { "x" }, OverlayTone.General, 0, null) }, Dpi96);
        Assert.Empty(p.OfType<PrimLine>());
    }

    [Fact]
    public void Arrow_maps_to_line_head_and_label()
    {
        var p = OverlayShapeMapper.Map(new OverlayShape[] { new OverlayArrow(0, 0, 100, 0, "यहाँ", "a", "b") }, Dpi96);
        var line = Assert.Single(p.OfType<PrimLine>());
        Assert.Equal((100.0, 0.0), (line.X2, line.Y2));
        var head = Assert.Single(p.OfType<PrimPolygon>());
        Assert.Equal(3, head.Points.Count);
        Assert.Equal((100.0, 0.0), head.Points[0]);
        Assert.True(head.Points[1].X < 100 && head.Points[2].X < 100);
        Assert.Contains(p.OfType<PrimText>(), t => t.Text == "यहाँ");
    }

    [Fact]
    public void Diagram_maps_frame_title_nodes_edges()
    {
        var d = new OverlayDiagram(0, 0, 600, 300, "Flow",
            new[] { new OverlayDiagramNode(10, 50, 120, 50, "Login"), new OverlayDiagramNode(300, 50, 120, 50, "डैशबोर्ड") },
            new[] { new OverlayDiagramEdge(130, 75, 300, 75, "ok") });
        var p = OverlayShapeMapper.Map(new OverlayShape[] { d }, Dpi96);
        Assert.Equal(3, p.OfType<PrimRect>().Count());          // frame + 2 nodes
        Assert.Single(p.OfType<PrimLine>());
        Assert.Single(p.OfType<PrimPolygon>());
        var texts = p.OfType<PrimText>().Select(t => t.Text).ToList();
        Assert.Contains("Flow", texts); Assert.Contains("Login", texts); Assert.Contains("डैशबोर्ड", texts); Assert.Contains("ok", texts);
    }

    [Fact]
    public void Empty_and_null_input_give_nothing()
    {
        Assert.Empty(OverlayShapeMapper.Map(Array.Empty<OverlayShape>(), Dpi96));
        Assert.Empty(OverlayShapeMapper.Map(null!, Dpi96));
    }

    [Fact]
    public void All_five_kinds_together_keep_order()
    {
        var shapes = new OverlayShape[]
        {
            new OverlayRect(0,0,10,10,OverlayTone.Highlight,"r"), new OverlayBadge(0,0,1),
            new OverlayNote(0,0,50,30,new[]{"n"},OverlayTone.Step,1,null), new OverlayArrow(0,0,5,5,"","a","b"),
            new OverlayDiagram(0,0,10,10,"",Array.Empty<OverlayDiagramNode>(),Array.Empty<OverlayDiagramEdge>()),
        };
        var p = OverlayShapeMapper.Map(shapes, Dpi96);
        Assert.Equal("rect:r", ((PrimRect)p[0]).Tag);
        Assert.Contains(p, x => x is PrimPolygon);
        Assert.Contains(p, x => x is PrimRect { Tag: "diagram" });
    }
}
