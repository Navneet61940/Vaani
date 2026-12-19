// Owner 2026-12-17 (open list item 3: the avatar overlay on a second monitor / at another DPI). The overlay remembered its position, but the start-up check
// compared it with the PRIMARY monitor's work area only, so a place on a second monitor (left of the primary = negative X, or right of it) was thrown away and
// she jumped back to the primary's corner on every start. The check is now made in PHYSICAL pixels against EVERY monitor's work area (one unit, no DPI
// conversion), and a position that shows less than a small part of her on any monitor (a monitor that was unplugged) falls back to the primary's corner.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace VAANI.Shell.Overlay;

/// <summary>A rectangle in physical pixels (left, top, right, bottom).</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
}

public static class OverlayPlacement
{
    /// <summary>How much of the overlay (physical pixels, each way) must lie on one monitor's work area for a remembered place to be kept.</summary>
    public const int MinVisiblePx = 48;

    /// <summary>Pure: true when at least <paramref name="minVisible"/> x <paramref name="minVisible"/> pixels of the window lie on ONE work area
    /// (or the whole window, when it is smaller than that).</summary>
    public static bool VisibleEnough(PixelRect window, IReadOnlyList<PixelRect> workAreas, int minVisible = MinVisiblePx)
    {
        if (window.Width <= 0 || window.Height <= 0 || workAreas is null) return false;
        var needW = Math.Min(minVisible, window.Width);
        var needH = Math.Min(minVisible, window.Height);
        foreach (var wa in workAreas)
        {
            var w = Math.Min(window.Right, wa.Right) - Math.Max(window.Left, wa.Left);
            var h = Math.Min(window.Bottom, wa.Bottom) - Math.Max(window.Top, wa.Top);
            if (w >= needW && h >= needH) return true;
        }
        return false;
    }

    /// <summary>The real window: its rectangle and every monitor's work area, read from Windows. Null when they cannot be read (no handle yet, a failed call):
    /// the caller then keeps its older primary-monitor check.</summary>
    public static bool? WindowVisibleEnough(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        try
        {
            if (!GetWindowRect(hwnd, out var r)) return null;
            var areas = WorkAreas();
            if (areas.Count == 0) return null;
            return VisibleEnough(new PixelRect(r.Left, r.Top, r.Right, r.Bottom), areas);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Every monitor's work area (taskbar excluded), physical pixels.</summary>
    public static IReadOnlyList<PixelRect> WorkAreas()
    {
        var list = new List<PixelRect>();
        MonitorEnumProc proc = (IntPtr monitor, IntPtr hdc, ref Rect rc, IntPtr data) =>
        {
            var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref mi)) list.Add(new PixelRect(mi.Work.Left, mi.Work.Top, mi.Work.Right, mi.Work.Bottom));
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
        GC.KeepAlive(proc);
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect rc, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
