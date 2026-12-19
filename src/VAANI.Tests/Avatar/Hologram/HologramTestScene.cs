using System.Numerics;
using VAANI.Render.Model;

namespace VAANI.Tests.Avatar.Hologram;

/// <summary>A procedural 1.6 m lathe "figure" (legs-torso-neck-head silhouette) skinned to joint 0, and pixel helpers.</summary>
internal static class HologramTestScene
{
    public const float Height = 1.6f;

    /// <summary>Radius profile (metres) by height fraction: legs, hips, waist, chest, neck, head.</summary>
    private static float Radius(float h)
    {
        (float H, float R)[] k =
        {
            (0.00f, 0.05f), (0.05f, 0.06f), (0.30f, 0.07f), (0.48f, 0.15f), (0.58f, 0.12f), (0.72f, 0.16f),
            (0.80f, 0.13f), (0.84f, 0.05f), (0.87f, 0.06f), (0.90f, 0.09f), (0.96f, 0.085f), (1.00f, 0.0f),
        };
        for (int i = 1; i < k.Length; i++)
        {
            if (h <= k[i].H)
            {
                float t = (h - k[i - 1].H) / (k[i].H - k[i - 1].H);
                return k[i - 1].R + (k[i].R - k[i - 1].R) * t;
            }
        }
        return 0f;
    }

    public static (SkinnedVertex[] Vertices, uint[] Indices) Figure(int rings = 64, int segments = 32)
    {
        var v = new List<SkinnedVertex>();
        var idx = new List<uint>();
        for (int r = 0; r <= rings; r++)
        {
            float h = r / (float)rings;
            float rad = Radius(h);
            float dr = (Radius(MathF.Min(1, h + 0.01f)) - Radius(MathF.Max(0, h - 0.01f))) / (0.02f * Height);
            for (int s = 0; s <= segments; s++)
            {
                float a = s / (float)segments * MathF.Tau;
                var radial = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                var n = Vector3.Normalize(radial - new Vector3(0, dr, 0));
                v.Add(new SkinnedVertex
                {
                    Position = radial * rad + new Vector3(0, h * Height, 0),
                    Normal = n,
                    TexCoord = new Vector2(s / (float)segments, h),
                    Weights = new Vector4(1, 0, 0, 0),
                });
            }
        }
        int stride = segments + 1;
        for (int r = 0; r < rings; r++)
        for (int s = 0; s < segments; s++)
        {
            uint a = (uint)(r * stride + s), b = a + 1, c = (uint)((r + 1) * stride + s), d = c + 1;
            idx.AddRange(new[] { a, c, b, b, c, d });
        }
        return (v.ToArray(), idx.ToArray());
    }

    public static Matrix4x4[] Identity(int n)
    {
        var p = new Matrix4x4[n];
        Array.Fill(p, Matrix4x4.Identity);
        return p;
    }

    public static (double R, double G, double B, double LumaStd, double Lit) Stats(byte[] bgra)
    {
        double r = 0, g = 0, b = 0, l = 0, l2 = 0;
        int n = bgra.Length / 4, lit = 0;
        for (int i = 0; i < n; i++)
        {
            double bb = bgra[i * 4], gg = bgra[i * 4 + 1], rr = bgra[i * 4 + 2];
            r += rr; g += gg; b += bb;
            double y = 0.2126 * rr + 0.7152 * gg + 0.0722 * bb;
            l += y; l2 += y * y;
            if (y > 40) lit++;
        }
        double ml = l / n;
        return (r / n, g / n, b / n, Math.Sqrt(Math.Max(0, l2 / n - ml * ml)), lit / (double)n);
    }

    public static double MeanAbsDiff(byte[] a, byte[] b)
    {
        long s = 0;
        for (int i = 0; i < a.Length; i++) s += Math.Abs(a[i] - b[i]);
        return s / (double)a.Length;
    }
}
