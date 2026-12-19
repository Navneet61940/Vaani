using System.Numerics;

namespace VAANI.Render.Hologram;

/// <summary>
/// Camera for the hologram: full-body portrait framing (feet + floor glow to the top of the hair, like the reference), a
/// three-quarter framing (hair to knees, for a wide or short stage) and a bust framing (head and shoulders, face large enough that the mouth reads in a 512 px crop). Slow subtle drift (two
/// incommensurate sines, ~1 % of the framing); reduce-motion or a still state freezes the drift. Pure math, no GPU.
/// Conventions: right-handed, Y up, model faces +Z (VRM 1.0; callers rotate VRM 0.x models first), row-vector matrices.
/// </summary>
public sealed class HologramCamera
{
    public const float FieldOfViewDegrees = 26f;

    private Vector3 _bodyMin = new(-0.3f, 0f, -0.15f), _bodyMax = new(0.3f, 1.6f, 0.15f);
    private Vector3 _headMin = new(-0.1f, 1.4f, -0.1f), _headMax = new(0.1f, 1.62f, 0.12f);
    private float _aspect = 0.75f;

    public CameraFraming Framing { get; set; } = CameraFraming.FullBody;
    public Matrix4x4 View { get; private set; } = Matrix4x4.Identity;
    public Matrix4x4 Projection { get; private set; } = Matrix4x4.Identity;
    public Matrix4x4 ViewProjection => View * Projection;
    public Vector3 Position { get; private set; }
    public Vector3 Target { get; private set; }
    /// <summary>Horizontal drift offset of this frame in metres (the rain layers use it for parallax).</summary>
    public float DriftX { get; private set; }
    /// <summary>World Y of the floor (lowest body point).</summary>
    public float FloorY => _bodyMin.Y;
    public Vector3 BodyMin => _bodyMin;
    public Vector3 BodyMax => _bodyMax;
    public Vector3 HeadMin => _headMin;
    public Vector3 HeadMax => _headMax;

    /// <summary>
    /// Sets the subject: <paramref name="bodyMin"/>/<paramref name="bodyMax"/> = bind/rest bounds of the whole figure,
    /// <paramref name="headMin"/>/<paramref name="headMax"/> = bounds of the head (hair included). Invalid head bounds fall back
    /// to the top 13 % of the body.
    /// </summary>
    public void SetSubject(Vector3 bodyMin, Vector3 bodyMax, Vector3 headMin, Vector3 headMax)
    {
        if (!Finite(bodyMin) || !Finite(bodyMax) || bodyMax.Y - bodyMin.Y < 1e-3f)
            throw new ArgumentException("body bounds must be finite with positive height");
        _bodyMin = bodyMin; _bodyMax = bodyMax;
        if (!Finite(headMin) || !Finite(headMax) || headMax.Y - headMin.Y < 1e-3f || headMax.Y > bodyMax.Y + 1f)
        {
            float h = bodyMax.Y - bodyMin.Y;
            headMin = new Vector3(bodyMin.X * 0.35f, bodyMax.Y - 0.13f * h, bodyMin.Z);
            headMax = new Vector3(bodyMax.X * 0.35f, bodyMax.Y, bodyMax.Z);
        }
        _headMin = headMin; _headMax = headMax;
    }

    public void SetViewport(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        _aspect = (float)width / height;
    }

