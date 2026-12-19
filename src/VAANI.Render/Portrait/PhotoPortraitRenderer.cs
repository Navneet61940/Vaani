// PhotoPortraitRenderer: the person's own photo, animated in 2.5D on the CPU (no GPU, no model, deterministic, testable headless).
// The photo is a triangle mesh (4 px cells over the face) whose vertices are moved per frame by a handful of smooth displacement fields:
//   jaw drop + lip opening / widening / rounding (driven by PortraitMouth: real visemes or the audio loudness envelope), a CUT along the lip line so an
//   open mouth shows a drawn inner mouth (dark gradient, upper teeth, tongue) instead of stretched lip pixels, eyelid blink, iris gaze, brow lift,
//   smile, a little yaw / pitch parallax, roll, breathing, hair and earring sway. The mesh is rasterised with exact fixed-point edge rules (no seams,
//   no double blending) and bilinear sampling of a premultiplied, matted copy of the photo (PhotoPortraitPack.Prepare).
using System.Numerics;
using VAANI.Render.Device;

namespace VAANI.Render.Portrait;

public sealed class PhotoPortraitRenderer : IPortraitAnimator
{
    private readonly PhotoPortraitProfile _p;
    private readonly PhotoPortraitPack.MatteImage _tex;
    private readonly int _photoW, _photoH;
    private readonly PortraitMouth _mouth = new();
    private readonly Random _rng = new(7);

    // mesh
    private readonly float[] _rx, _ry; private readonly bool[] _lowerCopy;
    private readonly int[] _tri;
    private readonly int[] _seamUpper, _seamLower;      // per column of the cut row
    private readonly float[] _seamXFrac;
    private float[] _sx = Array.Empty<float>(), _sy = Array.Empty<float>();
    private byte[] _buf = Array.Empty<byte>();
    private bool _disposed;

    // geometry derived from the profile
    private readonly float _mcx, _mhw, _seam, _chinY, _jawHalf;
    private readonly float _fx, _fy, _frx, _fry;

    // animation state
    private double _t, _nextBlink = 1.2, _blinkT = -1, _nextSaccade = 0.8;
    private float _smile, _gx, _gy, _tgx, _tgy, _browLift;
    private float _yaw, _pitch, _roll, _shiftX, _shiftY, _prevShiftX;
    private float _earAngle, _earVel;
    private float _blinkAmt;
    private float _seamBlend;
    private Vector3 _upLip, _loLip;     // the photo's own lip colours just above / below the lip line (the opening fades into them)

    // frame mapping (photo px -> output px)
    private float _scale, _offX, _offY;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public DeviceKind DeviceKind => DeviceKind.Hardware;
    public string AdapterName => "CPU photo warp";
    public PortraitFace Face { get; } = new();
    public PortraitMouth Mouth => _mouth;
    /// <summary>Largest jaw gap drawn in the last Render, in output pixels (0 = mouth closed). For tests and diagnostics.</summary>
    public float LastGapPixels { get; private set; }
    /// <summary>Eyelid closure used in the last Render, 0 open .. 1 shut.</summary>
    public float BlinkAmount => _blinkAmt;
    /// <summary>Tests / diagnostics: hold the eyelids at this closure instead of the automatic blink.</summary>
    public float? BlinkOverride { get; set; }
    public float MouthOpen => _mouth.Open;
    public int TriangleCount => _tri.Length / 3;
    /// <summary>How the photo is drawn: Natural (the photo, bit-identical to before) or HologramSmoke (see <see cref="HologramSmokeFx"/>). The renderer starts Natural.</summary>
    public PortraitLook Look { get; set; } = PortraitLook.Natural;
    /// <summary>Calmer hologram (slower smoke, no flicker or glitch). Only used by HologramSmoke.</summary>
    public bool ReduceMotion { get; set; }
    /// <summary>Milliseconds the hologram effect took in the last Render (0 for Natural). For diagnostics and the frame-budget test.</summary>
    public double LastFxMs { get; private set; }
    private HologramSmokeFx? _hfx;

