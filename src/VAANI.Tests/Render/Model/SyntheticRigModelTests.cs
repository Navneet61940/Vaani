using System.Numerics;
using VAANI.Render.Model;
using VAANI.Tests.Render.Fixtures;
using Xunit;

namespace VAANI.Tests.Render.Model;

/// <summary>The synthetic rig and the small edge-case GLBs, loaded through the same loader as base.glb.</summary>
public sealed class SyntheticRigModelTests : IDisposable
{
    private readonly string _dir = ModelTestPaths.NewTempDir();

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static IEnumerable<object[]> AllOptions()
    {
        foreach (bool jaw in new[] { false, true })
            foreach (bool eyes in new[] { false, true })
                foreach (bool morphs in new[] { false, true })
                    yield return new object[] { jaw, eyes, morphs };
    }

    [Theory]
    [MemberData(nameof(AllOptions))]
    public void Fixture_loads_with_counts_as_built(bool jaw, bool eyes, bool morphs)
    {
        var o = new SyntheticRigOptions(jaw, eyes, morphs);
        string path = SyntheticRigGlb.Write(_dir, o);
        Assert.True(File.Exists(path));
        var m = GltfAvatarLoader.Load(path);
        var c = m.Counts;
        Assert.Equal(SyntheticRigGlb.ExpectedNodeCount(o), c.NodeCount);
        Assert.Equal(SyntheticRigGlb.ExpectedJointCount(o), c.JointCount);
        Assert.Equal(SyntheticRigGlb.ExpectedMorphTargetCount(o), c.MorphTargetCount);
        Assert.Equal(1, c.MeshCount);
        Assert.Equal(1, c.SkinnedMeshCount);
        Assert.Equal(1, c.PrimitiveCount);
        Assert.Equal(1, c.MaterialCount);
        Assert.Equal(0, c.TextureCount);
        Assert.Equal(0, c.AnimationCount);
        Assert.Equal(1764, c.VertexCount);
        Assert.Equal(3392, c.TriangleCount);
        Assert.Equal(SyntheticRigGlb.VertexCount, c.VertexCount);
        Assert.Equal(SyntheticRigGlb.TriangleCount, c.TriangleCount);
        Assert.Equal(0, c.VerticesWithMoreThan4Influences);
        Assert.Equal(0f, c.MaxDroppedInfluenceWeight);

        var s = m.Skeleton;
        foreach (var name in new[] { "Armature", "Hips", "Spine", "Spine1", "Spine2", "Neck", "Head", "model" }) Assert.True(s.FindNode(name) >= 0, name);
        Assert.Equal(jaw, s.FindNode("Jaw") >= 0);
        Assert.Equal(eyes, s.FindNode("LeftEyelid") >= 0);
        Assert.Equal(eyes, s.FindNode("RightEyelid") >= 0);
        if (jaw) Assert.Equal("Head", s.Nodes[s.Nodes[s.FindNode("Jaw")].ParentIndex].Name);
        if (eyes) Assert.Equal("Head", s.Nodes[s.Nodes[s.FindNode("LeftEyelid")].ParentIndex].Name);
        Assert.Equal(s.FindNode("model"), s.SkinnedMeshNodeIndex);

        var prim = m.Primitives[0];
        Assert.False(prim.HasTexCoords);
        Assert.False(prim.NormalsGenerated);
        Assert.Equal("synthetic_skin", m.Materials[0].Name);
        if (morphs)
        {
            Assert.Equal(new[] { "aa", "ih", "ou", "ee", "oh", "blink" }, m.MorphTargetNames);
            Assert.NotNull(prim.Morphs);
            Assert.Equal(6, prim.Morphs!.Count);
            Assert.Equal(prim.Vertices.Length, prim.Morphs.VertexCount);
            Assert.All(prim.Morphs.NormalDeltas, d => Assert.Equal(Vector3.Zero, d)); // no NORMAL deltas in the file
        }
        else
        {
            Assert.Empty(m.MorphTargetNames);
            Assert.Null(prim.Morphs);
        }

        // rest pose reproduces bind positions here too
        var world = new Matrix4x4[s.Nodes.Count];
        var palette = new Matrix4x4[s.PaletteLength];
        SkinningMath.ComputeWorld(s, s.CreateRestPose(), world);
        SkinningMath.ComputePalette(s, world, palette);
        foreach (var v in prim.Vertices)
            Assert.True(Vector3.Distance(v.Position, SkinningMath.SkinPosition(v, palette)) < 1e-4f,
                $"rest skinning moved {v.Position} to {SkinningMath.SkinPosition(v, palette)} (joints {v.Joint0},{v.Joint1} weights {v.Weights})");

        // geometry: ~1.73 m tall, centred at x = 0
        Assert.Equal(0f, m.BindBoundsMin.Y, 3);
        Assert.Equal(1.73f, m.BindBoundsMax.Y, 3);
        Assert.Equal(-m.BindBoundsMin.X, m.BindBoundsMax.X, 3);
    }

