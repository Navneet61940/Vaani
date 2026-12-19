// G7 (Skydive plan S2): the REAL Screen Lens overlay window. Opt-in: VAANI_REALWINDOW_TESTS=1 (a window appears for a second).
// Proves with INDEPENDENT Win32 calls: the overlay is click-through (WindowFromPoint skips it and lands on the window below),
// it never takes focus, it is excluded from screen capture (display affinity read back), and ClearOverlay hides it.
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using VAANI.Brain.Screen;
using VAANI.Shell.Overlay;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Shell.Overlay;

[Trait("Category", "RealWindow")]
public class ScreenLensRealWindowTests
{
    private readonly ITestOutputHelper _out;
    public ScreenLensRealWindowTests(ITestOutputHelper o) { _out = o; }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint ctx);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint h, out uint a);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint h, int i);

    private bool Enabled()
    {
        if (Environment.GetEnvironmentVariable("VAANI_REALWINDOW_TESTS") == "1") return true;
        _out.WriteLine("REALWINDOW-NOT-RUN: set VAANI_REALWINDOW_TESTS=1 to run the real window tests. No window was created.");
        return false;
    }

    private static void OnSta(Action f)
    {
        Exception? ex = null;
        var t = new Thread(() => { var old = SetThreadDpiAwarenessContext(-4); try { f(); } catch (Exception e) { ex = e; } finally { if (old != 0) SetThreadDpiAwarenessContext(old); } });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (ex is not null) throw new InvalidOperationException("STA work failed: " + ex.Message, ex);
    }

    private static void Pump(int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
        {
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Thread.Sleep(20);
        }
    }

    [Fact]
    public void The_overlay_is_click_through_takes_no_focus_is_kept_out_of_capture_and_clears()
    {
        if (!Enabled()) return;
        OnSta(() =>
        {
            var victim = new Window { Title = "VaaniLensVictim-" + Guid.NewGuid().ToString("N")[..6], Width = 500, Height = 400, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, Topmost = true };
            victim.Show();
            var hv = new WindowInteropHelper(victim).Handle;
            SetWindowPos(hv, -1, 200, 200, 600, 500, 0x10);
            Pump(300);
            var foregroundBefore = GetForegroundWindow();
            var lens = new ScreenLensWindow();
            try
            {
                var shapes = new List<OverlayShape> { new OverlayRect(250, 250, 400, 300, OverlayTone.Highlight, "test") };
                lens.ShowOverlay(shapes, new ScreenRect(0, 0, GetSystemMetricsW(0), GetSystemMetricsW(1)));
                Pump(400);
                var hl = new WindowInteropHelper(lens).Handle;
                Assert.NotEqual(0, hl);
                Assert.True(IsWindowVisible(hl), "overlay is visible");
                Assert.True(lens.ClickThroughApplied, "click-through flags applied");
                Assert.True(OverlayWindowStyles.IsClickThrough(unchecked((uint)GetWindowLong(hl, -20))), "ex-style read back independently");
                Assert.True(lens.ExcludedFromCapture, "excluded from capture");
                Assert.True(GetWindowDisplayAffinity(hl, out var aff) && aff == OverlayWindowStyles.WDA_EXCLUDEFROMCAPTURE, "affinity read back independently");

                // a click at the middle of the rectangle drawn by the overlay lands on the window BELOW, never on the overlay
                var hit = WindowFromPoint(new POINT { X = 450, Y = 400 });
                Assert.NotEqual(hl, hit);
                Assert.Equal(hv, hit);
                // no focus change caused by showing the overlay
                Assert.Equal(foregroundBefore, GetForegroundWindow());

                lens.ClearOverlay();
                Pump(200);
                Assert.False(IsWindowVisible(hl), "overlay hidden after clear");
                _out.WriteLine($"G7 real window: visible={true}, clickThrough=true, hitTestLandedOnVictim=true, focusUnchanged=true, affinity=0x{aff:X}, cleared=true");
            }
            finally { lens.Close(); victim.Close(); }
        });
    }

    [DllImport("user32.dll", EntryPoint = "GetSystemMetrics")] private static extern int GetSystemMetricsW(int i);
}