    public PhotoPortraitRenderer(PhotoPortraitPack pack, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(pack);
        _p = pack.Profile; _photoW = pack.Image.Width; _photoH = pack.Image.Height;
        _tex = pack.Prepare();
        Width = Math.Max(16, width); Height = Math.Max(16, height);
        _mcx = (_p.Mouth.Left[0] + _p.Mouth.Right[0]) / 2f; _mhw = (_p.Mouth.Right[0] - _p.Mouth.Left[0]) / 2f; _seam = _p.Mouth.SeamY; _chinY = _p.Chin[1];
        _jawHalf = MathF.Max(20f, (_p.JawR[0] - _p.JawL[0]) / 2f);
        _fx = _p.FaceEllipse[0]; _fy = _p.FaceEllipse[1]; _frx = _p.FaceEllipse[2]; _fry = _p.FaceEllipse[3];

        // ---- mesh axes: 16 px cells outside the face, 4 px cells inside it, plus the rows the warp needs exactly
        var xs = Axis(0, _photoW, _fx - _frx, _fx + _frx, 4f, 16f, Array.Empty<float>());
        var extra = new List<float> { _seam };
        foreach (var e in new[] { _p.EyeL, _p.EyeR })
        {
            float crease = e.CreaseY > 0 ? e.CreaseY : e.UpperLidY - 9f;
            extra.Add(crease); extra.Add(e.UpperLidY); extra.Add(e.LowerLidY);
        }
        var ys = Axis(0, _photoH, _p.BrowL[1] - 34f, _photoH, 4f, 16f, extra.ToArray());
        int seamRow = ys.FindIndex(v => MathF.Abs(v - _seam) < 0.001f);
        ys.Insert(seamRow + 1, _seam);   // the cut: two coincident rows (upper copy, lower copy)
        int cols = xs.Count, rows = ys.Count;
        _rx = new float[cols * rows]; _ry = new float[cols * rows]; _lowerCopy = new bool[cols * rows];
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < cols; i++) { _rx[j * cols + i] = xs[i]; _ry[j * cols + i] = ys[j]; _lowerCopy[j * cols + i] = j == seamRow + 1; }
        var tri = new List<int>(cols * rows * 6);
        for (int j = 0; j < rows - 1; j++)
        {
            if (j == seamRow) continue;     // the cut strip is the mouth opening: drawn as the inner mouth, never as skin
            for (int i = 0; i < cols - 1; i++)
            {
                int a = j * cols + i, b = a + 1, c = a + cols, d = c + 1;
                tri.Add(a); tri.Add(b); tri.Add(c); tri.Add(b); tri.Add(d); tri.Add(c);
            }
        }
        _tri = tri.ToArray();
        _seamUpper = new int[cols]; _seamLower = new int[cols]; _seamXFrac = new float[cols];
        for (int i = 0; i < cols; i++)
        {
            _seamUpper[i] = seamRow * cols + i; _seamLower[i] = (seamRow + 1) * cols + i;
            _seamXFrac[i] = Math.Clamp((xs[i] - _p.Mouth.Left[0]) / (_p.Mouth.Right[0] - _p.Mouth.Left[0]), 0f, 1f);
        }
        _sx = new float[_rx.Length]; _sy = new float[_rx.Length];
        _buf = new byte[Width * Height * 4];
        SampleLipColours();
        FitFrame();
    }

    private void SampleLipColours()
    {
        Vector3 Avg(float py)
        {
            float sr = 0, sg = 0, sb = 0; int n = 0;
            for (float dx = -0.45f; dx <= 0.451f; dx += 0.05f)
            {
                int x = Math.Clamp((int)((_mcx + dx * _mhw) * _tex.Scale), 0, _tex.Width - 1), y = Math.Clamp((int)(py * _tex.Scale), 0, _tex.Height - 1);
                int i = (y * _tex.Width + x) * 4; float a = _tex.Premul[i + 3]; if (a < 200) continue;
                sr += _tex.Premul[i]; sg += _tex.Premul[i + 1]; sb += _tex.Premul[i + 2]; n++;
            }
            return n == 0 ? new Vector3(150, 70, 70) : new Vector3(sr, sg, sb) / n;
        }
        float up = MathF.Max(2f, (_seam - _p.Mouth.UpperLipTop[1]) * 0.45f), lo = MathF.Max(3f, (_p.Mouth.LowerLipBottom[1] - _seam) * 0.35f);
        _upLip = Avg(_seam - up); _loLip = Avg(_seam + lo);
    }

    private static List<float> Axis(float min, float max, float fineLo, float fineHi, float fine, float coarse, float[] extras)
    {
        var v = new List<float>();
        fineLo = Math.Clamp(fineLo, min, max); fineHi = Math.Clamp(fineHi, min, max);
        for (float x = min; x < fineLo - 0.01f; x += coarse) v.Add(x);
        for (float x = fineLo; x < fineHi - 0.01f; x += fine) v.Add(x);
        v.Add(max);
        foreach (var e in extras) v.Add(e);
        v.Sort();
        var o = new List<float>();
        foreach (var x in v)
        {
            if (o.Count > 0 && x - o[^1] < 0.45f)
            {
                if (extras.Contains(x)) o[^1] = x;     // a required row wins over a grid row that is nearly the same
                continue;
            }
            o.Add(x);
        }
        return o;
    }

    public void Resize(int width, int height)
    {
        width = Math.Max(16, width); height = Math.Max(16, height);
        if (width == Width && height == Height) return;
        Width = width; Height = height; _buf = new byte[Width * Height * 4]; _hfx = null; FitFrame();
    }

    /// <summary>"Cover" the output with the photo, centred on the face (never an empty strip at an edge).</summary>
    private void FitFrame()
    {
        _scale = MathF.Max(Width / (float)_photoW, Height / (float)_photoH);
        float focusX = (_p.EyeL.Iris[0] + _p.EyeR.Iris[0]) / 2f, focusY = _photoH * 0.56f;
        _offX = Math.Clamp(Width / 2f - focusX * _scale, Width - _photoW * _scale, 0f);
        _offY = Math.Clamp(Height / 2f - focusY * _scale, Height - _photoH * _scale, 0f);
    }

    // ---------------------------------------------------------------- inputs
    public bool PushViseme(string? id, float weight) => _mouth.PushViseme(id, weight);
    public void SetEnvelope(float level) => _mouth.SetEnvelope(level);
    public void HaltLipSync() { _mouth.Halt(); Face.Open = Face.Wide = Face.Round = 0; }

    // ---------------------------------------------------------------- animation
    public void Update(double dt)
    {
        dt = Math.Clamp(dt, 0, 0.1); _t += dt; float d = (float)dt;
        float k(float rate) => 1f - MathF.Exp(-rate * d);
        _mouth.Update(dt);
        float t = (float)_t;
        var pres = Face.Presence;
        float smileT = pres == PortraitPresence.Listening ? MathF.Max(0.30f, Face.Smile) : MathF.Max(0.12f, Face.Smile);
        if (pres == PortraitPresence.Stopped) smileT = 0f;
        _smile += (smileT - _smile) * k(4f);

        // blink: fast close, a little slower open; a second quick one now and then
        if (_blinkT < 0 && _t >= _nextBlink) { _blinkT = 0; _nextBlink = _t + 2.2 + _rng.NextDouble() * 3.6; if (_rng.NextDouble() < 0.12) _nextBlink = _t + 0.45; }
        float blink = 0;
        if (_blinkT >= 0) { _blinkT += dt; double ph = _blinkT / 0.20; blink = ph >= 1 ? 0 : (float)Math.Sin(Math.Clamp(ph, 0, 1) * Math.PI); if (ph >= 1) _blinkT = -1; }
        float baseLid = pres == PortraitPresence.Stopped ? 0.55f : pres == PortraitPresence.Thinking ? 0.10f : pres == PortraitPresence.Listening ? 0.04f : 0f;
        _blinkAmt = Math.Clamp(BlinkOverride ?? MathF.Max(blink, baseLid), 0f, 1f);

        // gaze: small saccades around the viewer; thinking looks up and aside
        if (_t >= _nextSaccade)
        {
            _nextSaccade = _t + 0.8 + _rng.NextDouble() * 2.6;
            float amp = pres == PortraitPresence.Speaking ? 0.45f : 0.25f;
            _tgx = (float)(_rng.NextDouble() * 2 - 1) * amp; _tgy = (float)(_rng.NextDouble() * 2 - 1) * amp * 0.6f;
        }
        float lx = Face.LookX, ly = Face.LookY;
        if (pres == PortraitPresence.Thinking) { lx -= 0.55f; ly -= 0.55f; }
        _gx += (Math.Clamp(_tgx + lx, -1f, 1f) - _gx) * k(16f); _gy += (Math.Clamp(_tgy + ly, -1f, 1f) - _gy) * k(16f);

        // brows
        float talk = _mouth.Open;
        float browT = pres == PortraitPresence.Listening ? 0.55f : pres == PortraitPresence.Thinking ? 0.35f : 0f;
        browT += 0.35f * talk * MathF.Max(0f, MathF.Sin(t * 5.3f)) * (pres == PortraitPresence.Speaking ? 1f : 0f);
        _browLift += (browT - _browLift) * k(8f);

        // head: slow sway, a nod with the voice, a tilt when listening
        float wantYaw = Rad(2.2f * MathF.Sin(t * 0.31f) + 0.9f * MathF.Sin(t * 0.83f + 1f)) + (pres == PortraitPresence.Thinking ? Rad(3.5f) : 0f);
        float wantPitch = Rad(0.9f * MathF.Sin(t * 0.23f + 0.5f)) + (pres == PortraitPresence.Thinking ? Rad(1.5f) : 0f) + Rad(1.4f * talk * MathF.Sin(t * 3.1f));
        float wantRoll = Rad(0.7f * MathF.Sin(t * 0.17f)) + (pres == PortraitPresence.Listening ? Rad(2.8f) : 0f);
        if (pres == PortraitPresence.Stopped) wantYaw = wantPitch = wantRoll = 0;
        _yaw += (wantYaw - _yaw) * k(5f); _pitch += (wantPitch - _pitch) * k(5f); _roll += (wantRoll - _roll) * k(5f);
        float breath = MathF.Sin(t * 1.35f) * 0.5f + 0.5f;
        _prevShiftX = _shiftX; _shiftX = 1.1f * MathF.Sin(t * 0.37f) + 0.5f * MathF.Sin(t * 0.91f); _shiftY = 0.9f * breath + 0.4f * MathF.Sin(t * 0.29f);
        // earrings: a pendulum that the head's sideways motion pushes
        float drive = d > 0 ? -(_shiftX - _prevShiftX) / d * 0.020f : 0f;
        _earVel += (-38f * _earAngle - 3.2f * _earVel + drive * 38f) * d; _earAngle += _earVel * d;
        _earAngle = Math.Clamp(_earAngle, -0.35f, 0.35f);
    }

    private static float Rad(float deg) => deg * MathF.PI / 180f;
    private static float Smooth(float e0, float e1, float x) { float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f); return t * t * (3 - 2 * t); }

    // ---------------------------------------------------------------- the displacement fields (photo pixels)
    private float GapHalfWidth() => _mhw * 0.93f * (1f + 0.12f * _mouth.Wide - 0.30f * _mouth.Round);

    private float Narrow(float dx)
    {
        float gh = GapHalfWidth(), t = MathF.Abs(dx) / gh;
        if (t >= 1f) return 0f;
        float pw = 1f - 0.4f * _mouth.Round;
        return MathF.Pow(1f - t * t, pw);
    }

    private void Displace(float x, float y, bool lower, out float dx, out float dy)
    {
        float ddx = 0, ddy = 0;
        float open = _mouth.Open, jaw = open * _p.Mouth.MaxOpenPx;
        float rx = x - _mcx;
        float ell = MathF.Sqrt(((x - _fx) / _frx) * ((x - _fx) / _frx) + ((y - _fy) / _fry) * ((y - _fy) / _fry));
        float inFace = 1f - Smooth(0.86f, 1.05f, ell);

        // jaw: below the lip line, narrow (the lips) at the line, widening to the whole lower face further down
        bool below = y > _seam || (y == _seam && lower);
        if (below && jaw > 0.01f)
        {
            float ramp = Smooth(0f, 0.9f * (_chinY - _seam), y - _seam);
            float wide = MathF.Exp(-(rx / (1.1f * _jawHalf)) * (rx / (1.1f * _jawHalf)));
            float wx = Narrow(rx) * (1f - ramp) + wide * inFace * ramp;
            float fadeY = 1f - Smooth(_chinY + 2f, _chinY + 45f, y);
            ddy += jaw * wx * fadeY;
        }
        else if (!below && jaw > 0.01f)
        {
            // the upper lip lifts a little and follows the opening (zero at the corners, zero above the lip)
            float h = _seam - _p.Mouth.UpperLipTop[1];
            float w = 1f - Smooth(0f, h + 8f, _seam - y);
            ddy -= 0.12f * jaw * Narrow(rx) * w;
        }

        // lip width: wide pulls the corners out, round draws them in (same for both copies of the cut row)
        float kx = _mouth.Wide * 0.10f - _mouth.Round * 0.22f + _smile * 0.04f;
        float band = MathF.Exp(-((y - _seam) / 18f) * ((y - _seam) / 18f)) * MathF.Exp(-(rx / (_mhw * 1.9f)) * (rx / (_mhw * 1.9f)));
        ddx += rx * kx * band;
        // smile: the corners lift
        if (_smile > 0.001f)
        {
            float cl = MathF.Min(MathF.Abs(x - _p.Mouth.Left[0]), MathF.Abs(x - _p.Mouth.Right[0])) / (_mhw * 0.55f);
            float cyw = (y - _seam) / 11f;
            ddy -= _smile * 3.2f * MathF.Exp(-cl * cl - cyw * cyw);
        }

        // eyes
        foreach (var e in new[] { _p.EyeL, _p.EyeR })
        {
            float ex = (e.Outer[0] + e.Inner[0]) / 2f, hw = MathF.Abs(e.Outer[0] - e.Inner[0]) / 2f * 1.12f;
            float ux = (x - ex) / hw;
            if (MathF.Abs(ux) < 1f)
            {
                float win = MathF.Cos(ux * MathF.PI / 2f); win *= win;
                float u2 = 1f - ux * ux;
                float slope = (e.Inner[1] - e.Outer[1]) / (e.Inner[0] - e.Outer[0]);   // the corner line is tilted
                float baseC = (e.Outer[1] + e.Inner[1]) / 2f;
                float baseX = baseC + slope * (x - ex);
                float yLash = baseX - (baseC - e.UpperLidY) * u2;
                float yLow = baseX + (e.LowerLidY - baseC) * u2;
                float crease = e.CreaseY > 0 ? e.CreaseY : e.UpperLidY - 9f;
                float yCrease = yLash - (e.UpperLidY - crease);
                float b = _blinkAmt;
                if (b > 0.001f && y > yCrease && y < yLow)
                {
                    float yLashNew = yLash + b * (yLow - yLash), yn;
                    if (y <= yLash) yn = yCrease + (y - yCrease) * (yLashNew - yCrease) / MathF.Max(0.01f, yLash - yCrease);
                    else yn = yLashNew + (y - yLash) * (yLow - yLashNew) / MathF.Max(0.01f, yLow - yLash);
                    ddy += (yn - y) * win;
                }
            }
            // iris follows the gaze
            float ix = x - e.Iris[0], iy = y - e.Iris[1], idist = MathF.Sqrt(ix * ix + iy * iy);
            float wi = 1f - Smooth(e.IrisRadius * 0.9f, e.IrisRadius * 1.8f, idist);
            if (wi > 0f) { ddx += _gx * 3.4f * wi; ddy += _gy * 1.8f * wi; }
        }

        // brows (and the forehead a little)
        if (_browLift > 0.001f)
            foreach (var bc in new[] { _p.BrowL, _p.BrowR })
            {
                float bx = (x - bc[0]) / 30f, by = (y - bc[1]) / 16f;
                ddy -= _browLift * 3.0f * MathF.Exp(-bx * bx - by * by);
            }

        // hair and earrings (everything outside the face ellipse sways more towards the tips)
        float hairW = Smooth(0.92f, 1.3f, ell);
        if (hairW > 0f)
        {
            float tip = MathF.Pow(Math.Clamp((y - 90f) / 260f, 0f, 1f), 1.4f);
            ddx += hairW * tip * (1.5f * MathF.Sin((float)_t * 0.8f + 0.6f) - 0.9f * _shiftX + _roll * 40f * 0.15f);
        }
        foreach (var er in _p.Earrings)
        {
            float len = MathF.Max(1f, er.Bottom[1] - er.Top[1]);
            float ty = Math.Clamp((y - er.Top[1]) / len, 0f, 1.15f);
            if (y < er.Top[1] - 6f) continue;
            float lineX = er.Top[0] + (er.Bottom[0] - er.Top[0]) * Math.Clamp(ty, 0f, 1f);
            float ax = (x - lineX) / er.Radius;
            if (MathF.Abs(ax) < 2.4f) ddx += _earAngle * len * ty * MathF.Exp(-ax * ax) * Smooth(0f, 0.12f, ty);
        }

        // 2.5D parallax from yaw / pitch: the nose moves more than the cheeks
        float zz = 1f - ((x - _fx) / (_frx * 0.9f)) * ((x - _fx) / (_frx * 0.9f)) - ((y - _fy) / (_fry * 0.9f)) * ((y - _fy) / (_fry * 0.9f));
        float z = zz > 0 ? MathF.Sqrt(zz) * 0.30f * _frx : 0f;
        ddx += _yaw * z; ddy += _pitch * z * 0.7f;

        // rigid part: roll about the neck, breathing, sway
        float px = x + ddx, py = y + ddy;
        float pvx = _p.Chin[0], pvy = _p.Chin[1] + 30f;
        float cs = MathF.Cos(_roll), sn = MathF.Sin(_roll);
        float rxp = px - pvx, ryp = py - pvy;
        float breathScale = 1f + 0.0035f * (MathF.Sin((float)_t * 1.35f) * 0.5f + 0.5f);
        px = pvx + (rxp * cs - ryp * sn) * breathScale + _shiftX;
        py = pvy + (rxp * sn + ryp * cs) * breathScale + _shiftY;
        dx = px - x; dy = py - y;
    }

    // ---------------------------------------------------------------- render
    private struct Vtx { public int X, Y; public float A, B, C; }

    public void Render()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int n = _rx.Length;
        for (int v = 0; v < n; v++)
        {
            Displace(_rx[v], _ry[v], _lowerCopy[v], out float dx, out float dy);
            _sx[v] = (_rx[v] + dx) * _scale + _offX; _sy[v] = (_ry[v] + dy) * _scale + _offY;
        }
        // the opening between the two copies of the lip line
        int cols = _seamUpper.Length;
        float maxGap = 0;
        var gapQuads = new List<int>();
        for (int i = 0; i + 1 < cols; i++)
        {
            float g0 = _sy[_seamLower[i]] - _sy[_seamUpper[i]], g1 = _sy[_seamLower[i + 1]] - _sy[_seamUpper[i + 1]];
            maxGap = MathF.Max(maxGap, MathF.Max(g0, g1));
            if (g0 > 0.9f || g1 > 0.9f) gapQuads.Add(i);
        }
        LastGapPixels = maxGap;
        _seamBlend = Smooth(1.0f * _scale, 5.0f * _scale, maxGap);   // 0 = lips closed (the photo untouched) .. 1 = clearly open (the dark lip-line crease is not stretched into the opening)

        Array.Clear(_buf);
        int bands = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);
        float toothPx = 5.5f * _scale, scl = _scale;
        Parallel.For(0, bands, b =>
        {
            int y0 = Height * b / bands, y1 = Height * (b + 1) / bands;
            foreach (int i in gapQuads)
            {
                int ua = _seamUpper[i], la = _seamLower[i], ub = _seamUpper[i + 1], lb = _seamLower[i + 1];
                float ea = MathF.Min(1.5f * scl, MathF.Max(0f, (_sy[la] - _sy[ua]) * 0.75f)), eb = MathF.Min(1.5f * scl, MathF.Max(0f, (_sy[lb] - _sy[ub]) * 0.75f));
                float ga = GapAt(ua, la), gb = GapAt(ub, lb);
                var a = Mk(_sx[ua], _sy[ua] - ea, _seamXFrac[i], 0f, ga);
                var c = Mk(_sx[ub], _sy[ub] - eb, _seamXFrac[i + 1], 0f, gb);
                var d = Mk(_sx[la], _sy[la] + ea, _seamXFrac[i], 1f, ga);
                var e = Mk(_sx[lb], _sy[lb] + eb, _seamXFrac[i + 1], 1f, gb);
                Tri(a, c, d, 1, y0, y1, toothPx); Tri(c, e, d, 1, y0, y1, toothPx);
            }
            var tri = _tri;
            for (int t = 0; t < tri.Length; t += 3)
            {
                int ia = tri[t], ib = tri[t + 1], ic = tri[t + 2];
                var a = MkT(ia); var bb = MkT(ib); var c = MkT(ic);
                Tri(a, bb, c, 0, y0, y1, toothPx);
            }
            Vignette(y0, y1);
        });
        if (Look == PortraitLook.HologramSmoke)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _hfx ??= new HologramSmokeFx(Width, Height);
            var fr = new HologramFxFrame
            {
                Time = (float)_t, Level = _mouth.Open, Presence = Face.Presence, ReduceMotion = ReduceMotion,
                FaceCx = _fx * _scale + _offX, FaceCy = _fy * _scale + _offY, FaceRx = _frx * _scale, FaceRy = _fry * _scale,
                ChinY = _chinY * _scale + _offY, MouthY = _seam * _scale + _offY,
            };
            _hfx.Apply(_buf, fr);
            LastFxMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }
        else LastFxMs = 0;
    }

    private float GapAt(int u, int l) => MathF.Max(0f, _sy[l] - _sy[u]);

    private static Vtx Mk(float x, float y, float a, float b, float c) => new() { X = (int)MathF.Round(x * 16f), Y = (int)MathF.Round(y * 16f), A = a, B = b, C = c };
    private Vtx MkT(int i) => new() { X = (int)MathF.Round(_sx[i] * 16f), Y = (int)MathF.Round(_sy[i] * 16f), A = _rx[i] * _tex.Scale, B = _ry[i] * _tex.Scale };

    private void Tri(Vtx a, Vtx b, Vtx c, int mode, int rowLo, int rowHi, float toothPx)
    {
        long area = (long)(b.X - a.X) * (c.Y - a.Y) - (long)(b.Y - a.Y) * (c.X - a.X);
        if (area == 0) return;
        if (area < 0) { (b, c) = (c, b); area = -area; }
        int minY = Math.Min(a.Y, Math.Min(b.Y, c.Y)), maxY = Math.Max(a.Y, Math.Max(b.Y, c.Y));
        int py0 = Math.Max(rowLo, (minY - 8) >> 4), py1 = Math.Min(rowHi - 1, (maxY - 8 + 15) >> 4);
        if (py1 < py0) return;
        int minX = Math.Min(a.X, Math.Min(b.X, c.X)), maxX = Math.Max(a.X, Math.Max(b.X, c.X));
        int px0 = Math.Max(0, (minX - 8) >> 4), px1 = Math.Min(Width - 1, (maxX - 8 + 15) >> 4);
        if (px1 < px0) return;
        // top-left rule on integer edge functions: a shared edge belongs to exactly one of its two triangles
        static long Bias(Vtx p, Vtx q) { long dy = q.Y - p.Y, dx = q.X - p.X; return (dy < 0 || (dy == 0 && dx > 0)) ? 0 : -1; }
        long b0 = Bias(b, c), b1 = Bias(c, a), b2 = Bias(a, b);
        double inv = 1.0 / area;
        int mw = _tex.Width, mh = _tex.Height; var tex = _tex.Premul; var buf = _buf; int W = Width;
        float seamBlend = _seamBlend, seamTex = _seam * _tex.Scale, band = 3.2f * _tex.Scale, bandLo = 5.5f * _tex.Scale, texScale = _tex.Scale, mcx = _mcx, mhw = _mhw;
        for (int py = py0; py <= py1; py++)
        {
            long cy = py * 16L + 8;
            for (int px = px0; px <= px1; px++)
            {
                long cx = px * 16L + 8;
                long w0 = (long)(c.X - b.X) * (cy - b.Y) - (long)(c.Y - b.Y) * (cx - b.X);
                long w1 = (long)(a.X - c.X) * (cy - c.Y) - (long)(a.Y - c.Y) * (cx - c.X);
                long w2 = (long)(b.X - a.X) * (cy - a.Y) - (long)(b.Y - a.Y) * (cx - a.X);
                if (w0 + b0 < 0 || w1 + b1 < 0 || w2 + b2 < 0) continue;
                float l0 = (float)(w0 * inv), l1 = (float)(w1 * inv), l2 = (float)(w2 * inv);
                float r, g, bl, al;
                if (mode == 0)
                {
                    float u = l0 * a.A + l1 * b.A + l2 * c.A - 0.5f, v = l0 * a.B + l1 * b.B + l2 * c.B - 0.5f;
                    if (seamBlend > 0f)
                    {
                        float sbl = seamBlend * (1f - Smooth(0.70f * mhw, 1.0f * mhw, MathF.Abs((u + 0.5f) / texScale - mcx)));   // only between the lip corners, fading out towards them
                        if (sbl > 0f) {
                        // an open mouth: the photo's dark lip-line crease would be stretched into a black outline on both lips, so the rows next to the seam
                        // take the colour of the lip a few pixels away from it (both copies of the cut row); closed lips are never touched
                        float vs = v + 0.5f;
                        if (vs < seamTex) { float lim = seamTex - band; if (vs > lim) vs += (lim - vs) * sbl; }
                        else { float lim = seamTex + bandLo; if (vs < lim) vs += (lim - vs) * sbl; }
                        v = vs - 0.5f; }
                    }
                    int x0 = (int)MathF.Floor(u), y0 = (int)MathF.Floor(v); float tx = u - x0, ty = v - y0;
                    int xa = Math.Clamp(x0, 0, mw - 1), xb = Math.Clamp(x0 + 1, 0, mw - 1), ya = Math.Clamp(y0, 0, mh - 1), yb = Math.Clamp(y0 + 1, 0, mh - 1);
                    int i00 = (ya * mw + xa) * 4, i10 = (ya * mw + xb) * 4, i01 = (yb * mw + xa) * 4, i11 = (yb * mw + xb) * 4;
                    float w00 = (1 - tx) * (1 - ty), w10 = tx * (1 - ty), w01 = (1 - tx) * ty, w11 = tx * ty;
                    r = tex[i00] * w00 + tex[i10] * w10 + tex[i01] * w01 + tex[i11] * w11;
                    g = tex[i00 + 1] * w00 + tex[i10 + 1] * w10 + tex[i01 + 1] * w01 + tex[i11 + 1] * w11;
                    bl = tex[i00 + 2] * w00 + tex[i10 + 2] * w10 + tex[i01 + 2] * w01 + tex[i11 + 2] * w11;
                    al = tex[i00 + 3] * w00 + tex[i10 + 3] * w10 + tex[i01 + 3] * w01 + tex[i11 + 3] * w11;
                }
                else
                {
                    float xf = l0 * a.A + l1 * b.A + l2 * c.A, vf = l0 * a.B + l1 * b.B + l2 * c.B, gap = l0 * a.C + l1 * b.C + l2 * c.C;
                    InnerMouth(xf, vf, gap, toothPx, _upLip, _loLip, out r, out g, out bl); al = 255f;
                }
                int o = (py * W + px) * 4;
                float inv255 = 1f - al / 255f;
                // buffer layout BGRA, premultiplied
                buf[o] = (byte)Math.Min(255f, bl + buf[o] * inv255 + 0.5f);
                buf[o + 1] = (byte)Math.Min(255f, g + buf[o + 1] * inv255 + 0.5f);
                buf[o + 2] = (byte)Math.Min(255f, r + buf[o + 2] * inv255 + 0.5f);
                buf[o + 3] = (byte)Math.Min(255f, al + buf[o + 3] * inv255 + 0.5f);
            }
        }
    }

    /// <summary>
    /// Colour of the inner mouth at (x fraction along the mouth, v fraction down the opening, gap height in output px). The opening is a warm dark cavity; its
    /// rim fades into the photo's own lip colours over about a pixel and a half (no hard outline), the corners stay lip coloured, the upper teeth are inset from
    /// the corners and curved, ivory with soft vertical shading, the lower row only on a wide opening and much dimmer.
    /// </summary>
    private static void InnerMouth(float xf, float v, float gap, float toothPx, Vector3 upLip, Vector3 loLip, out float r, out float g, out float b)
    {
        float e = MathF.Abs(2f * xf - 1f);
        // cavity: warm red-brown, darker under the upper lip and towards the corners, a little lighter at the bottom
        float cav = 1f - 0.55f * Smooth(0.5f, 1.0f, e);
        float deep = Smooth(toothPx * 0.8f, toothPx * 2.4f, gap);       // a shallow opening shows a warm lip-red inside, only a wide one a dark cavity
        float cr = 118f + (66f - 118f) * deep, cg = 54f + (26f - 54f) * deep, cbb = 52f + (26f - 52f) * deep;
        r = (cr + 16f * v) * cav; g = (cg + 7f * v) * cav; b = (cbb + 7f * v) * cav;
        float shade = 1f - Smooth(0f, 0.30f, v);                       // soft shadow under the upper lip
        r *= 1f - 0.45f * shade; g *= 1f - 0.45f * shade; b *= 1f - 0.45f * shade;
        // tongue on a big opening
        float tg = Smooth(toothPx * 2.0f, toothPx * 3.4f, gap) * Smooth(0.50f, 0.85f, v) * (1f - Smooth(0.35f, 0.7f, e));
        if (tg > 0f) { r = r * (1 - tg * 0.8f) + 168f * tg * 0.8f; g = g * (1 - tg * 0.8f) + 84f * tg * 0.8f; b = b * (1 - tg * 0.8f) + 88f * tg * 0.8f; }
        // upper teeth: a curved row inset ~18 % from each corner, bottom edge following the smile of the lip, soft top shade, faint gaps between teeth
        float inset = 1f - Smooth(0.58f, 0.80f, e);
        float tv = Math.Clamp(toothPx * 1.5f / MathF.Max(gap, 0.01f), 0.50f, 0.70f) * (1f - 0.20f * e * e);
        float vis = Smooth(toothPx * 0.30f, toothPx * 0.85f, gap);
        float ta = (1f - Smooth(tv * 0.80f, tv, v)) * vis * inset;
        if (ta > 0f)
        {
            float rel = v / MathF.Max(tv, 0.01f);
            float lit = 0.72f + 0.28f * Smooth(0.05f, 0.55f, rel);
            float split = 0.09f * MathF.Pow(0.5f + 0.5f * MathF.Cos(xf * MathF.PI * 12f), 8f);
            float roll = 0.90f + 0.10f * MathF.Cos(e * MathF.PI * 0.5f);           // a little darker towards the sides
            float dark = lit * (1f - split) * roll;
            r = r * (1 - ta) + 228f * dark * ta; g = g * (1 - ta) + 216f * dark * ta; b = b * (1 - ta) + 196f * dark * ta;
        }
        // lower teeth: only on a wide opening, dim
        float lowV = Smooth(0.80f, 0.90f, v) * (1f - Smooth(0.96f, 1.0f, v));
        float la = lowV * Smooth(toothPx * 3.2f, toothPx * 4.6f, gap) * inset * 0.35f;
        if (la > 0f) { r = r * (1 - la) + 200f * la; g = g * (1 - la) + 186f * la; b = b * (1 - la) + 170f * la; }
        // a barely open mouth is just the lips parting: the interior only comes in once the opening is a few pixels high (no dark hairline)
        float mr = (upLip.X + loLip.X) * 0.5f, mg = (upLip.Y + loLip.Y) * 0.5f, mb = (upLip.Z + loLip.Z) * 0.5f;
        float iw = Smooth(1.6f, 5.0f, gap);
        r = mr + (r - mr) * iw; g = mg + (g - mg) * iw; b = mb + (b - mb) * iw;
        // the rim: fade into the photo's lip colours over ~1.6 px at the top and ~2 px at the bottom, and at the corners (they stay lip coloured)
        float pxTop = v * gap, pxBot = (1f - v) * gap;
        float tb = 1f - Smooth(0f, 1.7f, pxTop), bb = 1f - Smooth(0f, 2.8f, pxBot), cb = Smooth(0.70f, 0.96f, e);
        r = r * (1 - tb) + upLip.X * tb; g = g * (1 - tb) + upLip.Y * tb; b = b * (1 - tb) + upLip.Z * tb;
        r = r * (1 - bb) + loLip.X * 0.92f * bb; g = g * (1 - bb) + loLip.Y * 0.92f * bb; b = b * (1 - bb) + loLip.Z * 0.92f * bb;
        r = r * (1 - cb) + mr * cb; g = g * (1 - cb) + mg * cb; b = b * (1 - cb) + mb * cb;
    }
    private void Vignette(int y0, int y1)
    {
        float cx = Width * 0.5f, cy = Height * 0.46f, rad = 0.78f * MathF.Max(Width, Height);
        for (int y = y0; y < y1; y++)
            for (int x = 0; x < Width; x++)
            {
                int o = (y * Width + x) * 4; if (_buf[o + 3] == 0) continue;
                float dx = x - cx, dy = y - cy; float r = MathF.Sqrt(dx * dx + dy * dy) / rad;
                float f = 1f - 0.30f * Smooth(0.55f, 1.0f, r);
                _buf[o] = (byte)(_buf[o] * f); _buf[o + 1] = (byte)(_buf[o + 1] * f); _buf[o + 2] = (byte)(_buf[o + 2] * f);
            }
    }

    /// <summary>Straight-alpha BGRA of the last frame (Width*Height*4, top row first).</summary>
    public byte[] ReadbackBgra()
    {
        var o = new byte[_buf.Length];
        for (int i = 0; i < _buf.Length; i += 4)
        {
            int a = _buf[i + 3];
            if (a == 0) continue;
            o[i + 3] = (byte)a;
            if (a == 255) { o[i] = _buf[i]; o[i + 1] = _buf[i + 1]; o[i + 2] = _buf[i + 2]; continue; }
            o[i] = (byte)Math.Min(255, _buf[i] * 255 / a); o[i + 1] = (byte)Math.Min(255, _buf[i + 1] * 255 / a); o[i + 2] = (byte)Math.Min(255, _buf[i + 2] * 255 / a);
        }
        return o;
    }

    public void Dispose() { _disposed = true; }
}
