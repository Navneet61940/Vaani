using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VAANI.Render.Portrait;

namespace VAANI.Shell.Presence;

/// <summary>
/// Renders the glyph atlas of the Code hologram from fonts that ship with Windows (Consolas for the digits, hex and symbols, MS Gothic for the half-width
/// katakana). No font file is bundled. Must run on a thread that may use WPF drawing (the UI thread). Returns null when nothing could be drawn; the
/// renderer then uses its built-in pixel font.
/// </summary>
public static class CodeGlyphAtlasBuilder
{
    public const int CellW = 12, CellH = 16;
    private const string Latin = "0101010123456789ABCDEF+=<>/\\|-*:;#$%&0101";
    private const string Kana = "\uFF71\uFF72\uFF73\uFF74\uFF75\uFF76\uFF77\uFF78\uFF79\uFF7A\uFF7B\uFF7C\uFF7D\uFF8A\uFF90\uFF91\uFF92\uFF93";

    public static GlyphAtlas? TryBuild()
    {
        try
        {
            var latin = new Typeface(new FontFamily("Consolas, Cascadia Mono, Lucida Console"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var kana = new Typeface(new FontFamily("MS Gothic, Yu Gothic, Meiryo"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var all = Latin.Select(c => (c.ToString(), latin)).Concat(Kana.Select(c => (c.ToString(), kana))).ToArray();
            var data = new byte[CellW * CellH * all.Length];
            for (int i = 0; i < all.Length; i++)
            {
                var ft = new FormattedText(all[i].Item1, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, all[i].Item2, 14.5, Brushes.White, 1.0);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, CellW, CellH));
                    dc.DrawText(ft, new Point((CellW - ft.WidthIncludingTrailingWhitespace) / 2.0, (CellH - ft.Height) / 2.0));
                }
                var rtb = new RenderTargetBitmap(CellW, CellH, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                var px = new byte[CellW * CellH * 4];
                rtb.CopyPixels(px, CellW * 4, 0);
                for (int p = 0; p < CellW * CellH; p++) data[i * CellW * CellH + p] = (byte)Math.Min(255, px[p * 4 + 1] * 1.25);   // luminance (white on black) = coverage
            }
            return new GlyphAtlas(CellW, CellH, all.Length, data);
        }
        catch { return null; }
    }
}
