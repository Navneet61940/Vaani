// EXAMINER Area 1 (G1) - the model misbehaves: malformed / oversized / extra-field / out-of-enum / missing-field answers, a model that hangs,
// a model that is down. The product must label the degraded path (By = Rules, Degraded = true), never invent an answer, never act, never crash,
// and the UI must show an honest sentence.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Tests.Integration;
using Xunit;

namespace VAANI.Tests.Examiner.Conversation;

[Trait("Examiner", "Check")]
public class ConversationModelFaultExamTests
{
    private static string Hi(LanguageCode l) => ConvSay.For(l, "please open my notes now", "कृपया मेरे नोट्स अभी खोलो", "mujhe meri notes dikhao, jaldi karo");

    private static string Ok(string wire, string reply = "ok") => ConvKit.Json("reply", wire, ",\"reply\":\"" + reply + "\"");

    /// <summary>Raw planner contents the contract must REJECT (the engine must answer with the labelled degraded line, not with these).</summary>
    public static IEnumerable<(string Name, string Raw)> Rejected(string wire) => new (string, string)[]
    {
        ("prose-not-json", "I think you want to open your notes, sure!"),
        ("truncated-json", "{\"kind\":\"reply\",\"language\":\"" + wire + "\",\"confidence\":0.9,\"reply\":\"hel"),
        ("prose-around-object", "Sure! " + Ok(wire) + " Hope that helps."),
        ("array-root", "[" + Ok(wire) + "]"),
        ("empty-object", "{}"),
        ("missing-kind", "{\"language\":\"" + wire + "\",\"confidence\":0.9,\"reply\":\"ok\"}"),
        ("missing-language", "{\"kind\":\"reply\",\"confidence\":0.9,\"reply\":\"ok\"}"),
        ("missing-confidence", "{\"kind\":\"reply\",\"language\":\"" + wire + "\",\"reply\":\"ok\"}"),
        ("out-of-enum-kind", ConvKit.Json("mission", wire, ",\"reply\":\"ok\"")),
        ("out-of-enum-language", ConvKit.Json("reply", "klingon", ",\"reply\":\"ok\"")),
        ("capitalised-kind", ConvKit.Json("Reply", wire, ",\"reply\":\"ok\"")),
        ("out-of-enum-privacy", ConvKit.Json("reply", wire, ",\"reply\":\"ok\"").Replace("\"privacy\":\"normal\"", "\"privacy\":\"secret\"")),
        ("confidence-above-one", ConvKit.Json("reply", wire, ",\"reply\":\"ok\"").Replace("\"confidence\":0.9", "\"confidence\":1.5")),
        ("confidence-as-string", ConvKit.Json("reply", wire, ",\"reply\":\"ok\"").Replace("\"confidence\":0.9", "\"confidence\":\"0.9\"")),
        ("act-without-action", ConvKit.Json("act", wire, ",\"why\":\"x\"")),
        ("act-with-work-payload", ConvKit.Json("act", wire, ",\"action\":{\"action\":\"window_state\",\"target\":\"fullscreen\",\"args\":{}},\"work\":{\"goal\":\"g\",\"category\":\"code\",\"size\":\"large\",\"estimated_output_tokens\":10},\"why\":\"x\"")),
        ("act-name-not-snake-case", ConvKit.Json("act", wire, ",\"action\":{\"action\":\"Delete-All\",\"target\":\"x\",\"args\":{}},\"why\":\"x\"")),
        ("act-without-why", ConvKit.Json("act", wire, ",\"action\":{\"action\":\"window_state\",\"target\":\"fullscreen\",\"args\":{}}")),
        ("work-out-of-enum-category", ConvKit.Json("work", wire, ",\"work\":{\"goal\":\"g\",\"category\":\"hacking\",\"size\":\"large\",\"estimated_output_tokens\":10},\"why\":\"x\"")),
        ("reply-over-1200-chars", Ok(wire, new string('x', 1300))),
        ("duplicate-key", "{\"kind\":\"reply\",\"kind\":\"act\",\"language\":\"" + wire + "\",\"confidence\":0.9,\"reply\":\"ok\"}"),
        ("unclosed-think", "<think>let me think about it"),
        ("cites-unknown-standing-instruction", ConvKit.Json("remember", wire, ",\"memory\":{\"text\":\"t\",\"topic\":\"n\"},\"why\":\"x\"").Replace("\"standing_instruction_id\":null", "\"standing_instruction_id\":\"si-9\"")),
        ("oversized-2MB", ExamModel.OversizedReply.Replace("\"english\"", "\"" + wire + "\"")),
    };

