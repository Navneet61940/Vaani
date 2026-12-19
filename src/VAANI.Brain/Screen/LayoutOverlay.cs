// Port of the original screen-explain design layout: constants + helpers (lines 96-115) and layoutOverlay (117-149).
// Deterministic. Notes sit beside their anchor on free columns, inside the screen; diagram is layered left to right and cycle-safe.
// Deliberate improvement over the legacy code: when the best legacy candidate would still cover readable text, a grid
// scan over the screen looks for a spot that covers nothing (nearest to the anchor) before accepting an overlap.
namespace VAANI.Brain.Screen;

public static class OverlayLayout
{
    private const double Font = 15, LineH = 20, Pad = 10, NoteW = 270;

    private static double JsRound(double v) => Math.Floor(v + 0.5);

    private static double Area(ScreenRect a, ScreenRect b)
    {
        var w = Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X);
        var h = Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }

    /// <summary>JS wrapLines: greedy word wrap sized from the box width.</summary>
    public static IReadOnlyList<string> WrapLines(string text, double w)
    {
        var per = Math.Max(8, (int)Math.Floor((w - 2 * Pad) / (Font * 0.56)));
        var lines = new List<string>(); var cur = "";
        foreach (var wd in (text ?? "").Split(' '))
        {
            if ((cur + " " + wd).Trim().Length > per && cur.Length > 0) { lines.Add(cur); cur = wd; }
            else cur = (cur + " " + wd).Trim();
        }
        if (cur.Length > 0) lines.Add(cur);
        return lines;
    }

    private static ScreenRect Clamp(double x, double y, double w, double h, ScreenRect s) =>
        new(Math.Min(Math.Max(x, s.X + 6), s.X + s.W - w - 6), Math.Min(Math.Max(y, s.Y + 6), s.Y + s.H - h - 6), w, h);

    /// <summary>The best free spot for a w x h box near `near`: the candidate that covers the least readable text, kept inside the screen.</summary>
    private static ScreenRect Place(double w, double h, ScreenRect? near, ScreenRect screen, List<ScreenRect> occupied, IEnumerable<(double X, double Y)> candidates)
    {
        var cand = candidates.ToList();
        if (near is { } n)
            foreach (var (dx, dy) in new[] { (n.W + 14, 0.0), (-(w + 14), 0.0), (0.0, n.H + 10), (0.0, -(h + 10)), (n.W + 14, -h / 2), (-(w + 14), -h / 2) })
                cand.Add((JsRound(n.X + dx), JsRound(n.Y + dy)));
        var tries = new List<(ScreenRect R, double Score, double Overlap)>();
        foreach (var (cx, cy) in cand)
        {
            var r = Clamp(cx, cy, w, h, screen);
            var ov = occupied.Sum(o => Area(r, o));
            var dist = near is { } nn ? Math.Sqrt((r.X - nn.X) * (r.X - nn.X) + (r.Y - nn.Y) * (r.Y - nn.Y)) : 0;
            tries.Add((r, ov * 4 + dist, ov));
        }
        var best = tries.OrderBy(t => t.Score).Cast<(ScreenRect R, double Score, double Overlap)?>().FirstOrDefault();
        if (best is null) return new ScreenRect(screen.X + 20, screen.Y + 20, w, h);
        if (best.Value.Overlap <= 0) return best.Value.R;

        // fallback: grid scan for a spot that covers nothing, nearest to the anchor (or to the first candidate)
        var (ax, ay) = near is { } a ? (a.X, a.Y) : (cand.Count > 0 ? cand[0] : (screen.X + 20, screen.Y + 20));
        ScreenRect? free = null; var bestD = double.MaxValue;
        var maxX = screen.X + screen.W - w - 6; var maxY = screen.Y + screen.H - h - 6;
        for (var y = screen.Y + 6; y <= maxY; y += 10)
            for (var x = screen.X + 6; x <= maxX; x += 10)
            {
                var d = (x - ax) * (x - ax) + (y - ay) * (y - ay);
                if (d >= bestD) continue;
                var r = new ScreenRect(x, y, w, h);
                if (occupied.Any(o => Area(r, o) > 0)) continue;
                free = r; bestD = d;
            }
        return free ?? best.Value.R;
    }

    /// <summary>Longest-path layers (cycle-safe): a flow reads left to right.</summary>
    private static Dictionary<string, int> LayerNodes(IReadOnlyList<DiagramNode> nodes, IReadOnlyList<DiagramEdge> edges)
    {
        var layer = nodes.ToDictionary(n => n.Id, _ => 0);
        for (var pass = 0; pass < nodes.Count; pass++)
        {
            var ch = false;
            foreach (var e in edges)
            {
                if (!layer.ContainsKey(e.From) || !layer.ContainsKey(e.To)) continue;
                var l = layer[e.From] + 1;
                if (l > layer[e.To] && l < nodes.Count) { layer[e.To] = l; ch = true; }
            }
            if (!ch) break;
        }
        return layer;
    }

    private static ScreenRect Frame(ScreenItem a) => new(a.Rect.X - 3, a.Rect.Y - 2, a.Rect.W + 6, a.Rect.H + 4);

    /// <summary>Spec + screen context -> absolute screen shapes (the renderer only draws them). Items whose anchor is not in the context are skipped (validation already dropped them).</summary>
    public static IReadOnlyList<OverlayShape> Layout(ScreenSpec spec, ScreenContext ctx)
    {
        var idx = ScreenContextTools.ItemIndex(ctx);
        var scr = ctx.Screen; var win = ctx.Window.Rect;
        var shapes = new List<OverlayShape>();
        var occupied = ctx.Items.Select(i => i.Rect).ToList();
        var ink = ctx.Items.Where(i => i.Src == ScreenItem.SrcOcr).ToList();
        var inkR = ink.Count > 0 ? ink.Max(i => i.Rect.X + i.Rect.W) : win.X + win.W;
        var inkL = ink.Count > 0 ? ink.Min(i => i.Rect.X) : win.X;
        IEnumerable<(double, double)> Margins(ScreenRect a, double w) => new[] { (inkR + 16, a.Y), (inkL - w - 16, a.Y), (win.X + win.W - w - 16, a.Y) };
        var n = 0;

        foreach (var it in spec.Items)
        {
            switch (it)
            {
                case SpecHighlight hl when idx.TryGetValue(hl.Anchor, out var a):
                    { var f = Frame(a); shapes.Add(new OverlayRect(f.X, f.Y, f.W, f.H, OverlayTone.Highlight, a.Id)); break; }

                case SpecArrow ar when idx.TryGetValue(ar.From, out var fa) && idx.TryGetValue(ar.To, out var ta):
                    shapes.Add(new OverlayArrow(JsRound(fa.Rect.X + fa.Rect.W / 2), JsRound(fa.Rect.Y + fa.Rect.H / 2), JsRound(ta.Rect.X + ta.Rect.W / 2), JsRound(ta.Rect.Y + ta.Rect.H / 2), ar.Label, fa.Id, ta.Id));
                    break;

                case SpecStep st when idx.TryGetValue(st.Anchor, out var sa):
                    {
                        n++;
                        const double w = 250; var lines = WrapLines(st.Text, w); var h = lines.Count * LineH + 2 * Pad;
                        var r = Place(w, h, sa.Rect, scr, occupied, Margins(sa.Rect, w)); occupied.Add(r);
                        var f = Frame(sa);
                        shapes.Add(new OverlayRect(f.X, f.Y, f.W, f.H, OverlayTone.Step, sa.Id));
                        shapes.Add(new OverlayBadge(Math.Max(scr.X + 4, sa.Rect.X - 30), sa.Rect.Y + JsRound(sa.Rect.H / 2) - 13, n));
                        shapes.Add(new OverlayNote(r.X, r.Y, r.W, r.H, lines, OverlayTone.Step, n,
                            new OverlayLink(sa.Rect.X + sa.Rect.W, sa.Rect.Y + JsRound(sa.Rect.H / 2), r.X, r.Y + JsRound(r.H / 2))));
                        break;
                    }

                case SpecNote nt:
                    {
                        ScreenItem? a = nt.Anchor is not null && idx.TryGetValue(nt.Anchor, out var found) ? found : null;
                        if (nt.Anchor is not null && a is null) break;
                        var w = NoteW; var lines = WrapLines(nt.Text, w); var h = lines.Count * LineH + 2 * Pad;
                        IEnumerable<(double, double)> cands = a is not null
                            ? Margins(a.Rect, w)
                            : new[] { (win.X + win.W - w - 24, win.Y + 70), (win.X + 24, win.Y + win.H - h - 24) };
                        var r = Place(w, h, a?.Rect, scr, occupied, cands); occupied.Add(r);
                        OverlayLink? link = null;
                        if (a is not null)
                        {
                            var right = r.X >= a.Rect.X;
                            link = new OverlayLink(a.Rect.X + (right ? a.Rect.W : 0), a.Rect.Y + JsRound(a.Rect.H / 2), r.X + (right ? 0 : r.W), r.Y + JsRound(r.H / 2));
                        }
                        shapes.Add(new OverlayNote(r.X, r.Y, r.W, r.H, lines, a is not null ? OverlayTone.Note : OverlayTone.General, 0, link));
                        if (a is not null) { var f = Frame(a); shapes.Add(new OverlayRect(f.X, f.Y, f.W, f.H, OverlayTone.Note, a.Id)); }
                        break;
                    }

                case SpecDiagram dg when dg.Nodes.Count > 0:
                    shapes.Add(LayoutDiagram(dg, scr, win, occupied));
                    break;
            }
        }
        return shapes;
    }

    private static OverlayDiagram LayoutDiagram(SpecDiagram it, ScreenRect scr, ScreenRect win, List<ScreenRect> occupied)
    {
        var layer = LayerNodes(it.Nodes, it.Edges);
        var cols = layer.Values.Max() + 1;
        var byLayer = Enumerable.Range(0, cols).Select(_ => new List<DiagramNode>()).ToList();
        foreach (var nd in it.Nodes) byLayer[layer[nd.Id]].Add(nd);
        const double NW = 124, NH = 44, GX = 38, GY = 16;
        var rows = byLayer.Max(l => l.Count); var titleH = it.Title.Length > 0 ? 30 : 8;
        var W = Math.Min(scr.W - 40, cols * NW + (cols - 1) * GX + 2 * Pad + 4);
        var H = titleH + rows * NH + (rows - 1) * GY + 2 * Pad;
        var cands = new List<(double, double)>
        {
            (win.X + win.W - W - 24, win.Y + win.H - H - 24), (win.X + win.W - W - 24, win.Y + 70), (win.X + 24, win.Y + win.H - H - 24),
        };
        if (win.X + win.W + 10 + W <= scr.X + scr.W) cands.Insert(0, (win.X + win.W + 10, win.Y + 40));
        var r = Place(W, H, null, scr, occupied, cands); occupied.Add(r);

        var pos = new Dictionary<string, OverlayDiagramNode>();
        for (var ci = 0; ci < byLayer.Count; ci++)
        {
            var col = byLayer[ci];
            var colH = col.Count * NH + (col.Count - 1) * GY;
            var y0 = r.Y + titleH + Pad + JsRound((rows * NH + (rows - 1) * GY - colH) / 2);
            for (var ri = 0; ri < col.Count; ri++)
                pos[col[ri].Id] = new OverlayDiagramNode(r.X + Pad + ci * (NW + GX), y0 + ri * (NH + GY), NW, NH, col[ri].Label);
        }
        var edges = new List<OverlayDiagramEdge>();
        foreach (var e in it.Edges)
        {
            if (!pos.TryGetValue(e.From, out var a) || !pos.TryGetValue(e.To, out var b)) continue;
            var forward = b.X >= a.X;
            edges.Add(new OverlayDiagramEdge(forward ? a.X + a.W : a.X, a.Y + a.H / 2, forward ? b.X : b.X + b.W, b.Y + b.H / 2, e.Label));
        }
        return new OverlayDiagram(r.X, r.Y, r.W, r.H, it.Title, it.Nodes.Select(nd => pos[nd.Id]).ToList(), edges);
    }
}
