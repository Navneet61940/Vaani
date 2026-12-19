using System.Numerics;
using VAANI.Render.Animation;
using VAANI.Render.Model;
using Xunit;

namespace VAANI.Tests.Render.Animation;

public class AnimationMathTests
{
    [Fact]
    public void VisemeSmoother_Attack_IsMonotonicNeverOvershootsAndConverges()
    {
        var s = new VisemeSmoother(2, attackSeconds: 0.05, releaseSeconds: 0.1);
        s.SetTarget(0, 1f);
        s.SetTarget(1, 0.4f);
        float prev0 = 0f, prev1 = 0f;
        for (int i = 0; i < 120; i++)
        {
            s.Step(1.0 / 120);
            Assert.True(s[0] >= prev0, $"channel 0 fell at step {i}");
            Assert.True(s[1] >= prev1, $"channel 1 fell at step {i}");
            Assert.InRange(s[0], 0f, 1f);
            Assert.True(s[1] <= 0.4f + 1e-6f, "channel 1 overshot its target");
            prev0 = s[0]; prev1 = s[1];
        }
        Assert.True(s[0] > 0.999f);
        // one time constant of attack reaches 1 - 1/e of the step
        var t = new VisemeSmoother(1, 0.05, 0.1);
        t.SetTarget(0, 1f);
        t.Step(0.05);
        Assert.Equal(1f - MathF.Exp(-1f), t[0], 4);
    }

    [Fact]
    public void VisemeSmoother_Release_IsMonotonicAndSlowerThanAttack()
    {
        var s = new VisemeSmoother(1, attackSeconds: 0.04, releaseSeconds: 0.12);
        s.SetTarget(0, 1f);
        s.Step(1.0);
        Assert.Equal(1f, s[0], 5);
        s.SetTarget(0, 0f);
        float prev = s[0];
        s.Step(0.04);
        float afterOneAttackTau = s[0];
        Assert.True(afterOneAttackTau > 1f - (1f - MathF.Exp(-1f)), "release must be slower than attack");
        prev = afterOneAttackTau;
        for (int i = 0; i < 200; i++)
        {
            s.Step(1.0 / 120);
            Assert.True(s[0] <= prev, $"release rose at step {i}");
            Assert.True(s[0] >= 0f);
            prev = s[0];
        }
        Assert.True(s[0] < 1e-3f);
    }

    [Fact]
    public void VisemeSmoother_ClampsTargets_AndResetZeroesAtOnce()
    {
        var s = new VisemeSmoother(1);
        s.SetTarget(0, 7f);
        Assert.Equal(1f, s.Targets[0]);
        s.SetTarget(0, -2f);
        Assert.Equal(0f, s.Targets[0]);
        s.SetTarget(0, 1f);
        s.Step(0.2);
        Assert.True(s[0] > 0.9f);
        s.Reset();
        Assert.Equal(0f, s[0]);
        s.Step(1.0 / 60);
        Assert.Equal(0f, s[0]);
        Assert.Throws<ArgumentException>(() => s.SetTarget(0, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Step(-0.1));
    }

    [Fact]
    public void PoseBlend_EndpointsAndHalfwaySlerp()
    {
        var a = new NodeTransform(new Vector3(0, 0, 0), Quaternion.Identity, Vector3.One);
        var b = new NodeTransform(new Vector3(2, 4, 6), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), new Vector3(3, 3, 3));
        Assert.Equal(a, PoseBlend.Blend(a, b, 0f));
        var end = PoseBlend.Blend(a, b, 1f);
        Assert.True(PoseBlend.AngleBetween(end.Rotation, b.Rotation) < 1e-4f);
        Assert.Equal(b.Translation, end.Translation);
        var mid = PoseBlend.Blend(a, b, 0.5f);
        Assert.Equal(new Vector3(1, 2, 3), mid.Translation);
        Assert.Equal(new Vector3(2, 2, 2), mid.Scale);
        Assert.Equal(MathF.PI / 4, PoseBlend.AngleBetween(Quaternion.Identity, mid.Rotation), 4);
        // clamped t
        Assert.Equal(a, PoseBlend.Blend(a, b, -3f));
    }

