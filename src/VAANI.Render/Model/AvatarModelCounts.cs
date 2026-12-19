namespace VAANI.Render.Model;

/// <summary>
/// Measured counts of a loaded avatar.
/// <list type="bullet">
/// <item>NodeCount: all glTF nodes. MeshCount: glTF meshes. SkinnedMeshCount: distinct meshes instantiated by a node that has a skin.</item>
/// <item>PrimitiveCount / VertexCount / TriangleCount: over the drawn primitive instances (= <see cref="AvatarModel.Primitives"/>).</item>
/// <item>JointCount: glTF skin joints (unskinned-mesh attachment slots are not counted). MorphTargetCount: distinct morph target names.</item>
/// <item>MaterialCount / TextureCount / AnimationCount: glTF logical counts.</item>
/// <item>VerticesWithMoreThan4Influences: vertices that had more than 4 non-zero (joint-merged) influences before top-4 truncation.</item>
/// <item>MaxDroppedInfluenceWeight: the largest per-vertex TOTAL weight the truncation dropped, as a fraction of that vertex's original weight sum (0 when nothing was dropped).</item>
/// </list>
/// </summary>
public sealed record AvatarModelCounts(
    int NodeCount,
    int MeshCount,
    int SkinnedMeshCount,
    int PrimitiveCount,
    int JointCount,
    int MorphTargetCount,
    int AnimationCount,
    int MaterialCount,
    int TextureCount,
    int VertexCount,
    int TriangleCount,
    int VerticesWithMoreThan4Influences,
    float MaxDroppedInfluenceWeight);