    /// <summary>Recomputes the matrices for <paramref name="timeSeconds"/>. <paramref name="still"/> or <paramref name="reduceMotion"/> = no drift.</summary>
    public void Update(double timeSeconds, bool reduceMotion, bool still)
    {
        float fov = FieldOfViewDegrees * MathF.PI / 180f;
        float tanHalf = MathF.Tan(fov * 0.5f);
        float top, bottom, halfWidth;
        Vector3 centre;
        float bodyH = _bodyMax.Y - _bodyMin.Y;
        if (Framing == CameraFraming.FullBody)
        {
            // floor glow + reflection need room under the feet; hair needs a little headroom
            top = _bodyMax.Y + 0.07f * bodyH;
            bottom = _bodyMin.Y - 0.07f * bodyH;
            halfWidth = MathF.Max(_bodyMax.X - _bodyMin.X, 0.42f * bodyH) * 0.62f;
            centre = new Vector3((_bodyMin.X + _bodyMax.X) * 0.5f, 0f, (_bodyMin.Z + _bodyMax.Z) * 0.5f);
        }
        else if (Framing == CameraFraming.ThreeQuarter)
        {
            // top of the hair down to about the knees: the figure reads larger on a wide or short stage
            top = _bodyMax.Y + 0.05f * bodyH;
            bottom = _bodyMin.Y + 0.27f * bodyH;
            halfWidth = MathF.Max(_bodyMax.X - _bodyMin.X, 0.42f * bodyH) * 0.62f;
            centre = new Vector3((_bodyMin.X + _bodyMax.X) * 0.5f, 0f, (_bodyMin.Z + _bodyMax.Z) * 0.5f);
        }
        else
        {
            float headH = _headMax.Y - _headMin.Y;
            top = _headMax.Y + 0.08f * headH;
            bottom = _headMin.Y - 0.55f * headH; // neck + shoulder line
            // the head must fit; shoulders may be cropped on a narrow (portrait) view
            halfWidth = MathF.Max((_headMax.X - _headMin.X) * 0.62f, headH * 0.5f);
            centre = new Vector3((_headMin.X + _headMax.X) * 0.5f, 0f, (_headMin.Z + _headMax.Z) * 0.5f);
        }
        float halfHeight = (top - bottom) * 0.5f;
        var target = new Vector3(centre.X, (top + bottom) * 0.5f, centre.Z);
        float distance = MathF.Max(halfHeight / tanHalf, halfWidth / (tanHalf * _aspect));
        float frontZ = Framing == CameraFraming.Bust ? _headMax.Z : _bodyMax.Z;
        distance = MathF.Max(distance, frontZ - target.Z + 0.05f);

        float drift = (reduceMotion || still) ? 0f : 1f;
        float t = double.IsFinite(timeSeconds) ? (float)(timeSeconds % 10000.0) : 0f;
        float scale = halfHeight * 2f;
        float dx = drift * scale * 0.012f * (MathF.Sin(t * 0.21f) + 0.4f * MathF.Sin(t * 0.077f + 1.3f));
        float dy = drift * scale * 0.006f * MathF.Sin(t * 0.13f + 0.7f);
        DriftX = dx;

        // slightly low camera looking a touch down at full body (floor visible), level for the bust
        // full body: camera a little above the target looking slightly down, so the floor glow reads as an ellipse
        float elevation = Framing switch { CameraFraming.FullBody => 0.16f * distance, CameraFraming.ThreeQuarter => 0.07f * distance, _ => 0f };
        var eye = target + new Vector3(dx, dy + elevation, distance);
        var look = target + new Vector3(dx * 0.35f, dy * 0.5f, 0f);
        Position = eye;
        Target = look;
        View = Matrix4x4.CreateLookAt(eye, look, Vector3.UnitY);
        Projection = Matrix4x4.CreatePerspectiveFieldOfView(fov, _aspect, MathF.Max(0.01f, distance * 0.05f), distance + bodyH * 3f + 5f);
    }

    /// <summary>Pixel rectangle (x, y, w, h) of the head bounds projected with the current matrices (for the 512 px face-crop check).</summary>
    public (int X, int Y, int Width, int Height) ProjectHeadRect(int viewportWidth, int viewportHeight)
    {
        var vp = ViewProjection;
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        for (int c = 0; c < 8; c++)
        {
            var p = new Vector3((c & 1) == 0 ? _headMin.X : _headMax.X, (c & 2) == 0 ? _headMin.Y : _headMax.Y, (c & 4) == 0 ? _headMin.Z : _headMax.Z);
            var clip = Vector4.Transform(new Vector4(p, 1f), vp);
            if (clip.W <= 1e-6f) continue;
            float sx = (clip.X / clip.W * 0.5f + 0.5f) * viewportWidth;
            float sy = (0.5f - clip.Y / clip.W * 0.5f) * viewportHeight;
            x0 = MathF.Min(x0, sx); y0 = MathF.Min(y0, sy); x1 = MathF.Max(x1, sx); y1 = MathF.Max(y1, sy);
        }
        if (x1 < x0) return (0, 0, 0, 0);
        return ((int)MathF.Floor(x0), (int)MathF.Floor(y0), (int)MathF.Ceiling(x1 - x0), (int)MathF.Ceiling(y1 - y0));
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
