using System.Numerics;
using VAANI.Render.Device;
using VAANI.Render.Model;
using Xunit;
using Xunit.Abstractions;
using static VAANI.Tests.Render.Device.DeviceTestScene;

namespace VAANI.Tests.Render.Device;

public sealed class AvatarDrawPassTests
{
    private readonly ITestOutputHelper _out;

    public AvatarDrawPassTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void SkinnedQuad_IdentityPalette_IsCoveredAndBlueRimDominantAtEdges()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        using var target = new OffscreenTarget(device, Size, Size);
        using var pass = AvatarDrawPass.Create(device);
        using var mesh = GpuMesh.Create(device, QuadVertices(), QuadIndices, null);
        Assert.Equal(4, mesh.VertexCount);
        Assert.Equal(6, mesh.IndexCount);
        Assert.Equal(0, mesh.MorphTargetCount);
        Assert.Equal(0, mesh.MaxJointIndex);

        var px = RenderOnce(device, target, pass, mesh, Identity(1), ReadOnlySpan<float>.Empty);
        var cov = Measure(px, Size, Size);

        // quad +-0.6 at distance 3 with a 45 degree fov: ~0.6/1.2426*64 = 31 px half width around the centre
        _out.WriteLine($"coverage {cov}");
        Assert.InRange(cov.Count, 3000, 5000);
        Assert.InRange(cov.MinX, 28, 38);
        Assert.InRange(cov.MaxX, 89, 99);
        Assert.InRange(cov.MinY, 28, 38);
        Assert.InRange(cov.MaxY, 89, 99);
        // the clear colour stays transparent outside the quad
        Assert.Equal(0, px[3]);

        // covered pixels are opaque (alpha 1 from the PS; MSAA edge pixels may be partial)
        int centre = ((Size / 2) * Size + Size / 2) * 4;
        Assert.Equal(255, px[centre + 3]);

        bool IsEdge(int x, int y) => x <= cov.MinX + 2 || x >= cov.MaxX - 2 || y <= cov.MinY + 2 || y >= cov.MaxY - 2;
        bool IsCentre(int x, int y) => Math.Abs(x - Size / 2) <= 4 && Math.Abs(y - Size / 2) <= 4;
        var edge = MeanBgr(px, Size, Size, IsEdge);
        var mid = MeanBgr(px, Size, Size, IsCentre);
        _out.WriteLine($"edge mean B {edge.B:F1} G {edge.G:F1} R {edge.R:F1} (n={edge.N}); centre B {mid.B:F1} G {mid.G:F1} R {mid.R:F1} (n={mid.N})");

