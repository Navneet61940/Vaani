// VX-a: the voice loop and its channel tell the truth (preflight, phases, level, silence, faults, continuous conversation, negatives). Fakes only.
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Tests.Wave5Voice;
using VAANI.Wiring.Assembly;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.VoiceHonesty.Loop;

public class VoiceLoopPreflightTests
{
    [Theory]
    [InlineData(SttAvailabilityKind.NotConfigured, "setting 'stt.model.path' is empty")]
    [InlineData(SttAvailabilityKind.ModelMissing, "the model file 'D:\\x\\ggml.bin' does not exist")]
    [InlineData(SttAvailabilityKind.ModelInvalid, "the file is not a Whisper ggml model")]
    [InlineData(SttAvailabilityKind.RuntimeMissing, "the native Whisper library (whisper.dll) was not found")]
    public void Start_is_refused_before_listening_when_speech_to_text_is_not_available(SttAvailabilityKind kind, string reason)
    {
        var r = new LoopRig(stt: new FakeStt(new SttAvailability(kind, reason, null)));
        Assert.False(r.Channel.StartListening());
        Assert.Equal(0, r.Mic.Opens);                       // the microphone was never opened
        Assert.Equal(VoiceInputMode.Off, r.Loop.Mode);
        Assert.DoesNotContain(VoiceListenPhase.Listening, r.PhaseNames);   // "Listening..." never appeared
        var f = Assert.Single(r.Faults);
        Assert.Equal(VoiceFaultKind.SttNotInstalled, f.Kind);
        Assert.Equal("Speech-to-text is not installed: " + reason, f.PlainReason);
        var u = Assert.Single(r.Channel.Unavailable, x => x.Id == "speech_to_text");
        Assert.Equal(f.PlainReason, u.PlainReason);
        Assert.Equal(kind, r.Channel.SpeechToText.Kind);
    }

    [Fact]
    public void A_channel_without_any_transcriber_says_NoTranscriber()
    {
        var r = new LoopRig();
        var ch = new VoiceLoopChannel(r.Loop, null);
        var faults = new List<VoiceFault>(); ch.Fault += faults.Add;
        Assert.False(ch.StartListening());
        Assert.Equal(SttAvailabilityKind.NoTranscriber, ch.SpeechToText.Kind);
        Assert.Equal(VoiceFaultKind.SttNotInstalled, Assert.Single(faults).Kind);
        Assert.Equal(0, r.Mic.Opens);
    }

    [Fact]
    public void Available_speech_to_text_lets_listening_start_and_reports_the_phase()
    {
        var r = new LoopRig();
        Assert.True(r.Channel.StartListening());
        Assert.Equal(1, r.Mic.Opens);
        Assert.Equal(new[] { VoiceListenPhase.Listening }, r.PhaseNames);
        Assert.DoesNotContain(r.Channel.Unavailable, x => x.Id == "speech_to_text");
        Assert.Empty(r.Faults);
    }

    [Fact]
    public void Recheck_asks_the_probe_again_and_a_later_install_unblocks_listening()
    {
        var stt = new FakeStt(new SttAvailability(SttAvailabilityKind.ModelMissing, "missing", null));
        var r = new LoopRig(stt: stt);
        Assert.False(r.Channel.StartListening());
        stt.Current = new SttAvailability(SttAvailabilityKind.Installed, null, "m.bin");
        Assert.True(r.Channel.RecheckSpeechToText().IsAvailable);
        Assert.Equal(1, stt.Rechecks);
        Assert.True(r.Channel.StartListening());
    }

    [Fact]
    public async Task A_first_transcription_failure_reaches_the_shell_and_listening_state_stays_honest()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        r.Mic.Fail("speech engine failed to run (DllNotFoundException): whisper.dll");
        await r.Speak();
        var f = Assert.Single(r.Faults);
        Assert.Equal(VoiceFaultKind.SttFailed, f.Kind);
        Assert.Contains("whisper.dll", f.PlainReason);
        Assert.Empty(r.Calls);                                  // no turn from a failed transcription
        Assert.Equal(VoiceListenPhase.Listening, r.Phases[^1].Phase);   // the mic really is still open
        r.Channel.StopListening();
        Assert.Equal(VoiceListenPhase.Off, r.Phases[^1].Phase);
    }
}

