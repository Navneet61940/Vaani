using System.Numerics;
using VAANI.Render.Model;

namespace VAANI.Render.Vrm;

/// <summary>
/// One skin: palette slot j is driven by node <see cref="JointNodes"/>[j]; palette[j] = InverseBindMatrices[j] * World[JointNodes[j]]
/// (row-vector convention). <see cref="IsRigidAttachment"/> = true for a synthetic one-joint skin the loader creates for an
/// unskinned mesh node (vertices baked with the node's rest world matrix, so the mesh follows that node rigidly).
/// </summary>
public sealed record VrmSkin(int[] JointNodes, Matrix4x4[] InverseBindMatrices, bool IsRigidAttachment);

/// <summary>A glTF mesh: name and morph target names (all its primitives share the same targets, glTF rule).</summary>
public sealed record VrmMeshInfo(int MeshIndex, string Name, IReadOnlyList<string> MorphTargetNames);

/// <summary>
/// One drawable primitive in glTF FILE space (bind space for skinned meshes). Joint0..3 of <see cref="Vertices"/> index into the
/// palette of <see cref="SkinIndex"/>. <see cref="Morphs"/> deltas are dense [target * VertexCount + vertex] (null: no targets).
/// </summary>
public sealed record VrmPrimitive(
    int MeshIndex,
    int NodeIndex,
    int SkinIndex,
    int MaterialIndex,
    SkinnedVertex[] Vertices,
    uint[] Indices,
    MorphTargetSet? Morphs,
    AvatarMaterialTag Tag)
{
    public int MorphTargetCount => Morphs?.Count ?? 0;
}

/// <summary>Material facts the renderer uses. Textures are never decoded (hologram look ignores them).</summary>
public sealed record VrmMaterial(int Index, string Name, Vector4 BaseColorFactor, Vector3 EmissiveFactor, string AlphaMode, bool DoubleSided, bool IsMToon);

/// <summary>Counts for diagnostics and limit checks.</summary>
public sealed record VrmModelCounts(
    long FileBytes, int Nodes, int Meshes, int Primitives, int Skins, int MaxJointsPerSkin, int Materials, int Textures,
    int Vertices, int Triangles, int MaxMorphTargetsPerMesh, long MorphDeltaBytes, int Expressions, int SpringJoints, int Colliders,
    int NodeConstraints);

/// <summary>
/// A loaded VRM 0.x / 1.0 model (CPU only; immutable after load). Load with <see cref="VrmLoader.Load"/>.
/// <para>Coordinate frames: geometry and nodes are in glTF FILE space. <see cref="FileToScene"/> turns file space into SCENE space
/// (identity for VRM 1.0; 180 degrees about Y for VRM 0.x), so in scene space every model faces +Z, +Y is up and +X is the
/// avatar's own LEFT. <see cref="VrmScene"/> applies it to all world matrices.</para>
/// </summary>
public sealed class VrmModel
{
    public required string SourcePath { get; init; }
    public required string Sha256 { get; init; }
    public required VrmSpecVersion Spec { get; init; }
    public required VrmMeta Meta { get; init; }
    public required VrmHumanoid Humanoid { get; init; }
    public required ExpressionSet Expressions { get; init; }
    public required VrmLookAt LookAt { get; init; }
    public required VrmSpringBoneData SpringBones { get; init; }
    public required IReadOnlyList<VrmNodeConstraint> NodeConstraints { get; init; }
    /// <summary>All glTF nodes (list index == glTF node index) with local rest TRS.</summary>
    public required IReadOnlyList<SkeletonNode> Nodes { get; init; }
    /// <summary>Every node exactly once, parents before children (depth-first pre-order: a subtree is a contiguous range).</summary>
    public required int[] TopologicalOrder { get; init; }
    /// <summary>SubtreeEnd[k] = exclusive end, in <see cref="TopologicalOrder"/> positions, of the subtree that starts at position k.</summary>
    public required int[] SubtreeEnd { get; init; }
    public required IReadOnlyList<VrmMeshInfo> Meshes { get; init; }
    public required IReadOnlyList<VrmSkin> Skins { get; init; }
    public required IReadOnlyList<VrmPrimitive> Primitives { get; init; }
    public required IReadOnlyList<VrmMaterial> Materials { get; init; }
    public required VrmModelCounts Counts { get; init; }
    /// <summary>Rotation from file space to scene space (identity for 1.0, 180 deg about Y for 0.x).</summary>
    public required Quaternion FileToScene { get; init; }
    /// <summary>Scene-space bounds of all vertices at rest.</summary>
    public required Vector3 RestBoundsMin { get; init; }
    public required Vector3 RestBoundsMax { get; init; }
    /// <summary>Honest load notes: things parsed but not applied (material binds, 0.x lookAt curves, ...), tag table, gaps.</summary>
    public required IReadOnlyList<string> Notes { get; init; }
}
