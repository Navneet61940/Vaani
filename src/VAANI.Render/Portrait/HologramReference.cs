// HologramReference: the "reference-guided" input of the Code hologram, local to one PC (the picture is the person's own and is never part of the repository).
// A picture of a glowing figure (reference.png) plus a small landmark profile (code-hologram-ref.json) are prepared ONCE at load:
//   - the faint code-rain background is removed (rain is dim and thin; the figure is found by a brightness threshold, a closing, hole filling and the largest piece),
//   - the figure is split into a body layer (kept as it is, animated by shimmer, glyphs, breathing and the mouth / eyes) and a hair layer (the strands outside the body
//     corridor from the profile), which the renderer waves with a displacement that is zero at the roots and grows towards the tips,
//   - the body mask is resampled into figure space and baked into a CodeHologramShape (rim, glow), the eyes and mouth are taken from the profile,
//   - colours are stored as light values (the renderer's tone curve inverted) so the unanimated frame comes out as the picture itself.
// Pure CPU and deterministic; the preparation of a 456 x 807 picture takes well under a second.
using System.Text.Json;

namespace VAANI.Render.Portrait;

/// <summary>Landmarks of the reference picture in its own pixels (written by hand or by a tool, see docs/AVATAR.md).</summary>
public sealed class HologramReferenceProfile
{
    public const string Format = "vaani-code-hologram-ref/1";
    public string FormatId { get; set; } = Format;
    public int[] Size { get; set; } = Array.Empty<int>();
    public float[] EyeL { get; set; } = Array.Empty<float>();
    public float[] EyeR { get; set; } = Array.Empty<float>();
    public float EyeRadius { get; set; } = 7f;
    public float[] Mouth { get; set; } = Array.Empty<float>();          // centre x, y, half width
    public float[] Head { get; set; } = Array.Empty<float>();           // centre x, y (eye level), rx, ry (down to the chin)
    public float TopY { get; set; }                                     // top of the hair / skull
    public float FloorY { get; set; }                                   // soles of the feet
    public float BodyCx { get; set; }
    public float HairTopY { get; set; }
    public float HairBottomY { get; set; }
    public float[][] BodyLeft { get; set; } = Array.Empty<float[]>();   // (y, x) pairs: where the body (arms) ends on the left; hair beyond is animated
    public float[][] BodyRight { get; set; } = Array.Empty<float[]>();

    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static HologramReferenceProfile Parse(string json)
    {
        try { return JsonSerializer.Deserialize<HologramReferenceProfile>(json, Json) ?? throw new PortraitPackException("profile is empty"); }
        catch (JsonException ex) { throw new PortraitPackException("profile is not valid JSON: " + ex.Message); }
    }

    public void Validate(int w, int h)
    {
        void Need(bool ok, string what) { if (!ok) throw new PortraitPackException("profile: " + what); }
        Need(FormatId == Format, "format must be " + Format);
        Need(Size.Length == 2 && Size[0] == w && Size[1] == h, $"size must be [{w},{h}] like the picture");
        Need(EyeL.Length == 2 && EyeR.Length == 2 && Mouth.Length == 3 && Head.Length == 4, "eyeL, eyeR (x,y), mouth (x,y,halfWidth) and head (x,y,rx,ry) are required");
        foreach (var v in EyeL.Concat(EyeR).Concat(Mouth).Concat(Head).Concat(new[] { TopY, FloorY, BodyCx, HairTopY, HairBottomY, EyeRadius })) Need(float.IsFinite(v), "numbers must be finite");
        Need(Head[2] > 4 && Head[3] > 4 && Mouth[2] > 2 && EyeRadius > 1, "head, mouth and eye sizes must be positive");
        Need(Mouth[0] > 0 && Mouth[0] < w && Mouth[1] > 0 && Mouth[1] < h && EyeL[0] > 0 && EyeR[0] < w && EyeL[1] > 0 && EyeL[1] < h, "landmarks must lie inside the picture");
        Need(TopY >= 0 && FloorY > TopY + 50 && FloorY <= h, "topY / floorY must be inside the picture");
        Need(BodyLeft.Length >= 2 && BodyRight.Length >= 2 && BodyLeft.All(p => p.Length == 2) && BodyRight.All(p => p.Length == 2), "bodyLeft and bodyRight need at least two (y, x) points");
    }
}

public sealed class HologramReference
{
    public const string ImageFile = "reference.png", ProfileFile = "code-hologram-ref.json";

