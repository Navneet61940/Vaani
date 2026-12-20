// CodeHologramShape: the body of the Code hologram, baked once into a "figure space" field (FieldW x FieldH, one unit = one field pixel).
// Default: a procedural female silhouette (head, neck, shoulders, arms slightly away from the body, torso, hips, legs, feet) built from rounded cones
// and a width profile, joined with a smooth minimum so every joint is round. Reference-guided mode builds the shape from a prepared mask (HologramReference).
// Either way the binary mask goes through an exact Euclidean distance transform, from which five byte channels are baked per field pixel:
//   0 inside (soft edge)   1 rim (bright just inside the edge)   2 shade (how much light the skin gets: more on the head and chest, less in the middle of limbs)
//   3 outer glow           4 face (smooth weight of the head, where the glyphs thin out so the face stays readable).
// Pure CPU, deterministic, no graphics; the procedural field is built once per process and shared.
namespace VAANI.Render.Portrait;

public sealed class CodeHologramShape
{
    public const int FieldW = 640, FieldH = 1136, Channels = 5;

    // ---- anatomy in figure space (where the face, the hair roots and the floor are)
    public float BodyCx { get; private set; }
    public float TopY { get; private set; }       // top of the head
    public float FloorY { get; private set; }     // soles of the feet
    public float HeadCx { get; private set; }
    public float HeadCy { get; private set; }     // visual centre of the face
    public float HeadRx { get; private set; }
    public float HeadRy { get; private set; }     // from HeadCy down to the chin, and up to the top of the skull

    /// <summary>Baked channels, interleaved (FieldW * FieldH * 5 bytes).</summary>
    public byte[] Field { get; private set; } = Array.Empty<byte>();
    /// <summary>The binary silhouette (true = body), FieldW * FieldH.</summary>
    public bool[] Mask { get; private set; } = Array.Empty<bool>();
    // face landmarks in figure space
    public float EyeY { get; private set; }
    public float EyeDx { get; private set; }
    public float MouthCx { get; private set; }
    public float MouthCy { get; private set; }
    public float MouthHw { get; private set; }
    /// <summary>True when the silhouette came from a reference picture.</summary>
    public bool FromImage { get; private set; }

    private static readonly Lazy<CodeHologramShape> _procedural = new(() => BuildProcedural());
    /// <summary>The default silhouette (built once, shared, read-only).</summary>
    public static CodeHologramShape Procedural => _procedural.Value;

    // ============================================================================================ procedural body
    private struct Cone { public float Ax, Ay, Ar, Bx, By, Br; }
    private static Cone C(float ax, float ay, float ar, float bx, float by, float br) => new() { Ax = ax, Ay = ay, Ar = ar, Bx = bx, By = by, Br = br };

    private static float ConeD(float px, float py, in Cone c)
    {
        float dx = c.Bx - c.Ax, dy = c.By - c.Ay;
        float t = Math.Clamp(((px - c.Ax) * dx + (py - c.Ay) * dy) / (dx * dx + dy * dy), 0f, 1f);
        float ex = px - (c.Ax + dx * t), ey = py - (c.Ay + dy * t);
        return MathF.Sqrt(ex * ex + ey * ey) - (c.Ar + (c.Br - c.Ar) * t);
    }

    private static float EllipseD(float px, float py, float cx, float cy, float rx, float ry)
    {
        float ex = (px - cx) / rx, ey = (py - cy) / ry;
        return (MathF.Sqrt(ex * ex + ey * ey) - 1f) * MathF.Min(rx, ry);
    }

    private static float SMin(float a, float b, float k)
    {
        float h = MathF.Max(k - MathF.Abs(a - b), 0f) / k;
        return MathF.Min(a, b) - h * h * k * 0.25f;
    }

    // torso half-width by height (y, half width)
    private static readonly float[] TorsoY = { 214, 226, 240, 268, 305, 345, 388, 424, 458, 492, 528, 560 };
    private static readonly float[] TorsoW = { 42, 76, 108, 106, 94, 84, 68, 74, 90, 104, 103, 90 };

