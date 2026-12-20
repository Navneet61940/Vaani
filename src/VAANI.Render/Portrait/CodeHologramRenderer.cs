// CodeHologramRenderer: the "Code hologram" avatar - a full-body young woman made of blue / cyan / violet light and thousands of tiny glowing code glyphs.
// CPU only (like the photo portrait): per frame, in this order, on a float RGB accumulation buffer (additive light):
//   1. background: black with faint vertical falling code rain (screen space)
//   2. body: every pixel inside the baked silhouette (CodeHologramShape) is mapped into figure space (camera zoom + sway), gets a translucent skin fill,
//      a bright rim, an outer glow and code glyphs from a body-conforming grid whose columns scroll at their own speed (rain inside the body),
//      with density and brightness shaped by the baked shade (head / chest brighter, middle of limbs darker) so it reads volumetric
//   3. floor glow and rings, floating particles, 300 hair strands (noise-driven chains, blue to violet, particle tips) drawn as additive lines
//   4. face: glowing eyes (blink dims them), brows, nose, and the luminous mouth (lip lines that open into a bright aperture) driven by PortraitMouth
//   5. bloom (quarter resolution blur of the bright part) and a tone curve, written as opaque BGRA
// The camera eases from the full figure to head-and-shoulders while she speaks so the mouth is big enough to read, and eases back when she is quiet.
// With a HologramReference (a local picture + landmark profile, see docs/AVATAR.md) the body pass draws the picture itself as the light of the figure
// (rain removed), animated by shimmer, code glyphs, a scan band, breathing, a displacement wave on the hair that is zero at the roots and grows to the tips,
// eye pulse / blink and the same luminous mouth; the built-in silhouette is the default when no reference is installed.
// Everything is deterministic from the seed and the sequence of Update(dt) calls; Parallel.For works on whole rows only; no per-frame allocations.
using System.Diagnostics;
using System.Runtime.CompilerServices;
using VAANI.Render.Device;

namespace VAANI.Render.Portrait;

/// <summary>Camera of the Code hologram: Auto = full figure, head and shoulders while she speaks.</summary>
public enum CodeHologramFraming { Auto, FullBody, Bust }

public sealed class CodeHologramRenderer : IPortraitAnimator
{
    private const float CellW = 4.4f, CellH = 5.9f;
    private const int HairStrands = 300, HairSegs = 38, StageOneSegs = 7, Particles = 150;

    private readonly CodeHologramShape _shape;
    private readonly HologramReference? _ref;
    private readonly GlyphAtlas _atlas;
    private readonly int _seed;
    private readonly PortraitMouth _mouth = new();
    private readonly Random _rng;

    private int _w, _h;
    private float[] _buf = Array.Empty<float>();
    private byte[] _out = Array.Empty<byte>();
    private int _qw, _qh;
    private float[] _q1 = Array.Empty<float>(), _q2 = Array.Empty<float>();

    // time and state
    private double _t, _gt;
    private double _nextBlink = 1.4, _blinkT = -1, _quietFor = 99;
    private float _tr = 1f, _tg = 1f, _tb = 1f;
    private float _blink, _smile = 0.55f, _gx, _gy, _tgx, _tgy, _gain = 1f, _lvl, _cam;
    private double _nextSaccade = 0.9;

    // camera of the last frame (figure space -> screen)
    private float _s, _cx, _cy, _shear;

    // static tables
    private readonly float[] _colSpd = new float[256], _colPhase = new float[256], _colRate = new float[256];
    private readonly float[] _tone = new float[4096];
    private int _rainCols, _rainColW; private float _rainRowH;
    private float[] _rainSpeed = Array.Empty<float>(), _rainOff = Array.Empty<float>(), _rainBright = Array.Empty<float>();
    private int[] _rainLen = Array.Empty<int>();

    // hair
    private readonly float[] _hRootA = new float[HairStrands], _hTarget = new float[HairStrands], _hPhiW = new float[HairStrands], _hLen = new float[HairStrands],
        _hAmp = new float[HairStrands], _hFreq = new float[HairStrands], _hPh = new float[HairStrands], _hBright = new float[HairStrands], _hBend = new float[HairStrands],
        _hRho = new float[HairStrands];
    private readonly int[] _hSegs = new int[HairStrands];
    private readonly float[] _hx = new float[HairStrands * (HairSegs + 1)], _hy = new float[HairStrands * (HairSegs + 1)];
    private readonly float[] _px = new float[Particles], _py = new float[Particles], _pv = new float[Particles], _pph = new float[Particles], _psz = new float[Particles];

    public int Width => _w;
    public int Height => _h;
    public DeviceKind DeviceKind => DeviceKind.Hardware;
    public string AdapterName => "CPU code hologram";
    public PortraitFace Face { get; } = new();
    public PortraitMouth Mouth => _mouth;
    public CodeHologramShape Shape => _shape;
    public bool ReferenceGuided => _ref is not null;
    public float MouthOpen => _mouth.Open;
    /// <summary>Eyelid closure used in the last frame, 0 open .. 1 shut.</summary>
    public float BlinkAmount => _blink;
    /// <summary>Tests / diagnostics: hold the eyes at this closure instead of the automatic blink.</summary>
    public float? BlinkOverride { get; set; }
    /// <summary>Auto (default): head and shoulders while she speaks. FullBody / Bust pin the camera.</summary>
    public CodeHologramFraming Framing { get; set; } = CodeHologramFraming.Auto;
    public bool ReduceMotion { get; set; }
    /// <summary>0 = full figure .. 1 = head and shoulders (the eased camera of the last Update).</summary>
    public float CameraBlend => Smooth(0f, 1f, _cam);
    public double LastFrameMs { get; private set; }
    public double Time => _t;
    /// <summary>Screen rectangle (x0, y0, x1, y1) around the mouth in the last Render, for tests and diagnostics.</summary>
    public (int X0, int Y0, int X1, int Y1) MouthRect { get; private set; }
    /// <summary>Screen rectangle around both eyes in the last Render.</summary>
    public (int X0, int Y0, int X1, int Y1) EyesRect { get; private set; }

    public CodeHologramRenderer(int width, int height, HologramReference? reference = null, GlyphAtlas? atlas = null, int seed = 20261220)
    {
        _ref = reference;
        _shape = reference?.Shape ?? CodeHologramShape.Procedural;
        _atlas = atlas ?? GlyphAtlas.BuiltIn();
        _seed = seed; _rng = new Random(seed);
        for (int i = 0; i < _colSpd.Length; i++)
        {
            _colSpd[i] = 0.45f + 1.6f * H01(Hash((uint)i, 17u + (uint)seed));
            _colPhase[i] = H01(Hash((uint)i, 29u + (uint)seed));
            _colRate[i] = 0.10f + 0.30f * H01(Hash((uint)i, 41u + (uint)seed));
        }
        for (int i = 0; i < _tone.Length; i++) { float x = i / 1024f; _tone[i] = 1f - MathF.Exp(-1.55f * x); }
        BuildHair();
        BuildParticles();
        Resize(width, height);
    }

    public void Resize(int width, int height)
    {
        _w = Math.Max(48, width); _h = Math.Max(64, height);
        _buf = new float[_w * _h * 3]; _out = new byte[_w * _h * 4];
        _qw = (_w + 3) / 4; _qh = (_h + 3) / 4;
        _q1 = new float[_qw * _qh * 3]; _q2 = new float[_qw * _qh * 3];
        _rainColW = Math.Clamp((int)MathF.Round(_w / 44f), 6, 12); _rainRowH = _rainColW * 1.4f;
        _rainCols = (_w + _rainColW - 1) / _rainColW;
        _rainSpeed = new float[_rainCols * 2]; _rainOff = new float[_rainCols * 2]; _rainBright = new float[_rainCols * 2]; _rainLen = new int[_rainCols * 2];
        for (int i = 0; i < _rainCols * 2; i++)
        {
            uint h = Hash((uint)i, 7777u + (uint)_seed);
            _rainSpeed[i] = (55f + 120f * H01(h)) * _h / 800f;
            _rainOff[i] = H01(Hash(h, 1u)) * _h * 2f;
            _rainBright[i] = 0.30f + 0.70f * H01(Hash(h, 2u));
            _rainLen[i] = 8 + (int)(14 * H01(Hash(h, 3u)));
        }
    }

