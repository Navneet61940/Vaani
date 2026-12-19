using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using VAANI.Render;

namespace VAANI.Tests.Render.Renderer;

/// <summary>Pixel statistics on BGRA readbacks, screen projection, and a minimal PNG writer (zlib + CRC32, BGRA -> RGBA).</summary>
internal static class RenderTestSupport
{
    public const string OutputEnvVar = "VAANI_RENDER_OUT";

    public static string? OutputDirectory
    {
        get
        {
            var d = Environment.GetEnvironmentVariable(OutputEnvVar);
            if (string.IsNullOrWhiteSpace(d)) return null;
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public sealed record PixelStats(double Coverage, double MeanR, double MeanG, double MeanB, double LuminanceStdDev, int CoveredPixels);

    public static PixelStats Stats(byte[] bgra, int width, int height)
    {
        long covered = 0;
        double sr = 0, sg = 0, sb = 0, sl = 0, sl2 = 0;
        for (int i = 0; i < width * height; i++)
        {
            byte a = bgra[i * 4 + 3];
            if (a == 0) continue;
            covered++;
            double b = bgra[i * 4], g = bgra[i * 4 + 1], r = bgra[i * 4 + 2];
            sr += r; sg += g; sb += b;
            double l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            sl += l; sl2 += l * l;
        }
        if (covered == 0) return new PixelStats(0, 0, 0, 0, 0, 0);
        double meanL = sl / covered;
        return new PixelStats((double)covered / (width * height), sr / covered, sg / covered, sb / covered,
            Math.Sqrt(Math.Max(0, sl2 / covered - meanL * meanL)), (int)covered);
    }

    /// <summary>Pixels whose BGRA differ at all, with their bounding box.</summary>
    public static (int Count, int MinX, int MinY, int MaxX, int MaxY) Diff(byte[] a, byte[] b, int width, int height)
    {
        if (a.Length != b.Length) throw new ArgumentException("readbacks differ in size");
        int count = 0, minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                if (a[i] == b[i] && a[i + 1] == b[i + 1] && a[i + 2] == b[i + 2] && a[i + 3] == b[i + 3]) continue;
                count++;
                minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
            }
        return (count, minX, minY, maxX, maxY);
    }

    /// <summary>Projects a model-space point to pixel coordinates (x right, y down) with the renderer's ViewProjection.</summary>
    public static Vector2 ToPixel(Vector3 model, Matrix4x4 viewProjection, int width, int height)
    {
        var clip = Vector4.Transform(new Vector4(model, 1f), viewProjection);
        float nx = clip.X / clip.W, ny = clip.Y / clip.W;
        return new Vector2((nx * 0.5f + 0.5f) * width, (0.5f - ny * 0.5f) * height);
    }

    /// <summary>Pixel bounding box of a model-space box transformed by <paramref name="rigid"/> then projected, padded by margin.</summary>
    public static (int MinX, int MinY, int MaxX, int MaxY) ProjectBox(Vector3 min, Vector3 max, Matrix4x4 rigid, Matrix4x4 viewProjection, int width, int height, int margin)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        for (int c = 0; c < 8; c++)
        {
            var p = new Vector3((c & 1) == 0 ? min.X : max.X, (c & 2) == 0 ? min.Y : max.Y, (c & 4) == 0 ? min.Z : max.Z);
            var s = ToPixel(Vector3.Transform(p, rigid), viewProjection, width, height);
            x0 = MathF.Min(x0, s.X); y0 = MathF.Min(y0, s.Y); x1 = MathF.Max(x1, s.X); y1 = MathF.Max(y1, s.Y);
        }
        return ((int)MathF.Floor(x0) - margin, (int)MathF.Floor(y0) - margin, (int)MathF.Ceiling(x1) + margin, (int)MathF.Ceiling(y1) + margin);
    }

    // ---------------------------------------------------------------- PNG
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    public static uint Crc32(ReadOnlySpan<byte> data, uint crc = 0xFFFFFFFFu)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    /// <summary>Writes an 8-bit RGBA PNG from a tightly packed BGRA buffer (top row first).</summary>
    public static void WritePng(string path, byte[] bgra, int width, int height)
    {
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[1 + width * 4];
            for (int y = 0; y < height; y++)
            {
                row[0] = 0; // filter: none
                for (int x = 0; x < width; x++)
                {
                    int s = (y * width + x) * 4, d = 1 + x * 4;
                    row[d] = bgra[s + 2]; row[d + 1] = bgra[s + 1]; row[d + 2] = bgra[s]; row[d + 3] = bgra[s + 3];
                }
                z.Write(row);
            }
        }
        using var f = File.Create(path);
        f.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0; // 8-bit RGBA, deflate, adaptive filter, no interlace
        WriteChunk(f, "IHDR", ihdr);
        WriteChunk(f, "IDAT", raw.ToArray());
        WriteChunk(f, "IEND", Array.Empty<byte>());
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        uint crc = Crc32(typeBytes);
        crc = Crc32(data, crc) ^ 0xFFFFFFFFu;
        BinaryPrimitives.WriteUInt32BigEndian(len, crc);
        s.Write(len);
    }

    public static string Describe(AvatarRenderer r) => $"{r.DeviceKind} / {r.AdapterName}";
}
