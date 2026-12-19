using System.Numerics;
using System.Security.Cryptography;
using VAANI.Render.Model;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Render.Model;

/// <summary>The owner's avatar asset, loaded through the real loader. Expected values are the ones measured from the GLB JSON on 2026-12-12.</summary>
public sealed class BaseGlbModelTests
{
    private static readonly Lazy<AvatarModel> Model = new(() => GltfAvatarLoader.Load(ModelTestPaths.BaseGlb));
    private readonly ITestOutputHelper _out;

    public BaseGlbModelTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void Counts_match_the_measured_asset()
    {
        var c = Model.Value.Counts;
        _out.WriteLine(c.ToString());
        Assert.Equal(54, c.NodeCount);
        Assert.Equal(52, c.JointCount);
        Assert.Equal(1, c.MeshCount);
        Assert.Equal(1, c.SkinnedMeshCount);
        Assert.Equal(1, c.PrimitiveCount);
        Assert.Equal(0, c.MorphTargetCount);
        Assert.Equal(0, c.AnimationCount);
        Assert.Equal(1, c.MaterialCount);
        Assert.Equal(0, c.TextureCount);
        Assert.Equal(7025, c.VertexCount);
        Assert.Equal(8499, c.TriangleCount);
        Assert.True(c.VerticesWithMoreThan4Influences >= 0);
        Assert.InRange(c.MaxDroppedInfluenceWeight, 0f, 1f);
        if (c.VerticesWithMoreThan4Influences == 0) Assert.Equal(0f, c.MaxDroppedInfluenceWeight);
        else Assert.True(c.MaxDroppedInfluenceWeight > 0f);
        Assert.Empty(Model.Value.MorphTargetNames);
        Assert.Empty(Model.Value.AnimationNames);
    }

    [Fact]
    public void Every_vertex_has_4_weights_summing_to_one_on_valid_joints()
    {
        var m = Model.Value;
        var prim = Assert.Single(m.Primitives);
        Assert.True(prim.IsSkinned);
        Assert.Null(prim.Morphs);
        Assert.True(prim.HasTexCoords);
        Assert.False(prim.NormalsGenerated);
        Assert.Equal(m.Counts.VerticesWithMoreThan4Influences, prim.VerticesWithMoreThan4Influences);
        _out.WriteLine($"VerticesWithMoreThan4Influences {prim.VerticesWithMoreThan4Influences}, MaxDroppedInfluenceWeight {prim.MaxDroppedInfluenceWeight:F6}, " +
                       $"max |file weight sum - 1| {prim.MaxWeightSumError:E3}");
        // measured 2026-12-12: 0.064 (Blender export; this is why SharpGLTF Strict validation rejects the file and the loader reads
        // with TryFix + its own checks). Weights are renormalised after top-4 selection, so the GPU sees sums of exactly 1.
        Assert.InRange(prim.MaxWeightSumError, 0f, 0.1f);
        Assert.Equal(8499 * 3, prim.Indices.Length);
        uint jc = (uint)m.Skeleton.PaletteLength;
        Assert.Equal(52u, jc);
        foreach (var v in prim.Vertices)
        {
            float sum = v.Weights.X + v.Weights.Y + v.Weights.Z + v.Weights.W;
            Assert.InRange(sum, 1f - 1e-4f, 1f + 1e-4f);
            Assert.True(v.Weights.X >= v.Weights.Y && v.Weights.Y >= v.Weights.Z && v.Weights.Z >= v.Weights.W && v.Weights.W >= 0f);
            Assert.True(v.Joint0 < jc && v.Joint1 < jc && v.Joint2 < jc && v.Joint3 < jc);
            Assert.InRange(v.Normal.Length(), 0.99f, 1.01f);
        }
        foreach (uint i in prim.Indices) Assert.True(i < prim.Vertices.Length);
    }

