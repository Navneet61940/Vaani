// Owner 2026-12-17 (Skydive-style presence): by DEFAULT only the avatar is on the screen (a borderless, transparent, always-on-top overlay with voice / move / settings); the
// full window ("GUI mode") is a choice in Settings. This tiny file keeps that one bit and the overlay position. Environment VAANI_GUI=1 (or --gui) forces GUI mode for a run
// (tests, support); nothing else reads it.
using System;
using System.Globalization;
using System.IO;

namespace VAANI.Shell.Startup;

public sealed class ShellMode
{
    private readonly string _path;
    public ShellMode(string? path = null) =>
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani", "ui-mode.txt");

    /// <summary>true = the full window is the normal view; false (default) = only the avatar overlay.</summary>
    public bool Gui { get; private set; }
    /// <summary>The overlay's last position (DIPs, top-left) or null.</summary>
    public (double Left, double Top)? OverlayAt { get; private set; }
    /// <summary>0 small, 1 medium (default), 2 large.</summary>
    public int OverlaySize { get; private set; } = 1;

    public static ShellMode Load(string? path = null, string[]? args = null)
    {
        var m = new ShellMode(path);
        try
        {
            if (File.Exists(m._path))
                foreach (var line in File.ReadAllLines(m._path))
                {
                    var i = line.IndexOf('=');
                    if (i <= 0) continue;
                    var k = line[..i].Trim(); var v = line[(i + 1)..].Trim();
                    if (k == "gui") m.Gui = v is "on" or "1" or "true";
                    else if (k == "size" && int.TryParse(v, out var s) && s is >= 0 and <= 2) m.OverlaySize = s;
                    else if (k == "at")
                    {
                        var p = v.Split(',');
                        if (p.Length == 2 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var l) && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var t)) m.OverlayAt = (l, t);
                    }
                }
        }
        catch (Exception) { /* an unreadable file means the default: the overlay */ }
        var env = Environment.GetEnvironmentVariable("VAANI_GUI");
        if (env is "1" or "on" or "true" || (args?.Contains("--gui") ?? false)) m.Gui = true;
        return m;
    }

    public void SetGui(bool on) { Gui = on; Save(); }
    public void SetSize(int size) { OverlaySize = Math.Clamp(size, 0, 2); Save(); }
    public void SetPosition(double left, double top) { OverlayAt = (left, top); Save(); }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, $"gui={(Gui ? "on" : "off")}\nsize={OverlaySize}\n" + (OverlayAt is { } a ? $"at={a.Left.ToString(CultureInfo.InvariantCulture)},{a.Top.ToString(CultureInfo.InvariantCulture)}\n" : ""));
        }
        catch (Exception) { /* the choice is kept for this run; the next start uses the default */ }
    }
}