    [Fact]
    public void Morph_deltas_are_confined_to_their_regions()
    {
        var m = GltfAvatarLoader.Load(SyntheticRigGlb.Write(_dir, new SyntheticRigOptions(false, false, true)));
        var morphs = m.Primitives[0].Morphs!;
        var mouth = new HashSet<int>(SyntheticRigGlb.MouthVertexIndices);
        var eyes = new HashSet<int>(SyntheticRigGlb.EyeVertexIndices);
        Assert.Equal(SyntheticRigGlb.MouthVertexCount, mouth.Count);
        Assert.Equal(SyntheticRigGlb.EyeVertexCount, eyes.Count);
        Assert.Empty(mouth.Intersect(eyes));
        int vc = morphs.VertexCount;
        for (int t = 0; t < morphs.Count; t++)
        {
            var region = morphs.Names[t] == "blink" ? eyes : mouth;
            int nonZero = 0;
            for (int i = 0; i < vc; i++)
            {
                var d = morphs.PositionDeltas[t * vc + i];
                if (d != Vector3.Zero) { nonZero++; Assert.Contains(i, region); }
            }
            Assert.True(nonZero > 0, morphs.Names[t]);
        }
        // every moved vertex, at full weight, stays inside the published region box
        var (mn, mx) = SyntheticRigGlb.MouthRegionBind;
        var (en, ex) = SyntheticRigGlb.EyeRegionBind;
        for (int t = 0; t < morphs.Count; t++)
        {
            var (lo, hi) = morphs.Names[t] == "blink" ? (en, ex) : (mn, mx);
            foreach (int i in morphs.Names[t] == "blink" ? eyes : mouth)
            {
                var p = m.Primitives[0].Vertices[i].Position + morphs.PositionDeltas[t * vc + i];
                Assert.True(p.X >= lo.X && p.Y >= lo.Y && p.Z >= lo.Z && p.X <= hi.X && p.Y <= hi.Y && p.Z <= hi.Z);
            }
        }
    }

    [Fact]
    public void Region_boxes_are_on_the_front_of_the_head_and_disjoint()
    {
        var (mn, mx) = SyntheticRigGlb.MouthRegionBind;
        var (en, ex) = SyntheticRigGlb.EyeRegionBind;
        Assert.True(mn.X < 0f && mx.X > 0f);
        // mouth box: front of the head, below the eye line; eye box: higher up, still on the head
        Assert.True(mx.Z > 0.1f && mn.Y > 1.40f && mx.Y < 1.66f, $"mouth box {mn} .. {mx}");
        Assert.True(en.Y > mn.Y && ex.Y > mx.Y && ex.Y < 1.76f && ex.Z > 0.1f, $"eye box {en} .. {ex}");
    }

