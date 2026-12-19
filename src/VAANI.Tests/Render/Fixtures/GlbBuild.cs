using System.Numerics;
using System.Runtime.InteropServices;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace VAANI.Tests.Render.Fixtures;

/// <summary>Small helpers that put typed arrays into a SharpGLTF <see cref="ModelRoot"/> as real buffer views + accessors.</summary>
internal static class GlbBuild
{
    public static Accessor Vec3(ModelRoot model, ReadOnlySpan<Vector3> data, string name)
    {
        var acc = model.CreateAccessor(name);
        acc.SetVertexData(View(model, MemoryMarshal.AsBytes(data), BufferMode.ARRAY_BUFFER), 0, data.Length, AttributeFormat.Float3);
        acc.UpdateBounds();
        return acc;
    }

    public static Accessor Vec2(ModelRoot model, ReadOnlySpan<Vector2> data, string name)
    {
        var acc = model.CreateAccessor(name);
        acc.SetVertexData(View(model, MemoryMarshal.AsBytes(data), BufferMode.ARRAY_BUFFER), 0, data.Length, AttributeFormat.Float2);
        return acc;
    }

    public static Accessor Vec4(ModelRoot model, ReadOnlySpan<Vector4> data, string name)
    {
        var acc = model.CreateAccessor(name);
        acc.SetVertexData(View(model, MemoryMarshal.AsBytes(data), BufferMode.ARRAY_BUFFER), 0, data.Length, AttributeFormat.Float4);
        return acc;
    }

    /// <summary>JOINTS_n as UNSIGNED_SHORT VEC4 (4 ushorts per vertex).</summary>
    public static Accessor JointsU16(ModelRoot model, ReadOnlySpan<ushort> data4, string name)
    {
        if (data4.Length % 4 != 0) throw new ArgumentException("joint data must be 4 per vertex");
        var acc = model.CreateAccessor(name);
        acc.SetVertexData(View(model, MemoryMarshal.AsBytes(data4), BufferMode.ARRAY_BUFFER), 0, data4.Length / 4,
            new AttributeFormat(DimensionType.VEC4, EncodingType.UNSIGNED_SHORT));
        return acc;
    }

    public static Accessor Indices(ModelRoot model, ReadOnlySpan<uint> indices, string name)
    {
        var acc = model.CreateAccessor(name);
        acc.SetIndexData(View(model, MemoryMarshal.AsBytes(indices), BufferMode.ELEMENT_ARRAY_BUFFER), 0, indices.Length, IndexEncodingType.UNSIGNED_INT);
        return acc;
    }

    private static BufferView View(ModelRoot model, ReadOnlySpan<byte> bytes, BufferMode mode)
        => model.UseBufferView(bytes.ToArray(), 0, null, 0, mode);

    /// <summary>
    /// Binds <paramref name="joints"/> with inverse bind matrices computed here from the node hierarchy (world = local * parentWorld,
    /// IBM = inverse(world)). Explicit on purpose: with SharpGLTF.Core 1.0.7, Skin.BindJoints(Node[]) on a freshly built rig gave
    /// IBMs that did not reproduce the rest pose (Hips vertices were offset by the Hips translation, i.e. its IBM came out as identity).
    /// </summary>
    public static void BindAtRest(Skin skin, params Node[] joints)
    {
        var pairs = new List<(Node, Matrix4x4)>(joints.Length);
        foreach (var j in joints)
        {
            Matrix4x4 world = Matrix4x4.Identity;
            for (Node? n = j; n != null; n = n.VisualParent) world *= n.LocalMatrix;
            if (!Matrix4x4.Invert(world, out var ibm)) throw new InvalidOperationException($"joint {j.Name} has a singular world matrix");
            pairs.Add((j, ibm));
        }
        skin.BindJoints(pairs);
    }

    /// <summary>A PBR material with the given base colour factor.</summary>
    public static Material Material(ModelRoot model, string name, Vector4 baseColor)
    {
        var m = model.CreateMaterial(name);
        m.InitializePBRMetallicRoughness();
        var ch = m.FindChannel("BaseColor") ?? throw new InvalidOperationException("BaseColor channel missing after InitializePBRMetallicRoughness");
        ch.Color = baseColor;
        return m;
    }
}
