using System.Numerics;

namespace VAANI.Render.Model;

/// <summary>A loaded avatar: CPU geometry in model space, materials, skeleton/skin and honest counts.</summary>
public sealed class AvatarModel
{
    public AvatarModel(
        string sourcePath,
        string sha256,
        IReadOnlyList<AvatarPrimitive> primitives,
        IReadOnlyList<AvatarMaterial> materials,
        AvatarSkeleton skeleton,
        AvatarModelCounts counts,
        IReadOnlyList<string> morphTargetNames,
        IReadOnlyList<string> animationNames,
        Vector3 bindBoundsMin,
        Vector3 bindBoundsMax)
    {
        SourcePath = sourcePath;
        Sha256 = sha256;
        Primitives = primitives;
        Materials = materials;
        Skeleton = skeleton;
        Counts = counts;
        MorphTargetNames = morphTargetNames;
        AnimationNames = animationNames;
        BindBoundsMin = bindBoundsMin;
        BindBoundsMax = bindBoundsMax;
    }

    /// <summary>Full path the model was loaded from.</summary>
    public string SourcePath { get; }
    /// <summary>Lower-case hex SHA-256 of the file bytes.</summary>
    public string Sha256 { get; }
    public IReadOnlyList<AvatarPrimitive> Primitives { get; }
    /// <summary>glTF materials in glTF order; when some primitive has no material, the glTF spec default material is appended last (SourceIndex -1).</summary>
    public IReadOnlyList<AvatarMaterial> Materials { get; }
    public AvatarSkeleton Skeleton { get; }
    public AvatarModelCounts Counts { get; }
    /// <summary>Distinct morph target names, in order of first appearance (mesh.extras.targetNames when present, else "morph_{i}").</summary>
    public IReadOnlyList<string> MorphTargetNames { get; }
    /// <summary>glTF animation names (an unnamed animation is listed as "animation_{index}"). Clip sampling is not done by the loader.</summary>
    public IReadOnlyList<string> AnimationNames { get; }
    /// <summary>Axis-aligned bounds of all primitive vertex positions in model (bind) space.</summary>
    public Vector3 BindBoundsMin { get; }
    public Vector3 BindBoundsMax { get; }
}
