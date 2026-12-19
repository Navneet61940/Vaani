// AV-b: a model that lacks expressions (VRM 0.x VRoid: no 'surprised', bone-type lookAt) is driven honestly: bone fallback + reported gaps.
using VAANI.Render.Face;
using Xunit;

namespace VAANI.Tests.Avatar.Face;

public class FaceCapabilityTests
{
    // VRoid VRM 0.x preset names as measured on the dev model (no 'surprised', no lookUp/Down/Left/Right expressions, lookAt = Bone)
    private static readonly string[] VRoid = ["neutral", "a", "i", "u", "e", "o", "blink", "blink_l", "blink_r", "angry", "fun", "joy", "sorrow"];
    private static readonly string[] SeedSan = ["aa", "ih", "ou", "ee", "oh", "blink", "blinkLeft", "blinkRight", "happy", "angry", "sad", "surprised", "relaxed", "neutral", "lookUp", "lookDown", "lookLeft", "lookRight"];

    [Fact]
    public void Names_of_VRM_0x_and_1_0_map_to_the_same_channels()
    {
        foreach (var (n, e) in new (string, FaceExpression)[]
        {
            ("a", FaceExpression.Aa), ("i", FaceExpression.Ih), ("u", FaceExpression.Ou), ("e", FaceExpression.Ee), ("o", FaceExpression.Oh),
            ("joy", FaceExpression.Happy), ("sorrow", FaceExpression.Sad), ("fun", FaceExpression.Relaxed), ("blink_l", FaceExpression.BlinkLeft),
            ("blink_r", FaceExpression.BlinkRight), ("BlinkLeft", FaceExpression.BlinkLeft), ("LookUp", FaceExpression.LookUp), ("surprised", FaceExpression.Surprised),
        })
        {
            Assert.True(FaceModelCaps.TryMap(n, out var got), n); Assert.Equal(e, got);
        }
        Assert.False(FaceModelCaps.TryMap("unknown", out _)); Assert.False(FaceModelCaps.TryMap(null, out _));
    }

    [Fact]
    public void A_complete_model_has_no_gaps_and_VRoid_reports_exactly_the_missing_features()
    {
        Assert.Empty(FaceModelCaps.FromNames(SeedSan, FaceGazeMode.Expression).Gaps());
        var gaps = FaceModelCaps.FromNames(VRoid, FaceGazeMode.Bone).Gaps();
        Assert.Contains(gaps, g => g.MissingPreset == "surprised" && g.Fallback.Contains("head"));
        Assert.DoesNotContain(gaps, g => g.MissingPreset is "happy" or "sad" or "angry" or "relaxed" or "blink");
        Assert.DoesNotContain(gaps, g => g.MissingPreset.StartsWith("look"));   // bone gaze: the look presets are not needed
        Assert.All(gaps, g => Assert.False(string.IsNullOrWhiteSpace(g.ToString())));
        var expr = FaceModelCaps.FromNames(VRoid, FaceGazeMode.Expression).Gaps();
        Assert.Contains(expr, g => g.MissingPreset == "lookUp");                // expression gaze without look presets is reported
    }

    [Fact]
    public void Engine_exposes_the_gaps_of_the_bound_model()
    {
        var e = new FaceEngine(null, 1);
        Assert.Empty(e.Gaps);
        e.BindModel(FaceModelCaps.FromNames(VRoid, FaceGazeMode.Bone));
        Assert.Single(e.Gaps, g => g.MissingPreset == "surprised");
    }

    private static FaceEngine Vroid(int seed = 4)
    {
        var e = new FaceEngine(null, seed);
        e.BindModel(FaceModelCaps.FromNames(VRoid, FaceGazeMode.Bone));
        return e;
    }

    [Fact]
    public void Missing_presets_are_never_written_not_even_by_other_emotions()
    {
        var caps = FaceModelCaps.FromNames(VRoid, FaceGazeMode.Bone);
        foreach (var emo in Enum.GetValues<FaceEmotion>())
            foreach (var p in new[] { FacePresence.Idle, FacePresence.Listening, FacePresence.Thinking, FacePresence.Speaking })
            {
                var e = Vroid(); e.SetPresence(p); e.SetEmotion(emo, 0.9);
                if (p == FacePresence.Speaking) e.PushViseme(2, 0.5);
                FaceEngineTests.Run(e, 1.5);
                foreach (var x in Enum.GetValues<FaceExpression>())
                    if (!caps.Has(x)) Assert.Equal(0f, e.Output[x]);
            }
    }

