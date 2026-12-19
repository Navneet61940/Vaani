// HologramSmokeFx: the "Hologram smoke" look of the photo portrait, applied on the CPU to the finished premultiplied BGRA frame of PhotoPortraitRenderer.
// The face stays solid and readable; the figure turns into a cool cyan projection: colour grade with the skin detail kept, a rim glow along the
// silhouette, slowly scrolling scanlines, a restrained flicker and rare glitch slices (never over the mouth while she speaks), and smoke:
//   (a) an animated fBm noise (advected upwards with a curl-like drift) that erodes the figure from the bottom and at the hair tips / shoulder edges
//       into wisps, with a glowing edge where it dissolves,
//   (b) separate translucent smoke wisps and floating particles drifting up around and behind her, a faint projector base and light cone,
//   (c) a small bloom (quarter-resolution blur of the bright parts).
// The noise is a precomputed tileable 256 x 256 table (deterministic from a seed); there are no per-frame allocations in the pixel loops.
using System.Runtime.CompilerServices;

namespace VAANI.Render.Portrait;

/// <summary>How the photo portrait is drawn. Natural = the photo as it is (the default of the renderer, bit-identical to before).</summary>
public enum PortraitLook { Natural, HologramSmoke }

/// <summary>What the effect needs to know about the frame (all positions in output pixels).</summary>
public struct HologramFxFrame
{
    public float Time;                 // seconds since start (drives the smoke, the scanlines and the glitches)
    public float Level;                // 0..1 loudness / mouth opening (the smoke puffs a little with it)
    public PortraitPresence Presence;
    public bool ReduceMotion;          // calmer: slower smoke, no flicker, no glitch
    public float FaceCx, FaceCy, FaceRx, FaceRy;   // the face ellipse
    public float ChinY, MouthY;
}

public sealed class HologramSmokeFx
{
    public const int NoiseSize = 256;
    private const int Mask = NoiseSize - 1;

    private readonly float[] _noise;
    private int _w, _h, _gw, _gh;
    private byte[] _a0 = Array.Empty<byte>();
    private float[] _glow = Array.Empty<float>(), _tmp = Array.Empty<float>();
    private byte[] _row = Array.Empty<byte>();
    private readonly int _seed;
    private float[] _colEx = Array.Empty<float>(), _colWisp = Array.Empty<float>(), _colFeather = Array.Empty<float>();

    public HologramSmokeFx(int width, int height, int seed = 20261220)
    {
        _seed = seed;
        _noise = BuildNoise(seed);
        Resize(width, height);
    }

    public void Resize(int width, int height)
    {
        _w = Math.Max(16, width); _h = Math.Max(16, height);
        _gw = (_w + 3) / 4; _gh = (_h + 3) / 4;
        _a0 = new byte[_w * _h];
        _glow = new float[_gw * _gh * 3]; _tmp = new float[_gw * _gh * 3];
        _row = new byte[_w * 4];
    }

    // ------------------------------------------------------------------------------------------------ noise
    /// <summary>A tileable fBm value-noise table (256 x 256, values 0..1, stretched to the full range), deterministic from the seed.</summary>
    public static float[] BuildNoise(int seed)
    {
        var t = new float[NoiseSize * NoiseSize];
        uint s = (uint)seed * 2654435761u + 0x9E3779B9u;
        float NextF() { s ^= s << 13; s ^= s >> 17; s ^= s << 5; return (s & 0xFFFFFF) / 16777216f; }
        float amp = 1f, total = 0f;
        for (int oct = 0; oct < 5; oct++)
        {
            int cells = 4 << oct;                     // 4, 8, 16, 32, 64 lattice cells over the 256 table
            var lat = new float[cells * cells];
            for (int i = 0; i < lat.Length; i++) lat[i] = NextF();
            float step = cells / (float)NoiseSize;
            for (int y = 0; y < NoiseSize; y++)
            {
                float fy = y * step; int y0 = (int)fy; float ty = fy - y0; ty = ty * ty * (3 - 2 * ty);
                int ya = y0 % cells, yb = (y0 + 1) % cells;
                for (int x = 0; x < NoiseSize; x++)
                {
                    float fx = x * step; int x0 = (int)fx; float tx = fx - x0; tx = tx * tx * (3 - 2 * tx);
                    int xa = x0 % cells, xb = (x0 + 1) % cells;
                    float v = lat[ya * cells + xa] * (1 - tx) * (1 - ty) + lat[ya * cells + xb] * tx * (1 - ty)
                            + lat[yb * cells + xa] * (1 - tx) * ty + lat[yb * cells + xb] * tx * ty;
                    t[y * NoiseSize + x] += v * amp;
                }
            }
            total += amp; amp *= 0.5f;
        }
        float mn = float.MaxValue, mx = float.MinValue;
        for (int i = 0; i < t.Length; i++) { t[i] /= total; if (t[i] < mn) mn = t[i]; if (t[i] > mx) mx = t[i]; }
        float span = Math.Max(1e-6f, mx - mn);
        for (int i = 0; i < t.Length; i++) t[i] = (t[i] - mn) / span;
        return t;
    }