    public int W { get; private set; }
    public int H { get; private set; }
    /// <summary>Picture pixel -> figure space: u = OffX + x * K.</summary>
    public float K { get; private set; }
    public float OffX { get; private set; }
    public float OffY { get; private set; }
    /// <summary>Light values (RGB, W * H * 3): the body layer and the hair layer (zero where nothing is lit).</summary>
    public float[] Body { get; private set; } = Array.Empty<float>();
    public float[] Hair { get; private set; } = Array.Empty<float>();
    /// <summary>How far the hair may move at this picture pixel, 0 (roots, body) .. 1 (tips).</summary>
    public float[] Amp { get; private set; } = Array.Empty<float>();
    public (float R, float G, float B) Skin { get; private set; }
    public HologramReferenceProfile Profile { get; private set; } = new();
    public CodeHologramShape Shape { get; private set; } = null!;
    public int HairX0 { get; private set; }
    public int HairY0 { get; private set; }
    public int HairX1 { get; private set; }
    public int HairY1 { get; private set; }
    public float[] TipX { get; private set; } = Array.Empty<float>();
    public float[] TipY { get; private set; } = Array.Empty<float>();
    public float[] TipAmp { get; private set; } = Array.Empty<float>();
    public float[] TipLight { get; private set; } = Array.Empty<float>();
    /// <summary>Body pixels / hair pixels kept (diagnostics and tests).</summary>
    public int BodyPixels { get; private set; }
    public int HairPixels { get; private set; }

    public static string DefaultFolder() => Path.Combine(PortraitPack.DefaultFolder(), "code");

    /// <summary>The folder holding reference.png and the profile, or null when either is missing.</summary>
    public static string? Locate(string? folder = null)
    {
        folder ??= DefaultFolder();
        return File.Exists(Path.Combine(folder, ImageFile)) && File.Exists(Path.Combine(folder, ProfileFile)) ? folder : null;
    }

    public static HologramReference Load(string folder, Func<string, int, PortraitImage> decode)
    {
        var img = decode(Path.Combine(folder, ImageFile), 2048);
        var profile = HologramReferenceProfile.Parse(File.ReadAllText(Path.Combine(folder, ProfileFile)));
        return Prepare(img, profile);
    }

