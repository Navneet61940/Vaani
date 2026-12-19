// W5Ca: hands-free VoiceConversationLoop with a fake live mic, scripted NLU, fake TTS and a manual clock. English, Hindi, Hinglish.
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using VAANI.Wiring;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Wave5Voice;

public class W5HandsFreeLoopTests
{
    private sealed class Rig
    {
        public readonly ManualTimeProvider Clock = new();
        public readonly LiveFakeMic Mic = new();
        public readonly W5Voice Voice;
        public readonly W5Nlu Nlu = new();
        public readonly List<(string Text, LanguageCode Lang)> Calls = new();
        public Func<string, LanguageCode, TurnHandlerResult> Make = (_, l) => new TurnHandlerResult("Okay, done. Anything else?", l);
        public readonly VoiceConversationLoop Loop;
        public readonly List<VoiceFault> Faults = new();
        public readonly List<VoiceTurnOutcome> Outcomes = new();
        public readonly List<BargeInEvent> BargeIns = new();

        public Rig(VoiceLoopOptions? o = null, string wire = "english")
        {
            Nlu.Language = wire;
            Voice = new W5Voice(Clock);
            Loop = new VoiceConversationLoop(Mic, Mic, null, Nlu.Service, Voice, null,
                (t, l, ct) => { Calls.Add((t, l)); return Task.FromResult(Make(t, l)); }, o, Clock);
            Loop.Fault += Faults.Add; Loop.TurnFinished += Outcomes.Add; Loop.BargeIn += BargeIns.Add;
        }

        public async Task Utterance(string transcript, int speechMs = 200, short amp = 8000)
        {
            Mic.Say(transcript);
            W5Kit.Feed(Mic, Clock, amp, speechMs);
            W5Kit.Feed(Mic, Clock, 0, 760);
            await Loop.WaitForIdleAsync();
        }
    }

    [Theory]
    [MemberData(nameof(W5Kit.CaseData), MemberType = typeof(W5Kit))]
    public async Task Hands_free_turn_uses_pre_roll_and_live_blocks_without_a_second_capture(LanguageCode lang, string wire, string said, string reply, string stop)
    {
        var r = new Rig(wire: wire);
        r.Loop.SetLanguagePreference(lang);   // the person's language setting (owner 2026-12-13: never detected from the words)
        r.Make = (_, l) => new TurnHandlerResult(reply, l);
        Assert.True(r.Loop.StartListening().Started);
        Assert.Equal(1, r.Mic.Opens);
        W5Kit.Feed(r.Mic, r.Clock, 0, 400); // idle silence before the user speaks
        await r.Utterance(said);
        Assert.Equal(0, r.Mic.LegacyStarts); // the loop collects audio from the live blocks itself
        var wav = Assert.Single(r.Mic.Wavs);
        // 13 quiet pre-roll blocks (260 ms) + the 3 speech blocks that confirmed speech + 7 more speech + 35 trailing silence blocks
        Assert.Equal(58 * 320, W5Kit.WavSamples(wav));
        Assert.Equal((short)0, W5Kit.WavSample(wav, 0));
        Assert.Equal((short)0, W5Kit.WavSample(wav, 13 * 320 - 1));
        Assert.Equal((short)8000, W5Kit.WavSample(wav, 13 * 320)); // the very first speech sample is in the recording, not lost
        var call = Assert.Single(r.Calls);
        Assert.Equal(said, call.Text); Assert.Equal(lang, call.Lang);
        Assert.Equal(2, r.Voice.Spoken.Count);
        Assert.Equal(VoiceTurnStatus.Handled, Assert.Single(r.Outcomes).Status);
    }

    [Fact]
    public async Task Wav_header_is_a_valid_16k_mono_pcm16_file()
    {
        var r = new Rig();
        r.Loop.StartListening();
        await r.Utterance("Vaani, what time is it");
        var w = Assert.Single(r.Mic.Wavs);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(w, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(w, 8, 4));
        Assert.Equal(16000, BitConverter.ToInt32(w, 24));
        Assert.Equal(1, BitConverter.ToInt16(w, 22));
        Assert.Equal(16, BitConverter.ToInt16(w, 34));
        Assert.Equal(w.Length - 44, BitConverter.ToInt32(w, 40));
    }

