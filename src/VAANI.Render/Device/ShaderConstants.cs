using System.Numerics;
using System.Runtime.InteropServices;

namespace VAANI.Render.Device;

/// <summary>
/// Per-frame constants, mirrored by <c>cbuffer FrameConstants : register(b0)</c> in <see cref="Shaders.AvatarShaderSource"/>.
/// 224 bytes, every field on HLSL 16-byte packing boundaries. Matrices are System.Numerics row-vector matrices and the
/// HLSL declares them row_major, so they are uploaded as-is (never transposed).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct FrameConstants
{
    public Matrix4x4 View;
    public Matrix4x4 Projection;
    public Vector3 CameraPosition;
    public float TimeSeconds;
    /// <summary>Unit vector from the surface TOWARD the key light (world space).</summary>
    public Vector3 KeyLightDirection;
    public float RimPower;
    /// <summary>Fresnel rim colour at moderate grazing (#0B3CF2).</summary>
    public Vector4 RimColor;
    /// <summary>Fresnel rim colour at full grazing (#5B7BFF).</summary>
    public Vector4 RimColorHi;
    /// <summary>Warm accent hint near grazing on the light side (#FF8F3C).</summary>
    public Vector4 AccentColor;
    public float RimStrength;
    public float AccentStrength;
    public float AmbientStrength;
    public float Pad0;

    public const int SizeInBytes = 224;

    /// <summary>Brand violet #0B3CF2.</summary>
    public static readonly Vector4 BrandRim = Hex(0x0B, 0x3C, 0xF2);
    /// <summary>Brand violet light #5B7BFF.</summary>
    public static readonly Vector4 BrandRimHi = Hex(0x5B, 0x7B, 0xFF);
    /// <summary>Warm accent #FF8F3C.</summary>
    public static readonly Vector4 BrandAccent = Hex(0xFF, 0x8F, 0x3C);

    /// <summary>Brand hologram-lit defaults: soft key light from upper-front-left, blue fresnel rim, faint warm accent.</summary>
    public static FrameConstants Default(Matrix4x4 view, Matrix4x4 projection, Vector3 cameraPosition) => new()
    {
        View = view,
        Projection = projection,
        CameraPosition = cameraPosition,
        TimeSeconds = 0f,
        KeyLightDirection = Vector3.Normalize(new Vector3(-0.45f, 0.55f, 0.70f)),
        RimPower = 2.2f,
        RimColor = BrandRim,
        RimColorHi = BrandRimHi,
        AccentColor = BrandAccent,
        RimStrength = 1.15f,
        AccentStrength = 0.16f,
        AmbientStrength = 0.38f,
        Pad0 = 0f,
    };

    private static Vector4 Hex(byte r, byte g, byte b) => new(r / 255f, g / 255f, b / 255f, 1f);
}

/// <summary>Per-draw material constants, mirrored by <c>cbuffer MaterialConstants : register(b1)</c>. 32 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct MaterialConstants
{
    public Vector4 BaseColorFactor;
    /// <summary>1 when a base colour texture is bound; <see cref="AvatarDrawPass.Draw"/> sets it from the texture argument.</summary>
    public int HasBaseColorTexture;
    /// <summary>Morph targets of the mesh; <see cref="AvatarDrawPass.Draw"/> fills it from the mesh (0 = morph blend skipped).</summary>
    public int MorphTargetCount;
    public int Pad0;
    public int Pad1;

    public const int SizeInBytes = 32;

    public static MaterialConstants FromBaseColor(Vector4 baseColorFactor) => new() { BaseColorFactor = baseColorFactor };
}
