using VAANI.Avatar;
using VAANI.Render;
using VAANI.Render.Animation;
using VAANI.Render.Model;
using Xunit;

namespace VAANI.Tests.Render.Animation;

public class AvatarAnimatorTests
{
    [Fact]
    public void Capabilities_BaseGlb_AreTheHonestMeasuredValues()
    {
        var model = AnimationTestAssets.BaseModel;
        var caps = RigMap.Resolve(model).Capabilities;
        Assert.False(caps.HasMorphTargets);
        Assert.Equal(0, caps.MorphTargetCount);
        Assert.False(caps.HasJawBone);
        Assert.False(caps.HasEyelidBones);
        Assert.False(caps.HasExpressionBones);
        Assert.Equal(0, caps.AnimationClipCount);
        Assert.Equal(52, caps.JointCount);
        Assert.Equal(LipSyncMode.None, caps.LipSync);
        Assert.False(caps.CanBlink);
        Assert.Equal("interim bone-driven: body/head poses only - no lip-sync, no blink (asset has no face rig)", caps.Label);
    }

    [Fact]
    public void RigBinding_BaseGlb_FindsTheBodyRoles()
    {
        var model = AnimationTestAssets.BaseModel;
        var b = RigMap.Resolve(model);
        foreach (var role in new[] { RigRole.Hips, RigRole.Spine, RigRole.Spine1, RigRole.Spine2, RigRole.Neck, RigRole.Head, RigRole.LeftShoulder, RigRole.RightShoulder })
        {
            int node = b.NodeOf(role);
            Assert.True(node >= 0, $"{role} not found");
            Assert.Equal(role.ToString(), model.Skeleton.Nodes[node].Name);
        }
        foreach (var role in new[] { RigRole.Jaw, RigRole.LeftEyelid, RigRole.RightEyelid, RigRole.LeftBrow, RigRole.RightBrow })
            Assert.Equal(-1, b.NodeOf(role));
    }

    [Fact]
    public void Capabilities_SyntheticFixtures_MatchTheirRigs()
    {
        var jaw = RigMap.Resolve(AnimationTestAssets.LoadFixture(AnimationTestAssets.JawOnly)).Capabilities;
        Assert.Equal(LipSyncMode.JawBone, jaw.LipSync);
        Assert.True(jaw.HasJawBone);
        Assert.False(jaw.CanBlink);
        Assert.Equal(7, jaw.JointCount);

        var morph = RigMap.Resolve(AnimationTestAssets.LoadFixture(AnimationTestAssets.MorphsOnly)).Capabilities;
        Assert.Equal(LipSyncMode.MorphVisemes, morph.LipSync);
        Assert.True(morph.HasMorphTargets);
        Assert.Equal(6, morph.MorphTargetCount);
        Assert.True(morph.CanBlink);
        Assert.False(morph.HasJawBone);

        var lids = RigMap.Resolve(AnimationTestAssets.LoadFixture(AnimationTestAssets.EyelidsOnly)).Capabilities;
        Assert.True(lids.HasEyelidBones);
        Assert.True(lids.CanBlink);
        Assert.Equal(LipSyncMode.None, lids.LipSync);
    }

    [Fact]
    public void Blink_IsDisabledOnBaseGlb()
    {
        var anim = AnimationTestAssets.Animator(AnimationTestAssets.BaseModel);
        Assert.False(anim.BlinkEnabled);
        Assert.NotNull(anim.Binding.BlinkDisabledReason);
        for (int i = 0; i < 300; i++)
        {
            anim.Update(1.0 / 30);
            Assert.Equal(0f, anim.CurrentBlink);
        }
    }

    [Fact]
    public void Blink_RunsOnEyelidBones()
    {
        var model = AnimationTestAssets.LoadFixture(AnimationTestAssets.EyelidsOnly);
        var anim = AnimationTestAssets.Animator(model);
        Assert.True(anim.BlinkEnabled);
        Assert.Null(anim.Binding.BlinkDisabledReason);
        int lid = anim.Binding.NodeOf(RigRole.LeftEyelid);
        var rest = model.Skeleton.CreateRestPose()[lid];
        float maxAngle = 0f, maxBlink = 0f;
        int blinksStarted = 0; float prev = 0f;
        for (int i = 0; i < 600; i++) // 10 s at 60 Hz
        {
            anim.Update(1.0 / 60);
            float v = anim.CurrentBlink;
            if (v > 0f && prev == 0f) blinksStarted++;
            prev = v;
            maxBlink = MathF.Max(maxBlink, v);
            maxAngle = MathF.Max(maxAngle, PoseBlend.AngleBetween(rest.Rotation, anim.CurrentLocalPose[lid].Rotation));
        }
        Assert.True(maxBlink > 0.8f, $"max blink {maxBlink}");
        Assert.True(blinksStarted >= 2, $"blinks {blinksStarted}");
        Assert.True(maxAngle > 0.8f * RigMap.EyelidCloseDegrees * MathF.PI / 180f, $"lid angle {maxAngle}");
    }