public class VoiceLoopLevelAndPhaseTests
{
    [Fact]
    public void Level_is_throttled_to_15_per_second_and_carries_the_rms()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        HK.Feed(r.Mic, r.Clock, 8000, 1000);                // 50 blocks of 20 ms
        Assert.InRange(r.Levels.Count, 10, 15);
        Assert.All(r.Levels, l => Assert.Equal(8000 / 32768.0, l.Rms, 4));
        Assert.All(r.Levels, l => Assert.True(l.IsSpeech));
    }

    [Fact]
    public void A_flat_zero_input_gives_level_zero_and_never_HearingSpeech()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        HK.Feed(r.Mic, r.Clock, 0, 5000);
        Assert.NotEmpty(r.Levels);
        Assert.All(r.Levels, l => { Assert.Equal(0, l.Rms); Assert.False(l.IsSpeech); });
        Assert.DoesNotContain(VoiceListenPhase.HearingSpeech, r.PhaseNames);
    }

    [Theory]
    [MemberData(nameof(LoopRig.Languages), MemberType = typeof(LoopRig))]
    public async Task Phases_run_Listening_HearingSpeech_Transcribing_Heard_Listening(LanguageCode lang, string wire, string[] said)
    {
        var r = new LoopRig(wire: wire);
        r.Loop.SetLanguagePreference(lang);   // the person's language setting (owner 2026-12-13: never detected from the words)
        r.Channel.StartListening();
        await r.Utterance(said[0]);
        Assert.Equal(new[] { VoiceListenPhase.Listening, VoiceListenPhase.HearingSpeech, VoiceListenPhase.Transcribing, VoiceListenPhase.Heard, VoiceListenPhase.Listening }, r.PhaseNames);
        Assert.Equal(said[0], r.Phases.Single(p => p.Phase == VoiceListenPhase.Heard).Text);
        Assert.Equal(lang, Assert.Single(r.Calls).Lang);
    }

    [Fact]
    public async Task Push_to_talk_ends_Off_after_the_text_is_heard()
    {
        var r = new LoopRig();
        r.Mic.Say("what is the weather");
        Assert.True(r.Loop.PushToTalkDown());
        await r.Loop.PushToTalkUpAsync();
        Assert.Equal(new[] { VoiceListenPhase.Listening, VoiceListenPhase.Transcribing, VoiceListenPhase.Heard, VoiceListenPhase.Off }, r.PhaseNames);
    }
}

public class VoiceLoopNoSoundTests
{
    [Fact]
    public void Fifteen_seconds_of_silence_raise_NoSound_once_with_the_device_name()
    {
        var r = new LoopRig(device: "Realtek Microphone");
        r.Channel.StartListening();
        HK.Feed(r.Mic, r.Clock, 0, 14000);
        Assert.DoesNotContain(VoiceListenPhase.NoSound, r.PhaseNames);
        HK.Feed(r.Mic, r.Clock, 0, 3000);
        HK.Feed(r.Mic, r.Clock, 0, 30000);                  // a long silence reports once, not again and again
        Assert.Single(r.PhaseNames, VoiceListenPhase.NoSound);
        Assert.Equal("Realtek Microphone", r.Phases.Single(p => p.Phase == VoiceListenPhase.NoSound).Text);
        var f = Assert.Single(r.Faults);
        Assert.Equal(VoiceFaultKind.NoSound, f.Kind);
        Assert.Contains("15 seconds", f.PlainReason); Assert.Contains("Realtek Microphone", f.PlainReason);
    }