    public float[] NoiseTable => _noise;

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static float Sample(float[] t, float u, float v)
    {
        float fu = MathF.Floor(u), fv = MathF.Floor(v);
        int x0 = (int)fu, y0 = (int)fv; float tx = u - fu, ty = v - fv;
        int xa = x0 & Mask, xb = (x0 + 1) & Mask, ya = (y0 & Mask) * NoiseSize, yb = ((y0 + 1) & Mask) * NoiseSize;
        return (t[ya + xa] * (1 - tx) + t[ya + xb] * tx) * (1 - ty) + (t[yb + xa] * (1 - tx) + t[yb + xb] * tx) * ty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static float Smooth(float e0, float e1, float x) { float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f); return t * t * (3 - 2 * t); }

    private static float Hash01(uint x)
    {
        x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16;
        return (x & 0xFFFFFF) / 16777216f;
    }

    // ------------------------------------------------------------------------------------------------ geometry (testable without a frame)
    /// <summary>
    /// How strongly the figure dissolves at this pixel, 0 (solid) .. ~0.92, before the noise: grows from just under the chin to the bottom edge and
    /// towards the hair tips / shoulder edges, and is zero inside the face. <paramref name="face"/> is the face weight (1 inside the face ellipse).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static float Erosion(float x, float y, int height, in HologramFxFrame f, out float face)
    {
        var r = Row(y, height, f);
        return EroPx((x - f.FaceCx) / f.FaceRx, r, out face);
    }

