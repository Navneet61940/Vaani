// The voice loop with a live (streaming) speech-to-text engine: the utterance is streamed while it is spoken (pre-roll first), partial text becomes
// the live caption, the final text replaces the whole-utterance call, the stream is paused while Vaani speaks, and an inactive engine (Whisper)
// leaves the loop exactly as before. Also the whole chain with the REAL voicemic client against the fake sidecar. Fake mic, manual clock.
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.Wave5Voice;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Native.Stt.VoiceMic;

internal sealed class FakeStreamingStt : IStreamingSpeechToText
{
    public bool Active = true;
    public bool IsStreamingActive => Active;
    public readonly List<FakeUtterance> Begun = new();
    public int Prewarms;
    public string FinalText = "Vaani, open notepad";
    public void Prewarm() => Prewarms++;
    public StreamingSttMetrics? LastMetrics => null;
    public IStreamingUtterance BeginUtterance(string languageTag) { var u = new FakeUtterance(this, languageTag); lock (Begun) Begun.Add(u); return u; }

    internal sealed class FakeUtterance : IStreamingUtterance
    {
        private readonly FakeStreamingStt _o;
        public FakeUtterance(FakeStreamingStt o, string tag) { _o = o; Tag = tag; }
        public string Tag;
        public readonly List<string> Log = new();
        public long Samples; public bool Finished, Disposed;
        public event Action<string>? Partial;
        public void Feed(short[] pcm) { lock (Log) { Samples += pcm.Length; if (Log.Count == 0 || Log[^1] != "feed") Log.Add("feed"); } }
        public void Pause() { lock (Log) Log.Add("pause"); }
        public void Resume() { lock (Log) Log.Add("resume"); }
        public void RaisePartial(string t) => Partial?.Invoke(t);
        public Task<VoiceTranscription> FinishAsync(CancellationToken ct)
        {
            Finished = true;
            return Task.FromResult(new VoiceTranscription(true, _o.FinalText, 0.70, "voicemic:shruti.cact;lang=auto", null));
        }
        public StreamingSttMetrics? Metrics => new(Samples / 16000.0, 300, 120, 45, 60, 110, 180, "hi", 2, 1, 11.0);
        public void Dispose() => Disposed = true;
    }
}

public class VoiceMicLoopTests
{
    private sealed class Rig
    {
        public readonly ManualTimeProvider Clock = new();
        public readonly LiveFakeMic Mic = new();
        public readonly W5Voice Voice;
        public readonly W5Nlu Nlu = new();
        public readonly FakeStreamingStt Live = new();
        public readonly VoiceConversationLoop Loop;
        public readonly List<CaptionEvent> Captions = new();
        public readonly List<string> Handled = new();
        public readonly List<double?> Confidences = new();
        public Rig()
        {
            Voice = new W5Voice(Clock);
            Loop = new VoiceConversationLoop(Mic, Mic, null, Nlu.Service, Voice, null, (t, l, ct) =>
            {
                lock (Handled) { Handled.Add(t); Confidences.Add(VoiceTurnContext.Current?.SttConfidence); }
                return Task.FromResult(new TurnHandlerResult("Okay. Done.", l));
            }, null, Clock) { Streaming = Live };
            Loop.Caption += c => { lock (Captions) Captions.Add(c); };
        }
    }

    [Fact]
    public async Task The_utterance_is_streamed_with_its_pre_roll_and_the_final_text_replaces_the_whole_utterance_call()
    {
        var r = new Rig();
        Assert.True(r.Loop.StartListening().Started);
        Assert.Equal(1, r.Live.Prewarms);                  // the sidecar starts when listening starts
        W5Kit.Feed(r.Mic, r.Clock, 0, 400);
        W5Kit.Feed(r.Mic, r.Clock, 8000, 200);
        var u = Assert.Single(r.Live.Begun);
        u.RaisePartial("Vaani, open");                       // live words while the user still speaks
        W5Kit.Feed(r.Mic, r.Clock, 0, 760);
        await r.Loop.WaitForIdleAsync();
        Assert.True(u.Finished); Assert.True(u.Disposed);
        Assert.Empty(r.Mic.Wavs);                           // no second (whole-utterance) transcription
        Assert.Equal(58 * 320, u.Samples);                  // pre-roll + speech + trailing silence, the same audio Whisper would get
        Assert.Equal(new[] { "Vaani, open notepad" }, r.Handled);
        Assert.Equal(0.70, Assert.Single(r.Confidences));   // the fixed voicemic confidence reaches the turn
        lock (r.Captions)
        {
            Assert.Contains(r.Captions, c => !c.IsFinal && c.Text == "Vaani, open" && c.Speaker == CaptionSpeaker.User);
            Assert.Contains(r.Captions, c => !c.IsFinal && c.Text == "" && c.Speaker == CaptionSpeaker.User);   // the tentative line is cleared
            var partialAt = r.Captions.FindIndex(c => c.Text == "Vaani, open");
            var finalAt = r.Captions.FindIndex(c => c.IsFinal && c.Speaker == CaptionSpeaker.User);
            Assert.True(partialAt >= 0 && finalAt > partialAt);
        }
    }

