// AV-b: FaceDriver (face engine -> IAvatarPose) on tiny synthetic VRM 1.0 and 0.x models, and on the real dev models when present.
using System.Numerics;
using VAANI.Avatar;
using VAANI.Render.Face;
using VAANI.Render.Vrm;
using VAANI.Tests.Avatar.Vrm;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Avatar.Face;

/// <summary>A fact skipped with a reason when a dev-only model file is not on this machine (dev-assets/ is gitignored).</summary>
public sealed class DevModelFactAttribute : FactAttribute
{
    public DevModelFactAttribute(string relativePath)
    {
        if (DevModels.Find(relativePath) is null)
            Skip = $"dev-only model '{relativePath}' is not present on this machine (dev-assets/ is gitignored); test skipped.";
    }
}

internal static class DevModels
{
    public static string? Find(string relative, [System.Runtime.CompilerServices.CallerFilePath] string thisFile = "")
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(thisFile) ?? "" })
        {
            var dir = start.Length == 0 ? null : new DirectoryInfo(start);
            while (dir is not null)
            {
                var p = Path.Combine(dir.FullName, "dev-assets", relative);
                if (File.Exists(p)) return p;
                dir = dir.Parent;
            }
        }
        return null;
    }
}

public class FaceDriverTests
{
    private readonly ITestOutputHelper _out;
    public FaceDriverTests(ITestOutputHelper output) => _out = output;

    private static VrmScene Scene(SyntheticVrmOptions? o = null)
    {
        var r = VrmLoader.LoadBytes(SyntheticVrmBuilder.Build(o), "synthetic.vrm");
        Assert.True(r.Success, r.Message);
        return new VrmScene(r.Model!);
    }

    private static void Frames(VrmScene s, int n, double dt = 1.0 / 60) { for (int i = 0; i < n; i++) s.Update(dt); }

    private static float Mouth(IAvatarPose p) =>
        new[] { ExpressionPreset.Aa, ExpressionPreset.Ih, ExpressionPreset.Ou, ExpressionPreset.Ee, ExpressionPreset.Oh }
            .Sum(x => p.Expressions.Has(x) ? p.GetExpressionWeight(p.Expressions.IndexOf(x)) : 0f);

    [Fact]
    public void Visemes_drive_the_vowel_expressions_and_closure_wins_on_a_VRM_1_model()
    {
        var s = Scene(); var d = new FaceDriver(seed: 3); d.Bind(s.Model); s.AddPoseDriver(d);
        d.SetPresence(FacePresence.Speaking);
        Assert.True(d.PushVisemeId("v2", 1f, 0.4));
        Frames(s, 20);
        Assert.True(s.Pose.GetExpressionWeight(s.Model.Expressions.IndexOf(ExpressionPreset.Aa)) > 0.5f);
        d.PushVisemeId("v21", 1f, 0.2);
        Frames(s, 6);
        Assert.True(Mouth(s.Pose) < 0.05f, $"closure leaves the mouth open: {Mouth(s.Pose)}");
    }

    [Fact]
    public void Non_viseme_ids_are_reported_not_swallowed_and_envelope_is_routed()
    {
        var d = new FaceDriver(seed: 1);
        Assert.False(d.PushVisemeId("zz", 1f));
        Assert.False(d.PushVisemeId(null, 1f));
        Assert.True(d.PushVisemeId("envelope", 0.7f));
        Assert.True(d.PushVisemeId("v7", 1f));
    }

    [Fact]
    public void Emotion_reaches_the_expression_weights_and_decays()
    {
        var s = Scene(); var d = new FaceDriver(seed: 3); d.Bind(s.Model); s.AddPoseDriver(d);
        d.SetEmotion(FaceEmotion.Concerned, 0.6);
        Frames(s, 60);
        int sad = s.Model.Expressions.IndexOf(ExpressionPreset.Sad);
        Assert.InRange(s.Pose.GetExpressionWeight(sad), 0.3f, 0.4f);
        Frames(s, 60 * 6);
        Assert.True(s.Pose.GetExpressionWeight(sad) < 0.02f, "decays to neutral after the hold");
    }

    [Fact]
    public void VRM_0x_without_surprised_uses_bone_fallback_and_reports_the_gap()
    {
        var s = Scene(new SyntheticVrmOptions { Vrm1 = false, LookAtBone = true });
        Assert.False(s.Model.Expressions.Has(ExpressionPreset.Surprised));
        var d = new FaceDriver(seed: 3); d.Bind(s.Model); s.AddPoseDriver(d);
        Assert.Contains(d.Gaps, g => g.MissingPreset == "surprised");
        d.SetEmotion(FaceEmotion.Surprised, 0.85);
        Frames(s, 60);
        Assert.False(s.Pose.SetExpressionWeight(ExpressionPreset.Surprised, 0f));          // never written
        var head = s.Pose.GetBoneRotationOffset(VrmHumanBone.Head);
        Assert.NotEqual(Quaternion.Identity, head);
        Assert.Contains("face gaps", d.DiagnosticsLine);
    }

