using VAANI.Core.Models;
using VAANI.Wiring.Voice;
using Xunit;
namespace VAANI.Tests.VoiceHonesty.Loop;

/// <summary>Owner 2026-12-19: a turn that takes long is never silent: one short line after 2.5 s, "still working" every few seconds, in the turn's language; a quick turn hears nothing extra.</summary>
public class WorkingAckTests
{
    [Theory]
    [InlineData(LanguageCode.English, "english", "One moment.", "Still working on it.")]
    [InlineData(LanguageCode.Hinglish, "hinglish", "Ek minute.", "Abhi kaam chal raha hai.")]
    [InlineData(LanguageCode.Hindi, "hindi", "एक मिनट।", "अभी काम चल रहा है।")]
    public async Task A_slow_turn_says_one_short_line_then_still_working_in_its_own_language(LanguageCode lang, string wire, string first, string still)
    {
        var r = new LoopRig(new VoiceLoopOptions { RequireWakeWord = false, StillWorkingEveryMs = 5000 }, wire);
        r.Loop.SetLanguagePreference(lang);                                      // the reply language is the SETTING, not what the words look like
        Assert.True(r.Channel.StartListening());
        using var gate = new ManualResetEventSlim(false);
        r.Make = (t, l) => { gate.Wait(TimeSpan.FromSeconds(20)); return new TurnHandlerResult("Okay, done.", l); };
        var said = wire switch { "hindi" => "अभी क्या समय हुआ है", "hinglish" => "abhi kya time hua hai", _ => "what time is it" };
        var turn = Task.Run(() => r.Utterance(said));
        Assert.True(await UntilAsync(() => r.Calls.Count == 1, r), "the turn never started");
        Assert.DoesNotContain(r.Voice.Spoken, s => s == first);                 // not before 2.5 s
        r.Clock.Advance(TimeSpan.FromMilliseconds(2600));
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Contains(first), r), "no first line after 2.5 s; spoken=[" + string.Join("|", r.Voice.Spoken) + "] faults=" + r.LoopFaults.Count);
        r.Clock.Advance(TimeSpan.FromMilliseconds(5100));
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Contains(still), r), "no still-working line");
        gate.Set();
        await turn;
        Assert.True(await UntilAsync(() => r.Voice.Spoken.Contains("Okay, done."), r));
        Assert.Equal("Okay, done.", r.Voice.Spoken[^1]);                          // the real answer comes last, after the lines
    }

    [Fact]
    public async Task A_quick_turn_hears_no_extra_line()
    {
        var r = new LoopRig(new VoiceLoopOptions { RequireWakeWord = false });
        Assert.True(r.Channel.StartListening());
        await r.Utterance("what time is it");
        r.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(new[] { "Okay, done." }, r.Voice.Spoken.ToArray());
    }

    private static async Task<bool> UntilAsync(Func<bool> cond, LoopRig r, int ms = 4000)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end) { lock (r.Voice.Spoken) { if (cond()) return true; } await Task.Delay(10); }
        return cond();
    }
}
