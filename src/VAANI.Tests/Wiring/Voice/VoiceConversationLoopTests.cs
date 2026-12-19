// W4Ac: VoiceConversationLoop with fake mic / STT / TTS / avatar / clock. English, Hindi (Devanagari) and Hinglish.
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using VAANI.Wiring;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Wiring.Voice;

public class VoiceConversationLoopTests
{
    private sealed class Rig
    {
        public readonly ManualTimeProvider Clock = new();
        public readonly FakeMic Mic = new();
        public readonly FakeVoice Voice;
        public readonly FakeAvatar Avatar = new();
        public readonly VoiceKit.Handler Handler = new();
        public readonly VoiceConversationLoop Loop;
        public readonly List<CaptionEvent> Captions = new();
        public readonly List<VoiceFault> Faults = new();
        public readonly List<VoiceTurnOutcome> Outcomes = new();

        public Rig(string langWire = "english", string addressed = "yes", VoiceLoopOptions? o = null, bool withLanguage = true)
        {
            Voice = new FakeVoice(Clock);
            Loop = new VoiceConversationLoop(Mic, Mic, null, withLanguage ? VoiceKit.Understanding(langWire, addressed) : null, Voice, Avatar, Handler.Delegate, o, Clock);
            Loop.Caption += Captions.Add;
            Loop.Fault += Faults.Add;
            Loop.TurnFinished += Outcomes.Add;
        }

        public async Task Utterance(string transcript, int speechMs = 200)
        {
            Mic.Say(transcript);
            VoiceKit.Feed(Mic, Clock, true, speechMs);
            VoiceKit.Feed(Mic, Clock, false, 760);
            await Loop.WaitForIdleAsync();
        }
    }

    [Theory]
    [MemberData(nameof(VoiceKitData.Cases), MemberType = typeof(VoiceKitData))]
    public async Task Voice_transcript_reaches_the_handler_with_the_language_and_the_reply_is_spoken_sentence_by_sentence(LanguageCode lang, string wire, string said, string reply)
    {
        var r = new Rig(wire);
        r.Loop.SetLanguagePreference(lang);   // the person's language setting (owner 2026-12-13: never detected from the words)
        r.Handler.Make = (_, l) => new TurnHandlerResult(reply, l);
        Assert.True(r.Loop.StartListening().Started);
        await r.Utterance(said);
        var call = Assert.Single(r.Handler.Calls);
        Assert.Equal(said, call.Text);
        Assert.Equal(lang, call.Language);
        Assert.Equal(2, r.Voice.Spoken.Count); // two sentences, not one block
        Assert.All(r.Voice.Spoken, s => Assert.Equal(lang, s.Language));
        Assert.Equal(reply.Replace("  ", " "), string.Join(" ", r.Voice.Spoken.Select(s => s.Text)));
        var outcome = Assert.Single(r.Outcomes);
        Assert.Equal(VoiceTurnStatus.Handled, outcome.Status);
        Assert.Equal(PresenceState.Idle, r.Loop.Presence);
        Assert.Contains(r.Mic.Tags, t => t == VAANI.Core.Language.VaaniLanguage.SttTag(lang));   // the setting's tag; never "auto" (was: "auto")
        Assert.DoesNotContain(r.Mic.Tags, t => t == "auto");
    }

    [Theory]
    [MemberData(nameof(VoiceKitData.Cases), MemberType = typeof(VoiceKitData))]
    public async Task Presence_goes_idle_listening_thinking_speaking_idle_and_visemes_are_forwarded(LanguageCode lang, string wire, string said, string reply)
    {
        var r = new Rig(wire);
        r.Handler.Make = (_, l) => new TurnHandlerResult(reply, l);
        r.Loop.StartListening();
        await r.Utterance(said);
        Assert.Equal(new[] { PresenceState.Listening, PresenceState.Thinking, PresenceState.Speaking, PresenceState.Idle }, r.Avatar.Presence);
        Assert.NotEmpty(r.Avatar.Visemes);
        Assert.True(r.Avatar.Envelopes > 0);
        Assert.True(r.Loop.SupportsVisemes);
    }

    [Fact]
    public async Task Without_a_viseme_capable_engine_the_avatar_gets_presence_only_and_the_reason_is_listed()
    {
        var mic = new FakeMic(); var avatar = new FakeAvatar(); var voice = new VoiceNoViseme(); var h = new VoiceKit.Handler();
        await using var loop = new VoiceConversationLoop(mic, mic, null, VoiceKit.Understanding("english", "yes"), voice, avatar, h.Delegate);
        Assert.False(loop.SupportsVisemes);
        Assert.Contains(loop.UnavailableReasons, x => x.Contains("mouth shapes"));
        var o = await loop.ProcessTranscriptAsync("what is the time now", requireWake: false);
        Assert.Equal(VoiceTurnStatus.Handled, o.Status);
        Assert.NotEmpty(voice.Spoken);
        Assert.Empty(avatar.Visemes);
        Assert.Contains(PresenceState.Speaking, avatar.Presence);
    }

