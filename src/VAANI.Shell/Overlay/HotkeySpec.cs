using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace VAANI.Shell.Overlay;

[Flags]
public enum HotkeyModifiers : uint { None = 0, Alt = 0x1, Control = 0x2, Shift = 0x4, Win = 0x8, NoRepeat = 0x4000 }

/// <summary>A parsed global hotkey: RegisterHotKey modifier flags + virtual key code.</summary>
public sealed record HotkeySpec(HotkeyModifiers Modifiers, uint VirtualKey, string Text)
{
    public override string ToString() => Text;
}

public sealed record HotkeyParseResult(HotkeySpec? Spec, string? Error)
{
    public bool Ok => Spec is not null;
}

/// <summary>Pure parsing of "Ctrl+Alt+O" style strings. Unknown tokens are an error, never guessed.</summary>
public static class HotkeyParser
{
    public static HotkeyParseResult Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(null, "hotkey text is empty");
        var mods = HotkeyModifiers.None; uint? vk = null;
        var parts = text.Trim().Split('+', StringSplitOptions.TrimEntries);
        // "Ctrl++" is not supported; "Ctrl+." is: split gives ["Ctrl", "."]
        foreach (var raw in parts)
        {
            if (raw.Length == 0) return new(null, "empty token in '" + text + "'");
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= HotkeyModifiers.Control; continue;
                case "alt": mods |= HotkeyModifiers.Alt; continue;
                case "shift": mods |= HotkeyModifiers.Shift; continue;
                case "win": case "windows": mods |= HotkeyModifiers.Win; continue;
            }
            if (vk is not null) return new(null, "more than one key in '" + text + "'");
            var k = KeyCode(raw);
            if (k is null) return new(null, "unknown key '" + raw + "'");
            vk = k;
        }
        if (vk is null) return new(null, "no key in '" + text + "'");
        if ((mods & ~HotkeyModifiers.NoRepeat) == HotkeyModifiers.None) return new(null, "a global hotkey needs at least one modifier: '" + text + "'");
        return new(new HotkeySpec(mods | HotkeyModifiers.NoRepeat, vk.Value, text.Trim()), null);
    }

    private static uint? KeyCode(string t)
    {
        if (t.Length == 1)
        {
            var c = char.ToUpperInvariant(t[0]);
            if (c is >= 'A' and <= 'Z') return c;
            if (c is >= '0' and <= '9') return c;
            return c switch { '.' => 0xBE, ',' => 0xBC, ';' => 0xBA, '/' => 0xBF, '-' => 0xBD, '=' => 0xBB, _ => null };
        }
        var l = t.ToLowerInvariant();
        if (l[0] == 'f' && int.TryParse(l.AsSpan(1), out var n) && n is >= 1 and <= 24) return (uint)(0x6F + n);
        return l switch { "esc" or "escape" => 0x1B, "space" => 0x20, "enter" or "return" => 0x0D, "tab" => 0x09, _ => null };
    }
}
