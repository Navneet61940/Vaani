using System.Numerics;

namespace VAANI.Render.Model;

/// <summary>
/// CPU skinning reference (row-vector convention, v' = v * M). Allocation-free: every method writes into caller-provided spans.
/// <para>World: world[i] = local[i] * world[parent(i)] evaluated in <see cref="AvatarSkeleton.TopologicalOrder"/>.</para>
/// <para>Palette (glTF): palette[j] = InverseBindMatrices[j] * world[JointNodeIndices[j]]. The skinned mesh node's own transform is
/// NOT part of the palette (glTF spec: it is ignored for skinned meshes).</para>
/// </summary>
public static class SkinningMath
{
    public static void ComputeWorld(AvatarSkeleton s, ReadOnlySpan<NodeTransform> localPose, Span<Matrix4x4> world)
    {
        ArgumentNullException.ThrowIfNull(s);
        int n = s.Nodes.Count;
        if (localPose.Length < n) throw new ArgumentException($"localPose has {localPose.Length} entries, skeleton has {n} nodes", nameof(localPose));
        if (world.Length < n) throw new ArgumentException($"world has {world.Length} entries, skeleton has {n} nodes", nameof(world));

        int[] order = s.TopologicalOrder;
        var nodes = s.Nodes;
        for (int k = 0; k < order.Length; k++)
        {
            int i = order[k];
            Matrix4x4 local = localPose[i].ToMatrix();
            int p = nodes[i].ParentIndex;
            world[i] = p < 0 ? local : local * world[p];
        }
    }

    public static void ComputePalette(AvatarSkeleton s, ReadOnlySpan<Matrix4x4> world, Span<Matrix4x4> palette)
    {
        ArgumentNullException.ThrowIfNull(s);
        int[] joints = s.JointNodeIndices;
        Matrix4x4[] ibm = s.InverseBindMatrices;
        if (world.Length < s.Nodes.Count) throw new ArgumentException($"world has {world.Length} entries, skeleton has {s.Nodes.Count} nodes", nameof(world));
        if (palette.Length < joints.Length) throw new ArgumentException($"palette has {palette.Length} entries, skeleton needs {joints.Length}", nameof(palette));
        for (int j = 0; j < joints.Length; j++)
            palette[j] = ibm[j] * world[joints[j]];
    }

    /// <summary>Linear blend skinning of a position with the vertex's 4 influences (zero weights skipped).</summary>
    public static Vector3 SkinPosition(in SkinnedVertex v, ReadOnlySpan<Matrix4x4> palette)
    {
        Vector3 r = Vector3.Zero;
        Vector4 w = v.Weights;
        if (w.X != 0f) r += w.X * Vector3.Transform(v.Position, palette[(int)v.Joint0]);
        if (w.Y != 0f) r += w.Y * Vector3.Transform(v.Position, palette[(int)v.Joint1]);
        if (w.Z != 0f) r += w.Z * Vector3.Transform(v.Position, palette[(int)v.Joint2]);
        if (w.W != 0f) r += w.W * Vector3.Transform(v.Position, palette[(int)v.Joint3]);
        return r;
    }

    /// <summary>
    /// Linear blend skinning of the normal with the upper 3x3 of each palette matrix, then normalised (same as the vertex shader).
    /// Exact for rotations and uniform scale; under non-uniform scale it is the usual LBS approximation (no inverse-transpose).
    /// Returns the zero vector only if the blended normal is degenerate.
    /// </summary>
    public static Vector3 SkinNormal(in SkinnedVertex v, ReadOnlySpan<Matrix4x4> palette)
    {
        Vector3 r = Vector3.Zero;
        Vector4 w = v.Weights;
        if (w.X != 0f) r += w.X * Vector3.TransformNormal(v.Normal, palette[(int)v.Joint0]);
        if (w.Y != 0f) r += w.Y * Vector3.TransformNormal(v.Normal, palette[(int)v.Joint1]);
        if (w.Z != 0f) r += w.Z * Vector3.TransformNormal(v.Normal, palette[(int)v.Joint2]);
        if (w.W != 0f) r += w.W * Vector3.TransformNormal(v.Normal, palette[(int)v.Joint3]);
        float len = r.Length();
        return len > 1e-20f ? r / len : Vector3.Zero;
    }
}
