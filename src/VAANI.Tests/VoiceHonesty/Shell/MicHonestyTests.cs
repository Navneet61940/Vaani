using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell;
using VAANI.Shell.Composition;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Shell.RuntimeAdapters;
using VAANI.Tests.Shell.ViewModels;
using VAANI.Wiring;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.VoiceHonesty.Shell;

/// <summary>A clock a test moves by hand.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan t) => _now += t;
}

/// <summary>Full-featured voice port fake: the test raises faults, levels and phases itself.</summary>
internal sealed class HonestVoice : IVoicePort
{
    public PortResult Availability { get; set; } = PortResult.Ok();
    public PortResult Stt { get; set; } = PortResult.Ok();
    public PortResult RecheckResult { get; set; } = PortResult.Ok();
    public int Starts, Rechecks;
    public List<bool> WindowActive { get; } = new();
    public event Action<string>? PartialHeard;
    public event Action<string>? FinalHeard;
    public event Action<VoiceFaultNotice>? Faulted;
    public event Action<double>? LevelChanged;
    public event Action<VoicePhase, string?>? PhaseChanged;
    public PortResult SpeechToTextAvailability => Stt;
    public PortResult RecheckSpeechToText() { Rechecks++; Stt = RecheckResult; return RecheckResult; }
    public void SetWindowActive(bool active) => WindowActive.Add(active);
    public Task<PortResult> StartListeningAsync(CancellationToken ct) { Starts++; return Task.FromResult(Availability); }
    public Task<PortResult> StopListeningAsync(CancellationToken ct) => Task.FromResult(PortResult.Ok());
    public Task<PortResult> StopSpeakingAsync(CancellationToken ct) => Task.FromResult(PortResult.Ok());
    public void Fault(string kind, string reason, bool ends, DateTimeOffset? at = null) => Faulted?.Invoke(new VoiceFaultNotice(kind, reason, ends, at ?? DateTimeOffset.UtcNow));
    public void Level(double v) => LevelChanged?.Invoke(v);
    public void Phase(VoicePhase p, string? t = null) => PhaseChanged?.Invoke(p, t);
    public void Final(string t) => FinalHeard?.Invoke(t);
    public void Partial(string t) => PartialHeard?.Invoke(t);
}

internal sealed class FakeStatusSource : IVoiceStatusSource
{
    public event Action<VoiceFault>? Fault;
    public event Action<VoiceLevel>? Level;
    public event Action<VoiceListenPhase, string?>? Phase;
    public SttAvailability SpeechToText { get; set; } = new(SttAvailabilityKind.Installed, null, "m.bin");
    public SttAvailability RecheckResult { get; set; } = new(SttAvailabilityKind.Installed, null, "m.bin");
    public int Rechecks;
    public SttAvailability RecheckSpeechToText() { Rechecks++; SpeechToText = RecheckResult; return RecheckResult; }
    public string? InputDeviceName { get; set; }
    public List<bool> Window { get; } = new();
    public void SetWindowActive(bool active) => Window.Add(active);
    public void RaiseFault(VoiceFaultKind k, string why) => Fault?.Invoke(new VoiceFault(k, why, DateTimeOffset.UtcNow));
    public void RaiseLevel(double rms, bool speech = false) => Level?.Invoke(new VoiceLevel(rms, speech, DateTimeOffset.UtcNow));
    public void RaisePhase(VoiceListenPhase p, string? t = null) => Phase?.Invoke(p, t);
}

public class MicHonestyTests
{
    public static IEnumerable<object[]> Languages => new[] { new object[] { UiLanguage.English }, new object[] { UiLanguage.Hindi }, new object[] { UiLanguage.Hinglish } };

    private static (MainViewModel vm, HonestVoice voice, ManualTime time) MakeVm(PortResult? stt = null)
    {
        var voice = new HonestVoice { Stt = stt ?? PortResult.Ok() };
        var time = new ManualTime();
        var vm = new MainViewModel(new FakeConversation(), new FakeWork(), new FakeStatus(), voice, new FakeSettings(), time: time);
        return (vm, voice, time);
    }