    [Fact]
    public async Task An_inactive_live_engine_leaves_the_whisper_path_unchanged()
    {
        var r = new Rig();
        r.Live.Active = false;
        r.Mic.Say("Vaani, what time is it");
        r.Loop.StartListening();
        Assert.Equal(0, r.Live.Prewarms);
        Assert.False(r.Loop.SupportsPartialCaptions);
        W5Kit.Feed(r.Mic, r.Clock, 8000, 200);
        W5Kit.Feed(r.Mic, r.Clock, 0, 760);
        await r.Loop.WaitForIdleAsync();
        Assert.Empty(r.Live.Begun);
        Assert.Single(r.Mic.Wavs);
        Assert.Equal(new[] { "Vaani, what time is it" }, r.Handled);
        Assert.DoesNotContain(r.Captions, c => !c.IsFinal && c.Speaker == CaptionSpeaker.User);
    }

    [Fact]
    public async Task Stopping_listening_mid_utterance_drops_the_stream_without_a_turn()
    {
        var r = new Rig();
        r.Loop.StartListening();
        W5Kit.Feed(r.Mic, r.Clock, 8000, 200);
        var u = Assert.Single(r.Live.Begun);
        r.Loop.StopListening();
        await r.Loop.WaitForIdleAsync();
        Assert.True(u.Disposed); Assert.False(u.Finished);
        Assert.Empty(r.Handled);
    }

    [Fact]
    public async Task While_Vaani_speaks_an_open_stream_is_paused_and_resumed_after()
    {
        var r = new Rig();
        r.Voice.SentenceDuration = TimeSpan.FromMilliseconds(400);
        r.Loop.StartListening();
        // a turn whose reply is being spoken while a new utterance is open
        var turn = r.Loop.ProcessTranscriptAsync("Vaani, tell me a joke", requireWake: false);
        W5Kit.Feed(r.Mic, r.Clock, 8000, 200);   // barge-in: the speech stops first, so the new stream is NOT paused
        var u = Assert.Single(r.Live.Begun);
        lock (u.Log) Assert.DoesNotContain("pause", u.Log);
        for (var i = 0; i < 40 && !turn.IsCompleted; i++) { r.Clock.Advance(TimeSpan.FromMilliseconds(500)); await Task.Delay(20); }   // the fake clock is stepped until the turn ends (no race with the speech start)
        await turn.WaitAsync(TimeSpan.FromSeconds(20));
        // now Vaani starts a reply while the stream is open: it is paused for the reply and resumed afterwards
        var second = r.Loop.ProcessTranscriptAsync("Vaani, and another", requireWake: false);
        await W5Kit.Until(() => r.Voice.Playing);
        for (var i = 0; i < 10 && !second.IsCompleted; i++) { r.Clock.Advance(TimeSpan.FromMilliseconds(500)); await Task.Delay(20); }
        await second.WaitAsync(TimeSpan.FromSeconds(20));
        lock (u.Log)
        {
            var p = u.Log.IndexOf("pause"); var q = u.Log.LastIndexOf("resume");
            Assert.True(p >= 0, string.Join(",", u.Log)); Assert.True(q > p, string.Join(",", u.Log));
        }
        r.Loop.StopListening();
    }

    [Fact]
    public async Task The_real_voicemic_client_drives_a_spoken_turn_end_to_end_against_the_fake_sidecar()
    {
        await using var rig = new VoiceMicRig();
        rig.Settings["stt.engine"] = "voicemic";
        rig.Server.PartialEveryBytes = 6400;
        var whisperUsed = 0;
        var sel = new SttEngineSelector(k => rig.Settings.TryGetValue(k, out var v) ? v : null, new CountingWhisper(() => whisperUsed++), rig.Transcriber);
        var clock = new ManualTimeProvider();
        var mic = new LiveFakeMic();
        var nlu = new W5Nlu();
        var handled = new List<(string Text, double? Conf)>();
        var captions = new List<CaptionEvent>();
        await using var loop = new VoiceConversationLoop(mic, mic, null, nlu.Service, null, null, (t, l, ct) =>
        {
            lock (handled) handled.Add((t, VoiceTurnContext.Current?.SttConfidence));
            return Task.FromResult(new TurnHandlerResult(null, l));
        }, null, clock) { Streaming = sel };
        loop.Caption += c => { lock (captions) captions.Add(c); };
        Assert.True(loop.StartListening().Started);
        W5Kit.Feed(mic, clock, 0, 300);
        W5Kit.Feed(mic, clock, 8000, 400);
        Assert.True(await VoiceMicClientTests.Until(() => { lock (captions) return captions.Any(c => !c.IsFinal && c.Text.StartsWith("partial", StringComparison.Ordinal)); }));
        W5Kit.Feed(mic, clock, 0, 760);
        await loop.WaitForIdleAsync();
        lock (handled) Assert.Equal(("Hi Vaani open notepad", (double?)0.70), Assert.Single(handled));
        Assert.Equal(0, whisperUsed);
        Assert.Empty(mic.Wavs);
        Assert.Equal("txt:stop", rig.Server.Received.Last());
        loop.StopListening();
    }

    private sealed class CountingWhisper(Action onCall) : VAANI.Native.Mic.IWavTranscriber
    {
        public Task<VoiceTranscription> TranscribeWavAsync(byte[] wav, string tag, string engine, CancellationToken ct)
        { onCall(); return Task.FromResult(new VoiceTranscription(true, "whisper", 0.9, "whisper.net", null)); }
    }
}
