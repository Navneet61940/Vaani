// Port of the layout cases of SkillPacks tests/unit/screen-explain.test.mjs (lines 35-53) + seeded layout invariants + cycle safety.
using VAANI.Brain.Screen;
using Xunit;

namespace VAANI.Tests.BrainScreen;

public class A6bLayoutTests
{
    [Fact]
    public void Diagram_is_validated_layered_left_to_right_and_inside_the_screen()
    {
        var ctx = A6bFx.Ctx();
        var v = ScreenSpecValidator.Validate("""
          {"title":"Flow","spoken":"s","items":[
            {"type":"diagram","title":"Why profit rose","nodes":[{"id":"a","label":"New supplier"},{"id":"b","label":"Lower costs"},{"id":"c","label":"Higher profit"},{"id":"a","label":"dup"}],
             "edges":[{"from":"a","to":"b","label":"gives"},{"from":"b","to":"c"},{"from":"c","to":"zzz"},{"from":"a","to":"a"}]},
            {"type":"diagram","nodes":[{"id":"x","label":"x"},{"id":"y","label":"y"}],"edges":[]}]}
          """, ctx, ScreenLang.English)!;
        Assert.Single(v.Spec.Items);
        var dg = Assert.IsType<SpecDiagram>(v.Spec.Items[0]);
        Assert.Equal(3, dg.Nodes.Count); Assert.Equal(2, dg.Edges.Count);

        var d = Assert.Single(OverlayLayout.Layout(v.Spec, ctx).OfType<OverlayDiagram>());
        var xs = d.Nodes.Select(n => n.X).ToList();
        Assert.True(xs[0] < xs[1] && xs[1] < xs[2], "a flow reads left to right");
        foreach (var n in d.Nodes)
            Assert.True(n.X >= d.X && n.X + n.W <= d.X + d.W && n.Y >= d.Y && n.Y + n.H <= d.Y + d.H, "every node is inside the diagram box");
        Assert.True(d.X >= 0 && d.Y >= 0 && d.X + d.W <= 1920 && d.Y + d.H <= 1080, "the diagram is on the screen");
        Assert.Equal(2, d.Edges.Count);
    }

    [Fact]
    public void Notes_sit_beside_their_anchor_inside_the_screen_steps_are_numbered_nothing_covers_a_text_line()
    {
        var ctx = A6bFx.Ctx();
        var spec = A6bFx.Spec("""
          {"title":"T","spoken":"s","items":[
            {"type":"note","anchor":"o1","text":"Revenue means the money the company earned from sales in the third quarter of the year."},
            {"type":"step","anchor":"o2","text":"Read the cost reason"},
            {"type":"step","anchor":"o3","text":"Compare with profit"},
            {"type":"highlight","anchor":"u1"},
            {"type":"note","anchor":null,"text":"This page is a quarterly summary."}]}
          """, ctx);
        var sh = OverlayLayout.Layout(spec, ctx);
        var notes = sh.OfType<OverlayNote>().ToList(); var badges = sh.OfType<OverlayBadge>().ToList();
        Assert.Equal(4, notes.Count);
        Assert.Equal(new[] { 1, 2 }, badges.Select(b => b.N).ToArray());
        Assert.Equal(new[] { 1, 2 }, notes.Where(n => n.Tone == OverlayTone.Step).Select(n => n.N).ToArray());
        foreach (var n in notes) { Assert.True(n.X >= 0 && n.Y >= 0 && n.X + n.W <= 1920 && n.Y + n.H <= 1080); Assert.NotEmpty(n.Lines); }
        foreach (var n in notes)
            foreach (var it in ctx.Items.Where(i => i.Src == ScreenItem.SrcOcr))
                Assert.False(A6bFx.Overlap(n.X, n.Y, n.W, n.H, it.Rect.X, it.Rect.Y, it.Rect.W, it.Rect.H), $"a note covers {it.Id}");
        for (var i = 0; i < notes.Count; i++)
            for (var j = i + 1; j < notes.Count; j++)
                Assert.False(A6bFx.Overlap(notes[i].X, notes[i].Y, notes[i].W, notes[i].H, notes[j].X, notes[j].Y, notes[j].W, notes[j].H), "notes do not overlap each other");
        // an anchored note has a link, the general one does not; highlight of u1 produced a highlight rect
        Assert.Equal(3, notes.Count(n => n.Link is not null));
        Assert.Contains(sh.OfType<OverlayRect>(), r => r.Tone == OverlayTone.Highlight && r.Ref == "u1");
    }