    private static float TorsoHalfWidth(float y)
    {
        if (y <= TorsoY[0]) return TorsoW[0];
        for (int i = 1; i < TorsoY.Length; i++)
            if (y <= TorsoY[i])
            {
                float t = (y - TorsoY[i - 1]) / (TorsoY[i] - TorsoY[i - 1]); t = t * t * (3 - 2 * t);
                return TorsoW[i - 1] + (TorsoW[i] - TorsoW[i - 1]) * t;
            }
        return TorsoW[^1];
    }

    private static CodeHologramShape BuildProcedural()
    {
        var s = new CodeHologramShape { BodyCx = 330f, TopY = 50f, FloorY = 1086f, HeadCx = 330f, HeadCy = 119f, HeadRx = 46f, HeadRy = 69f };
        s.EyeY = s.HeadCy - 0.04f * s.HeadRy; s.EyeDx = 0.38f * s.HeadRx; s.MouthCx = s.HeadCx; s.MouthCy = s.HeadCy + 0.585f * s.HeadRy; s.MouthHw = 0.40f * s.HeadRx;
        float X = s.BodyCx;
        var cones = new List<Cone>();
        cones.Add(C(X, 166, 14.5f, X, 218, 19));
        foreach (float bs in new[] { -1f, 1f }) cones.Add(C(X + bs * 33, 318, 29, X + bs * 33, 326, 27));   // bust                               // neck
        foreach (float sg in new[] { -1f, 1f })
        {
            cones.Add(C(X + sg * 14, 206, 15, X + sg * 96, 240, 26));       // trapezius to shoulder
            cones.Add(C(X + sg * 106, 248, 23, X + sg * 126, 382, 19));     // upper arm
            cones.Add(C(X + sg * 126, 382, 19, X + sg * 140, 506, 14));     // forearm
            cones.Add(C(X + sg * 140, 506, 14, X + sg * 143, 556, 14));
            cones.Add(C(X + sg * 128, 522, 5, X + sg * 130, 556, 3.5f));   // thumb     // hand
            cones.Add(C(X + sg * 143, 556, 12, X + sg * 146, 602, 5));      // fingers
            cones.Add(C(X + sg * 34, 505, 52, X + sg * 36, 625, 43));       // hip and thigh
            cones.Add(C(X + sg * 36, 625, 43, X + sg * 33, 735, 33));       // lower thigh
            cones.Add(C(X + sg * 33, 735, 33, X + sg * 35, 778, 27));       // knee
            cones.Add(C(X + sg * 36, 775, 27, X + sg * 38, 862, 26));       // calf
            cones.Add(C(X + sg * 38, 862, 26, X + sg * 32, 1040, 14f));   // shin to ankle
            cones.Add(C(X + sg * 31, 1050, 12, X + sg * 46, 1079, 8));      // foot
        }
        var cArr = cones.ToArray();
        var head = new float[FieldW * FieldH];
        var f = new float[FieldW * FieldH];
        Parallel.For(0, FieldH, y =>
        {
            float py = y + 0.5f, tw = TorsoHalfWidth(py);
            for (int x = 0; x < FieldW; x++)
            {
                float px = x + 0.5f;
                float hd = SMin(EllipseD(px, py, X, 108, 46, 58), EllipseD(px, py, X, 146, 34, 42), 14f);
                float d = hd;
                for (int i = 0; i < cArr.Length; i++) d = SMin(d, ConeD(px, py, cArr[i]), 16f);
                float td = MathF.Min(tw - MathF.Abs(px - X), MathF.Min(py - 222f, 566f - py));
                d = SMin(d, -td, 16f);
                head[y * FieldW + x] = hd;
                f[y * FieldW + x] = d;
            }
        });
        var inside = new bool[f.Length];
        for (int i = 0; i < f.Length; i++) inside[i] = f[i] < 0f;
        s.Mask = inside;
        s.Bake(head, f);
        return s;
    }

