using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace VAANI.Shell.Overlay;

/// <summary>
/// Physical screen pixels (what the Brain overlay shapes use) to device-independent units of the overlay window.
/// The window covers the physical rectangle starting at (OriginX, OriginY); dpi comes from the monitor the window is on.
/// </summary>
public readonly record struct OverlayDpiConverter(double ScaleX, double ScaleY, double OriginX, double OriginY)
{
    public static OverlayDpiConverter FromDpi(double dpiX, double dpiY, double originX = 0, double originY = 0)
    {
        if (!(dpiX > 0) || !(dpiY > 0)) throw new ArgumentOutOfRangeException(nameof(dpiX), "dpi must be positive");
        return new OverlayDpiConverter(dpiX / 96.0, dpiY / 96.0, originX, originY);
    }

    public double X(double physicalX) => (physicalX - OriginX) / ScaleX;
    public double Y(double physicalY) => (physicalY - OriginY) / ScaleY;
    public double W(double physicalW) => physicalW / ScaleX;
    public double H(double physicalH) => physicalH / ScaleY;
    /// <summary>Uniform length (font size, stroke) - uses the horizontal scale.</summary>
    public double Len(double physical) => physical / ScaleX;
    public double ToPhysicalX(double dipX) => dipX * ScaleX + OriginX;
    public double ToPhysicalY(double dipY) => dipY * ScaleY + OriginY;
}
