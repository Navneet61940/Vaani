using System.Numerics;
using System.Runtime.InteropServices;

namespace VAANI.Render.Model;

/// <summary>GPU vertex for the skinned avatar pass. Layout is fixed (64 bytes) and mirrored by the D3D11 input layout.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SkinnedVertex
{
    public Vector3 Position;   // offset 0   POSITION     R32G32B32_Float
    public Vector3 Normal;     // offset 12  NORMAL       R32G32B32_Float
    public Vector2 TexCoord;   // offset 24  TEXCOORD0    R32G32_Float
    public uint Joint0;        // offset 32  BLENDINDICES R32G32B32A32_UInt
    public uint Joint1;
    public uint Joint2;
    public uint Joint3;
    public Vector4 Weights;    // offset 48  BLENDWEIGHT  R32G32B32A32_Float (sums to 1 for skinned vertices)
    public const int SizeInBytes = 64;
}
