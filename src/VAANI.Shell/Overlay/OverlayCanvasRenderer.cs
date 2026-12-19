using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace VAANI.Shell.Overlay;

/// <summary>Turns drawing primitives into WPF elements on a Canvas. Thin by design; the logic is in <see cref="OverlayShapeMapper"/>.</summary>
public static class OverlayCanvasRenderer
{
    private static Brush B(string argb)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(argb));
        b.Freeze();
        return b;
    }

    public static void Render(Canvas canvas, IReadOnlyList<OverlayPrimitive> prims)
    {
        canvas.Children.Clear();
        foreach (var p in prims)
        {
            UIElement? el = null;
            switch (p)
            {
                case PrimRect r:
                    el = new Rectangle { Width = Math.Max(0, r.W), Height = Math.Max(0, r.H), RadiusX = r.Radius, RadiusY = r.Radius, Stroke = B(r.Stroke), StrokeThickness = r.Thickness, Fill = B(r.Fill) };
                    Canvas.SetLeft(el, r.X); Canvas.SetTop(el, r.Y);
                    break;
                case PrimEllipse e:
                    el = new Ellipse { Width = Math.Max(0, e.W), Height = Math.Max(0, e.H), Stroke = B(e.Stroke), StrokeThickness = e.Thickness, Fill = B(e.Fill) };
                    Canvas.SetLeft(el, e.X); Canvas.SetTop(el, e.Y);
                    break;
                case PrimLine l:
                    var line = new Line { X1 = l.X1, Y1 = l.Y1, X2 = l.X2, Y2 = l.Y2, Stroke = B(l.Stroke), StrokeThickness = l.Thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                    if (l.Dashed) line.StrokeDashArray = new DoubleCollection { 4, 3 };
                    el = line;
                    break;
                case PrimPolygon g:
                    var poly = new Polygon { Fill = B(g.Fill) };
                    foreach (var (x, y) in g.Points) poly.Points.Add(new Point(x, y));
                    el = poly;
                    break;
                case PrimText t:
                    var tb = new TextBlock
                    {
                        Text = t.Text, FontFamily = new FontFamily(OverlayShapeMapper.FontFamily), FontSize = Math.Max(1, t.Size),
                        Foreground = B(t.Color), FontWeight = t.Bold ? FontWeights.SemiBold : FontWeights.Normal,
                        Width = Math.Max(1, t.W), TextAlignment = t.Centered ? TextAlignment.Center : TextAlignment.Left,
                        TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                    };
                    Canvas.SetLeft(tb, t.X); Canvas.SetTop(tb, t.Y);
                    el = tb;
                    break;
            }
            if (el is FrameworkElement fe) fe.Tag = p.GetType().Name;
            if (el is not null) canvas.Children.Add(el);
        }
    }
}