    private static Task Click(MainViewModel vm) { vm.Conversation.MicCommand.Execute(null); return Task.Delay(30); }

    // ------------------------------------------------------------ fault that ends listening
    [Theory, MemberData(nameof(Languages))]
    public void A_fault_that_ends_listening_leaves_Listening_at_once_and_keeps_the_exact_reason(UiLanguage lang)
    {
        using var _ = UiText.OverrideForCurrentThread(lang);
        var (vm, voice, _) = MakeVm();
        vm.Mic.StartListening();
        const string why = "I could not start the microphone: device busy (0x8889000A)";
        voice.Fault("MicStartFailed", why, true);
        Assert.Equal(MicState.Off, vm.Mic.State);
        Assert.Contains(why, vm.Mic.MicStatusText);
        Assert.Equal(vm.Mic.MicStatusText, vm.Mic.Label);
        Assert.Equal(UiText.Format("mic.off.why", why), vm.Mic.MicStatusText);
        Assert.Contains(why, vm.Mic.MicNotice);
        Assert.Contains(UiText.Get("voice.fault.MicStartFailed.advice"), vm.Mic.MicNotice);
        Assert.True(vm.Mic.MicNoticeIsProblem);
        var note = Assert.Single(vm.Conversation.Turns);
        Assert.True(note.IsSystemNote); Assert.False(note.IsUser);
        Assert.Contains(why, note.Text);
    }

    [Fact]
    public void A_fault_that_does_not_end_listening_keeps_the_ears_open_but_still_tells_the_truth()
    {
        var (vm, voice, _) = MakeVm();
        vm.Mic.StartListening();
        voice.Fault("SttFailed", "I could not turn what you said into text: model file not found", false);
        Assert.Equal(MicState.Listening, vm.Mic.State);
        Assert.Contains("model file not found", vm.Mic.MicNotice);
        Assert.Contains("Whisper ggml model", vm.Mic.MicNotice);
        Assert.Contains("Settings > Speech", vm.Mic.MicNotice);
    }

    [Fact]
    public void SttNotInstalled_gives_the_exact_recovery_sentence()
    {
        var (vm, voice, _) = MakeVm();
        vm.Mic.StartListening();
        voice.Fault("SttNotInstalled", "No model path is set (stt.model.path).", true);
        Assert.Equal(MicState.Off, vm.Mic.State);
        Assert.False(vm.Mic.CanListen);
        Assert.Equal("Speech-to-text is not installed: No model path is set (stt.model.path).", vm.Mic.CannotListenReason);
        Assert.Contains("Put a Whisper ggml model on this PC and set its path in Settings > Speech; you can keep typing.", vm.Mic.MicNotice);
    }

    [Fact]
    public void An_unknown_fault_kind_is_still_shown_with_its_exact_reason()
    {
        var (vm, voice, _) = MakeVm();
        voice.Fault("SomethingNewInTheLoop", "the loop said exactly this", false);
        Assert.Contains("the loop said exactly this", vm.Mic.MicNotice);
        Assert.Contains("the loop said exactly this", Assert.Single(vm.Conversation.Turns).Text);
    }

    [Fact]
    public void Dismissing_the_notice_clears_it()
    {
        var (vm, voice, _) = MakeVm();
        voice.Fault("TurnFailed", "the brain timed out", false);
        Assert.NotEmpty(vm.Mic.MicNotice);
        vm.Mic.DismissNoticeCommand.Execute(null);
        Assert.Equal("", vm.Mic.MicNotice); Assert.False(vm.Mic.MicNoticeIsProblem);
    }

