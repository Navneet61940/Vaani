using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VAANI.Shell.Assets;

/// <summary>
/// Draws Vaani's own mark: a white "V" on a rounded violet plate. Pure WPF imaging, no extra dependency and no image file. Must run on an STA thread.
/// The committed Assets/vaani.ico is produced by this class (see the IcoGeneratorTests "Writes_the_committed_icon" test).
/// </summary>
public static class IcoGenerator
{
    public static readonly int[] DefaultSizes = { 16, 24, 32, 48, 64, 128, 256 };

    /// <summary>The mark as a bitmap of <paramref name="size"/> x <paramref name="size"/> pixels (frozen).</summary>
    public static BitmapSource RenderMark(int size)
    {
        if (size < 8 || size > 512) throw new ArgumentOutOfRangeException(nameof(size), "mark sizes are 8..512");
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var radius = size * 0.24;
            var plate = new LinearGradientBrush(Color.FromRgb(0x6C, 0x4B, 0xF2), Color.FromRgb(0xB0, 0x4C, 0xE8), 45);
            dc.DrawRoundedRectangle(plate, null, new Rect(0, 0, size, size), radius, radius);
            var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var text = new FormattedText("V", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size * 0.66, Brushes.White, 1.0);
            dc.DrawText(text, new Point((size - text.Width) / 2, (size - text.Height) / 2));
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>One square PNG of the mark.</summary>
    public static byte[] RenderPng(int size)
    {
        if (size < 8 || size > 256) throw new ArgumentOutOfRangeException(nameof(size), "ICO sizes are 8..256");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(RenderMark(size)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>ICONDIR + ICONDIRENTRY[] + PNG payloads. Width/height byte 0 means 256.</summary>
    public static byte[] Build(IReadOnlyList<int>? sizes = null)
    {
        sizes ??= DefaultSizes;
        var pngs = new List<byte[]>();
        foreach (var s in sizes) pngs.Add(RenderPng(s));
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Count);
        var offset = 6 + 16 * sizes.Count;
        for (var i = 0; i < sizes.Count; i++)
        {
            var d = sizes[i] >= 256 ? (byte)0 : (byte)sizes[i];
            w.Write(d); w.Write(d); w.Write((byte)0); w.Write((byte)0);
            w.Write((ushort)1); w.Write((ushort)32);
            w.Write((uint)pngs[i].Length); w.Write((uint)offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
        w.Flush();
        return ms.ToArray();
    }
}