    private static float Smooth(float e0, float e1, float x) { float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f); return t * t * (3 - 2 * t); }
    private static float Light(float v) => -MathF.Log(1f - MathF.Min(v, 0.985f)) / 1.55f;   // inverse of the renderer's tone curve

    private static float Edge(float[][] pts, float y, int which)
    {
        // piecewise-linear (y -> x)
        if (y <= pts[0][0]) return pts[0][1];
        for (int i = 1; i < pts.Length; i++)
            if (y <= pts[i][0]) { float t = (y - pts[i - 1][0]) / MathF.Max(1e-3f, pts[i][0] - pts[i - 1][0]); return pts[i - 1][1] + (pts[i][1] - pts[i - 1][1]) * t; }
        return pts[^1][1];
    }

    public static HologramReference Prepare(PortraitImage img, HologramReferenceProfile p)
    {
        int w = img.Width, h = img.Height;
        if (w < 64 || h < 64 || img.Rgba.Length < w * h * 4) throw new PortraitPackException("reference picture is too small");
        p.Validate(w, h);
        var left = p.BodyLeft.OrderBy(q => q[0]).ToArray(); var right = p.BodyRight.OrderBy(q => q[0]).ToArray();
        int n = w * h;
        var rgb = new float[n * 3]; var lum = new float[n];
        for (int i = 0; i < n; i++)
        {
            float r = img.Rgba[i * 4] / 255f, g = img.Rgba[i * 4 + 1] / 255f, b = img.Rgba[i * 4 + 2] / 255f;
            rgb[i * 3] = r; rgb[i * 3 + 1] = g; rgb[i * 3 + 2] = b; lum[i] = 0.30f * r + 0.59f * g + 0.11f * b;
        }
        // 1. the figure: bright after a 3 x 3 blur (the rain never gets that bright), closed, holes filled, largest piece
        var lb = new float[n];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float acc = 0; int c = 0;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) { int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue; acc += lum[yy * w + xx]; c++; }
                lb[y * w + x] = acc / c;
            }
        var bright = new bool[n]; for (int i = 0; i < n; i++) bright[i] = lb[i] > 0.30f;
        var blob = MaskOps.Close(bright, 6f, w, h);
        MaskOps.FillHoles(blob, w, h); MaskOps.KeepLargest(blob, w, h);
        // 2. body = the figure without the hair outside the corridor; hair = bright strands there
        var hairRegion = new bool[n]; var body = new bool[n];
        for (int y = 0; y < h; y++)
        {
            float xl = Edge(left, y, 0), xr = Edge(right, y, 1);
            bool inRows = y >= p.HairTopY && y <= p.HairBottomY;
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                bool hr = inRows && (x < xl - 4f || x > xr + 4f);
                hairRegion[i] = hr; body[i] = blob[i] && !hr;
            }
        }
        MaskOps.KeepLargest(body, w, h);
        var bodyD = MaskOps.Dilate(body, 2f, w, h);
        var blobD = MaskOps.Dilate(blob, 32f, w, h);
        var r2 = new HologramReference { W = w, H = h, Profile = p };
        r2.Body = new float[n * 3]; r2.Hair = new float[n * 3]; r2.Amp = new float[n];
        int hx0 = w, hy0 = h, hx1 = -1, hy1 = -1, bp = 0, hp = 0;
        for (int y = 0; y < h; y++)
        {
            float xl = Edge(left, y, 0), xr = Edge(right, y, 1);
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (bodyD[i]) { for (int c = 0; c < 3; c++) r2.Body[i * 3 + c] = Light(rgb[i * 3 + c]); bp++; }
                else if (hairRegion[i] && blobD[i] && lum[i] > 0.19f)
                {
                    float wgt = Smooth(0.19f, 0.36f, lum[i]);
                    for (int c = 0; c < 3; c++) r2.Hair[i * 3 + c] = Light(rgb[i * 3 + c]) * wgt;
                    hp++; if (x < hx0) hx0 = x; if (x > hx1) hx1 = x; if (y < hy0) hy0 = y; if (y > hy1) hy1 = y;
                }
                // hair displacement amplitude: outside the corridor, growing with the distance from the roots next to the head
                float regL = Smooth(-6f, 14f, xl - x), regR = Smooth(-6f, 14f, x - xr);
                float reg = MathF.Max(regL, regR);
                if (reg > 0 && y >= p.HairTopY && y <= p.HairBottomY + 40)
                {
                    float ax = regL >= regR ? p.Head[0] - p.Head[2] * 1.1f : p.Head[0] + p.Head[2] * 1.1f, ay = p.Head[1] + p.Head[3] * 0.2f;
                    float d = MathF.Sqrt((x - ax) * (x - ax) + (y - ay) * (y - ay));
                    float t = Math.Clamp((d - 20f) / (0.30f * h), 0f, 1f);
                    r2.Amp[i] = reg * MathF.Pow(t, 1.4f);
                }
            }
        }
        r2.BodyPixels = bp; r2.HairPixels = hp;
        const int margin = 24;
        r2.HairX0 = Math.Max(0, hx0 - margin); r2.HairY0 = Math.Max(0, hy0 - margin); r2.HairX1 = Math.Min(w - 1, hx1 + margin); r2.HairY1 = Math.Min(h - 1, hy1 + margin);
        // skin colour of the face (without the eyes, teeth and lips), used to blend the static eyes and smile away
        {
            double sr = 0, sg = 0, sb = 0; int c = 0;
            float cx = p.Head[0], cy = p.Head[1] - p.Head[3] * 0.1f;
            for (int y = (int)(cy - p.Head[3]); y < cy + p.Head[3]; y++)
                for (int x = (int)(cx - p.Head[2] * 0.8f); x < cx + p.Head[2] * 0.8f; x++)
                {
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    float ex = (x - cx) / (p.Head[2] * 0.8f), ey = (y - cy) / p.Head[3];
                    int i = y * w + x; if (ex * ex + ey * ey > 1f || lum[i] < 0.12f || lum[i] > 0.55f) continue;
                    sr += r2.Body[i * 3]; sg += r2.Body[i * 3 + 1]; sb += r2.Body[i * 3 + 2]; c++;
                }
            r2.Skin = c > 20 ? ((float)(sr / c), (float)(sg / c), (float)(sb / c)) : (0.10f, 0.12f, 0.45f);
        }
        // tip particles: bright hair pixels far from the roots
        {
            var rnd = new Random(1797);
            var tx = new List<float>(); var ty = new List<float>(); var ta = new List<float>(); var tl = new List<float>();
            for (int tries = 0; tries < 60000 && tx.Count < 170; tries++)
            {
                int x = rnd.Next(w), y = rnd.Next(h), i = y * w + x;
                if (r2.Amp[i] < 0.35f || lum[i] < 0.38f || r2.Hair[i * 3 + 2] <= 0f) continue;
                tx.Add(x); ty.Add(y); ta.Add(r2.Amp[i]); tl.Add(0.4f + 0.6f * (float)rnd.NextDouble());
            }
            r2.TipX = tx.ToArray(); r2.TipY = ty.ToArray(); r2.TipAmp = ta.ToArray(); r2.TipLight = tl.ToArray();
        }
        // figure space: the picture is scaled uniformly to fill the field
        float k = MathF.Min(CodeHologramShape.FieldW / (float)w, CodeHologramShape.FieldH / (float)h);
        r2.K = k; r2.OffX = (CodeHologramShape.FieldW - w * k) * 0.5f; r2.OffY = (CodeHologramShape.FieldH - h * k) * 0.5f;
        var soft = new float[n]; for (int i = 0; i < n; i++) soft[i] = bodyD[i] ? 1f : 0f;
        var fieldMask = new bool[CodeHologramShape.FieldW * CodeHologramShape.FieldH];
        for (int y = 0; y < CodeHologramShape.FieldH; y++)
        {
            float py = (y + 0.5f - r2.OffY) / k - 0.5f; if (py < 0 || py >= h - 1) continue;
            int y0 = (int)py; float ty = py - y0;
            for (int x = 0; x < CodeHologramShape.FieldW; x++)
            {
                float px = (x + 0.5f - r2.OffX) / k - 0.5f; if (px < 0 || px >= w - 1) continue;
                int x0 = (int)px; float tx = px - x0;
                float v = (soft[y0 * w + x0] * (1 - tx) + soft[y0 * w + x0 + 1] * tx) * (1 - ty) + (soft[(y0 + 1) * w + x0] * (1 - tx) + soft[(y0 + 1) * w + x0 + 1] * tx) * ty;
                fieldMask[y * CodeHologramShape.FieldW + x] = v > 0.5f;
            }
        }
        float F(float v, bool isY) => (isY ? r2.OffY : r2.OffX) + v * k;
        r2.Shape = CodeHologramShape.FromField(fieldMask, F(p.BodyCx, false), F(p.TopY, true), F(p.FloorY, true), F(p.Head[0], false), F(p.Head[1], true), p.Head[2] * k, p.Head[3] * k,
            F((p.EyeL[1] + p.EyeR[1]) * 0.5f, true), (p.EyeR[0] - p.EyeL[0]) * 0.5f * k, F(p.Mouth[0], false), F(p.Mouth[1], true), p.Mouth[2] * k);
        return r2;
    }
}

