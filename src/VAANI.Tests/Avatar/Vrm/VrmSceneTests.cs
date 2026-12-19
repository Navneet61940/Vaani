using System.Numerics;
using VAANI.Render.Vrm;
using Xunit;

namespace VAANI.Tests.Avatar.Vrm;

public class VrmSceneTests
{
    internal static VrmScene Scene(SyntheticVrmOptions? o = null)
    {
        var r = VrmLoader.LoadBytes(SyntheticVrmBuilder.Build(o), "synthetic.vrm");
        Assert.True(r.Success, r.Message);
        return new VrmScene(r.Model!);
    }

    private static float Morph(VrmScene s, int target) => s.GetMeshMorphWeights(0)[target];

    [Fact]
    public void Expression_weight_drives_bound_morph_target()
    {
        var s = Scene();
        Assert.True(s.Pose.SetExpressionWeight(ExpressionPreset.Aa, 0.6f));
        s.Update(1 / 60.0);
        Assert.Equal(0.6f, Morph(s, SyntheticVrmBuilder.AaTarget), 5);
        Assert.Equal(0.6f, s.Draws[0].MorphWeights[SyntheticVrmBuilder.AaTarget], 5);
        // blink binds both targets; custom wink adds 0.8 * w onto blinkLeft; sum is clamped to 1
        s.Pose.SetExpressionWeight(ExpressionPreset.Blink, 1f);
        s.Pose.SetExpressionWeight("wink", 1f);
        s.Update(1 / 60.0);
        Assert.Equal(1f, Morph(s, SyntheticVrmBuilder.BlinkLTarget), 5);
        Assert.Equal(1f, Morph(s, SyntheticVrmBuilder.BlinkRTarget), 5);
        Assert.False(s.Pose.SetExpressionWeight(ExpressionPreset.Relaxed, 1f)); // model lacks it
        Assert.False(s.Pose.SetExpressionWeight("nope", 1f));
        s.Pose.SetExpressionWeight(ExpressionPreset.Aa, 7f); // clamped
        Assert.Equal(1f, s.Pose.GetExpressionWeight(s.Model.Expressions.IndexOf(ExpressionPreset.Aa)));
        Assert.Throws<ArgumentException>(() => s.Pose.SetExpressionWeight(ExpressionPreset.Aa, float.NaN));
    }

    [Fact]
    public void Override_block_and_blend_follow_vrm_semantics()
    {
        var s = Scene(new SyntheticVrmOptions { HappyBlocksMouth = true });
        s.Pose.SetExpressionWeight(ExpressionPreset.Aa, 1f);
        s.Pose.SetExpressionWeight(ExpressionPreset.Happy, 0.3f); // block: any weight > 0 zeroes the mouth group
        s.Update(0.01);
        Assert.Equal(0f, Morph(s, SyntheticVrmBuilder.AaTarget));
        Assert.Equal(0.3f, Morph(s, SyntheticVrmBuilder.HappyTarget), 5);

        s.Pose.SetExpressionWeight(ExpressionPreset.Happy, 0f);
        s.Pose.SetExpressionWeight(ExpressionPreset.Sad, 0.25f);  // blend: mouth *= (1 - 0.25)
        s.Update(0.01);
        Assert.Equal(0.75f, Morph(s, SyntheticVrmBuilder.AaTarget), 5);

        s.Pose.SetExpressionWeight(ExpressionPreset.Sad, 0f);
        s.Pose.SetExpressionWeight(ExpressionPreset.Blink, 1f);
        s.Pose.SetExpressionWeight(ExpressionPreset.Surprised, 0.6f); // overrideBlink blend
        s.Update(0.01);
        Assert.Equal(0.4f, Morph(s, SyntheticVrmBuilder.BlinkLTarget), 5);
        Assert.Equal(1f, Morph(s, SyntheticVrmBuilder.AaTarget), 5);
        var eff = s.EffectiveExpressionWeights;
        Assert.Equal(0.4f, eff[s.Model.Expressions.IndexOf(ExpressionPreset.Blink)], 5);
    }

    [Fact]
    public void IsBinary_rounds_effective_weight()
    {
        var s = Scene();
        int angry = s.Model.Expressions.IndexOf(ExpressionPreset.Angry);
        s.Pose.SetExpressionWeight(angry, 0.49f);
        s.Update(0.01);
        Assert.Equal(0f, s.EffectiveExpressionWeights[angry]);
        s.Pose.SetExpressionWeight(angry, 0.51f);
        s.Update(0.01);
        Assert.Equal(1f, s.EffectiveExpressionWeights[angry]);
    }