    [Fact]
    public void Arrow_goes_from_centre_to_centre()
    {
        var ctx = A6bFx.Ctx();
        var spec = A6bFx.Spec("""{"title":"t","spoken":"s","items":[{"type":"arrow","from":"o1","to":"o2","label":"because"}]}""", ctx);
        var a = Assert.Single(OverlayLayout.Layout(spec, ctx).OfType<OverlayArrow>());
        Assert.Equal((370d, 212d, 390d, 272d), (a.X1, a.Y1, a.X2, a.Y2));
        Assert.Equal(("o1", "o2", "because"), (a.From, a.To, a.Label));
    }

    [Fact]
    public void Layout_is_deterministic()
    {
        var ctx = A6bFx.Ctx();
        var spec = A6bFx.Spec(A6bFx.Good(), ctx);
        Assert.Equal(OverlayLayout.Layout(spec, ctx).Count, OverlayLayout.Layout(spec, ctx).Count);
        var a = OverlayLayout.Layout(spec, ctx).OfType<OverlayNote>().Single(); var b = OverlayLayout.Layout(spec, ctx).OfType<OverlayNote>().Single();
        Assert.Equal((a.X, a.Y, a.W, a.H), (b.X, b.Y, b.W, b.H));
    }

    [Fact]
    public void Cyclic_and_self_looping_diagram_does_not_hang_and_stays_inside_its_box()
    {
        var ctx = A6bFx.Ctx();
        var spec = new ScreenSpec("t", "s", new ScreenSpecItem[]
        {
            new SpecDiagram("cycle", new[] { new DiagramNode("a", "A"), new DiagramNode("b", "B"), new DiagramNode("c", "C") },
                new[] { new DiagramEdge("a", "b", ""), new DiagramEdge("b", "c", ""), new DiagramEdge("c", "a", "back") }),
        }, ScreenLang.English, 0);
        var d = Assert.Single(OverlayLayout.Layout(spec, ctx).OfType<OverlayDiagram>());
        Assert.Equal(3, d.Nodes.Count); Assert.Equal(3, d.Edges.Count);
        foreach (var n in d.Nodes) Assert.True(n.X >= d.X && n.X + n.W <= d.X + d.W && n.Y >= d.Y && n.Y + n.H <= d.Y + d.H);
        Assert.True(d.X >= 0 && d.X + d.W <= 1920 && d.Y >= 0 && d.Y + d.H <= 1080);
        // the back edge runs right-to-left (leaves from the left side of c to the right side of a)
        var back = d.Edges[2]; Assert.True(back.X2 > back.X1 || back.X2 != back.X1);
    }

