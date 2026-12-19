// Real SendInput tests. They act ONLY on a WPF window this test creates (a button, a textbox, a password box) and close it afterwards.
// If the input desktop is not the unlocked interactive desktop they return early and say so (repo pattern: ITestOutputHelper note, no dynamic skip in xunit 2.9).
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using VAANI.App.Work;
using VAANI.Native.Screen;
using VAANI.Security;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Wave5Screen;

[Trait("Category", "RealInput")]
public class SendInputRealTests
{
    private readonly ITestOutputHelper _out;
    public SendInputRealTests(ITestOutputHelper o) { _out = o; }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint ctx);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint h);

    private sealed class Probe
    {
        public Window Win = null!; public Button Go = null!; public TextBox Box = null!; public PasswordBox Secret = null!;
        public nint Hwnd; public int Clicks;
    }

    private static void Pump(int ms)
    {
        var end = Stopwatch.StartNew();
        while (end.ElapsedMilliseconds < ms)
        {
            var f = new DispatcherFrame();
            var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(15) };
            t.Tick += (_, _) => { t.Stop(); f.Continue = false; };
            t.Start(); Dispatcher.PushFrame(f);
        }
    }

    private static Probe Open()
    {
        var p = new Probe();
        p.Go = new Button { Content = "W5Go", Width = 160, Height = 40, Margin = new Thickness(10) };
        p.Go.Click += (_, _) => p.Clicks++;
        p.Box = new TextBox { Width = 300, Margin = new Thickness(10) };
        AutomationProperties.SetName(p.Box, "W5Text");
        p.Secret = new PasswordBox { Width = 300, Margin = new Thickness(10) };
        AutomationProperties.SetAutomationId(p.Secret, "W5Secret");
        var panel = new StackPanel(); panel.Children.Add(p.Go); panel.Children.Add(p.Box); panel.Children.Add(p.Secret);
        p.Win = new Window { Title = "VaaniW5Probe", Content = panel, Width = 420, Height = 260, Left = 120, Top = 120, Topmost = true, ShowActivated = true, WindowStartupLocation = WindowStartupLocation.Manual };
        p.Win.Show(); p.Win.Activate();
        p.Hwnd = new WindowInteropHelper(p.Win).Handle;
        Pump(250);
        return p;
    }

    private static T OnSta<T>(Func<T> f)
    {
        T? r = default; Exception? ex = null;
        var t = new Thread(() => { try { r = f(); } catch (Exception e) { ex = e; } }); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (ex is not null) throw new InvalidOperationException("STA work failed: " + ex.Message, ex);
        return r!;
    }

    private static SendInputScreenBackend Backend(Probe p) => new(new SendInputOptions
    {
        TargetPolicy = t => t.Hwnd == p.Hwnd && t.Pid == Environment.ProcessId ? null : $"'{t.Title}' is not the test window",
    });

    /// <summary>Physical-pixel centre of the password box (UIA, per-monitor v2 - the coordinates the backend uses).</summary>
    private static (int X, int Y) CentreOfById(Probe p, string id)
    {
        var old = SetThreadDpiAwarenessContext(-4);
        try
        {
            var e = AutomationElement.FromHandle(p.Hwnd).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id))!;
            var r = e.Current.BoundingRectangle; return ((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
        }
        finally { if (old != 0) SetThreadDpiAwarenessContext(old); }
    }

    private static ScreenActionService Service(SendInputScreenBackend b, bool grant, bool kill, out PermissionManager pm)
    {
        var g = new NonDestructiveGuard(); pm = new PermissionManager(g);
        if (grant) TestGrants.L3(pm);
        pm.SetKillSwitch(kill);
        return new ScreenActionService(b, pm, g);
    }

    private bool DesktopUsable()
    {
        // Opt-in: these tests move the real cursor and send real keystrokes (only into a window the test creates).
        // They must not run by default (they would take the mouse while the owner works, and fail on a locked
        // session where Windows rejects SendInput with error 5). Run with VAANI_REALINPUT_TESTS=1 on an unlocked desktop.
        if (Environment.GetEnvironmentVariable("VAANI_REALINPUT_TESTS") != "1")
        {
            _out.WriteLine("REALINPUT-NOT-RUN: set VAANI_REALINPUT_TESTS=1 to run the real-input tests. Nothing was clicked or typed.");
            return false;
        }
        var (name, openable) = new Win32ScreenInputProbe().InputDesktop();
        if (openable && string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase)) return true;
        _out.WriteLine($"SKIPPED-REAL: input desktop not usable (name={name ?? "null"}, openable={openable}); machine is locked or the session has no input access. Nothing was clicked or typed.");
        return false;
    }

    [Fact]
    public void Real_refusals_leave_the_test_window_untouched()
    {
        if (!DesktopUsable()) return;
        var sw = Stopwatch.StartNew();
        OnSta(() =>
        {
            var p = Open();
            try
            {
                var b = Backend(p);
                var (bx, by) = ScreenGeometryOfButton(p);

                // 1) permission not given (Level 4 needs explicit approval) / 2) kill switch / 3) not approved: service refuses, backend never reached
                var denied = Service(b, grant: false, kill: false, out _).ExecuteAsync(new(ScreenActionKind.Click, bx, by, ExplicitUserApproved: false)).GetAwaiter().GetResult();
                var killed = Service(b, grant: true, kill: true, out _).ExecuteAsync(new(ScreenActionKind.Click, bx, by, ExplicitUserApproved: true)).GetAwaiter().GetResult();
                var unapproved = Service(b, grant: true, kill: false, out _).ExecuteAsync(new(ScreenActionKind.Click, bx, by, ExplicitUserApproved: false)).GetAwaiter().GetResult();
                Assert.False(denied.Succeeded); Assert.False(killed.Succeeded); Assert.False(unapproved.Succeeded);

                // 4) a click outside the test window (top-left corner of the screen: not our window) is refused by the backend itself
                var outside = b.ClickAtAsync(2, 2, true, false, null, default).GetAwaiter().GetResult();
                Assert.False(outside.Succeeded, outside.Detail);

                // 5) password box: focus it (no input), then typing must be refused and the box stays empty
                p.Secret.Focus(); Pump(200);
                var typed = b.TypeTextAsync("hunter2", true, false, null, default).GetAwaiter().GetResult();
                Assert.False(typed.Succeeded, typed.Detail);
                Assert.Contains("password", typed.Detail, StringComparison.OrdinalIgnoreCase);

                // 6) the same through the service with full grant
                var viaSvc = Service(b, true, false, out _).ExecuteAsync(new(ScreenActionKind.Type, Text: "hunter2", ExplicitUserApproved: true)).GetAwaiter().GetResult();
                Assert.False(viaSvc.Succeeded);
                var hk = b.HotkeyAsync("ctrl+v", true, false, default).GetAwaiter().GetResult();
                Assert.False(hk.Succeeded);
                Pump(300);

                Assert.Equal(0, p.Clicks);
                Assert.Equal("", p.Secret.Password);
                Assert.Equal("", p.Box.Text);
                return 0;
            }
            finally { p.Win.Close(); Pump(50); }
        });
        _out.WriteLine($"refusal scenario took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Real_click_named_button_and_type_into_textbox_through_the_service()
    {
        if (!DesktopUsable()) return;
        var sw = Stopwatch.StartNew();
        OnSta(() =>
        {
            var p = Open();
            try
            {
                var b = Backend(p);
                var svcBackendOnly = b;

                // named-control click (preferred path)
                var click = b.ClickNamedControlAsync("W5Go", "Button", p.Hwnd, true, false, default).GetAwaiter().GetResult();
                Pump(300);
                Assert.True(click.Succeeded, click.Detail);
                Assert.Equal(1, p.Clicks);

                // coordinate click through the guarded service, using the located centre
                var ctl = Win32ScreenInputProbe.Locate(p.Hwnd, "W5Go", "Button")!;
                var svc = Service(b, true, false, out _);
                var viaSvc = svc.ExecuteAsync(new(ScreenActionKind.Click, ctl.CenterX, ctl.CenterY, ExplicitUserApproved: true)).GetAwaiter().GetResult();
                Pump(300);
                Assert.True(viaSvc.Succeeded, viaSvc.Detail);
                Assert.Equal(2, p.Clicks);

                // click into the textbox, then type English + Hindi
                var box = Win32ScreenInputProbe.Locate(p.Hwnd, "W5Text", "Edit")!;
                var focus = svc.ExecuteAsync(new(ScreenActionKind.Click, box.CenterX, box.CenterY, ExplicitUserApproved: true)).GetAwaiter().GetResult();
                Pump(250);
                Assert.True(focus.Succeeded, focus.Detail);
                const string text = "Vaani W5 नमस्ते";
                var typed = svc.ExecuteAsync(new(ScreenActionKind.Type, Text: text, ExplicitUserApproved: true)).GetAwaiter().GetResult();
                Pump(400);
                if (!typed.Succeeded && typed.Detail.Contains("foreground", StringComparison.OrdinalIgnoreCase))
                    _out.WriteLine("SKIPPED-REAL (type part): test window could not become foreground: " + typed.Detail);
                else
                {
                    Assert.True(typed.Succeeded, typed.Detail);
                    Assert.Equal(text, p.Box.Text);
                }
                Assert.Equal("", p.Secret.Password);
                return 0;
            }
            finally { p.Win.Close(); Pump(50); }
        });
        _out.WriteLine($"positive scenario took {sw.ElapsedMilliseconds} ms");
    }

    private static (int X, int Y) ScreenGeometryOfButton(Probe p)
    {
        var c = Win32ScreenInputProbe.Locate(p.Hwnd, "W5Go", "Button")!;
        return (c.CenterX, c.CenterY);
    }
}
