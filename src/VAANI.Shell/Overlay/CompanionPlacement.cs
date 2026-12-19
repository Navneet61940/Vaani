// Pure placement of the flying companion (device-independent units): she lands beside the target, on the side that has room, and never leaves the virtual screen.
using System;

namespace VAANI.Shell.Overlay;

public static class CompanionPlacement
{
    public const double Gap = 18;

    /// <summary>Window top-left for a companion of size w x h that points at (tx, ty). Left of the target when it fits, else right; vertically centred on the target; clamped to the screen box.</summary>
    public static (double Left, double Top) Land(double tx, double ty, double w, double h, double screenLeft, double screenTop, double screenRight, double screenBottom)
    {
        var left = tx - Gap - w;
        if (left < screenLeft) left = tx + Gap;
        left = Math.Max(screenLeft, Math.Min(left, screenRight - w));
        var top = Math.Max(screenTop, Math.Min(ty - h * 0.55, screenBottom - h));
        return (left, top);
    }
}