    [Theory]
    [MemberData(nameof(W5Kit.CaseData), MemberType = typeof(W5Kit))]
    public async Task Wake_word_is_decided_by_the_language_model_not_by_words(LanguageCode lang, string wire, string said, string reply, string stop)
    {
        var r = new Rig(wire: wire);
        r.Nlu.Addressed = "no"; // the model says this sentence is not for Vaani (even if the name appeared in it)
        r.Loop.StartListening();
        await r.Utterance(said);
        Assert.Empty(r.Calls);
        Assert.Equal(VoiceTurnStatus.NotAddressed, Assert.Single(r.Outcomes).Status);
        Assert.Empty(r.Voice.Spoken);
        Assert.True(r.Nlu.Calls >= 1);
        Assert.Equal(PresenceState.Idle, r.Loop.Presence);
    }

    [Theory]
    [MemberData(nameof(W5Kit.CaseData), MemberType = typeof(W5Kit))]
    public async Task Follow_up_without_the_name_is_accepted_inside_the_window_and_refused_after_it(LanguageCode lang, string wire, string said, string reply, string stop)
    {
        var r = new Rig(wire: wire);
        r.Make = (_, l) => new TurnHandlerResult(reply, l);
        r.Loop.StartListening();
        await r.Utterance(said);                       // addressed
        Assert.Single(r.Calls);
        // EXC-04 / EXB-19 (Wave 7): this used "no", which encoded the defect (speech the model says is for someone else acted on inside the
        // window). A name-free follow-up the model is unsure about is still accepted inside the window; "no" is now refused (W7aVoiceTests).
        r.Nlu.Addressed = "unsure";
        r.Clock.Advance(TimeSpan.FromSeconds(3));
        await r.Utterance("and then?");                // follow-up inside the 8 s window
        Assert.Equal(2, r.Calls.Count);
        r.Clock.Advance(TimeSpan.FromSeconds(30));
        await r.Utterance("random background talk");   // window over
        Assert.Equal(2, r.Calls.Count);
        Assert.Equal(VoiceTurnStatus.NotAddressed, r.Outcomes[^1].Status);
    }

    [Fact]
    public async Task Silence_and_quiet_noise_never_start_a_turn()
    {
        var r = new Rig();
        r.Loop.StartListening();
        W5Kit.Feed(r.Mic, r.Clock, 0, 2000);
        W5Kit.Feed(r.Mic, r.Clock, 100, 2000); // rms 0.003, below the energy threshold
        W5Kit.Feed(r.Mic, r.Clock, 8000, 40);  // a 40 ms click is shorter than the 60 ms start rule
        W5Kit.Feed(r.Mic, r.Clock, 0, 200);
        await r.Loop.WaitForIdleAsync();
        Assert.Empty(r.Mic.Wavs); Assert.Empty(r.Calls); Assert.Empty(r.Outcomes);
        Assert.Equal(PresenceState.Idle, r.Loop.Presence);
    }

    [Fact]
    public async Task Empty_transcript_ends_quietly_without_a_turn()
    {
        var r = new Rig();
        r.Loop.StartListening();
        W5Kit.Feed(r.Mic, r.Clock, 8000, 200); W5Kit.Feed(r.Mic, r.Clock, 0, 760); // no transcript scripted -> ""
        await r.Loop.WaitForIdleAsync();
        Assert.Equal(VoiceTurnStatus.Empty, Assert.Single(r.Outcomes).Status);
        Assert.Empty(r.Calls);
    }

    [Fact]
    public void Start_failure_is_typed_honest_and_leaves_listening_off()
    {
        var r = new Rig();
        r.Mic.StartResult = new MicFrameStart(false, "No microphone / capture device was found.", MicFrameFailure.NoDevice);
        var st = r.Loop.StartListening();
        Assert.False(st.Started);
        Assert.Equal(MicFrameFailure.NoDevice, st.Failure);
        Assert.Contains("No microphone", st.Reason);
        Assert.Equal(VoiceInputMode.Off, r.Loop.Mode);
        Assert.Equal(VoiceFaultKind.MicStartFailed, Assert.Single(r.Faults).Kind);
        W5Kit.Feed(r.Mic, r.Clock, 8000, 400); W5Kit.Feed(r.Mic, r.Clock, 0, 760);
        Assert.Empty(r.Mic.Wavs); // blocks are ignored while Off
    }

