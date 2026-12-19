using System.Numerics;

namespace VAANI.Render.Model;

/// <summary>
/// Material data the avatar pass uses. Texture images are NOT decoded in this project (no image decoder package; WIC would need
/// Vortice.WIC). When the material has a base colour texture: <see cref="HasBaseColorTexture"/> = true,
/// <see cref="BaseColorTextureDecoded"/> = false and only <see cref="BaseColorFactor"/> is used for shading. No fake texture.
/// </summary>
public sealed record AvatarMaterial(string Name, Vector4 BaseColorFactor, bool HasBaseColorTexture, bool BaseColorTextureDecoded)
{
    /// <summary>glTF material index, or -1 for the glTF spec default material the loader appends for primitives without a material.</summary>
    public int SourceIndex { get; init; } = -1;
    public bool DoubleSided { get; init; }
    public float MetallicFactor { get; init; } = 1f;
    public float RoughnessFactor { get; init; } = 1f;
}
