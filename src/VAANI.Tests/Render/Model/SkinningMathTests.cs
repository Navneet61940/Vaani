using System.Numerics;
using VAANI.Render.Model;
using Xunit;

namespace VAANI.Tests.Render.Model;

/// <summary>
/// Skinning math against values computed BY HAND (row vectors, v' = v * M, world = local * parentWorld, local = S * R * T).
/// <para>Chain: node 0 "J0" (root) rest T(0,1,0); node 1 "J1" child of J0, rest R = +90 deg about Z, T(0,1,0);
/// node 2 "J2" child of J1, rest T(1,0,0). Rotation +90 deg about Z maps (x, y, z) -> (-y, x, z).</para>
/// <para>Rest world: W0 = T(0,1,0); W1 = R90 * T(0,2,0); W2 = T(1,0,0) * W1 = R90 * T(0,3,0) (origin of J2 at (0,3,0)).</para>
/// <para>Inverse binds written out: IBM0 = T(0,-1,0); IBM1 = T(0,-2,0) * R(-90) = rows [0,-1,0,0],[1,0,0,0],[0,0,1,0],[-2,0,0,1];
/// IBM2 = rows [0,-1,0,0],[1,0,0,0],[0,0,1,0],[-3,0,0,1].</para>
/// </summary>
public sealed class SkinningMathTests
{
    private const float Eps = 1e-5f;
    private static readonly Quaternion R90Z = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f);

    private static readonly Matrix4x4 Ibm0 = new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -1, 0, 1);
    private static readonly Matrix4x4 Ibm1 = new(0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, -2, 0, 0, 1);
    private static readonly Matrix4x4 Ibm2 = new(0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, -3, 0, 0, 1);

    private static AvatarSkeleton Chain() => new(
        new[]
        {
            new SkeletonNode(0, "J0", -1, new NodeTransform(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One)),
            new SkeletonNode(1, "J1", 0, new NodeTransform(new Vector3(0, 1, 0), R90Z, Vector3.One)),
            new SkeletonNode(2, "J2", 1, new NodeTransform(new Vector3(1, 0, 0), Quaternion.Identity, Vector3.One)),
        },
        new[] { 0, 1, 2 },
        new[] { Ibm0, Ibm1, Ibm2 },
        skinnedMeshNodeIndex: -1);

    private static void Near(Vector3 expected, Vector3 actual, float eps = Eps)
        => Assert.True(Vector3.Distance(expected, actual) <= eps, $"expected {expected}, got {actual}");

    private static void Near(Matrix4x4 expected, Matrix4x4 actual)
    {
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
                Assert.True(MathF.Abs(expected[r, c] - actual[r, c]) <= Eps, $"M{r + 1}{c + 1}: expected {expected[r, c]}, got {actual[r, c]}");
    }

    private static SkinnedVertex V(Vector3 p, Vector3 n, uint j0, float w0, uint j1 = 0, float w1 = 0f, uint j2 = 0, float w2 = 0f)
        => new() { Position = p, Normal = n, Joint0 = j0, Joint1 = j1, Joint2 = j2, Weights = new Vector4(w0, w1, w2, 0f) };

    [Fact]
    public void NodeTransform_is_scale_then_rotation_then_translation()
    {
        // (1,0,0) * S(2) = (2,0,0); +90 deg about Y maps (x,y,z) -> (z, y, -x) => (0,0,-2); + T(1,2,3) => (1,2,1)
        var t = new NodeTransform(new Vector3(1, 2, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f), new Vector3(2, 2, 2));
        Near(new Vector3(1, 2, 1), Vector3.Transform(Vector3.UnitX, t.ToMatrix()));
        Assert.Equal(Matrix4x4.Identity, NodeTransform.Identity.ToMatrix());
    }

    [Fact]
    public void Rest_world_matrices_match_hand_values_and_IBMs_are_their_inverses()
    {
        var s = Chain();
        var world = new Matrix4x4[3];
        SkinningMath.ComputeWorld(s, s.CreateRestPose(), world);
        Near(new Matrix4x4(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 1, 0, 1), world[0]);
        Near(new Matrix4x4(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0, 2, 0, 1), world[1]);
        Near(new Matrix4x4(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0, 3, 0, 1), world[2]);
        Near(Matrix4x4.Identity, Ibm0 * world[0]);
        Near(Matrix4x4.Identity, Ibm1 * world[1]);
        Near(Matrix4x4.Identity, Ibm2 * world[2]);

        var palette = new Matrix4x4[3];
        SkinningMath.ComputePalette(s, world, palette);
        foreach (var p in palette) Near(Matrix4x4.Identity, p);
    }

    [Fact]
    public void Root_rotation_moves_the_chain_end_to_the_hand_computed_point()
    {
        // pose: J0 gets +90 deg about Z (translation kept). J2 origin: (0,0,0) -> T(1,0,0) -> (1,0,0) -> J1: R90 -> (0,1,0), +(0,1,0)
        // -> (0,2,0) -> J0: R90 -> (-2,0,0), +(0,1,0) -> (-2,1,0).
        var s = Chain();
        var pose = s.CreateRestPose();
        pose[0] = pose[0] with { Rotation = R90Z };
        var world = new Matrix4x4[3];
        var palette = new Matrix4x4[3];
        SkinningMath.ComputeWorld(s, pose, world);
        SkinningMath.ComputePalette(s, world, palette);
        Near(new Vector3(-2, 1, 0), SkinningMath.SkinPosition(V(new Vector3(0, 3, 0), Vector3.UnitY, 2, 1f), palette));
        Near(new Vector3(-2, 1, 0), world[2].Translation);
    }

    [Fact]
    public void Translation_and_rotation_pose_with_blended_two_weight_vertex()
    {
        // pose: J0 T(1,1,0); J1 rotation removed (identity), T(0,1,0); J2 T(1,0,0). Posed world: W0' = T(1,1,0), W1' = T(1,2,0), W2' = T(2,2,0).
        var s = Chain();
        var pose = s.CreateRestPose();
        pose[0] = new NodeTransform(new Vector3(1, 1, 0), Quaternion.Identity, Vector3.One);
        pose[1] = new NodeTransform(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One);
        var world = new Matrix4x4[3];
        var palette = new Matrix4x4[3];
        SkinningMath.ComputeWorld(s, pose, world);
        SkinningMath.ComputePalette(s, world, palette);
        Near(new Vector3(1, 1, 0), world[0].Translation);
        Near(new Vector3(1, 2, 0), world[1].Translation);
        Near(new Vector3(2, 2, 0), world[2].Translation);

        // vertex A = (0,3,0) on J2 only: local (0,0,0) -> W2' -> (2,2,0)
        Near(new Vector3(2, 2, 0), SkinningMath.SkinPosition(V(new Vector3(0, 3, 0), Vector3.UnitY, 2, 1f), palette));

        // vertex B = (1,2,0), 0.25 on J0 + 0.75 on J1:
        //   J0: (1,2,0)*IBM0 = (1,1,0) -> W0' -> (2,2,0)
        //   J1: (1,2,0)*IBM1 = (1*0 + 2*1 - 2, 1*(-1) + 2*0, 0) = (0,-1,0) -> W1' -> (1,1,0)
        //   blend: 0.25*(2,2,0) + 0.75*(1,1,0) = (1.25, 1.25, 0)
        var b = V(new Vector3(1, 2, 0), Vector3.UnitX, 0, 0.25f, 1, 0.75f);
        Near(new Vector3(1.25f, 1.25f, 0), SkinningMath.SkinPosition(b, palette));

        // normal (1,0,0): J0 keeps it (1,0,0); J1: IBM1 rotation row 0 = (0,-1,0), W1' no rotation -> (0,-1,0)
        // blend (0.25, -0.75, 0) / sqrt(0.625) = (0.3162278, -0.9486833, 0)
        Near(new Vector3(0.3162278f, -0.9486833f, 0f), SkinningMath.SkinNormal(b, palette));
    }

    [Fact]
    public void Three_weight_vertex_at_rest_is_unchanged_and_world_respects_parent_order_not_index_order()
    {
        // same chain stored child-first (index 0 = J2, index 2 = J0): the topological order must evaluate parents first.
        var s = new AvatarSkeleton(
            new[]
            {
                new SkeletonNode(0, "J2", 1, new NodeTransform(new Vector3(1, 0, 0), Quaternion.Identity, Vector3.One)),
                new SkeletonNode(1, "J1", 2, new NodeTransform(new Vector3(0, 1, 0), R90Z, Vector3.One)),
                new SkeletonNode(2, "J0", -1, new NodeTransform(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One)),
            },
            new[] { 2, 1, 0 }, new[] { Ibm0, Ibm1, Ibm2 }, -1);
        Assert.Equal(new[] { 2, 1, 0 }, s.TopologicalOrder);
        Assert.Equal(1, s.FindNode("J1"));
        Assert.Equal(-1, s.FindNode("j1"));
        var world = new Matrix4x4[3];
        var palette = new Matrix4x4[3];
        SkinningMath.ComputeWorld(s, s.CreateRestPose(), world);
        Near(new Vector3(0, 3, 0), world[0].Translation);
        SkinningMath.ComputePalette(s, world, palette);
        var v = V(new Vector3(0.3f, 2.5f, -0.2f), Vector3.Normalize(new Vector3(1, 1, 0)), 0, 0.5f, 1, 0.3f, 2, 0.2f);
        Near(v.Position, SkinningMath.SkinPosition(v, palette));
        Near(v.Normal, SkinningMath.SkinNormal(v, palette));
    }

    [Fact]
    public void Too_short_spans_and_bad_hierarchies_are_rejected()
    {
        var s = Chain();
        Assert.Throws<ArgumentException>(() => SkinningMath.ComputeWorld(s, new NodeTransform[2], new Matrix4x4[3]));
        Assert.Throws<ArgumentException>(() => SkinningMath.ComputeWorld(s, new NodeTransform[3], new Matrix4x4[2]));
        Assert.Throws<ArgumentException>(() => SkinningMath.ComputePalette(s, new Matrix4x4[3], new Matrix4x4[2]));
        // cycle 0 -> 1 -> 0
        Assert.Throws<ArgumentException>(() => new AvatarSkeleton(
            new[] { new SkeletonNode(0, "a", 1, NodeTransform.Identity), new SkeletonNode(1, "b", 0, NodeTransform.Identity) },
            Array.Empty<int>(), Array.Empty<Matrix4x4>(), -1));
    }
}
