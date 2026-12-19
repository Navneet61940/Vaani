namespace VAANI.Render.Model;

/// <summary>
/// One drawable triangle list in MODEL space.
/// <para>Skinned (<see cref="IsSkinned"/> = true): positions/normals are the glTF bind-space values (the skinned mesh node's own
/// transform is ignored, per glTF), Joint0..3 are palette slots (= skin joint indices), Weights are the 4 largest influences
/// renormalised to sum 1.</para>
/// <para>Unskinned (<see cref="IsSkinned"/> = false): the primitive is attached rigidly to its mesh node N. Every vertex has
/// Joint0..3 = the palette slot of N and Weights = (1,0,0,0). Positions/normals are baked so that the rest-pose palette
/// reproduces the node's rest world placement; when N is animated the primitive follows it (see <see cref="GltfAvatarLoader"/>).</para>
/// </summary>
public sealed record AvatarPrimitive(SkinnedVertex[] Vertices, uint[] Indices, int MaterialIndex, MorphTargetSet? Morphs, bool IsSkinned)
{
    /// <summary>glTF node index of the node that instantiates this primitive's mesh.</summary>
    public int NodeIndex { get; init; } = -1;
    /// <summary>glTF mesh name (empty when the mesh has none).</summary>
    public string MeshName { get; init; } = string.Empty;
    /// <summary>True when the file had no NORMAL attribute and the loader computed area-weighted smooth normals from the triangles.</summary>
    public bool NormalsGenerated { get; init; }
    /// <summary>False when the file had no TEXCOORD_0 (TexCoord is then (0,0) for every vertex; no texture is sampled in that case).</summary>
    public bool HasTexCoords { get; init; }
    /// <summary>Vertices of this primitive that had more than 4 non-zero influences before truncation.</summary>
    public int VerticesWithMoreThan4Influences { get; init; }
    /// <summary>Largest per-vertex total weight dropped by the top-4 truncation (fraction of that vertex's original weight sum).</summary>
    public float MaxDroppedInfluenceWeight { get; init; }
    /// <summary>Largest |sum of the file's weights - 1| over this primitive's skinned vertices, before renormalisation (0 for unskinned).</summary>
    public float MaxWeightSumError { get; init; }
}