    [Fact]
    public void Expression_lookat_converts_gaze_to_look_weights()
    {
        var s = Scene();
        s.Pose.GazeYawDegrees = 45f; // avatar's left -> lookLeft = 45/90 * 1
        s.Pose.GazePitchDegrees = 30f;
        s.Update(0.01);
        Assert.Equal(0.5f, Morph(s, SyntheticVrmBuilder.LookLeftTarget), 4);
        Assert.Equal(30f / 90f, Morph(s, SyntheticVrmBuilder.LookUpTarget), 4);
        s.Pose.GazeYawDegrees = 500f; // clamped to 90
        Assert.Equal(90f, s.Pose.GazeYawDegrees);
    }

    [Fact]
    public void Bone_lookat_rotates_eye_bones_with_range_maps()
    {
        var s = Scene(new SyntheticVrmOptions { LookAtBone = true });
        var nodes = s.Nodes;
        var restL = nodes.GetWorld(SyntheticVrmBuilder.LeftEyeNode);
        s.Pose.GazeYawDegrees = 90f; // full range: left eye (outer) 12 deg, right eye (inner) 8 deg
        s.Update(0.01);
        var l = nodes.GetWorld(SyntheticVrmBuilder.LeftEyeNode);
        var r = nodes.GetWorld(SyntheticVrmBuilder.RightEyeNode);
        var fwdL = Vector3.TransformNormal(Vector3.UnitZ, l);
        var fwdR = Vector3.TransformNormal(Vector3.UnitZ, r);
        float yawL = MathF.Atan2(fwdL.X, fwdL.Z) * 180f / MathF.PI;
        float yawR = MathF.Atan2(fwdR.X, fwdR.Z) * 180f / MathF.PI;
        Assert.Equal(12f, yawL, 2);
        Assert.Equal(8f, yawR, 2);
        Assert.Equal(restL.Translation, l.Translation); // rotation only
    }

    [Fact]
    public void Bone_lookat_on_vrm0_model_turns_eyes_toward_avatar_left()
    {
        var s = Scene(new SyntheticVrmOptions { Vrm1 = false });
        s.Pose.GazeYawDegrees = 90f;
        s.Update(0.01);
        // In scene space the avatar faces +Z; "her left" is +X. Eye forward (file -Z) must turn toward +X.
        var fwd = Vector3.TransformNormal(-Vector3.UnitZ, s.Nodes.GetWorld(SyntheticVrmBuilder.LeftEyeNode));
        Assert.True(fwd.Z > 0.9f, $"eye forward {fwd}");
        Assert.True(fwd.X > 0.15f, $"eye forward {fwd}");
    }