    // ============================================================================================ from a prepared mask (reference-guided mode)
    /// <summary>
    /// Builds the shape from a binary body mask already in figure space (see HologramReference) and the anatomy placed from its profile.
    /// </summary>
    internal static CodeHologramShape FromField(bool[] mask, float bodyCx, float topY, float floorY, float headCx, float headCy, float headRx, float headRy,
        float eyeY, float eyeDx, float mouthCx, float mouthCy, float mouthHw)
    {
        var s = new CodeHologramShape
        {
            BodyCx = bodyCx, TopY = topY, FloorY = floorY, HeadCx = headCx, HeadCy = headCy, HeadRx = headRx, HeadRy = headRy,
            EyeY = eyeY, EyeDx = eyeDx, MouthCx = mouthCx, MouthCy = mouthCy, MouthHw = mouthHw, FromImage = true, Mask = mask,
        };
        var head = new float[FieldW * FieldH];
        for (int y = 0; y < FieldH; y++)
            for (int x = 0; x < FieldW; x++) head[y * FieldW + x] = EllipseD(x + 0.5f, y + 0.5f, headCx, headCy, headRx, headRy);
        s.Bake(head);
        return s;
    }

    // ============================================================================================ bake
    /// <summary>Exact squared Euclidean distance (to the nearest "feature" pixel) after Felzenszwalb and Huttenlocher; features are the true entries.</summary>
    internal static float[] DistanceTo(bool[] feature, int w, int h)
    {
        const float Inf = 1e20f;
        var d = new float[w * h];
        for (int i = 0; i < d.Length; i++) d[i] = feature[i] ? 0f : Inf;
        // columns
        Parallel.For(0, w, () => (new float[Math.Max(w, h)], new float[Math.Max(w, h)], new int[Math.Max(w, h)], new float[Math.Max(w, h) + 1]), (x, _, st) =>
        {
            var (f, o, v, z) = st;
            for (int y = 0; y < h; y++) f[y] = d[y * w + x];
            Dt1(f, o, v, z, h);
            for (int y = 0; y < h; y++) d[y * w + x] = o[y];
            return st;
        }, _ => { });
        Parallel.For(0, h, () => (new float[Math.Max(w, h)], new float[Math.Max(w, h)], new int[Math.Max(w, h)], new float[Math.Max(w, h) + 1]), (y, _, st) =>
        {
            var (f, o, v, z) = st;
            for (int x = 0; x < w; x++) f[x] = d[y * w + x];
            Dt1(f, o, v, z, w);
            for (int x = 0; x < w; x++) d[y * w + x] = MathF.Sqrt(o[x]);
            return st;
        }, _ => { });
        return d;
    }

    private static void Dt1(float[] f, float[] d, int[] v, float[] z, int n)
    {
        int k = 0; v[0] = 0; z[0] = -1e30f; z[1] = 1e30f;
        for (int q = 1; q < n; q++)
        {
            float s;
            while (true)
            {
                int p = v[k];
                s = ((f[q] + (float)q * q) - (f[p] + (float)p * p)) / (2f * q - 2f * p);
                if (s <= z[k] && k > 0) k--; else break;
            }
            k++; v[k] = q; z[k] = s; z[k + 1] = 1e30f;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            float dq = q - v[k];
            d[q] = dq * dq + f[v[k]];
        }
    }

