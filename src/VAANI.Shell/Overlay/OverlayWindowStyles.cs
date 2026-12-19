using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace VAANI.Shell.Overlay;

/// <summary>Extended window style math for the Screen Lens window (pure, testable) plus the one interop call that applies it.</summary>
public static class OverlayWindowStyles
{
    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_TRANSPARENT = 0x00000020L;
    public const long WS_EX_TOOLWINDOW = 0x00000080L;
    public const long WS_EX_LAYERED = 0x00080000L;
    public const long WS_EX_NOACTIVATE = 0x08000000L;

    /// <summary>The four flags that make the overlay click-through, hidden from Alt+Tab and never focus-stealing.</summary>
    public const long OverlayFlags = WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;

    public static long Apply(long exStyle) => exStyle | OverlayFlags;
    public static long Remove(long exStyle) => exStyle & ~OverlayFlags;
    public static bool IsClickThrough(long exStyle) => (exStyle & OverlayFlags) == OverlayFlags;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    /// <summary>Applies the overlay flags to a real window handle. Returns false (honestly) when the handle is invalid or the call fails.</summary>
    public static bool ApplyTo(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var current = GetWindowLong(hwnd, GWL_EXSTYLE);
        var updated = unchecked((int)Apply(unchecked((uint)current)));
        SetWindowLong(hwnd, GWL_EXSTYLE, updated);
        return IsClickThrough(unchecked((uint)GetWindowLong(hwnd, GWL_EXSTYLE)));
    }

    public const uint WDA_NONE = 0x0;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint affinity);

    /// <summary>Keeps the overlay out of screenshots / screen recordings (Windows 10 2004+). Returns true only when the affinity reads back as set.</summary>
    public static bool ExcludeFromCapture(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (!SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)) return false;
        return GetWindowDisplayAffinity(hwnd, out var a) && a == WDA_EXCLUDEFROMCAPTURE;
    }
}