    [Fact]
    public void PoseBlend_BufferBlend_AndDistance()
    {
        var p = new PoseBuffer(2, 1);
        var q = new PoseBuffer(2, 1);
        q.Local[1] = q.Local[1] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f) };
        q.MorphWeights[0] = 1f;
        Assert.Equal(0f, PoseBuffer.Distance(p, p.Clone()));
        Assert.Equal(0.4f + 1f, PoseBuffer.Distance(p, q), 4);
        var d = new PoseBuffer(2, 1);
        PoseBlend.Blend(p, q, 0.5f, d);
        Assert.Equal(0.5f, d.MorphWeights[0], 5);
        Assert.Equal(0.2f, PoseBlend.AngleBetween(Quaternion.Identity, d.Local[1].Rotation), 4);
        Assert.Throws<ArgumentException>(() => PoseBuffer.Distance(p, new PoseBuffer(3, 1)));
    }

    [Fact]
    public void PoseBlend_AddLocalRotation_Weighted()
    {
        var local = new[] { NodeTransform.Identity };
        PoseBlend.AddLocalRotation(local, 0, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f), 0.25f);
        Assert.Equal(0.25f, PoseBlend.AngleBetween(Quaternion.Identity, local[0].Rotation), 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => PoseBlend.AddLocalRotation(local, 3, Quaternion.Identity, 1f));
    }

    [Fact]
    public void RigSpace_ModelRotation_RotatesTheBoneInModelSpace_OnBaseGlb()
    {
        var model = AnimationTestAssets.BaseModel;
        var s = model.Skeleton;
        var binding = RigMap.Resolve(model);
        int head = binding.NodeOf(RigRole.Head);
        Assert.True(head >= 0);
        var space = RigSpace.FromSkeleton(s);
        var rest = s.CreateRestPose();
        var posed = s.CreateRestPose();
        var d = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f);
        space.AddModelRotation(posed, head, d);

        var w0 = new Matrix4x4[s.Nodes.Count];
        var w1 = new Matrix4x4[s.Nodes.Count];
        SkinningMath.ComputeWorld(s, rest, w0);
        SkinningMath.ComputeWorld(s, posed, w1);
        Assert.True(Matrix4x4.Decompose(w0[head], out _, out var r0, out var t0));
        Assert.True(Matrix4x4.Decompose(w1[head], out _, out var r1, out var t1));
        // pivot stays, world rotation = rest world rotation followed by d (row-vector: M(r0) * M(d))
        Assert.True(Vector3.Distance(t0, t1) < 1e-4f);
        var expected = Quaternion.Concatenate(r0, d);
        Assert.True(PoseBlend.AngleBetween(expected, r1) < 2e-3f, $"angle {PoseBlend.AngleBetween(expected, r1)}");
        // a point 10 cm in front of the head pivot moves DOWN (pitch +X = look down)
        var front = new Vector3(0, 0, 0.1f);
        var restFrontWorld = t0 + front;
        var local = Vector3.Transform(restFrontWorld, Inverse(w0[head]));
        var movedWorld = Vector3.Transform(local, w1[head]);
        Assert.True(movedWorld.Y < restFrontWorld.Y - 0.02f, $"moved {movedWorld} rest {restFrontWorld}");
    }

    private static Matrix4x4 Inverse(Matrix4x4 m)
    {
        Assert.True(Matrix4x4.Invert(m, out var inv));
        return inv;
    }

    [Fact]
    public void LookAt_ClampsInputAndAngles()
    {
        Assert.Equal(LookAtLayer.ComputeAngles(1f, -1f), LookAtLayer.ComputeAngles(5f, -7f));
        var (yaw, pitch) = LookAtLayer.ComputeAngles(1f, 1f);
        Assert.Equal(LookAtLayer.MaxYawDegrees, yaw);
        Assert.Equal(-LookAtLayer.MaxPitchUpDegrees, pitch);
        (yaw, pitch) = LookAtLayer.ComputeAngles(-100f, -100f);
        Assert.Equal(-LookAtLayer.MaxYawDegrees, yaw);
        Assert.Equal(LookAtLayer.MaxPitchDownDegrees, pitch);
        Assert.Equal((0f, 0f), LookAtLayer.ComputeAngles(float.NaN, float.NaN));
    }

    [Fact]
    public void LookAt_OutOfRangeTarget_GivesSamePoseAsClampedTarget()
    {
        var model = AnimationTestAssets.BaseModel;
        var a = AnimationTestAssets.Animator(model);
        var b = AnimationTestAssets.Animator(model);
        a.SetLookAt(10f, 10f);
        b.SetLookAt(1f, 1f);
        for (int i = 0; i < 60; i++) { a.Update(1.0 / 30); b.Update(1.0 / 30); }
        Assert.Equal(0f, PoseBuffer.Distance(a.SnapshotPose(), b.SnapshotPose()));
        var c = AnimationTestAssets.Animator(model);
        for (int i = 0; i < 60; i++) c.Update(1.0 / 30);
        Assert.True(PoseBuffer.Distance(a.SnapshotPose(), c.SnapshotPose()) > 0.1f, "look-at must move the head");
        Assert.Throws<ArgumentException>(() => a.SetLookAt(float.NaN, 0f));
    }

    [Fact]
    public void Mixer_StartsFromRest_AndWeightZeroLayerIsSkipped()
    {
        var model = AnimationTestAssets.BaseModel;
        var anim = AnimationTestAssets.Animator(model);
        foreach (var (layer, _) in anim.Mixer.Layers) anim.Mixer.SetWeight(layer.Name, 0f);
        anim.SetEmotion(VAANI.Avatar.AvatarEmotion.Excited);
        anim.Update(1.3);
        var rest = new PoseBuffer(model.Skeleton.Nodes.Count, 0);
        rest.SetRest(model.Skeleton.CreateRestPose());
        Assert.Equal(0f, PoseBuffer.Distance(rest, anim.SnapshotPose()));
        anim.Mixer.SetWeight("emotion", 1f);
        anim.Update(0.01);
        Assert.True(PoseBuffer.Distance(rest, anim.SnapshotPose()) > 0.05f);
        Assert.Throws<KeyNotFoundException>(() => anim.Mixer.SetWeight("no-such-layer", 1f));
    }
}
