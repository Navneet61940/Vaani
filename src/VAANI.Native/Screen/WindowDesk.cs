// Owner 2026-12-15 (Window Desk, docs/PLAN_WORKTRAIL_WINDOWDESK_2026-12-15.md): where the person's windows sit, and the pure math that decides where they SHOULD sit.
// Nothing here sends a key or a click to another app and nothing here closes a window: it only moves / sizes / minimises / maximises / focuses.
// Coordinates are physical screen pixels. The pure part (LayoutMath) has no OS call, so every layout is tested without a screen.
namespace VAANI.Native.Screen;

public readonly record struct DeskRect(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;
    public long Area => (long)Math.Max(0, W) * Math.Max(0, H);

    public DeskRect Intersect(DeskRect o)
    {
        var x0 = Math.Max(X, o.X); var y0 = Math.Max(Y, o.Y);
        var x1 = Math.Min(Right, o.Right); var y1 = Math.Min(Bottom, o.Bottom);
        return x1 > x0 && y1 > y0 ? new DeskRect(x0, y0, x1 - x0, y1 - y0) : new DeskRect(x0, y0, 0, 0);
    }

    public override string ToString() => $"{W}x{H} at ({X},{Y})";
}

/// <summary>One monitor. <see cref="Index"/> is 1-based, numbered from the LEFT (then top), so "monitor 2" is the second one from the left.</summary>
public sealed record DeskMonitor(int Index, DeskRect Bounds, DeskRect Work, bool Primary);

public enum DeskShow { Normal, Minimized, Maximized }

/// <summary>How a window sits: its show state and its NORMAL (restored) rectangle in screen pixels (the raw window rectangle, shadow border included).</summary>
public sealed record WindowState(DeskShow Show, DeskRect Rect);

/// <summary><paramref name="Visible"/> = what the eye sees (no invisible shadow border). <paramref name="MonitorIndex"/> = the monitor holding most of it.
/// <paramref name="Popup"/> = a dialog / pop-up: it has an owner window (message boxes, Save As, settings dialogs) or is always on top (toasts, overlays).
/// <paramref name="Owner"/> = that owner window (0 = none), so a pop-up can be named together with the window it belongs to.</summary>
public sealed record DeskWindow(nint Hwnd, string Title, string Process, int Pid, WindowState State, DeskRect Visible, int MonitorIndex, bool Popup = false, nint Owner = 0);

/// <summary><paramref name="Exact"/> false = the window moved but the app kept another size (its own minimum / maximum), said honestly by the caller.</summary>
public sealed record PlaceResult(bool Ok, bool Exact, string Detail, DeskRect? Actual = null);

/// <summary>The OS side of window placement (Win32WindowDesk in production, a fake in unit tests).</summary>
public interface IWindowDesk
{
    IReadOnlyList<DeskMonitor> Monitors();
    /// <summary>Visible, titled, top-level windows in z-order (top first), minimised ones included. Policy (sensitive / own windows) is the caller's.</summary>
    IReadOnlyList<DeskWindow> Windows();
    DeskWindow? Get(nint hwnd);
    nint Foreground();
    /// <summary>Normal state, with the VISIBLE rectangle of the window equal to <paramref name="visible"/> (the invisible shadow border is compensated).</summary>
    PlaceResult Place(nint hwnd, DeskRect visible);
    PlaceResult SetShow(nint hwnd, DeskShow show);
    /// <summary>Puts a window back exactly as captured (show state + normal rectangle).</summary>
    PlaceResult Restore(nint hwnd, WindowState state);
    /// <summary>Brings the window to the front with the keyboard; false when Windows refused (said honestly, never claimed).</summary>
    bool Focus(nint hwnd);
}

public enum DeskLayout { LeftRight, TopBottom, Grid, Cascade, Left, Right, Top, Bottom, Center }

public static class LayoutMath
{
    public const int CascadeStep = 36;

    /// <summary>The layout a name stands for (English / Hinglish / Hindi names of the closed set); null = not a layout.</summary>
    public static DeskLayout? Parse(string? name) => (name ?? "").Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_") switch
    {
        "left_right" or "side_by_side" or "sidebyside" or "split" or "columns" or "baju_baju" => DeskLayout.LeftRight,
        "top_bottom" or "stacked" or "rows" or "upar_neeche" => DeskLayout.TopBottom,
        "grid" or "tile" or "tiled" => DeskLayout.Grid,
        "cascade" or "stair" => DeskLayout.Cascade,
        "left" or "left_half" => DeskLayout.Left,
        "right" or "right_half" => DeskLayout.Right,
        "top" or "top_half" => DeskLayout.Top,
        "bottom" or "bottom_half" => DeskLayout.Bottom,
        "center" or "centre" => DeskLayout.Center,
        _ => null,
    };

