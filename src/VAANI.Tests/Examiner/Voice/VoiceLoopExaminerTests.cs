// EXAMINER Area 6: the hands-free voice loop with a fake microphone, a fake speaker and a manual clock. All times are FAKE-clock times unless said otherwise.
using System.Diagnostics;
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.Integration;
using VAANI.Tests.Wave5Voice;
using VAANI.Tests.Wiring.Voice;
using VAANI.Wiring;
using VAANI.Wiring.Voice;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Examiner.Voice;

public sealed class VoiceLoopExaminerTests
{
    private readonly ITestOutputHelper _out;
    public VoiceLoopExaminerTests(ITestOutputHelper output) => _out = output;

    // ------------------------------------------------------------------ wake word

    [Theory, Trait("Examiner", "Check")]
    [InlineData("Vaani, what is the time now")]
    [InlineData("vaani what is the time now")]
    [InlineData("VAANI what is the time now")]
    [InlineData("Vaanee, what is the time now")]
    [InlineData("Vanee what is the time now")]
    [InlineData("Vaany, what is the time now")]
    [InlineData("Vaanie what is the time now")]
    [InlineData("what is the time now, Vaani")]
    [InlineData("okay vaani what is the time now")]
    [InlineData("Vaaniji, what is the time now")]
    [InlineData("वाणी, अभी समय क्या है")]
    [InlineData("वाणी अभी समय क्या है")]
    [InlineData("वाणि अभी समय क्या है")]
    [InlineData("Vaani, abhi time kya hai")]
    [InlineData("abhi time kya hai Vaani")]
    public async Task EXV_the_name_in_its_spellings_and_in_either_script_wakes_her(string said)
    {
        await using var r = new ExLoop();
        Assert.True(r.Loop.StartListening().Started);
        var o = await r.Loop.ProcessTranscriptAsync(said, requireWake: true);
        Assert.Equal(VoiceTurnStatus.Handled, o.Status);
        Assert.Single(r.Handler.Calls);
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData("the country road is closed today")]
    [InlineData("count to ten please")]
    [InlineData("kuch bhi batao abhi")]
    [InlineData("Vanya, what is the time now")]
    [InlineData("shanti se baat karo")]
    [InlineData("Bani what is the time now")]
    [InlineData("my aunty is coming today")]
    [InlineData("vanilla ice cream is nice")]
    [InlineData("Vanish is here today")]
    [InlineData("Muvaani ke ghar chalo")]
    [InlineData("accountvaani is not a word")]
    [InlineData("वन क्या समय है")]
    [InlineData("शांति से बैठो")]
    [InlineData("कुछ बताओ अभी")]
    [InlineData("वनिता कहाँ है")]
    [InlineData("what is the time now")]
    public async Task EXV_a_name_inside_another_word_or_a_near_miss_or_no_name_never_wakes_her_even_when_the_model_claims_it_is_addressed(string said)
    {
        await using var r = new ExLoop(addressed: "yes");        // the model lies and says "yes": the policy must still need the name
        Assert.True(r.Loop.StartListening().Started);
        var o = await r.Loop.ProcessTranscriptAsync(said, requireWake: true);
        Assert.Equal(VoiceTurnStatus.NotAddressed, o.Status);
        Assert.Empty(r.Handler.Calls);
        Assert.Empty(r.Voice.Spoken);                              // silent: she says nothing
        Assert.Equal(PresenceState.Idle, r.Loop.Presence);
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData("no", 0.95)]
    [InlineData("unsure", 0.95)]
    [InlineData("yes", 0.5)]
    public async Task EXV_the_name_heard_but_the_model_says_not_to_me_or_unsure_or_low_confidence_keeps_her_silent(string addressed, double confidence)
    {
        await using var r = new ExLoop(addressed: addressed, confidence: confidence);
        var o = await r.Loop.ProcessTranscriptAsync("Vaani said it will rain tomorrow", requireWake: true);
        Assert.Equal(VoiceTurnStatus.NotAddressed, o.Status);
        Assert.Empty(r.Handler.Calls);
        Assert.Empty(r.Voice.Spoken);
    }

