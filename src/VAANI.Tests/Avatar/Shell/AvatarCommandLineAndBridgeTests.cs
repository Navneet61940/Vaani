using System;
using System.Collections.Generic;
using VAANI.Brain.Conversation;
using VAANI.Shell.Ports;
using VAANI.Shell.Startup;
using Xunit;

namespace VAANI.Tests.Avatar.Shell;

public class AvatarCommandLineAndBridgeTests
{
    [Fact]
    public void Sequence_and_repeatable_model_arguments_parse()
    {
        var cl = ShellCommandLine.Parse(new[] { "--selftest", "a.png", "--fake-runtime", "--avatar-sequence", "out", "--avatar-model", "a.vrm", "--avatar-model", "b.vrm" });
        Assert.True(cl.Ok, cl.Error);
        Assert.Equal("out", cl.AvatarSequenceDir); Assert.Equal(new[] { "a.vrm", "b.vrm" }, cl.AvatarModels);
    }

    [Theory]
    [InlineData("--avatar-sequence", "out")]
    [InlineData("--avatar-model", "a.vrm")]
    public void Avatar_arguments_without_selftest_are_refused(string a, string b)
        => Assert.False(ShellCommandLine.Parse(new[] { a, b }).Ok);

    [Fact]
    public void Sequence_needs_the_fake_runtime_and_a_folder_and_a_model_needs_a_sequence()
    {
        Assert.False(ShellCommandLine.Parse(new[] { "--selftest", "a.png", "--avatar-sequence", "out" }).Ok);
        Assert.False(ShellCommandLine.Parse(new[] { "--selftest", "a.png", "--fake-runtime", "--avatar-sequence" }).Ok);
        Assert.False(ShellCommandLine.Parse(new[] { "--selftest", "a.png", "--fake-runtime", "--avatar-model", "a.vrm" }).Ok);
        Assert.True(ShellCommandLine.Parse(new[] { "--selftest", "a.png", "--fake-runtime" }).Ok);   // unchanged
    }

    private sealed class RecordingSink : IVisemeSink
    {
        public List<string> Log { get; } = new();
        public void PushViseme(string v, float w, double t) => Log.Add("v:" + v);
        public void PushEnvelope(float l, double t) => Log.Add("e");
        public void HaltLipSync() => Log.Add("halt");
        public void PushEmotion(AvatarEmotion e, double i) => Log.Add("emo:" + e + ":" + i.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture));
        public void SetVisemeData(bool a) => Log.Add("data:" + a);
    }

    [Fact]
    public void Emotion_and_viseme_data_events_reach_the_sink_before_the_words_and_the_mouth_still_halts()
    {
        var host = new VAANI.Shell.Composition.RuntimeHost(); var rt = new VAANI.Tests.Shell.RuntimeAdapters.FakeRuntime(); host.Attach(rt);
        var sink = new RecordingSink();
        using var bridge = new VAANI.Shell.Composition.RuntimeAvatarBridge(host, new VAANI.Shell.Composition.InlineUiDispatcher(), _ => { }, _ => { }, sink);
        rt.RaiseAvatar(new VAANI.Wiring.AvatarEvent(VAANI.Wiring.PresenceState.Thinking, null, 0f) { Emotion = AvatarEmotion.Concerned, EmotionIntensity = 0.6 });
        rt.RaiseAvatar(new VAANI.Wiring.AvatarEvent(VAANI.Wiring.PresenceState.Speaking, new VAANI.Wiring.VisemeFrame("aa", 0.7f, 0.1), 0f) { VisemeData = true });
        rt.RaiseAvatar(new VAANI.Wiring.AvatarEvent(VAANI.Wiring.PresenceState.Speaking, null, 0.4f) { VisemeData = false });
        rt.RaiseAvatar(new VAANI.Wiring.AvatarEvent(VAANI.Wiring.PresenceState.Idle, null, 0f));
        Assert.Equal(new[] { "emo:Concerned:0.6", "data:True", "v:aa", "data:False", "e", "halt" }, sink.Log);
    }

    [Fact]
    public void An_old_sink_without_emotion_members_still_works_through_the_default_members()
    {
        IVisemeSink s = new OldSink();
        s.PushEmotion(AvatarEmotion.Happy, 0.5); s.SetVisemeData(true);     // default no-ops, no exception
        Assert.True(true);
    }
    private sealed class OldSink : IVisemeSink
    {
        public void PushViseme(string v, float w, double t) { }
        public void PushEnvelope(float l, double t) { }
        public void HaltLipSync() { }
    }
}
