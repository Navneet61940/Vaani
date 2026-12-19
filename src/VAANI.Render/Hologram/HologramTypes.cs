using System.Numerics;

namespace VAANI.Render.Hologram;

/// <summary>Render quality preset (setting <c>avatar.hologram.quality</c>).</summary>
public enum HologramQuality
{
    /// <summary>No MSAA, 3 bloom levels, 48 rain columns, no reflection pass.</summary>
    Low,
    /// <summary>No MSAA, 4 bloom levels, 96 rain columns, reflection.</summary>
    Medium,
    /// <summary>4x MSAA when supported, 5 bloom levels, 150 rain columns, reflection.</summary>
    High,
}

/// <summary>Presence state shown by the hologram tint (independent of the face emotion).</summary>
public enum HologramMood
{
    /// <summary>Calm blue.</summary>
    Idle,
    /// <summary>Brighter cyan, attentive.</summary>
    Listening,
    /// <summary>Slow violet pulse.</summary>
    Thinking,
    /// <summary>Warm accent pulses driven by the speech envelope.</summary>
    Speaking,
    /// <summary>Amber.</summary>
    Error,
    /// <summary>E-STOP / kill switch engaged: dim red-tinted and still (no flicker, no rain motion, no drift, no wind).</summary>
    Stopped,
}

/// <summary>Camera framing: full body (presence panel, portrait) or bust/face (collapsed chat view).</summary>
public enum CameraFraming
{
    FullBody,
    Bust,
    /// <summary>Top of the hair down to about the knees (wide or short stage). Appended: FullBody/Bust keep their values.</summary>
    ThreeQuarter,
}

/// <summary>
/// What the hologram composites behind the figure. <see cref="Black"/> is the original look and stays the default, so every
/// existing render, selftest and test is unchanged.
/// </summary>
public enum BackgroundMode
{
    /// <summary>Near-black clear with a darkening vignette, alpha 1 (the original output, bit for bit).</summary>
    Black,
    /// <summary>Opaque night gradient that matches the shell window (Night0 #070C26) with a faint Primary/violet centre and a
    /// floor glow; the vignette fades to Night0 instead of black so the stage edge melts into the window. Alpha 1.</summary>
    NightGradient,
    /// <summary>Transparent clear: colour is premultiplied by an alpha derived from the light (rain, floor, figure), so the
    /// frame composites over any window background (a Pbgra32 bitmap keeps it exactly).</summary>
    PremultipliedAlpha,
}

/// <summary>Pure description of the <see cref="BackgroundMode.NightGradient"/> colours (sRGB 0..1), shared by the shader constants and tests.</summary>
public static class HologramBackdrop
{
    /// <summary>Night0 #070C26 as sRGB 0..1.</summary>
    public static readonly Vector3 Night0 = new(0x07 / 255f, 0x0C / 255f, 0x26 / 255f);
    /// <summary>Centre lift behind the figure (Primary #0B3CF2 blended with violet #8B5CFF, kept dim).</summary>
    public static readonly Vector3 Centre = new(0.085f, 0.095f, 0.30f);
    /// <summary>Floor glow under the feet (cyan-blue).</summary>
    public static readonly Vector3 Floor = new(0.06f, 0.16f, 0.30f);

    /// <summary>
    /// The background colour at normalised uv (0..1, y down) before the hologram light is added. Mirrors PSComposite (mode 1):
    /// Night0, a soft elliptical centre lift around (0.5, 0.42) and a floor band near the bottom, fading to pure Night0 at every edge.
    /// </summary>
    public static Vector3 At(float u, float v)
    {
        float dx = (u - 0.5f) / 0.42f, dy = (v - 0.42f) / 0.55f;
        float centre = MathF.Exp(-(dx * dx + dy * dy) * 1.6f) * 0.55f;
        float fx = (u - 0.5f) / 0.36f, fy = (v - 0.93f) / 0.07f;
        float floor = MathF.Exp(-(fx * fx + fy * fy)) * 0.5f;
        float edge = EdgeFade(u, v);
        var c = Night0 + (Centre - Night0) * centre * edge + Floor * floor * edge;
        return Vector3.Clamp(c, Vector3.Zero, Vector3.One);
    }