    // ------------------------------------------------------------------------------------------------ lip sync (same inputs as the photo portrait)
    public bool PushViseme(string? id, float weight) => _mouth.PushViseme(id, weight);
    public void SetEnvelope(float level) => _mouth.SetEnvelope(level);
    public void HaltLipSync() { _mouth.Halt(); Face.Open = Face.Wide = Face.Round = 0; }
    public byte[] ReadbackBgra() => _out;
    public void Dispose() { }

    // ------------------------------------------------------------------------------------------------ animation
    public void Update(double dt)
    {
        dt = Math.Clamp(dt, 0, 0.1); _t += dt; float d = (float)dt;
        float K(float rate) => 1f - MathF.Exp(-rate * d);
        _mouth.Update(dt);
        var pres = Face.Presence;
        float calm = ReduceMotion ? 0.35f : 1f;
        _gt += dt * (pres == PortraitPresence.Stopped ? 0.0 : pres == PortraitPresence.Thinking ? 1.8 : 1.0) * calm;

        float smileT = pres == PortraitPresence.Stopped ? 0.05f : MathF.Max(pres == PortraitPresence.Listening ? 0.75f : 0.5f, Face.Smile);
        _smile += (smileT - _smile) * K(4f);

        if (_blinkT < 0 && _t >= _nextBlink) { _blinkT = 0; _nextBlink = _t + 2.2 + _rng.NextDouble() * 3.4; if (_rng.NextDouble() < 0.12) _nextBlink = _t + 0.45; }
        float blink = 0;
        if (_blinkT >= 0) { _blinkT += dt; double ph = _blinkT / 0.22; blink = ph >= 1 ? 0 : (float)Math.Sin(Math.Clamp(ph, 0, 1) * Math.PI); if (ph >= 1) _blinkT = -1; }
        float lid = pres == PortraitPresence.Stopped ? 0.7f : 0f;
        _blink = Math.Clamp(BlinkOverride ?? MathF.Max(blink, lid), 0f, 1f);

        if (_t >= _nextSaccade)
        {
            _nextSaccade = _t + 0.9 + _rng.NextDouble() * 2.4;
            _tgx = (float)(_rng.NextDouble() * 2 - 1) * 0.5f; _tgy = (float)(_rng.NextDouble() * 2 - 1) * 0.3f;
        }
        float lx = Face.LookX, ly = Face.LookY;
        if (pres == PortraitPresence.Thinking) { lx -= 0.5f; ly -= 0.7f; }
        _gx += (Math.Clamp(_tgx + lx, -1f, 1f) - _gx) * K(12f); _gy += (Math.Clamp(_tgy + ly, -1f, 1f) - _gy) * K(12f);

        // loudness follows the mouth (visemes and envelope both move it)
        float lvlT = pres == PortraitPresence.Speaking ? MathF.Min(1f, _mouth.Open * 1.2f) : 0f;
        _lvl += (lvlT - _lvl) * K(lvlT > _lvl ? 20f : 6f);
        float gainT = pres switch { PortraitPresence.Stopped => 0.28f, PortraitPresence.Listening => 1.12f, PortraitPresence.Thinking => 0.95f, PortraitPresence.Speaking => 1.12f, _ => 1f };
        _gain += (gainT - _gain) * K(3f);
        float tr = pres == PortraitPresence.Thinking ? 1.14f : pres == PortraitPresence.Listening ? 0.90f : 1f, tg = pres == PortraitPresence.Thinking ? 0.90f : pres == PortraitPresence.Listening ? 1.08f : 1f, tb = pres == PortraitPresence.Thinking ? 1.10f : pres == PortraitPresence.Listening ? 1.06f : 1f;
        _tr += (tr - _tr) * K(3f); _tg += (tg - _tg) * K(3f); _tb += (tb - _tb) * K(3f);

        // camera: close-up while she speaks (and for a moment after), the full figure otherwise
        if (pres == PortraitPresence.Speaking) _quietFor = 0; else _quietFor += dt;
        float camT = Framing switch { CodeHologramFraming.Bust => 1f, CodeHologramFraming.FullBody => 0f, _ => _quietFor < 0.9 ? 1f : 0f };
        _cam += (camT - _cam) * K(camT > _cam ? 2.6f : 1.8f);
    }