    [Fact]
    public void Surprised_and_curious_fall_back_to_head_pose_without_a_surprised_weight()
    {
        var baseline = Vroid(); FaceEngineTests.Run(baseline, 1.2);
        var sur = Vroid(); sur.SetEmotion(FaceEmotion.Surprised, 0.85); FaceEngineTests.Run(sur, 1.2);
        Assert.Equal(0f, sur.Output[FaceExpression.Surprised]);
        float dPitch = (sur.Output.HeadPitch + sur.Output.NeckPitch) - (baseline.Output.HeadPitch + baseline.Output.NeckPitch);
        Assert.True(dPitch > 2.5f, $"head lift {dPitch}");
        var cur = Vroid(); cur.SetEmotion(FaceEmotion.Curious, 0.8); FaceEngineTests.Run(cur, 1.2);
        Assert.Equal(0f, cur.Output[FaceExpression.Surprised]);
        float dRoll = Math.Abs((cur.Output.HeadRoll + cur.Output.NeckRoll) - (baseline.Output.HeadRoll + baseline.Output.NeckRoll));
        Assert.True(dRoll > 3f, $"curious tilt {dRoll}");
    }

    [Fact]
    public void Listening_brow_raise_is_a_small_head_lift_when_the_model_has_no_brow_shape()
    {
        var idle = Vroid(6); var lis = Vroid(6);
        lis.SetPresence(FacePresence.Listening);
        FaceEngineTests.Run(idle, 2); FaceEngineTests.Run(lis, 2);
        Assert.Equal(0f, lis.Output[FaceExpression.Surprised]);
        float lift = (lis.Output.HeadPitch + lis.Output.NeckPitch) - (idle.Output.HeadPitch + idle.Output.NeckPitch);
        Assert.InRange(lift, 0.5f, 4f);
        Assert.Contains(lis.Gaps, g => g.MissingPreset == "surprised");
    }

    [Fact]
    public void Bone_gaze_model_gets_eye_angles_and_no_look_expression_weights()
    {
        var e = Vroid(); e.SetPresence(FacePresence.Thinking); e.SetEmotion(FaceEmotion.Thinking, 0.6);
        FaceEngineTests.Run(e, 1.5);
        foreach (var x in new[] { FaceExpression.LookUp, FaceExpression.LookDown, FaceExpression.LookLeft, FaceExpression.LookRight }) Assert.Equal(0f, e.Output[x]);
        Assert.True(e.Output.LeftEyePitch > 8f && e.Output.RightEyePitch > 8f, "eyes up");
        Assert.True(e.Output.LeftEyeYaw < -12f && e.Output.RightEyeYaw < -12f, "eyes to the viewer's left");
        Assert.NotEqual(e.Output.LeftEyeYaw, e.Output.RightEyeYaw);           // tiny vergence asymmetry
    }

    [Fact]
    public void Bone_gaze_saccades_move_the_eye_bones_in_micro_steps()
    {
        var e = Vroid(); FaceEngineTests.Run(e, 1);
        float lo = float.MaxValue, hi = float.MinValue; float maxAbs = 0;
        FaceEngineTests.Run(e, 20, FaceEngineTests.Dt, _ =>
        {
            lo = Math.Min(lo, e.Output.LeftEyeYaw); hi = Math.Max(hi, e.Output.LeftEyeYaw);
            maxAbs = Math.Max(maxAbs, Math.Max(Math.Abs(e.Output.LeftEyeYaw), Math.Abs(e.Output.LeftEyePitch)));
        });
        Assert.True(hi - lo > 0.2f, "saccades move the eyes");
        Assert.True(maxAbs < 3.0f, $"toward the user: micro saccades only ({maxAbs} deg)");
    }

    [Fact]
    public void Expression_gaze_model_gets_look_weights_and_the_same_eye_angles()
    {
        var e = new FaceEngine(null, 4); e.BindModel(FaceModelCaps.FromNames(SeedSan, FaceGazeMode.Expression));
        e.SetGazeTarget(20, -10); FaceEngineTests.Run(e, 1);
        Assert.True(e.Output[FaceExpression.LookRight] > 0.6f); Assert.True(e.Output[FaceExpression.LookDown] > 0.3f);
        Assert.Equal(0f, e.Output[FaceExpression.LookLeft]); Assert.Equal(0f, e.Output[FaceExpression.LookUp]);
        Assert.True(e.Output.LeftEyeYaw > 15f);
    }

    [Fact]
    public void Model_without_vowel_presets_writes_no_mouth_weights()
    {
        var e = new FaceEngine(null, 1); e.BindModel(FaceModelCaps.FromNames(["blink", "happy"], FaceGazeMode.Bone));
        e.SetPresence(FacePresence.Speaking); e.PushViseme(2, 0.5); FaceEngineTests.Run(e, 0.3);
        Assert.Equal(0f, FaceEngineTests.Sum5(e.Output));
        Assert.Contains(e.Gaps, g => g.MissingPreset == "aa");
    }

    [Fact]
    public void None_caps_still_animate_by_bone_pose_only()
    {
        var e = new FaceEngine(null, 1); e.BindModel(FaceModelCaps.None());
        e.SetEmotion(FaceEmotion.Apologetic, 0.7); FaceEngineTests.Run(e, 1.2);
        foreach (var w in e.Output.Weights) Assert.Equal(0f, w);
        Assert.True(e.Output.HeadPitch + e.Output.NeckPitch < -3f);
        Assert.True(e.Gaps.Count >= 5);
    }
}
