// Win32 + UI Automation implementations of the SendInput backend seams.
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace VAANI.Native.Screen;

internal static class Win32Dpi
{
    private sealed class Restore(nint old) : IDisposable
    {
        public void Dispose() { if (old != 0) Win.SetThreadDpiAwarenessContext(old); }
    }
    /// <summary>Per-monitor v2 on this thread so UIA rectangles, window rectangles and SendInput all speak physical pixels.</summary>
    public static IDisposable EnterPerMonitorV2()
    {
        try { return new Restore(Win.SetThreadDpiAwarenessContext(Win.DpiPerMonitorAwareV2)); }
        catch (EntryPointNotFoundException) { return new Restore(0); }
    }
}

internal static class SendInputNative
{
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nint dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion U; }

    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int cb);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint h, uint flags);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

    public const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    public const uint MOVE = 0x0001, LEFTDOWN = 0x0002, LEFTUP = 0x0004, ABSOLUTE = 0x8000, VIRTUALDESK = 0x4000;
    public const uint KEYUP = 0x0002, UNICODE = 0x0004;
    public const uint GA_ROOT = 2;

    public static void Send(List<INPUT> inputs)
    {
        if (inputs.Count == 0) return;
        uint sent = SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
        if (sent != inputs.Count)
        {
            int err = Marshal.GetLastWin32Error();
            throw new InvalidOperationException($"SendInput injected {sent} of {inputs.Count} events (Win32 error {err}; blocked by another process or the secure desktop)");
        }
    }
}

public sealed class Win32ScreenInputInjector : IScreenInputInjector
{
    public void MoveTo(int ax, int ay) => SendInputNative.Send(new()
    {
        new() { type = SendInputNative.INPUT_MOUSE, U = new() { mi = new() { dx = ax, dy = ay, dwFlags = SendInputNative.MOVE | SendInputNative.ABSOLUTE | SendInputNative.VIRTUALDESK } } },
    });

    // 2026-12-19: press and release in ONE call (0 ms apart) were sometimes dropped by WinUI buttons (Calculator "Plus"/"Equals": the sum came out as 345,222). A short real press fixes it.
    public void LeftClick()
    {
        SendInputNative.Send(new() { new() { type = SendInputNative.INPUT_MOUSE, U = new() { mi = new() { dwFlags = SendInputNative.LEFTDOWN } } } });
        Thread.Sleep(45);
        SendInputNative.Send(new() { new() { type = SendInputNative.INPUT_MOUSE, U = new() { mi = new() { dwFlags = SendInputNative.LEFTUP } } } });
    }

    public void TypeText(string text)
    {
        var list = new List<SendInputNative.INPUT>(text.Length * 2);
        foreach (var ch in text)
        {
            if (ch == '\r') continue;
            if (ch == '\n') { AddVk(list, 0x0D); continue; }
            if (ch == '\t') { AddVk(list, 0x09); continue; }
            list.Add(new() { type = SendInputNative.INPUT_KEYBOARD, U = new() { ki = new() { wScan = ch, dwFlags = SendInputNative.UNICODE } } });
            list.Add(new() { type = SendInputNative.INPUT_KEYBOARD, U = new() { ki = new() { wScan = ch, dwFlags = SendInputNative.UNICODE | SendInputNative.KEYUP } } });
        }
        SendInputNative.Send(list);
    }

    public void KeyChord(IReadOnlyList<ushort> vks)
    {
        var list = new List<SendInputNative.INPUT>();
        foreach (var k in vks) list.Add(Key(k, false));
        for (int i = vks.Count - 1; i >= 0; i--) list.Add(Key(vks[i], true));
        SendInputNative.Send(list);
    }

    private static void AddVk(List<SendInputNative.INPUT> l, ushort vk) { l.Add(Key(vk, false)); l.Add(Key(vk, true)); }
    private static SendInputNative.INPUT Key(ushort vk, bool up) =>
        new() { type = SendInputNative.INPUT_KEYBOARD, U = new() { ki = new() { wVk = vk, dwFlags = up ? SendInputNative.KEYUP : 0 } } };
}

public sealed class Win32ScreenInputProbe : IScreenInputProbe
{
    public (string? Name, bool Openable) InputDesktop() => Win.InputDesktop();
    public VirtualScreenRect VirtualScreen() { var v = Win.VirtualScreen(); return new((int)v.X, (int)v.Y, (int)v.W, (int)v.H); }

    public ScreenTarget? WindowAt(int x, int y)
    {
        var h = SendInputNative.WindowFromPoint(new() { X = x, Y = y });
        return h == 0 ? null : Root(h);
    }

    public ScreenTarget? Foreground() { var h = SendInputNative.GetForegroundWindow(); return h == 0 ? null : Root(h); }

    private static ScreenTarget? Root(nint h)
    {
        var root = SendInputNative.GetAncestor(h, SendInputNative.GA_ROOT); if (root == 0) root = h;
        Win.GetWindowThreadProcessId(root, out uint pid);
        return new ScreenTarget(root, Win.Title(root), Win.ProcessName((int)pid), (int)pid);
    }

    public ScreenElementInfo? ElementAt(int x, int y)
    {
        try { return Describe(AutomationElement.FromPoint(new System.Windows.Point(x, y))); } catch { return null; }
    }