    // ------------------------------------------------------------------ follow-up window

    [Fact, Trait("Examiner", "Check")]
    public void EXV_the_follow_up_window_constant_is_eight_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(8), new VoiceLoopOptions().FollowUpWindow);
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData(LanguageCode.English, 7.9, true)]
    [InlineData(LanguageCode.Hindi, 7.9, true)]
    [InlineData(LanguageCode.Hinglish, 7.9, true)]
    [InlineData(LanguageCode.English, 8.0, true)]
    [InlineData(LanguageCode.English, 8.1, false)]
    [InlineData(LanguageCode.Hindi, 8.1, false)]
    [InlineData(LanguageCode.Hinglish, 8.1, false)]
    public async Task EXV_a_follow_up_without_the_name_is_heard_at_7_9_s_and_at_8_0_s_but_needs_the_name_again_at_8_1_s(LanguageCode lang, double seconds, bool accepted)
    {
        var t = VoiceLangs.For(lang);
        await using var r = new ExLoop(t.Wire);
        r.Voice.SentenceDuration = TimeSpan.Zero;
        Assert.True(r.Loop.StartListening().Started);
        var first = await r.Loop.ProcessTranscriptAsync(t.WithName, requireWake: true);
        Assert.Equal(VoiceTurnStatus.Handled, first.Status);
        Assert.NotEmpty(r.Voice.Spoken);

        r.Clock.Advance(TimeSpan.FromSeconds(seconds));            // fake time since she finished speaking
        var second = await r.Loop.ProcessTranscriptAsync(t.FollowUp, requireWake: true);

        Assert.Equal(accepted ? VoiceTurnStatus.Handled : VoiceTurnStatus.NotAddressed, second.Status);
        Assert.Equal(accepted ? 2 : 1, r.Handler.Calls.Count);
        if (!accepted)
        {
            // and with the name it works again
            var again = await r.Loop.ProcessTranscriptAsync(t.WithName, requireWake: true);
            Assert.Equal(VoiceTurnStatus.Handled, again.Status);
        }
    }

    [Fact, Trait("Examiner", "Defect")]
    public async Task EXC_04_inside_the_follow_up_window_a_sentence_the_model_says_is_NOT_for_her_is_still_acted_on()
    {
        // VoiceConversationLoop.ProcessTranscriptAsync: `requireWake && !decision.AddressedToVaani && !InFollowUpWindow()` - the window ignores
        // the language model's own judgement "addressed = no" (e.g. the person turns to a child and speaks within 8 s of her last word).
        var packetNo = new ExLoop("english", "no");                  // the model says "not to Vaani" for every sentence
        packetNo.Voice.SentenceDuration = TimeSpan.Zero;
        await packetNo.Loop.ProcessTranscriptAsync("what is the time now", requireWake: false);   // she answers (push-to-talk style) and so opens the window
        var before = packetNo.Handler.Calls.Count;
        var o = await packetNo.Loop.ProcessTranscriptAsync("beta, go and do your homework now", requireWake: true);
        await packetNo.DisposeAsync();

        Assert.Equal(VoiceTurnStatus.NotAddressed, o.Status);
        Assert.Equal(before, packetNo.Handler.Calls.Count);
    }

    // ------------------------------------------------------------------ barge-in

    [Theory, Trait("Examiner", "Check")]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task EXV_user_speech_while_she_speaks_stops_the_voice_and_the_latency_on_the_fake_clock_is_measured(LanguageCode lang)
    {
        var t = VoiceLangs.For(lang);
        await using var r = new ExLoop(t.Wire);
        Assert.True(r.Loop.StartListening().Started);
        var turn = await r.StartLongReplyAsync(t.WithName);
        var stops = r.Voice.StopCalls;

        var fakeStart = r.Clock.GetUtcNow();
        var blocks = 0;
        for (; blocks < 10 && r.Voice.StopCalls == stops; blocks++) r.Block(8000);
        var fakeElapsed = r.Clock.GetUtcNow() - fakeStart;

        Assert.Equal(stops + 1, r.Voice.StopCalls);
        var e = Assert.Single(r.BargeIns);
        _out.WriteLine($"measured (fake clock, 20 ms blocks): barge-in latency {e.Latency.TotalMilliseconds} ms from the first speech block to the speech stop; stop after {blocks} blocks = {fakeElapsed.TotalMilliseconds} ms of fake time; StartSpeechMs={new VoiceLoopOptions().StartSpeechMs}; lang={lang}");
        Assert.True(e.Latency <= TimeSpan.FromMilliseconds(150), $"latency {e.Latency.TotalMilliseconds} ms");
        Assert.Equal(e.Latency, r.Loop.LastBargeInLatency);
        Assert.False(r.Loop.IsSpeaking);
        Assert.True(r.Mic.IsRecording);                              // and she listens now
        Assert.True(r.Avatar.Halts >= 1);
        await turn.WaitAsync(TimeSpan.FromSeconds(5));
    }

    // ------------------------------------------------------------------ echo gate (documented limits)

    [Fact, Trait("Examiner", "Check")]
    public async Task EXV_echo_gate_as_documented_default_has_no_calibration_so_any_speech_level_block_interrupts()
    {
        // VoiceConversationLoop header: "Her own voice can still trigger barge-in if the echo is louder than learned or the calibration window is off (default)".
        await using var r = new ExLoop();
        r.Loop.StartListening();
        var turn = await r.StartLongReplyAsync();
        var stops = r.Voice.StopCalls;
        r.Blocks(3000, 100);                                         // a steady level that could be her own echo
        Assert.Equal(stops + 1, r.Voice.StopCalls);
        _out.WriteLine($"measured (fake clock): calibration off -> echo-level audio interrupted after {r.BargeIns.Single().Latency.TotalMilliseconds} ms (documented limit)");
        await turn.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task EXV_echo_gate_as_documented_with_the_shells_120_ms_calibration_learned_echo_is_ignored_and_a_louder_user_gets_through()
    {
        await using var r = new ExLoop(options: new VoiceLoopOptions { EchoCalibrationMs = 120 });   // the value VaaniRuntimeFactory.BuildVoice uses
        r.Loop.StartListening();
        var turn = await r.StartLongReplyAsync();
        var stops = r.Voice.StopCalls;

        r.Blocks(3000, 120);                                          // calibration window: whatever the mic hears is taken as echo
        Assert.Equal(stops, r.Voice.StopCalls);
        r.Blocks(3000, 600);                                          // the same echo level afterwards: below echo x EchoMargin(2.0)
        Assert.Equal(stops, r.Voice.StopCalls);
        r.Blocks(8000, 100);                                          // a clearly louder user (0.244 > 2 x 0.092)
        Assert.Equal(stops + 1, r.Voice.StopCalls);
        _out.WriteLine($"measured (fake clock): with calibration the louder user interrupted; latency {r.BargeIns.Single().Latency.TotalMilliseconds} ms from the first block above the gate");
        await turn.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task EXV_echo_gate_as_documented_a_user_quieter_than_the_learned_echo_cannot_interrupt_and_one_who_starts_inside_the_calibration_window_is_learned_as_echo()
    {
        // header: "a user quieter than the echo cannot interrupt (use push-to-talk / headset)"; calibration: "a user talking in that window raises the estimate".
        await using var r = new ExLoop(options: new VoiceLoopOptions { EchoCalibrationMs = 120 });
        r.Loop.StartListening();
        var turn = await r.StartLongReplyAsync();
        var stops = r.Voice.StopCalls;
        r.Blocks(8000, 120);                                          // the user talks straight away (0.244 learned as echo)
        r.Blocks(8000, 800);                                          // and keeps talking at the same level: never above 2 x echo
        r.Blocks(5000, 400);                                          // quieter than the echo estimate
        Assert.Equal(stops, r.Voice.StopCalls);
        Assert.True(r.Loop.IsSpeaking);
        _out.WriteLine("measured (fake clock): 1.3 s of continuous user speech in the first 120 ms calibration window did NOT interrupt (documented limit, push-to-talk is the way)");
        r.Loop.StopSpeech();
        await turn.WaitAsync(TimeSpan.FromSeconds(5));
    }

    // ------------------------------------------------------------------ rejected frames

    [Theory, Trait("Examiner", "Check")]
    [InlineData(0, 3000, "silence")]
    [InlineData(100, 3000, "very low noise (RMS 0.003)")]
    [InlineData(300, 3000, "low noise (RMS 0.009)")]
    [InlineData(600, 3000, "just under the 0.02 threshold (RMS 0.0183)")]
    public async Task EXV_silence_and_low_noise_never_start_a_turn(short amplitude, int ms, string label)
    {
        await using var r = new ExLoop();
        Assert.True(r.Loop.StartListening().Started);
        r.Blocks(amplitude, ms);
        r.Blocks(0, 1000);
        await r.Loop.WaitForIdleAsync();
        Assert.Equal(0, r.Mic.Starts);
        Assert.Empty(r.Outcomes);
        Assert.Empty(r.Handler.Calls);
        Assert.Empty(r.Faults);
        Assert.Equal(PresenceState.Idle, r.Loop.Presence);
        _out.WriteLine("rejected: " + label);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task EXV_single_clicks_and_short_bursts_under_60_ms_never_start_a_turn_but_a_60_ms_burst_does()
    {
        await using var r = new ExLoop();
        r.Loop.StartListening();
        for (var i = 0; i < 20; i++) { r.Block(9000); r.Blocks(0, 200); }          // 20 single 20 ms clicks
        for (var i = 0; i < 10; i++) { r.Blocks(9000, 40); r.Blocks(0, 200); }     // 10 bursts of 40 ms
        await r.Loop.WaitForIdleAsync();
        Assert.Equal(0, r.Mic.Starts);
        Assert.Empty(r.Outcomes);

        r.Blocks(9000, 60);                                                         // 60 ms = StartSpeechMs: speech is confirmed
        Assert.Equal(1, r.Mic.Starts);
        Assert.Equal(PresenceState.Listening, r.Loop.Presence);
        r.Blocks(0, 800);
        await r.Loop.WaitForIdleAsync();
        Assert.Single(r.Outcomes);                                                  // STT returned nothing: an Empty outcome, no handler
        Assert.Equal(VoiceTurnStatus.Empty, r.Outcomes[0].Status);
        Assert.Empty(r.Handler.Calls);
        Assert.Empty(r.Voice.Spoken);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task EXV_a_level_just_above_the_threshold_counts_as_speech()
    {
        await using var r = new ExLoop();
        r.Loop.StartListening();
        r.Blocks(700, 100);                                                         // RMS 0.0214 >= 0.02
        Assert.Equal(1, r.Mic.Starts);
        r.Blocks(0, 800);
        await r.Loop.WaitForIdleAsync();
    }

    // ------------------------------------------------------------------ pre-roll

    [Theory, Trait("Examiner", "Check")]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task EXV_the_start_of_the_first_word_is_not_cut_the_recording_keeps_about_300_ms_of_audio_from_before_speech_was_confirmed(LanguageCode lang)
    {
        var t = VoiceLangs.For(lang);
        var clock = new ManualTimeProvider();
        var mic = new LiveFakeMic();
        var voice = new W5Voice(clock);
        var nlu = new W5Nlu { Language = t.Wire };
        var h = new VoiceKit.Handler();
        await using var loop = new VoiceConversationLoop(mic, mic, null, nlu.Service, voice, null, h.Delegate, null, clock);
        Assert.True(loop.StartListening().Started);
        mic.Say(t.WithName);

        W5Kit.Feed(mic, clock, 100, 1000);                                          // a second of room noise, below the threshold
        W5Kit.Feed(mic, clock, 8000, 400);                                          // the person speaks for 400 ms
        W5Kit.Feed(mic, clock, 0, 760);                                             // and falls silent
        await loop.WaitForIdleAsync();

        var wav = Assert.Single(mic.Wavs);
        var samples = W5Kit.WavSamples(wav);
        var firstLoud = -1; var loud = 0;
        for (var i = 0; i < samples; i++) if (W5Kit.WavSample(wav, i) == 8000) { loud++; if (firstLoud < 0) firstLoud = i; }
        _out.WriteLine($"measured (fake clock, 16 kHz): WAV {samples} samples; room noise kept before the first loud sample = {firstLoud} samples = {firstLoud / 16.0} ms; loud samples {loud} of {400 * 16}");
        Assert.Equal(400 * 16, loud);                                               // not a single sample of the word is missing
        Assert.InRange(firstLoud, 3840, 5120);                                      // PreRollMs = 300 includes the 60 ms of speech-confirmation blocks, so >= ~240 ms of room noise precedes the word
        var call = Assert.Single(h.Calls);
        Assert.Equal(t.WithName, call.Text);
    }

    // ------------------------------------------------------------------ mic start failure honesty

    [Fact, Trait("Examiner", "Check")]
    public async Task EXV_when_the_microphone_cannot_be_opened_the_loop_says_why_does_not_pretend_to_listen_and_no_audio_makes_a_turn()
    {
        var clock = new ManualTimeProvider();
        var mic = new LiveFakeMic { StartResult = new MicFrameStart(false, "device busy", MicFrameFailure.OpenFailed) };
        var h = new VoiceKit.Handler();
        var faults = new List<VoiceFault>();
        await using var loop = new VoiceConversationLoop(mic, mic, null, new W5Nlu().Service, new W5Voice(clock), null, h.Delegate, null, clock);
        loop.Fault += faults.Add;

        var s = loop.StartListening(VoiceInputMode.HandsFree);

        Assert.False(s.Started);
        Assert.Contains("could not start the microphone", s.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("device busy", s.Reason);
        Assert.Equal(MicFrameFailure.OpenFailed, s.Failure);
        Assert.Equal(VoiceInputMode.Off, loop.Mode);                                // no fake listening state
        Assert.NotEqual(PresenceState.Listening, loop.Presence);
        Assert.Contains(faults, f => f.Kind == VoiceFaultKind.MicStartFailed && f.PlainReason.Contains("device busy"));
        mic.Say("Vaani what is the time now");
        W5Kit.Feed(mic, clock, 8000, 400); W5Kit.Feed(mic, clock, 0, 800);
        await loop.WaitForIdleAsync();
        Assert.Empty(h.Calls);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task EXV_when_the_recording_cannot_start_at_speech_onset_a_fault_names_the_reason_and_the_next_utterance_works_again()
    {
        await using var r = new ExLoop();
        r.Mic.StartOk = false;                                                      // StartRecording fails ("device busy")
        r.Loop.StartListening();
        r.Blocks(9000, 200);
        r.Blocks(0, 800);
        await r.Loop.WaitForIdleAsync();
        Assert.Contains(r.Faults, f => f.Kind == VoiceFaultKind.MicStartFailed && f.PlainReason.Contains("device busy"));
        Assert.Empty(r.Handler.Calls);
        Assert.NotEqual(PresenceState.Listening, r.Loop.Presence);

        r.Mic.StartOk = true;
        r.Mic.Say("Vaani, what is the time now");
        r.Blocks(9000, 200); r.Blocks(0, 800);
        await r.Loop.WaitForIdleAsync();
        Assert.Single(r.Handler.Calls);
    }

    [Fact, Trait("Examiner", "Defect")]
    public async Task EXC_05_in_the_runtime_a_hands_free_microphone_failure_is_reported_as_listening_and_the_reason_never_reaches_the_user()
    {
        // VaaniRuntime.StartListening -> VoiceLoopChannel.StartListening: HandsFree fails, then PushToTalk is started and `true` is returned,
        // so the runtime sets Presence=Listening. VoiceLoopChannel never subscribes to the loop's Fault event, so "I could not start the microphone:
        // device busy" is dropped. A user who sees "Listening" while hands-free is not running is misled.
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r =>
        {
            r.Options.VoiceChannelFactory = (graph, handler) =>
            {
                var mic = new LiveFakeMic { StartResult = new MicFrameStart(false, "device busy", MicFrameFailure.OpenFailed) };
                var loop = new VoiceConversationLoop(mic, mic, null, new W5Nlu().Service, r.Voice, null, handler, null, r.VoiceClock);
                return new VAANI.Wiring.Assembly.VoiceLoopChannel(loop);
            };
        });

        var ok = rig.Runtime.StartListening();

        var visible = string.Join(" | ",
            rig.Runtime.Unavailable.Select(u => u.PlainReason)
                .Concat(rig.Runtime.CurrentStatus.DegradedFlags)
                .Append(rig.Vm.Ribbon.DegradedText ?? "").Append(rig.Vm.Ribbon.UnavailableDetail ?? ""));
        _out.WriteLine($"observed: StartListening()={ok}, presence={rig.Runtime.Presence}, visible reasons = {visible}");
        Assert.True(!ok || visible.Contains("busy", StringComparison.OrdinalIgnoreCase) || visible.Contains("microphone could not", StringComparison.OrdinalIgnoreCase),
            $"StartListening()={ok}, presence={rig.Runtime.Presence}; nothing the user can see says the microphone failed. Visible: {visible}");
    }

    // ------------------------------------------------------------------ hands-free stop phrase without the name (runtime, ears scripted)

    private static async Task<IntegrationRig> StopRigAsync(ExamSandbox sb, StopHelper t) =>
        await sb.StartRigAsync(r =>
        {
            r.Model.LanguagePacket = "{\"language\":\"" + t.Wire + "\",\"switchRequest\":\"none\",\"addressed\":\"yes\",\"confidence\":0.95}";
            r.Model.Plans[t.StorySaid] = Wire.Reply(t.Wire, t.StoryReply);
            r.Model.Plans[t.WorkSaid] = Wire.Work(t.Wire, "the long report on rivers", "reasoning");
            r.Model.Ears[t.StopPhrase] = Wire.EarsStopAll;
        });

    private sealed record StopHelper(string Wire, string StorySaid, string StoryReply, string WorkSaid, string StopPhrase)
    {
        public static StopHelper For(LanguageCode c) => c switch
        {
            LanguageCode.Hindi => new("hindi", "वाणी, मुझे नदी की एक लंबी कहानी सुनाओ", "एक समय की बात है, एक नदी थी। वह समुद्र तक बहती थी।", "वाणी, नदियों पर लंबी रिपोर्ट लिखो", "रुको"),
            LanguageCode.Hinglish => new("hinglish", "Vaani, mujhe nadi ki ek lambi kahani sunao", "Ek baar ek nadi thi. Woh samundar tak behti thi.", "Vaani, nadiyon par lamba report likho", "ruko"),
            _ => new("english", "Vaani, tell me a long story about the river", "Once upon a time there was a river. It ran to the sea.", "Vaani, write the long report on rivers", "stop"),
        };
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task EXV_after_an_interruption_the_bare_stop_phrase_without_the_name_stops_everything(LanguageCode lang)
    {
        var t = StopHelper.For(lang);
        using var sb = new ExamSandbox();
        await using var rig = await StopRigAsync(sb, t);
        Assert.True(rig.Runtime.StartListening());
        await rig.SpeakAsync(t.WorkSaid);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams >= 1));
        await rig.SpeakAsync(t.StorySaid);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Loop!.IsSpeaking && rig.Voice.Playing));
        var stops = rig.Voice.StopCalls;

        await rig.SpeakAsync(t.StopPhrase);                                         // user talks over her, no name

        Assert.True(rig.Voice.StopCalls > stops);
        Assert.False(rig.Loop!.IsSpeaking);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.All(w => w.State == WorkItemState.Cancelled)));
        Assert.True(rig.Graph.Permissions.IsKillSwitchEngaged);                     // any stop order also engages the switch (IMPLEMENTATION_STATUS)
        Assert.True(rig.Loop.LastBargeInLatency is { } l && l <= TimeSpan.FromMilliseconds(150));
        _out.WriteLine($"measured (fake clock): barge-in latency {rig.Loop.LastBargeInLatency!.Value.TotalMilliseconds} ms; lang={lang}");
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task EXV_the_bare_stop_phrase_is_ignored_when_she_is_not_speaking_and_the_window_never_opened_but_works_with_the_name(LanguageCode lang)
    {
        // Documented policy (VoiceLoopOptions.RequireWakeWord): hands-free needs the name unless a conversation is going on. A work item running in the
        // background does NOT count as a conversation. The loud-and-clear consequence is recorded here as a check of the policy, not as a defect.
        var t = StopHelper.For(lang);
        using var sb = new ExamSandbox();
        await using var rig = await StopRigAsync(sb, t);
        rig.Voice.SentenceDuration = TimeSpan.Zero;                                 // her short acknowledgement ends at once
        Assert.True(rig.Runtime.StartListening());
        await rig.SpeakAsync(t.WorkSaid);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams >= 1));
        Assert.True(await IntegrationRig.UntilAsync(() => !rig.Loop!.IsSpeaking));
        rig.VoiceClock.Advance(TimeSpan.FromSeconds(30));

        rig.Mic.Say(t.StopPhrase);
        VAANI.Tests.Wiring.Voice.VoiceKit.Feed(rig.Mic, rig.VoiceClock, true, 200);
        VAANI.Tests.Wiring.Voice.VoiceKit.Feed(rig.Mic, rig.VoiceClock, false, 760);
        await Task.Delay(500);
        Assert.All(rig.Runtime.WorkItems, w => Assert.Equal(WorkItemState.Running, w.State));   // nobody addressed her: still running
        Assert.False(rig.Graph.Permissions.IsKillSwitchEngaged);

        var phrase = lang == LanguageCode.Hindi ? "वाणी, रुको" : lang == LanguageCode.Hinglish ? "Vaani, ruko" : "Vaani, stop";
        await rig.SpeakAsync(phrase);                                               // with the name it works
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.All(w => w.State == WorkItemState.Cancelled)));
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task EXV_barge_in_through_the_runtime_measures_the_fake_clock_latency_and_stops_the_spoken_reply(LanguageCode lang)
    {
        var t = StopHelper.For(lang);
        using var sb = new ExamSandbox();
        await using var rig = await StopRigAsync(sb, t);
        Assert.True(rig.Runtime.StartListening());
        await rig.SpeakAsync(t.StorySaid);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Loop!.IsSpeaking && rig.Voice.Playing));
        var stops = rig.Voice.StopCalls;
        var sw = Stopwatch.StartNew();

        for (var i = 0; i < 10 && rig.Voice.StopCalls == stops; i++) { rig.Mic.Emit(VAANI.Tests.Wiring.Voice.VoiceKit.Loud()); rig.VoiceClock.Advance(TimeSpan.FromMilliseconds(20)); }
        sw.Stop();

        Assert.Equal(stops + 1, rig.Voice.StopCalls);
        Assert.False(rig.Loop!.IsSpeaking);
        var lat = rig.Loop.LastBargeInLatency!.Value;
        _out.WriteLine($"measured: fake-clock barge-in latency {lat.TotalMilliseconds} ms; real-clock cost of the frames {sw.Elapsed.TotalMilliseconds:F1} ms; lang={lang}");
        Assert.True(lat <= TimeSpan.FromMilliseconds(150));
    }
}
