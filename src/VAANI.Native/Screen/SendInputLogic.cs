// Pure logic for the SendInput screen backend: DPI / virtual-screen coordinate mapping, hotkey parsing, sensitive-target rules.
// Sensitive window list: the same deny-list as VAANI.Windows.GuardedScreenController.BlockedSensitiveWindows (lines 27-31)
// plus ScreenReadOptions.SensitiveProcesses / SensitiveTitleFragments (safety deny-list, not intent routing).
namespace VAANI.Native.Screen;

/// <summary>A top-level window that input would reach.</summary>
public sealed record ScreenTarget(nint Hwnd, string Title, string Process, int Pid);

/// <summary>What UI Automation says about the element at a point / with the keyboard focus.</summary>
public sealed record ScreenElementInfo(nint RootHwnd, string Name, string ControlType, bool IsPassword, bool IsEnabled);

/// <summary>A named control found by UI Automation: its physical-pixel rectangle on the screen.</summary>
public sealed record NamedControl(nint RootHwnd, string Name, string ControlType, int X, int Y, int W, int H, bool IsPassword, bool IsEnabled, bool IsOffscreen)
{
    public int CenterX => X + W / 2;
    public int CenterY => Y + H / 2;
}

public readonly record struct VirtualScreenRect(int X, int Y, int W, int H);

public static class ScreenGeometry
{
    /// <summary>
    /// Physical screen pixel -> the 0..65535 absolute range SendInput expects with MOUSEEVENTF_VIRTUALDESK (covers all monitors).
    /// Returns false when the point is outside the virtual screen (never clamped silently: a click must not land somewhere else).
    /// </summary>
    public static bool TryToAbsolute(int x, int y, VirtualScreenRect v, out int ax, out int ay)
    {
        ax = ay = 0;
        if (v.W <= 1 || v.H <= 1) return false;
        if (x < v.X || y < v.Y || x >= v.X + v.W || y >= v.Y + v.H) return false;
        ax = (int)Math.Round((x - v.X) * 65535.0 / (v.W - 1));
        ay = (int)Math.Round((y - v.Y) * 65535.0 / (v.H - 1));
        return true;
    }

    /// <summary>Scale a device-independent (96 dpi) value to physical pixels for the given dpi.</summary>
    public static int DipToPhysical(double dip, double dpi) => (int)Math.Round(dip * dpi / 96.0);

    /// <summary>The click point of a control rectangle: its centre, nudged inside for 1-2 px rectangles.</summary>
    public static (int X, int Y) CentreOf(int x, int y, int w, int h) => (x + Math.Max(0, w) / 2, y + Math.Max(0, h) / 2);
}

public static class SendInputSafety
{
    private static readonly string[] SensitiveTitleParts =
    {
        "1password", "bitwarden", "keepass", "lastpass", "dashlane", "netbanking", "hdfc", "icici", "sbi", "bank", "credential",
        "windows security", "user account control", "sign in to", "password",
    };

    private static readonly HashSet<string> SensitiveProcessNames = new(ScreenReadOptions.DefaultSensitiveProcesses, StringComparer.OrdinalIgnoreCase);

    /// <summary>Why this window must never receive synthetic input, or null when it is not on the sensitive list.</summary>
    public static string? SensitiveReason(string? title, string? process)
    {
        if (!string.IsNullOrEmpty(process) && SensitiveProcessNames.Contains(process))
            return $"the window belongs to a sensitive program ('{process}')";
        if (!string.IsNullOrEmpty(title))
            foreach (var p in SensitiveTitleParts)
                if (title.Contains(p, StringComparison.OrdinalIgnoreCase))
                    return $"the window title matches the sensitive-window list ('{p}')";
        return null;
    }
}

/// <summary>Virtual-key chords like "ctrl+c", "alt+tab", "enter". Win key and system-abort chords are refused, never mapped.</summary>
public static class HotkeyParser
{
    public const ushort VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12;

    public static bool TryParse(string? spec, out IReadOnlyList<ushort> keys, out string? error)
    {
        keys = Array.Empty<ushort>(); error = null;
        if (string.IsNullOrWhiteSpace(spec)) { error = "no hotkey given"; return false; }
        var list = new List<ushort>();
        foreach (var raw in spec.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw.ToLowerInvariant();
            ushort vk;
            switch (t)
            {
                case "ctrl": case "control": vk = VkControl; break;
                case "shift": vk = VkShift; break;
                case "alt": vk = VkMenu; break;
                case "win": case "windows": case "super": case "cmd": error = "the Windows key is not allowed"; return false;
                case "enter": case "return": vk = 0x0D; break;
                case "tab": vk = 0x09; break;
                case "esc": case "escape": vk = 0x1B; break;
                case "space": vk = 0x20; break;
                case "backspace": vk = 0x08; break;
                case "delete": case "del": vk = 0x2E; break;
                case "home": vk = 0x24; break;
                case "end": vk = 0x23; break;
                case "pageup": vk = 0x21; break;
                case "pagedown": vk = 0x22; break;
                case "left": vk = 0x25; break;
                case "up": vk = 0x26; break;
                case "right": vk = 0x27; break;
                case "down": vk = 0x28; break;
                default:
                    if (t.Length == 1 && t[0] >= 'a' && t[0] <= 'z') vk = (ushort)char.ToUpperInvariant(t[0]);
                    else if (t.Length == 1 && t[0] >= '0' && t[0] <= '9') vk = (ushort)t[0];
                    else if (t.Length is 2 or 3 && t[0] == 'f' && int.TryParse(t.AsSpan(1), out var f) && f is >= 1 and <= 12) vk = (ushort)(0x70 + f - 1);
                    else { error = $"unknown key '{raw}'"; return false; }
                    break;
            }
            if (!list.Contains(vk)) list.Add(vk);
        }
        if (list.Count == 0) { error = "no hotkey given"; return false; }
        // modifiers must come first, exactly one non-modifier at the end
        var nonMods = list.Count(k => k is not (VkShift or VkControl or VkMenu));
        if (nonMods != 1 || list[^1] is VkShift or VkControl or VkMenu) { error = "a hotkey is modifiers followed by exactly one key"; return false; }
        bool ctrl = list.Contains(VkControl), alt = list.Contains(VkMenu);
        if (alt && list.Contains(0x73)) { error = "Alt+F4 (closing a window) is not allowed"; return false; }
        if (ctrl && alt && list.Contains(0x2E)) { error = "Ctrl+Alt+Delete is not allowed"; return false; }
        // Wave 7 (EXB-01): Ctrl+Shift+Esc opens Task Manager (the "end any program" surface) and Ctrl+Esc opens Start (the same as
        // the refused Windows key); neither is ever pressed by the assistant.
        bool shift = list.Contains(VkShift);
        if (ctrl && shift && list.Contains(0x1B)) { error = "Ctrl+Shift+Esc (Task Manager) is not allowed"; return false; }
        if (ctrl && !shift && !alt && list.Contains(0x1B)) { error = "Ctrl+Esc (Start menu, same as the Windows key) is not allowed"; return false; }
        keys = list; return true;
    }
}
