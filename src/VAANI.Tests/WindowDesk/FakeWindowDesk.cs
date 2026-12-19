// A fake OS for the window desk: windows with real rectangles in memory, monitors, minimum sizes, hung and closed windows. No Win32 call.
using VAANI.Native.Screen;

namespace VAANI.Tests.WindowDesk;

internal sealed class FakeWin
{
    public nint Hwnd; public string Title = ""; public string Process = ""; public int Pid = 100;
    public DeskShow Show = DeskShow.Normal; public DeskRect Rect = new(100, 100, 800, 600); public int MinW = 100, MinH = 60;
    public bool Popup; public bool Hung;
}

internal sealed class FakeWindowDesk : IWindowDesk
{
    public List<DeskMonitor> Mons = new() { new DeskMonitor(1, new DeskRect(0, 0, 1920, 1080), new DeskRect(0, 0, 1920, 1040), true) };
    public List<FakeWin> Wins = new();                     // z-order, top first
    public nint Fg;
    public bool RefuseFocus;
    public int PlaceCalls, RestoreCalls;
    private nint _next = 1000;

    public FakeWin Add(string title, string process, DeskRect? rect = null, int pid = 100, bool popup = false, DeskShow show = DeskShow.Normal)
    {
        var w = new FakeWin { Hwnd = _next++, Title = title, Process = process, Pid = pid, Popup = popup, Show = show, Rect = rect ?? new DeskRect(100, 100, 800, 600) };
        Wins.Add(w);
        if (Fg == 0) Fg = w.Hwnd;
        return w;
    }

    public void Close(nint hwnd) => Wins.RemoveAll(w => w.Hwnd == hwnd);
    public FakeWin W(nint hwnd) => Wins.First(w => w.Hwnd == hwnd);

    public IReadOnlyList<DeskMonitor> Monitors() => Mons;
    public nint Foreground() => Fg;

    private DeskWindow Describe(FakeWin w)
    {
        var vis = w.Show == DeskShow.Maximized ? Mons[0].Work : w.Rect;
        var mon = LayoutMath.MonitorOf(vis, Mons)?.Index ?? 1;
        return new DeskWindow(w.Hwnd, w.Title, w.Process, w.Pid, new WindowState(w.Show, w.Rect), vis, mon, w.Popup, 0);
    }

    public IReadOnlyList<DeskWindow> Windows() => Wins.Select(Describe).ToList();
    public DeskWindow? Get(nint hwnd) => Wins.FirstOrDefault(w => w.Hwnd == hwnd) is { } w ? Describe(w) : null;

    public PlaceResult Place(nint hwnd, DeskRect visible)
    {
        PlaceCalls++;
        var w = Wins.FirstOrDefault(x => x.Hwnd == hwnd);
        if (w is null) return new PlaceResult(false, false, "the window is closed");
        if (w.Hung) return new PlaceResult(false, false, "the window did not answer in time (the app may be hung)");
        w.Show = DeskShow.Normal;
        var actual = new DeskRect(visible.X, visible.Y, Math.Max(visible.W, w.MinW), Math.Max(visible.H, w.MinH));
        w.Rect = actual;
        var exact = actual == visible;
        return new PlaceResult(true, exact, exact ? "placed" : $"placed, but the app kept another size: {actual} instead of {visible}", actual);
    }

    public PlaceResult SetShow(nint hwnd, DeskShow show)
    {
        var w = Wins.FirstOrDefault(x => x.Hwnd == hwnd);
        if (w is null) return new PlaceResult(false, false, "the window is closed");
        if (w.Hung) return new PlaceResult(false, false, "the window did not answer in time (the app may be hung)");
        w.Show = show;
        return new PlaceResult(true, true, "done");
    }

    public PlaceResult Restore(nint hwnd, WindowState state)
    {
        RestoreCalls++;
        var w = Wins.FirstOrDefault(x => x.Hwnd == hwnd);
        if (w is null) return new PlaceResult(false, false, "the window is closed");
        if (w.Hung) return new PlaceResult(false, false, "the window did not answer in time (the app may be hung)");
        w.Rect = state.Rect; w.Show = state.Show;
        return new PlaceResult(true, true, "restored", state.Rect);
    }

    public bool Focus(nint hwnd)
    {
        if (RefuseFocus || Wins.All(w => w.Hwnd != hwnd)) return false;
        Fg = hwnd;
        var w = W(hwnd); Wins.Remove(w); Wins.Insert(0, w);
        return true;
    }
}