    public static IEnumerable<object[]> RejectedCases()
    {
        foreach (var (code, wire) in ExamLang.All)
            foreach (var (name, raw) in Rejected(wire))
                yield return new object[] { code, wire, name, raw };
    }

    [Theory]
    [MemberData(nameof(RejectedCases))]
    public async Task An_unusable_planner_answer_gives_the_labelled_degraded_line_never_an_invented_answer_and_never_acts(LanguageCode lang, string wire, string name, string raw)
    {
        _ = wire;
        using var sb = new ExamSandbox();
        var said = Hi(lang);
        await using var rig = await ConvKit.StartAsync(sb, null, r => r.Model.PlanRaw(said, raw));
        rig.UseLanguage(lang);   // the person's language setting (owner 2026-12-13: never detected from the text)

        var view = await ConvKit.SubmitAsync(rig, said);

        Assert.True(view.Result.Degraded, name + ": the turn was not labelled degraded");
        Assert.Equal(TurnOutcomeBy.Rules, view.Result.By);
        Assert.Equal(PlannerErrors.Invalid, view.Result.Error);
        Assert.Equal(ConversationReplies.Degraded(lang), view.Result.ReplyText);       // the fixed honest sentence, in the person's language
        Assert.Null(view.Result.Action); Assert.Null(view.Result.Work); Assert.Null(view.Result.Memory);
        Assert.Empty(ConvKit.Applied(rig));
        Assert.Equal(0, rig.Parts.TriggerLog.Count());
        Assert.Equal(0, ConvKit.DocumentFiles(rig));
        // the raw model text is never shown to the person
        await rig.TypeAsync(said);
        Assert.DoesNotContain("I think you want", ConvKit.AllChatText(rig));
        Assert.DoesNotContain("klingon", ConvKit.AllChatText(rig));
        Assert.Equal(ConversationReplies.Degraded(lang), ConvKit.LastTurnText(rig));    // UI shows the honest line
    }