    private static float Smooth(float e0, float e1, float x) { float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f); return t * t * (3 - 2 * t); }

    /// <summary>How much light the skin gets at this height: the head and the chest most, the belly and the middle of the legs least.</summary>
    private float Profile(float y)
    {
        float H = FloorY - TopY, t = (y - TopY) / H;       // 0 head top .. 1 feet
        float head = Smooth(0.30f, 0.0f, t) * 0.55f;
        float chest = MathF.Exp(-MathF.Pow((t - 0.285f) / 0.075f, 2f)) * 0.45f;
        float hips = MathF.Exp(-MathF.Pow((t - 0.47f) / 0.06f, 2f)) * 0.25f;
        float feet = Smooth(0.90f, 1.0f, t) * 0.35f;
        return 0.34f + head + chest + hips + feet;
    }

    private void Bake(float[] headSdf, float[]? smoothF = null)
    {
        int n = FieldW * FieldH;
        var notInside = new bool[n];
        for (int i = 0; i < n; i++) notInside[i] = !Mask[i];
        var dOut = DistanceTo(Mask, FieldW, FieldH);       // for outside pixels: distance to the body
        var dIn = DistanceTo(notInside, FieldW, FieldH);   // for inside pixels: distance to the outside
        var field = new byte[n * Channels];
        float bandInner = 30f;
        Parallel.For(0, FieldH, y =>
        {
            float prof = Profile(y + 0.5f);
            for (int x = 0; x < FieldW; x++)
            {
                int i = y * FieldW + x, o = i * Channels;
                float sd = Mask[i] ? dIn[i] - 0.5f : -(dOut[i] - 0.5f);    // > 0 inside
                if (smoothF != null && MathF.Abs(smoothF[i]) < 3f) sd = -smoothF[i];   // sub-pixel accurate near the edge (no stair-steps)
                float a = Smooth(-1.1f, 1.1f, sd);
                float rim = sd >= -1.1f ? (0.60f * MathF.Exp(-MathF.Max(sd, 0f) / 2.4f) + 0.40f * MathF.Exp(-MathF.Max(sd, 0f) / 10f)) : 0f;
                float edge = 1f - Smooth(0f, bandInner, sd);                 // 1 at the rim .. 0 deep inside
                float shade = Math.Clamp(prof * (0.52f + 0.48f * edge), 0f, 1f);
                float glow = sd < 0 ? MathF.Exp(-(-sd) / 9f) * 0.9f + MathF.Exp(-(-sd) / 2.0f) * 0.1f : 0f;
                float face = Smooth(0f, 16f, -headSdf[i]) * a;
                field[o] = (byte)(a * 255f + 0.5f);
                field[o + 1] = (byte)(Math.Clamp(rim, 0f, 1f) * 255f + 0.5f);
                field[o + 2] = (byte)(shade * 255f + 0.5f);
                field[o + 3] = (byte)(Math.Clamp(glow, 0f, 1f) * 255f + 0.5f);
                field[o + 4] = (byte)(face * 255f + 0.5f);
            }
        });
        Field = field;
    }

    // ============================================================================================ queries (tests, diagnostics)
    public int Area() { int a = 0; foreach (var b in Mask) if (b) a++; return a; }

    /// <summary>Number of 4-connected components of the silhouette.</summary>
    public int Components()
    {
        var seen = new bool[Mask.Length]; int comps = 0; var stack = new Stack<int>();
        for (int i = 0; i < Mask.Length; i++)
        {
            if (!Mask[i] || seen[i]) continue;
            comps++; seen[i] = true; stack.Push(i);
            while (stack.Count > 0)
            {
                int p = stack.Pop(), px = p % FieldW, py = p / FieldW;
                void Try(int q) { if (!seen[q] && Mask[q]) { seen[q] = true; stack.Push(q); } }
                if (px > 0) Try(p - 1); if (px < FieldW - 1) Try(p + 1); if (py > 0) Try(p - FieldW); if (py < FieldH - 1) Try(p + FieldW);
            }
        }
        return comps;
    }

    /// <summary>Width of the silhouette on one row, in field pixels (0 when the row is empty).</summary>
    public int RowWidth(int y)
    {
        int l = -1, r = -1;
        for (int x = 0; x < FieldW; x++) if (Mask[y * FieldW + x]) { if (l < 0) l = x; r = x; }
        return l < 0 ? 0 : r - l + 1;
    }

    /// <summary>Width of the unbroken run of body around the body axis on one row (the torso without the arms).</summary>
    public int CentralWidth(int y)
    {
        int c = (int)BodyCx; if (!Mask[y * FieldW + c]) return 0;
        int l = c, r = c;
        while (l > 0 && Mask[y * FieldW + l - 1]) l--; while (r < FieldW - 1 && Mask[y * FieldW + r + 1]) r++;
        return r - l + 1;
    }
}
