// Owner 2026-12-16 (Skydive S3): "press Esc twice and Vaani stops". The person's own keys always win.
//   EscDoubleTapDetector  = pure logic (two Esc presses within a window; a held key's auto-repeat is NOT a second press; any other key resets).
//   EscStopHook           = the real global low-level keyboard hook (WH_KEYBOARD_LL) that feeds the detector. It must be created on a thread with a message loop (the UI thread).
// The hook only ever READS key-down events: it never blocks, changes or records them (no text is kept, only "was it Esc"), and the callback fires only while armed
// (Vaani is working), so a person who double-taps Esc in an editor while Vaani is idle triggers nothing.
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VAANI.Native.Screen;

public sealed class EscDoubleTapDetector(TimeSpan? window = null)
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMilliseconds(700);
    private readonly TimeSpan _window = window ?? DefaultWindow;
    private DateTimeOffset? _first;
    private bool _down;

    /// <summary>Feeds one key event. Returns true exactly when the second Esc press of a double tap arrives.</summary>
    public bool Feed(bool isEsc, bool isKeyDown, DateTimeOffset now)
    {
        if (!isEsc)
        {
            if (isKeyDown) { _first = null; _down = false; }       // any other key breaks the sequence
            return false;
        }
        if (!isKeyDown) { _down = false; return false; }            // the key came back up: the next down is a new press
        if (_down) return false;                                    // auto-repeat of a held key is not a second press
        _down = true;
        if (_first is { } f && now - f <= _window) { _first = null; return true; }
        _first = now;
        return false;
    }
}

public sealed class EscStopHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105, VK_ESCAPE = 0x1B;
    private delegate nint HookProc(int code, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc cb, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);

    private readonly EscDoubleTapDetector _detector = new();
    private readonly Func<bool> _armed;
    private readonly Action _onDoubleEsc;
    private readonly HookProc _proc;      // kept in a field so the delegate is not collected while the hook lives
    private nint _hook;

    public EscStopHook(Func<bool> armed, Action onDoubleEsc)
    {
        _armed = armed; _onDoubleEsc = onDoubleEsc;
        _proc = Callback;
        using var p = Process.GetCurrentProcess();
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(p.MainModule?.ModuleName), 0);
        if (_hook == 0) throw new InvalidOperationException("The Esc-twice stop could not be installed (Windows refused the keyboard hook).");
    }

    public bool IsInstalled => _hook != 0;

    private nint Callback(int code, nint wParam, nint lParam)
    {
        try
        {
            if (code >= 0)
            {
                var vk = Marshal.ReadInt32(lParam);                       // KBDLLHOOKSTRUCT.vkCode: nothing else is read
                var w = (int)wParam;
                var down = w is WM_KEYDOWN or WM_SYSKEYDOWN;
                var up = w is WM_KEYUP or WM_SYSKEYUP;
                if ((down || up) && _detector.Feed(vk == VK_ESCAPE, down, DateTimeOffset.UtcNow) && _armed())
                    ThreadPool.QueueUserWorkItem(_ => { try { _onDoubleEsc(); } catch (Exception) { /* a failing stop callback must not break the hook */ } });
            }
        }
        catch (Exception) { /* never let an exception escape into Windows' hook chain */ }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _hook, 0);
        if (h != 0) UnhookWindowsHookEx(h);
    }
}