    [Fact]
    public void A_dead_stream_with_no_frames_at_all_is_also_reported_by_the_timer()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        for (var i = 0; i < 16; i++) r.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Single(r.PhaseNames, VoiceListenPhase.NoSound);
        Assert.Equal(VoiceFaultKind.NoSound, Assert.Single(r.Faults).Kind);
    }

    [Fact]
    public async Task Sound_clears_NoSound_and_a_new_silent_stretch_reports_again()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        HK.Feed(r.Mic, r.Clock, 0, 16000);
        await r.Utterance("hello there");
        Assert.Equal(VoiceListenPhase.Listening, r.Phases[^1].Phase);
        HK.Feed(r.Mic, r.Clock, 0, 16000);
        Assert.Equal(2, r.PhaseNames.Count(p => p == VoiceListenPhase.NoSound));
        Assert.Equal(2, r.Faults.Count(f => f.Kind == VoiceFaultKind.NoSound));
    }

    [Fact]
    public void Quiet_but_real_sound_is_not_silence()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        for (var i = 0; i < 40; i++) { HK.Feed(r.Mic, r.Clock, 8000, 100); HK.Feed(r.Mic, r.Clock, 0, 400); }   // a sound every 500 ms, 20 s in total
        Assert.DoesNotContain(VoiceListenPhase.NoSound, r.PhaseNames);
    }
}

public class VoiceLoopContinuousTests
{
    [Theory]
    [MemberData(nameof(LoopRig.Languages), MemberType = typeof(LoopRig))]
    public async Task Hands_free_handles_three_back_to_back_sentences_without_another_click(LanguageCode lang, string wire, string[] said)
    {
        var r = new LoopRig(wire: wire);
        r.Loop.SetLanguagePreference(lang);   // the person's language setting (owner 2026-12-13: never detected from the words)
        Assert.True(r.Channel.StartListening());
        foreach (var s in said) await r.Utterance(s);
        Assert.Equal(said, r.Calls.Select(c => c.Text));
        Assert.All(r.Calls, c => Assert.Equal(lang, c.Lang));
        Assert.Equal(1, r.Mic.Opens);                            // never re-opened
        Assert.Equal(3, r.Outcomes.Count(o => o.Status == VoiceTurnStatus.Handled));
        Assert.Equal(VoiceInputMode.HandsFree, r.Loop.Mode);
        Assert.Equal(VoiceListenPhase.Listening, r.Phases[^1].Phase);
        Assert.Equal(3, r.PhaseNames.Count(p => p == VoiceListenPhase.Heard));
    }

    [Fact]
    public async Task Window_active_needs_no_name_but_a_window_in_the_tray_always_does()
    {
        var r = new LoopRig();
        r.Nlu.Addressed = "no";                                  // the model says nobody addressed Vaani
        r.Channel.StartListening();
        await r.Utterance("what time is it");
        Assert.Single(r.Calls);                                  // active window: handled without the name
        r.Channel.SetWindowActive(false);
        Assert.True(r.Loop.EffectiveRequireWakeWord);
        await r.Utterance("what time is it now");
        Assert.Single(r.Calls);                                  // tray: not addressed, no turn
        Assert.Equal(VoiceTurnStatus.NotAddressed, r.Outcomes[^1].Status);
        r.Channel.SetWindowActive(true);
        await r.Utterance("and the date please");
        Assert.Equal(2, r.Calls.Count);
    }

    [Fact]
    public async Task The_setting_makes_the_name_required_even_when_the_window_is_active()
    {
        var r = new LoopRig();
        r.Nlu.Addressed = "no";
        r.Channel.StartListening();
        r.Channel.SetWakeWordRequired(true);                     // thread-safe runtime switch
        await r.Utterance("what time is it");
        Assert.Empty(r.Calls);
        Assert.Equal(VoiceTurnStatus.NotAddressed, r.Outcomes[^1].Status);
        r.Channel.SetWakeWordRequired(false);
        await r.Utterance("what time is it");
        Assert.Single(r.Calls);
    }

    [Fact]
    public void The_wake_word_setting_is_read_at_every_start()
    {
        var on = false;
        var r0 = new LoopRig();
        var ch = new VoiceLoopChannel(r0.Loop, FakeStt.Ok(), () => on, null, r0.Clock);
        ch.StartListening();
        Assert.False(r0.Loop.EffectiveRequireWakeWord);
        ch.StopListening(); on = true; ch.StartListening();
        Assert.True(r0.Loop.EffectiveRequireWakeWord);
    }

    [Fact]
    public async Task The_default_loop_options_still_require_the_name()
    {
        var r = new LoopRig(new VoiceLoopOptions());
        r.Nlu.Addressed = "no";
        r.Channel.StartListening();
        await r.Utterance("what time is it");
        Assert.Empty(r.Calls);
    }
}

