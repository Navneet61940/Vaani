using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using VAANI.Shell.Assets;
using VAANI.Shell.Theme;

namespace VAANI.Shell.Tray;

public sealed record TrayStartResult(bool Ok, string? Error);

/// <summary>
/// System tray icon through plain Win32 Shell_NotifyIcon (no WinForms, no dependency). Left click opens, right click shows
/// the <see cref="TrayMenuModel"/>. The icon is Vaani's mark rendered by <see cref="IcoGenerator"/>. If the icon or the
/// shell refuses, <see cref="Start"/> returns the typed reason and <see cref="IsAvailable"/> stays false (the window then
/// closes normally, see <see cref="MinimizeToTrayPolicy"/>). Create and use on the UI thread. Not used by tests (needs a shell).
/// App startup: var tray = new TrayHost(menu, openWindow, "Vaani"); var r = tray.Start(); OnExit: tray.Dispose().
/// </summary>
public sealed class TrayHost : ITrayIcon
{
    private const int WM_USER = 0x0400, CallbackMessage = WM_USER + 41;
    private const int WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B, WM_NULL = 0;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    private const uint MF_STRING = 0, MF_SEPARATOR = 0x800, MF_CHECKED = 8, MF_GRAYED = 1, TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 2, TPM_NONOTIFY = 0x80;
    private const uint IconVersion = 0x00030000;

    private readonly TrayMenuModel _menu;
    private readonly Action _open;
    private readonly string _tooltip;
    private HwndSource? _source;
    private IntPtr _icon;
    private uint _taskbarCreated;
    private bool _added;

    public TrayHost(TrayMenuModel menu, Action openWindow, string tooltip)
    {
        _menu = menu ?? throw new ArgumentNullException(nameof(menu));
        _open = openWindow ?? throw new ArgumentNullException(nameof(openWindow));
        _tooltip = tooltip ?? "";
    }

    public bool IsAvailable => _added;

    public TrayStartResult Start()
    {
        if (_added) return new(true, null);
        try
        {
            var png = IcoGenerator.RenderPng(32);
            _icon = CreateIconFromResourceEx(png, (uint)png.Length, true, IconVersion, 32, 32, 0);
            if (_icon == IntPtr.Zero) return new(false, "tray icon not created: CreateIconFromResourceEx failed (Win32 error " + Marshal.GetLastWin32Error() + ")");
            // hidden top-level popup window (a menu owner must be a real window to get focus handling right)
            _source = new HwndSource(new HwndSourceParameters("VaaniTray") { WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80, Width = 0, Height = 0 });
            _source.AddHook(WndProc);
            _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
            if (!Notify(NIM_ADD)) { var e = Marshal.GetLastWin32Error(); Dispose(); return new(false, "tray icon not created: Shell_NotifyIcon refused (Win32 error " + e + ")"); }
            _added = true;
            return new(true, null);
        }
        catch (Exception ex)
        {
            Dispose();
            return new(false, "tray icon not created: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private bool Notify(uint message)
    {
        var d = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _source!.Handle, uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP, uCallbackMessage = CallbackMessage, hIcon = _icon,
            szTip = _tooltip.Length > 127 ? _tooltip[..127] : _tooltip,
            szInfo = "", szInfoTitle = "",
        };
        return Shell_NotifyIcon(message, ref d);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            var ev = (int)(lParam.ToInt64() & 0xFFFF);
            if (ev is WM_LBUTTONUP or WM_LBUTTONDBLCLK) { handled = true; _open(); }
            else if (ev is WM_RBUTTONUP or WM_CONTEXTMENU) { handled = true; ShowMenu(); }
        }
        else if (_taskbarCreated != 0 && msg == _taskbarCreated && _added) { Notify(NIM_ADD); }   // Explorer restarted
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        var hMenu = CreatePopupMenu();
        if (hMenu == IntPtr.Zero) return;
        try
        {
            foreach (var it in _menu.Items())
            {
                if (it.IsSeparator) { AppendMenu(hMenu, MF_SEPARATOR, UIntPtr.Zero, null); continue; }
                var flags = MF_STRING | (it.Checked ? MF_CHECKED : 0) | (it.Enabled ? 0 : MF_GRAYED);
                AppendMenu(hMenu, flags, (UIntPtr)(uint)it.Id!.Value, it.Text);
            }
            GetCursorPos(out var pt);
            SetForegroundWindow(_source!.Handle);   // required so the menu closes when the user clicks elsewhere
            var cmd = TrackPopupMenu(hMenu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY, pt.X, pt.Y, 0, _source.Handle, IntPtr.Zero);
            PostMessage(_source.Handle, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (cmd > 0) _menu.Invoke((TrayCommandId)cmd);
        }
        finally { DestroyMenu(hMenu); }
    }

    public void Dispose()
    {
        if (_added && _source is not null) Notify(NIM_DELETE);
        _added = false;
        if (_source is not null) { _source.RemoveHook(WndProc); _source.Dispose(); _source = null; }
        if (_icon != IntPtr.Zero) { DestroyIcon(_icon); _icon = IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize; public IntPtr hWnd; public uint uID; public uint uFlags; public uint uCallbackMessage; public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState; public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags; public Guid guidItem; public IntPtr hBalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA data);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CreateIconFromResourceEx(byte[] bits, uint size, bool icon, uint version, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
}
