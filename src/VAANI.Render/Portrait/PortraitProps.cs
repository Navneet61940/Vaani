// PORTRAIT: the parts a scan does not have, built from our own geometry: eyeballs, eyelids, teeth, long hair locks and crystal drop earrings.
using System.Numerics;

namespace VAANI.Render.Portrait;

/// <summary>A small mesh builder over <see cref="PortraitVertex"/>.</summary>
public sealed class PortraitMeshBuilder
{
    public readonly List<PortraitVertex> V = new(); public readonly List<uint> I = new();
    public uint Add(Vector3 p, Vector3 n, Vector2 uv, Vector3 a3 = default, Vector4 a4 = default) { V.Add(new PortraitVertex { Pos = p, Nrm = n, UV = uv, A3 = a3, A4 = a4 }); return (uint)(V.Count - 1); }
    public void Tri(uint a, uint b, uint c) { I.Add(a); I.Add(b); I.Add(c); }
    public void Quad(uint a, uint b, uint c, uint d) { Tri(a, b, c); Tri(a, c, d); }
    public PortraitProp Build(string name) => new(name, V.ToArray(), I.ToArray());
}

public sealed record PortraitProp(string Name, PortraitVertex[] Vertices, uint[] Indices);

public static class PortraitProps
{
    public const float EyeRadius = 1.22f;

    /// <summary>Unit sphere (radius r) around the origin; local +Z is the gaze direction. UV = (azimuth, polar).</summary>
    public static PortraitProp Eyeball(float r, int lon = 40, int lat = 28)
    {
        var b = new PortraitMeshBuilder();
        for (int j = 0; j <= lat; j++)
            for (int i = 0; i <= lon; i++)
            {
                float th = MathF.PI * j / lat, ph = 2 * MathF.PI * i / lon;
                var n = new Vector3(MathF.Sin(th) * MathF.Sin(ph), MathF.Cos(th), MathF.Sin(th) * MathF.Cos(ph));
                b.Add(n * r, n, new Vector2((float)i / lon, (float)j / lat));
            }
        for (int j = 0; j < lat; j++)
            for (int i = 0; i < lon; i++)
            {
                uint a = (uint)(j * (lon + 1) + i), c = a + (uint)(lon + 1);
                b.Quad(a, c, c + 1, a + 1);
            }
        return Orient(b.Build("eye"));
    }

    /// <summary>The upper eyelid: a shell slightly larger than the eyeball covering the upper-front part. UV.x = elevation above the lid edge (radians), UV.y = azimuth.</summary>
    public static PortraitProp UpperLid(float r, int lon = 28, int lat = 14)
    {
        var b = new PortraitMeshBuilder();
        float az0 = -1.9f, az1 = 1.9f;
        for (int j = 0; j <= lat; j++)
            for (int i = 0; i <= lon; i++)
            {
                float el = MathF.PI / 2 * j / lat;                 // 0 at the edge, 90 deg at the top
                float az = az0 + (az1 - az0) * i / lon;
                // shell radius shrinks to the eyeball radius sideways so the lid blends into the socket corners
                float rr = r * (1f - 0.04f * MathF.Abs(az) / 1.9f);
                var n = new Vector3(MathF.Cos(el) * MathF.Sin(az), MathF.Sin(el), MathF.Cos(el) * MathF.Cos(az));
                b.Add(n * rr, n, new Vector2(el, az));
            }
        for (int j = 0; j < lat; j++)
            for (int i = 0; i < lon; i++)
            {
                uint a = (uint)(j * (lon + 1) + i), c = a + (uint)(lon + 1);
                b.Quad(a, a + 1, c + 1, c);
            }
        return Orient(b.Build("lid"));
    }

    /// <summary>Triangle order is made outward-facing by the caller's culling rule (the pass draws without culling, so this only keeps normals consistent).</summary>
    private static PortraitProp Orient(PortraitProp p) => p;

    // ---------------------------------------------------------------- teeth

