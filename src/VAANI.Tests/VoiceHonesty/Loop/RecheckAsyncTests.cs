// VX-a: a model path saved in Settings is seen by the VERY NEXT recheck (no second click): the recheck awaits the settings refresh before it probes.
using VAANI.Native.Stt;
using VAANI.Shell;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Shell.ViewModels;
using VAANI.Tests.VoiceHonesty.Shell;
using VAANI.Wiring.Assembly;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.VoiceHonesty.Loop;

public class RecheckAsyncTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-vx-re-" + Guid.NewGuid().ToString("N"));
    public RecheckAsyncTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private string Model()
    {
        var p = Path.Combine(_dir, "ggml-small.bin");
        using var fs = File.Create(p);
        var h = new byte[48];
        BitConverter.GetBytes(WhisperNetTranscriber.GgmlMagic).CopyTo(h, 0); BitConverter.GetBytes(51865).CopyTo(h, 4); BitConverter.GetBytes(768).CopyTo(h, 12);
        fs.Write(h, 0, h.Length); fs.SetLength(2 * 1024 * 1024);
        return p;
    }

    /// <summary>A channel over a real WhisperNetTranscriber that reads its path from a SettingsSnapshot over a mutable "store" (the real wiring, minus the database).</summary>
    private (VoiceLoopChannel ch, Dictionary<string, string> store) Rig()
    {
        var store = new Dictionary<string, string>();
        var snap = new SettingsSnapshot(_ => Task.FromResult<IReadOnlyDictionary<string, string>?>(new Dictionary<string, string>(store)));
        snap.RefreshAsync().GetAwaiter().GetResult();
        var t = new WhisperNetTranscriber(snap.Get, () => new(true, "whisper.dll"));
        var r = new LoopRig();
        return (new VoiceLoopChannel(r.Loop, new WhisperSttAvailability(t), null, null, r.Clock, snap.RefreshInBackground, ct => snap.RefreshAsync(ct)), store);
    }

    [Fact]
    public async Task The_async_recheck_sees_a_path_that_was_just_saved()
    {
        var (ch, store) = Rig();
        Assert.Equal(SttAvailabilityKind.NotConfigured, ch.SpeechToText.Kind);
        store["stt.model.path"] = Model();                       // Settings saved the path
        var a = await ch.RecheckSpeechToTextAsync();
        Assert.True(a.IsAvailable, a.Reason);
    }

    private sealed class StaleThenFreshVoice : IVoicePort
    {
        public PortResult Availability => PortResult.Ok();
        public int SyncRechecks, AsyncRechecks;
        public event Action<string>? PartialHeard { add { } remove { } }
        public event Action<string>? FinalHeard { add { } remove { } }
        public PortResult SpeechToTextAvailability => new(false, "no model yet");
        public PortResult RecheckSpeechToText() { SyncRechecks++; return new(false, "no model yet"); }      // the old copy
        public async Task<PortResult> RecheckSpeechToTextAsync(CancellationToken ct) { AsyncRechecks++; await Task.Yield(); return PortResult.Ok(); }
        public Task<PortResult> StartListeningAsync(CancellationToken ct) => Task.FromResult(PortResult.Ok());
        public Task<PortResult> StopListeningAsync(CancellationToken ct) => Task.FromResult(PortResult.Ok());
        public Task<PortResult> StopSpeakingAsync(CancellationToken ct) => Task.FromResult(PortResult.Ok());
    }

    [Fact]
    public async Task The_shell_recheck_unblocks_the_mic_with_one_call()
    {
        var voice = new StaleThenFreshVoice();
        var vm = new MainViewModel(new FakeConversation(), new FakeWork(), new FakeStatus(), voice, new FakeSettings());
        vm.Mic.ApplyPreflight(voice.SpeechToTextAvailability);
        Assert.False(vm.Mic.CanListen);
        await vm.RecheckSpeechAsync();
        Assert.True(vm.Mic.CanListen);
        Assert.Equal(1, voice.AsyncRechecks); Assert.Equal(0, voice.SyncRechecks);
    }

    [Fact]
    public async Task Clicking_the_blocked_mic_uses_the_awaited_recheck()
    {
        var voice = new StaleThenFreshVoice();
        var vm = new MainViewModel(new FakeConversation(), new FakeWork(), new FakeStatus(), voice, new FakeSettings());
        vm.Mic.ApplyPreflight(voice.SpeechToTextAvailability);
        vm.Conversation.MicCommand.Execute(null);
        await Task.Delay(100);
        Assert.True(vm.Mic.CanListen);
        Assert.Equal(1, voice.AsyncRechecks);
    }
}
