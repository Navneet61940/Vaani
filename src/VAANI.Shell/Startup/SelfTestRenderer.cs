using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VAANI.Shell.Startup;

public sealed record SelfTestResult(int ExitCode, string Message);

/// <summary>Renders a laid-out element to a PNG (RenderTargetBitmap + PngBitmapEncoder). No screen capture, no GPU requirement.</summary>
public static class SelfTestRenderer
{
    public static SelfTestResult WritePng(FrameworkElement element, int pixelWidth, int pixelHeight, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return new(2, "no output path");
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var rtb = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(element);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(path)) enc.Save(fs);
            var len = new FileInfo(path).Length;
            return len > 0 ? new(0, "wrote " + len + " bytes to " + path + " (" + pixelWidth + "x" + pixelHeight + ")") : new(3, "PNG file is empty: " + path);
        }
        catch (Exception e) { return new(4, "selftest render failed: " + e.GetType().Name + ": " + e.Message); }
    }
}