    // ------------------------------------------------------------ preflight
    [Theory, MemberData(nameof(Languages))]
    public void Preflight_blocks_listening_when_speech_to_text_is_missing(UiLanguage lang)
    {
        using var _ = UiText.OverrideForCurrentThread(lang);
        var (vm, voice, _) = MakeVm(new PortResult(false, "The model file C:\\models\\ggml.bin does not exist."));
        vm.Conversation.MicCommand.Execute(null);             // the preflight refusal is synchronous (no await before it): the language override still applies
        Assert.Equal(0, voice.Starts);                        // never entered Listening
        Assert.Equal(MicState.Off, vm.Mic.State);
        Assert.False(vm.Mic.CanListen);
        Assert.Equal(UiText.Format("voice.cannot.stt", "The model file C:\\models\\ggml.bin does not exist."), vm.Mic.CannotListenReason);
        Assert.Contains("The model file C:\\models\\ggml.bin does not exist.", vm.Mic.MicStatusText);
        Assert.Contains("The model file C:\\models\\ggml.bin does not exist.", vm.Mic.MicNotice);
        Assert.Contains(vm.Conversation.Turns, t => t.IsSystemNote);
    }

    [Fact]
    public async Task Preflight_rechecks_on_the_next_click_and_listens_once_the_model_is_installed()
    {
        var (vm, voice, _) = MakeVm(new PortResult(false, "no model"));
        await Click(vm);
        Assert.False(vm.Mic.CanListen);
        voice.RecheckResult = PortResult.Ok();
        await Click(vm);
        Assert.Equal(1, voice.Rechecks);
        Assert.Equal(1, voice.Starts);
        Assert.True(vm.Mic.CanListen); Assert.Equal("", vm.Mic.CannotListenReason);
        Assert.Equal(MicState.Listening, vm.Mic.State);
        Assert.Equal("", vm.Mic.MicNotice);                   // the not-installed notice is gone
    }

    [Fact]
    public void RecheckSpeech_after_settings_change_re_runs_the_preflight()
    {
        var (vm, voice, _) = MakeVm(new PortResult(false, "no model"));
        vm.Mic.ApplyPreflight(voice.Stt);
        Assert.False(vm.Mic.CanListen);
        voice.RecheckResult = PortResult.Ok();
        vm.RecheckSpeech();
        Assert.True(vm.Mic.CanListen);
        Assert.Equal(1, voice.Rechecks);
    }

    [Fact]
    public async Task A_microphone_problem_keeps_the_old_path_and_is_not_called_a_missing_model()
    {
        var (vm, voice, _) = MakeVm(new PortResult(false, "x"));
        voice.Availability = PortResult.Unavailable("no microphone found");
        await Click(vm);
        Assert.Equal(1, voice.Starts);
        Assert.DoesNotContain("Speech-to-text is not installed", vm.Conversation.StatusLine);
        Assert.Contains("no microphone found", vm.Conversation.StatusLine);
    }

    // ------------------------------------------------------------ rate limit
    [Fact]
    public void The_same_fault_kind_makes_one_note_per_30_seconds_but_the_caption_is_never_limited()
    {
        var (vm, voice, time) = MakeVm();
        vm.Mic.StartListening();
        voice.Fault("MicStartFailed", "first", true);
        Assert.Single(vm.Conversation.Turns);
        vm.Mic.StartListening();
        time.Advance(TimeSpan.FromSeconds(10));
        voice.Fault("MicStartFailed", "second", true);
        Assert.Single(vm.Conversation.Turns);                 // limited
        Assert.Contains("second", vm.Mic.MicStatusText);      // the caption is the truth anyway
        Assert.Equal(MicState.Off, vm.Mic.State);
        voice.Fault("TtsFailed", "other kind", false);        // a different kind is not limited
        Assert.Equal(2, vm.Conversation.Turns.Count);
        time.Advance(TimeSpan.FromSeconds(25));               // 35 s after the first note
        voice.Fault("MicStartFailed", "third", true);
        Assert.Equal(3, vm.Conversation.Turns.Count);
        Assert.Contains("third", vm.Conversation.Turns[2].Text);
        Assert.Contains("third", vm.Mic.MicNotice);
    }

