// VX-c item 6: the examiner's negative matrix. Real VoiceConversationLoop + VoiceLoopChannel (VX-a), real RuntimeVoicePort / MainViewModel / MicViewModel (VX-b),
// real WhisperNetTranscriber probe where a model is involved. Fakes only: no microphone, speaker, network, model or dialog. Time is a manual clock; the
// "30 seconds" STT is a cancellable fake that is stopped long before it ends.
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Native.Stt;
using VAANI.Shell;
using VAANI.Shell.Composition;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Shell.RuntimeAdapters;
using VAANI.Tests.VoiceHonesty.Loop;
using VAANI.Tests.VoiceHonesty.Settings;
using VAANI.Tests.Wave5Voice;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.VoiceHonesty.Matrix;

/// <summary>The loop and its channel, the runtime ports and the shell view-models, wired the way the app wires them.</summary>
internal sealed class Pipeline : IDisposable
{
    public readonly LoopRig Rig;
    public readonly FakeRuntime Runtime = new();
    public readonly RuntimeHost Host = new();
    public readonly RuntimeShell Shell;
    public readonly SpeechSettingsPort SettingsPort = new();
    public readonly List<MicState> MicStates = new();
    public MainViewModel Vm => Shell.ViewModel;

    public Pipeline(ISttAvailability? stt = null, bool mirrorUnavailable = false)
    {
        Rig = new LoopRig(stt: stt);
        Runtime.VoiceStatus = Rig.Channel;
        if (mirrorUnavailable) foreach (var u in Rig.Channel.Unavailable) Runtime.Gaps.Add(u);     // what the real runtime reports
        Rig.Channel.Transcript += Runtime.RaiseTranscript;          // the runtime forwards what the loop heard / answered
        Host.Attach(Runtime);
        Shell = RuntimeShellComposition.Create(Host, new InlineUiDispatcher(), settings: SettingsPort);
        Vm.Mic.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MicViewModel.State)) lock (MicStates) MicStates.Add(Vm.Mic.State); };
    }

    public bool EverListened { get { lock (MicStates) return MicStates.Contains(MicState.Listening); } }
    public string Notes => string.Join("\n", Vm.Conversation.Turns.Where(t => t.IsSystemNote).Select(t => t.Text));
    public void Dispose() => Shell.Dispose();
}

public class NegativeMatrixTests
{
    public static IEnumerable<object[]> Ui => SpeechKit.Languages;

    private static async Task Slow(Pipeline p)
    {
        p.Rig.Mic.Slow(TimeSpan.FromSeconds(30));
        HK.Feed(p.Rig.Mic, p.Rig.Clock, 8000, 200); HK.Feed(p.Rig.Mic, p.Rig.Clock, 0, 760);
        Assert.True(await W5Kit.Until(() => p.Rig.Mic.SttStarted));
    }

