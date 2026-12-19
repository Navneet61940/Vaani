using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Brain.Screen;

namespace VAANI.Shell.Overlay;

/// <summary>Window-independent drawing primitives (already in DIPs). Colours are #AARRGGBB strings.</summary>
public abstract record OverlayPrimitive;
public sealed record PrimRect(double X, double Y, double W, double H, string Stroke, string Fill, double Thickness, double Radius, string Tag) : OverlayPrimitive;
public sealed record PrimEllipse(double X, double Y, double W, double H, string Stroke, string Fill, double Thickness, string Tag) : OverlayPrimitive;
public sealed record PrimLine(double X1, double Y1, double X2, double Y2, string Stroke, double Thickness, bool Dashed, string Tag) : OverlayPrimitive;
public sealed record PrimPolygon(IReadOnlyList<(double X, double Y)> Points, string Fill, string Tag) : OverlayPrimitive;
public sealed record PrimText(double X, double Y, double W, string Text, double Size, string Color, bool Bold, bool Centered, string Tag) : OverlayPrimitive;

/// <summary>Pure mapping Brain overlay shapes (physical pixels) -> drawing primitives (DIPs). No WPF objects, so it is testable without a window.</summary>
public static class OverlayShapeMapper
{
    public const string FontFamily = "Segoe UI Variable, Segoe UI, Nirmala UI";
    public const string Night1 = "#EB0B1442";   // panel, ~92 % opaque
    public const string Ink = "#FFF4F6FF";
    public const string InkSoft = "#FFA9B1D6";
    public const string Primary = "#FF0B3CF2";
    public const string PrimaryHi = "#FF5B7BFF";
    public const string Pulse = "#FFFF8F3C";
    public const string Clear = "#00000000";

    private const double Font = 15, LineH = 20, Pad = 10;

    public static string ToneColor(OverlayTone t) => t switch
    {
        OverlayTone.Step => Pulse,
        OverlayTone.Highlight => PrimaryHi,
        OverlayTone.Note => PrimaryHi,
        _ => InkSoft,
    };

    public static IReadOnlyList<OverlayPrimitive> Map(IReadOnlyList<OverlayShape> shapes, OverlayDpiConverter c)
    {
        var o = new List<OverlayPrimitive>();
        foreach (var s in shapes ?? Array.Empty<OverlayShape>())
        {
            switch (s)
            {
                case OverlayRect r:
                    o.Add(new PrimRect(c.X(r.X), c.Y(r.Y), c.W(r.W), c.H(r.H), ToneColor(r.Tone), Clear, 2.5, 6, "rect:" + r.Ref));
                    break;
                case OverlayBadge b:
                    {
                        var size = c.Len(26);
                        var x = c.X(b.X); var y = c.Y(b.Y);
                        o.Add(new PrimEllipse(x, y, size, size, Ink, Pulse, 1.5, "badge:" + b.N));
                        o.Add(new PrimText(x, y + (size - c.Len(Font) * 1.3) / 2, size, b.N.ToString(System.Globalization.CultureInfo.InvariantCulture), c.Len(Font), Night1, true, true, "badge-n:" + b.N));
                        break;
                    }
                case OverlayNote n:
                    AddNote(o, n, c);
                    break;
                case OverlayArrow a:
                    AddArrow(o, c.X(a.X1), c.Y(a.Y1), c.X(a.X2), c.Y(a.Y2), Pulse, "arrow:" + a.From + ">" + a.To);
                    if (!string.IsNullOrEmpty(a.Label))
                    {
                        var mx = (c.X(a.X1) + c.X(a.X2)) / 2; var my = (c.Y(a.Y1) + c.Y(a.Y2)) / 2;
                        var w = c.Len(Math.Max(60, a.Label.Length * Font * 0.6 + 2 * Pad));
                        o.Add(new PrimRect(mx - w / 2, my - c.Len(12), w, c.Len(24), Pulse, Night1, 1, 6, "arrow-label-bg"));
                        o.Add(new PrimText(mx - w / 2, my - c.Len(10), w, a.Label, c.Len(13), Ink, false, true, "arrow-label"));
                    }
                    break;
                case OverlayDiagram d:
                    AddDiagram(o, d, c);
                    break;
            }
        }
        return o;
    }

    private static void AddNote(List<OverlayPrimitive> o, OverlayNote n, OverlayDpiConverter c)
    {
        var col = ToneColor(n.Tone);
        if (n.Link is { } l) o.Add(new PrimLine(c.X(l.X1), c.Y(l.Y1), c.X(l.X2), c.Y(l.Y2), col, 2, false, "note-link"));
        var x = c.X(n.X); var y = c.Y(n.Y);
        o.Add(new PrimRect(x, y, c.W(n.W), c.H(n.H), col, Night1, 1.5, 8, "note"));
        var lines = n.Lines ?? Array.Empty<string>();
        for (var i = 0; i < lines.Count; i++)
            o.Add(new PrimText(x + c.Len(Pad), y + c.Len(Pad + i * LineH), c.W(n.W) - 2 * c.Len(Pad), lines[i], c.Len(Font), Ink, false, false, "note-line:" + i));
    }

    private static void AddArrow(List<OverlayPrimitive> o, double x1, double y1, double x2, double y2, string col, string tag)
    {
        o.Add(new PrimLine(x1, y1, x2, y2, col, 2.5, false, tag));
        var ang = Math.Atan2(y2 - y1, x2 - x1); const double len = 12, spread = 0.45;
        o.Add(new PrimPolygon(new[]
        {
            (x2, y2),
            (x2 - len * Math.Cos(ang - spread), y2 - len * Math.Sin(ang - spread)),
            (x2 - len * Math.Cos(ang + spread), y2 - len * Math.Sin(ang + spread)),
        }, col, tag + ":head"));
    }

    private static void AddDiagram(List<OverlayPrimitive> o, OverlayDiagram d, OverlayDpiConverter c)
    {
        o.Add(new PrimRect(c.X(d.X), c.Y(d.Y), c.W(d.W), c.H(d.H), PrimaryHi, Night1, 1.5, 10, "diagram"));
        if (!string.IsNullOrEmpty(d.Title))
            o.Add(new PrimText(c.X(d.X) + c.Len(Pad), c.Y(d.Y) + c.Len(6), c.W(d.W) - 2 * c.Len(Pad), d.Title, c.Len(14), InkSoft, true, false, "diagram-title"));
        foreach (var e in d.Edges ?? Array.Empty<OverlayDiagramEdge>())
        {
            AddArrow(o, c.X(e.X1), c.Y(e.Y1), c.X(e.X2), c.Y(e.Y2), InkSoft, "diagram-edge");
            if (!string.IsNullOrEmpty(e.Label))
                o.Add(new PrimText((c.X(e.X1) + c.X(e.X2)) / 2 - c.Len(30), (c.Y(e.Y1) + c.Y(e.Y2)) / 2 - c.Len(16), c.Len(60), e.Label, c.Len(12), InkSoft, false, true, "diagram-edge-label"));
        }
        foreach (var n in d.Nodes ?? Array.Empty<OverlayDiagramNode>())
        {
            o.Add(new PrimRect(c.X(n.X), c.Y(n.Y), c.W(n.W), c.H(n.H), Primary, "#FF0E1A55", 1.5, 6, "diagram-node"));
            o.Add(new PrimText(c.X(n.X) + c.Len(4), c.Y(n.Y) + c.H(n.H) / 2 - c.Len(Font) * 0.65, c.W(n.W) - c.Len(8), n.Label, c.Len(13), Ink, false, true, "diagram-node-label"));
        }
    }
}