    /// <summary>Two arches of teeth just behind the lips; the lower one moves with the jaw (A4.x = 1).</summary>
    public static PortraitProp Teeth(PortraitLandmarks lm)
    {
        var b = new PortraitMeshBuilder();
        float H = lm.HeadTop - lm.NoseY;
        float baseZ = lm.NoseZ - 2.25f;      // just behind the lips, in front of the inner mouth wall
        float halfW = lm.MouthHalfWidth * 0.86f;
        void Arch(float y0, float y1, float jaw)
        {
            const int n = 18;
            for (int i = 0; i <= n; i++)
            {
                float a = -1.05f + 2.1f * i / n;
                float x = halfW * MathF.Sin(a) / MathF.Sin(1.05f);
                float z = baseZ - 1.9f * (1 - MathF.Cos(a)) * 1.6f;
                var nrm = Vector3.Normalize(new Vector3(MathF.Sin(a) * 0.6f, 0, MathF.Cos(a)));
                float u = (float)i / n;
                uint v0 = b.Add(new Vector3(x, y0, z), nrm, new Vector2(u, 0), default, new Vector4(jaw, 0, 0, 0));
                uint v1 = b.Add(new Vector3(x, y1, z), nrm, new Vector2(u, 1), default, new Vector4(jaw, 0, 0, 0));
                if (i > 0) { uint p0 = v0 - 2, p1 = v1 - 2; b.Quad(p0, v0, v1, p1); }
            }
        }
        Arch(lm.MouthY + 0.02f * H, lm.MouthY + 0.10f * H, 0f);
        Arch(lm.MouthY - 0.10f * H, lm.MouthY - 0.02f * H, 1f);
        return b.Build("teeth");
    }

    // ---------------------------------------------------------------- earrings

    /// <summary>A crystal drop earring that hangs from <paramref name="lobe"/>: a stud, then faceted elongated stones on a thin chain. Faceted normals.</summary>
    public static PortraitProp Earring(Vector3 lobe, float side)
    {
        var b = new PortraitMeshBuilder();
        var attach = lobe + new Vector3(side * 0.35f, -0.25f, 0.55f);
        Gem(b, attach, 0.26f, 0.26f, 5);                                   // stud
        float y = attach.Y - 0.26f;
        Chain(b, attach with { Y = y }, 0.55f);
        y -= 0.55f;
        Gem(b, attach with { Y = y - 0.42f }, 0.30f, 0.55f, 6);            // upper stone
        y -= 1.05f;
        Chain(b, attach with { Y = y }, 0.4f);
        y -= 0.4f;
        Gem(b, attach with { Y = y - 1.15f }, 0.38f, 1.15f, 6);            // long drop
        y -= 2.3f;
        Gem(b, attach with { Y = y - 0.35f }, 0.26f, 0.38f, 6);            // tip
        return b.Build("earring");
    }

    private static void Chain(PortraitMeshBuilder b, Vector3 top, float len)
    {
        var a = top; var c = top with { Y = top.Y - len };
        const float w = 0.05f;
        var n = Vector3.UnitZ;
        uint p0 = b.Add(a + new Vector3(-w, 0, 0), n, Vector2.Zero), p1 = b.Add(a + new Vector3(w, 0, 0), n, Vector2.Zero), p2 = b.Add(c + new Vector3(w, 0, 0), n, Vector2.Zero), p3 = b.Add(c + new Vector3(-w, 0, 0), n, Vector2.Zero);
        b.Quad(p0, p1, p2, p3);
    }

    /// <summary>A faceted double pyramid (a crystal): <paramref name="sides"/> facets, half-width <paramref name="rw"/>, half-height <paramref name="rh"/>.</summary>
    private static void Gem(PortraitMeshBuilder b, Vector3 c, float rw, float rh, int sides)
    {
        var top = c + new Vector3(0, rh, 0); var bot = c - new Vector3(0, rh, 0);
        for (int i = 0; i < sides; i++)
        {
            float a0 = 2 * MathF.PI * i / sides, a1 = 2 * MathF.PI * (i + 1) / sides;
            var e0 = c + new Vector3(MathF.Sin(a0) * rw, 0, MathF.Cos(a0) * rw); var e1 = c + new Vector3(MathF.Sin(a1) * rw, 0, MathF.Cos(a1) * rw);
            Facet(b, top, e0, e1); Facet(b, bot, e1, e0);
        }
    }

