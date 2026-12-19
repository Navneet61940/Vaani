// A4b: EarsService.UnderstandAsync with scripted model delegates (no network, no GPU). Ported from the earlier prototype tests/unit/voice-understand.test.mjs
// (stop all in three languages, reported speech, cancel_one target, answer_pending, think tags, degraded mode, timeout) and the
// service-level parts of voice-stop-all-integration.test.mjs / screen-voice-integration.test.mjs.
using System.Diagnostics;
using VAANI.Brain.Ears;
using Xunit;

namespace VAANI.Tests.BrainEars;

public class A4bEarsServiceTests
{
    private static readonly RunningTask[] Run2 = { new("msn_a1", "top 5 news"), new("msn_b2", "HR website") };

    private static Func<EarsRequest, CancellationToken, Task<string>> Scripted(string answer) => (_, _) => Task.FromResult(answer);

    private static EarsInput In(string text, EarsVia via = EarsVia.Unknown, bool expl = false, bool speaking = false, RunningTask[]? running = null, string? pending = null, string? language = null)
        => new()
        {
            Text = text,
            Via = via,
            Explicit = expl,
            Speaking = speaking,
            Running = running ?? Array.Empty<RunningTask>(),
            Pending = pending,
            Recent = Array.Empty<RecentLine>(),
            Language = language,
        };

    private const string StopAllJson = "{\"addressed\":\"yes\",\"act\":\"stop_all\",\"target\":null,\"confidence\":0.94,\"reason\":\"x\"}";

    [Theory]
    [InlineData("stop all the tasks")]
    [InlineData("sab kaam band kar do yaar")]
    [InlineData("रुको, सब रोक दो")]
    public async Task Valid_model_answer_is_by_model_in_all_three_languages(string s)
    {
        var u = await new EarsService(Scripted(StopAllJson)).UnderstandAsync(In(s, EarsVia.Wake, running: Run2));
        Assert.Equal("model", u.By);
        Assert.Null(u.Error);
        Assert.NotNull(u.Packet);
        Assert.Equal(EarsAct.StopAll, u.Packet!.Act);
        Assert.Equal("model", u.Packet.By);
        Assert.Equal(EarsDecisionKind.ControlStopAll, EarsPolicy.Decide(u.Packet, u.Context).Do);
        Assert.True(u.Ms >= 0);
    }

    [Fact]
    public async Task The_request_passed_to_the_model_is_the_ears_prompt()
    {
        EarsRequest? seen = null;
        var svc = new EarsService((r, _) => { seen = r; return Task.FromResult(StopAllJson); });
        await svc.UnderstandAsync(In("सब काम बंद करो", running: Run2));
        Assert.NotNull(seen);
        Assert.Same(EarsPrompt.System, seen!.System);
        Assert.Equal(110, seen.MaxTokens);
        Assert.Contains("Sentence: \"सब काम बंद करो\"", seen.Prompt);
        Assert.Contains("msn_a1", seen.Prompt);
    }

    [Fact]
    public async Task Think_tags_and_fences_around_the_answer_are_accepted()
    {
        var raw = "<think>he wants everything to end</think>```json\n" + StopAllJson + "\n```";
        var u = await new EarsService(Scripted(raw)).UnderstandAsync(In("stop all tasks", running: Run2));
        Assert.Equal("model", u.By);
        Assert.Equal(EarsAct.StopAll, u.Packet!.Act);
    }

    [Fact]
    public async Task Reported_speech_answer_from_the_model_is_dropped_by_policy()
    {
        var u = await new EarsService(Scripted("{\"addressed\":\"no\",\"act\":\"not_for_me\",\"target\":null,\"confidence\":0.9,\"reason\":\"reported\"}"))
            .UnderstandAsync(In("I told him to stop all tasks at the office", EarsVia.FollowUp, running: Run2));
        Assert.Equal("model", u.By);
        Assert.Equal(EarsDecisionKind.Drop, EarsPolicy.Decide(u.Packet, u.Context).Do);
    }

    [Fact]
    public async Task Cancel_one_target_must_be_a_running_task()
    {
        var ok = await new EarsService(Scripted("{\"addressed\":\"yes\",\"act\":\"cancel_one\",\"target\":\"msn_a1\",\"confidence\":0.9,\"reason\":\"x\"}"))
            .UnderstandAsync(In("that news task cancel kar do", EarsVia.Wake, running: Run2));
        Assert.Equal(EarsAct.CancelOne, ok.Packet!.Act);
        Assert.Equal("msn_a1", ok.Packet.Target);
        var ghost = await new EarsService(Scripted("{\"addressed\":\"yes\",\"act\":\"cancel_one\",\"target\":\"msn_zzz\",\"confidence\":0.9,\"reason\":\"x\"}"))
            .UnderstandAsync(In("cancel the invoice task", EarsVia.Wake, running: Run2));
        Assert.Equal(EarsAct.Unclear, ghost.Packet!.Act);
        Assert.True(ghost.Packet.InvalidTarget);
    }