    // ------------------------------------------------------------ level and phase
    [Fact]
    public void The_level_is_clamped_zero_when_off_and_follows_the_events()
    {
        var (vm, voice, _) = MakeVm();
        voice.Level(0.5);
        Assert.Equal(0, vm.Mic.MicLevel);                     // off
        vm.Mic.StartListening();
        voice.Level(0.5); Assert.Equal(0.5, vm.Mic.MicLevel);
        voice.Level(7); Assert.Equal(1, vm.Mic.MicLevel);
        voice.Level(-3); Assert.Equal(0, vm.Mic.MicLevel);
        voice.Level(double.NaN); Assert.Equal(0, vm.Mic.MicLevel);
        voice.Level(0.4);
        vm.Mic.Stop();
        Assert.Equal(0, vm.Mic.MicLevel);
    }

    [Theory, MemberData(nameof(Languages))]
    public void The_caption_follows_the_phases_and_never_says_hearing_you_on_a_flat_level(UiLanguage lang)
    {
        using var _ = UiText.OverrideForCurrentThread(lang);
        var (vm, voice, _) = MakeVm();
        voice.Phase(VoicePhase.Listening);
        Assert.Equal(MicState.Listening, vm.Mic.State);
        Assert.Equal(UiText.Get("mic.listening"), vm.Mic.MicStatusText);
        voice.Phase(VoicePhase.HearingSpeech);
        Assert.True(vm.Mic.IsHearingSpeech);
        Assert.Equal(UiText.Get("mic.listening"), vm.Mic.MicStatusText);   // flat level 0: no "hearing you"
        voice.Level(0.2);
        Assert.Equal(UiText.Get("mic.hearing"), vm.Mic.MicStatusText);
        voice.Phase(VoicePhase.Transcribing);
        Assert.True(vm.Mic.IsTranscribing); Assert.False(vm.Mic.IsHearingSpeech);
        Assert.Equal(UiText.Get("mic.transcribing"), vm.Mic.MicStatusText);
        voice.Phase(VoicePhase.Heard, "kal ki meeting");
        Assert.Equal(MicState.Heard, vm.Mic.State);
        Assert.Equal(UiText.Format("mic.heard.words", "kal ki meeting"), vm.Mic.MicStatusText);
        Assert.False(vm.Mic.IsTranscribing);
        voice.Phase(VoicePhase.Listening);                    // next sentence
        Assert.Equal(MicState.Listening, vm.Mic.State);
        voice.Phase(VoicePhase.NoSound, "USB Headset");
        Assert.Equal(UiText.Format("mic.nosound", "USB Headset"), vm.Mic.MicStatusText);
        Assert.Contains("USB Headset", vm.Mic.MicStatusText);
        voice.Phase(VoicePhase.Off);
        Assert.Equal(MicState.Off, vm.Mic.State);
    }

    [Fact]
    public void NoSound_in_English_has_the_exact_wording_and_works_without_a_device_name()
    {
        var (vm, voice, _) = MakeVm();
        voice.Phase(VoicePhase.NoSound, "Realtek Mic");
        Assert.Equal("I cannot hear anything: check that the right microphone (Realtek Mic) is selected", vm.Mic.MicStatusText);
        voice.Phase(VoicePhase.NoSound, null);
        Assert.Equal("I cannot hear anything: check that the right microphone is selected", vm.Mic.MicStatusText);
    }

    [Fact]
    public void SttEmpty_says_to_speak_closer_and_Hinglish_adds_the_honest_limit()
    {
        using (UiText.OverrideForCurrentThread(UiLanguage.English))
        {
            var (vm, voice, _) = MakeVm();
            voice.Fault("SttEmpty", "the engine returned empty text", false);
            Assert.Contains("I heard sound but could not make out words", vm.Mic.MicNotice);
            Assert.Contains("the engine returned empty text", vm.Mic.MicNotice);
            Assert.Contains("closer", vm.Mic.MicNotice);
            Assert.DoesNotContain("decoded as Hindi", vm.Mic.MicNotice);
            Assert.False(vm.Mic.MicNoticeIsProblem);
        }
        using (UiText.OverrideForCurrentThread(UiLanguage.Hinglish))
        {
            var (vm, voice, _) = MakeVm();
            voice.Fault("SttEmpty", "the engine returned empty text", false);
            Assert.Contains("Hinglish ko Hindi ki tarah decode", vm.Mic.MicNotice);
        }
    }