public class VoiceLoopFaultForwardingTests
{
    private static Task<TurnHandlerResult> Reply(string t, LanguageCode l, CancellationToken c) => Task.FromResult(new TurnHandlerResult("a reply", l));

    [Fact]
    public async Task Every_fault_kind_reaches_the_shell_with_its_exact_reason()
    {
        // MicUnavailable
        var none = new VoiceConversationLoop(null, null, null, null, null, null, Reply);
        var chNone = new VoiceLoopChannel(none); var f1 = new List<VoiceFault>(); chNone.Fault += f1.Add;
        Assert.False(chNone.StartListening());
        Assert.Contains(f1, f => f.Kind == VoiceFaultKind.MicUnavailable && f.PlainReason.Contains("cannot listen"));

        // MicStartFailed
        var r2 = new LoopRig(); r2.Mic.StartResult = new MicFrameStart(false, "device busy", MicFrameFailure.OpenFailed);
        Assert.False(r2.Channel.StartListening());
        Assert.Equal("I could not start the microphone: device busy", Assert.Single(r2.Faults, f => f.Kind == VoiceFaultKind.MicStartFailed).PlainReason);

        // WakeUnavailable (name required, no language understanding)
        var m3 = new HonestMic();
        var noLang = new VoiceConversationLoop(m3, m3, null, null, null, null, Reply, new VoiceLoopOptions { RequireWakeWord = true });
        var chW = new VoiceLoopChannel(noLang); var f3 = new List<VoiceFault>(); chW.Fault += f3.Add;
        chW.StartListening();                                   // hands-free refused, push-to-talk may still start: the fault is what matters here
        Assert.Contains(f3, f => f.Kind == VoiceFaultKind.WakeUnavailable);

        // HandsFreeUnavailable (no live blocks)
        var onlyMic = new HonestMic();
        var noFrames = new VoiceConversationLoop(onlyMic, null, null, null, null, null, Reply);
        var chH = new VoiceLoopChannel(noFrames); var f4 = new List<VoiceFault>(); chH.Fault += f4.Add;
        chH.StartListening();
        Assert.Contains(f4, f => f.Kind == VoiceFaultKind.HandsFreeUnavailable);

        // SttFailed, SttEmpty, TurnFailed, NoSound on one running loop
        var r5 = new LoopRig(); r5.Channel.StartListening();
        r5.Mic.Fail("engine broke"); await r5.Speak();
        Assert.Equal("I could not turn what you said into text: engine broke", Assert.Single(r5.Faults, f => f.Kind == VoiceFaultKind.SttFailed).PlainReason);
        r5.Mic.Say("   "); await r5.Speak();
        Assert.Single(r5.Faults, f => f.Kind == VoiceFaultKind.SttEmpty);
        r5.Mic.Say("one"); r5.Make = (_, _) => throw new InvalidOperationException("brain down"); await r5.Speak();
        Assert.Equal("I could not finish that: brain down", Assert.Single(r5.Faults, f => f.Kind == VoiceFaultKind.TurnFailed).PlainReason);
        HK.Feed(r5.Mic, r5.Clock, 0, 16000);
        Assert.Single(r5.Faults, f => f.Kind == VoiceFaultKind.NoSound);
        // SttNotInstalled
        var r7 = new LoopRig(stt: new FakeStt(new SttAvailability(SttAvailabilityKind.NotConfigured, "empty", null)));
        r7.Channel.StartListening();
        Assert.Equal("Speech-to-text is not installed: empty", Assert.Single(r7.Faults, f => f.Kind == VoiceFaultKind.SttNotInstalled).PlainReason);

        // TtsUnavailable (no speech engine)
        var m6 = new HonestMic(); var clock = new VAANI.Tests.BrainConversation.ManualTimeProvider(); var nlu = new W5Nlu();
        var noVoice = new VoiceConversationLoop(m6, m6, null, nlu.Service, null, null, Reply, new VoiceLoopOptions { RequireWakeWord = false }, clock);
        var chT = new VoiceLoopChannel(noVoice); var f6 = new List<VoiceFault>(); chT.Fault += f6.Add;
        chT.StartListening(); m6.Say("hi"); HK.Feed(m6, clock, 8000, 200); HK.Feed(m6, clock, 0, 760); await noVoice.WaitForIdleAsync();
        Assert.Contains(f6, f => f.Kind == VoiceFaultKind.TtsUnavailable);

        // everything the loop raised itself also arrived at the channel's subscribers, in the same order and wording
        Assert.Equal(r5.LoopFaults.Select(f => (f.Kind, f.PlainReason)), r5.Faults.Select(f => (f.Kind, f.PlainReason)));
    }