    // ------------------------------------------------------------ 1/2 microphone missing, device busy
    [Theory]
    [InlineData(MicFrameFailure.NoDevice, "No microphone / capture device found (WaveIn device count is 0).")]
    [InlineData(MicFrameFailure.DeviceNotFound, "Capture device index 7 does not exist. Available: 0=Realtek Mic.")]
    [InlineData(MicFrameFailure.OpenFailed, "Could not open 'USB Headset': the device is in use by another application")]
    public void A_microphone_that_cannot_start_never_shows_Listening_and_the_reason_arrives_unchanged(MicFrameFailure failure, string reason)
    {
        foreach (var lang in new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish })
        {
            using var p = new Pipeline();
            p.Rig.Mic.StartResult = new MicFrameStart(false, reason, failure);
            Assert.False(p.Rig.Channel.StartListening());
            using var _ = UiText.OverrideForCurrentThread(lang);
            Assert.Equal(MicState.Off, p.Vm.Mic.State);
            Assert.False(p.EverListened);
            Assert.DoesNotContain(UiText.Get("mic.listening"), p.Vm.Mic.MicStatusText);
            Assert.Contains(reason, p.Vm.Mic.MicStatusText);                 // "Mic off - <reason>" in the display language
            Assert.Contains(reason, p.Vm.Mic.MicNotice);
            Assert.Contains(reason, p.Notes);
            Assert.True(p.Vm.Mic.MicNoticeIsProblem);
            Assert.Contains(p.Rig.Channel.Unavailable, u => u.PlainReason.Contains(reason));       // nothing was swallowed on the way
        }
    }

    [Fact]
    public void A_device_that_is_busy_then_free_recovers_on_the_next_click()
    {
        using var p = new Pipeline();
        p.Rig.Mic.StartResult = new MicFrameStart(false, "device busy", MicFrameFailure.OpenFailed);
        Assert.False(p.Rig.Channel.StartListening());
        p.Rig.Mic.StartResult = new MicFrameStart(true, null, MicFrameFailure.None);
        Assert.True(p.Rig.Channel.StartListening());
        Assert.Equal(MicState.Listening, p.Vm.Mic.State);
    }

    // ------------------------------------------------------------ 3 model file corrupt / truncated / wrong format (the REAL probe)
    public static IEnumerable<object[]> BadModels => new[]
    {
        new object[] { "ten-bytes", 10, 0u },
        new object[] { "wrong-magic", 2 * 1024 * 1024, 0u },
        new object[] { "gguf", 2 * 1024 * 1024, 0x46554747u },
    };

    [Theory, MemberData(nameof(BadModels))]
    public async Task A_corrupt_model_file_is_refused_before_listening_and_every_screen_shows_the_probes_exact_reason(string name, int size, uint magic)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vxc-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, name + ".bin"); var bytes = new byte[size]; BitConverter.GetBytes(magic).CopyTo(bytes, 0); File.WriteAllBytes(file, bytes);
            using var whisper = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? file : null, () => new WhisperRuntimeProbe(true, "fake"));
            var probe = whisper.Probe();
            Assert.Equal(SttProbeKind.ModelInvalid, probe.Kind);

            using var p = new Pipeline(new WhisperSttAvailability(whisper));
            Assert.False(p.Rig.Channel.StartListening());
            Assert.Equal(0, p.Rig.Mic.Opens);
            Assert.False(p.EverListened);
            var f = Assert.Single(p.Rig.Faults);
            Assert.Equal("Speech-to-text is not installed: " + probe.Reason, f.PlainReason);       // the probe's words, nothing added in between
            Assert.Contains(probe.Reason!, p.Vm.Mic.MicNotice);
            Assert.Contains(probe.Reason!, p.Vm.Mic.CannotListenReason);
            Assert.False(p.Vm.Mic.CanListen);

            // Settings shows the same cause
            p.SettingsPort.Stt = PortResult<SttModelStatus>.Ok(new SttModelStatus(SttModelKind.ModelInvalid, probe.Reason, probe.ModelPath));
            await p.Vm.Settings.LoadAsync();
            Assert.Contains(probe.Reason!, p.Vm.Settings.SttModelStatusText);
            Assert.False(p.Vm.Settings.SttModelIsReady);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ------------------------------------------------------------ 4 STT empty / whitespace / garbage (3 languages of surrounding speech)
    [Theory]
    [InlineData("")]
    [InlineData("   \t  ")]
    [InlineData("[BLANK_AUDIO]")]
    [InlineData("...")]
    [InlineData("(संगीत)")]
    [InlineData("[sannata]")]
    public async Task Empty_whitespace_or_garbage_text_shows_a_notice_starts_no_turn_and_keeps_the_ears_honest(string heard)
    {
        using var p = new Pipeline();
        p.Rig.Channel.StartListening();
        p.Rig.Mic.Say(heard); await p.Rig.Speak();
        Assert.Empty(p.Rig.Calls);
        Assert.Equal(VoiceFaultKind.SttEmpty, Assert.Single(p.Rig.Faults).Kind);
        Assert.False(string.IsNullOrWhiteSpace(p.Vm.Mic.MicNotice));
        Assert.False(p.Vm.Mic.MicNoticeIsProblem);                                     // not a fault of the machine: a hint
        Assert.DoesNotContain(p.Vm.Conversation.Turns, t => t.IsUser);                 // nothing was sent as if the user had said it
        Assert.Equal(MicState.Listening, p.Vm.Mic.State);                              // it IS still listening, and says so
        Assert.NotEqual(MicState.Heard, p.Vm.Mic.State);
    }

    [Theory]
    [MemberData(nameof(LoopRig.Languages), MemberType = typeof(LoopRig))]
    public async Task After_an_empty_result_the_next_real_sentence_in_each_language_is_heard_and_handled(LanguageCode lang, string wire, string[] said)
    {
        using var p = new Pipeline(); p.Rig.Nlu.Language = wire;
        p.Rig.Channel.StartListening();
        p.Rig.Mic.Say("   "); await p.Rig.Speak();
        await p.Rig.Utterance(said[0]);
        Assert.Equal(said[0], Assert.Single(p.Rig.Calls).Text);
        Assert.Contains(p.Vm.Conversation.Turns, t => t.IsUser && t.Text == said[0]);
    }

    // ------------------------------------------------------------ 5 STT throws
    [Fact]
    public async Task An_engine_that_throws_becomes_a_visible_fault_with_its_message_and_no_turn()
    {
        using var p = new Pipeline();
        p.Rig.Channel.StartListening();
        p.Rig.Mic.Throw(new InvalidOperationException("whisper_init_from_file failed: bad tensor 12"));
        await p.Rig.Speak();
        Assert.Empty(p.Rig.Calls);
        Assert.Contains("bad tensor 12", Assert.Single(p.Rig.Faults).PlainReason);
        Assert.Contains("bad tensor 12", p.Vm.Mic.MicNotice);
        Assert.Contains("bad tensor 12", p.Notes);
        Assert.True(p.Vm.Mic.MicNoticeIsProblem);
        Assert.DoesNotContain(p.Vm.Conversation.Turns, t => t.IsUser);
    }

    [Fact]
    public async Task An_engine_that_returns_a_failure_reason_shows_that_exact_reason()
    {
        using var p = new Pipeline();
        p.Rig.Channel.StartListening();
        p.Rig.Mic.Fail("speech engine failed to run (DllNotFoundException): Unable to load whisper.dll");
        await p.Rig.Speak();
        Assert.Contains("Unable to load whisper.dll", p.Vm.Mic.MicNotice);
        Assert.Empty(p.Rig.Calls);
    }

    // ------------------------------------------------------------ 6 STT takes 30 s and the user presses stop
    [Fact]
    public async Task A_thirty_second_transcription_is_ended_at_once_by_stop_and_nothing_is_acted_on()
    {
        using var p = new Pipeline();
        p.Rig.Channel.StartListening();
        await Slow(p);
        Assert.True(p.Vm.Mic.IsTranscribing);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        p.Rig.Channel.StopListening();                                                 // the stop the runtime performs when the mic is clicked again
        await p.Rig.Loop.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"stop took {sw.Elapsed}");  // not 30 s
        Assert.Equal(MicState.Off, p.Vm.Mic.State);
        Assert.False(p.Vm.Mic.IsTranscribing);
        Assert.Empty(p.Rig.Calls);
        Assert.DoesNotContain(p.Vm.Conversation.Turns, t => t.IsUser);
        Assert.Equal(1, p.Rig.Mic.Closes);
    }

    // ------------------------------------------------------------ 7 kill switch / StopAll while listening
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopAll_while_listening_or_transcribing_leaves_Listening_and_acts_on_nothing(bool transcribing)
    {
        using var p = new Pipeline();
        p.Rig.Channel.StartListening();
        Assert.Equal(MicState.Listening, p.Vm.Mic.State);
        if (transcribing) await Slow(p);
        p.Rig.Loop.StopAll();
        await p.Rig.Loop.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MicState.Off, p.Vm.Mic.State);
        Assert.Empty(p.Rig.Calls);
        Assert.Equal(VoiceInputMode.Off, p.Rig.Loop.Mode);
        Assert.Equal(1, p.Rig.Mic.Closes);
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.DoesNotContain("Listening", p.Vm.Mic.MicStatusText);
    }

    // ------------------------------------------------------------ 8 no model configured (the REAL transcriber, empty setting)
    [Theory, MemberData(nameof(Ui))]
    public async Task No_model_configured_blocks_listening_with_the_exact_probe_reason_in_every_display_language(UiLanguage lang)
    {
        using var whisper = new WhisperNetTranscriber(_ => null, () => new WhisperRuntimeProbe(true, "fake"));
        var probe = whisper.Probe();
        Assert.Equal(SttProbeKind.NotConfigured, probe.Kind);
        using var p = new Pipeline(new WhisperSttAvailability(whisper));
        Assert.False(p.Rig.Channel.StartListening());
        Assert.False(p.EverListened);
        using var _ = UiText.OverrideForCurrentThread(lang);
        Assert.Contains(probe.Reason!, p.Vm.Mic.CannotListenReason);
        Assert.Contains(probe.Reason!, p.Vm.Mic.MicNotice);
        Assert.Contains("stt.model.path", p.Vm.Mic.MicNotice);
        p.SettingsPort.Stt = PortResult<SttModelStatus>.Ok(new SttModelStatus(SttModelKind.NotConfigured, probe.Reason, null));
        await p.Vm.Settings.LoadAsync();
        Assert.Equal(UiText.Format("settings.speech.model.missing", probe.Reason), p.Vm.Settings.SttModelStatusText);
    }

    // ------------------------------------------------------------ 9 end to end: the owner's bug
    [Theory, MemberData(nameof(Ui))]
    public async Task Owner_bug_no_STT_installed_clicking_the_mic_never_shows_Listening_and_says_why(UiLanguage lang)
    {
        const string why = "setting 'stt.model.path' is empty (no Whisper ggml model is configured)";
        var stt = new FakeStt(new SttAvailability(SttAvailabilityKind.NotConfigured, why, null));
        using var _ = UiText.OverrideForCurrentThread(lang);
        using var p = new Pipeline(stt);
        await p.Vm.RefreshVoiceAvailabilityAsync();
        p.Vm.Conversation.MicCommand.Execute(null); await Task.Delay(60);
        p.Vm.Conversation.MicCommand.Execute(null); await Task.Delay(60);                // a second click does not change the truth either
        Assert.False(p.EverListened);
        Assert.Equal(MicState.Off, p.Vm.Mic.State);
        Assert.Equal(0, p.Rig.Mic.Opens);
        Assert.Equal(0, p.Runtime.StartListeningCalls);
        Assert.DoesNotContain(UiText.Get("mic.listening"), p.Vm.Mic.MicStatusText);
        Assert.False(p.Vm.Mic.CanListen);
        Assert.Equal(UiText.Format("voice.cannot.stt", why), p.Vm.Mic.CannotListenReason);
        Assert.Contains(why, p.Vm.Mic.MicStatusText);
        Assert.Contains(why, p.Vm.Mic.MicNotice);
        Assert.Contains(why, p.Notes);
        if (lang == UiLanguage.English) Assert.Equal("Speech-to-text is not installed: " + why, p.Vm.Mic.CannotListenReason);
    }

    [Fact]
    public async Task Owner_bug_when_the_runtime_itself_lists_speech_to_text_as_missing_the_click_shows_the_same_words()
    {
        const string why = "the model file 'D:\\models\\ggml-small.bin' does not exist";
        var stt = new FakeStt(new SttAvailability(SttAvailabilityKind.ModelMissing, why, "D:\\models\\ggml-small.bin"));
        using var p = new Pipeline(stt, mirrorUnavailable: true);
        await p.Vm.RefreshVoiceAvailabilityAsync();
        // listening was already refused by the channel (Unavailable lists speech_to_text); the shell must not start anything either
        p.Vm.Conversation.MicCommand.Execute(null); await Task.Delay(60);
        Assert.False(p.EverListened);
        Assert.Equal(MicState.Off, p.Vm.Mic.State);
        Assert.Equal(0, p.Runtime.StartListeningCalls);
        Assert.Contains("Speech-to-text is not installed: " + why, p.Vm.Conversation.StatusLine + "|" + p.Vm.Mic.UnavailableReason + "|" + p.Vm.Mic.CannotListenReason);
    }

    [Fact]
    public async Task Installing_the_model_in_Settings_unblocks_the_mic_without_a_restart()
    {
        var stt = new FakeStt(new SttAvailability(SttAvailabilityKind.ModelMissing, "the model file 'x.bin' does not exist", "x.bin"));
        using var p = new Pipeline(stt);
        await p.Vm.RefreshVoiceAvailabilityAsync();
        Assert.False(p.Vm.Mic.CanListen);
        var file = Path.Combine(Path.GetTempPath(), "vxc-" + Guid.NewGuid().ToString("N") + ".bin"); File.WriteAllBytes(file, new byte[16]);
        try
        {
            stt.Current = new SttAvailability(SttAvailabilityKind.Installed, null, file);                  // the model arrived
            p.SettingsPort.AfterRecheck = SpeechKit.Status(SttModelKind.Installed, null, file);
            p.Vm.Settings.SttModelPath = file;
            await p.Vm.Settings.SavePathsAsync();                                                       // Settings > Speech > Save
            Assert.True(p.Vm.Mic.CanListen);                                                            // MainViewModel.RecheckSpeech ran through the hook
            Assert.Equal("", p.Vm.Mic.CannotListenReason);
            Assert.True(p.Vm.Settings.SttModelIsReady);
            Assert.True(p.Rig.Channel.StartListening());
        }
        finally { File.Delete(file); }
    }
}