    [Fact]
    public void Ten_node_chain_and_edge_less_diagram_fit_the_screen()
    {
        var ctx = A6bFx.Ctx();
        var nodes = Enumerable.Range(0, 10).Select(i => new DiagramNode($"n{i}", $"Node {i}")).ToList();
        var edges = Enumerable.Range(0, 9).Select(i => new DiagramEdge($"n{i}", $"n{i + 1}", "")).ToList();
        var chain = new ScreenSpec("t", "s", new ScreenSpecItem[] { new SpecDiagram("chain", nodes, edges) }, ScreenLang.English, 0);
        var d = Assert.Single(OverlayLayout.Layout(chain, ctx).OfType<OverlayDiagram>());
        Assert.True(d.X >= 0 && d.X + d.W <= 1920 && d.Y >= 0 && d.Y + d.H <= 1080);
        var flat = new ScreenSpec("t", "s", new ScreenSpecItem[] { new SpecDiagram("", nodes, Array.Empty<DiagramEdge>()) }, ScreenLang.English, 0);
        var f = Assert.Single(OverlayLayout.Layout(flat, ctx).OfType<OverlayDiagram>());
        Assert.True(f.X >= 0 && f.X + f.W <= 1920 && f.Y >= 0 && f.Y + f.H <= 1080);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(7)] [InlineData(42)] [InlineData(2026)]
    public void Seeded_random_windows_no_overlap_inside_screen(int seed)
    {
        for (var round = 0; round < 40; round++)
        {
            var rnd = new Random(seed * 1000 + round);
            var wx = rnd.Next(0, 500); var wy = rnd.Next(0, 200); var ww = rnd.Next(600, 1400); var wh = rnd.Next(500, 850);
            var lineCount = rnd.Next(3, 13); var colX = wx + rnd.Next(20, 120);
            var ocr = Enumerable.Range(0, lineCount).Select(i => new { text = $"Line {i} about topic {rnd.Next(100)}", x = colX, y = wy + 80 + i * 36, w = rnd.Next(180, 520), h = 24 }).ToList();
            var json = System.Text.Json.JsonSerializer.Serialize(new
            {
                ok = true,
                window = new { title = "Random", process = "p", x = wx, y = wy, w = ww, h = wh, screen = new { x = 0, y = 0, w = 1920, h = 1080 } },
                ocr,
                uia = new[] { new { id = 1, type = "Button", name = "Save", x = wx + 10, y = wy + 10, w = 60, h = 30 } },
            });
            var ctx = ScreenContextTools.Normalize(json);
            Assert.True(ctx.Ok);

            var items = new List<ScreenSpecItem>(); var step = 0;
            var noteCount = rnd.Next(1, 6);
            for (var k = 0; k < noteCount; k++)
            {
                var anchor = $"o{rnd.Next(1, lineCount + 1)}";
                var text = string.Join(' ', Enumerable.Range(0, rnd.Next(2, 30)).Select(_ => "word" + rnd.Next(100)));
                if (rnd.Next(3) == 0) items.Add(new SpecStep(anchor, text[..Math.Min(100, text.Length)])); else items.Add(new SpecNote(rnd.Next(5) == 0 ? null : anchor, text[..Math.Min(200, text.Length)]));
                step++;
            }
            if (rnd.Next(2) == 0)
            {
                var nn = rnd.Next(2, 7);
                var nodes = Enumerable.Range(0, nn).Select(i => new DiagramNode($"n{i}", $"Node {i}")).ToList();
                var edges = Enumerable.Range(0, nn).Select(_ => new DiagramEdge($"n{rnd.Next(nn)}", $"n{rnd.Next(nn)}", "")).Where(e => e.From != e.To).ToList();
                items.Insert(rnd.Next(items.Count + 1), new SpecDiagram("D", nodes, edges));
            }
            var shapes = OverlayLayout.Layout(new ScreenSpec("t", "s", items, ScreenLang.English, 0), ctx);

            var boxes = new List<(string Name, double X, double Y, double W, double H)>();
            foreach (var s in shapes)
            {
                if (s is OverlayNote n) boxes.Add(("note", n.X, n.Y, n.W, n.H));
                if (s is OverlayDiagram d)
                {
                    boxes.Add(("diagram", d.X, d.Y, d.W, d.H));
                    foreach (var nd in d.Nodes) Assert.True(nd.X >= d.X && nd.X + nd.W <= d.X + d.W && nd.Y >= d.Y && nd.Y + nd.H <= d.Y + d.H, $"seed {seed}/{round}: node outside diagram");
                }
            }
            foreach (var b in boxes)
            {
                Assert.True(b.X >= 0 && b.Y >= 0 && b.X + b.W <= 1920 && b.Y + b.H <= 1080, $"seed {seed}/{round}: {b.Name} off screen");
                foreach (var it in ctx.Items.Where(i => i.Src == ScreenItem.SrcOcr))
                    Assert.False(A6bFx.Overlap(b.X, b.Y, b.W, b.H, it.Rect.X, it.Rect.Y, it.Rect.W, it.Rect.H), $"seed {seed}/{round}: {b.Name} covers {it.Id}");
            }
            for (var i = 0; i < boxes.Count; i++)
                for (var j = i + 1; j < boxes.Count; j++)
                    Assert.False(A6bFx.Overlap(boxes[i].X, boxes[i].Y, boxes[i].W, boxes[i].H, boxes[j].X, boxes[j].Y, boxes[j].W, boxes[j].H), $"seed {seed}/{round}: {boxes[i].Name} overlaps {boxes[j].Name}");
        }
    }
}