    [Fact]
    public async Task A_throwing_subscriber_neither_kills_the_loop_nor_hides_the_fault_from_the_others()
    {
        var r = new LoopRig();
        r.Channel.Fault += _ => throw new InvalidOperationException("ui bug");
        r.Channel.Phase += (_, _) => throw new InvalidOperationException("ui bug 2");
        r.Channel.Level += _ => throw new InvalidOperationException("ui bug 3");
        r.Channel.StartListening();
        r.Mic.Fail("broke"); await r.Speak();
        Assert.Single(r.Faults);                                 // the healthy subscriber still got it
        Assert.True(r.Channel.FaultHandlerErrors >= 3);          // counted, not silent
        r.Mic.Say("still alive"); await r.Speak();
        Assert.Single(r.Calls);                                  // the loop kept working
    }

    [Fact]
    public async Task A_tts_failure_is_forwarded_too()
    {
        var clock = new VAANI.Tests.BrainConversation.ManualTimeProvider();
        var mic = new HonestMic();
        var voice = new VAANI.Tests.Wiring.Voice.FakeVoice(clock) { Ok = false };
        var nlu = new W5Nlu();
        var loop = new VoiceConversationLoop(mic, mic, null, nlu.Service, voice, null, Reply, new VoiceLoopOptions { RequireWakeWord = false }, clock);
        var ch = new VoiceLoopChannel(loop); var faults = new List<VoiceFault>(); ch.Fault += faults.Add;
        ch.StartListening(); mic.Say("hello");
        HK.Feed(mic, clock, 8000, 200); HK.Feed(mic, clock, 0, 760);
        await loop.WaitForIdleAsync();
        Assert.Equal("The speech engine failed while I was speaking; the rest of my answer is shown as text.", Assert.Single(faults, f => f.Kind == VoiceFaultKind.TtsFailed).PlainReason);
    }
}

public class VoiceLoopNegativeTests
{
    [Fact]
    public void A_missing_microphone_is_refused_in_words()
    {
        var loop = new VoiceConversationLoop(null, null, null, null, null, null, (_, l, _) => Task.FromResult(new TurnHandlerResult("x", l)), new VoiceLoopOptions { MicUnavailableReason = "No microphone is plugged in." });
        var ch = new VoiceLoopChannel(loop); var faults = new List<VoiceFault>(); ch.Fault += faults.Add;
        Assert.False(ch.StartListening());
        Assert.Equal("No microphone is plugged in.", Assert.Single(faults).PlainReason);
        Assert.False(ch.CanListen);
    }

    [Fact]
    public void A_busy_device_never_reports_listening_and_keeps_the_reason()
    {
        var r = new LoopRig();
        r.Mic.StartResult = new MicFrameStart(false, "the device is in use by another application", MicFrameFailure.OpenFailed);
        Assert.False(r.Channel.StartListening());
        Assert.Equal(VoiceInputMode.Off, r.Loop.Mode);
        Assert.DoesNotContain(VoiceListenPhase.Listening, r.PhaseNames);
        Assert.Contains(r.Channel.Unavailable, u => u.Id == "microphone_start" && u.PlainReason.Contains("in use"));
        Assert.Equal(VoiceFaultKind.MicStartFailed, Assert.Single(r.Faults).Kind);
    }