    [Fact]
    public async Task Barge_in_stops_speech_and_halts_lip_sync_within_150_ms_of_fake_time()
    {
        var r = new Rig();
        r.Voice.SentenceDuration = TimeSpan.FromSeconds(10); // long reply; the fake clock is never advanced for it
        var events = new List<BargeInEvent>(); r.Loop.BargeIn += events.Add;
        r.Loop.StartListening();
        var turn = r.Loop.ProcessTranscriptAsync("tell me a long story please", requireWake: false);
        Assert.True(await VoiceKit.Until(() => r.Loop.IsSpeaking && r.Voice.Playing));
        var halts = r.Avatar.Halts;
        var stops = r.Voice.StopCalls;
        // the user starts talking: 20 ms blocks of loud audio
        for (var i = 0; i < 6 && r.Voice.StopCalls == stops; i++) { r.Mic.Emit(VoiceKit.Loud()); r.Clock.Advance(TimeSpan.FromMilliseconds(20)); }
        Assert.Equal(stops + 1, r.Voice.StopCalls);
        var e = Assert.Single(events);
        Assert.True(e.Latency <= TimeSpan.FromMilliseconds(150), $"latency {e.Latency.TotalMilliseconds} ms");
        Assert.Equal(e.Latency, r.Loop.LastBargeInLatency);
        Assert.True(r.Avatar.Halts > halts);
        Assert.False(r.Loop.IsSpeaking);
        Assert.True(r.Mic.IsRecording); // and she now listens
        await turn.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Stop_speech_while_speaking_goes_quiet_at_once_and_keeps_listening_armed()
    {
        var r = new Rig();
        r.Voice.SentenceDuration = TimeSpan.FromSeconds(10);
        r.Loop.StartListening();
        var turn = r.Loop.ProcessTranscriptAsync("tell me a long story please", requireWake: false);
        Assert.True(await VoiceKit.Until(() => r.Voice.Playing));
        r.Loop.StopSpeech();
        Assert.False(r.Loop.IsSpeaking);
        Assert.Equal(1, r.Voice.StopCalls);
        Assert.Equal(PresenceState.Idle, r.Loop.Presence);
        Assert.Equal(VoiceInputMode.HandsFree, r.Loop.Mode);
        await turn.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(r.Voice.Spoken); // the second sentence was never started
    }

    [Fact]
    public async Task Stop_all_stops_speech_listening_and_the_turn_and_later_turns_still_work()
    {
        var r = new Rig();
        r.Voice.SentenceDuration = TimeSpan.FromSeconds(10);
        r.Loop.StartListening();
        var turn = r.Loop.ProcessTranscriptAsync("tell me a long story please", requireWake: false);
        Assert.True(await VoiceKit.Until(() => r.Voice.Playing));
        r.Loop.StopAll();
        Assert.Equal(VoiceInputMode.Off, r.Loop.Mode);
        Assert.False(r.Loop.IsSpeaking);
        await turn.WaitAsync(TimeSpan.FromSeconds(5));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        var again = await r.Loop.ProcessTranscriptAsync("what is the time now", requireWake: false);
        Assert.Equal(VoiceTurnStatus.Handled, again.Status); // the cancelled turn token was not reused
    }

    [Fact]
    public async Task A_control_order_in_the_turn_result_stops_speech_or_everything()
    {
        var r = new Rig();
        r.Voice.SentenceDuration = TimeSpan.FromSeconds(10);
        r.Loop.StartListening();
        var first = r.Loop.ProcessTranscriptAsync("tell me a long story please", requireWake: false);
        Assert.True(await VoiceKit.Until(() => r.Voice.Playing));
        r.Handler.Make = (_, l) => new TurnHandlerResult(null, l, StopSpeech: true);
        var stop = await r.Loop.ProcessTranscriptAsync("be quiet now", requireWake: false);
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(VoiceTurnStatus.Handled, stop.Status);
        Assert.False(r.Loop.IsSpeaking);
        Assert.True(r.Voice.StopCalls >= 1);

        r.Handler.Make = (_, l) => new TurnHandlerResult(null, l, StopAll: true);
        await r.Loop.ProcessTranscriptAsync("stop everything", requireWake: false);
        Assert.Equal(VoiceInputMode.Off, r.Loop.Mode);
    }

    [Theory]
    [MemberData(nameof(VoiceKitData.Cases), MemberType = typeof(VoiceKitData))]
    public async Task Push_to_talk_needs_no_wake_word_and_no_live_blocks(LanguageCode lang, string wire, string said, string reply)
    {
        var mic = new FakeMic(); var clock = new ManualTimeProvider(); var voice = new FakeVoice(clock); var h = new VoiceKit.Handler();
        h.Make = (_, l) => new TurnHandlerResult(reply, l);
        // no frame source, no language service: only push-to-talk can work
        await using var loop = new VoiceConversationLoop(mic, null, null, null, voice, null, h.Delegate, null, clock);
        loop.SetLanguagePreference(lang);   // the person's language setting (owner 2026-12-13: never detected from the words)
        Assert.False(loop.StartListening(VoiceInputMode.HandsFree).Started);
        Assert.True(loop.StartListening(VoiceInputMode.PushToTalk).Started);
        var plain = said.Replace("Vaani, ", "").Replace("वाणी, ", "");
        mic.Say(plain);
        Assert.True(loop.PushToTalkDown());
        Assert.True(mic.IsRecording);
        var o = await loop.PushToTalkUpAsync();
        Assert.Equal(VoiceTurnStatus.Handled, o.Status);
        var call = Assert.Single(h.Calls);
        Assert.Equal(plain, call.Text);
        Assert.Equal(lang, call.Language); // the setting (was: detected from the words)
        Assert.Equal(2, voice.Spoken.Count);
    }

    [Fact]
    public async Task Push_to_talk_pressed_while_she_speaks_stops_her_first()
    {
        var r = new Rig();
        r.Voice.SentenceDuration = TimeSpan.FromSeconds(10);
        var events = new List<BargeInEvent>(); r.Loop.BargeIn += events.Add;
        var turn = r.Loop.ProcessTranscriptAsync("tell me a long story please", requireWake: false);
        Assert.True(await VoiceKit.Until(() => r.Voice.Playing));
        Assert.True(r.Loop.PushToTalkDown());
        Assert.False(r.Loop.IsSpeaking);
        Assert.Single(events);
        await turn.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [MemberData(nameof(VoiceKitData.Cases), MemberType = typeof(VoiceKitData))]
    public async Task Wake_word_gate_uses_language_understanding_not_keywords(LanguageCode lang, string wire, string said, string reply)
    {
        // addressed = no: the name is in the sentence but the model says it is not spoken TO her (reported speech): ignored
        var ignored = new Rig(wire, "no");
        ignored.Loop.StartListening();
        await ignored.Utterance(said);
        Assert.Empty(ignored.Handler.Calls);
        Assert.Equal(VoiceTurnStatus.NotAddressed, Assert.Single(ignored.Outcomes).Status);
        Assert.Empty(ignored.Voice.Spoken);

        // addressed = yes and the name was heard: acts
        var heard = new Rig(wire, "yes");
        heard.Loop.StartListening();
        await heard.Utterance(said);
        Assert.Single(heard.Handler.Calls);

        // addressed = yes but the name was NOT said: never wakes (the policy requires the name)
        var noName = new Rig(wire, "yes");
        noName.Loop.StartListening();
        await noName.Utterance("what is the time now");
        Assert.Empty(noName.Handler.Calls);
    }

    [Fact]
    public async Task A_follow_up_without_the_name_is_accepted_only_inside_the_follow_up_window()
    {
        var r = new Rig("english", "yes");
        r.Loop.StartListening();
        await r.Utterance("Vaani, what is the time now");
        Assert.Single(r.Handler.Calls);
        await r.Utterance("and what about tomorrow then"); // no name, right after she spoke
        Assert.Equal(2, r.Handler.Calls.Count);
        r.Clock.Advance(TimeSpan.FromSeconds(20));
        await r.Utterance("and the day after that one");
        Assert.Equal(2, r.Handler.Calls.Count);
        Assert.Equal(VoiceTurnStatus.NotAddressed, r.Outcomes.Last().Status);
    }

    [Fact]
    public async Task Hands_free_without_wake_understanding_is_refused_honestly()
    {
        var r = new Rig(withLanguage: false);
        var s = r.Loop.StartListening();
        Assert.False(s.Started);
        Assert.Contains("wake", s.Reason!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(r.Faults, f => f.Kind == VoiceFaultKind.WakeUnavailable);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Typed_only_when_every_engine_is_missing_with_plain_reasons()
    {
        var h = new VoiceKit.Handler();
        await using var loop = new VoiceConversationLoop(null, null, null, null, null, null, h.Delegate,
            new VoiceLoopOptions { MicUnavailableReason = "The Whisper speech model is not installed.", SpeechOutputUnavailableReason = "No voice is installed." });
        var faults = new List<VoiceFault>(); loop.Fault += faults.Add;
        Assert.True(loop.IsTypedOnly);
        Assert.False(loop.CanListen); Assert.False(loop.CanSpeak);
        Assert.Contains("The Whisper speech model is not installed.", loop.UnavailableReasons);
        Assert.Contains("No voice is installed.", loop.UnavailableReasons);
        var s = loop.StartListening();
        Assert.False(s.Started);
        Assert.False(loop.PushToTalkDown());
        Assert.Equal(2, faults.Count(f => f.Kind == VoiceFaultKind.MicUnavailable));
        // typing still works through the same turn path, captioned, nothing spoken
        var captions = new List<CaptionEvent>(); loop.Caption += captions.Add;
        var o = await loop.ProcessTranscriptAsync("what is the time now", requireWake: false);
        Assert.Equal(VoiceTurnStatus.Handled, o.Status);
        Assert.Contains(captions, c => c.Speaker == CaptionSpeaker.Vaani && c.IsFinal);
        Assert.Contains(faults, f => f.Kind == VoiceFaultKind.TtsUnavailable);
    }

    [Fact]
    public void Only_speech_missing_is_not_typed_only_but_is_listed()
    {
        var mic = new FakeMic(); var h = new VoiceKit.Handler();
        var loop = new VoiceConversationLoop(mic, mic, null, VoiceKit.Understanding("english", "yes"), null, null, h.Delegate);
        Assert.False(loop.IsTypedOnly);
        Assert.False(loop.CanSpeak);
        Assert.Contains(loop.UnavailableReasons, x => x.Contains("cannot speak"));
    }

    [Fact]
    public async Task Stt_failure_is_an_honest_fault_and_the_handler_is_not_called()
    {
        var r = new Rig();
        r.Mic.Script.Enqueue(new VoiceTranscription(false, "", 0, "whisper", "speech model not installed"));
        r.Loop.StartListening();
        VoiceKit.Feed(r.Mic, r.Clock, true, 200);
        VoiceKit.Feed(r.Mic, r.Clock, false, 760);
        await r.Loop.WaitForIdleAsync();
        Assert.Empty(r.Handler.Calls);
        var f = Assert.Single(r.Faults);
        Assert.Equal(VoiceFaultKind.SttFailed, f.Kind);
        Assert.Contains("speech model not installed", f.PlainReason);
        Assert.Equal(VoiceTurnStatus.SttFailed, Assert.Single(r.Outcomes).Status);
        Assert.Equal(PresenceState.Idle, r.Loop.Presence);
    }

    [Fact]
    public async Task Mic_that_cannot_start_is_reported()
    {
        var r = new Rig();
        r.Mic.StartOk = false;
        r.Loop.StartListening();
        VoiceKit.Feed(r.Mic, r.Clock, true, 200);
        Assert.Contains(r.Faults, f => f.Kind == VoiceFaultKind.MicStartFailed && f.PlainReason.Contains("device busy"));
        Assert.False(r.Mic.IsRecording);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_handler_that_throws_is_an_honest_fault_not_a_crash()
    {
        var r = new Rig();
        r.Handler.Make = (_, _) => throw new InvalidOperationException("brain offline");
        r.Loop.StartListening();
        await r.Utterance("Vaani, what is the time now");
        Assert.Contains(r.Faults, f => f.Kind == VoiceFaultKind.TurnFailed && f.PlainReason.Contains("brain offline"));
        Assert.Equal(VoiceTurnStatus.TurnFailed, Assert.Single(r.Outcomes).Status);
        Assert.Equal(PresenceState.Idle, r.Loop.Presence);
    }

    [Fact]
    public async Task A_speech_engine_that_fails_is_reported_and_the_whole_reply_is_still_captioned()
    {
        var r = new Rig();
        r.Voice.Ok = false;
        var o = await r.Loop.ProcessTranscriptAsync("what is the time now", requireWake: false);
        Assert.Contains(r.Faults, f => f.Kind == VoiceFaultKind.TtsFailed);
        Assert.Equal("Okay, done. Anything else?", r.Captions.Last(c => c.Speaker == CaptionSpeaker.Vaani).Text);
        Assert.True(r.Captions.Last(c => c.Speaker == CaptionSpeaker.Vaani).IsFinal);
        Assert.Equal(VoiceTurnStatus.Handled, o.Status);
    }

    [Theory]
    [MemberData(nameof(VoiceKitData.Cases), MemberType = typeof(VoiceKitData))]
    public async Task Live_captions_partial_and_final_with_language(LanguageCode lang, string wire, string said, string reply)
    {
        var r = new Rig(wire);
        r.Loop.SetLanguagePreference(lang);   // the person's language setting (owner 2026-12-13: never detected from the words)
        r.Handler.Make = (_, l) => new TurnHandlerResult(reply, l);
        r.Loop.StartListening();
        r.Mic.EmitPartial(said.Split(' ')[0]);
        await r.Utterance(said);
        var user = r.Captions.Where(c => c.Speaker == CaptionSpeaker.User).ToList();
        Assert.Contains(user, c => !c.IsFinal);
        var userFinal = Assert.Single(user, c => c.IsFinal);
        Assert.Equal(said, userFinal.Text);
        Assert.Equal(lang, userFinal.Language);
        var vaani = r.Captions.Where(c => c.Speaker == CaptionSpeaker.Vaani).ToList();
        Assert.Equal(3, vaani.Count); // sentence 1 (partial), sentences 1+2 (partial), final
        Assert.False(vaani[0].IsFinal);
        Assert.True(vaani[^1].IsFinal);
        Assert.All(vaani, c => Assert.Equal(lang, c.Language));
        Assert.Equal(string.Join(" ", r.Voice.Spoken.Select(s => s.Text)), vaani[^1].Text);
    }

    [Fact]
    public async Task A_streamed_reply_is_spoken_as_each_sentence_completes()
    {
        var r = new Rig();
        static async IAsyncEnumerable<string> Pieces()
        {
            foreach (var p in new[] { "Hello the", "re friend. How are", " you doing today? I am", " here to help." })
            { await Task.Yield(); yield return p; }
        }
        r.Handler.Make = (_, l) => new TurnHandlerResult(null, l, Pieces());
        var o = await r.Loop.ProcessTranscriptAsync("say hello to me", requireWake: false);
        Assert.Equal(new[] { "Hello there friend.", "How are you doing today?", "I am here to help." }, r.Voice.Spoken.Select(s => s.Text));
        Assert.Equal("Hello there friend. How are you doing today? I am here to help.", o.Reply);
    }

    [Fact]
    public async Task The_language_chip_wins_and_goes_to_the_handler_and_the_stt()
    {
        var r = new Rig("english", "yes");
        r.Loop.SetLanguagePreference(LanguageCode.Hindi);
        var changed = new List<LanguageCode>(); r.Loop.LanguageChanged += changed.Add;
        await r.Loop.ProcessTranscriptAsync("what is the time now", requireWake: false);
        Assert.Equal(LanguageCode.Hindi, Assert.Single(r.Handler.Calls).Language);
        r.Loop.StartListening();
        await r.Utterance("Vaani, what is the time now");
        Assert.Contains("hi", r.Mic.Tags);
        r.Loop.SetLanguagePreference(LanguageCode.Hinglish);
        Assert.Equal(new[] { LanguageCode.Hinglish }, changed);
    }

    [Fact]
    public async Task Noise_shorter_than_the_start_time_does_not_trigger_recording()
    {
        var r = new Rig();
        r.Loop.StartListening();
        r.Mic.Emit(VoiceKit.Loud(20)); r.Clock.Advance(TimeSpan.FromMilliseconds(20));
        r.Mic.Emit(VoiceKit.Quiet(20)); r.Clock.Advance(TimeSpan.FromMilliseconds(20));
        r.Mic.Emit(VoiceKit.Loud(20));
        Assert.Equal(0, r.Mic.Starts);
        await Task.CompletedTask;
    }

    [Fact]
    public void Energy_vad_separates_loud_from_quiet_and_never_throws()
    {
        var v = new EnergyVoiceActivity();
        Assert.True(v.IsSpeech(VoiceKit.Loud()));
        Assert.False(v.IsSpeech(VoiceKit.Quiet()));
        Assert.False(v.IsSpeech(Array.Empty<short>()));
        Assert.Equal(EnergyVoiceActivity.DefaultThreshold, new EnergyVoiceActivity(double.NaN).Threshold);
    }
}

public static class VoiceKitData
{
    public static IEnumerable<object[]> Cases => VoiceKit.Cases.Select(c => new object[] { c.Lang, c.Wire, c.Said, c.Reply });
}