    public ScreenElementInfo? Focused()
    {
        try { return Describe(AutomationElement.FocusedElement); } catch { return null; }
    }

    private static ScreenElementInfo? Describe(AutomationElement? e)
    {
        if (e is null) return null;
        var c = e.Current;
        // Name of a password control is never read.
        var nameSafe = c.IsPassword ? "" : c.Name ?? "";
        nint root = 0;
        try
        {
            var h = (nint)c.NativeWindowHandle;
            if (h == 0)
            {
                var walker = TreeWalker.ControlViewWalker;
                for (var p = walker.GetParent(e); p is not null && h == 0; p = walker.GetParent(p)) h = (nint)p.Current.NativeWindowHandle;
            }
            root = h == 0 ? 0 : SendInputNative.GetAncestor(h, SendInputNative.GA_ROOT);
        }
        catch { }
        return new ScreenElementInfo(root, nameSafe, c.ControlType.ProgrammaticName.Replace("ControlType.", ""), c.IsPassword, c.IsEnabled);
    }

    public NamedControl? FindNamed(nint rootHwnd, string name, string? controlType)
    {
        AutomationElement rootEl;
        try { rootEl = AutomationElement.FromHandle(rootHwnd); } catch { return null; }
        Condition cond = new PropertyCondition(AutomationElement.NameProperty, name);
        if (!string.IsNullOrEmpty(controlType))
        {
            var ct = ControlTypeByName(controlType);
            if (ct is null) return null;
            cond = new AndCondition(cond, new PropertyCondition(AutomationElement.ControlTypeProperty, ct));
        }
        var found = rootEl.FindAll(TreeScope.Descendants, cond);
        // First visible, enabled, non-password match; a password control is never offered by name.
        NamedControl? firstAny = null;
        foreach (AutomationElement e in found)
        {
            try
            {
                var c = e.Current;
                if (c.IsPassword) continue;
                var r = c.BoundingRectangle;
                if (r.IsEmpty || double.IsInfinity(r.X)) continue;
                var nc = new NamedControl(rootHwnd, c.Name ?? "", c.ControlType.ProgrammaticName.Replace("ControlType.", ""),
                    (int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height), false, c.IsEnabled, c.IsOffscreen);
                if (!nc.IsOffscreen && nc.IsEnabled) return nc;
                firstAny ??= nc;
            }
            catch (ElementNotAvailableException) { }
        }
        return firstAny ?? FindNamedLoose(rootEl, rootHwnd, name, controlType);
    }

    private static readonly string[] DigitWords = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine" };
    private static string LooseKey(string s)
    {
        var k = new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        for (var d = 0; d < 10; d++) if (k == DigitWords[d]) return d.ToString();
        return k;
    }

    /// <summary>Second try when the exact name is not found (owner QA 2026-12-18: Calculator "Two" / "2" / num2Button): same text ignoring case and spaces, a digit written as a word,
    /// or the AutomationId. The first visible, enabled, non-password match is used.</summary>
    private static NamedControl? FindNamedLoose(AutomationElement rootEl, nint rootHwnd, string name, string? controlType)
    {
        var want = LooseKey(name); if (want.Length == 0) return null;
        ControlType? ct = string.IsNullOrEmpty(controlType) ? null : ControlTypeByName(controlType);
        if (!string.IsNullOrEmpty(controlType) && ct is null) return null;
        var hits = new List<NamedControl>();
        foreach (AutomationElement e in rootEl.FindAll(TreeScope.Descendants, Condition.TrueCondition))
        {
            try
            {
                var c = e.Current;
                if (c.IsPassword || (ct is not null && c.ControlType != ct)) continue;
                if (LooseKey(c.Name ?? "") != want && LooseKey(c.AutomationId ?? "") != want && LooseKey(c.AutomationId ?? "") != "num" + want + "button") continue;
                var r = c.BoundingRectangle;
                if (r.IsEmpty || double.IsInfinity(r.X) || c.IsOffscreen || !c.IsEnabled) continue;
                hits.Add(new NamedControl(rootHwnd, c.Name ?? "", c.ControlType.ProgrammaticName.Replace("ControlType.", ""),
                    (int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height), false, true, false));
            }
            catch (ElementNotAvailableException) { }
        }
        return hits.Count >= 1 ? hits[0] : null;
    }

    private static ControlType? ControlTypeByName(string n) => n.ToLowerInvariant() switch
    {
        "button" => ControlType.Button, "edit" or "textbox" => ControlType.Edit, "checkbox" => ControlType.CheckBox,
        "menuitem" => ControlType.MenuItem, "tabitem" => ControlType.TabItem, "hyperlink" => ControlType.Hyperlink,
        "listitem" => ControlType.ListItem, "radiobutton" => ControlType.RadioButton, "combobox" => ControlType.ComboBox,
        "text" => ControlType.Text, _ => null,
    };

    /// <summary>Physical-pixel rectangle of a named control (the same coordinates the backend clicks). For callers that want the raw point.</summary>
    public static NamedControl? Locate(nint rootHwnd, string name, string? controlType = null)
    {
        using var _ = Win32Dpi.EnterPerMonitorV2();
        return new Win32ScreenInputProbe().FindNamed(rootHwnd, name, controlType);
    }
}
