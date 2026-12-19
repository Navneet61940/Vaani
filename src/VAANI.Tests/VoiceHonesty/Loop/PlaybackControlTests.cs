using VAANI.Core.Models;
using VAANI.Wiring.Voice;
using Xunit;
namespace VAANI.Tests.VoiceHonesty.Loop;

/// <summary>Owner 2026-12-19: the person can interrupt her at any time, pause her, and say "continue" / "speak now": she goes on from the sentence she was in. Voice only, no model call.</summary>
public class PlaybackControlTests
{
    private const string Lesson = "Rivers start in the mountains. They run to the sea. Many cities grow on their banks. Farmers use the water.";

    private static LoopRig Rig(Func<string, LanguageCode, TurnHandlerResult> make)
    {
        var r = new LoopRig(new VoiceLoopOptions { RequireWakeWord = false, WorkingAcks = false, EchoSuppression = false });
        r.Voice.SentenceDuration = TimeSpan.FromSeconds(5);
        r.Make = make;
        Assert.True(r.Channel.StartListening());
        return r;
    }

    private static async Task<bool> UntilAsync(Func<bool> c, int ms = 4000) { var end = Environment.TickCount64 + ms; while (Environment.TickCount64 < end) { if (c()) return true; await Task.Delay(10); } return c(); }