    /// <summary>The parts of the erosion that depend on the row only (computed once per row in the pixel loops).</summary>
    private struct RowTerms { public float Ey2, Bottom, SideY, ProtY; }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static RowTerms Row(float y, int height, in HologramFxFrame f)
    {
        float ey = (y - f.FaceCy) / f.FaceRy;
        float ts = Smooth(f.ChinY - 0.03f * height, height, y);
        return new RowTerms
        {
            Ey2 = ey * ey,
            Bottom = 0.95f * ts * (1.35f - 0.35f * ts),
            SideY = 0.35f + 0.65f * Smooth(f.FaceCy - f.FaceRy * 0.5f, f.FaceCy + f.FaceRy * 1.2f, y),
            // the face is protected down to the chin only: below it the neck and shoulders may dissolve even inside the face ellipse
            ProtY = 1f - Smooth(f.ChinY - 0.02f * height, f.ChinY + 0.07f * height, y),
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static float EroPx(float ex, in RowTerms r, out float face)
    {
        float ell2 = ex * ex + r.Ey2;
        face = 1f - Smooth(0.9025f, 1.69f, ell2);          // ellipse radius 0.95 .. 1.30
        float side = Smooth(1.05f, 1.7f, MathF.Abs(ex)) * r.SideY;
        float e = MathF.Max(r.Bottom, 0.35f * side);
        return e * (1f - face * r.ProtY);
    }

    // ------------------------------------------------------------------------------------------------ the effect
    private struct P
    {
        public float T, Level, Amp, Gain, Flick, Speed, ScanSpeed, Su, Period;
        public float Fcx, Fcy, Frx, Fry, Chin;
        public int RimD;
        public bool Calm;
    }

    /// <summary>Applies the look to <paramref name="buf"/> (premultiplied BGRA, <c>width * height * 4</c>), in place.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Apply(byte[] buf, in HologramFxFrame f)
    {
        int W = _w, H = _h;
        if (buf.Length < W * H * 4) throw new ArgumentException("buffer smaller than the frame", nameof(buf));
        bool calm = f.ReduceMotion;
        float t = f.Time;
        var pres = f.Presence;
        float amp = pres switch { PortraitPresence.Speaking => 1.05f + 0.45f * f.Level, PortraitPresence.Listening => 0.95f, PortraitPresence.Thinking => 0.9f, PortraitPresence.Stopped => 0.5f, _ => 0.82f };
        float gain = pres switch { PortraitPresence.Speaking => 1.10f, PortraitPresence.Stopped => 0.72f, PortraitPresence.Listening => 1.04f, _ => 1.0f };
        float flick = 1f;
        if (!calm)
        {
            float slow = Sample(_noise, t * 9f, 31f) - 0.5f;
            flick = 1f + 0.018f * MathF.Sin(t * 41f) + 0.05f * slow;
        }
        var p = new P
        {
            T = t, Level = f.Level, Amp = amp, Gain = gain, Flick = flick,
            Speed = calm ? 0.35f : 1f, ScanSpeed = calm ? 0.02f : 0.10f,
            Su = NoiseSize / (0.55f * W), Period = Math.Max(3f, H / 180f),
            Fcx = f.FaceCx, Fcy = f.FaceCy, Frx = Math.Max(4f, f.FaceRx), Fry = Math.Max(4f, f.FaceRy), Chin = f.ChinY,
            RimD = Math.Max(2, (int)MathF.Round(H / 200f)), Calm = calm,
        };
        var fr = f; fr.FaceRx = p.Frx; fr.FaceRy = p.Fry;

        if (_colEx.Length != W) { _colEx = new float[W]; _colWisp = new float[W]; _colFeather = new float[W]; }
        for (int x = 0; x < W; x++) { _colEx[x] = (x - fr.FaceCx) / fr.FaceRx; float hx = (x - W * 0.5f) * (2f / W); _colWisp[x] = MathF.Exp(-hx * hx * 0.9f); _colFeather[x] = MathF.Min(Smooth(0f, 0.08f * W, x + 0.5f), Smooth(0f, 0.08f * W, W - x - 0.5f)); }

        if (!calm) Glitch(buf, f);

        int bands = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        var a0 = _a0;
        Parallel.For(0, bands, b => CopyAlpha(buf, H * b / bands, H * (b + 1) / bands));
        Parallel.For(0, bands, b => PassGrade(buf, H * b / bands, H * (b + 1) / bands, p, fr));
        // bloom: quarter-resolution copy of the graded frame, blurred
        int gh = _gh;
        Parallel.For(0, bands, b => PassDownsample(buf, gh * b / bands, gh * (b + 1) / bands));
        BlurGlow();
        Parallel.For(0, bands, b => PassCompose(buf, H * b / bands, H * (b + 1) / bands, p, fr));
        Particles(buf, p);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void CopyAlpha(byte[] buf, int y0, int y1)
    {
        int W = _w; var a0 = _a0;
        for (int y = y0; y < y1; y++) for (int x = 0, o = y * W; x < W; x++) a0[o + x] = buf[(o + x) * 4 + 3];
    }

    // ---- pass 1: dissolve, grade, scanlines, rim
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void PassGrade(byte[] buf, int y0, int y1, P p, HologramFxFrame f)
    {
        int W = _w, H = _h, d = p.RimD; var a0 = _a0; var nz = _noise;
        for (int y = y0; y < y1; y++)
        {
            float sl = 0.5f + 0.5f * MathF.Sin(MathF.Tau * (y / p.Period - p.T * p.ScanSpeed));
            var rt = Row(y, H, f);
            float featherY = Smooth(0f, 0.06f * H, y + 0.5f);   // the picture dissolves into the background at its edges: no visible rectangle
            float bandY = MathF.Exp(-MathF.Pow((y / (float)H - (p.T * 0.06f - MathF.Floor(p.T * 0.06f))) * 9f, 2f)) * 0.10f * (p.Calm ? 0f : 1f);
            for (int x = 0; x < W; x++)
            {
                int o = (y * W + x) * 4; int ai = buf[o + 3]; if (ai == 0) continue;
                float e = EroPx(_colEx[x], rt, out float face);
                float keep = 1f, edge = 0f;
                if (e > 0.002f)
                {
                    float u = x * p.Su, v = y * p.Su + p.T * 16f * p.Speed * (0.8f + 0.5f * p.Level);
                    float wu = (Sample(nz, u * 0.45f + 13f, v * 0.45f + p.T * 2f * p.Speed) - 0.5f) * 46f;
                    float wv = (Sample(nz, u * 0.45f + 97f, v * 0.45f - p.T * 1.5f * p.Speed + 41f) - 0.5f) * 20f;
                    float n = Sample(nz, u + wu, v + wv);
                    const float w = 0.24f;
                    float ee = e * (1.02f - 0.06f * p.Amp + 0.10f * p.Level);   // a little more erosion when she is loud: the smoke puffs
                    keep = Smooth(ee - w, ee + w, n);
                    edge = 4f * keep * (1f - keep);
                }
                float af = ai * (1f / 255f);
                float fa = (1f - 0.10f * (1f - face)) * (1f - 0.45f * e) * (0.975f + 0.025f * (1f - face));
                float feather = _colFeather[x] * featherY;
                float k = keep * fa * feather;

                float r = buf[o + 2], g = buf[o + 1], bl = buf[o];
                float lum = 0.299f * r + 0.587f * g + 0.114f * bl;
                // a LIGHT cool overlay (about a quarter tint, the rest is the photo's own colour); the face, and above all the lips, are exempt:
                // exempt = 1 inside the face down to the chin, so skin, coral lips and the eyes keep the photo's colours with no scanlines or flicker
                float exempt = face * rt.ProtY;
                float dsat = 0.15f * (1f - exempt);
                r = r * (1 - dsat) + lum * 0.62f * dsat; g = g * (1 - dsat) + lum * 1.00f * dsat; bl = bl * (1 - dsat) + lum * 1.22f * dsat;
                float tm = 1f - exempt;
                r *= 1f - 0.05f * tm; bl *= 1f + 0.04f * tm;
                float scan = 0.07f * sl * tm;
                float gn = (1f + tm * (p.Gain * p.Flick - 1f)) * (1f - scan + bandY * tm) * (1f / 255f);
                r *= gn; g *= gn; bl *= gn;
                // shoulder only the tinted part so highlights outside the face do not clip
                if (tm > 0f)
                {
                    r = MathF.Min(r, 1.2f); g = MathF.Min(g, 1.2f); bl = MathF.Min(bl, 1.2f);
                    float r2 = r * (1f - 0.22f * r * r), g2 = g * (1f - 0.22f * g * g), b2 = bl * (1f - 0.16f * bl * bl);
                    r += (r2 - r) * tm; g += (g2 - g) * tm; bl += (b2 - bl) * tm;
                }
                r *= 255f; g *= 255f; bl *= 255f;

                // rim: how much brighter-in-alpha this pixel is than its neighbours (the silhouette), cyan, additive
                int xl = x >= d ? x - d : x, xr = x + d < W ? x + d : x, yu = y >= d ? y - d : y, yd = y + d < H ? y + d : y;
                int amin = Math.Min(Math.Min(a0[y * W + xl], a0[y * W + xr]), Math.Min(a0[yu * W + x], a0[yd * W + x]));
                float rim = Math.Clamp((ai - amin) * (1f / 255f), 0f, 1f);
                float rimK = rim * 1.05f * (1f - 0.55f * e) * af * feather;
                float ge = edge * 0.22f * Smooth(0f, 0.25f, e) * af * feather;

                r = r * k + 255f * (0.30f * rimK + 0.35f * ge);
                g = g * k + 255f * (0.90f * rimK + 0.85f * ge);
                bl = bl * k + 255f * (1.00f * rimK + 1.00f * ge);
                float a = ai * k + 255f * 0.7f * (rimK + ge);
                buf[o] = (byte)Math.Min(255f, bl + 0.5f); buf[o + 1] = (byte)Math.Min(255f, g + 0.5f); buf[o + 2] = (byte)Math.Min(255f, r + 0.5f);
                buf[o + 3] = (byte)Math.Min(255f, a + 0.5f);
            }
        }
    }

    // ---- pass 2/3: bloom source and blur (quarter resolution)
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void PassDownsample(byte[] buf, int gy0, int gy1)
    {
        int W = _w, H = _h, gw = _gw; var glow = _glow;
        for (int gy = gy0; gy < gy1; gy++)
            for (int gx = 0; gx < gw; gx++)
            {
                float r = 0, g = 0, b = 0; int n = 0;
                for (int j = 0; j < 4; j++)
                {
                    int y = gy * 4 + j; if (y >= H) break;
                    for (int i = 0; i < 4; i++)
                    {
                        int x = gx * 4 + i; if (x >= W) break;
                        int o = (y * W + x) * 4; b += buf[o]; g += buf[o + 1]; r += buf[o + 2]; n++;
                    }
                }
                float s = n > 0 ? 1f / (n * 255f) : 0f;
                int q = (gy * gw + gx) * 3;
                glow[q] = MathF.Max(0f, r * s - 0.30f); glow[q + 1] = MathF.Max(0f, g * s - 0.30f); glow[q + 2] = MathF.Max(0f, b * s - 0.30f);
            }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void BlurGlow()
    {
        int gw = _gw, gh = _gh; var a = _glow; var b = _tmp;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int y = 0; y < gh; y++)       // horizontal box, radius 2, into b
                for (int x = 0; x < gw; x++)
                {
                    int x0 = Math.Max(0, x - 2), x1 = Math.Min(gw - 1, x + 2); float inv = 1f / (x1 - x0 + 1);
                    for (int c = 0; c < 3; c++) { float s = 0; for (int i = x0; i <= x1; i++) s += a[(y * gw + i) * 3 + c]; b[(y * gw + x) * 3 + c] = s * inv; }
                }
            for (int y = 0; y < gh; y++)       // vertical box, radius 2, back into a
            {
                int y0 = Math.Max(0, y - 2), y1 = Math.Min(gh - 1, y + 2); float inv = 1f / (y1 - y0 + 1);
                for (int x = 0; x < gw; x++)
                    for (int c = 0; c < 3; c++) { float s = 0; for (int j = y0; j <= y1; j++) s += b[(j * gw + x) * 3 + c]; a[(y * gw + x) * 3 + c] = s * inv; }
            }
        }
    }

    // ---- pass 4: bloom, smoke wisps, projector base and cone (all composited under the figure)
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void PassCompose(byte[] buf, int y0, int y1, P p, HologramFxFrame f)
    {
        int W = _w, H = _h, gw = _gw, gh = _gh; var glow = _glow; var nz = _noise;
        float cx = W * 0.5f;
        float baseY = H * 0.965f, baseRx = W * 0.36f, baseRy = H * 0.034f;
        float wispAmp = 0.65f * p.Amp;
        float tt = p.T * p.Speed;
        float coneTop = baseY - 0.55f * H;
        for (int y = y0; y < y1; y++)
        {
            float gyf = Math.Clamp((y + 0.5f) / 4f - 0.5f, 0f, gh - 1.001f); int gy = (int)gyf; float fy = gyf - gy;
            float vm = Smooth(f.ChinY - 0.04f * H, Math.Min(H * 0.97f, f.ChinY + 0.30f * H), y);   // smoke gathers below the chin, behind the shoulders
            float eyy = (y - f.FaceCy) / f.FaceRy, ey2 = eyy * eyy;
            for (int x = 0; x < W; x++)
            {
                int o = (y * W + x) * 4;
                float af = buf[o + 3] * (1f / 255f);
                float r = buf[o + 2], g = buf[o + 1], b = buf[o], a = buf[o + 3];

                // bloom (bilinear from the quarter-resolution blur); less on the face so the skin detail stays
                float gxf = Math.Clamp((x + 0.5f) / 4f - 0.5f, 0f, gw - 1.001f); int gx = (int)gxf; float fx = gxf - gx;
                int q00 = (gy * gw + gx) * 3, q10 = q00 + 3, q01 = q00 + gw * 3, q11 = q01 + 3;
                float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
                float ex = _colEx[x];
                float ell2 = ex * ex + ey2;
                float bk = 0.40f * Smooth(0.9025f, 1.69f, ell2);   // no bloom over the face
                float gr = (glow[q00] * w00 + glow[q10] * w10 + glow[q01] * w01 + glow[q11] * w11) * 255f * bk;
                float gg = (glow[q00 + 1] * w00 + glow[q10 + 1] * w10 + glow[q01 + 1] * w01 + glow[q11 + 1] * w11) * 255f * bk;
                float gb = (glow[q00 + 2] * w00 + glow[q10 + 2] * w10 + glow[q01 + 2] * w01 + glow[q11 + 2] * w11) * 255f * bk;
                r += gr * 0.8f; g += gg; b += gb * 1.1f;

                // light behind / under the figure: wisps, projector, cone
                float ur = 0f, ug = 0f, ub = 0f, ua = 0f;

                // smoke wisps: around and behind the head, and rising from the bottom
                float wm = _colWisp[x] * vm * 0.95f;
                float hm = 0f;
                wm = MathF.Max(wm, hm);
                if (wm > 0.01f)
                {
                    float u = x * p.Su * 1.5f, v = y * p.Su * 0.9f + tt * 20f * (0.8f + 0.6f * p.Level);   // stretched vertically: rising streaks
                    float wu = (Sample(nz, u * 0.5f + 51f, v * 0.5f + 7f) - 0.5f) * 70f;
                    float n = Sample(nz, u + wu + tt * 5f, v);
                    float wv = Smooth(0.52f, 0.92f, n) * wm * wispAmp;
                    float fog = Smooth(0.30f, 0.85f, Sample(nz, u * 0.42f + 140f + tt * 2f, v * 0.42f + 60f)) * wm * 0.16f * p.Amp;   // big soft billows behind the wisps
                    wv += fog;
                    if (wv > 0.003f)
                    {
                        float s = wv * 255f;
                        ur += 0.55f * s; ug += 0.90f * s; ub += 1.0f * s; ua += 0.55f * s;
                    }
                }

                // projector base: a glowing ellipse with two thin rings, and a faint light cone above it
                if (y > coneTop)
                {
                    float dx = (x - cx) / baseRx, dy = (y - baseY) / baseRy;
                    float dd = dx * dx + dy * dy;
                    if (dd < 2.6f)
                    {
                        float dr = MathF.Sqrt(dd);
                        float glowB = MathF.Exp(-dd * 2.2f) * 0.22f;
                        float ring = 0.24f * MathF.Exp(-((dr - 1f) * 7f) * ((dr - 1f) * 7f)) + 0.14f * MathF.Exp(-((dr - 0.6f) * 8f) * ((dr - 0.6f) * 8f));
                        float s = (glowB + ring) * 255f * (0.85f + 0.3f * p.Level);
                        ur += 0.30f * s; ug += 0.85f * s; ub += 1.0f * s; ua += 0.6f * s;
                    }
                    if (y < baseY)
                    {
                        float hw = baseRx * 0.85f + (baseY - y) * 0.16f;
                        float across = 1f - Smooth(hw * 0.55f, hw, MathF.Abs(x - cx));
                        float s = across * Smooth(coneTop, baseY, y) * 0.030f * 255f * (0.9f + 0.2f * p.Level);
                        ur += 0.30f * s; ug += 0.80f * s; ub += 1.0f * s; ua += 0.5f * s;
                    }
                }

                float under = 1f - af;
                r += ur * under; g += ug * under; b += ub * under; a += ua * under;
                float mx = MathF.Max(r, MathF.Max(g, b));
                if (a < mx) a = mx;       // keep the buffer a valid premultiplied image after the additive light
                buf[o] = (byte)Math.Min(255f, b + 0.5f); buf[o + 1] = (byte)Math.Min(255f, g + 0.5f); buf[o + 2] = (byte)Math.Min(255f, r + 0.5f); buf[o + 3] = (byte)Math.Min(255f, a + 0.5f);
            }
        }
    }

    // ---- floating particles (a few dozen soft dots rising slowly)
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Particles(byte[] buf, P p)
    {
        int W = _w, H = _h;
        float sc = H / 600f;
        for (int i = 0; i < 40; i++)
        {
            uint id = (uint)(i * 7919 + _seed);
            float x0 = Hash01(id), ph = Hash01(id + 1), sp = 0.025f + 0.05f * Hash01(id + 2), sz = (1.2f + 1.8f * Hash01(id + 3)) * sc;
            float life = ph + p.T * p.Speed * sp * (1f + 0.4f * p.Level); life -= MathF.Floor(life);
            float y = H * (1.04f - 1.1f * life);
            float x = W * (0.10f + 0.80f * x0) + MathF.Sin(p.T * p.Speed * 0.6f + i * 1.7f) * 9f * sc;
            float fade = MathF.Sin(life * MathF.PI); fade *= fade;
            float inten = fade * (0.35f + 0.4f * Hash01(id + 4)) * p.Amp;
            int rad = (int)MathF.Ceiling(sz * 2f);
            int xi = (int)x, yi = (int)y;
            for (int j = -rad; j <= rad; j++)
            {
                int py = yi + j; if (py < 0 || py >= H) continue;
                for (int k = -rad; k <= rad; k++)
                {
                    int px = xi + k; if (px < 0 || px >= W) continue;
                    float d2 = (k * k + j * j) / (sz * sz);
                    float s = MathF.Exp(-d2 * 0.9f) * inten; if (s < 0.01f) continue;
                    int o = (py * W + px) * 4; float under = 1f - buf[o + 3] * (1f / 255f);
                    float add = s * 255f * under;
                    int bb = Math.Min(255, buf[o] + (int)(add * 1.0f)), gg = Math.Min(255, buf[o + 1] + (int)(add * 0.92f)), rr = Math.Min(255, buf[o + 2] + (int)(add * 0.6f));
                    buf[o] = (byte)bb; buf[o + 1] = (byte)gg; buf[o + 2] = (byte)rr;
                    int need = Math.Max(rr, Math.Max(gg, bb)); if (buf[o + 3] < need) buf[o + 3] = (byte)need;
                }
            }
        }
    }

    // ---- rare, short glitch slice: a band of rows shifted sideways with a small red/blue split. Never over the mouth while she speaks.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Glitch(byte[] buf, in HologramFxFrame f)
    {
        int W = _w, H = _h;
        const float slotLen = 0.55f;
        float s = f.Time / slotLen; uint slot = (uint)(long)MathF.Floor(s); float within = s - MathF.Floor(s);
        if (Hash01(slot * 3u + 1u) > 0.10f || within > 0.28f) return;
        float yc = H * (0.08f + 0.84f * Hash01(slot * 3u + 2u));
        int hgt = Math.Max(2, (int)(H * (0.012f + 0.03f * Hash01(slot * 3u + 3u))));
        int y0 = (int)yc, y1 = Math.Min(H, y0 + hgt);
        bool speaking = f.Presence == PortraitPresence.Speaking || f.Level > 0.05f;
        if (speaking && y1 > f.MouthY - 0.09f * H && y0 < f.ChinY + 0.04f * H) return;
        int shift = (int)(W * (0.012f + 0.02f * Hash01(slot * 5u + 7u))) * (Hash01(slot * 5u + 9u) < 0.5f ? -1 : 1);
        int split = Math.Max(2, W / 200);
        var row = _row;
        for (int y = y0; y < y1; y++)
        {
            int rb = y * W * 4;
            for (int x = 0; x < W; x++)
            {
                int xs = x - shift; int xr = Math.Clamp(xs - split, 0, W - 1), xb = Math.Clamp(xs + split, 0, W - 1), xg = Math.Clamp(xs, 0, W - 1);
                int o = x * 4;
                row[o] = buf[rb + xb * 4]; row[o + 1] = buf[rb + xg * 4 + 1]; row[o + 2] = buf[rb + xr * 4 + 2]; row[o + 3] = buf[rb + xg * 4 + 3];
            }
            Buffer.BlockCopy(row, 0, buf, rb, W * 4);
        }
    }
}
