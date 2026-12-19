// G4: the REAL Windows window desk. These tests create their OWN WPF windows (unique titles), arrange them with the real Win32WindowDesk, and read the result back
// through INDEPENDENT Win32 calls (DWM frame bounds, GetWindowRect, SPI work area), so the test never confirms the code with the code's own reading.
// Back and forward are proved on real rectangles. No window of any other app is touched (checked: every other window keeps its rectangle).
// Opt-in: VAANI_REALWINDOW_TESTS=1 (windows appear on the screen for a second). Without it they return and say so.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using VAANI.Native.Screen;
using VAANI.Wiring.WindowDesk;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.WindowDesk;

[Trait("Category", "RealWindow")]
public class WindowDeskRealTests
{
    private readonly ITestOutputHelper _out;
    public WindowDeskRealTests(ITestOutputHelper o) { _out = o; }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint ctx);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, out RECT rect, uint winIni);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint h, int attr, out RECT r, int size);

    private static DeskRect Frame(nint h) { DwmGetWindowAttribute(h, 9, out var r, Marshal.SizeOf<RECT>()); return new DeskRect(r.L, r.T, r.R - r.L, r.B - r.T); }
    private static DeskRect Raw(nint h) { GetWindowRect(h, out var r); return new DeskRect(r.L, r.T, r.R - r.L, r.B - r.T); }
    private static void Near(DeskRect want, DeskRect got, string what, int tol = 2) =>
        Assert.True(Math.Abs(want.X - got.X) <= tol && Math.Abs(want.Y - got.Y) <= tol && Math.Abs(want.W - got.W) <= tol && Math.Abs(want.H - got.H) <= tol, $"{what}: wanted {want}, got {got}");

    private static void Pump(int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            var f = new DispatcherFrame();
            var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(15) };
            t.Tick += (_, _) => { t.Stop(); f.Continue = false; };
            t.Start(); Dispatcher.PushFrame(f);
        }
    }

    private static Window Open(string title, Window? owner = null)
    {
        var w = new Window { Title = title, Content = new TextBlock { Text = title, Margin = new Thickness(10) }, Width = 520, Height = 380, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40, ShowActivated = false, ShowInTaskbar = owner is null };
        if (owner is not null) w.Owner = owner;
        w.Show();
        Pump(200);
        return w;
    }

    private static nint H(Window w) => new WindowInteropHelper(w).Handle;

    private static T OnSta<T>(Func<T> f)
    {
        T? r = default; Exception? ex = null;
        var t = new Thread(() => { var old = SetThreadDpiAwarenessContext(-4); try { r = f(); } catch (Exception e) { ex = e; } finally { if (old != 0) SetThreadDpiAwarenessContext(old); } });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (ex is not null) throw new InvalidOperationException("STA work failed: " + ex.Message, ex);
        return r!;
    }

    private bool Enabled()
    {
        if (Environment.GetEnvironmentVariable("VAANI_REALWINDOW_TESTS") == "1") return true;
        _out.WriteLine("REALWINDOW-NOT-RUN: set VAANI_REALWINDOW_TESTS=1 to run the real window tests. No window was created.");
        return false;
    }

    private static void Place(nint h, DeskRect r) => SetWindowPos(h, 0, r.X, r.Y, r.W, r.H, 0x4 | 0x10);

    [Fact]
    public void The_monitor_reading_matches_what_windows_reports_for_the_primary_work_area()
    {
        if (!Enabled()) return;
        OnSta(() =>
        {
            var mons = new Win32WindowDesk().Monitors();
            Assert.NotEmpty(mons);
            var primary = mons.First(m => m.Primary);
            Assert.True(SystemParametersInfo(0x30 /* SPI_GETWORKAREA */, 0, out var wa, 0));
            Near(new DeskRect(wa.L, wa.T, wa.R - wa.L, wa.B - wa.T), primary.Work, "primary work area", 0);
            _out.WriteLine($"monitors: {string.Join(" | ", mons.Select(m => $"#{m.Index}{(m.Primary ? "*" : "")} {m.Bounds} work {m.Work}"))}");
            return 0;
        });
    }

    [Fact]
    public void Real_windows_arrange_then_go_back_and_forward_on_real_rectangles()
    {
        if (!Enabled()) return;
        OnSta(() =>
        {
            var tag = Guid.NewGuid().ToString("N")[..6];
            var wa = Open("VaaniDeskA-" + tag); var wb = Open("VaaniDeskB-" + tag); var wc = Open("VaaniDeskC-" + tag);
            try
            {
                var desk = new Win32WindowDesk();
                var primary = desk.Monitors().First(m => m.Primary);
                var (ha, hb, hc) = (H(wa), H(wb), H(wc));
                // known start rectangles (VISIBLE bounds) well inside the primary work area
                var w0 = primary.Work;
                Place(ha, new DeskRect(w0.X + 60, w0.Y + 60, 520, 380)); Place(hb, new DeskRect(w0.X + 200, w0.Y + 120, 520, 380)); Place(hc, new DeskRect(w0.X + 340, w0.Y + 180, 520, 380));
                Pump(150);
                var start = (Raw(ha), Raw(hb), Raw(hc));
                var startFrame = (Frame(ha), Frame(hb), Frame(hc));

                // everything else on the screen must stay exactly where it is
                var others = desk.Windows().Where(w => w.Title.IndexOf(tag, StringComparison.Ordinal) < 0).ToDictionary(w => w.Hwnd, w => w.State.Rect);

                var svc = new WindowDeskService(desk, new WorkTrail(null, desk), new HashSet<int>());   // own pid not hidden: these ARE the test's windows
                var by = $"VaaniDeskA-{tag},VaaniDeskB-{tag}";

                // ---- 1. side by side on the primary monitor
                var o1 = svc.Arrange("left_right", by, null, primary.Index);
                Assert.True(o1.Ok, string.Join("; ", o1.Lines.Select(l => l.Title + ":" + l.Detail)));
                Pump(150);
                var lr = LayoutMath.Plan(DeskLayout.LeftRight, 2, primary.Work)!;
                Near(lr[0], Frame(ha), "A left half"); Near(lr[1], Frame(hb), "B right half");
                Assert.Equal(startFrame.Item3, Frame(hc));                                   // C was not named: untouched

                // ---- 2. a 3-window grid
                var o2 = svc.Arrange("grid", $"{by},VaaniDeskC-{tag}", null, primary.Index);
                Assert.True(o2.Ok);
                Pump(150);
                var grid = LayoutMath.Plan(DeskLayout.Grid, 3, primary.Work)!;
                Near(grid[0], Frame(ha), "grid A"); Near(grid[1], Frame(hb), "grid B"); Near(grid[2], Frame(hc), "grid C");
                var gridRaw = (Raw(ha), Raw(hb), Raw(hc));

                // ---- 3. BACK: the grid is undone (A, B back to side by side, C to its start)
                var back1 = svc.Trail.Back(); Assert.True(back1.Ok, back1.Detail); Pump(150);
                Near(lr[0], Frame(ha), "back1 A"); Near(lr[1], Frame(hb), "back1 B"); Assert.Equal(start.Item3, Raw(hc));
                // ---- 4. BACK again: everything at the very start
                var back2 = svc.Trail.Back(); Assert.True(back2.Ok, back2.Detail); Pump(150);
                Assert.Equal(start, (Raw(ha), Raw(hb), Raw(hc)));
                Assert.False(svc.Trail.Back().Ok);                                           // nothing before the start

                // ---- 5. FORWARD twice: back to the grid, exactly as it was
                var fwd = svc.Trail.Forward(2); Assert.True(fwd.Ok); Assert.Equal(2, fwd.Moved); Pump(150);
                Assert.Equal(gridRaw, (Raw(ha), Raw(hb), Raw(hc)));
                Assert.False(svc.Trail.Forward().Ok);                                        // nothing after the end

                // ---- 6. maximise C, undo it
                Assert.True(svc.Arrange("maximize", $"VaaniDeskC-{tag}", null, null).Ok); Pump(250);
                Assert.True(IsZoomed(hc));
                Assert.True(svc.Trail.Back().Ok); Pump(250);
                Assert.False(IsZoomed(hc)); Assert.Equal(gridRaw.Item3, Raw(hc));

                // ---- 7. minimise A, undo it
                Assert.True(svc.Arrange("minimize", $"VaaniDeskA-{tag}", null, null).Ok); Pump(250);
                Assert.True(IsIconic(ha));
                Assert.True(svc.Trail.Back().Ok); Pump(250);
                Assert.False(IsIconic(ha)); Assert.Equal(gridRaw.Item1, Raw(ha));

                // ---- 8. focus: whatever Vaani CLAIMS must be what is true
                var of = svc.Arrange("focus", $"VaaniDeskB-{tag}", null, null);
                Pump(200);
                if (of.Ok && of.Lines.All(l => l.Outcome != TrailOutcome.Failed)) Assert.Equal(hb, GetForegroundWindow());
                else _out.WriteLine("focus: Windows refused the focus change and Vaani said so (" + string.Join("; ", of.Lines.Select(l => l.Detail)) + ")");

                // ---- 9. nothing else on the screen moved
                foreach (var (hwnd, rect) in others)
                {
                    var now = desk.Get(hwnd);
                    if (now is not null) Assert.True(rect == now.State.Rect, $"another window moved: {now.Title}");
                }
                _out.WriteLine($"G4 real: grid A {Frame(ha)}, back/forward proved on {others.Count} bystander windows untouched");
                return 0;
            }
            finally { wa.Close(); wb.Close(); wc.Close(); Pump(100); }
        });
    }

    [Fact]
    public void A_real_popup_is_listed_as_a_popup_with_its_owner_and_can_be_named()
    {
        if (!Enabled()) return;
        OnSta(() =>
        {
            var tag = Guid.NewGuid().ToString("N")[..6];
            var owner = Open("VaaniOwner-" + tag);
            var dlg = Open("VaaniDialog-" + tag, owner);
            try
            {
                var svc = new WindowDeskService(new Win32WindowDesk(), new WorkTrail(null, new Win32WindowDesk()), new HashSet<int>());
                var pops = svc.List(true).Where(p => p.Title.Contains(tag)).ToList();
                Assert.Contains(pops, p => p.Title.StartsWith("VaaniDialog"));
                Assert.DoesNotContain(pops, p => p.Title.StartsWith("VaaniOwner"));
                return 0;
            }
            finally { dlg.Close(); owner.Close(); Pump(100); }
        });
    }

    [Fact]
    public void Real_refusals_move_nothing()
    {
        if (!Enabled()) return;
        OnSta(() =>
        {
            var tag = Guid.NewGuid().ToString("N")[..6];
            var w = Open("VaaniDeskR-" + tag);
            try
            {
                var desk = new Win32WindowDesk();
                var svc = new WindowDeskService(desk, new WorkTrail(null, desk), new HashSet<int>());
                var before = Raw(H(w));
                Assert.Equal(DeskError.UnknownLayout, svc.Arrange("diagonal", "VaaniDeskR-" + tag, null, null).Error);
                Assert.Equal(DeskError.NotFound, svc.Arrange("grid", "VaaniDeskR-" + tag + ",no-such-window-xyz", null, null).Error);
                Assert.Equal(DeskError.BadMonitor, svc.Arrange("grid", "VaaniDeskR-" + tag, null, 9).Error);
                Assert.Equal(before, Raw(H(w)));
                Assert.Equal(0, svc.Trail.View().Total);
                // Vaani's own process is hidden by default: the production policy never moves her own window
                var guarded = new WindowDeskService(desk, new WorkTrail(null, desk));
                Assert.DoesNotContain(guarded.List(false), x => x.Title.Contains(tag));
                return 0;
            }
            finally { w.Close(); Pump(100); }
        });
    }
}
