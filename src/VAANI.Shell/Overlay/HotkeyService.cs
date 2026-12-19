using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace VAANI.Shell.Overlay;

public enum HotkeyAction { ToggleScreenLens, StopAll, StopSpeech }

/// <summary>Typed outcome of one registration; failures are reported, never swallowed.</summary>
public sealed record HotkeyRegistration(HotkeyAction Action, string Text, bool Registered, int Win32Error, string? Message);

/// <summary>The hotkey host as the shell controller sees it (the real one is <see cref="HotkeyService"/>).</summary>
public interface IHotkeyHost : IDisposable
{
    IReadOnlyList<HotkeyRegistration> RegisterDefaults();
    /// <summary>Esc = stop speech is global only while she is speaking (so Esc is never taken from other programs the rest of the time).</summary>
    HotkeyRegistration? SetSpeechHotkeyActive(bool active);
}

/// <summary>
/// Global hotkeys via RegisterHotKey on a message-only HwndSource. Ctrl+Alt+O = toggle Screen Lens, Ctrl+. = stop all.
/// Esc = stop speech is registered globally ONLY while she is speaking (<see cref="SetSpeechHotkeyActive"/>); the main window also binds it while focused. Not used by --selftest or tests.
/// </summary>
public sealed class HotkeyService : IHotkeyHost
{
    public const string ToggleScreenLensText = "Ctrl+Alt+O";
    public const string StopAllText = "Ctrl+.";
    public const string StopSpeechText = "Esc";
    private const int StopSpeechId = 3;

    private readonly Dictionary<int, HotkeyAction> _ids = new();
    private readonly Dictionary<HotkeyAction, Action> _handlers;
    private HwndSource? _source;

    public HotkeyService(Action toggleScreenLens, Action stopAll, Action? stopSpeech = null)
    {
        _handlers = new() { [HotkeyAction.ToggleScreenLens] = toggleScreenLens, [HotkeyAction.StopAll] = stopAll };
        if (stopSpeech is not null) _handlers[HotkeyAction.StopSpeech] = stopSpeech;
    }

    /// <summary>Registers (active) or releases (inactive) the global Esc hotkey. Null when there is nothing to do (no handler, no window yet, already in that state).</summary>
    public HotkeyRegistration? SetSpeechHotkeyActive(bool active)
    {
        if (_source is null || !_handlers.ContainsKey(HotkeyAction.StopSpeech)) return null;
        var has = _ids.ContainsKey(StopSpeechId);
        if (active == has) return null;
        if (!active) { UnregisterHotKey(_source.Handle, StopSpeechId); _ids.Remove(StopSpeechId); return null; }
        if (RegisterHotKey(_source.Handle, StopSpeechId, (uint)HotkeyModifiers.NoRepeat, 0x1B))
        {
            _ids[StopSpeechId] = HotkeyAction.StopSpeech;
            return new(HotkeyAction.StopSpeech, StopSpeechText, true, 0, null);
        }
        var err = Marshal.GetLastWin32Error();
        return new(HotkeyAction.StopSpeech, StopSpeechText, false, err, "RegisterHotKey failed (Win32 error " + err + (err == 1409 ? ": already registered by another program" : "") + ")");
    }

    /// <summary>Registers both defaults. Call on the UI thread.</summary>
    public IReadOnlyList<HotkeyRegistration> RegisterDefaults()
    {
        var results = new List<HotkeyRegistration>();
        if (_source is null)
        {
            _source = new HwndSource(new HwndSourceParameters("VaaniHotkeys") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0 });
            _source.AddHook(WndProc);
        }
        results.Add(Register(HotkeyAction.ToggleScreenLens, ToggleScreenLensText, 1));
        results.Add(Register(HotkeyAction.StopAll, StopAllText, 2));
        return results;
    }

    private HotkeyRegistration Register(HotkeyAction action, string text, int id)
    {
        var p = HotkeyParser.Parse(text);
        if (p.Spec is null) return new(action, text, false, 0, p.Error);
        if (RegisterHotKey(_source!.Handle, id, (uint)p.Spec.Modifiers, p.Spec.VirtualKey))
        {
            _ids[id] = action;
            return new(action, text, true, 0, null);
        }
        var err = Marshal.GetLastWin32Error();
        return new(action, text, false, err, "RegisterHotKey failed (Win32 error " + err + (err == 1409 ? ": already registered by another program" : "") + ")");
    }

    /// <summary>Dispatches a WM_HOTKEY id to its handler. Pure enough to test without registering. Returns true when handled.</summary>
    public bool Dispatch(int id)
    {
        if (!_ids.TryGetValue(id, out var a)) return false;
        _handlers[a]();
        return true;
    }

    /// <summary>Test seam: maps an id without registering a real hotkey.</summary>
    public void MapForTest(int id, HotkeyAction a) => _ids[id] = a;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && Dispatch(wParam.ToInt32())) handled = true;
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_source is not null)
        {
            foreach (var id in _ids.Keys) UnregisterHotKey(_source.Handle, id);
            _ids.Clear();
            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