    [Fact]
    public void Stop_listening_closes_the_device_and_a_second_start_reopens_it()
    {
        var r = new Rig();
        r.Loop.StartListening(); r.Loop.StartListening();
        Assert.Equal(1, r.Mic.Opens);
        r.Loop.StopListening();
        Assert.Equal(1, r.Mic.Closes);
        Assert.True(r.Loop.StartListening().Started);
        Assert.Equal(2, r.Mic.Opens);
    }

    [Fact]
    public async Task Listening_stopped_mid_utterance_drops_it_without_a_turn()
    {
        var r = new Rig();
        r.Loop.StartListening();
        r.Mic.Say("Vaani hello");
        W5Kit.Feed(r.Mic, r.Clock, 8000, 200);
        r.Loop.StopListening();
        W5Kit.Feed(r.Mic, r.Clock, 0, 760);
        await r.Loop.WaitForIdleAsync();
        Assert.Empty(r.Calls); Assert.Empty(r.Mic.Wavs);
    }

    // ---- barge-in ----

    private static async Task<Rig> SpeakingRig(VoiceLoopOptions? o = null, string wire = "english", string reply = "First long sentence here. Second long sentence here.")
    {
        var r = new Rig(o, wire);
        r.Voice.SentenceDuration = TimeSpan.FromSeconds(10);
        r.Make = (_, l) => new TurnHandlerResult(reply, l);
        r.Loop.StartListening();
        r.Mic.Say("Vaani, tell me something");
        W5Kit.Feed(r.Mic, r.Clock, 8000, 200); W5Kit.Feed(r.Mic, r.Clock, 0, 760);
        Assert.True(await W5Kit.Until(() => r.Voice.Playing));
        return r;
    }

    [Theory]
    [MemberData(nameof(W5Kit.CaseData), MemberType = typeof(W5Kit))]
    public async Task User_speech_stops_tts_within_150_ms_measured_on_the_fake_clock_and_a_control_order_is_obeyed(LanguageCode lang, string wire, string said, string reply, string stop)
    {
        var r = await SpeakingRig(wire: wire);
        Assert.True(r.Loop.IsSpeaking);
        r.Mic.Say(stop);
        r.Make = (_, l) => new TurnHandlerResult(null, l, StopSpeech: true);
        var before = r.Clock.GetUtcNow();
        W5Kit.Feed(r.Mic, r.Clock, 9000, 20); W5Kit.Feed(r.Mic, r.Clock, 9000, 20); W5Kit.Feed(r.Mic, r.Clock, 9000, 20); // 3 blocks = 60 ms confirm
        Assert.False(r.Loop.IsSpeaking);
        Assert.True(r.Voice.StopCalls >= 1);
        Assert.True(await W5Kit.Until(() => !r.Voice.Playing)); // the engine unwinds asynchronously after Stop()
        var lat = Assert.NotNull(r.Loop.LastBargeInLatency);
        Assert.True(lat <= TimeSpan.FromMilliseconds(150), $"barge-in took {lat.TotalMilliseconds} ms");
        Assert.Equal(lat, Assert.Single(r.BargeIns).Latency);
        Assert.True((r.Clock.GetUtcNow() - before) <= TimeSpan.FromMilliseconds(150));
        W5Kit.Feed(r.Mic, r.Clock, 9000, 100); W5Kit.Feed(r.Mic, r.Clock, 0, 760);
        await r.Loop.WaitForIdleAsync();
        Assert.Equal(stop, r.Calls[^1].Text);
        Assert.Equal(VoiceTurnStatus.Handled, r.Outcomes[^1].Status);
        Assert.Equal(1, r.Voice.Spoken.Count(s => s.StartsWith("First"))); // the second sentence was never started
        Assert.DoesNotContain(r.Voice.Spoken, s => s.StartsWith("Second"));
        Assert.Equal(PresenceState.Idle, r.Loop.Presence);
    }

