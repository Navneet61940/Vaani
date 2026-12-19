using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using VAANI.Render.Model;
using VAANI.Tests.Render.Fixtures;
using Xunit;

namespace VAANI.Tests.Render.Model;

/// <summary>Every bad input ends as a typed <see cref="AvatarModelException"/> with the right <see cref="AvatarModelError"/>, never a raw exception.</summary>
public sealed class MalformedModelTests : IDisposable
{
    private readonly string _dir = ModelTestPaths.NewTempDir();

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static AvatarModelException Fails(string path)
    {
        var ex = Assert.Throws<AvatarModelException>(() => GltfAvatarLoader.Load(path));
        Assert.Equal(typeof(AvatarModelException), ex.GetType());
        return ex;
    }

    private string WriteBytes(string name, byte[] bytes)
    {
        string p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    [Fact]
    public void Missing_file_is_FileNotFound()
    {
        Assert.Equal(AvatarModelError.FileNotFound, Fails(Path.Combine(_dir, "does_not_exist.glb")).Error);
        Assert.Equal(AvatarModelError.FileNotFound, Fails("").Error);
    }

    [Fact]
    public void Empty_file_is_NotGltf()
        => Assert.Equal(AvatarModelError.NotGltf, Fails(WriteBytes("empty.glb", Array.Empty<byte>())).Error);

    [Fact]
    public void Random_bytes_are_NotGltf()
    {
        var bytes = new byte[4096];
        new Random(1234).NextBytes(bytes);
        bytes[0] = 0x00; // neither 'g' of the GLB magic nor '{' of JSON
        Assert.Equal(AvatarModelError.NotGltf, Fails(WriteBytes("random.glb", bytes)).Error);
        Assert.Equal(AvatarModelError.NotGltf, Fails(WriteBytes("text.gltf", Encoding.UTF8.GetBytes("hello, this is not a model"))).Error);
    }

    [Fact]
    public void Truncated_glb_is_Malformed()
    {
        byte[] full = File.ReadAllBytes(ModelTestPaths.BaseGlb);
        Assert.Equal(AvatarModelError.Malformed, Fails(WriteBytes("half.glb", full[..(full.Length / 2)])).Error);
        Assert.Equal(AvatarModelError.Malformed, Fails(WriteBytes("header_only.glb", full[..12])).Error);
        Assert.Equal(AvatarModelError.Malformed, Fails(WriteBytes("one_byte_short.glb", full[..^1])).Error);
    }

    [Fact]
    public void Glb_with_valid_json_but_a_too_short_bin_chunk_is_Malformed()
    {
        // keep the real JSON chunk of base.glb, replace the BIN chunk by 64 bytes and fix every length field: the container is
        // self-consistent, but the JSON's buffer / accessors point past the end of the binary data.
        byte[] full = File.ReadAllBytes(ModelTestPaths.BaseGlb);
        int jsonLen = BinaryPrimitives.ReadInt32LittleEndian(full.AsSpan(12));
        Assert.Equal(0x4E4F534A, BinaryPrimitives.ReadInt32LittleEndian(full.AsSpan(16)));
        const int binLen = 64;
        int total = 12 + 8 + jsonLen + 8 + binLen;
        var b = new byte[total];
        full.AsSpan(0, 12 + 8 + jsonLen).CopyTo(b);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(8), total);
        int binHeader = 12 + 8 + jsonLen;
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(binHeader), binLen);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(binHeader + 4), 0x004E4942); // "BIN\0"
        var ex = Fails(WriteBytes("bad_buffer.glb", b));
        Assert.Equal(AvatarModelError.Malformed, ex.Error);
        Assert.NotNull(ex.InnerException); // the SharpGLTF failure is kept as the inner exception, not leaked
    }

    [Fact]
    public void Gltf_json_with_missing_satellite_buffer_is_Malformed()
    {
        string json = "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"uri\":\"missing.bin\",\"byteLength\":36}]," +
                      "\"bufferViews\":[{\"buffer\":0,\"byteLength\":36}]," +
                      "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\",\"min\":[0,0,0],\"max\":[1,1,0]}]," +
                      "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}],\"nodes\":[{\"mesh\":0}],\"scenes\":[{\"nodes\":[0]}],\"scene\":0}";
        Assert.Equal(AvatarModelError.Malformed, Fails(WriteBytes("missing_bin.gltf", Encoding.UTF8.GetBytes(json))).Error);
    }

    [Fact]
    public void Gltf_json_that_is_not_valid_json_is_Malformed()
        => Assert.Equal(AvatarModelError.Malformed, Fails(WriteBytes("broken.gltf", Encoding.UTF8.GetBytes("{\"asset\": {\"version\": "))).Error);

    [Fact]
    public void Model_without_mesh_is_NoMesh()
        => Assert.Equal(AvatarModelError.NoMesh, Fails(TestGlbs.WriteNoMesh(Path.Combine(_dir, "nomesh.glb"))).Error);

    [Fact]
    public void Two_distinct_skins_are_UnsupportedSkin()
        => Assert.Equal(AvatarModelError.UnsupportedSkin, Fails(TestGlbs.WriteTwoSkins(Path.Combine(_dir, "twoskins.glb"))).Error);

    [Fact]
    public void More_than_128_joints_is_TooManyJoints()
    {
        var pos = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY };
        string ok = TestGlbs.WriteSkinned(Path.Combine(_dir, "j128.glb"), 128, pos, new uint[] { 0, 1, 2 },
            new[] { new ushort[12] }, new[] { new[] { Vector4.UnitX, Vector4.UnitX, Vector4.UnitX } });
        Assert.Equal(128, GltfAvatarLoader.Load(ok).Counts.JointCount); // exactly the palette size still loads
        string bad = TestGlbs.WriteSkinned(Path.Combine(_dir, "j130.glb"), 130, pos, new uint[] { 0, 1, 2 },
            new[] { new ushort[12] }, new[] { new[] { Vector4.UnitX, Vector4.UnitX, Vector4.UnitX } });
        var ex = Fails(bad);
        Assert.Equal(AvatarModelError.TooManyJoints, ex.Error);
        Assert.Contains("130", ex.Message);
    }

    [Fact]
    public void A_skinned_vertex_with_all_zero_weights_is_Malformed_not_silently_rebound()
    {
        var pos = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY };
        // written without write-side validation so the bad weights reach the file; the loader must reject it (strict read or own check)
        string path = TestGlbs.WriteSkinned(Path.Combine(_dir, "zero_weight.glb"), 2, pos, new uint[] { 0, 1, 2 },
            new[] { new ushort[12] }, new[] { new[] { Vector4.UnitX, Vector4.Zero, Vector4.UnitX } }, validateOnWrite: false);
        var ex = Fails(path);
        Assert.Equal(AvatarModelError.Malformed, ex.Error);
    }
}
