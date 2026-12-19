using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VAANI.Shell.Startup;

/// <summary>
/// A small software compositor for the avatar contact sheet: decodes PNG frames, scales them into cells and writes the sheet with a built-in 5x7 bitmap
/// font for the captions. It does not use WPF drawing / RenderTargetBitmap, so the sheet is identical on every machine and session (WPF's compositor is
/// blank when no interactive desktop is available).
/// </summary>
public sealed class ContactSheetRaster
{
    public int Width { get; }
    public int Height { get; }
    private readonly byte[] _px;   // BGRA

    public ContactSheetRaster(int width, int height, (byte R, byte G, byte B) background)
    {
        Width = width; Height = height; _px = new byte[width * height * 4];
        for (var i = 0; i < _px.Length; i += 4) { _px[i] = background.B; _px[i + 1] = background.G; _px[i + 2] = background.R; _px[i + 3] = 255; }
    }

    public byte[] Pixels => _px;

    public static (byte[] Bgra, int W, int H) Decode(string path)
    {
        using var fs = File.OpenRead(path);
        var frame = new PngBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var conv = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var buf = new byte[conv.PixelWidth * conv.PixelHeight * 4];
        conv.CopyPixels(buf, conv.PixelWidth * 4, 0);
        return (buf, conv.PixelWidth, conv.PixelHeight);
    }

    /// <summary>Draws a BGRA image scaled (box/bilinear-ish nearest of an area average) into the rectangle, alpha-composited over the sheet.</summary>
    public void Blit(byte[] src, int sw, int sh, int dx, int dy, int dw, int dh)
    {
        for (var y = 0; y < dh; y++)
        {
            var ty = dy + y; if (ty < 0 || ty >= Height) continue;
            var sy0 = y * sh / dh; var sy1 = Math.Max(sy0 + 1, (y + 1) * sh / dh);
            for (var x = 0; x < dw; x++)
            {
                var tx = dx + x; if (tx < 0 || tx >= Width) continue;
                var sx0 = x * sw / dw; var sx1 = Math.Max(sx0 + 1, (x + 1) * sw / dw);
                int b = 0, g = 0, r = 0, a = 0, n = 0;
                for (var yy = sy0; yy < Math.Min(sy1, sh); yy++)
                    for (var xx = sx0; xx < Math.Min(sx1, sw); xx++) { var i = (yy * sw + xx) * 4; b += src[i]; g += src[i + 1]; r += src[i + 2]; a += src[i + 3]; n++; }
                if (n == 0) continue;
                b /= n; g /= n; r /= n; a /= n;
                var o = (ty * Width + tx) * 4;
                _px[o] = (byte)((b * a + _px[o] * (255 - a)) / 255);
                _px[o + 1] = (byte)((g * a + _px[o + 1] * (255 - a)) / 255);
                _px[o + 2] = (byte)((r * a + _px[o + 2] * (255 - a)) / 255);
                _px[o + 3] = 255;
            }
        }
    }

    /// <summary>Draws ASCII text (other characters become '?') with the 5x7 font at an integer scale.</summary>
    public void Text(string text, int x, int y, int scale, (byte R, byte G, byte B) color)
    {
        foreach (var ch in text)
        {
            var g = Glyph(ch);
            for (var row = 0; row < 7; row++)
                for (var col = 0; col < 5; col++)
                    if ((g[row] >> (4 - col) & 1) != 0)
                        for (var sy = 0; sy < scale; sy++)
                            for (var sx = 0; sx < scale; sx++)
                            {
                                int px = x + col * scale + sx, py = y + row * scale + sy;
                                if (px < 0 || px >= Width || py < 0 || py >= Height) continue;
                                var o = (py * Width + px) * 4; _px[o] = color.B; _px[o + 1] = color.G; _px[o + 2] = color.R; _px[o + 3] = 255;
                            }
            x += 6 * scale;
        }
    }

    public static int TextWidth(string text, int scale) => text.Length * 6 * scale;

    public void SavePng(string path)
    {
        var bmp = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, _px, Width * 4);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var fs = File.Create(path); enc.Save(fs);
    }

    // ---- 5x7 font: rows top to bottom, 5 bits each ----
    private static readonly Dictionary<char, byte[]> Font = Build();
    private static byte[] Glyph(char c) => Font.TryGetValue(char.ToUpperInvariant(c), out var g) ? g : Font['?'];

    private static Dictionary<char, byte[]> Build()
    {
        var d = new Dictionary<char, byte[]>();
        void G(char c, params byte[] rows) => d[c] = rows;
        G(' ', 0, 0, 0, 0, 0, 0, 0);
        G('A', 14, 17, 17, 31, 17, 17, 17); G('B', 30, 17, 17, 30, 17, 17, 30); G('C', 14, 17, 16, 16, 16, 17, 14);
        G('D', 30, 17, 17, 17, 17, 17, 30); G('E', 31, 16, 16, 30, 16, 16, 31); G('F', 31, 16, 16, 30, 16, 16, 16);
        G('G', 14, 17, 16, 23, 17, 17, 15); G('H', 17, 17, 17, 31, 17, 17, 17); G('I', 14, 4, 4, 4, 4, 4, 14);
        G('J', 7, 2, 2, 2, 2, 18, 12); G('K', 17, 18, 20, 24, 20, 18, 17); G('L', 16, 16, 16, 16, 16, 16, 31);
        G('M', 17, 27, 21, 21, 17, 17, 17); G('N', 17, 25, 21, 19, 17, 17, 17); G('O', 14, 17, 17, 17, 17, 17, 14);
        G('P', 30, 17, 17, 30, 16, 16, 16); G('Q', 14, 17, 17, 17, 21, 18, 13); G('R', 30, 17, 17, 30, 20, 18, 17);
        G('S', 15, 16, 16, 14, 1, 1, 30); G('T', 31, 4, 4, 4, 4, 4, 4); G('U', 17, 17, 17, 17, 17, 17, 14);
        G('V', 17, 17, 17, 17, 17, 10, 4); G('W', 17, 17, 17, 21, 21, 27, 17); G('X', 17, 17, 10, 4, 10, 17, 17);
        G('Y', 17, 17, 10, 4, 4, 4, 4); G('Z', 31, 1, 2, 4, 8, 16, 31);
        G('0', 14, 17, 19, 21, 25, 17, 14); G('1', 4, 12, 4, 4, 4, 4, 14); G('2', 14, 17, 1, 2, 4, 8, 31);
        G('3', 31, 2, 4, 2, 1, 17, 14); G('4', 2, 6, 10, 18, 31, 2, 2); G('5', 31, 16, 30, 1, 1, 17, 14);
        G('6', 6, 8, 16, 30, 17, 17, 14); G('7', 31, 1, 2, 4, 8, 8, 8); G('8', 14, 17, 17, 14, 17, 17, 14); G('9', 14, 17, 17, 15, 1, 2, 12);
        G('-', 0, 0, 0, 31, 0, 0, 0); G('.', 0, 0, 0, 0, 0, 12, 12); G(':', 0, 12, 12, 0, 12, 12, 0); G('(', 2, 4, 8, 8, 8, 4, 2);
        G(')', 8, 4, 2, 2, 2, 4, 8); G('|', 4, 4, 4, 4, 4, 4, 4); G('/', 1, 1, 2, 4, 8, 16, 16); G('_', 0, 0, 0, 0, 0, 0, 31);
        G('?', 14, 17, 1, 2, 4, 0, 4); G(',', 0, 0, 0, 0, 12, 4, 8); G('+', 0, 4, 4, 31, 4, 4, 0);
        return d;
    }
}