    [Fact]
    public void Sha256_matches_provenance_and_file()
    {
        string line = File.ReadAllLines(ModelTestPaths.Provenance).Single(l => l.StartsWith("sha256:", StringComparison.Ordinal));
        string recorded = line["sha256:".Length..].Trim();
        string actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ModelTestPaths.BaseGlb))).ToLowerInvariant();
        Assert.Equal(recorded, actual);
        Assert.Equal(recorded, Model.Value.Sha256);
        Assert.Equal(715_764, new FileInfo(ModelTestPaths.BaseGlb).Length);
        Assert.Contains("size_bytes: 715764", File.ReadAllText(ModelTestPaths.Provenance));
        Assert.Contains("owner's asset, copied locally, no network", File.ReadAllText(ModelTestPaths.Provenance));
        Assert.Equal(Path.GetFullPath(ModelTestPaths.BaseGlb), Model.Value.SourcePath);
    }

    [Fact]
    public void Skeleton_has_measured_hierarchy_and_no_face_rig()
    {
        var s = Model.Value.Skeleton;
        Assert.Equal(54, s.Nodes.Count);
        Assert.Equal(52, s.JointNodeIndices.Length);
        Assert.Equal(52, s.SkinJointCount);
        Assert.Equal(52, s.SkinnedMeshNodeIndex);
        Assert.Equal("model", s.Nodes[52].Name);
        Assert.Equal("Armature", s.Nodes[53].Name);
        Assert.Equal(-1, s.Nodes[53].ParentIndex);
        Assert.Equal(-1, s.Nodes[52].ParentIndex);
        int hips = s.FindNode("Hips");
        Assert.True(hips >= 0);
        Assert.Equal(53, s.Nodes[hips].ParentIndex);
        int head = s.FindNode("Head");
        Assert.Equal(0, head);
        Assert.Equal("Neck", s.Nodes[s.Nodes[head].ParentIndex].Name);
        Assert.DoesNotContain(s.Nodes, n => n.ParentIndex == head); // Head is a leaf
        foreach (var name in new[] { "Hips", "Spine", "Spine1", "Spine2", "Neck", "Head", "LeftShoulder", "RightShoulder", "LeftArm", "RightArm",
                                     "LeftHandThumb1", "RightHandPinky3", "LeftUpLeg", "RightToeBase" })
            Assert.True(s.FindNode(name) >= 0, name);
        foreach (var name in new[] { "Jaw", "jaw", "LeftEye", "LeftEyelid", "RightEyelid", "head" })
            Assert.Equal(-1, s.FindNode(name));
        Assert.All(s.JointNodeIndices, j => Assert.True(j != 52 && j != 53));

        // topological order: every node once, parents first
        Assert.Equal(54, s.TopologicalOrder.Distinct().Count());
        var position = new int[54];
        for (int k = 0; k < 54; k++) position[s.TopologicalOrder[k]] = k;
        foreach (var n in s.Nodes) if (n.ParentIndex >= 0) Assert.True(position[n.ParentIndex] < position[n.Index]);

        var rest = s.CreateRestPose();
        Assert.Equal(54, rest.Length);
        // Head rest rotation from the JSON: (-0.18474464, 0, 0, 0.98278654)
        Assert.Equal(-0.18474464f, rest[head].Rotation.X, 5);
        Assert.Equal(0.98278654f, rest[head].Rotation.W, 5);
        Assert.Equal(0.20382833f, rest[head].Translation.Y, 5);
        rest[head] = NodeTransform.Identity;
        Assert.NotEqual(NodeTransform.Identity, s.CreateRestPose()[head]); // CreateRestPose returns a fresh copy
    }

    [Fact]
    public void Material_is_the_measured_grey_untextured_material()
    {
        var mat = Assert.Single(Model.Value.Materials);
        Assert.Equal("model", mat.Name);
        Assert.Equal(new Vector4(0.5f, 0.5f, 0.5f, 1f), mat.BaseColorFactor);
        Assert.False(mat.HasBaseColorTexture);
        Assert.False(mat.BaseColorTextureDecoded);
        Assert.True(mat.DoubleSided);
        Assert.Equal(0.05f, mat.MetallicFactor, 4);
        Assert.Equal(0.4f, mat.RoughnessFactor, 4);
        Assert.Equal(0, Model.Value.Primitives[0].MaterialIndex);
    }

    [Fact]
    public void Bind_bounds_match_the_measured_accessor_bounds()
    {
        var m = Model.Value;
        _out.WriteLine($"bind bounds min {m.BindBoundsMin} max {m.BindBoundsMax}");
        Assert.Equal(-0.951f, m.BindBoundsMin.X, 2);
        Assert.Equal(0f, m.BindBoundsMin.Y, 2);
        Assert.Equal(-0.553f, m.BindBoundsMin.Z, 2);
        Assert.Equal(0.951f, m.BindBoundsMax.X, 2);
        Assert.Equal(1.652f, m.BindBoundsMax.Y, 2);
        Assert.Equal(0.553f, m.BindBoundsMax.Z, 2);
    }

    [Fact]
    public void Rest_pose_skinning_reproduces_every_bind_position_and_normal()
    {
        var m = Model.Value;
        var s = m.Skeleton;
        var world = new Matrix4x4[s.Nodes.Count];
        var palette = new Matrix4x4[s.PaletteLength];
        SkinningMath.ComputeWorld(s, s.CreateRestPose(), world);
        SkinningMath.ComputePalette(s, world, palette);
        float worstPos = 0f, worstNrm = 0f;
        foreach (var v in m.Primitives[0].Vertices)
        {
            worstPos = MathF.Max(worstPos, Vector3.Distance(SkinningMath.SkinPosition(v, palette), v.Position));
            worstNrm = MathF.Max(worstNrm, Vector3.Distance(SkinningMath.SkinNormal(v, palette), Vector3.Normalize(v.Normal)));
        }
        _out.WriteLine($"rest-pose skinning: max position error {worstPos:E3} m, max normal error {worstNrm:E3}");
        Assert.True(worstPos <= 1e-3f, $"max position error {worstPos}");
        Assert.True(worstNrm <= 1e-3f, $"max normal error {worstNrm}");
    }

    [Fact]
    public void Per_frame_skinning_paths_allocate_nothing()
    {
        var m = Model.Value;
        var s = m.Skeleton;
        var pose = s.CreateRestPose();
        var world = new Matrix4x4[s.Nodes.Count];
        var palette = new Matrix4x4[s.PaletteLength];
        var verts = m.Primitives[0].Vertices;
        Vector3 sink = Vector3.Zero;
        for (int warm = 0; warm < 3; warm++)
        {
            SkinningMath.ComputeWorld(s, pose, world);
            SkinningMath.ComputePalette(s, world, palette);
            for (int i = 0; i < verts.Length; i++) sink += SkinningMath.SkinPosition(verts[i], palette) + SkinningMath.SkinNormal(verts[i], palette);
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 0; frame < 10; frame++)
        {
            pose[s.FindNode("Head")] = pose[s.FindNode("Head")] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, frame * 0.01f) };
            SkinningMath.ComputeWorld(s, pose, world);
            SkinningMath.ComputePalette(s, world, palette);
            for (int i = 0; i < verts.Length; i++) sink += SkinningMath.SkinPosition(verts[i], palette) + SkinningMath.SkinNormal(verts[i], palette);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.False(float.IsNaN(sink.X));
    }
}
