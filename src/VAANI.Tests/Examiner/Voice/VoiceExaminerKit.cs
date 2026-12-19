// EXAMINER kit for the voice-loop checks (Area 6). Fake microphone / speaker / clock only (the existing W4Ac and W5 fakes); no device, no network.
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.Wiring.Voice;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Examiner.Voice;

/// <summary>A VoiceConversationLoop over the legacy FakeMic (StartRecording path), a FakeVoice and a manual clock, with every event recorded.</summary>
internal sealed class ExLoop : IAsyncDisposable
{
    public readonly ManualTimeProvider Clock = new();
    public readonly FakeMic Mic = new();
    public readonly FakeVoice Voice;
    public readonly FakeAvatar Avatar = new();
    public readonly VoiceKit.Handler Handler = new();
    public readonly VoiceConversationLoop Loop;
    public readonly List<VoiceFault> Faults = new();
    public readonly List<VoiceTurnOutcome> Outcomes = new();
    public readonly List<BargeInEvent> BargeIns = new();

    public ExLoop(string wire = "english", string addressed = "yes", VoiceLoopOptions? options = null, double confidence = 0.95)
    {
        Voice = new FakeVoice(Clock);
        Loop = new VoiceConversationLoop(Mic, Mic, null, VoiceKit.Understanding(wire, addressed, confidence), Voice, Avatar, Handler.Delegate, options, Clock);
        Loop.Fault += Faults.Add;
        Loop.TurnFinished += Outcomes.Add;
        Loop.BargeIn += BargeIns.Add;
    }

    /// <summary>Feeds one block of the given amplitude and advances the fake clock by the block length.</summary>
    public void Block(short amplitude, int ms = 20)
    {
        Mic.Emit(Enumerable.Repeat(amplitude, 16 * ms).ToArray());
        Clock.Advance(TimeSpan.FromMilliseconds(ms));
    }

    public void Blocks(short amplitude, int totalMs, int step = 20) { for (var t = 0; t < totalMs; t += step) Block(amplitude, step); }

    /// <summary>Starts a long spoken reply (the fake clock is never advanced for it) and waits until she is speaking.</summary>
    public async Task<Task<VoiceTurnOutcome>> StartLongReplyAsync(string said = "Vaani, tell me a long story please")
    {
        Voice.SentenceDuration = TimeSpan.FromHours(1);
        var turn = Loop.ProcessTranscriptAsync(said, requireWake: true);
        Assert.True(await VoiceKit.Until(() => Loop.IsSpeaking && Voice.Playing), "she never started speaking");
        return turn;
    }

    public async ValueTask DisposeAsync() => await Loop.DisposeAsync();
}

internal static class VoiceLangs
{
    /// <summary>Per language: wire name, a sentence WITH the name, a follow-up WITHOUT the name, the stop phrase without the name.</summary>
    public static (LanguageCode Code, string Wire, string WithName, string FollowUp, string StopPhrase) For(LanguageCode c) => c switch
    {
        LanguageCode.Hindi => (c, "hindi", "वाणी, अभी समय क्या है", "और कल का मौसम कैसा रहेगा", "रुको"),
        LanguageCode.Hinglish => (c, "hinglish", "Vaani, abhi time kya hai", "aur kal ka mausam kaisa rahega", "ruko"),
        _ => (LanguageCode.English, "english", "Vaani, what is the time now", "and what about the weather tomorrow", "stop"),
    };
}
