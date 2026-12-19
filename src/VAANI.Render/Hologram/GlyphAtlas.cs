namespace VAANI.Render.Hologram;

/// <summary>
/// The code-glyph atlas, generated at start from a built-in 5x7 bitmap font (no file, no texture decoding):
/// 16 glyphs '0'-'9', 'A'-'F' in one row of 16x16 cells (R8 coverage, glyph drawn at 2x = 10x14 px, lightly softened).
/// Glyph 0 and 1 are the binary digits used most by the rain and the body pattern.
/// </summary>
public static class GlyphAtlas
{
    public const int GlyphCount = 16;
    public const int CellSize = 16;
    public const int Width = GlyphCount * CellSize;
    public const int Height = CellSize;
    public const string Characters = "0123456789ABCDEF";

    // 5x7 font, one byte per row, bit 4 = leftmost column.
    private static readonly byte[][] Font =
    {
        new byte[] { 0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E }, // 0
        new byte[] { 0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E }, // 1
        new byte[] { 0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F }, // 2
        new byte[] { 0x1F, 0x02, 0x04, 0x02, 0x01, 0x11, 0x0E }, // 3
        new byte[] { 0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02 }, // 4
        new byte[] { 0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E }, // 5
        new byte[] { 0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E }, // 6
        new byte[] { 0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08 }, // 7
        new byte[] { 0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E }, // 8
        new byte[] { 0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C }, // 9
        new byte[] { 0x0E, 0x11, 0x11, 0x11, 0x1F, 0x11, 0x11 }, // A
        new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E }, // B
        new byte[] { 0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E }, // C
        new byte[] { 0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C }, // D
        new byte[] { 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F }, // E
        new byte[] { 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10 }, // F
    };

    /// <summary>Builds the atlas pixels (R8, row-major, <see cref="Width"/> x <see cref="Height"/>). Deterministic.</summary>
    public static byte[] Build()
    {
        var hard = new float[Width * Height];
        for (int g = 0; g < GlyphCount; g++)
        {
            var rows = Font[g];
            int ox = g * CellSize + 3, oy = 1;
            for (int r = 0; r < 7; r++)
            for (int c = 0; c < 5; c++)
            {
                if ((rows[r] & (0x10 >> c)) == 0) continue;
                for (int sy = 0; sy < 2; sy++)
                for (int sx = 0; sx < 2; sx++)
                    hard[(oy + r * 2 + sy) * Width + ox + c * 2 + sx] = 1f;
            }
        }
        // soften: 75 % hard + 25 % 3x3 box (inside each cell only), keeps strokes crisp but not aliased when minified
        var result = new byte[Width * Height];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            int cell = x / CellSize;
            float sum = 0f; int n = 0;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int xx = x + dx, yy = y + dy;
                if (yy < 0 || yy >= Height || xx < cell * CellSize || xx >= (cell + 1) * CellSize) continue;
                sum += hard[yy * Width + xx]; n++;
            }
            float v = 0.75f * hard[y * Width + x] + 0.25f * (sum / n);
            result[y * Width + x] = (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        }
        return result;
    }

    /// <summary>Lit pixel count of glyph <paramref name="index"/> in <paramref name="atlas"/> (value &gt;= 128).</summary>
    public static int LitPixels(byte[] atlas, int index)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        if ((uint)index >= GlyphCount) throw new ArgumentOutOfRangeException(nameof(index));
        int n = 0;
        for (int y = 0; y < Height; y++)
        for (int x = index * CellSize; x < (index + 1) * CellSize; x++)
            if (atlas[y * Width + x] >= 128) n++;
        return n;
    }
}