    [Fact]
    public void Blink_RunsOnBlinkMorph()
    {
        var model = AnimationTestAssets.LoadFixture(AnimationTestAssets.MorphsOnly);
        var anim = AnimationTestAssets.Animator(model);
        int blinkMorph = model.MorphTargetNames.ToList().IndexOf("blink");
        Assert.True(blinkMorph >= 0);
        float max = 0f;
        for (int i = 0; i < 300; i++)
        {
            anim.Update(1.0 / 60);
            max = MathF.Max(max, anim.CurrentMorphWeights[blinkMorph]);
        }
        Assert.True(max > 0.8f, $"blink morph max {max}");
    }

    [Fact]
    public void EmotionPoses_ArePairwiseDistinct_OnBaseGlb()
    {
        var model = AnimationTestAssets.BaseModel;
        var poses = new Dictionary<AvatarEmotion, PoseBuffer>();
        foreach (var e in Enum.GetValues<AvatarEmotion>())
        {
            var anim = AnimationTestAssets.Animator(model);
            anim.Mixer.SetWeight("breathing", 0f);
            anim.SetEmotion(e);
            for (int i = 0; i < 30; i++) anim.Update(1.0 / 60);
            Assert.Equal(e, anim.CurrentEmotion);
            poses[e] = anim.SnapshotPose();
        }
        var all = Enum.GetValues<AvatarEmotion>();
        for (int i = 0; i < all.Length; i++)
            for (int j = i + 1; j < all.Length; j++)
            {
                float d = PoseBuffer.Distance(poses[all[i]], poses[all[j]]);
                Assert.True(d > 0.02f, $"{all[i]} vs {all[j]} distance {d}");
            }
    }

    [Fact]
    public void Presence_CrossFadesWithin150To250Ms()
    {
        Assert.InRange(AvatarAnimator.PresenceFadeSeconds, 0.15, 0.25);
        var model = AnimationTestAssets.BaseModel;
        var anim = AnimationTestAssets.Animator(model);
        anim.Mixer.SetWeight("breathing", 0f);
        anim.Update(0.1);
        var idle = anim.SnapshotPose();
        anim.SetPresence(AvatarPresenceState.Thinking);
        anim.Update(0.1);
        var mid = anim.SnapshotPose();
        anim.Update(0.15);
        var end = anim.SnapshotPose();
        anim.Update(0.5);
        var later = anim.SnapshotPose();
        float total = PoseBuffer.Distance(idle, end);
        Assert.True(total > 0.05f, $"thinking pose too close to idle: {total}");
        float dMid = PoseBuffer.Distance(idle, mid);
        Assert.True(dMid > 0.1f * total && dMid < 0.9f * total, $"mid-fade {dMid} of {total}");
        Assert.True(PoseBuffer.Distance(end, later) < 1e-4f, "fade must be complete after 250 ms");
        Assert.Equal(AvatarPresenceState.Thinking, anim.Presence);
    }

    [Fact]
    public void ListeningLean_AndThinkingTilt_DifferFromIdle()
    {
        var model = AnimationTestAssets.BaseModel;
        PoseBuffer Settle(AvatarPresenceState s)
        {
            var a = AnimationTestAssets.Animator(model);
            a.Mixer.SetWeight("breathing", 0f);
            a.SetPresence(s);
            a.Update(0.5);
            return a.SnapshotPose();
        }
        var idle = Settle(AvatarPresenceState.Idle);
        var listen = Settle(AvatarPresenceState.Listening);
        var think = Settle(AvatarPresenceState.Thinking);
        Assert.True(PoseBuffer.Distance(idle, listen) > 0.05f);
        Assert.True(PoseBuffer.Distance(idle, think) > 0.05f);
        Assert.True(PoseBuffer.Distance(listen, think) > 0.05f);
    }

    [Fact]
    public void Breathing_MovesTheChestAtQuarterHertz()
    {
        var anim = AnimationTestAssets.Animator(AnimationTestAssets.BaseModel);
        int spine2 = anim.Binding.NodeOf(RigRole.Spine2);
        var samples = new List<float>();
        var rest = AnimationTestAssets.BaseModel.Skeleton.CreateRestPose()[spine2].Rotation;
        for (int i = 0; i < 4 * 30; i++)
        {
            anim.Update(1.0 / 30);
            samples.Add(PoseBlend.AngleBetween(rest, anim.CurrentLocalPose[spine2].Rotation));
        }
        Assert.True(samples.Max() > 0.01f, "breathing must move Spine2");
        Assert.Equal(0.25, BreathingLayer.FrequencyHz);
        Assert.Equal(0f, BreathingLayer.Phase(4.0), 4); // one full period
    }

