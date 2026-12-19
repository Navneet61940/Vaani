using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace VAANI.Render.Hologram;

/// <summary>cbuffer HoloFrame : register(b0) (448 bytes). Row-vector matrices uploaded untransposed (HLSL row_major).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HoloFrameConstants
{
    public Matrix4x4 View;
    public Matrix4x4 Projection;
    public Matrix4x4 Mirror;
    public Vector3 CameraPosition;
    public float Time;
    public Vector4 RimColor;
    public Vector4 FillLow;
    public Vector4 FillHigh;
    public Vector4 GlyphColor;
    public Vector4 HairStreak;
    public Vector4 EyeColor;
    public Vector4 RainColor;
    public Vector4 FloorColor;
    public Vector4 Body;
    public Vector4 Fx;
    public Vector4 Viewport;
    public Vector4 RainParams;
    public Vector4 FloorCentre;
    public Vector4 EyeL;
    public Vector4 EyeR;

    public const int SizeInBytes = 448;
}

/// <summary>cbuffer HoloDraw : register(b1) (528 bytes): tag, morph count, vertex count, palette offset + 128 morph weights.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct HoloDrawConstants
{
    public int Tag;
    public int MorphTargetCount;
    public uint MorphVertexCount;
    public uint PaletteOffset;
    public fixed float MorphWeights[HologramRenderer.MaxMorphTargets];

    public const int SizeInBytes = 16 + HologramRenderer.MaxMorphTargets * 4;
}

/// <summary>cbuffer HoloPost : register(b2) (32 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HoloPostConstants
{
    public Vector4 Texel;
    public Vector4 Params;

    public const int SizeInBytes = 32;
}

internal static class HoloLayoutCheck
{
    static HoloLayoutCheck()
    {
        if (Unsafe.SizeOf<HoloFrameConstants>() != HoloFrameConstants.SizeInBytes) throw new InvalidOperationException("HoloFrameConstants layout");
        if (Unsafe.SizeOf<HoloDrawConstants>() != HoloDrawConstants.SizeInBytes) throw new InvalidOperationException("HoloDrawConstants layout");
        if (Unsafe.SizeOf<HoloPostConstants>() != HoloPostConstants.SizeInBytes) throw new InvalidOperationException("HoloPostConstants layout");
    }

    public static void Touch() { }
}
