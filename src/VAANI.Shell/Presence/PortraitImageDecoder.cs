using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VAANI.Render.Portrait;

namespace VAANI.Shell.Presence;

/// <summary>Decodes a PNG of a portrait pack into RGBA8 with WPF (no extra package), scaled down to at most <c>maxWidth</c> pixels wide.</summary>
public static class PortraitImageDecoder
{
    public static PortraitImage Decode(string path, int maxWidth)
    {
        int nativeW;
        using (var fs = File.OpenRead(path)) nativeW = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.UriSource = new Uri(Path.GetFullPath(path));
        if (nativeW > maxWidth) bi.DecodePixelWidth = maxWidth;   // a 4096 px map is read at most maxWidth wide; a smaller picture is never enlarged
        bi.EndInit();
        bi.Freeze();
        var conv = new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var px = new byte[w * h * 4];
        conv.CopyPixels(px, w * 4, 0);
        for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);   // BGRA -> RGBA
        return new PortraitImage(w, h, px);
    }
}