        Assert.True(edge.N > 100);
        Assert.True(edge.B > edge.R * 1.4, "edges must be blue-rim dominant over red");
        Assert.True(edge.B > edge.G * 1.4, "edges must be blue-rim dominant over green");
        double edgeBlueShare = edge.B / (edge.B + edge.G + edge.R);
        double centreBlueShare = mid.B / (mid.B + mid.G + mid.R);
        Assert.True(edgeBlueShare > centreBlueShare + 0.08, $"rim must be stronger at the edges ({edgeBlueShare:F3}) than at the centre ({centreBlueShare:F3})");
        // centre is the lit grey base, not black and not saturated (no specular blow-out)
        Assert.InRange(mid.R, 50, 200);
        Assert.InRange(mid.G, 50, 200);
        Assert.InRange(mid.B, 50, 220);
    }

    [Fact]
    public void Palette_IsAppliedAndFourBoneBlendWorks()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        using var target = new OffscreenTarget(device, Size, Size);
        using var pass = AvatarDrawPass.Create(device);
        using var single = GpuMesh.Create(device, QuadVertices(), QuadIndices, null);
        using var blended = GpuMesh.Create(device, QuadVertices(joint0: 0, joint1: 1, weight0: 0.5f, weight1: 0.5f), QuadIndices, null);
        Assert.Equal(1, blended.MaxJointIndex);

        var baseCov = Measure(RenderOnce(device, target, pass, single, Identity(1), default), Size, Size);

        // joint 0 translated +0.5 in x -> ~25.7 px to the right
        var moved = new[] { Matrix4x4.CreateTranslation(0.5f, 0f, 0f) };
        var movedCov = Measure(RenderOnce(device, target, pass, single, moved, default), Size, Size);
        _out.WriteLine($"base {baseCov}, translated {movedCov}");
        Assert.InRange(movedCov.MinX - baseCov.MinX, 22, 30);
        Assert.InRange(movedCov.MinY - baseCov.MinY, -1, 1);

        // 50/50 blend of identity and +0.8 x -> +0.4 x (~20.6 px)
        var two = new[] { Matrix4x4.Identity, Matrix4x4.CreateTranslation(0.8f, 0f, 0f) };
        var blendCov = Measure(RenderOnce(device, target, pass, blended, two, default), Size, Size);
        _out.WriteLine($"blended {blendCov}");
        Assert.InRange(blendCov.MinX - baseCov.MinX, 17, 24);
    }

    [Fact]
    public void MorphTargets_BlendBySvVertexId_WeightZeroIsIdenticalToNoMorphs()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        using var target = new OffscreenTarget(device, Size, Size);
        using var pass = AvatarDrawPass.Create(device);

        var verts = QuadVertices();
        // target 0 "lift": +0.4 y on every vertex; target 1 "right": +0.4 x only on vertices 1 and 2 (right edge)
        var pos = new Vector3[2 * 4];
        for (int v = 0; v < 4; v++) pos[v] = new Vector3(0f, 0.4f, 0f);
        pos[4 + 1] = new Vector3(0.4f, 0f, 0f);
        pos[4 + 2] = new Vector3(0.4f, 0f, 0f);
        var morphs = new MorphTargetSet(new[] { "lift", "right" }, 4, pos, new Vector3[8]);

        using var plain = GpuMesh.Create(device, verts, QuadIndices, null);
        using var morphed = GpuMesh.Create(device, verts, QuadIndices, morphs);
        Assert.Equal(2, morphed.MorphTargetCount);

        var palette = Identity(1);
        var plainPx = RenderOnce(device, target, pass, plain, palette, default);
        var zeroPx = RenderOnce(device, target, pass, morphed, palette, new float[] { 0f, 0f });
        Assert.Equal(plainPx, zeroPx);

        var plainCov = Measure(plainPx, Size, Size);
        var liftCov = Measure(RenderOnce(device, target, pass, morphed, palette, new float[] { 1f, 0f }), Size, Size);
        var rightCov = Measure(RenderOnce(device, target, pass, morphed, palette, new float[] { 0f, 1f }), Size, Size);
        _out.WriteLine($"plain {plainCov}, lift {liftCov}, right {rightCov}");

        // lift moves the whole quad up (smaller row index) by ~0.4/1.2426*64 = 20.6 px
        Assert.InRange(plainCov.MinY - liftCov.MinY, 17, 24);
        Assert.InRange(plainCov.MaxY - liftCov.MaxY, 17, 24);
        // "right" only stretches the right edge: left edge fixed
        Assert.InRange(rightCov.MaxX - plainCov.MaxX, 17, 24);
        Assert.InRange(rightCov.MinX - plainCov.MinX, -1, 1);
    }

    [Fact]
    public void BaseColorTexture_IsSampled()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        using var target = new OffscreenTarget(device, Size, Size);
        using var pass = AvatarDrawPass.Create(device);
        using var mesh = GpuMesh.Create(device, QuadVertices(), QuadIndices, null);
        // 2x2 solid red RGBA
        var rgba = new byte[] { 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255 };
        using var tex = GpuTexture.CreateRgba8(device, 2, 2, rgba);

        var white = MaterialConstants.FromBaseColor(Vector4.One);
        white.HasBaseColorTexture = 1;
        var px = RenderOnce(device, target, pass, mesh, Identity(1), default, white, tex);
        var mid = MeanBgr(px, Size, Size, (x, y) => Math.Abs(x - Size / 2) <= 4 && Math.Abs(y - Size / 2) <= 4);
        _out.WriteLine($"textured centre B {mid.B:F1} G {mid.G:F1} R {mid.R:F1}");
        Assert.True(mid.R > mid.G * 3, "red texture must dominate the centre");

        Assert.Throws<ArgumentException>(() => pass.Draw(mesh, Frame(), Identity(1), default, white, null));
        Assert.Throws<ArgumentException>(() => GpuTexture.CreateRgba8(device, 2, 2, new byte[15]));
    }

    [Fact]
    public void Overflow_AndInvalidInputs_ThrowArgumentException_NeverTruncate()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        using var target = new OffscreenTarget(device, 16, 16);
        using var pass = AvatarDrawPass.Create(device);
        using var mesh = GpuMesh.Create(device, QuadVertices(joint0: 0, joint1: 3, weight0: 0.5f, weight1: 0.5f), QuadIndices, null);
        target.Bind();
        var frame = Frame();
        var mat = GreyMaterial();

        Assert.Equal(128, AvatarDrawPass.MaxJoints);
        Assert.Equal(64, AvatarDrawPass.MaxMorphTargets);

        var tooManyJoints = Identity(AvatarDrawPass.MaxJoints + 1);
        Assert.Throws<ArgumentException>(() => pass.Draw(mesh, frame, tooManyJoints, default, mat, null));
        // mesh references joint 3, palette of 3 is too short
        Assert.Throws<ArgumentException>(() => pass.Draw(mesh, frame, Identity(3), default, mat, null));
        Assert.Throws<ArgumentException>(() => pass.Draw(mesh, frame, Identity(4), new float[AvatarDrawPass.MaxMorphTargets + 1], mat, null));
        // a non-zero weight for a target the mesh does not have
        Assert.Throws<ArgumentException>(() => pass.Draw(mesh, frame, Identity(4), new float[] { 0.5f }, mat, null));
        // exactly at the limits works
        pass.Draw(mesh, frame, Identity(AvatarDrawPass.MaxJoints), new float[AvatarDrawPass.MaxMorphTargets], mat, null);

        // GpuMesh validation
        var bad = QuadVertices(joint0: AvatarDrawPass.MaxJoints);
        Assert.Throws<ArgumentException>(() => GpuMesh.Create(device, bad, QuadIndices, null));
        Assert.Throws<ArgumentException>(() => GpuMesh.Create(device, QuadVertices(), new uint[] { 0, 1, 4 }, null));
        Assert.Throws<ArgumentException>(() => GpuMesh.Create(device, QuadVertices(), new uint[] { 0, 1 }, null));
        var wrongCount = new MorphTargetSet(new[] { "a" }, 3, new Vector3[3], new Vector3[3]);
        Assert.Throws<ArgumentException>(() => GpuMesh.Create(device, QuadVertices(), QuadIndices, wrongCount));
        var names = Enumerable.Range(0, AvatarDrawPass.MaxMorphTargets + 1).Select(i => "m" + i).ToArray();
        var tooManyMorphs = new MorphTargetSet(names, 4, new Vector3[names.Length * 4], new Vector3[names.Length * 4]);
        Assert.Throws<ArgumentException>(() => GpuMesh.Create(device, QuadVertices(), QuadIndices, tooManyMorphs));
    }
}