    /// <summary>Splits <paramref name="total"/> pixels into <paramref name="parts"/> segments with <paramref name="gap"/> between them; the segments plus the gaps cover the total exactly.</summary>
    public static IReadOnlyList<(int Start, int Size)> Split(int total, int parts, int gap)
    {
        var res = new List<(int, int)>(parts);
        var usable = total - gap * (parts - 1);
        var baseSize = usable / parts; var extra = usable % parts;
        var at = 0;
        for (var i = 0; i < parts; i++)
        {
            var size = baseSize + (i < extra ? 1 : 0);
            res.Add((at, size));
            at += size + gap;
        }
        return res;
    }

    /// <summary>The rectangle of each of <paramref name="count"/> windows (same order as the windows). Null = this layout cannot hold that many (halves and
    /// centre hold exactly one window; every layout needs at least one; the work area must be large enough for a usable window).</summary>
    public static IReadOnlyList<DeskRect>? Plan(DeskLayout layout, int count, DeskRect work, int gap = 0, int minW = 160, int minH = 100)
    {
        if (count < 1 || work.W <= 0 || work.H <= 0 || gap < 0) return null;
        List<DeskRect> r = new(count);
        switch (layout)
        {
            case DeskLayout.LeftRight:
                foreach (var (s, z) in Split(work.W, count, gap)) r.Add(new DeskRect(work.X + s, work.Y, z, work.H));
                break;
            case DeskLayout.TopBottom:
                foreach (var (s, z) in Split(work.H, count, gap)) r.Add(new DeskRect(work.X, work.Y + s, work.W, z));
                break;
            case DeskLayout.Grid:
            {
                var cols = (int)Math.Ceiling(Math.Sqrt(count));
                var rows = (int)Math.Ceiling(count / (double)cols);
                var rowSplit = Split(work.H, rows, gap);
                var left = count;
                for (var row = 0; row < rows; row++)
                {
                    var inRow = Math.Min(cols, left); left -= inRow;   // the last row's windows share the whole width: nothing is left empty
                    foreach (var (s, z) in Split(work.W, inRow, gap)) r.Add(new DeskRect(work.X + s, work.Y + rowSplit[row].Start, z, rowSplit[row].Size));
                }
                break;
            }
            case DeskLayout.Cascade:
            {
                var w = work.W * 70 / 100; var h = work.H * 70 / 100;
                for (var i = 0; i < count; i++)
                    r.Add(new DeskRect(work.X + Math.Min(i * CascadeStep, work.W - w), work.Y + Math.Min(i * CascadeStep, work.H - h), w, h));
                break;
            }
            case DeskLayout.Left when count == 1: r.Add(new DeskRect(work.X, work.Y, work.W / 2, work.H)); break;
            case DeskLayout.Right when count == 1: { var half = work.W / 2; r.Add(new DeskRect(work.X + half, work.Y, work.W - half, work.H)); break; }
            case DeskLayout.Top when count == 1: r.Add(new DeskRect(work.X, work.Y, work.W, work.H / 2)); break;
            case DeskLayout.Bottom when count == 1: { var half = work.H / 2; r.Add(new DeskRect(work.X, work.Y + half, work.W, work.H - half)); break; }
            case DeskLayout.Center when count == 1:
            {
                var w = work.W * 60 / 100; var h = work.H * 60 / 100;
                r.Add(new DeskRect(work.X + (work.W - w) / 2, work.Y + (work.H - h) / 2, w, h));
                break;
            }
            default: return null;
        }
        return r.All(x => x.W >= minW && x.H >= minH) ? r : null;
    }

    /// <summary>The monitor holding most of <paramref name="rect"/>; the primary one when the rectangle is on none (a window dragged off every screen).</summary>
    public static DeskMonitor? MonitorOf(DeskRect rect, IReadOnlyList<DeskMonitor> monitors)
    {
        DeskMonitor? best = null; long bestArea = 0;
        foreach (var m in monitors)
        {
            var a = rect.Intersect(m.Bounds).Area;
            if (a > bestArea) { best = m; bestArea = a; }
        }
        return best ?? monitors.FirstOrDefault(m => m.Primary) ?? monitors.FirstOrDefault();
    }
}