    [Fact]
    public async Task Echo_gate_ignores_steady_playback_echo_and_still_lets_a_louder_user_interrupt()
    {
        var o = new VoiceLoopOptions { EchoCalibrationMs = 100, EchoMargin = 2.0 };
        var r = await SpeakingRig(o);
        W5Kit.Feed(r.Mic, r.Clock, 3000, 600); // her own voice through the speakers: rms 0.09, steady
        Assert.True(r.Loop.IsSpeaking);
        Assert.Equal(0, r.Voice.StopCalls);
        Assert.Empty(r.BargeIns);
        r.Mic.Say("hold on");
        W5Kit.Feed(r.Mic, r.Clock, 12000, 100); // user: rms 0.37 > 2 x 0.09
        Assert.False(r.Loop.IsSpeaking);
        Assert.Single(r.BargeIns);
        Assert.True(r.Loop.LastBargeInLatency <= TimeSpan.FromMilliseconds(150));
    }

    [Fact]
    public async Task Without_the_echo_gate_the_same_echo_triggers_a_false_barge_in()
    {
        var r = await SpeakingRig(new VoiceLoopOptions { EchoSuppression = false });
        W5Kit.Feed(r.Mic, r.Clock, 3000, 200);
        Assert.False(r.Loop.IsSpeaking); // documents what the gate is for: no AEC, only the level gate
        Assert.Single(r.BargeIns);
    }

    [Fact]
    public async Task A_user_quieter_than_the_echo_cannot_interrupt_documented_limit()
    {
        var o = new VoiceLoopOptions { EchoCalibrationMs = 100 };
        var r = await SpeakingRig(o);
        W5Kit.Feed(r.Mic, r.Clock, 6000, 400); // echo learned at 0.18
        W5Kit.Feed(r.Mic, r.Clock, 4000, 200); // quieter user
        Assert.True(r.Loop.IsSpeaking);
        Assert.Empty(r.BargeIns);
    }

    [Fact]
    public async Task Echo_tail_after_playback_is_gated_then_normal_listening_resumes()
    {
        var o = new VoiceLoopOptions { EchoCalibrationMs = 100, EchoTailMs = 250 };
        var r = new Rig(o);
        r.Voice.SentenceDuration = TimeSpan.FromMilliseconds(400);
        r.Make = (_, l) => new TurnHandlerResult("One short sentence here.", l);
        r.Loop.StartListening();
        r.Mic.Say("Vaani, hello");
        W5Kit.Feed(r.Mic, r.Clock, 8000, 200); W5Kit.Feed(r.Mic, r.Clock, 0, 760);
        Assert.True(await W5Kit.Until(() => r.Voice.Playing));
        W5Kit.Feed(r.Mic, r.Clock, 3000, 380, 20);  // echo while she speaks (learned)
        r.Clock.Advance(TimeSpan.FromMilliseconds(40)); // sentence ends on the fake clock
        Assert.True(await W5Kit.Until(() => !r.Loop.IsSpeaking));
        var wavs = r.Mic.Wavs.Count;
        W5Kit.Feed(r.Mic, r.Clock, 3000, 200);       // room reverb inside the 250 ms tail: not speech
        Assert.Equal(PresenceState.Idle, r.Loop.Presence);
        W5Kit.Feed(r.Mic, r.Clock, 0, 300);          // tail over
        r.Voice.SentenceDuration = TimeSpan.Zero; // the manual clock is not advanced any more: let the next reply finish at once
        r.Mic.Say("next question");
        W5Kit.Feed(r.Mic, r.Clock, 3000, 200); W5Kit.Feed(r.Mic, r.Clock, 0, 760); // the same level is now a real user
        await r.Loop.WaitForIdleAsync();
        Assert.Equal(wavs + 1, r.Mic.Wavs.Count);
        Assert.Equal("next question", r.Calls[^1].Text);
    }

    [Fact]
    public async Task Legacy_frame_source_without_audio_still_uses_start_recording()
    {
        var r = new Rig();
        r.Mic.ProvidesAudio = false;
        r.Loop.StartListening();
        await r.Utterance("Vaani, hello");
        Assert.Equal(1, r.Mic.LegacyStarts);
        Assert.Empty(r.Mic.Wavs);
        Assert.Single(r.Calls);
    }

    [Fact]
    public void Partial_transcripts_are_honestly_reported_as_unsupported_on_the_live_path()
    {
        var r = new Rig();
        Assert.False(r.Loop.SupportsPartialCaptions); // LiveFakeMic is not an IPartialTranscriptSource: no partial text is invented
        Assert.True(r.Loop.CanListenHandsFree);
    }
}