    [Fact]
    public void The_notice_text_follows_a_language_change()
    {
        var (vm, voice, _) = MakeVm();
        voice.Fault("TurnFailed", "the brain timed out", false);
        var en = vm.Mic.MicNotice;
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hindi);
        vm.Mic.RefreshLanguage();
        Assert.NotEqual(en, vm.Mic.MicNotice);
        Assert.Contains("the brain timed out", vm.Mic.MicNotice);
        Assert.Contains(vm.Mic.MicNotice, c => c >= 'ऀ' && c <= 'ॿ');
    }

    // ------------------------------------------------------------ window activation
    [Fact]
    public void The_window_activation_reaches_the_voice_port()
    {
        var (vm, voice, _) = MakeVm();
        vm.OnWindowActiveChanged(false); vm.OnWindowActiveChanged(true);
        Assert.Equal(new[] { false, true }, voice.WindowActive);
    }

    // ------------------------------------------------------------ localisation completeness
    [Fact]
    public void Every_fault_kind_has_title_and_advice_in_English_Hindi_and_Hinglish()
    {
        foreach (var kind in Enum.GetNames<VoiceFaultKind>().Append("unknown"))
            foreach (var part in new[] { "title", "advice" })
            {
                var key = $"voice.fault.{kind}.{part}";
                Assert.True(UiText.Has(key), "missing key " + key);
                Assert.False(string.IsNullOrWhiteSpace(UiText.Get(key, UiLanguage.English)), key);
                Assert.Contains(UiText.Get(key, UiLanguage.Hindi), c => c >= 'ऀ' && c <= 'ॿ');
                var hing = UiText.HinglishText(key);
                Assert.False(string.IsNullOrWhiteSpace(hing), "no Hinglish for " + key);
                Assert.DoesNotContain(hing, c => c >= 'ऀ' && c <= 'ॿ');
            }
    }

    // ------------------------------------------------------------ the real adapter over a scripted status source
    private static (RuntimeShell shell, FakeStatusSource src, QueueDispatcher ui, ManualTime time) RuntimeRig()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); var src = new FakeStatusSource(); rt.VoiceStatus = src;
        var ui = new QueueDispatcher(); var time = new ManualTime();
        host.Attach(rt, new FakeKillSwitch());
        var shell = RuntimeShellComposition.Create(host, ui);
        ui.Pump();
        return (shell, src, ui, time);
    }

    [Theory, MemberData(nameof(Languages))]
    public void Every_VoiceFaultKind_reaches_the_screen_with_its_exact_reason(UiLanguage lang)
    {
        using var _ = UiText.OverrideForCurrentThread(lang);
        var (shell, src, ui, _) = RuntimeRig();
        using var __ = shell;
        var vm = shell.ViewModel;
        foreach (var kind in Enum.GetValues<VoiceFaultKind>())
        {
            var why = $"exact reason for {kind} #{(int)kind}: \"quoted\" (code 0x{(int)kind:X4})";
            src.RaiseFault(kind, why);
            ui.Pump();
            Assert.Contains(why, vm.Mic.MicNotice);
            // tester PC 2026-12-13: NoSound while nobody pressed the mic (always-on listening) is the quiet mic status, never a chat bubble
            // (NoSoundQuietTests: after a press and silence it is still a note)
            if (kind == VoiceFaultKind.NoSound) Assert.DoesNotContain(vm.Conversation.Turns, t => t.Text.Contains(why));
            else Assert.Contains(vm.Conversation.Turns, t => t.IsSystemNote && t.Text.Contains(why));
        }
    }

    [Fact]
    public void The_adapter_marshals_faults_levels_and_phases_through_the_ui_dispatcher()
    {
        var (shell, src, ui, _) = RuntimeRig();
        using var _ = shell;
        var vm = shell.ViewModel;
        src.RaisePhase(VoiceListenPhase.Listening);
        src.RaiseLevel(0.3, true);
        src.RaiseFault(VoiceFaultKind.TtsFailed, "speaker lost");
        Assert.Equal(MicState.Off, vm.Mic.State); Assert.Empty(vm.Conversation.Turns);   // nothing before the UI thread pumps
        ui.Pump();
        Assert.Equal(MicState.Listening, vm.Mic.State);
        Assert.Equal(0.3, vm.Mic.MicLevel, 3);
        Assert.Single(vm.Conversation.Turns);
    }

    [Theory]
    [InlineData(VoiceFaultKind.MicUnavailable, true)]
    [InlineData(VoiceFaultKind.MicStartFailed, true)]
    [InlineData(VoiceFaultKind.SttNotInstalled, true)]
    [InlineData(VoiceFaultKind.HandsFreeUnavailable, true)]
    [InlineData(VoiceFaultKind.SttFailed, false)]
    [InlineData(VoiceFaultKind.SttEmpty, false)]
    [InlineData(VoiceFaultKind.NoSound, false)]
    [InlineData(VoiceFaultKind.TtsUnavailable, false)]
    [InlineData(VoiceFaultKind.TtsFailed, false)]
    [InlineData(VoiceFaultKind.TurnFailed, false)]
    [InlineData(VoiceFaultKind.WakeUnavailable, false)]
    public void The_adapter_says_which_faults_end_listening(VoiceFaultKind kind, bool ends) =>
        Assert.Equal(ends, RuntimeVoicePort.EndsListening(kind));

    [Fact]
    public void Every_kind_has_an_explicit_EndsListening_decision()
    {
        // a new kind must be classified on purpose: it must not be silently treated as "keeps listening" unseen
        var decided = new HashSet<VoiceFaultKind>
        {
            VoiceFaultKind.MicUnavailable, VoiceFaultKind.MicStartFailed, VoiceFaultKind.SttNotInstalled, VoiceFaultKind.HandsFreeUnavailable,
            VoiceFaultKind.SttFailed, VoiceFaultKind.SttEmpty, VoiceFaultKind.NoSound, VoiceFaultKind.TtsUnavailable, VoiceFaultKind.TtsFailed,
            VoiceFaultKind.TurnFailed, VoiceFaultKind.WakeUnavailable,
        };
        Assert.True(Enum.GetValues<VoiceFaultKind>().All(decided.Contains), "a VoiceFaultKind was added without an EndsListening decision");
    }

    [Fact]
    public void The_adapter_reports_speech_to_text_from_the_status_and_forwards_recheck_and_window()
    {
        var (shell, src, ui, _) = RuntimeRig();
        using var _ = shell;
        var vm = shell.ViewModel;
        src.SpeechToText = new SttAvailability(SttAvailabilityKind.ModelMissing, "The model file D:\\m\\x.bin does not exist.", "D:\\m\\x.bin");
        src.RecheckResult = new SttAvailability(SttAvailabilityKind.Installed, null, "D:\\m\\x.bin");
        vm.RefreshVoiceAvailabilityAsync(); ui.Pump();
        Assert.False(vm.Mic.CanListen);
        Assert.Contains("The model file D:\\m\\x.bin does not exist.", vm.Mic.CannotListenReason);
        vm.RecheckSpeech(); ui.Pump();
        Assert.Equal(1, src.Rechecks);
        Assert.True(vm.Mic.CanListen);
        vm.OnWindowActiveChanged(false);
        Assert.Equal(new[] { false }, src.Window);
    }

    [Fact]
    public void Without_a_voice_status_the_speech_availability_falls_back_to_the_normal_availability()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt, new FakeKillSwitch());
        var voice = new RuntimeVoicePort(host, new QueueDispatcher());
        Assert.Equal(voice.Availability, voice.SpeechToTextAvailability);
        voice.SetWindowActive(true);   // no status source: must not throw
    }
}