    [Fact]
    public void Bone_offset_in_avatar_axes_moves_subtree_and_pitch_down_lowers_face()
    {
        var s = Scene();
        var eyeRest = s.Nodes.GetWorld(SyntheticVrmBuilder.LeftEyeNode).Translation;
        Assert.True(s.Pose.SetBoneRotationOffset(VrmHumanBone.Head, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 20f * MathF.PI / 180f)));
        s.Update(0.01);
        var eye = s.Nodes.GetWorld(SyntheticVrmBuilder.LeftEyeNode).Translation;
        Assert.True(eye.Y < eyeRest.Y - 0.01f, $"{eye} vs {eyeRest}"); // nod down: front of the head goes down
        Assert.False(s.Pose.SetBoneRotationOffset(VrmHumanBone.Jaw, Quaternion.Identity));
        Assert.Throws<ArgumentException>(() => s.Pose.SetBoneRotationOffset(VrmHumanBone.Head, new Quaternion(float.NaN, 0, 0, 1)));
        s.Pose.Reset();
        s.Update(0.01);
        Assert.Equal(eyeRest, s.Nodes.GetWorld(SyntheticVrmBuilder.LeftEyeNode).Translation);
    }

    [Fact]
    public void Same_offset_gives_same_scene_motion_for_vrm0_and_vrm1()
    {
        foreach (bool v1 in new[] { true, false })
        {
            var s = Scene(new SyntheticVrmOptions { Vrm1 = v1 });
            var rest = s.Nodes.GetWorld(SyntheticVrmBuilder.LeftEyeNode).Translation;
            s.Pose.SetBoneRotationOffset(VrmHumanBone.Head, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 30f * MathF.PI / 180f));
            s.Update(0.01);
            var turned = s.Nodes.GetWorld(SyntheticVrmBuilder.LeftEyeNode).Translation;
            // head turn to the avatar's left (+Y rotation): the eye (front) swings toward +X
            Assert.True(turned.X > rest.X + 0.02f, $"vrm1={v1}: {turned} vs {rest}");
        }
    }

    [Fact]
    public void Relaxed_arms_lower_the_hands_and_root_offset_translates()
    {
        var s = Scene();
        int hand = s.Model.Humanoid.NodeOf(VrmHumanBone.LeftHand);
        var tpose = s.Nodes.GetWorld(hand).Translation;
        s.SetRelaxedArms(70f);
        s.Update(0.01);
        var relaxed = s.Nodes.GetWorld(hand).Translation;
        Assert.True(relaxed.Y < tpose.Y - 0.3f, $"{relaxed} vs {tpose}");
        Assert.True(relaxed.X > 0.1f); // still on the avatar's left side
        s.Pose.RootOffset = new Vector3(0, 0.01f, 0);
        s.Update(0.01);
        Assert.Equal(relaxed.Y + 0.01f, s.Nodes.GetWorld(hand).Translation.Y, 4);
    }

    [Fact]
    public void Drivers_and_solvers_run_in_order_and_UpdateWorld_refreshes_subtree()
    {
        var s = Scene();
        var log = new List<string>();
        s.AddPoseDriver(new LambdaDriver((dt, p) => { log.Add("driver"); p.SetExpressionWeight(ExpressionPreset.Oh, 0.5f); }));
        var solver = new LambdaSolver(nodes =>
        {
            log.Add("solver");
            var rest = nodes.GetLocal(SyntheticVrmBuilder.Hair1);
            nodes.SetLocalRotation(SyntheticVrmBuilder.Hair1, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f) * rest.Rotation);
            nodes.UpdateWorld(SyntheticVrmBuilder.Hair1);
        });
        s.AddNodeSolver(solver);
        Assert.Equal(1, solver.Resets);
        var tipRest = s.Nodes.GetWorld(SyntheticVrmBuilder.Hair3).Translation;
        s.Update(1 / 30.0);
        Assert.Equal(new[] { "driver", "solver" }, log);
        Assert.Equal(0.5f, Morph(s, SyntheticVrmBuilder.OhTarget), 5);
        Assert.NotEqual(tipRest, s.Nodes.GetWorld(SyntheticVrmBuilder.Hair3).Translation);
        // the hair skin palette reflects the solver's rotation
        var hairDraw = s.Draws.First(d => d.Tag == VAANI.Render.Model.AvatarMaterialTag.Hair);
        Assert.NotEqual(Matrix4x4.Identity, hairDraw.Palette[2]);
        Assert.Equal(1 / 30.0, s.TimeSeconds, 9);
        Assert.Equal(1, s.FrameIndex);
        s.Update(10); // clamped
        Assert.Equal(1 / 30.0 + VrmScene.MaxDeltaSeconds, s.TimeSeconds, 9);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Update(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Update(double.NaN));
    }

    [Fact]
    public void Anchors_are_present_and_mouth_center_is_in_front_of_lower_face()
    {
        var a = Scene().Anchors;
        Assert.NotNull(a.Hips); Assert.NotNull(a.Neck); Assert.NotNull(a.Head);
        Assert.InRange(a.HeadTopY!.Value, 1.55f, 1.61f);
        Assert.InRange(a.FeetY, 0f, 0.06f);
        var mouth = a.MouthCenter!.Value;
        Assert.True(mouth.Y < a.Head!.Value.Y && mouth.Z > a.Head.Value.Z + 0.05f, $"mouth {mouth}");
        Assert.True(Vector3.Distance(new Vector3(0, 1.53f, 0.09f), a.LookAtOrigin!.Value) < 1e-5f, a.LookAtOrigin.ToString());
    }

    [Fact]
    public void Update_path_is_allocation_free_over_600_frames()
    {
        var s = Scene(new SyntheticVrmOptions { FaceMorphTargets = 80, ExtraBodyJoints = 150, LookAtBone = true });
        int aa = s.Model.Expressions.IndexOf(ExpressionPreset.Aa);
        var driver = new LambdaDriver((dt, p) =>
        {
            p.SetExpressionWeight(aa, (float)(0.5 + 0.5 * Math.Sin(dt)));
            p.SetExpressionWeight(ExpressionPreset.Blink, 0.3f);
            p.GazeYawDegrees = 10f;
            p.SetBoneRotationOffset(VrmHumanBone.Head, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.05f));
        });
        s.AddPoseDriver(driver);
        for (int i = 0; i < 30; i++) s.Update(1 / 60.0); // warm-up (JIT)
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 600; i++) s.Update(1 / 60.0);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 1024, $"VrmScene.Update allocated {allocated} bytes over 600 frames");
    }

    internal sealed class LambdaDriver(Action<double, IAvatarPose> drive) : IAvatarPoseDriver
    {
        public void Drive(double deltaSeconds, IAvatarPose pose) => drive(deltaSeconds, pose);
    }

    internal sealed class LambdaSolver(Action<IAvatarNodeAccess> solve) : IAvatarNodeSolver
    {
        public int Resets;
        public string Name => "test solver";
        public void Solve(double deltaSeconds, IAvatarNodeAccess nodes) => solve(nodes);
        public void Reset(IAvatarNodeAccess nodes) => Resets++;
    }
}