    [Fact]
    public void HaltLipSyncImmediate_JawFixture_ZeroAfterOneUpdate()
    {
        var anim = AnimationTestAssets.Animator(AnimationTestAssets.LoadFixture(AnimationTestAssets.JawOnly));
        anim.SetPresence(AvatarPresenceState.Speaking);
        foreach (var f in AvatarStateMachine.TextToVisemeTimeline("aaaa oooo aaaa", 2.0)) anim.PushViseme(f);
        float max = 0f;
        for (int i = 0; i < 20; i++) { anim.Update(1.0 / 60); max = MathF.Max(max, anim.CurrentJawOpen); }
        Assert.True(max > 0.5f, $"jaw never opened: {max}");
        Assert.True(anim.QueuedVisemeCount > 0);
        Assert.True(anim.CurrentJawOpen > 0.3f);

        anim.HaltLipSyncImmediate();
        anim.Update(1.0 / 60);
        Assert.Equal(0f, anim.CurrentJawOpen);
        Assert.Equal(0, anim.QueuedVisemeCount);
        Assert.Equal(AvatarPresenceState.Interrupted, anim.Presence);
        int jaw = anim.Binding.NodeOf(RigRole.Jaw);
        var restJaw = AnimationTestAssets.LoadFixture(AnimationTestAssets.JawOnly).Skeleton.CreateRestPose()[jaw];
        Assert.Equal(restJaw, anim.CurrentLocalPose[jaw]);
        // frames pushed after the barge-in are dropped until presence changes (mirrors AvatarStateMachine)
        anim.PushViseme(new AvatarVisemeFrame("aa", 1f, 0));
        for (int i = 0; i < 10; i++) { anim.Update(1.0 / 60); Assert.Equal(0f, anim.CurrentJawOpen); }
    }

    [Fact]
    public void HaltLipSyncImmediate_MorphFixture_EveryVisemeWeightZeroAfterOneUpdate()
    {
        var model = AnimationTestAssets.LoadFixture(AnimationTestAssets.MorphsOnly);
        var anim = AnimationTestAssets.Animator(model);
        anim.SetPresence(AvatarPresenceState.Speaking);
        anim.PushViseme(new AvatarVisemeFrame("aa", 1f, 0));
        anim.PushViseme(new AvatarVisemeFrame("oh", 0.8f, 0.2));
        for (int i = 0; i < 9; i++) anim.Update(1.0 / 60);
        int aa = model.MorphTargetNames.ToList().IndexOf("aa");
        Assert.True(anim.CurrentVisemeMorphWeights[aa] > 0.5f);
        anim.HaltLipSyncImmediate();
        anim.Update(1.0 / 60);
        Assert.All(anim.CurrentVisemeMorphWeights, w => Assert.Equal(0f, w));
        foreach (var name in new[] { "aa", "ih", "ou", "ee", "oh" })
            Assert.Equal(0f, anim.CurrentMorphWeights[model.MorphTargetNames.ToList().IndexOf(name)]);
    }

    [Fact]
    public void Visemes_FollowTheTimeline_AndDriveTheRightMorph()
    {
        var model = AnimationTestAssets.LoadFixture(AnimationTestAssets.MorphsOnly);
        var names = model.MorphTargetNames.ToList();
        var anim = AnimationTestAssets.Animator(model);
        anim.PushViseme(new AvatarVisemeFrame("ou", 1f, 0.0));
        anim.PushViseme(new AvatarVisemeFrame("ee", 1f, 0.5));
        anim.Update(0.3);
        Assert.Equal("ou", anim.ActiveVisemeId);
        Assert.True(anim.CurrentVisemeMorphWeights[names.IndexOf("ou")] > 0.95f);
        Assert.Equal(0f, anim.CurrentVisemeMorphWeights[names.IndexOf("ee")]);
        anim.Update(0.3);
        Assert.Equal("ee", anim.ActiveVisemeId);
        Assert.True(anim.CurrentVisemeMorphWeights[names.IndexOf("ee")] > 0.95f);
        Assert.True(anim.CurrentVisemeMorphWeights[names.IndexOf("ou")] < 0.1f);
        Assert.Throws<ArgumentException>(() => anim.PushViseme(new AvatarVisemeFrame("zz", 1f, 0)));
    }

    [Fact]
    public void Visemes_OnBaseGlb_DoNotChangeThePose()
    {
        var model = AnimationTestAssets.BaseModel;
        var a = AnimationTestAssets.Animator(model);
        var b = AnimationTestAssets.Animator(model);
        a.SetPresence(AvatarPresenceState.Speaking);
        b.SetPresence(AvatarPresenceState.Speaking);
        foreach (var f in AvatarStateMachine.TextToVisemeTimeline("namaste, aap kaise ho? मैं ठीक हूँ", 2.0)) a.PushViseme(f);
        for (int i = 0; i < 90; i++)
        {
            a.Update(1.0 / 45); b.Update(1.0 / 45);
            Assert.Equal(0f, a.CurrentJawOpen);
            Assert.Equal(0f, PoseBuffer.Distance(a.SnapshotPose(), b.SnapshotPose()));
        }
    }

    [Fact]
    public void Animator_RejectsBadInput()
    {
        var anim = AnimationTestAssets.Animator(AnimationTestAssets.BaseModel);
        Assert.Throws<ArgumentOutOfRangeException>(() => anim.Update(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => anim.Update(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => anim.SetEmotion((AvatarEmotion)99));
        Assert.Throws<ArgumentException>(() => new AvatarAnimator(AnimationTestAssets.BaseModel.Skeleton, anim.Binding, 3));
    }
}