    private static void Facet(PortraitMeshBuilder b, Vector3 p, Vector3 q, Vector3 r)
    {
        var n = Vector3.Normalize(Vector3.Cross(q - p, r - p));
        var cen = (p + q + r) / 3f;
        float seed = MathF.Abs(MathF.Sin(cen.X * 12.9898f + cen.Y * 78.233f + cen.Z * 37.719f));
        b.Tri(b.Add(p, n, new Vector2(seed, 0)), b.Add(q, n, new Vector2(seed, 0)), b.Add(r, n, new Vector2(seed, 0)));
    }

    // ---------------------------------------------------------------- hair

    /// <summary>Radial profile of the head and bust around the vertical axis: max distance per (height, azimuth) cell, dilated so locks never dive into the body.</summary>
    public sealed class Profile
    {
        private const float DY = 0.5f; private const int AzN = 72;
        private readonly float _y0; private readonly int _yn; private readonly float[] _r;
        private readonly float _axisZ;
        public Profile(IReadOnlyList<Vector3> pts, float axisZ)
        {
            _axisZ = axisZ;
            float minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
            _y0 = minY - 1; _yn = (int)((maxY - _y0) / DY) + 3;
            _r = new float[_yn * AzN];
            foreach (var p in pts)
            {
                float dz = p.Z - axisZ; float r = MathF.Sqrt(p.X * p.X + dz * dz); float az = MathF.Atan2(p.X, dz);
                int yi = (int)MathF.Round((p.Y - _y0) / DY), ai = ((int)MathF.Round(az / (2 * MathF.PI) * AzN) % AzN + AzN) % AzN;
                if (r > _r[yi * AzN + ai]) _r[yi * AzN + ai] = r;
            }
            var d = new float[_r.Length];
            for (int pass = 0; pass < 2; pass++)
            {
                for (int y = 0; y < _yn; y++)
                    for (int a = 0; a < AzN; a++)
                    {
                        float m = 0;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int da = -1; da <= 1; da++)
                            {
                                int yy = Math.Clamp(y + dy, 0, _yn - 1), aa = (a + da + AzN) % AzN;
                                m = MathF.Max(m, _r[yy * AzN + aa]);
                            }
                        d[y * AzN + a] = m;
                    }
                Array.Copy(d, _r, d.Length);
            }
        }
        public float Radius(float y, float az)
        {
            int yi = Math.Clamp((int)MathF.Round((y - _y0) / DY), 0, _yn - 1);
            float f = az / (2 * MathF.PI) * AzN; int a0 = (int)MathF.Floor(f); float t = f - a0;
            float r0 = _r[yi * AzN + ((a0 % AzN) + AzN) % AzN], r1 = _r[yi * AzN + (((a0 + 1) % AzN) + AzN) % AzN];
            return r0 + (r1 - r0) * t;
        }
    }

    /// <summary>
    /// Long straight hair as ribbons ("locks"). Every lock starts on the painted scalp, follows the head, sweeps to the side of the part and falls
    /// to the chest; it never enters the head or shoulders (radial profile). A4.w = random id, UV = (across 0..1, along 0..1), A3 = tangent.
    /// </summary>
    public static PortraitProp Hair(PortraitPack pack, int locks = 5200, int seed = 7)
    {
        var lm = pack.Landmarks; var rng = new Random(seed);
        var profile = new Profile(pack.HeadPositions, lm.AxisZ);
        var scalp = new List<Vector3>(); var seen = new HashSet<(int, int, int)>();
        foreach (var v in pack.Vertices)
            if (v.A4.Z > 0.7f && seen.Add(((int)MathF.Round(v.Pos.X * 8), (int)MathF.Round(v.Pos.Y * 8), (int)MathF.Round(v.Pos.Z * 8)))) scalp.Add(v.Pos);
        var b = new PortraitMeshBuilder();
        if (scalp.Count == 0) return b.Build("hair");
        float part = 0.2f * (lm.HeadTop - lm.NoseY) * 0.12f;   // a low side parting
        const int N = 30;
        for (int k = 0; k < locks; k++)
        {
            var root = scalp[rng.Next(scalp.Count)];
            if (root.Y < lm.NoseY + 0.3f * (lm.HeadTop - lm.NoseY) && root.Z > lm.AxisZ + 3f && MathF.Abs(root.X) < 0.45f * (lm.HeadTop - lm.NoseY)) continue;   // never from the face
            float dz = root.Z - lm.AxisZ; float r0 = MathF.Sqrt(root.X * root.X + dz * dz); float az0 = MathF.Atan2(root.X, dz);
            if (r0 < profile.Radius(root.Y, az0) - 1.0f) continue;   // an inner surface (nostril, mouth, eye socket), not the outside of the head
            float aa = MathF.Abs(az0) * 180f / MathF.PI; float sgn = root.X >= part ? 1f : -1f;
            if (MathF.Abs(root.X - part) < 0.4f) sgn = rng.NextDouble() < 0.7 ? -1f : 1f;
            float azf, drop;
            if (aa <= 72f) { azf = sgn * Deg(56 + 22 * (float)rng.NextDouble()); drop = MathF.Max(2.5f, root.Y - 6.8f); }
            else if (aa <= 128f) { azf = (az0 >= 0 ? 1f : -1f) * Deg(130 + 22 * (float)rng.NextDouble()); drop = 7f; }
            else { azf = az0; drop = 4f; }
            float rb = 10.2f + 2.0f * (float)rng.NextDouble(), layer = 0.12f + 0.55f * (float)rng.NextDouble();
            float yEnd = rng.NextDouble() < 0.18 ? -9.5f - 3f * (float)rng.NextDouble() : -16.8f - 2.2f * (float)rng.NextDouble();
            float width = 0.42f + 0.36f * (float)rng.NextDouble(); float id = (float)rng.NextDouble();
            float wob = 0.6f + 1.2f * (float)rng.NextDouble(), ph = (float)rng.NextDouble() * 6.28f;
            var pts = new Vector3[N + 1]; var nrm = new Vector3[N + 1]; var rad = new float[N + 1]; var azs = new float[N + 1]; var ys = new float[N + 1];
            for (int i = 0; i <= N; i++)
            {
                float t = (float)i / N; float y = root.Y - (root.Y - yEnd) * MathF.Pow(t, 1.12f);
                float s = Math.Clamp((root.Y - y) / drop, 0f, 1f); s = s * s * (3 - 2 * s);
                float az = az0 + (azf - az0) * s + Deg(wob) * MathF.Sin(y * 0.33f + ph) * s;
                float sr = Math.Clamp((root.Y - y) / 12f, 0f, 1f); sr = sr * sr * (3 - 2 * sr);
                float rTarget = r0 + (rb - r0) * sr;
                rad[i] = MathF.Max(rTarget, profile.Radius(y, az) + layer); azs[i] = az; ys[i] = y;
            }
            for (int pass = 0; pass < 3; pass++)                         // smooth the radius so a lock does not follow every ridge of the body
                for (int i = 1; i < N; i++) rad[i] = MathF.Max(0.5f * rad[i] + 0.25f * (rad[i - 1] + rad[i + 1]), profile.Radius(ys[i], azs[i]) + layer * 0.6f);
            for (int i = 0; i <= N; i++)
            {
                var dir = new Vector3(MathF.Sin(azs[i]), 0, MathF.Cos(azs[i]));
                pts[i] = new Vector3(dir.X * rad[i], ys[i], lm.AxisZ + dir.Z * rad[i]); nrm[i] = dir;
            }
            for (int i = 0; i <= N; i++)
            {
                var tan = Vector3.Normalize((i < N ? pts[i + 1] : pts[i]) - (i > 0 ? pts[i - 1] : pts[i]));
                var side = new Vector3(nrm[i].Z, 0, -nrm[i].X);   // across the lock, along the azimuth (never degenerate)
                float taper = 1f - 0.55f * MathF.Pow((float)i / N, 2.2f);
                float hw = width * 0.5f * taper;
                uint l = b.Add(pts[i] - side * hw, nrm[i], new Vector2(0, (float)i / N), tan, new Vector4(0, 0, 0, id));
                uint r = b.Add(pts[i] + side * hw, nrm[i], new Vector2(1, (float)i / N), tan, new Vector4(0, 0, 0, id));
                if (i > 0) b.Quad(l - 2, r - 2, r, l);
            }
        }
        return b.Build("hair");
    }

    private static float Deg(float d) => d * MathF.PI / 180f;
}
