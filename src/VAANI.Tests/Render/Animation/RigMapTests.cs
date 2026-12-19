using VAANI.Render;
using VAANI.Render.Animation;
using Xunit;

namespace VAANI.Tests.Render.Animation;

public class RigMapTests
{
    [Theory]
    [InlineData("JawlineDecor")]
    [InlineData("HeadTop_End")]
    [InlineData("mixamorig:HeadTop_End")]
    [InlineData("Head_end")]
    [InlineData("Headphones")]
    [InlineData("Jaw_Decor")]
    [InlineData("LowerJawline")]
    [InlineData("LeftEye")]          // eyeball, not an eyelid
    [InlineData("RightEyeLash")]
    [InlineData("Necklace")]
    [InlineData("Spine2_end")]
    [InlineData("LeftShoulderPad")]
    [InlineData("HipsCloth")]
    [InlineData("")]
    public void LookAlikeNames_DoNotMapToAnyRole(string name)
    {
        Assert.Null(RigMap.MatchRole(name));
    }

    [Theory]
    [InlineData("Hips", RigRole.Hips)]
    [InlineData("mixamorig:Hips", RigRole.Hips)]
    [InlineData("mixamorig1:Spine1", RigRole.Spine1)]
    [InlineData("J_Bip_C_Head", RigRole.Head)]
    [InlineData("J_Bip_C_Neck", RigRole.Neck)]
    [InlineData("J_Bip_C_UpperChest", RigRole.Spine2)]
    [InlineData("J_Bip_L_Shoulder", RigRole.LeftShoulder)]
    [InlineData("J_Bip_R_Shoulder", RigRole.RightShoulder)]
    [InlineData("clavicle_r", RigRole.RightShoulder)]
    [InlineData("DEF-spine", RigRole.Spine)]
    [InlineData("spine_02", RigRole.Spine1)]
    [InlineData("head", RigRole.Head)]
    [InlineData("HEAD", RigRole.Head)]
    [InlineData("Jaw", RigRole.Jaw)]
    [InlineData("jaw_bone", RigRole.Jaw)]
    [InlineData("eyelid.L", RigRole.LeftEyelid)]
    [InlineData("LeftEyelid", RigRole.LeftEyelid)]
    [InlineData("RightEyelid", RigRole.RightEyelid)]
    [InlineData("Left_Eyebrow", RigRole.LeftBrow)]
    public void KnownConventions_MapExactly(string name, RigRole expected)
    {
        Assert.Equal(expected, RigMap.MatchRole(name));
    }

    [Fact]
    public void Resolve_LookAlikeBones_GiveNoFaceCapabilities()
    {
        var b = RigMap.Resolve(["Hips", "Spine", "Neck", "Head", "HeadTop_End", "JawlineDecor", "LeftEye", "RightEye"], [], 0, 8);
        Assert.Equal(3, b.NodeOf(RigRole.Head));
        Assert.Equal(-1, b.NodeOf(RigRole.Jaw));
        Assert.False(b.HasJawBone);
        Assert.False(b.HasEyelidBones);
        Assert.Equal(LipSyncMode.None, b.LipSync);
        Assert.False(b.CanBlink);
        Assert.Equal(RigBinding.NoFaceRigLabel, b.Capabilities.Label);
    }

    [Fact]
    public void Resolve_MorphLookAlikes_DoNotBindVisemes()
    {
        var b = RigMap.Resolve(["Head"], ["aa_decor", "blinker", "jawOpenOld", "mouthaa"], 0, 1);
        Assert.Empty(b.VisemeMorphs);
        Assert.Null(b.BlinkMorphs);
        Assert.Equal(LipSyncMode.None, b.LipSync);
        Assert.False(b.CanBlink);
        Assert.True(b.Capabilities.HasMorphTargets);
        Assert.Equal(4, b.Capabilities.MorphTargetCount);
    }

    [Fact]
    public void Resolve_VrmVisemeMorphs_BindPerViseme()
    {
        var b = RigMap.Resolve(["Head", "Jaw"], ["aa", "ih", "ou", "ee", "oh", "blink"], 0, 2);
        Assert.Equal(LipSyncMode.MorphVisemes, b.LipSync); // morphs win over the jaw bone
        Assert.Equal(0, b.VisemeMorphs["aa"].Channels[0].MorphIndex);
        Assert.Equal(4, b.VisemeMorphs["oh"].Channels[0].MorphIndex);
        Assert.False(b.VisemeMorphs.ContainsKey("pp")); // VRM has no pp / ff shape
        Assert.True(b.CanBlink);
        Assert.Equal(5, b.BlinkMorphs!.Channels[0].MorphIndex);
    }

    [Fact]
    public void Resolve_ArkitMorphs_UseArkitRecipes()
    {
        var b = RigMap.Resolve(["Head"], ["jawOpen", "mouthFunnel", "mouthPucker", "eyeBlinkLeft", "eyeBlinkRight", "mouthSmileLeft", "mouthSmileRight"], 0, 1);
        Assert.Equal(LipSyncMode.MorphVisemes, b.LipSync);
        Assert.Equal("ARKit", b.VisemeMorphs["aa"].Convention);
        Assert.Equal(2, b.VisemeMorphs["oh"].Channels.Count);
        Assert.Equal(3, b.VisemeMorphs["ee"].Channels.Count);
        Assert.Equal(2, b.BlinkMorphs!.Channels.Count);
        Assert.True(b.EmotionMorphs.ContainsKey(VAANI.Avatar.AvatarEmotion.Happy));
    }

    [Fact]
    public void Resolve_JawOnly_IsJawBoneMode()
    {
        var b = RigMap.Resolve(["Hips", "Head", "Jaw"], [], 0, 3);
        Assert.Equal(LipSyncMode.JawBone, b.LipSync);
        Assert.Contains("jaw-flap", b.Capabilities.Label);
    }

    [Fact]
    public void Resolve_NoHead_LabelSaysCameraFallback()
    {
        var b = RigMap.Resolve(["Root", "Body"], [], 0, 2);
        Assert.Contains("no Head joint found", b.Capabilities.Label);
    }

    [Fact]
    public void VisemeTable_CoversEveryStateMachineViseme()
    {
        var frames = VAANI.Avatar.AvatarStateMachine.TextToVisemeTimeline("aa ee ih oh ou pp ff, नमस्ते kaise ho", 3.0);
        foreach (var f in frames) Assert.True(RigMap.VisemeDrives.ContainsKey(f.VisemeId), f.VisemeId);
        foreach (var id in RigMap.VisemeIds) Assert.True(RigMap.VisemeDrives.ContainsKey(id), id);
    }
}
