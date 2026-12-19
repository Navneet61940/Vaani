using System;

namespace VAANI.Shell.Theme;

/// <summary>
/// Pure layout rule for the presence zone (testable without WPF). On a short window the whole presence zone (avatar + caption row
/// + padding) takes about 22 % of the window height so the conversation keeps the room; on a tall window the avatar is about
/// 27 % of the height as before, capped. The avatar never drops under <see cref="MinHostHeight"/>.
/// </summary>
public static class PresenceLayout
{
    /// <summary>Height of everything in the zone except the avatar host: caption row, paddings, margin below.</summary>
    public const double ChromeOverhead = 88;
    public const double ShortWindowHeight = 820;
    public const double ShortZoneRatio = 0.22;
    public const double TallHostRatio = 0.27;
    public const double MinHostHeight = 100;
    public const double MaxHostHeight = 420;

    public static bool IsShort(double windowHeight) => windowHeight < ShortWindowHeight;

    /// <summary>Height for the avatar host (PresenceHost) given the window height.</summary>
    public static double HostHeight(double windowHeight)
    {
        if (double.IsNaN(windowHeight) || windowHeight <= 0) return 190;
        var h = IsShort(windowHeight)
            ? windowHeight * ShortZoneRatio - ChromeOverhead
            : windowHeight * TallHostRatio;
        return Math.Clamp(h, MinHostHeight, MaxHostHeight);
    }

    /// <summary>Whole presence zone height for a host height.</summary>
    public static double ZoneHeight(double hostHeight) => hostHeight + ChromeOverhead;
}
