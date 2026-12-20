// GlyphAtlas: a small set of code-like glyphs (0 1, hex digits, a few symbols and katakana-like shapes) as coverage bitmaps, for the Code hologram.
// The shell builds the atlas from a font that ships with Windows (Consolas / MS Gothic, see Shell\Presence\CodeGlyphAtlasBuilder.cs); no font is bundled.
// BuiltIn() is a tiny pixel font drawn from the table below: used by the tests and as the fallback when no font can be rendered, so the look never depends on a file.
namespace VAANI.Render.Portrait;

public sealed class GlyphAtlas
{
    /// <summary>Width and height of one glyph cell in the atlas, in pixels.</summary>
    public int CellW { get; }
    public int CellH { get; }
    public int Count { get; }
    /// <summary>Coverage 0..255, glyph after glyph, each CellW x CellH, rows top to bottom.</summary>
    public byte[] Alpha { get; }

    public GlyphAtlas(int cellW, int cellH, int count, byte[] alpha)
    {
        if (cellW < 4 || cellH < 4 || count < 4 || alpha.Length != cellW * cellH * count) throw new ArgumentException("bad glyph atlas");
        CellW = cellW; CellH = cellH; Count = count; Alpha = alpha;
    }

    private static readonly Lazy<GlyphAtlas> _builtIn = new(BuildBuiltIn);
    public static GlyphAtlas BuiltIn() => _builtIn.Value;

    // 5 x 7 pixel shapes; rows are strings of 5 characters, '#' = lit. 0/1 appear twice so the code reads as binary most of the time.
    private static readonly string[][] Shapes =
    {
        new[]{" ### ","#   #","#  ##","# # #","##  #","#   #"," ### "},
        new[]{"  #  "," ##  ","  #  ","  #  ","  #  ","  #  "," ### "},
        new[]{" ### ","#   #","    #","   # ","  #  "," #   ","#####"},
        new[]{" ### ","#   #","    #","  ## ","    #","#   #"," ### "},
        new[]{"   # ","  ## "," # # ","#  # ","#####","   # ","   # "},
        new[]{"#####","#    ","#### ","    #","    #","#   #"," ### "},
        new[]{"  ## "," #   ","#    ","#### ","#   #","#   #"," ### "},
        new[]{"#####","    #","   # ","  #  "," #   "," #   "," #   "},
        new[]{" ### ","#   #","#   #"," ### ","#   #","#   #"," ### "},
        new[]{" ### ","#   #","#   #"," ####","    #","   # "," ##  "},
        new[]{" ### ","#   #","#   #","#####","#   #","#   #","#   #"},
        new[]{"#### ","#   #","#   #","#### ","#   #","#   #","#### "},
        new[]{" ### ","#   #","#    ","#    ","#    ","#   #"," ### "},
        new[]{"#### ","#   #","#   #","#   #","#   #","#   #","#### "},
        new[]{"#####","#    ","#    ","#### ","#    ","#    ","#####"},
        new[]{"#####","#    ","#    ","#### ","#    ","#    ","#    "},
        new[]{"     ","  #  ","  #  ","#####","  #  ","  #  ","     "},
        new[]{"     ","     ","#####","     ","#####","     ","     "},
        new[]{"   # ","  #  "," #   ","#    "," #   ","  #  ","   # "},
        new[]{" #   ","  #  ","   # ","    #","   # ","  #  "," #   "},
        new[]{"    #","    #","   # ","  #  "," #   ","#    ","#    "},
        new[]{"  #  ","  #  ","  #  ","  #  ","  #  ","  #  ","  #  "},
        new[]{"     "," # # ","#####"," # # ","#####"," # # ","     "},
        new[]{"  #  ","# # #"," ### ","#####"," ### ","# # #","  #  "},
        new[]{"     ","     ","  #  ","     ","     ","  #  ","     "},
        // katakana-like
        new[]{"     ","  # #"," #  #"," #  #","#   #","#   #","#   #"},
        new[]{" ### ","     "," ### ","     "," ### ","     ","     "},
        new[]{"#    ","#    ","###  ","# ## ","#    ","#    ","#    "},
        new[]{"  #  ","  #  "," # # "," # # ","#   #","#####","     "},
        new[]{"  #  ","#####","  #  ","  #  "," #   ","#    ","#    "},
        new[]{"#####","  #  ","  #  ","  #  ","  #  ","#####","     "},
        new[]{"     ","#### ","   # ","   # ","   # ","#####","     "},
        new[]{"#####","    #","    #","    #","    #","#####","     "},
        new[]{"  #  "," ### ","# # #","  #  ","  #  "," #   ","#    "},
        // repeated binary
        new[]{" ### ","#   #","#  ##","# # #","##  #","#   #"," ### "},
        new[]{"  #  "," ##  ","  #  ","  #  ","  #  ","  #  "," ### "},
        new[]{" ### ","#   #","#  ##","# # #","##  #","#   #"," ### "},
        new[]{"  #  "," ##  ","  #  ","  #  ","  #  ","  #  "," ### "},
    };

    private static GlyphAtlas BuildBuiltIn()
    {
        const int cw = 12, ch = 16, scale = 2, ox = 1, oy = 1;
        int n = Shapes.Length;
        var data = new byte[cw * ch * n];
        var tmp = new float[cw * ch];
        for (int g = 0; g < n; g++)
        {
            Array.Clear(tmp);
            var rows = Shapes[g];
            for (int ry = 0; ry < 7; ry++)
                for (int rx = 0; rx < 5; rx++)
                    if (rows[ry][rx] == '#')
                        for (int sy = 0; sy < scale; sy++)
                            for (int sx = 0; sx < scale; sx++)
                                tmp[(oy + ry * scale + sy) * cw + ox + rx * scale + sx] = 1f;
            // a light 3 x 3 blur so the strokes read as light, not as hard pixels
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                {
                    float acc = 0, wsum = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= cw || yy >= ch) continue;
                            float w = (dx == 0 && dy == 0) ? 4f : (dx == 0 || dy == 0) ? 2f : 1f;
                            acc += tmp[yy * cw + xx] * w; wsum += w;
                        }
                    data[g * cw * ch + y * cw + x] = (byte)Math.Clamp((int)(acc / wsum * 1.5f * 255f), 0, 255);
                }
        }
        return new GlyphAtlas(cw, ch, n, data);
    }
}
