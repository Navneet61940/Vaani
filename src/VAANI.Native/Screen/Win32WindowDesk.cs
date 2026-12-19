// Owner 2026-12-15 (Window Desk): the real Windows implementation of IWindowDesk. Moves, sizes, minimises, maximises and focuses top-level windows only:
// no key, no click, no close. Every call runs on its own background thread (per-monitor DPI aware) and is bounded by a deadline, so a hung app gives an
// honest "did not answer", never a hang. The result of a move is READ BACK from the window (what the eye sees), never assumed.
using System.Runtime.InteropServices;
using System.Text;

namespace VAANI.Native.Screen;

public sealed class Win32WindowDesk : IWindowDesk
{
    private readonly TimeSpan _timeout;
    public Win32WindowDesk(TimeSpan? timeout = null) => _timeout = timeout ?? TimeSpan.FromSeconds(6);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT ptMin, ptMax; public RECT rcNormal; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }
    private delegate bool MonitorEnumProc(nint hMon, nint hdc, ref RECT rc, nint data);

    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(nint h, bool altTab);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc cb, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(nint hMon, ref MONITORINFO mi);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint h, int attr, out RECT r, int size);

    private const int SW_MINIMIZE = 6, SW_MAXIMIZE = 3, SW_RESTORE = 9, SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    private T OnThread<T>(Func<T> work, T onTimeout)
    {
        T result = onTimeout; Exception? failure = null;
        var th = new Thread(() =>
        {
            var prev = Win.SetThreadDpiAwarenessContext(Win.DpiPerMonitorAwareV2);
            try { result = work(); } catch (Exception ex) { failure = ex; }
            finally { if (prev != 0) Win.SetThreadDpiAwarenessContext(prev); }
        }) { IsBackground = true, Name = "vaani-window-desk" };
        th.Start();
        if (!th.Join(_timeout)) return onTimeout;
        if (failure is not null) throw failure;
        return result;
    }

    private static PlaceResult TimedOut() => new(false, false, "the window did not answer in time (the app may be hung)");

    private static DeskRect R(RECT r) => new(r.L, r.T, r.R - r.L, r.B - r.T);

    // ------------------------------------------------------------------------------------------------------------------------------ monitors

    public IReadOnlyList<DeskMonitor> Monitors() => OnThread(MonitorsCore, (IReadOnlyList<DeskMonitor>)Array.Empty<DeskMonitor>());

    private static IReadOnlyList<DeskMonitor> MonitorsCore()
    {
        var raw = new List<(DeskRect Bounds, DeskRect Work, bool Primary)>();
        EnumDisplayMonitors(0, 0, (nint hMon, nint _, ref RECT _, nint _) =>
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfoW(hMon, ref mi)) raw.Add((R(mi.rcMonitor), R(mi.rcWork), (mi.dwFlags & 1) != 0));
            return true;
        }, 0);
        return raw.OrderBy(m => m.Bounds.X).ThenBy(m => m.Bounds.Y).Select((m, i) => new DeskMonitor(i + 1, m.Bounds, m.Work, m.Primary)).ToList();
    }

    // ------------------------------------------------------------------------------------------------------------------------------ windows

    public IReadOnlyList<DeskWindow> Windows() => OnThread(() =>
    {
        var monitors = MonitorsCore();
        var list = new List<DeskWindow>();
        for (nint h = Win.GetTopWindow(0); h != 0; h = Win.GetWindow(h, 2))
        {
            if (!Win.IsWindowVisible(h) || Win.GetWindowTextLengthW(h) <= 0) continue;
            var d = Describe(h, monitors);
            if (d is not null) list.Add(d);
        }
        return (IReadOnlyList<DeskWindow>)list;
    }, Array.Empty<DeskWindow>());

    public DeskWindow? Get(nint hwnd) => OnThread(() => Describe(hwnd, MonitorsCore()), null);

    public nint Foreground() => OnThread(() => GetForegroundWindow(), 0);

    /// <summary>A usable top-level window (not a tool window, not cloaked, not a no-activate pop-up), or null.</summary>
    private static DeskWindow? Describe(nint h, IReadOnlyList<DeskMonitor> monitors)
    {
        if (!IsWindow(h) || !GetWindowRect(h, out var raw)) return null;
        var ex = Win.GetWindowLong(h, -20);
        if ((ex & 0x80) != 0 || (ex & 0x08000000) != 0) return null;                       // tool window / no-activate
        Win.DwmGetWindowAttribute(h, 14, out var cloaked, 4);
        if (cloaked != 0) return null;
        GetWindowThreadProcessId(h, out var pid);
        var state = StateOf(h, monitors);
        var visible = IsIconic(h) ? state.Rect : FrameOf(h, raw);
        var mon = LayoutMath.MonitorOf(visible, monitors);
        var owner = Win.GetWindow(h, 4 /* GW_OWNER */);
        return new DeskWindow(h, Win.Title(h), Win.ProcessName((int)pid), (int)pid, state, visible, mon?.Index ?? 1, owner != 0 || (ex & 0x8) != 0, owner);
    }

    private static DeskRect FrameOf(nint h, RECT raw) =>
        DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var f, Marshal.SizeOf<RECT>()) == 0 ? R(f) : R(raw);

    /// <summary>Show state + the NORMAL rectangle. A normal window: its real rectangle. A maximised / minimised one: its restored rectangle (the placement
    /// stores it in work-area coordinates, converted here to screen pixels).</summary>
    private static WindowState StateOf(nint h, IReadOnlyList<DeskMonitor> monitors)
    {
        var show = IsIconic(h) ? DeskShow.Minimized : IsZoomed(h) ? DeskShow.Maximized : DeskShow.Normal;
        if (show == DeskShow.Normal) { GetWindowRect(h, out var r); return new WindowState(show, R(r)); }
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        GetWindowPlacement(h, ref wp);
        var normal = R(wp.rcNormal);
        var mon = LayoutMath.MonitorOf(normal, monitors) ?? monitors.FirstOrDefault(m => m.Primary);
        if (mon is not null && (Win.GetWindowLong(h, -20) & 0x80) == 0)
            normal = new DeskRect(normal.X + (mon.Work.X - mon.Bounds.X), normal.Y + (mon.Work.Y - mon.Bounds.Y), normal.W, normal.H);
        return new WindowState(show, normal);
    }

    // ------------------------------------------------------------------------------------------------------------------------------ placing

    public PlaceResult Place(nint hwnd, DeskRect visible) => OnThread(() =>
    {
        if (!IsWindow(hwnd)) return new PlaceResult(false, false, "the window is closed");
        if (IsZoomed(hwnd) || IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (!GetWindowRect(hwnd, out var raw)) return new PlaceResult(false, false, "the window could not be read");
        var frame = FrameOf(hwnd, raw);
        // the window rectangle includes an invisible shadow border; widen the target by exactly that so the VISIBLE edges land on the target
        var left = frame.X - raw.L; var top = frame.Y - raw.T;
        var extraW = (raw.R - raw.L) - frame.W; var extraH = (raw.B - raw.T) - frame.H;
        SetWindowPos(hwnd, 0, visible.X - left, visible.Y - top, visible.W + extraW, visible.H + extraH, SWP_NOZORDER | SWP_NOACTIVATE);
        if (!GetWindowRect(hwnd, out var after)) return new PlaceResult(false, false, "the window could not be read after the move");
        var actual = FrameOf(hwnd, after);
        var exact = Math.Abs(actual.X - visible.X) <= 2 && Math.Abs(actual.Y - visible.Y) <= 2 && Math.Abs(actual.W - visible.W) <= 2 && Math.Abs(actual.H - visible.H) <= 2;
        return new PlaceResult(true, exact, exact ? "placed" : $"placed, but the app kept another size: {actual} instead of {visible}", actual);
    }, TimedOut());

    public PlaceResult SetShow(nint hwnd, DeskShow show) => OnThread(() =>
    {
        if (!IsWindow(hwnd)) return new PlaceResult(false, false, "the window is closed");
        ShowWindow(hwnd, show switch { DeskShow.Minimized => SW_MINIMIZE, DeskShow.Maximized => SW_MAXIMIZE, _ => SW_RESTORE });
        var now = IsIconic(hwnd) ? DeskShow.Minimized : IsZoomed(hwnd) ? DeskShow.Maximized : DeskShow.Normal;
        return new PlaceResult(now == show, now == show, now == show ? "done" : $"the window is {now}, not {show}");
    }, TimedOut());

    public PlaceResult Restore(nint hwnd, WindowState state) => OnThread(() =>
    {
        if (!IsWindow(hwnd)) return new PlaceResult(false, false, "the window is closed");
        if (IsZoomed(hwnd) || IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        var r = state.Rect;
        SetWindowPos(hwnd, 0, r.X, r.Y, r.W, r.H, SWP_NOZORDER | SWP_NOACTIVATE);
        if (state.Show == DeskShow.Maximized) ShowWindow(hwnd, SW_MAXIMIZE);
        else if (state.Show == DeskShow.Minimized) ShowWindow(hwnd, SW_MINIMIZE);
        var now = StateOf(hwnd, MonitorsCore());
        var exact = now.Show == state.Show && (state.Show != DeskShow.Normal || (Math.Abs(now.Rect.X - r.X) <= 2 && Math.Abs(now.Rect.Y - r.Y) <= 2 && Math.Abs(now.Rect.W - r.W) <= 2 && Math.Abs(now.Rect.H - r.H) <= 2));
        return new PlaceResult(true, exact, exact ? "restored" : $"restored, but the window is now {now.Show} at {now.Rect}", now.Rect);
    }, TimedOut());

    public bool Focus(nint hwnd) => OnThread(() =>
    {
        if (!IsWindow(hwnd)) return false;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        bool Front() { var f = GetForegroundWindow(); return f == hwnd; }
        BringWindowToTop(hwnd); SetForegroundWindow(hwnd);
        if (Front()) return true;
        // Windows only lets the owner of the keyboard change it: join that thread's input for the moment of the switch, then leave it again
        var fg = GetForegroundWindow();
        var fgThread = fg == 0 ? 0 : GetWindowThreadProcessId(fg, out _);
        var me = GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try { BringWindowToTop(hwnd); SetForegroundWindow(hwnd); }
        finally { if (attached) AttachThreadInput(me, fgThread, false); }
        if (Front()) return true;
        // owner 2026-12-18 (measured: Notepad opened by Live Mode, then "Windows did not let me bring that window to the front" while no window owned the foreground): a tap on Alt
        // makes this process the last one that had input, which is what Windows asks for; SwitchToThisWindow is the last resort. Still verified by reading the foreground back.
        AllowSetForegroundWindow(-1);
        keybd_event(0x12, 0, 0, 0); keybd_event(0x12, 0, 2, 0);
        BringWindowToTop(hwnd); SetForegroundWindow(hwnd);
        if (Front()) return true;
        SwitchToThisWindow(hwnd, true);
        Thread.Sleep(120);
        return Front();
    }, false);
}