    [Fact]
    public async Task Pause_keeps_her_quiet_and_continue_goes_on_from_the_sentence_she_was_in_without_the_model()
    {
        var r = Rig((t, l) => t.Contains("lesson") ? new TurnHandlerResult(Lesson, l) : new TurnHandlerResult("MODEL SHOULD NOT RUN for " + t, l));
        _ = Task.Run(() => r.Utterance("teach me the lesson"));
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Count >= 1));                          // first sentence is in her mouth (5 s long, fake clock)
        var calls = r.Calls.Count;
        await Task.Run(() => r.Utterance("pause"));
        Assert.Equal(calls, r.Calls.Count);                                                     // "pause" never reached the model
        Assert.True(r.Voice.StopCalls >= 1);
        var spokenBefore = r.Voice.Spoken.Count;
        _ = Task.Run(() => r.Utterance("ok Vaani speak now"));      // she speaks the rest (5 s of fake time): not waited for
        Assert.Equal(calls, r.Calls.Count);                                                     // neither did "speak now"
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Count > spokenBefore));
        Assert.Contains("Rivers start in the mountains.", string.Join(" ", r.Voice.Spoken.Skip(spokenBefore)));   // the interrupted sentence starts again, nothing lost
    }

    [Fact]
    public async Task A_question_in_between_is_answered_and_continue_still_resumes_the_lesson()
    {
        var r = Rig((t, l) => t.Contains("lesson") ? new TurnHandlerResult(Lesson, l) : new TurnHandlerResult("Because snow melts.", l));
        _ = Task.Run(() => r.Utterance("teach me the lesson"));
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Count >= 1));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        await Task.Run(() => r.Utterance("why do rivers start in mountains"));                  // talks over her: she stops, answers
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Contains("Because snow melts.")));
        var n = r.Voice.Spoken.Count;
        await Task.Run(() => r.Utterance("continue"));
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Count > n));
        Assert.Contains("Rivers start in the mountains.", string.Join(" ", r.Voice.Spoken.Skip(n)));
    }

    [Fact]
    public async Task Nothing_to_continue_means_the_word_is_an_ordinary_sentence()
    {
        var r = Rig((t, l) => new TurnHandlerResult("Okay: " + t, l)); r.Voice.SentenceDuration = TimeSpan.Zero;
        await Task.Run(() => r.Utterance("continue"));
        Assert.Single(r.Calls);                                                                 // no interrupted speech: it goes to the engine like any sentence (Live Mode's "next part")
    }

    [Fact]
    public async Task A_finished_reply_leaves_nothing_to_continue()
    {
        var r = Rig((t, l) => new TurnHandlerResult("Short answer.", l));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        await Task.Run(() => r.Utterance("tell me something"));
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Contains("Short answer.")));
        var calls = r.Calls.Count;
        await Task.Run(() => r.Utterance("speak now"));
        Assert.Equal(calls + 1, r.Calls.Count);                                                 // nothing was interrupted: not a resume
    }

    [Fact]
    public async Task Talking_over_Live_Mode_speech_stops_it_and_pause_then_speak_now_goes_on_from_its_sentence()
    {
        var r = Rig((t, l) => new TurnHandlerResult("MODEL SHOULD NOT RUN for " + t, l));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        r.Loop.NoteExternalSpeech(Lesson);                                                       // Live Mode is explaining (it speaks on its own, outside the loop)
        var stops = r.Voice.StopCalls;
        await Task.Run(() => r.Utterance("pause"));
        Assert.True(r.Voice.StopCalls > stops);                                                  // the voice was stopped, although the loop itself was not the speaker
        Assert.Empty(r.Calls);
        await Task.Run(() => r.Utterance("speak now"));
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Count >= 1));
        Assert.StartsWith("Rivers start in the mountains.", r.Voice.Spoken[0]);                   // the part she was in (the first sentence: no time had passed)
        Assert.Empty(r.Calls);
    }

    [Theory]
    [InlineData("Pause. Pause.")] [InlineData("pause")] [InlineData("Okay Vaani, pause.")] [InlineData("wait")] [InlineData("hold on")] [InlineData("just a second")]
    public async Task The_speech_engine_often_writes_a_short_command_twice_it_is_still_one_pause(string said)
    {
        var r = Rig((t, l) => new TurnHandlerResult("MODEL SHOULD NOT RUN for " + t, l));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        r.Loop.NoteExternalSpeech(Lesson);
        await Task.Run(() => r.Utterance(said));
        Assert.Empty(r.Calls);
    }

    [Theory]
    [InlineData("Okay Vaani, speak now.")] [InlineData("Speak. Speak.")] [InlineData("continue")] [InlineData("go on")] [InlineData("carry on")] [InlineData("you can speak now")]
    public async Task The_resume_words_continue_the_interrupted_lesson(string said)
    {
        var r = Rig((t, l) => new TurnHandlerResult("MODEL SHOULD NOT RUN for " + t, l));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        r.Loop.NoteExternalSpeech(Lesson);
        await Task.Run(() => r.Utterance("pause"));
        await Task.Run(() => r.Utterance(said));
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Count >= 1));
        Assert.Empty(r.Calls);
    }

    [Theory]
    [InlineData("pause the music please")] [InlineData("wait for the bus to come")] [InlineData("continue the report on rivers")] [InlineData("speak to the manager")]
    public async Task A_longer_sentence_that_only_starts_with_such_a_word_is_not_a_playback_command(string said)
    {
        var r = Rig((t, l) => new TurnHandlerResult("Okay.", l));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        r.Loop.NoteExternalSpeech(Lesson);
        await Task.Run(() => r.Utterance(said));
        Assert.Single(r.Calls);
    }

    [Fact]
    public async Task Her_name_written_in_Devanagari_inside_an_English_sentence_is_not_noise()
    {
        var r = Rig((t, l) => new TurnHandlerResult("Okay.", l));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        await Task.Run(() => r.Utterance("\u0935\u093e\u0923\u0940, start live mode"));
        Assert.Single(r.Calls);
    }

    [Theory]
    [InlineData("Go back.")] [InlineData("Next.")] [InlineData("Explain again.")] [InlineData("Okay Vaani, previous page")]
    public async Task A_short_navigation_command_over_her_speech_is_not_judged_as_her_echo(string said)
    {
        var r = Rig((t, l) => new TurnHandlerResult("Okay.", l));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        r.Loop.NoteExternalSpeech(Lesson);
        await Task.Run(() => r.Utterance(said));
        Assert.Single(r.Calls);
    }

    [Theory]
    [InlineData("\u090f\u0915 \u092e\u093f\u0928\u091f")] [InlineData("ek minute")] [InlineData("1 minute, \u0930\u0941\u0915\u094b.")] [InlineData("1 minute")] [InlineData("pause karo")] [InlineData("\u0925\u094b\u095c\u093e \u0930\u0941\u0915\u094b")]
    public async Task Hindi_and_Hinglish_pause_words_pause(string said)
    {
        var r = Rig((t, l) => new TurnHandlerResult("MODEL SHOULD NOT RUN for " + t, l));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        r.Loop.NoteExternalSpeech(Lesson);
        await Task.Run(() => r.Utterance(said));
        Assert.Empty(r.Calls);
    }

    [Theory]
    [InlineData("\u0935\u093e\u0923\u0940, abolo.")] [InlineData("ab bolo")] [InlineData("\u0905\u092c \u092c\u094b\u0932\u094b")] [InlineData("aage bolo")] [InlineData("\u0906\u0917\u0947 \u092c\u094b\u0932\u094b")]
    public async Task Hindi_and_Hinglish_resume_words_continue(string said)
    {
        var r = Rig((t, l) => new TurnHandlerResult("MODEL SHOULD NOT RUN for " + t, l));
        r.Voice.SentenceDuration = TimeSpan.Zero;
        r.Loop.NoteExternalSpeech(Lesson);
        await Task.Run(() => r.Utterance("pause"));
        await Task.Run(() => r.Utterance(said));
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Count >= 1));
        Assert.Empty(r.Calls);
    }
}