    /// <summary>1 inside, smoothly 0 at the outer 9 % of every edge (the stage melts into the window there).</summary>
    public static float EdgeFade(float u, float v)
    {
        static float S(float x) { x = Math.Clamp(x / 0.09f, 0f, 1f); return x * x * (3f - 2f * x); }
        return S(u) * S(1f - u) * S(v) * S(1f - v);
    }
}

/// <summary>
/// What a draw is, for the hologram shading. The model adapter maps material / mesh names and expression bindings to this.
/// </summary>
public enum HologramPartTag
{
    /// <summary>Skin / body surface: translucent gradient fill + glyph pattern.</summary>
    Body = 0,
    /// <summary>Face skin (mouth, brows): denser fill + light shading so features stay readable, sparse glyphs.</summary>
    Face = 1,
    /// <summary>Hair: violet strand streaks, stronger rim glow, few glyphs.</summary>
    Hair = 2,
    /// <summary>Eyes (iris / pupil / eye highlight): emissive glow.</summary>
    Eye = 3,
    /// <summary>Clothing / accessories: rendered like the body (bodysuit silhouette).</summary>
    Cloth = 4,
    /// <summary>Eye whites, inner mouth and other non-glowing parts: faint fill only.</summary>
    Other = 5,
    /// <summary>Facial line work drawn as separate meshes (brows, lashes, eyeliner): bright thin strokes so lids, brows and
    /// expressions read through the translucent fill.</summary>
    FaceDetail = 6,
}

/// <summary>User-facing hologram settings.</summary>
public sealed record HologramSettings(HologramQuality Quality = HologramQuality.Medium, bool ReduceMotion = false)
{
    public static HologramSettings Default { get; } = new();

    public int BloomLevels => Quality switch { HologramQuality.Low => 3, HologramQuality.Medium => 4, _ => 5 };
    public int RainColumns => Quality switch { HologramQuality.Low => 48, HologramQuality.Medium => 96, _ => 150 };
    public bool Reflection => Quality != HologramQuality.Low;
    public bool WantsMsaa => Quality == HologramQuality.High;
}

/// <summary>Colours and dynamics of the current frame, evaluated by <see cref="HologramStateTints"/>. All colours linear RGB.</summary>
public readonly record struct HologramTint(
    Vector3 Rim,
    Vector3 FillLow,
    Vector3 FillHigh,
    Vector3 Glyph,
    Vector3 HairStreak,
    Vector3 Eye,
    Vector3 Rain,
    Vector3 Floor,
    float Brightness,
    float Flicker,
    float Glitch,
    float RainSpeed,
    float EyeGlow,
    bool Still);

/// <summary>Timing of the last <see cref="HologramRenderer.EndFrame"/> (CPU side; GPU time is measured by the caller with a flush).</summary>
public readonly record struct HologramFrameStats(int Draws, int Triangles, double CpuMilliseconds);

/// <summary>A hologram resource could not be created or a shader failed to compile; the message is the real cause.</summary>
public sealed class HologramException : Exception
{
    public HologramException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Avatar geometry skinned by someone else (the VRM GPU scene). The hologram renderer binds its own frame / draw constants
/// (b0, b1) and pixel shader; the geometry binds its vertex/index buffers and vertex-shader resources and issues the draw.
/// </summary>
public interface IHologramExternalGeometry
{
    int DrawCount { get; }
    HologramPartTag TagOf(int draw);
    Vortice.Direct3D11.ID3D11VertexShader VertexShader { get; }
    Vortice.Direct3D11.ID3D11InputLayout InputLayout { get; }
    /// <summary>Binds draw <paramref name="draw"/> (IA + VS resources) and draws it; returns its triangle count.</summary>
    int BindAndDraw(Vortice.Direct3D11.ID3D11DeviceContext context, int draw);
}
