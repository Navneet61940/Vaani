using VAANI.AI;
using VAANI.Avatar;
using Xunit;

namespace VAANI.Tests;

public sealed class Phase2AvatarAndModelTests
{
    [Fact]
    public void AvatarStateMachine_MapsEnglishAndHindiDevanagariToVisemesAndHaltsOnBargeIn()
    {
        var sm = new AvatarStateMachine();
        sm.SetEmotion(AvatarEmotion.Happy);
        sm.SetPresence(AvatarPresenceState.Speaking);
        sm.PushViseme(new AvatarVisemeFrame("aa", 0.85f, 0.1));

        var speakingSnap = sm.GetSnapshot();
        Assert.Equal("happy", speakingSnap.Emotion);
        Assert.Equal("speaking", speakingSnap.Presence);
        Assert.Equal("aa", speakingSnap.ActiveViseme);
        Assert.True(speakingSnap.MouthOpen > 0.8f);

        // Immediate barge-in halt must zero lip-sync immediately
        sm.HaltLipSyncImmediate();
        var halted = sm.GetSnapshot();
        Assert.Equal("interrupted", halted.Presence);
        Assert.Equal("sil", halted.ActiveViseme);
        Assert.Equal(0f, halted.MouthOpen);

        // Multilingual phoneme-to-viseme timeline (Hindi + English)
        var hiFrames = AvatarStateMachine.TextToVisemeTimeline("नमस्ते वाणी", 1.2);
        Assert.True(hiFrames.Count > 5);
        Assert.Equal("sil", hiFrames[^1].VisemeId);
        Assert.Equal(0f, hiFrames[^1].Weight);
    }

    [Fact]
    public void ModelRegistry_CoversAllNineModelRolesAndAllowsOverrides()
    {
        var reg = new ModelRegistry();
        var routes = reg.GetRoutes();
        Assert.Equal(9, routes.Count);
        Assert.Contains(routes, r => r.Role == ModelRole.GeneralChat && r.ModelId == "qwen4-35b-a3b");

        reg.SetRoute(ModelRole.Coding, "Local model", "qwen4-35b-a3b", "LM Studio");
        Assert.Contains(reg.GetRoutes(), r => r.Role == ModelRole.Coding && r.FallbackProvider == "LM Studio");
    }
}