/// <summary>Binary mask morphology on a w x h grid (exact, from the distance transform).</summary>
internal static class MaskOps
{
    public static bool[] Dilate(bool[] m, float r, int w, int h)
    {
        var d = CodeHologramShape.DistanceTo(m, w, h); var o = new bool[m.Length];
        for (int i = 0; i < o.Length; i++) o[i] = d[i] <= r;
        return o;
    }

    public static bool[] Erode(bool[] m, float r, int w, int h)
    {
        var n = new bool[m.Length]; for (int i = 0; i < n.Length; i++) n[i] = !m[i];
        var d = CodeHologramShape.DistanceTo(n, w, h); var o = new bool[m.Length];
        for (int i = 0; i < o.Length; i++) o[i] = m[i] && d[i] > r;
        return o;
    }

    public static bool[] Close(bool[] m, float r, int w, int h) => Erode(Dilate(m, r, w, h), r, w, h);

    public static void FillHoles(bool[] m, int w, int h)
    {
        var outside = new bool[m.Length]; var st = new Stack<int>();
        void Seed(int i) { if (!m[i] && !outside[i]) { outside[i] = true; st.Push(i); } }
        for (int x = 0; x < w; x++) { Seed(x); Seed((h - 1) * w + x); }
        for (int y = 0; y < h; y++) { Seed(y * w); Seed(y * w + w - 1); }
        while (st.Count > 0)
        {
            int p = st.Pop(), px = p % w, py = p / w;
            if (px > 0) Seed(p - 1); if (px < w - 1) Seed(p + 1); if (py > 0) Seed(p - w); if (py < h - 1) Seed(p + w);
        }
        for (int i = 0; i < m.Length; i++) if (!outside[i]) m[i] = true;
    }

    public static void KeepLargest(bool[] m, int w, int h)
    {
        var comp = new int[m.Length]; int best = 0, bestSize = 0, id = 0; var stack = new Stack<int>();
        for (int i = 0; i < m.Length; i++)
        {
            if (!m[i] || comp[i] != 0) continue;
            id++; int size = 0; comp[i] = id; stack.Push(i);
            while (stack.Count > 0)
            {
                int p = stack.Pop(); size++; int px = p % w, py = p / w;
                void Try(int q) { if (m[q] && comp[q] == 0) { comp[q] = id; stack.Push(q); } }
                if (px > 0) Try(p - 1); if (px < w - 1) Try(p + 1); if (py > 0) Try(p - w); if (py < h - 1) Try(p + w);
            }
            if (size > bestSize) { bestSize = size; best = id; }
        }
        for (int i = 0; i < m.Length; i++) m[i] = comp[i] == best;
    }
}