    // ------------------------------------------------------------------------------------------------ small helpers
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA6Bu;
        h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
        return h;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)] private static float H01(uint h) => (h & 0xFFFFFF) / 16777216f;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Smooth(float e0, float e1, float x) { float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f); return t * t * (3 - 2 * t); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)] private static float Frac(float x) => x - MathF.Floor(x);

    private void Cam(out float s, out float cx, out float cy, out float shear)
    {
        float W = _w, H = _h;
        float s0 = MathF.Min(W / CodeHologramShape.FieldW, H / CodeHologramShape.FieldH);
        float s1 = MathF.Max(s0 * 1.25f, MathF.Min(W / 330f, H / 470f));
        float e = Smooth(0f, 1f, _cam);
        float sc = s0 * MathF.Pow(s1 / s0, e);
        float fcx = CodeHologramShape.FieldW * 0.5f, fcy = CodeHologramShape.FieldH * 0.5f;
        float bcx = _shape.HeadCx - 24f, bcy = _shape.HeadCy + 0.20f * H / s1 + 20f;
        cx = fcx + (bcx - fcx) * e; cy = fcy + (bcy - fcy) * e;
        float t = (float)_t, calm = ReduceMotion ? 0.3f : 1f;
        float breath = MathF.Sin(t * 1.5f) * 0.5f + 0.5f;
        s = sc * (1f + 0.0035f * breath * calm);
        shear = Face.Presence == PortraitPresence.Stopped ? 0f : calm * (0.010f * MathF.Sin(t * 0.55f) + 0.004f * MathF.Sin(t * 1.3f + 1f));
        // the viewer-centred sway also shifts the whole figure a little
        cx += calm * 2.5f * MathF.Sin(t * 0.37f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ToScreen(float u, float v, out float x, out float y)
    {
        x = _w * 0.5f + (u - _shear * (_shape.FloorY - v) - _cx) * _s;
        y = _h * 0.5f + (v - _cy) * _s;
    }

    // ------------------------------------------------------------------------------------------------ hair
    private void BuildHair()
    {
        var r = new Random(_seed ^ 0x5eed);
        for (int i = 0; i < HairStrands; i++)
        {
            double kind = r.NextDouble();
            bool left = r.NextDouble() < 0.70;
            float a = (float)(-MathF.PI - 0.35 + r.NextDouble() * (MathF.PI + 0.70));
            _hRootA[i] = a;
            _hTarget[i] = left ? MathF.Min(a, -MathF.PI - 0.28f) : MathF.Max(a, 0.28f);
            float ln = 1f;
            if (kind < 0.60) { _hPhiW[i] = left ? MathF.PI - 0.55f - (float)r.NextDouble() * 0.75f : 0.45f + (float)r.NextDouble() * 0.55f; _hSegs[i] = HairSegs - (int)(r.NextDouble() * 8); ln = left ? 1.35f : 1.0f; _hBend[i] = 0.35f + 0.95f * (float)r.NextDouble(); }
            else if (kind < 0.88) { _hPhiW[i] = MathF.PI * 0.5f + (left ? 0.20f : -0.20f) * (float)(0.3 + r.NextDouble()); _hSegs[i] = 24 + (int)(r.NextDouble() * 10); ln = 0.85f; _hBend[i] = 0.1f; }
            else { _hPhiW[i] = MathF.PI * 0.5f + (left ? 0.5f : -0.5f); _hSegs[i] = 14 + (int)(r.NextDouble() * 8); ln = 0.6f; _hBend[i] = 0.1f; }
            _hLen[i] = ln * (10.5f + 3.2f * (float)r.NextDouble());
            _hAmp[i] = 0.18f + 0.40f * (float)r.NextDouble();
            _hFreq[i] = 0.17f + 0.16f * (float)r.NextDouble();
            _hPh[i] = a * 0.9f + (float)r.NextDouble() * 0.8f;
            _hBright[i] = 0.22f + 0.34f * (float)r.NextDouble();
            _hRho[i] = 1.02f + 0.06f * (float)r.NextDouble();
        }
    }

    private void BuildParticles()
    {
        var r = new Random(_seed ^ 0x7a11);
        for (int i = 0; i < Particles; i++)
        {
            _px[i] = (float)r.NextDouble() * CodeHologramShape.FieldW; _py[i] = (float)r.NextDouble() * CodeHologramShape.FieldH;
            _pv[i] = 6f + 22f * (float)r.NextDouble(); _pph[i] = (float)r.NextDouble() * 6.28f; _psz[i] = 0.5f + (float)r.NextDouble();
        }
    }

    private void UpdateHair(float t)
    {
        float hx = _shape.HeadCx, hy = _shape.HeadCy, rx = _shape.HeadRx, ry = _shape.HeadRy - 8f;
        float calm = ReduceMotion ? 0.35f : 1f;
        float gust = 1f + calm * (0.35f * MathF.Sin(t * 0.7f + 0.5f) + 0.15f * MathF.Sin(t * 1.9f));
        for (int i = 0; i < HairStrands; i++)
        {
            int o = i * (HairSegs + 1), n = _hSegs[i];
            // stage 1: along the outline of the skull from the root to the side
            float a0 = _hRootA[i], a1 = _hTarget[i];
            float px = 0, py = 0, hd = 0;
            for (int k = 0; k <= StageOneSegs; k++)
            {
                float u = k / (float)StageOneSegs, a = a0 + (a1 - a0) * u;
                float rho = _hRho[i] + 0.10f * u * u + 0.012f * MathF.Sin(t * 1.1f + _hPh[i] + k);
                float qx = hx + rx * rho * MathF.Cos(a), qy = hy + ry * rho * MathF.Sin(a);
                _hx[o + k] = qx; _hy[o + k] = qy;
                if (k > 0) hd = MathF.Atan2(qy - py, qx - px);
                px = qx; py = qy;
            }
            if (MathF.Abs(a1 - a0) < 0.05f) hd = a0 < -MathF.PI * 0.5f ? MathF.PI * 0.62f : MathF.PI * 0.38f;
            // stage 2: a chain that turns towards the wind heading, with a travelling wave and gravity at the tips
            float h = hd, w = _hPhiW[i];
            float dh = AngleDiff(h, w);
            for (int k = StageOneSegs + 1; k <= n && k <= HairSegs; k++)
            {
                float f = (k - StageOneSegs) / (float)(n - StageOneSegs + 1);
                float turn = Smooth(0.05f, 0.5f, f);
                float wave = _hAmp[i] * gust * MathF.Sin(k * _hFreq[i] * 3.1f - t * 2.1f * calm + _hPh[i]) * MathF.Pow(f, 1.05f);
                float bend = _hBend[i] * f * f * (w > 1.6f ? -1f : 1f) * (MathF.Abs(w - MathF.PI * 0.5f) < 0.6f ? 0f : 1f);
                float ang = h + dh * turn + wave + bend;
                // S-curve: after the sideways sweep the strand relaxes back towards hanging down
                float down = MathF.PI * 0.5f; float relax = Smooth(0.55f, 1f, f) * 0.55f; ang += AngleDiff(ang, down) * relax * (w > 1.6f ? 0.6f : 0.4f);
                float len = _hLen[i] * (0.85f + 0.3f * f);
                px += MathF.Cos(ang) * len; py += MathF.Sin(ang) * len;
                _hx[o + k] = px; _hy[o + k] = py;
            }
            for (int k = n + 1; k <= HairSegs; k++) { _hx[o + k] = px; _hy[o + k] = py; }
        }
    }

    private static float AngleDiff(float from, float to)
    {
        float d = to - from;
        while (d > MathF.PI) d -= 2 * MathF.PI; while (d < -MathF.PI) d += 2 * MathF.PI;
        return d;
    }

    // ------------------------------------------------------------------------------------------------ splat helpers (serial)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Splat(float x, float y, float r, float g, float b)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        if (xi < 0 || yi < 0 || xi >= _w - 1 || yi >= _h - 1) return;
        float fx = x - xi, fy = y - yi;
        int o = (yi * _w + xi) * 3, o2 = o + _w * 3;
        float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
        _buf[o] += r * w00; _buf[o + 1] += g * w00; _buf[o + 2] += b * w00;
        _buf[o + 3] += r * w10; _buf[o + 4] += g * w10; _buf[o + 5] += b * w10;
        _buf[o2] += r * w01; _buf[o2 + 1] += g * w01; _buf[o2 + 2] += b * w01;
        _buf[o2 + 3] += r * w11; _buf[o2 + 4] += g * w11; _buf[o2 + 5] += b * w11;
    }

    private void Dot(float x, float y, float rad, float r, float g, float b)
    {
        // a soft round dot of radius rad (px) made of 4 bilinear splats
        float q = 0.5f * rad;
        Splat(x - q, y - q, r * 0.25f, g * 0.25f, b * 0.25f); Splat(x + q, y - q, r * 0.25f, g * 0.25f, b * 0.25f);
        Splat(x - q, y + q, r * 0.25f, g * 0.25f, b * 0.25f); Splat(x + q, y + q, r * 0.25f, g * 0.25f, b * 0.25f);
    }

    // ------------------------------------------------------------------------------------------------ render
    public void Render()
    {
        var sw = Stopwatch.StartNew();
        Cam(out _s, out _cx, out _cy, out _shear);
        float t = (float)_t, gt = (float)_gt;
        Clear();
        RainPass(t);
        if (_ref is null) BodyPass(gt, t); else BodyPassRef(gt, t);
        FloorPass(t);
        ParticlePass(t);
        if (_ref is null) HairPass(t); else TipPass(t);
        FacePass(t);
        Bloom();
        Tonemap();
        sw.Stop(); LastFrameMs = sw.Elapsed.TotalMilliseconds;
    }

    private void Clear()
    {
        int n = _w * _h;
        Parallel.For(0, 8, band =>
        {
            int a = n * band / 8, b = n * (band + 1) / 8;
            for (int i = a; i < b; i++) { int o = i * 3; _buf[o] = 0.003f; _buf[o + 1] = 0.007f; _buf[o + 2] = 0.020f; }
        });
    }

    private void DrawRainGlyph(int x0, int y0, int cw, int ch, int glyph, float r, float g, float b)
    {
        int gw = _atlas.CellW, gh = _atlas.CellH, gb = glyph * gw * gh;
        for (int py = 0; py < ch - 1; py++)
        {
            int y = y0 + py; if (y < 0 || y >= _h) continue;
            int gy = Math.Min(gh - 1, (int)((py + 0.5f) / (ch - 1) * gh));
            for (int px = 0; px < cw - 1; px++)
            {
                int x = x0 + px; if (x >= _w) break;
                int gx = Math.Min(gw - 1, (int)((px + 0.5f) / (cw - 1) * gw));
                float a = _atlas.Alpha[gb + gy * gw + gx] * (1f / 255f);
                if (a <= 0.02f) continue;
                int o = (y * _w + x) * 3; _buf[o] += r * a; _buf[o + 1] += g * a; _buf[o + 2] += b * a;
            }
        }
    }

    private void RainPass(float t)
    {
        float calm = ReduceMotion ? 0.3f : 1f;
        if (Face.Presence == PortraitPresence.Stopped) calm = 0f;
        float tt = (float)_gt * calm / MathF.Max(0.0001f, ReduceMotion ? 0.35f : 1f);
        if (calm == 0f) tt = 0f;
        int cw = _rainColW; float rh = _rainRowH;
        Parallel.For(0, _rainCols, c =>
        {
            for (int j = 0; j < 2; j++)
            {
                int di = c * 2 + j, len = _rainLen[di];
                float period = _h + (len + 6) * rh + (j == 0 ? 0.35f : 0.8f) * _h;
                float head = (tt * _rainSpeed[di] + _rainOff[di]) % period - len * rh;
                int headCell = (int)MathF.Floor(head / rh);
                for (int i = 0; i < len; i++)
                {
                    float y = head - i * rh;
                    if (y > _h || y < -rh) continue;
                    float br = (i == 0 ? 1.0f : 0.75f * MathF.Pow(1f - i / (float)len, 1.7f)) * _rainBright[di] * 0.46f;
                    uint h = Hash((uint)(c * 2 + j + headCell * 131 - i * 17), (uint)(tt * 2.2f + i * 0.37f) + 5u);
                    int gl = (int)(h % (uint)_atlas.Count);
                    float white = i == 0 ? 0.55f : 0f;
                    DrawRainGlyph(c * cw, (int)y, cw, (int)rh, gl, br * (0.10f + white), br * (0.52f + white * 0.5f), br * (0.86f + white * 0.1f));
                }
            }
        });
    }

    private void BodyPass(float gt, float t)
    {
        var field = _shape.Field; const int FW = CodeHologramShape.FieldW, FH = CodeHologramShape.FieldH, C = CodeHologramShape.Channels;
        var atlas = _atlas.Alpha; int gw = _atlas.CellW, gh = _atlas.CellH, gcount = _atlas.Count, gsz = gw * gh;
        float s = _s, cx = _cx, cy = _cy, shear = _shear, floorY = _shape.FloorY, hcx = _shape.HeadCx;
        int W = _w, H = _h; float halfW = W * 0.5f, halfH = H * 0.5f;
        float gain = _gain * (1f + 0.55f * _lvl), lvl = _lvl;
        float scanV = _shape.TopY + Frac(t * 0.16f) * (floorY - _shape.TopY);
        float invCW = 1f / CellW, invCH = 1f / CellH;
        var spd = _colSpd; var cph = _colPhase; var crt = _colRate;
        float ripple = Frac(t * 0.9f) * 1000f;
        Parallel.For(0, H, y =>
        {
            float v = cy + (y - halfH) / s;
            if (v < 0 || v >= FH - 1) return;
            float shearOff = shear * (floorY - v);
            float scanGain = MathF.Exp(-MathF.Pow((v - scanV) / 26f, 2f)) * 0.55f;
            float rip = lvl > 0.05f ? MathF.Exp(-MathF.Pow((v - (_shape.HeadCy + ripple)) / 38f, 2f)) * lvl * 0.9f : 0f;
            int vi = (int)v; float ty = v - vi;
            int rowOff = (y * W) * 3;
            float cvBase = v * invCH;
            for (int x = 0; x < W; x++)
            {
                float u = cx + (x - halfW) / s + shearOff;
                if (u < 0 || u >= FW - 1) continue;
                int ui = (int)u; float tx = u - ui;
                int o00 = (vi * FW + ui) * C, o01 = o00 + C, o10 = o00 + FW * C, o11 = o10 + C;
                float w00 = (1 - tx) * (1 - ty), w01 = tx * (1 - ty), w10 = (1 - tx) * ty, w11 = tx * ty;
                float a = (field[o00] * w00 + field[o01] * w01 + field[o10] * w10 + field[o11] * w11) * (1f / 255f);
                float glw = (field[o00 + 3] * w00 + field[o01 + 3] * w01 + field[o10 + 3] * w10 + field[o11 + 3] * w11) * (1f / 255f);
                int bo = rowOff + x * 3;
                if (a < 0.004f)
                {
                    if (glw < 0.01f) continue;
                    float g0 = glw * 0.30f * gain;
                    _buf[bo] += g0 * 0.10f; _buf[bo + 1] += g0 * 0.42f; _buf[bo + 2] += g0 * 0.95f;
                    continue;
                }
                float rim = (field[o00 + 1] * w00 + field[o01 + 1] * w01 + field[o10 + 1] * w10 + field[o11 + 1] * w11) * (1f / 255f);
                float shade = (field[o00 + 2] * w00 + field[o01 + 2] * w01 + field[o10 + 2] * w10 + field[o11 + 2] * w11) * (1f / 255f);
                float fm = (field[o00 + 4] * w00 + field[o01 + 4] * w01 + field[o10 + 4] * w10 + field[o11 + 4] * w11) * (1f / 255f);

                // glyph grid (figure space) with columns that scroll downwards at their own speed
                float cu = u * invCW; int col = (int)cu; float fx = cu - col;
                float cv = cvBase - spd[col] * gt; float rowF = MathF.Floor(cv); int row = (int)rowF; float fy = cv - rowF;
                uint hh = Hash((uint)col * 977u + (uint)(row & 0xFFFF), 91u);
                float h1 = (hh & 0xFFFF) * (1f / 65535f), h2 = ((hh >> 16) & 0xFF) * (1f / 255f);
                float occ = (0.55f + 0.80f * shade) * (1f - 0.92f * fm);
                float glyphLight = 0f, hueMix = 0f;
                if (h1 < occ)
                {
                    uint gh2 = h2 < 0.33f ? Hash(hh, (uint)(gt * 2.0f + h1 * 40f)) : hh;
                    int gi = (int)((gh2 >> 8) % (uint)gcount);
                    float gx = fx * (gw - 1.001f), gy = fy * (gh - 1.001f);
                    int gxi = (int)gx, gyi = (int)gy; float gtx = gx - gxi, gty = gy - gyi;
                    int ga = gi * gsz + gyi * gw + gxi;
                    float al = ((atlas[ga] * (1 - gtx) + atlas[ga + 1] * gtx) * (1 - gty) + (atlas[ga + gw] * (1 - gtx) + atlas[ga + gw + 1] * gtx) * gty) * (1f / 255f);
                    float wave = Frac(row * 0.061f + cph[col] + gt * crt[col]);
                    float bright = 0.20f + 0.80f * MathF.Pow(1f - wave, 3f);
                    float flick = 0.82f + 0.18f * MathF.Sin(gt * (5f + h2 * 6f) + h1 * 40f);
                    glyphLight = al * bright * flick * (0.55f + 0.75f * shade);
                    hueMix = h2;
                }
                float fill = (0.030f + 0.095f * shade) * (1f + 0.7f * fm);
                float boost = gain * (1f + scanGain + rip);
                float rimv = rim * (0.80f + 0.55f * shade) * 1.25f;
                // colours: fill blue, glyph cyan (a few violet / green), rim cyan-white
                float gR = 0.22f, gG = 0.92f, gB = 1.0f;
                if (hueMix > 0.88f) { gR = 0.22f; gG = 0.45f; gB = 1.0f; } else if (hueMix > 0.82f) { gR = 0.30f; gG = 1.0f; gB = 0.78f; }
                float gl = glyphLight * 1.25f * boost;
                float r = fill * 0.10f * boost + gl * gR + rimv * 0.40f * boost;
                float g = fill * 0.40f * boost + gl * gG + rimv * 0.88f * boost;
                float b = fill * 0.98f * boost + gl * gB + rimv * 1.0f * boost;
                // outer glow where the edge is soft
                float og = (1f - a) * glw * 0.30f * boost;
                _buf[bo] += r * a + og * 0.10f; _buf[bo + 1] += g * a + og * 0.42f; _buf[bo + 2] += b * a + og * 0.95f;
            }
        });
    }


    // ------------------------------------------------------------------------------------------------ reference-guided body and hair
    private static void HairDisp(float ru, float rv, float amp, float tw, float gust, out float dx, out float dy)
    {
        dx = amp * gust * (9f * MathF.Sin(rv * 0.040f + ru * 0.012f - tw * 1.8f) + 3f * MathF.Sin(rv * 0.11f - tw * 3.0f + ru * 0.02f));
        dy = amp * gust * 5f * MathF.Sin(ru * 0.05f - tw * 1.4f);
    }

    private void BodyPassRef(float gt, float t)
    {
        var rf = _ref!;
        var field = _shape.Field; const int FW = CodeHologramShape.FieldW, FH = CodeHologramShape.FieldH, C = CodeHologramShape.Channels;
        var atlas = _atlas.Alpha; int gw = _atlas.CellW, gh = _atlas.CellH, gcount = _atlas.Count, gsz = gw * gh;
        float s = _s, cx = _cx, cy = _cy, shear = _shear, floorY = _shape.FloorY;
        int W = _w, H = _h; float halfW = W * 0.5f, halfH = H * 0.5f;
        float calm = ReduceMotion ? 0.35f : 1f;
        float gain = _gain * (1f + 0.45f * _lvl), lvl = _lvl;
        float scanV = _shape.TopY + Frac(t * 0.16f) * (floorY - _shape.TopY);
        float invCW = 1f / CellW, invCH = 1f / CellH;
        var spd = _colSpd; var cph = _colPhase; var crt = _colRate;
        float k = rf.K, offX = rf.OffX, offY = rf.OffY, invK = 1f / k; int rw = rf.W, rh = rf.H;
        var body = rf.Body; var hair = rf.Hair; var amp = rf.Amp; var prof = rf.Profile;
        float tw = (float)_gt * calm / (ReduceMotion ? 0.35f : 1f) * 0.9f;
        float gust = 1f + calm * (0.30f * MathF.Sin(t * 0.7f + 0.5f) + 0.12f * MathF.Sin(t * 1.9f));
        float breathe = 1.6f * MathF.Sin(t * 1.5f) * calm;
        float exL = prof.EyeL[0], eyL = prof.EyeL[1], exR = prof.EyeR[0], eyR = prof.EyeR[1], er = prof.EyeRadius, er2 = 2f * (0.75f * er) * (0.75f * er);
        float mx = prof.Mouth[0], my = prof.Mouth[1], mhw = prof.Mouth[2];
        var (skR, skG, skB) = rf.Skin;
        float blink = _blink, pulse = 0.5f + 0.5f * MathF.Sin(t * 2.1f);
        float eyeLift = (Face.Presence == PortraitPresence.Listening ? 0.45f : 0.25f) * pulse + 0.4f * _lvl;
        float tr = _tr, tg = _tg, tb = _tb;
        int hx0 = rf.HairX0, hx1 = rf.HairX1, hy0 = rf.HairY0, hy1 = rf.HairY1;
        Parallel.For(0, H, y =>
        {
            float v = cy + (y - halfH) / s;
            if (v < 0 || v >= FH - 1) return;
            float shearOff = shear * (floorY - v);
            float scanGain = MathF.Exp(-MathF.Pow((v - scanV) / 26f, 2f)) * 0.45f;
            float rip = lvl > 0.05f ? MathF.Exp(-MathF.Pow((v - (_shape.HeadCy + Frac(t * 0.9f) * 1000f)) / 38f, 2f)) * lvl * 0.6f : 0f;
            int vi = (int)v; float ty = v - vi;
            int rowOff = y * W * 3;
            float cvBase = v * invCH;
            for (int x = 0; x < W; x++)
            {
                float u = cx + (x - halfW) / s + shearOff;
                if (u < 0 || u >= FW - 1) continue;
                int ui = (int)u; float tx = u - ui;
                int o00 = (vi * FW + ui) * C, o01 = o00 + C, o10 = o00 + FW * C, o11 = o10 + C;
                float w00 = (1 - tx) * (1 - ty), w01 = tx * (1 - ty), w10 = (1 - tx) * ty, w11 = tx * ty;
                float a = (field[o00] * w00 + field[o01] * w01 + field[o10] * w10 + field[o11] * w11) * (1f / 255f);
                float glw = (field[o00 + 3] * w00 + field[o01 + 3] * w01 + field[o10 + 3] * w10 + field[o11 + 3] * w11) * (1f / 255f);
                float ru = (u - offX) * invK - 0.5f, rv = (v - offY) * invK - 0.5f;
                rv -= breathe * MathF.Exp(-MathF.Pow((rv - 190f) / 110f, 2f)) * (1f - MathF.Exp(-MathF.Pow((rv - 600f) / 160f, 2f)));
                float cr = 0, cg = 0, cb = 0;
                if (ru >= 0 && rv >= 0 && ru < rw - 1 && rv < rh - 1)
                {
                    int rx = (int)ru, ry = (int)rv; float fx = ru - rx, fy = rv - ry;
                    int i00 = (ry * rw + rx) * 3, i01 = i00 + 3, i10 = i00 + rw * 3, i11 = i10 + 3;
                    float b00 = (1 - fx) * (1 - fy), b01 = fx * (1 - fy), b10 = (1 - fx) * fy, b11 = fx * fy;
                    cr = body[i00] * b00 + body[i01] * b01 + body[i10] * b10 + body[i11] * b11;
                    cg = body[i00 + 1] * b00 + body[i01 + 1] * b01 + body[i10 + 1] * b10 + body[i11 + 1] * b11;
                    cb = body[i00 + 2] * b00 + body[i01 + 2] * b01 + body[i10 + 2] * b10 + body[i11 + 2] * b11;
                    if (rx >= hx0 && rx <= hx1 && ry >= hy0 && ry <= hy1)
                    {
                        float am = amp[ry * rw + rx];
                        HairDisp(ru, rv, am, tw, gust, out float ddx, out float ddy);
                        float hu = Math.Clamp(ru - ddx, 0f, rw - 1.01f), hv = Math.Clamp(rv - ddy, 0f, rh - 1.01f);
                        int hx = (int)hu, hy = (int)hv; float gx = hu - hx, gy = hv - hy;
                        int j00 = (hy * rw + hx) * 3, j01 = j00 + 3, j10 = j00 + rw * 3, j11 = j10 + 3;
                        float c00 = (1 - gx) * (1 - gy), c01 = gx * (1 - gy), c10 = (1 - gx) * gy, c11 = gx * gy;
                        float sh = 1.25f + 0.28f * MathF.Sin(hv * 0.2f - tw * 3f + hu * 0.05f) * am + 0.14f * am;
                        cr += (hair[j00] * c00 + hair[j01] * c01 + hair[j10] * c10 + hair[j11] * c11) * sh;
                        cg += (hair[j00 + 1] * c00 + hair[j01 + 1] * c01 + hair[j10 + 1] * c10 + hair[j11 + 1] * c11) * sh;
                        cb += (hair[j00 + 2] * c00 + hair[j01 + 2] * c01 + hair[j10 + 2] * c10 + hair[j11 + 2] * c11) * sh;
                    }
                }
                int bo = rowOff + x * 3;
                if (cr + cg + cb < 0.004f && a < 0.004f)
                {
                    if (glw < 0.01f) continue;
                    float g0 = glw * 0.20f * gain;
                    _buf[bo] += g0 * 0.10f; _buf[bo + 1] += g0 * 0.42f; _buf[bo + 2] += g0 * 0.95f;
                    continue;
                }
                // eyes pulse and blink, the static smile is blended away (the animated mouth is drawn by the face pass)
                float d1 = (ru - exL) * (ru - exL) + (rv - eyL) * (rv - eyL), d2 = (ru - exR) * (ru - exR) + (rv - eyR) * (rv - eyR);
                float eyeW = MathF.Min(1f, MathF.Exp(-d1 / er2) + MathF.Exp(-d2 / er2));
                if (eyeW > 0.01f)
                {
                    float bl = blink * eyeW;
                    cr += (skR * 0.7f - cr) * bl * 0.95f; cg += (skG * 0.7f - cg) * bl * 0.95f; cb += (skB * 0.7f - cb) * bl * 0.95f;
                    float lift = 1f + eyeLift * eyeW * (1f - blink);
                    cr *= lift; cg *= lift; cb *= lift;
                }
                float qm = ((ru - mx) / (mhw * 1.30f)) * ((ru - mx) / (mhw * 1.30f)) + ((rv - my) / (mhw * 0.62f)) * ((rv - my) / (mhw * 0.62f));
                if (qm < 1f)
                {
                    float mwt = (1f - Smooth(0.45f, 1f, qm)) * 0.97f;
                    cr += (skR - cr) * mwt; cg += (skG - cg) * mwt; cb += (skB - cb) * mwt;
                }
                float L = 0.30f * cr + 0.59f * cg + 0.11f * cb;
                // speckle shimmer on the lit pixels
                if (L > 0.30f)
                {
                    uint sh = Hash((uint)((int)ru) * 733u + (uint)((int)rv), 313u);
                    float hh = (sh & 0xFFFF) * (1f / 65535f);
                    float flick = 0.5f + 0.5f * MathF.Sin(gt * (2.5f + 5f * hh) + hh * 37f);
                    float m = 1f + (0.62f * flick - 0.31f) * Smooth(0.30f, 0.62f, L); cr *= m; cg *= m; cb *= m;
                }
                float boost = gain * (1f + scanGain + rip);
                float r = cr * tr * boost, g = cg * tg * boost, b = cb * tb * boost;
                // fine code glyphs over the lit parts (they keep the close-up crisp)
                if (a > 0.1f)
                {
                    float cu = u * invCW; int col = (int)cu; float fx = cu - col;
                    float cv = cvBase - spd[col] * gt; float rowF = MathF.Floor(cv); int row = (int)rowF; float fy = cv - rowF;
                    uint hh = Hash((uint)col * 977u + (uint)(row & 0xFFFF), 91u);
                    float h1 = (hh & 0xFFFF) * (1f / 65535f);
                    float fm = (field[o00 + 4] * w00 + field[o01 + 4] * w01 + field[o10 + 4] * w10 + field[o11 + 4] * w11) * (1f / 255f);
                    float occ = Math.Clamp((L - 0.10f) * 0.9f, 0f, 0.5f) * (1f - 0.95f * fm);
                    if (h1 < occ)
                    {
                        int gi = (int)(((hh >> 8) ^ (uint)(gt * 1.6f + h1 * 30f)) % (uint)gcount);
                        float gx = fx * (gw - 1.001f), gy = fy * (gh - 1.001f);
                        int gxi = (int)gx, gyi = (int)gy; float gtx = gx - gxi, gty = gy - gyi;
                        int ga = gi * gsz + gyi * gw + gxi;
                        float al = ((atlas[ga] * (1 - gtx) + atlas[ga + 1] * gtx) * (1 - gty) + (atlas[ga + gw] * (1 - gtx) + atlas[ga + gw + 1] * gtx) * gty) * (1f / 255f);
                        float wave = Frac(row * 0.061f + cph[col] + gt * crt[col]);
                        float gl = al * (0.25f + 0.75f * MathF.Pow(1f - wave, 3f)) * (0.35f + 0.8f * L) * 0.85f * boost;
                        r += gl * 0.22f; g += gl * 0.85f; b += gl * 1.0f;
                    }
                }
                float rim = (field[o00 + 1] * w00 + field[o01 + 1] * w01 + field[o10 + 1] * w10 + field[o11 + 1] * w11) * (1f / 255f);
                float rimv = rim * 0.20f * boost;
                float og = (1f - a) * glw * 0.22f * boost;
                _buf[bo] += r + rimv * 0.40f * a + og * 0.10f; _buf[bo + 1] += g + rimv * 0.88f * a + og * 0.42f; _buf[bo + 2] += b + rimv * 1.0f * a + og * 0.95f;
            }
        });
    }

    /// <summary>Luminous particles that drift off the hair tips (the strands themselves are the picture, waved by the displacement).</summary>
    private void TipPass(float t)
    {
        var rf = _ref!; float calm = ReduceMotion ? 0.35f : 1f; float tw = (float)_gt * 0.9f;
        float gust = 1f + calm * (0.30f * MathF.Sin(t * 0.7f + 0.5f) + 0.12f * MathF.Sin(t * 1.9f));
        float gain = _gain * (1f + 0.25f * _lvl);
        for (int i = 0; i < rf.TipX.Length; i++)
        {
            float am = rf.TipAmp[i];
            HairDisp(rf.TipX[i], rf.TipY[i], am, tw, gust, out float dx, out float dy);
            float ph = i * 1.7f, drift = 6f * am * MathF.Sin(t * 0.9f * calm + ph);
            float px = rf.OffX + (rf.TipX[i] + dx - drift * 0.6f) * rf.K, py = rf.OffY + (rf.TipY[i] + dy + drift) * rf.K;
            ToScreen(px, py, out float x, out float y);
            float tws = 0.35f + 0.65f * (0.5f + 0.5f * MathF.Sin(t * (1.6f + (i % 5) * 0.5f) + ph));
            float k = 0.55f * rf.TipLight[i] * tws * gain;
            Dot(x, y, 1.8f, k * 0.45f, k * 0.6f, k * 1.2f);
        }
    }

    private void FloorPass(float t)
    {
        float fy = _shape.FloorY - 6f, fx = _shape.BodyCx;
        ToScreen(fx - 230f, fy - 44f, out float x0, out float y0); ToScreen(fx + 230f, fy + 44f, out float x1, out float y1);
        int xa = Math.Max(0, (int)x0), xb = Math.Min(_w - 1, (int)x1 + 1), ya = Math.Max(0, (int)y0), yb = Math.Min(_h - 1, (int)y1 + 1);
        float pulse = 0.85f + 0.15f * MathF.Sin(t * 1.6f);
        float ring1 = 0.40f + 0.12f * Frac(t * 0.35f), ring2 = 0.75f + 0.12f * Frac(t * 0.35f + 0.5f);
        float stop = Face.Presence == PortraitPresence.Stopped ? 0.3f : 1f;
        for (int y = ya; y <= yb; y++)
            for (int x = xa; x <= xb; x++)
            {
                float u = _cx + (x - _w * 0.5f) / _s, v = _cy + (y - _h * 0.5f) / _s;
                float qx = (u - fx) / 190f, qy = (v - fy) / 30f;
                float q = qx * qx + qy * qy; if (q > 3.2f) continue;
                float rn = MathF.Sqrt(q);
                float glow = MathF.Exp(-q * 3.2f) * 0.34f * pulse;
                float rg = MathF.Exp(-MathF.Pow((rn - ring1) / 0.030f, 2f)) * 0.45f * (1f - (ring1 - 0.4f) * 5f) + MathF.Exp(-MathF.Pow((rn - ring2) / 0.026f, 2f)) * 0.33f * (1f - (ring2 - 0.75f) * 5f);
                float edge = MathF.Exp(-MathF.Pow((rn - 1.0f) / 0.04f, 2f)) * 0.10f;
                float k = (glow + rg + edge) * stop; if (k <= 0.002f) continue;
                int o = (y * _w + x) * 3; _buf[o] += k * 0.12f; _buf[o + 1] += k * 0.55f; _buf[o + 2] += k * 1.0f;
            }
    }

    private void ParticlePass(float t)
    {
        float calm = ReduceMotion ? 0.3f : 1f;
        if (Face.Presence == PortraitPresence.Stopped) calm = 0f;
        for (int i = 0; i < Particles; i++)
        {
            float py = ((_py[i] - _pv[i] * t * calm) % CodeHologramShape.FieldH + CodeHologramShape.FieldH) % CodeHologramShape.FieldH;
            float px = _px[i] + 14f * MathF.Sin(t * 0.4f * calm + _pph[i]);
            ToScreen(px, py, out float x, out float y);
            float tw = 0.35f + 0.65f * (0.5f + 0.5f * MathF.Sin(t * (1.4f + _psz[i] * 1.6f) + _pph[i]));
            float k = 0.34f * tw * _psz[i];
            if (_psz[i] > 1.2f) Dot(x, y, 1.6f, k * 0.35f, k * 0.8f, k * 1.2f); else Splat(x, y, k * 0.3f, k * 0.8f, k * 1.1f);
        }
    }

    private void HairPass(float t)
    {
        UpdateHair(t);
        float gain = _gain * (1f + 0.25f * _lvl);
        for (int i = 0; i < HairStrands; i++)
        {
            int o = i * (HairSegs + 1), n = Math.Min(_hSegs[i], HairSegs);
            ToScreen(_hx[o], _hy[o], out float x0, out float y0);
            float bi = _hBright[i] * gain;
            for (int k = 1; k <= n; k++)
            {
                ToScreen(_hx[o + k], _hy[o + k], out float x1, out float y1);
                float f = k / (float)n;
                // colour: cyan at the root to violet at the tip; brighter on the head, fading toward the end
                float cr = 0.12f + 0.60f * f, cg = 0.62f - 0.30f * f, cb = 1.0f;
                float br = bi * (0.10f + 1.0f * Smooth(0.05f, 0.5f, f)) * (1f - 0.45f * f * f);
                float dx = x1 - x0, dy = y1 - y0; float len = MathF.Sqrt(dx * dx + dy * dy);
                int steps = Math.Max(1, (int)(len / 0.8f));
                float inv = 1f / steps, wgt = br * MathF.Min(1f, 0.8f / MathF.Max(0.6f, len)) * 1.0f;
                float kk = br * 0.55f * MathF.Max(0.6f, MathF.Min(1.6f, len / (steps * 0.8f + 0.001f)));
                for (int q = 0; q < steps; q++)
                {
                    float p = (q + 0.5f) * inv;
                    Splat(x0 + dx * p, y0 + dy * p, cr * kk, cg * kk, cb * kk);
                }
                if (k > n * 0.55f)
                {
                    uint h = Hash((uint)(i * 64 + k), (uint)(t * 3f) + 3u);
                    if ((h & 7) < 3)
                    {
                        float tw = 0.5f + 0.5f * MathF.Sin(t * 4f + i + k * 1.7f);
                        float sp = (0.35f + 0.65f * f) * tw * 0.95f * gain;
                        Dot(x1, y1, 1.8f, sp * 0.6f, sp * 0.8f, sp * 1.2f);
                    }
                }
                x0 = x1; y0 = y1;
            }
            // two free particles beyond the tip
            for (int j = 1; j <= 2; j++)
            {
                uint h = Hash((uint)i, (uint)j + 900u);
                float ph = H01(h) * 6.28f, fl = 0.35f + 0.65f * (0.5f + 0.5f * MathF.Sin(t * 2.2f + ph));
                float ex = _hx[o + n] - _hx[o + Math.Max(0, n - 2)], ey = _hy[o + n] - _hy[o + Math.Max(0, n - 2)];
                float el = MathF.Sqrt(ex * ex + ey * ey) + 0.001f; ex /= el; ey /= el;
                float dist = 8f + j * 12f + 6f * MathF.Sin(t * 1.3f + ph);
                ToScreen(_hx[o + n] + ex * dist + 4f * MathF.Sin(ph), _hy[o + n] + ey * dist + 4f * MathF.Cos(ph), out float px, out float py);
                float k = 0.55f * fl * gain;
                Splat(px, py, k * 0.55f, k * 0.45f, k * 1.2f);
            }
        }
    }

    private void FacePass(float t)
    {
        float hx = _shape.HeadCx, hy = _shape.HeadCy, rx = _shape.HeadRx, ry = _shape.HeadRy;
        float eyeY = _shape.EyeY, eyeDx = _shape.EyeDx, browY = hy - 0.33f * ry, noseY = hy + 0.30f * ry, mouthY = _shape.MouthCy, mcx = _shape.MouthCx;
        float mhw0 = _shape.MouthHw, gMax = 0.42f * ry;
        bool refMode = _ref is not null;   // the picture already has eyes, brows and nose: only the mouth is drawn on top
        ToScreen(hx - rx * 1.15f, hy - ry * 0.80f, out float sx0, out float sy0); ToScreen(hx + rx * 1.15f, hy + ry * 1.05f, out float sx1, out float sy1);
        int xa = Math.Max(0, (int)sx0), xb = Math.Min(_w - 1, (int)sx1 + 1), ya = Math.Max(0, (int)sy0), yb = Math.Min(_h - 1, (int)sy1 + 1);
        float s = _s;
        float pres = Face.Presence == PortraitPresence.Stopped ? 0.3f : 1f;
        float pulse = 0.88f + 0.12f * MathF.Sin(t * 2.1f);
        float eyeI = pulse * pres * (Face.Presence == PortraitPresence.Listening ? 1.25f : 1f) * (1f + 0.35f * _lvl);
        float blink = _blink;
        float gx = _gx * 2.4f, gy = _gy * 1.5f;
        float open = _mouth.Open, wide = _mouth.Wide, round = _mouth.Round;
        float hw = mhw0 * (1f + 0.30f * wide - 0.34f * round);
        float gap = open * gMax * (1f + 0.40f * round - 0.10f * wide);
        float smileDepth = 1.5f + 4.2f * _smile;
        float lw = MathF.Max(1.4f, 1.3f / s);
        float lipI = 1.7f * pres;
        float ryE = 5.2f * (1f - 0.93f * blink) + 0.35f, rxE = 8.8f;
        for (int y = ya; y <= yb; y++)
        {
            float v = _cy + (y - _h * 0.5f) / s;
            float shearOff = _shear * (_shape.FloorY - v);
            for (int x = xa; x <= xb; x++)
            {
                float u = _cx + (x - _w * 0.5f) / s + shearOff;
                float r = 0, g = 0, b = 0;
                float du = u - hx;
                // eyes
                if (!refMode)
                for (int side = -1; side <= 1; side += 2)
                {
                    float ex = hx + side * eyeDx + gx, ey = eyeY + gy;
                    float qx = (u - ex) / rxE, qy = (v - ey) / ryE;
                    float q = qx * qx + qy * qy;
                    if (q < 14f)
                    {
                        float lens = 1f - Smooth(0.55f, 1.0f, q);
                        float halo = MathF.Exp(-q * 0.20f) * 0.34f * (1f - 0.6f * blink);
                        float li = lens * 2.6f * (1f - 0.80f * blink) * eyeI;
                        r += li * 0.80f + halo * 0.10f * eyeI; g += li * 1.0f + halo * 0.70f * eyeI; b += li * 1.05f + halo * 1.0f * eyeI;
                    }
                    // brow
                    float bx = (u - (hx + side * eyeDx * 1.05f)) / (rx * 0.36f);
                    if (MathF.Abs(bx) < 1f)
                    {
                        float by = browY - 4.5f * (1f - bx * bx) + 2.2f * bx * side * 0.0f - 2.0f * _lvl * MathF.Max(0f, MathF.Sin(t * 5f));
                        float db = (v - by) / 1.5f, fade = 1f - Smooth(0.55f, 1f, MathF.Abs(bx));
                        float k = MathF.Exp(-db * db) * 0.34f * fade * pres;
                        r += k * 0.15f; g += k * 0.7f; b += k;
                    }
                }
                // nose bridge and tip, cheeks
                if (!refMode)
                {
                    float nb = MathF.Exp(-MathF.Pow(du / 2.6f, 2f)) * Smooth(eyeY + 4f, eyeY + 12f, v) * (1f - Smooth(noseY - 4f, noseY + 2f, v)) * 0.10f;
                    float nt = MathF.Exp(-(du * du + (v - noseY) * (v - noseY)) / 12f) * 0.20f;
                    float nn = MathF.Exp(-(MathF.Pow((MathF.Abs(du) - 5f) / 2.2f, 2f) + MathF.Pow((v - noseY - 2f) / 2.0f, 2f))) * 0.16f;
                    float ch = MathF.Exp(-(MathF.Pow((MathF.Abs(du) - 0.55f * rx) / 12f, 2f) + MathF.Pow((v - (hy + 0.18f * ry)) / 9f, 2f))) * 0.12f;
                    float k = (nb + nt + nn + ch) * pres;
                    r += k * 0.20f; g += k * 0.80f; b += k * 1.0f;
                }
                // mouth
                float xn = (u - mcx) / hw;
                if (MathF.Abs(xn) < 1.2f)
                {
                    float shape = MathF.Max(0f, 1f - xn * xn);
                    float yLine = mouthY + smileDepth * shape;
                    float gs = gap * MathF.Pow(shape, 0.75f);
                    float upper = yLine - 0.18f * gs, lower = yLine + 0.82f * gs;
                    float dU = v - upper, dL = v - lower;
                    float ef = 1f - Smooth(0.82f, 1.12f, MathF.Abs(xn));
                    float lineU = MathF.Exp(-MathF.Pow(dU / lw, 2f)), lineL = MathF.Exp(-MathF.Pow(dL / lw, 2f));
                    float lines = (lineU + lineL * Smooth(0.2f, 1.2f, gs)) * ef * lipI;
                    float corner = MathF.Exp(-(MathF.Pow((MathF.Abs(xn) - 0.98f) / 0.10f, 2f) + MathF.Pow((v - (mouthY + 0.0f)) / 2.6f, 2f))) * 0.7f * pres;
                    float ap = 0f, white = 0f;
                    if (gs > 0.25f)
                    {
                        ap = Smooth(-0.9f, 0.9f, dU) * Smooth(0.9f, -0.9f, dL) * ef * Smooth(0.25f, 1.6f, gs);
                        float depth = Math.Clamp(dU / MathF.Max(0.001f, lower - upper), 0f, 1f);
                        white = 1f - Smooth(0.0f, 0.42f, depth);           // the upper teeth: brightest, white
                    }
                    float aR = 0.35f + 0.55f * white, aG = 0.80f + 0.18f * white, aB = 1.0f;
                    float ai = ap * 2.6f * pres;
                    r += lines * 0.80f + corner * 0.5f + ai * aR * (0.55f + 0.65f * white); g += lines * 1.0f + corner * 0.9f + ai * aG * (0.55f + 0.65f * white); b += lines * 1.05f + corner * 1.0f + ai * aB * (0.62f + 0.40f * white);
                }
                if (r + g + b > 0f)
                {
                    int o = (y * _w + x) * 3; _buf[o] += r; _buf[o + 1] += g; _buf[o + 2] += b;
                }
            }
        }
        float mw = hw * 1.25f;
        ToScreen(mcx - mw, mouthY - gMax * 0.7f, out float mx0, out float my0); ToScreen(mcx + mw, mouthY + smileDepth + gMax * 1.2f, out float mx1, out float my1);
        MouthRect = ((int)MathF.Floor(mx0), (int)MathF.Floor(my0), (int)MathF.Ceiling(mx1), (int)MathF.Ceiling(my1));
        ToScreen(_shape.HeadCx - eyeDx - rxE * 1.6f, eyeY - 10f, out float ex0, out float ey0); ToScreen(_shape.HeadCx + eyeDx + rxE * 1.6f, eyeY + 10f, out float ex1, out float ey1);
        EyesRect = ((int)MathF.Floor(ex0), (int)MathF.Floor(ey0), (int)MathF.Ceiling(ex1), (int)MathF.Ceiling(ey1));
    }

    private void Bloom()
    {
        int W = _w, H = _h, qw = _qw, qh = _qh;
        Parallel.For(0, qh, qy =>
        {
            for (int qx = 0; qx < qw; qx++)
            {
                float r = 0, g = 0, b = 0; int n = 0;
                for (int dy = 0; dy < 4; dy++)
                {
                    int y = qy * 4 + dy; if (y >= H) break;
                    for (int dx = 0; dx < 4; dx++)
                    {
                        int x = qx * 4 + dx; if (x >= W) break;
                        int o = (y * W + x) * 3; r += _buf[o]; g += _buf[o + 1]; b += _buf[o + 2]; n++;
                    }
                }
                float inv = n > 0 ? 1f / n : 0f; int q = (qy * qw + qx) * 3;
                _q1[q] = MathF.Max(0f, r * inv - 0.07f); _q1[q + 1] = MathF.Max(0f, g * inv - 0.07f); _q1[q + 2] = MathF.Max(0f, b * inv - 0.07f);
            }
        });
        for (int pass = 0; pass < 2; pass++)
        {
            Parallel.For(0, qh, qy =>
            {
                for (int qx = 0; qx < qw; qx++)
                    for (int c = 0; c < 3; c++)
                    {
                        float acc = 0; int n = 0;
                        for (int d = -3; d <= 3; d++) { int xx = qx + d; if (xx < 0 || xx >= qw) continue; acc += _q1[(qy * qw + xx) * 3 + c]; n++; }
                        _q2[(qy * qw + qx) * 3 + c] = acc / n;
                    }
            });
            Parallel.For(0, qh, qy =>
            {
                for (int qx = 0; qx < qw; qx++)
                    for (int c = 0; c < 3; c++)
                    {
                        float acc = 0; int n = 0;
                        for (int d = -3; d <= 3; d++) { int yy = qy + d; if (yy < 0 || yy >= qh) continue; acc += _q2[(yy * qw + qx) * 3 + c]; n++; }
                        _q1[(qy * qw + qx) * 3 + c] = acc / n;
                    }
            });
        }
    }

    private void Tonemap()
    {
        int W = _w, H = _h, qw = _qw, qh = _qh;
        float bg = 0.95f + 0.35f * _lvl;
        var tone = _tone;
        Parallel.For(0, H, y =>
        {
            float qyf = (y - 1.5f) * 0.25f; int qy0 = Math.Clamp((int)MathF.Floor(qyf), 0, qh - 1), qy1 = Math.Min(qy0 + 1, qh - 1); float ty = Math.Clamp(qyf - qy0, 0f, 1f);
            for (int x = 0; x < W; x++)
            {
                float qxf = (x - 1.5f) * 0.25f; int qx0 = Math.Clamp((int)MathF.Floor(qxf), 0, qw - 1), qx1 = Math.Min(qx0 + 1, qw - 1); float tx = Math.Clamp(qxf - qx0, 0f, 1f);
                int i00 = (qy0 * qw + qx0) * 3, i01 = (qy0 * qw + qx1) * 3, i10 = (qy1 * qw + qx0) * 3, i11 = (qy1 * qw + qx1) * 3;
                float w00 = (1 - tx) * (1 - ty), w01 = tx * (1 - ty), w10 = (1 - tx) * ty, w11 = tx * ty;
                int o = (y * W + x) * 3, po = (y * W + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    float bl = _q1[i00 + c] * w00 + _q1[i01 + c] * w01 + _q1[i10 + c] * w10 + _q1[i11 + c] * w11;
                    float v = _buf[o + c] + bl * (_ref is null ? 1.0f : 0.32f) * bg;
                    int ti = (int)(v * 1024f); if (ti > 4095) ti = 4095; if (ti < 0) ti = 0;
                    _out[po + 2 - c] = (byte)(tone[ti] * 255f + 0.5f);
                }
                _out[po + 3] = 255;
            }
        });
    }
}