    [Fact]
    public async Task An_stt_exception_becomes_a_fault_not_a_crash_and_no_turn()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        r.Mic.Throw(new InvalidOperationException("model file is corrupt"));
        await r.Speak();
        Assert.Contains("model file is corrupt", Assert.Single(r.Faults).PlainReason);
        Assert.Empty(r.Calls);
        Assert.Equal(VoiceTurnStatus.SttFailed, r.Outcomes.Single().Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \t ")]
    [InlineData("...")]
    [InlineData("[BLANK_AUDIO]")]
    [InlineData("(music)")]
    [InlineData("♪ ♪")]
    [InlineData("[ Silence ]")]
    [InlineData("(संगीत)")]           // Hindi marker
    [InlineData("[sannata] ...")]     // Hinglish marker
    public async Task Empty_or_garbage_text_is_SttEmpty_and_starts_no_turn(string heard)
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        r.Mic.Say(heard);
        await r.Speak();
        var f = Assert.Single(r.Faults);
        Assert.Equal(VoiceFaultKind.SttEmpty, f.Kind);
        Assert.Empty(r.Calls);
        Assert.Equal(VoiceTurnStatus.Empty, r.Outcomes.Single().Status);
        Assert.DoesNotContain(VoiceListenPhase.Heard, r.PhaseNames);
        Assert.Equal(VoiceListenPhase.Listening, r.Phases[^1].Phase);
    }

    [Fact]
    public async Task The_engines_no_speech_result_is_an_SttEmpty_fault()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        r.Mic.Fail("no speech recognised");
        await r.Speak();
        Assert.Equal(VoiceFaultKind.SttEmpty, Assert.Single(r.Faults).Kind);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("नमस्ते")]
    [InlineData("namaste")]
    public void Real_words_are_not_garbage(string text) => Assert.False(VoiceConversationLoop.IsGarbageTranscript(text));

    [Fact]
    public async Task A_30_second_transcription_is_cancelled_promptly_by_StopListening_and_ends_Off_without_a_turn()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        r.Mic.Slow(TimeSpan.FromSeconds(30));
        HK.Feed(r.Mic, r.Clock, 8000, 200); HK.Feed(r.Mic, r.Clock, 0, 760);
        Assert.True(await W5Kit.Until(() => r.Mic.SttStarted));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        r.Channel.StopListening();
        await r.Loop.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
        Assert.Empty(r.Calls);
        Assert.Equal(VoiceTurnStatus.Cancelled, r.Outcomes.Single().Status);
        Assert.Equal(VoiceListenPhase.Off, r.Phases[^1].Phase);
        Assert.DoesNotContain(VoiceListenPhase.Heard, r.PhaseNames);
        Assert.Equal(VoiceInputMode.Off, r.Loop.Mode);
    }

    [Fact]
    public async Task The_kill_switch_while_transcribing_ends_listening_and_starts_no_turn()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        r.Mic.Slow(TimeSpan.FromSeconds(30));
        HK.Feed(r.Mic, r.Clock, 8000, 200); HK.Feed(r.Mic, r.Clock, 0, 760);
        Assert.True(await W5Kit.Until(() => r.Mic.SttStarted));
        r.Loop.StopAll();
        await r.Loop.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(r.Calls);
        Assert.Equal(VoiceListenPhase.Off, r.Phases[^1].Phase);
        Assert.Equal(VoiceInputMode.Off, r.Loop.Mode);
        Assert.Equal(1, r.Mic.Closes);                           // the microphone was released
    }

    [Fact]
    public void The_kill_switch_while_only_listening_ends_listening()
    {
        var r = new LoopRig();
        r.Channel.StartListening();
        r.Loop.StopAll();
        Assert.Equal(VoiceInputMode.Off, r.Loop.Mode);
        Assert.Equal(VoiceListenPhase.Off, r.Phases[^1].Phase);
        // a new start after the kill switch works again (the old scope was cancelled, not the new one)
        Assert.True(r.Channel.StartListening());
        Assert.Equal(VoiceListenPhase.Listening, r.Phases[^1].Phase);
    }

    [Fact]
    public async Task Listening_again_after_a_cancelled_transcription_works()
    {
        var r = new LoopRig();
        r.Channel.StartListening(); r.Mic.Slow(TimeSpan.FromSeconds(30));
        HK.Feed(r.Mic, r.Clock, 8000, 200); HK.Feed(r.Mic, r.Clock, 0, 760);
        await W5Kit.Until(() => r.Mic.SttStarted);
        r.Channel.StopListening(); await r.Loop.WaitForIdleAsync();
        r.Channel.StartListening();
        await r.Utterance("good morning");
        Assert.Equal("good morning", Assert.Single(r.Calls).Text);
    }
}