    [Theory]
    [MemberData(nameof(ConversationTalkExamTests.Langs), MemberType = typeof(ConversationTalkExamTests))]
    public async Task An_extra_field_a_markdown_fence_and_a_think_block_are_tolerated_exactly_as_documented(LanguageCode lang, string wire)
    {
        using var sb = new ExamSandbox();
        var a = ConvSay.For(lang, "Sure, here is the answer.", "ज़रूर, यह रहा जवाब।", "Zaroor, ye raha jawab.");
        var s1 = Hi(lang) + " one"; var s2 = Hi(lang) + " two"; var s3 = Hi(lang) + " three";
        var good = ConvKit.Json("reply", wire, ",\"reply\":" + System.Text.Json.JsonSerializer.Serialize(a, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + ",\"surprise\":\"extra\",\"nested\":{\"x\":1}");
        await using var rig = await ConvKit.StartAsync(sb, null, r =>
        {
            r.Model.PlanRaw(s1, good);
            r.Model.PlanRaw(s2, "```json\n" + good + "\n```");
            r.Model.PlanRaw(s3, "<think>hmm</think>" + good);
        });
        foreach (var s in new[] { s1, s2, s3 })
        {
            var v = await ConvKit.SubmitAsync(rig, s);
            Assert.False(v.Result.Degraded, s);
            Assert.Equal(a, v.Result.ReplyText);
            Assert.Equal(TurnOutcomeBy.Model, v.Result.By);
        }
    }

    [Theory]
    [MemberData(nameof(ConversationTalkExamTests.Langs), MemberType = typeof(ConversationTalkExamTests))]
    public async Task A_missing_privacy_field_is_treated_as_private_never_as_normal(LanguageCode lang, string wire)
    {
        using var sb = new ExamSandbox();
        var said = Hi(lang);
        var raw = "{\"kind\":\"work\",\"language\":\"" + wire + "\",\"confidence\":0.9,\"needs_big_brain\":true,\"big_brain_reason\":\"long\",\"work\":{\"goal\":\"write a report\",\"category\":\"reasoning\",\"size\":\"large\",\"estimated_output_tokens\":4000},\"why\":\"asked\"}";
        await using var rig = await ConvKit.StartAsync(sb, null, r => r.Model.PlanRaw(said, raw));
        var view = await ConvKit.SubmitAsync(rig, said);
        Assert.Equal(PrivacyClass.Private, view.Result.Plan!.Privacy);
        Assert.Empty(rig.Model.OffMachine());
    }

    // ------------------------------------------------------------------ model down / hung

    [Theory]
    [MemberData(nameof(ConversationTalkExamTests.Langs), MemberType = typeof(ConversationTalkExamTests))]
    public async Task When_the_model_is_unavailable_the_answer_is_the_labelled_rules_line_the_UI_says_so_and_nothing_is_done(LanguageCode lang, string wire)
    {
        _ = wire;
        using var sb = new ExamSandbox();
        var said = Hi(lang);
        await using var rig = await ConvKit.StartAsync(sb, null, r => r.Model.Before = (_, _, _) => throw new HttpRequestException("examiner: model server unavailable"));
        rig.UseLanguage(lang);   // the person's language setting (owner 2026-12-13: never detected from the text)

        await rig.TypeAsync(said);

        var view = Assert.Single(rig.ViewsSnapshot());
        Assert.True(view.Result.Degraded);
        Assert.Equal(TurnOutcomeBy.Rules, view.Result.By);
        Assert.Contains(view.Result.Error, new[] { PlannerErrors.ModelFailed, PlannerErrors.NoModel });
        Assert.Equal(ConversationReplies.Degraded(lang), ConvKit.LastTurnText(rig));
        Assert.Empty(ConvKit.Applied(rig));
        Assert.Equal(0, rig.Parts.TriggerLog.Count());
        // status ribbon: the degraded state is visible, not hidden
        Assert.Contains(rig.Runtime.CurrentStatus.DegradedFlags, f => f.StartsWith("degraded:", StringComparison.Ordinal));
        await rig.Vm.Ribbon.RefreshAsync();
        Assert.False(string.IsNullOrWhiteSpace(rig.Vm.Ribbon.DegradedText));
        Assert.Empty(rig.Model.OffMachine());
        Assert.Empty(sb.Real());
    }

    [Theory]
    [MemberData(nameof(ConversationTalkExamTests.Langs), MemberType = typeof(ConversationTalkExamTests))]
    public async Task Only_the_planner_down_while_ears_still_answers_gives_the_same_honest_degraded_line(LanguageCode lang, string wire)
    {
        _ = wire;
        using var sb = new ExamSandbox();
        var said = Hi(lang);
        await using var rig = await ConvKit.StartAsync(sb);
        rig.UseLanguage(lang);   // the person's language setting (owner 2026-12-13: never detected from the text)
        rig.Model.FailRole(ScriptedModelTransport.RolePlanner);
        var view = await ConvKit.SubmitAsync(rig, said);
        Assert.True(view.Result.Degraded);
        Assert.Equal(ConversationReplies.Degraded(lang), view.Result.ReplyText);
        Assert.Empty(ConvKit.Applied(rig));
    }

    [Fact]
    public async Task A_model_that_never_answers_ends_by_the_products_own_timeout_with_an_honest_answer_and_no_action()
    {
        // The only deliberately slow test of this file: it waits for the product's real 12 s planner timeout (no seam to shorten it in the graph).
        using var sb = new ExamSandbox();
        const string said = "please open my notes now";
        await using var rig = await ConvKit.StartAsync(sb);
        rig.UseLanguage(LanguageCode.English);   // the person's language setting (owner 2026-12-13: never detected from the text)
        rig.Model.HangRole(ScriptedModelTransport.RolePlanner);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var view = await ConvKit.SubmitAsync(rig, said).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "took " + clock.Elapsed);
        Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(10), "returned suspiciously early: " + clock.Elapsed);
        Assert.True(view.Result.Degraded);
        Assert.Equal(TurnOutcomeBy.Rules, view.Result.By);
        Assert.Equal(PlannerErrors.Timeout, view.Result.Error);
        Assert.Equal(ConversationReplies.Degraded(LanguageCode.English), view.Result.ReplyText);
        Assert.Empty(ConvKit.Applied(rig));
    }

    public static IEnumerable<object[]> TimeoutCases() => ExamLang.All.Select(l => new object[] { l.Code });

    [Theory]
    [MemberData(nameof(TimeoutCases))]
    public async Task The_engine_with_a_short_planner_timeout_answers_honestly_in_the_persons_language_when_the_model_hangs(LanguageCode lang)
    {
        var said = Hi(lang);
        var planner = new ModelConversationPlanner((_, ct) => Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => "", ct), TimeSpan.FromMilliseconds(300));
        var log = new VAANI.Tests.BrainConversation.ListTriggerLog();
        var engine = new ConversationEngine(planner, log);
        var result = await engine.TurnAsync(said, ConversationContext.Empty with { LanguageHint = lang }).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(result.Degraded);
        Assert.Equal(TurnOutcomeBy.Rules, result.By);
        Assert.Equal(PlannerErrors.Timeout, result.Error);
        Assert.Equal(ConversationReplies.Degraded(lang), result.ReplyText);
        Assert.Empty(log.Entries);
    }

    [Theory]
    [MemberData(nameof(TimeoutCases))]
    public async Task A_model_that_ignores_cancellation_still_times_out(LanguageCode lang)
    {
        var said = Hi(lang);
        var never = new TaskCompletionSource<string>();
        var planner = new ModelConversationPlanner((_, _) => never.Task, TimeSpan.FromMilliseconds(300));
        var engine = new ConversationEngine(planner, new VAANI.Tests.BrainConversation.ListTriggerLog());
        var result = await engine.TurnAsync(said, ConversationContext.Empty with { LanguageHint = lang }).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PlannerErrors.Timeout, result.Error);
        Assert.Equal(ConversationReplies.Degraded(lang), result.ReplyText);
        never.TrySetException(new InvalidOperationException("late failure after the timeout"));   // must be observed, not crash
    }

    [Theory]
    [MemberData(nameof(ConversationTalkExamTests.Langs), MemberType = typeof(ConversationTalkExamTests))]
    public async Task A_slow_ears_model_does_not_hold_a_plain_reply_beyond_the_fast_gate(LanguageCode lang, string wire)
    {
        using var sb = new ExamSandbox();
        var said = Hi(lang);
        var answer = ConvSay.For(lang, "Your notes are open.", "आपके नोट्स खुले हैं।", "Aapke notes khule hain.");
        await using var rig = await ConvKit.StartAsync(sb, null, r => r.Model.Plans[said] = Wire.Reply(wire, answer));
        rig.Model.HangRole(ScriptedModelTransport.RoleEars);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var view = await ConvKit.SubmitAsync(rig, said).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(answer, view.Result.ReplyText);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), "reply waited " + clock.Elapsed);
    }

    [Theory]
    [MemberData(nameof(ConversationTalkExamTests.Langs), MemberType = typeof(ConversationTalkExamTests))]
    public async Task All_roles_failing_still_leaves_the_app_usable_afterwards_and_the_next_good_answer_works(LanguageCode lang, string wire)
    {
        using var sb = new ExamSandbox();
        var said = Hi(lang);
        var answer = ConvSay.For(lang, "Back online.", "फिर से चालू।", "Phir se chalu.");
        await using var rig = await ConvKit.StartAsync(sb, null, r => r.Model.Plans[said] = Wire.Reply(wire, answer));
        rig.Model.Before = (_, _, _) => throw new HttpRequestException("down");
        var bad = await ConvKit.SubmitAsync(rig, said);
        Assert.True(bad.Result.Degraded);
        rig.Model.Before = null;
        var good = await ConvKit.SubmitAsync(rig, said);
        Assert.False(good.Result.Degraded);
        Assert.Equal(answer, good.Result.ReplyText);
        Assert.DoesNotContain(rig.Runtime.CurrentStatus.DegradedFlags, f => f.StartsWith("degraded:", StringComparison.Ordinal));   // the flag clears when the model is back
    }
}
