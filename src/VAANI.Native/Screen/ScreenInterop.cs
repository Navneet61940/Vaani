// Win32 / GDI interop for the screen source: window enumeration (z-order), desktop (lock) detection, DPI awareness, GDI capture.
// Ported from the original design tools/screen/screen-context.ps1 MnxWin (lines 14-31). No System.Drawing: a top-down 32-bit DIB section is used.
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using VAANI.Brain.Screen;

namespace VAANI.Native.Screen;

internal static class Win
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] public static extern nint GetTopWindow(nint h);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint h, uint cmd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] public static extern int GetWindowTextLengthW(nint h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] public static extern int GetWindowLong(nint h, int i);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] public static extern bool PrintWindow(nint h, nint hdc, uint flags);
    [DllImport("user32.dll")] public static extern nint GetDC(nint h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(nint h, nint dc);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] public static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] public static extern bool CloseDesktop(nint d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetUserObjectInformationW(nint h, int idx, StringBuilder buf, int len, out int needed);
    [DllImport("user32.dll")] public static extern nint SetThreadDpiAwarenessContext(nint ctx);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(nint h, int a, out int v, int sz);
    [DllImport("gdi32.dll")] public static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll")] public static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] public static extern nint CreateDIBSection(nint dc, ref BITMAPINFOHEADER bmi, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] public static extern bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);

    public const nint DpiPerMonitorAwareV2 = -4;
    public const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000, PW_RENDERFULLCONTENT = 2, DESKTOP_READOBJECTS = 1;

    public static ScreenRect VirtualScreen() =>
        new(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    public static string Title(nint h)
    {
        int len = GetWindowTextLengthW(h); if (len <= 0) return "";
        var sb = new StringBuilder(Math.Min(len + 1, 1024)); GetWindowTextW(h, sb, sb.Capacity); return sb.ToString();
    }

    public static WindowCandidate? Describe(nint h)
    {
        if (!IsWindow(h) || !GetWindowRect(h, out var r)) return null;
        int ex = GetWindowLong(h, -20);
        DwmGetWindowAttribute(h, 14, out int cloaked, 4);
        GetWindowThreadProcessId(h, out uint pid);
        return new WindowCandidate(h, Title(h), ProcessName((int)pid), (int)pid, r.L, r.T, r.R - r.L, r.B - r.T,
            IsWindowVisible(h), IsIconic(h), (ex & 0x80) != 0, (ex & 0x08000000) != 0, (ex & 0x20) != 0, cloaked != 0);
    }

    public static string ProcessName(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; } catch { return ""; }
    }

    /// <summary>Top-level windows in z-order, top first.</summary>
    public static IEnumerable<WindowCandidate> ZOrder()
    {
        for (nint h = GetTopWindow(0); h != 0; h = GetWindow(h, 2))
        {
            // Cheap pre-filter before the (costly) process-name lookup.
            if (!IsWindowVisible(h) || IsIconic(h)) continue;
            if (GetWindowTextLengthW(h) <= 0) continue;
            var c = Describe(h); if (c is not null) yield return c;
        }
    }

    /// <summary>The desktop that currently receives input: openable + "Default" = the user's interactive desktop; otherwise locked / secure.</summary>
    public static (string? Name, bool Openable) InputDesktop()
    {
        nint d = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
        if (d == 0) return (null, false);
        try
        {
            var sb = new StringBuilder(256);
            return GetUserObjectInformationW(d, 2, sb, sb.Capacity * 2, out _) ? (sb.ToString(), true) : (null, true);
        }
        finally { CloseDesktop(d); }
    }
}

/// <summary>A BGRA bitmap (top-down, stride = w*4, alpha forced to 255).</summary>
internal sealed record BgraImage(byte[] Pixels, int W, int H)
{
    public int Stride => W * 4;
}

internal static class GdiCapture
{
    /// <summary>What is really on the screen in the rectangle (BitBlt from the screen DC = CopyFromScreen). Throws Win32Exception when the session has no screen to copy.</summary>
    public static BgraImage FromScreen(int x, int y, int w, int h)
    {
        nint sdc = Win.GetDC(0);
        if (sdc == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "The handle is invalid (no screen device context)");
        try { return Render(sdc, w, h, (mem) => { if (!Win.BitBlt(mem, 0, 0, w, h, sdc, x, y, Win.SRCCOPY | Win.CAPTUREBLT)) throw new Win32Exception(Marshal.GetLastWin32Error(), "BitBlt from the screen failed"); }); }
        finally { Win.ReleaseDC(0, sdc); }
    }

    /// <summary>The window's own rendering (PrintWindow, full content): works while locked and when something covers it.</summary>
    public static BgraImage FromWindow(nint hwnd, int w, int h)
    {
        nint sdc = Win.GetDC(0);
        try { return Render(sdc, w, h, (mem) => { if (!Win.PrintWindow(hwnd, mem, Win.PW_RENDERFULLCONTENT)) throw new Win32Exception("PrintWindow failed"); }); }
        finally { if (sdc != 0) Win.ReleaseDC(0, sdc); }
    }

    private static BgraImage Render(nint refDc, int w, int h, Action<nint> draw)
    {
        if (w <= 0 || h <= 0) throw new ArgumentOutOfRangeException(nameof(w), "empty capture area");
        var bi = new Win.BITMAPINFOHEADER { biSize = Marshal.SizeOf<Win.BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        nint mem = Win.CreateCompatibleDC(refDc);
        nint bmp = Win.CreateDIBSection(refDc, ref bi, 0, out nint bits, 0, 0);
        if (mem == 0 || bmp == 0 || bits == 0) { if (bmp != 0) Win.DeleteObject(bmp); if (mem != 0) Win.DeleteDC(mem); throw new Win32Exception("could not create a capture bitmap"); }
        nint old = Win.SelectObject(mem, bmp);
        try
        {
            draw(mem);
            var px = new byte[w * h * 4]; Marshal.Copy(bits, px, 0, px.Length);
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            return new BgraImage(px, w, h);
        }
        finally { Win.SelectObject(mem, old); Win.DeleteObject(bmp); Win.DeleteDC(mem); }
    }
}