    [Fact]
    public void Thinking_gaze_goes_through_the_pose_gaze_angles_for_a_bone_lookAt_model()
    {
        var s = Scene(new SyntheticVrmOptions { Vrm1 = false, LookAtBone = true });
        var d = new FaceDriver(seed: 3); d.Bind(s.Model); s.AddPoseDriver(d);
        d.SetPresence(FacePresence.Thinking); d.SetEmotion(FaceEmotion.Thinking, 0.6);
        Frames(s, 90);
        Assert.True(s.Pose.GazePitchDegrees > 8f, $"pitch {s.Pose.GazePitchDegrees}");
        Assert.True(s.Pose.GazeYawDegrees < -12f, $"yaw {s.Pose.GazeYawDegrees}");
        // the look* expressions are never written by the driver (the scene derives them from the gaze for expression-type models)
        foreach (var p in new[] { ExpressionPreset.LookUp, ExpressionPreset.LookDown, ExpressionPreset.LookLeft, ExpressionPreset.LookRight })
            if (s.Model.Expressions.Has(p)) Assert.Equal(0f, s.Pose.GetExpressionWeight(s.Model.Expressions.IndexOf(p)));
    }

    [Fact]
    public void Axis_conversion_matches_the_pose_contract()
    {
        var down = FaceDriver.Rot(-10, 0, 0);     // head DOWN 10 deg = +X rotation (AVATAR_CONTRACTS: +X tips the head down)
        Assert.True(down.X > 0.08f);
        Assert.True(FaceDriver.Rot(10, 0, 0).X < -0.08f);                 // pitch up
        Assert.True(FaceDriver.Rot(0, 10, 0).Y > 0.08f);                  // yaw to the viewer's right = avatar's left = +Y
        Assert.True(FaceDriver.Rot(0, 0, 10).Z < -0.08f);                 // roll to the viewer's right = -Z
        Assert.Equal(Quaternion.Identity, FaceDriver.Rot(0, 0, 0));
    }

    [Fact]
    public void Legacy_controller_events_map_without_faking()
    {
        var d = new FaceDriver(seed: 1);
        d.OnPresence(AvatarPresenceState.Listening); Assert.Equal(FacePresence.Listening, d.Engine.Presence);
        d.OnPresence(AvatarPresenceState.Interrupted); Assert.Equal(FacePresence.Idle, d.Engine.Presence);
        d.OnEmotion(VAANI.Avatar.AvatarEmotion.Concerned); Assert.Equal(FaceEmotion.Concerned, d.Engine.Emotion);
        d.OnEmotion(VAANI.Avatar.AvatarEmotion.Excited); Assert.Equal(FaceEmotion.Happy, d.Engine.Emotion);
        d.OnViseme(new AvatarVisemeFrame("v8", 1f, 0));
        d.OnLookAt(0.5f, -0.5f);
        d.OnLookAt(float.NaN, 0f);                                       // back to the user
        d.OnHaltLipSync();
    }

    [Fact]
    public void Scene_update_with_the_face_driver_allocates_nothing_over_600_frames()
    {
        var s = Scene(); var d = new FaceDriver(seed: 5); d.Bind(s.Model); s.AddPoseDriver(d);
        d.SetPresence(FacePresence.Speaking);
        Frames(s, 200);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 600; i++)
        {
            if (i % 6 == 0) d.PushVisemeId(i % 12 == 0 ? "v2" : "v21", 1f, 0.08);
            if (i % 150 == 0) d.SetEmotion((FaceEmotion)((i / 150) % 10), 0.6);
            s.Update(1.0 / 60);
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(after - before <= 512, $"allocated {after - before} bytes over 600 frames");
    }

    // ---- real dev models (skipped with a message when absent) ----

    private void DriveRealModel(string relative, bool expectSurprisedGap)
    {
        var path = DevModels.Find(relative)!;
        var r = VrmLoader.Load(path);
        Assert.True(r.Success, r.Message);
        var s = new VrmScene(r.Model!);
        var d = new FaceDriver(seed: 9); d.Bind(r.Model!); s.AddPoseDriver(d);
        d.SetPresence(FacePresence.Speaking);
        foreach (var emo in new[] { FaceEmotion.Warm, FaceEmotion.Concerned, FaceEmotion.Apologetic, FaceEmotion.Surprised, FaceEmotion.Curious, FaceEmotion.Thinking })
        {
            d.SetEmotion(emo, 0.8);
            for (int i = 0; i < 90; i++)
            {
                if (i % 5 == 0) d.PushVisemeId("v" + new[] { 2, 7, 21, 4, 6, 8 }[(i / 5) % 6], 1f, 0.08);
                s.Update(1.0 / 60);
            }
            Assert.True(float.IsFinite(s.Pose.GazeYawDegrees) && float.IsFinite(s.Pose.GazePitchDegrees));
            for (int e = 0; e < s.Model.Expressions.Count; e++) Assert.True(float.IsFinite(s.Pose.GetExpressionWeight(e)));
        }
        foreach (var g in d.Gaps) _out.WriteLine($"{relative}: GAP {g}");
        _out.WriteLine($"{relative}: lookAt={r.Model!.LookAt.Type}, expressions={s.Model.Expressions.Count}, {d.DiagnosticsLine}");
        Assert.Equal(expectSurprisedGap, d.Gaps.Any(g => g.MissingPreset == "surprised"));
    }

    [DevModelFact("Seed-san/Seed-san.vrm")]
    public void Seed_san_VRM_1_is_driven_by_the_face_engine() => DriveRealModel("Seed-san/Seed-san.vrm", expectSurprisedGap: false);

    [DevModelFact("VRoid-pixiv/2818922592115760586.vrm")]
    public void VRoid_VRM_0x_is_driven_by_the_face_engine_with_the_surprised_gap_reported() => DriveRealModel("VRoid-pixiv/2818922592115760586.vrm", expectSurprisedGap: true);
}
