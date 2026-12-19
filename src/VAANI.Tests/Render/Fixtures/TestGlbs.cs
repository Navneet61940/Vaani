using System.Numerics;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;

namespace VAANI.Tests.Render.Fixtures;

/// <summary>Small real GLBs (written with SharpGLTF.Core) for loader edge cases the avatar asset cannot cover.</summary>
public static class TestGlbs
{
    /// <summary>One skinned triangle list over a straight chain of <paramref name="jointCount"/> joints (Root > J0 > J1 ...).
    /// <paramref name="jointSets"/>[n] holds 4 ushorts per vertex for JOINTS_n, <paramref name="weightSets"/>[n] one Vector4 per vertex for WEIGHTS_n.</summary>
    public static string WriteSkinned(string path, int jointCount, Vector3[] positions, uint[] indices, ushort[][] jointSets, Vector4[][] weightSets,
        bool validateOnWrite = true)
    {
        var model = ModelRoot.CreateModel();
        var scene = model.UseScene("Scene");
        var parent = scene.CreateNode("Root");
        var joints = new Node[jointCount];
        for (int j = 0; j < jointCount; j++)
        {
            joints[j] = parent.CreateNode($"J{j}");
            joints[j].LocalTransform = AffineTransform.Identity.WithTranslation(new Vector3(0f, j == 0 ? 0f : 0.01f, 0f));
            parent = joints[j];
        }
        var mesh = model.CreateMesh("tri");
        var prim = mesh.CreatePrimitive();
        prim.SetVertexAccessor("POSITION", GlbBuild.Vec3(model, positions, "POSITION"));
        for (int n = 0; n < jointSets.Length; n++)
        {
            prim.SetVertexAccessor($"JOINTS_{n}", GlbBuild.JointsU16(model, jointSets[n], $"JOINTS_{n}"));
            prim.SetVertexAccessor($"WEIGHTS_{n}", GlbBuild.Vec4(model, weightSets[n], $"WEIGHTS_{n}"));
        }
        prim.SetIndexAccessor(GlbBuild.Indices(model, indices, "INDICES"));
        prim.Material = GlbBuild.Material(model, "m", Vector4.One);
        var skin = model.CreateSkin("skin");
        GlbBuild.BindAtRest(skin, joints);
        var meshNode = scene.CreateNode("mesh");
        meshNode.Mesh = mesh;
        meshNode.Skin = skin;
        model.SaveGLB(path, validateOnWrite ? new WriteSettings() : new WriteSettings { Validation = SharpGLTF.Validation.ValidationMode.Skip });
        return path;
    }

    /// <summary>Two meshes, each with its own 2-joint skin (unsupported: one shared skin only).</summary>
    public static string WriteTwoSkins(string path)
    {
        var model = ModelRoot.CreateModel();
        var scene = model.UseScene("Scene");
        var mat = GlbBuild.Material(model, "m", Vector4.One);
        for (int k = 0; k < 2; k++)
        {
            var a = scene.CreateNode($"A{k}");
            var b = a.CreateNode($"B{k}");
            b.LocalTransform = AffineTransform.Identity.WithTranslation(new Vector3(0f, 0.5f, 0f));
            var mesh = model.CreateMesh($"m{k}");
            var prim = mesh.CreatePrimitive();
            prim.SetVertexAccessor("POSITION", GlbBuild.Vec3(model, new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, "POSITION"));
            prim.SetVertexAccessor("JOINTS_0", GlbBuild.JointsU16(model, new ushort[12], "JOINTS_0"));
            prim.SetVertexAccessor("WEIGHTS_0", GlbBuild.Vec4(model, new[] { Vector4.UnitX, Vector4.UnitX, Vector4.UnitX }, "WEIGHTS_0"));
            prim.SetIndexAccessor(GlbBuild.Indices(model, new uint[] { 0, 1, 2 }, "INDICES"));
            prim.Material = mat;
            var skin = model.CreateSkin($"skin{k}");
            GlbBuild.BindAtRest(skin, a, b);
            var n = scene.CreateNode($"mesh{k}");
            n.Mesh = mesh; n.Skin = skin;
        }
        model.SaveGLB(path);
        return path;
    }

    /// <summary>Nodes only, no mesh anywhere.</summary>
    public static string WriteNoMesh(string path)
    {
        var model = ModelRoot.CreateModel();
        var scene = model.UseScene("Scene");
        scene.CreateNode("Root").CreateNode("Child");
        model.SaveGLB(path);
        return path;
    }

    /// <summary>
    /// An UNSKINNED triangle (no NORMAL, no material) on node "Prop", child of "Holder" (translation (0, 2, 0), rotation 90 deg about Z);
    /// Prop has translation (1, 0, 0). Triangle (0,0,0), (1,0,0), (0,1,0) in Prop space.
    /// </summary>
    public static string WriteUnskinnedProp(string path)
    {
        var model = ModelRoot.CreateModel();
        var scene = model.UseScene("Scene");
        var holder = scene.CreateNode("Holder");
        holder.LocalTransform = AffineTransform.Identity.WithRotation(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f)).WithTranslation(new Vector3(0f, 2f, 0f));
        var prop = holder.CreateNode("Prop");
        prop.LocalTransform = AffineTransform.Identity.WithTranslation(new Vector3(1f, 0f, 0f));
        var mesh = model.CreateMesh("prop");
        var prim = mesh.CreatePrimitive();
        prim.SetVertexAccessor("POSITION", GlbBuild.Vec3(model, new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, "POSITION"));
        prim.SetIndexAccessor(GlbBuild.Indices(model, new uint[] { 0, 1, 2 }, "INDICES"));
        prop.Mesh = mesh;
        model.SaveGLB(path);
        return path;
    }
}