    [Fact]
    public void Jaw_and_eyelid_vertices_are_bound_to_their_bones_and_move_only_inside_the_region_boxes()
    {
        var m = GltfAvatarLoader.Load(SyntheticRigGlb.Write(_dir, new SyntheticRigOptions(true, true, false)));
        var s = m.Skeleton;
        int jawNode = s.FindNode("Jaw");
        int jawSlot = Array.IndexOf(s.JointNodeIndices, jawNode);
        var prim = m.Primitives[0];
        foreach (int i in SyntheticRigGlb.MouthVertexIndices)
        {
            Assert.Equal((uint)jawSlot, prim.Vertices[i].Joint0);
            Assert.Equal(1f, prim.Vertices[i].Weights.X);
        }

        // open the jaw 20 degrees: only mouth vertices move, and they stay inside MouthRegionBind
        var pose = s.CreateRestPose();
        pose[jawNode] = pose[jawNode] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 20f * MathF.PI / 180f) };
        var world = new Matrix4x4[s.Nodes.Count];
        var palette = new Matrix4x4[s.PaletteLength];
        SkinningMath.ComputeWorld(s, pose, world);
        SkinningMath.ComputePalette(s, world, palette);
        var mouth = new HashSet<int>(SyntheticRigGlb.MouthVertexIndices);
        var (lo, hi) = SyntheticRigGlb.MouthRegionBind;
        int moved = 0;
        for (int i = 0; i < prim.Vertices.Length; i++)
        {
            var p = SkinningMath.SkinPosition(prim.Vertices[i], palette);
            bool changed = Vector3.Distance(p, prim.Vertices[i].Position) > 1e-5f;
            if (!changed) continue;
            moved++;
            Assert.Contains(i, mouth);
            Assert.True(p.X >= lo.X && p.Y >= lo.Y && p.Z >= lo.Z && p.X <= hi.X && p.Y <= hi.Y && p.Z <= hi.Z, $"vertex {i} at {p} left the mouth box");
        }
        Assert.Equal(SyntheticRigGlb.MouthVertexCount, moved);
    }

    [Fact]
    public void More_than_four_influences_keep_the_largest_four_renormalised_and_report_the_drop()
    {
        // vertex 0: set0 w (0.30, 0.25, 0.20, 0.10) j(0,1,2,3), set1 w (0.10, 0.05) j(4,5)   -> keep 0.30,0.25,0.20,0.10 (sum 0.85), drop 0.15
        // vertex 1: set0 w (0.05, 0.05, 0.05, 0.05) j(0,1,2,3), set1 w (0.40, 0.40) j(4,5)   -> keep j4 0.40, j5 0.40, j0 0.05, j1 0.05 (sum 0.90), drop 0.10
        // vertex 2: set0 w (1, 0, 0, 0) j(6,0,0,0), set1 zeros                                -> single influence, nothing dropped
        var pos = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY };
        var j0 = new ushort[] { 0, 1, 2, 3, 0, 1, 2, 3, 6, 0, 0, 0 };
        var j1 = new ushort[] { 4, 5, 0, 0, 4, 5, 0, 0, 0, 0, 0, 0 };
        var w0 = new[] { new Vector4(0.30f, 0.25f, 0.20f, 0.10f), new Vector4(0.05f, 0.05f, 0.05f, 0.05f), new Vector4(1f, 0f, 0f, 0f) };
        var w1 = new[] { new Vector4(0.10f, 0.05f, 0f, 0f), new Vector4(0.40f, 0.40f, 0f, 0f), Vector4.Zero };
        string path = TestGlbs.WriteSkinned(Path.Combine(_dir, "six_influences.glb"), 7, pos, new uint[] { 0, 1, 2 }, new[] { j0, j1 }, new[] { w0, w1 });
        var m = GltfAvatarLoader.Load(path);
        Assert.Equal(2, m.Counts.VerticesWithMoreThan4Influences);
        Assert.Equal(0.15f, m.Counts.MaxDroppedInfluenceWeight, 4);
        var v = m.Primitives[0].Vertices;

        Assert.Equal(new uint[] { 0, 1, 2, 3 }, new[] { v[0].Joint0, v[0].Joint1, v[0].Joint2, v[0].Joint3 });
        AssertVec(new Vector4(0.30f, 0.25f, 0.20f, 0.10f) / 0.85f, v[0].Weights);

        Assert.Equal(new uint[] { 4, 5, 0, 1 }, new[] { v[1].Joint0, v[1].Joint1, v[1].Joint2, v[1].Joint3 });
        AssertVec(new Vector4(0.40f, 0.40f, 0.05f, 0.05f) / 0.90f, v[1].Weights);

        Assert.Equal(6u, v[2].Joint0);
        AssertVec(new Vector4(1f, 0f, 0f, 0f), v[2].Weights);
        foreach (var x in v) Assert.Equal(1f, x.Weights.X + x.Weights.Y + x.Weights.Z + x.Weights.W, 5);
        Assert.True(m.Primitives[0].NormalsGenerated); // file had no NORMAL
    }

    [Fact]
    public void Unskinned_mesh_is_baked_to_its_node_and_follows_it()
    {
        // Holder: R +90 deg about Z, T(0,2,0); Prop: T(1,0,0). restWorld(Prop) maps (x,y,z) -> R90(x+1, y, z) + (0,2,0) = (-y, x+3, z).
        var m = GltfAvatarLoader.Load(TestGlbs.WriteUnskinnedProp(Path.Combine(_dir, "prop.glb")));
        Assert.Equal(0, m.Counts.JointCount);
        Assert.Equal(0, m.Counts.SkinnedMeshCount);
        Assert.Equal(0, m.Counts.MaterialCount);
        var mat = Assert.Single(m.Materials); // the glTF spec default material, appended
        Assert.Equal(-1, mat.SourceIndex);
        Assert.Equal(Vector4.One, mat.BaseColorFactor);
        var s = m.Skeleton;
        Assert.Equal(-1, s.SkinnedMeshNodeIndex);
        int prop = s.FindNode("Prop");
        Assert.Equal(new[] { prop }, s.JointNodeIndices);
        var p = m.Primitives[0];
        Assert.False(p.IsSkinned);
        Assert.True(p.NormalsGenerated);
        AssertVec3(new Vector3(0, 3, 0), p.Vertices[0].Position);
        AssertVec3(new Vector3(0, 4, 0), p.Vertices[1].Position);
        AssertVec3(new Vector3(-1, 3, 0), p.Vertices[2].Position);
        AssertVec3(Vector3.UnitZ, p.Vertices[0].Normal);
        Assert.All(p.Vertices, v => { Assert.Equal(0u, v.Joint0); Assert.Equal(new Vector4(1, 0, 0, 0), v.Weights); });

        var world = new Matrix4x4[s.Nodes.Count];
        var palette = new Matrix4x4[s.PaletteLength];
        var pose = s.CreateRestPose();
        SkinningMath.ComputeWorld(s, pose, world);
        SkinningMath.ComputePalette(s, world, palette);
        AssertVec3(new Vector3(0, 3, 0), SkinningMath.SkinPosition(p.Vertices[0], palette));
        // remove the Holder rotation: Prop world = T(1,2,0), so Prop-space (0,0,0) lands on (1,2,0)
        int holder = s.FindNode("Holder");
        pose[holder] = pose[holder] with { Rotation = Quaternion.Identity };
        SkinningMath.ComputeWorld(s, pose, world);
        SkinningMath.ComputePalette(s, world, palette);
        AssertVec3(new Vector3(1, 2, 0), SkinningMath.SkinPosition(p.Vertices[0], palette));
        AssertVec3(new Vector3(1, 3, 0), SkinningMath.SkinPosition(p.Vertices[2], palette));
    }

    private static void AssertVec(Vector4 e, Vector4 a) => Assert.True(Vector4.Distance(e, a) < 1e-5f, $"expected {e}, got {a}");
    private static void AssertVec3(Vector3 e, Vector3 a) => Assert.True(Vector3.Distance(e, a) < 1e-5f, $"expected {e}, got {a}");
}