    [Fact]
    public async Task Answer_pending_needs_a_pending_question()
    {
        const string j = "{\"addressed\":\"yes\",\"act\":\"answer_pending\",\"target\":null,\"confidence\":0.9,\"reason\":\"x\"}";
        var none = await new EarsService(Scripted(j)).UnderstandAsync(In("yes do it", EarsVia.Wake));
        Assert.NotEqual(EarsAct.AnswerPending, none.Packet!.Act);
        var with = await new EarsService(Scripted(j)).UnderstandAsync(In("yes do it", EarsVia.Wake, pending: "Which folder?"));
        Assert.Equal(EarsAct.AnswerPending, with.Packet!.Act);
    }

    [Theory]
    [InlineData("stop all tasks")]
    [InlineData("sab kaam band karo")]
    [InlineData("सब रोक दो")]
    public async Task Garbage_answer_falls_back_to_rules_for_a_plain_stop(string s)
    {
        var u = await new EarsService(Scripted("sure, I will stop")).UnderstandAsync(In(s));
        Assert.Equal("rules", u.By);
        Assert.Equal("the model answer was not a valid voice packet", u.Error);
        Assert.Equal(EarsAct.StopAll, u.Packet!.Act);
        Assert.Equal("rules", u.Packet.By);
    }

    [Theory]
    [InlineData("open chrome")]
    [InlineData("chrome kholo")]
    [InlineData("क्रोम खोलो")]
    public async Task Garbage_answer_for_other_turns_is_none_with_error(string s)
    {
        var u = await new EarsService(Scripted("{\"addressed\":\"maybe\",\"act\":\"destroy_all\"}")).UnderstandAsync(In(s));
        Assert.Equal("none", u.By);
        Assert.Null(u.Packet);
        Assert.Equal("the model answer was not a valid voice packet", u.Error);
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(u.Packet, u.Context).Do);
    }

    [Fact]
    public async Task Model_that_throws_gives_its_message_never_throws()
    {
        var svc = new EarsService((_, _) => throw new InvalidOperationException("engine down"));
        var u = await svc.UnderstandAsync(In("stop all tasks"));
        Assert.Equal("rules", u.By);
        Assert.Equal("engine down", u.Error);
        Assert.DoesNotContain(" at ", u.Error);

        var faulted = new EarsService((_, _) => Task.FromException<string>(new IOException("pipe closed")));
        var f = await faulted.UnderstandAsync(In("open chrome"));
        Assert.Equal("none", f.By);
        Assert.Equal("pipe closed", f.Error);

        var asyncThrow = new EarsService(async (_, _) => { await Task.Yield(); throw new TimeoutException("lane busy"); });
        var a = await asyncThrow.UnderstandAsync(In("sab kaam band karo"));
        Assert.Equal("rules", a.By);
        Assert.Equal("lane busy", a.Error);
    }

    [Fact]
    public async Task Model_that_hangs_and_ignores_the_token_still_times_out()
    {
        var never = new TaskCompletionSource<string>();
        var svc = new EarsService((_, _) => never.Task, TimeSpan.FromMilliseconds(200));
        var sw = Stopwatch.StartNew();
        var u = await svc.UnderstandAsync(In("stop all tasks"));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.ElapsedMilliseconds} ms");
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(150), $"took {sw.ElapsedMilliseconds} ms");
        Assert.Equal("voice understanding timed out", u.Error);
        Assert.Equal("rules", u.By);
        Assert.Equal(EarsAct.StopAll, u.Packet!.Act);

        var other = await svc.UnderstandAsync(In("hello there"));
        Assert.Equal("none", other.By);
        Assert.Matches("timed out", other.Error);
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(other.Packet, other.Context).Do);
    }

    [Fact]
    public async Task Model_that_honours_the_token_times_out_too()
    {
        CancellationToken seen = default;
        var svc = new EarsService(async (_, tok) => { seen = tok; await Task.Delay(Timeout.Infinite, tok); return ""; }, TimeSpan.FromMilliseconds(150));
        var u = await svc.UnderstandAsync(In("सब काम बंद करो"));
        Assert.Equal("voice understanding timed out", u.Error);
        Assert.Equal("rules", u.By);
        Assert.True(seen.IsCancellationRequested);
    }

    [Theory]
    [InlineData("stop all tasks", "english")]
    [InlineData("saare task rok do", "hinglish")]
    [InlineData("सब काम बंद करो", "hindi")]
    public async Task Engine_down_uses_no_model_route_and_the_rules_fallback(string s, string lang)
    {
        var u = await new EarsService(null).UnderstandAsync(In(s, language: lang));
        Assert.Equal("no model route", u.Error);
        Assert.Equal("rules", u.By);
        Assert.Equal(EarsAct.StopAll, u.Packet!.Act);
        Assert.Equal(0.75, u.Packet.Confidence);
    }

    [Theory]
    [InlineData("I told him to stop all tasks")]
    [InlineData("maine usko bola sab kaam band karo")]
    [InlineData("मैंने उसे कहा सब काम बंद करो")]
    [InlineData("what does stop all tasks mean")]
    [InlineData("stop all tasks kya hota hai")]
    [InlineData("सब रोक दो का मतलब क्या है")]
    [InlineData("don't stop all tasks")]
    [InlineData("sab kaam band mat karo")]
    [InlineData("सब काम बंद मत करो")]
    [InlineData("build me a hotel booking website")]
    public async Task Engine_down_fallback_never_fires_on_reported_speech_questions_or_negation(string s)
    {
        var down = await new EarsService(null).UnderstandAsync(In(s, running: Run2));
        Assert.Equal("none", down.By);
        Assert.Null(down.Packet);
        Assert.Equal("no model route", down.Error);
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(down.Packet, down.Context).Do);

        var garbage = await new EarsService(Scripted("ok")).UnderstandAsync(In(s, running: Run2));
        Assert.Equal("none", garbage.By);
        Assert.Null(garbage.Packet);
    }

    [Fact]
    public async Task Caller_cancellation_returns_a_result_and_does_not_throw()
    {
        using var pre = new CancellationTokenSource();
        pre.Cancel();
        var called = false;
        var svc = new EarsService((_, _) => { called = true; return Task.FromResult(StopAllJson); });
        var u = await svc.UnderstandAsync(In("stop all tasks"), pre.Token);
        Assert.False(called);
        Assert.Equal("cancelled", u.Error);
        Assert.Equal("rules", u.By);

        var never = new TaskCompletionSource<string>();
        var hang = new EarsService((_, _) => never.Task, TimeSpan.FromSeconds(30));
        using var mid = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var sw = Stopwatch.StartNew();
        var h = await hang.UnderstandAsync(In("open chrome"), mid.Token);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", h.Error);
        Assert.Equal("none", h.By);

        var honour = new EarsService(async (_, tok) => { await Task.Delay(Timeout.Infinite, tok); return ""; }, TimeSpan.FromSeconds(30));
        using var mid2 = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var k = await honour.UnderstandAsync(In("सब रोक दो"), mid2.Token);
        Assert.Equal("cancelled", k.Error);
        Assert.Equal("rules", k.By);
    }

    [Fact]
    public async Task Null_input_and_null_answers_do_not_throw()
    {
        var u = await new EarsService(Scripted(null!)).UnderstandAsync(null!);
        Assert.Equal("none", u.By);
        Assert.NotNull(u.Context);
        Assert.NotNull(u.Error);
        var n = await new EarsService((_, _) => null!).UnderstandAsync(In("stop all tasks"));
        Assert.Equal("rules", n.By);
        Assert.NotNull(n.Error);
    }

    [Fact]
    public async Task Screen_acts_come_from_the_model_only()
    {
        // ported from screen-voice-integration: "explain this page" is a screen act only when the model says so; the fallback never invents it
        var u = await new EarsService(Scripted("{\"addressed\":\"yes\",\"act\":\"screen_explain\",\"target\":null,\"confidence\":0.93,\"reason\":\"explain page\"}"))
            .UnderstandAsync(In("explain this page", EarsVia.Wake, expl: true));
        Assert.Equal(EarsAct.ScreenExplain, u.Packet!.Act);
        Assert.Equal(EarsDecisionKind.ScreenExplain, EarsPolicy.Decide(u.Packet, u.Context).Do);
        foreach (var s in new[] { "explain this page", "yeh page explain karo please", "इस पेज को समझाओ", "overlay hata do" })
        {
            var down = await new EarsService(null).UnderstandAsync(In(s, EarsVia.Wake, expl: true));
            Assert.Equal("none", down.By);
            Assert.Null(down.Packet);
        }
    }

    [Fact]
    public void Default_timeout_is_6500_ms()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(6500), new EarsService(null).Timeout);
        Assert.Equal(TimeSpan.FromMilliseconds(200), new EarsService(null, TimeSpan.FromMilliseconds(200)).Timeout);
    }
}
