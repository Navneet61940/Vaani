using System.Text;
using VAANI.Render.Vrm;
using Xunit;

namespace VAANI.Tests.Avatar.Vrm;

/// <summary>Malformed / hostile VRM input: every case ends in a typed <see cref="VrmLoadError"/>, never a crash or raw exception.</summary>
public class VrmNegativeCorpusTests
{
    private static VrmLoadResult LoadBytes(byte[] b) => VrmLoader.LoadBytes(b, "corpus.vrm");

    private static void AssertFails(byte[] bytes, params VrmLoadError[] allowed)
    {
        var r = LoadBytes(bytes);
        Assert.False(r.Success, "expected failure");
        Assert.Null(r.Model);
        Assert.Contains(r.Error, allowed);
        Assert.False(string.IsNullOrWhiteSpace(r.Message));
    }

    [Fact] public void Empty_file() => AssertFails(Array.Empty<byte>(), VrmLoadError.NotGlb);

    [Fact] public void Random_bytes() => AssertFails(Encoding.ASCII.GetBytes("this is not a model at all"), VrmLoadError.NotGlb);

    [Fact]
    public void Truncated_at_many_offsets_always_typed()
    {
        var full = SyntheticVrmBuilder.Build();
        foreach (int len in new[] { 3, 12, 19, 20, 100, full.Length / 3, full.Length / 2, full.Length - 9, full.Length - 1 })
            AssertFails(full.AsSpan(0, len).ToArray(), VrmLoadError.NotGlb, VrmLoadError.Truncated);
    }

    [Fact]
    public void Header_length_patched_to_truncated_size_still_typed()
    {
        var full = SyntheticVrmBuilder.Build();
        var cut = full.AsSpan(0, full.Length - 64).ToArray();
        BitConverter.GetBytes((uint)cut.Length).CopyTo(cut, 8);
        AssertFails(cut, VrmLoadError.Truncated);
    }

    [Fact]
    public void Bad_json_chunk()
    {
        var glb = SyntheticVrmBuilder.Build();
        glb[20] = (byte)'#'; // first JSON byte '{' -> '#'
        AssertFails(glb, VrmLoadError.InvalidJson);
    }

    [Fact] public void Not_vrm() => AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { OmitVrmExtension = true }), VrmLoadError.NotVrm);

    [Fact] public void Unsupported_spec_version() => AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { SpecVersionOverride = "2.0" }), VrmLoadError.UnsupportedVrmVersion);

    [Fact] public void Huge_accessor_count() => AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { HugeAccessorCount = 3_000_000_000 }), VrmLoadError.LimitExceeded);

    [Fact] public void Huge_morph_target_count() => AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { HugeMorphTargetCount = 400 }), VrmLoadError.LimitExceeded);

    [Fact]
    public void Joints_per_skin_over_custom_limit()
    {
        var r = VrmLoader.LoadBytes(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { ExtraBodyJoints = 20 }), "x.vrm", new VrmLoadLimits { MaxJointsPerSkin = 30 });
        Assert.Equal(VrmLoadError.LimitExceeded, r.Error);
    }

    [Fact]
    public void File_and_json_size_caps()
    {
        var glb = SyntheticVrmBuilder.Build();
        Assert.Equal(VrmLoadError.FileTooLarge, VrmLoader.LoadBytes(glb, "x", new VrmLoadLimits { MaxFileBytes = 1000 }).Error);
        Assert.Equal(VrmLoadError.FileTooLarge, VrmLoader.LoadBytes(glb, "x", new VrmLoadLimits { MaxJsonBytes = 100 }).Error);
    }

    [Fact] public void Cyclic_nodes() => AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { CyclicNodes = true }), VrmLoadError.CyclicNodeHierarchy);

    [Fact] public void Node_with_two_parents() => AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { TwoParents = true }), VrmLoadError.CyclicNodeHierarchy);

    [Fact] public void NaN_skin_weights() => AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { NanWeights = true }), VrmLoadError.InvalidSkin, VrmLoadError.Malformed);

    [Fact] public void NaN_morph_delta() => AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { NanMorphDelta = true }), VrmLoadError.InvalidGeometry, VrmLoadError.Malformed);

    [Fact] public void Expression_binds_missing_morph() => AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { BindToMissingMorph = true }), VrmLoadError.InvalidExpression);

    [Fact] public void Spring_chain_not_ancestor_ordered() => AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { SpringNotAncestorOrdered = true }), VrmLoadError.InvalidSpringBone);

    [Fact]
    public void Missing_head_bone_both_specs()
    {
        AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { DropHeadBone = true }), VrmLoadError.InvalidHumanoid);
        AssertFails(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { DropHeadBone = true, Vrm1 = false }), VrmLoadError.InvalidHumanoid);
    }

    [Fact]
    public void Deeply_nested_json_is_rejected_not_stack_overflow()
    {
        var sb = new StringBuilder("{\"a\":");
        for (int i = 0; i < 5000; i++) sb.Append('[');
        for (int i = 0; i < 5000; i++) sb.Append(']');
        sb.Append('}');
        var json = Encoding.UTF8.GetBytes(sb.ToString());
        int pad = (4 - json.Length % 4) % 4;
        var glb = new byte[20 + json.Length + pad];
        BitConverter.GetBytes(0x46546C67u).CopyTo(glb, 0);
        BitConverter.GetBytes(2u).CopyTo(glb, 4);
        BitConverter.GetBytes((uint)glb.Length).CopyTo(glb, 8);
        BitConverter.GetBytes((uint)(json.Length + pad)).CopyTo(glb, 12);
        BitConverter.GetBytes(0x4E4F534Au).CopyTo(glb, 16);
        json.CopyTo(glb, 20);
        for (int i = 0; i < pad; i++) glb[20 + json.Length + i] = (byte)' ';
        AssertFails(glb, VrmLoadError.InvalidJson);
    }

    [Fact]
    public void Missing_file_is_typed()
    {
        var r = VrmLoader.Load(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid() + ".vrm"));
        Assert.Equal(VrmLoadError.FileNotFound, r.Error);
        var ex = Assert.Throws<VrmLoadException>(() => VrmLoader.LoadOrThrow(""));
        Assert.Equal(VrmLoadError.FileNotFound, ex.Error);
    }

    [Fact]
    public void Byte_flip_fuzz_never_throws_untyped()
    {
        var full = SyntheticVrmBuilder.Build();
        var rng = new Random(1234);
        for (int i = 0; i < 60; i++)
        {
            var b = (byte[])full.Clone();
            for (int k = 0; k < 8; k++) b[rng.Next(b.Length)] ^= (byte)(1 << rng.Next(8));
            var r = LoadBytes(b); // must not throw
            Assert.True(r.Success || r.Error != VrmLoadError.None);
        }
    }
}
