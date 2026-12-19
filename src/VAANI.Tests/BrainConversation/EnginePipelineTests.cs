// W3Aa: ConversationEngine.TurnAsync - pipeline order, reflex short-circuit, control fast path, planner kinds, clarify, degraded honesty,
// G12 trigger log, standing instructions, cancellation. Every behaviour in English, Hindi (Devanagari) and Hinglish. Scripted fakes only.
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears;
using VAANI.Core.Models;
using MemoryItem = VAANI.Brain.Conversation.MemoryItem;
using Xunit;

namespace VAANI.Tests.BrainConversation;

public class EnginePipelineTests
{
    public static TheoryData<LanguageCode, string, string> Requests => new()
    {
        { LanguageCode.English, "english", "open notepad for me" },
        { LanguageCode.Hindi, "hindi", "मेरे लिए नोटपैड खोलो" },
        { LanguageCode.Hinglish, "hinglish", "abhi mere liye notepad kholo" },
    };

    public static TheoryData<LanguageCode, string> StopOrders => new()
    {
        { LanguageCode.English, "stop all the tasks" },
        { LanguageCode.Hindi, "सब काम बंद करो" },
        { LanguageCode.Hinglish, "sab kaam band karo" },
    };

    private static ScriptedPlanner CountingPlanner(string answer) =>
        new((t, c, ct) => new ModelConversationPlanner(Kit.Model(answer)).PlanAsync(t, c, ct));

    // ---- (a) reflex ----

    [Theory]
    [InlineData("thank you", LanguageCode.English)]
    [InlineData("धन्यवाद", LanguageCode.Hindi)]
    [InlineData("shukriya", LanguageCode.Hinglish)]
    public async Task Reflex_answers_first_and_nothing_else_is_called(string text, LanguageCode lang)
    {
        var log = new ListTriggerLog();
        var earsCalls = 0;
        var planner = CountingPlanner(Kit.Reply("english", "should not be used"));
        var engine = new ConversationEngine(planner, log, Kit.Ears(Kit.EarsTask, () => earsCalls++));
        var r = await engine.TurnAsync(text, Kit.Ctx(lang));   // the person's setting (owner 2026-12-13: never detected from the text)
        Assert.Equal(TurnOutcomeBy.Reflex, r.By);
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.Equal(lang, r.Language);
        Assert.False(string.IsNullOrWhiteSpace(r.ReplyText));
        Assert.False(r.Degraded);
        Assert.Null(r.Trigger);
        Assert.Equal(0, planner.Calls);
        Assert.Equal(0, earsCalls);
        Assert.Empty(log.Entries);
    }

    // ---- (b) control fast path ----

    [Theory]
    [MemberData(nameof(StopOrders))]
    public async Task Stop_all_is_an_act_with_control_and_the_planner_is_not_called(LanguageCode lang, string text)
    {
        var log = new ListTriggerLog();
        var planner = CountingPlanner(Kit.Reply("english", "x"));
        var engine = new ConversationEngine(planner, log, Kit.Ears(Kit.EarsStopAll));
        var r = await engine.TurnAsync(text, Kit.Ctx(lang, running: new[] { new RunningWork("w1", "report") }));   // lang = the person's setting
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal(TurnOutcomeBy.Ears, r.By);
        Assert.Equal(lang, r.Language);
        Assert.Equal("stop_all", r.Action!.Action);
        Assert.Equal(EarsDecisionKind.ControlStopAll, r.Control!.Do);
        Assert.False(r.Degraded);
        Assert.Equal(new Trigger(TriggerSource.UserWords, text), r.Trigger);
        Assert.False(string.IsNullOrWhiteSpace(r.Why));
        Assert.Equal(0, planner.Calls);
        var e = Assert.Single(log.Entries);
        Assert.Equal(TurnKind.Act, e.Kind);
        Assert.Equal(r.Trigger, e.Trigger);
    }

    [Theory]
    [InlineData("cancel the solar report")]
    [InlineData("सोलर रिपोर्ट वाला काम रद्द करो")]
    [InlineData("solar report wala kaam cancel karo")]
    public async Task Cancel_one_names_the_running_work_and_stop_speech_is_an_act(string text)
    {
        var log = new ListTriggerLog();
        var ctx = Kit.Ctx(running: new[] { new RunningWork("w1", "solar report"), new RunningWork("w2", "code") });
        var r = await new ConversationEngine(CountingPlanner("{}"), log, Kit.Ears(Kit.EarsCancel("w1"))).TurnAsync(text, ctx);
        Assert.Equal("cancel_one", r.Action!.Action);
        Assert.Equal("w1", r.Action.Target);
        Assert.Equal(EarsDecisionKind.ControlCancelOne, r.Control!.Do);

        var s = await new ConversationEngine(CountingPlanner("{}"), log, Kit.Ears(Kit.EarsStopSpeech)).TurnAsync(text, ctx with { Speaking = true });
        Assert.Equal("stop_speech", s.Action!.Action);
        Assert.Equal(2, log.Entries.Count);
    }

    [Theory]
    [MemberData(nameof(StopOrders))]
    public async Task Low_confidence_control_is_one_confirm_question_and_nothing_is_stopped(LanguageCode lang, string text)
    {
        var log = new ListTriggerLog();
        var planner = CountingPlanner("{}");
        var r = await new ConversationEngine(planner, log, Kit.Ears(Kit.EarsStopAllLow)).TurnAsync(text, Kit.Ctx(lang));
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.True(r.IsClarifyingQuestion);
        Assert.Null(r.Action);
        Assert.Equal(EarsDecisionKind.Confirm, r.Control!.Do);
        var earsLang = lang switch { LanguageCode.Hindi => EarsLanguage.Hindi, LanguageCode.Hinglish => EarsLanguage.Hinglish, _ => EarsLanguage.English };
        Assert.Equal(EarsReplies.Confirm(earsLang, EarsAct.StopAll, null), r.ReplyText);
        Assert.Equal(0, planner.Calls);
        Assert.Empty(log.Entries);
    }

    [Theory]
    [MemberData(nameof(StopOrders))]
    public async Task Control_is_answered_while_a_slow_planner_call_of_another_turn_is_in_flight(LanguageCode lang, string stopText)
    {
        var log = new ListTriggerLog();
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var plannerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var planner = new ModelConversationPlanner((_, _) => { plannerEntered.TrySetResult(); return release.Task; }, TimeSpan.FromSeconds(30));
        // the ears script: a control order for the stop sentence, an ordinary request for the other one (test data, not engine logic)
        var ears = new EarsService((req, _) => Task.FromResult(req.Prompt.Contains(stopText) ? Kit.EarsStopAll : Kit.EarsTask));
        var engine = new ConversationEngine(planner, log, ears);
        var ctx = Kit.Ctx(lang, running: new[] { new RunningWork("w1", "report") });   // lang = the person's setting

        var slow = engine.TurnAsync("write me a long essay about the monsoon", ctx);
        await plannerEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var stop = await engine.TurnAsync(stopText, ctx).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("stop_all", stop.Action!.Action);
        Assert.Equal(lang, stop.Language);
        Assert.False(slow.IsCompleted);

        release.SetResult(Kit.Work("english", "write a long essay about the monsoon", "document"));
        var done = await slow.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TurnKind.Work, done.Kind);
        Assert.Equal(2, log.Entries.Count);
    }

    [Theory]
    [MemberData(nameof(StopOrders))]
    public async Task Ears_model_down_uses_the_labelled_rules_fallback_for_a_plain_stop_order(LanguageCode lang, string text)
    {
        var log = new ListTriggerLog();
        var planner = CountingPlanner("{}");
        var r = await new ConversationEngine(planner, log, new EarsService(null)).TurnAsync(text, Kit.Ctx(lang));   // lang = the person's setting
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal("stop_all", r.Action!.Action);
        Assert.Equal(TurnOutcomeBy.Ears, r.By);
        Assert.True(r.Degraded);
        Assert.Equal(EarsService.ErrorNoModel, r.Error);
        Assert.Equal(lang, r.Language);
        Assert.Equal(0, planner.Calls);
        Assert.Single(log.Entries);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task A_non_control_ears_reading_goes_on_to_the_planner(LanguageCode lang, string wire, string text)
    {
        var log = new ListTriggerLog();
        var planner = CountingPlanner(Kit.Act(wire, "open_app", "notepad"));
        var r = await new ConversationEngine(planner, log, Kit.Ears(Kit.EarsTask)).TurnAsync(text, Kit.Ctx());
        Assert.Equal(1, planner.Calls);
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal(TurnOutcomeBy.Model, r.By);
        Assert.Equal(lang, r.Language);
        Assert.Null(r.Control);
    }

    // ---- (c) planner kinds + G12 ----

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Reply_turns_need_no_trigger_and_are_not_logged(LanguageCode lang, string wire, string text)
    {
        var log = new ListTriggerLog();
        var reply = lang switch { LanguageCode.Hindi => "ज़रूर, बताइए।", LanguageCode.Hinglish => "Haan zaroor, bataiye.", _ => "Sure, tell me." };
        var r = await Kit.Engine(Kit.Reply(wire, reply), log).TurnAsync(text, Kit.Ctx());
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.Equal(reply, r.ReplyText);
        Assert.Equal(lang, r.Language);
        Assert.Equal(TurnOutcomeBy.Model, r.By);
        Assert.Null(r.Trigger);
        Assert.Empty(log.Entries);
        Assert.NotNull(r.Plan);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Act_work_remember_carry_the_user_words_trigger_a_why_and_are_logged(LanguageCode lang, string wire, string text)
    {
        var log = new ListTriggerLog();
        var act = await Kit.Engine(Kit.Act(wire, "open_app", "notepad", reply: "ok"), log).TurnAsync(text, Kit.Ctx());
        var work = await Kit.Engine(Kit.Work(wire, "write a report"), log).TurnAsync(text, Kit.Ctx());
        var mem = await Kit.Engine(Kit.Remember(wire, "likes notepad"), log).TurnAsync(text, Kit.Ctx());

        Assert.Equal(TurnKind.Act, act.Kind); Assert.Equal("open_app", act.Action!.Action); Assert.Equal("ok", act.ReplyText);
        Assert.Equal(TurnKind.Work, work.Kind); Assert.Equal("write a report", work.Work!.Goal);
        Assert.Equal(TurnKind.Remember, mem.Kind); Assert.Equal("likes notepad", mem.Memory!.Text);
        var results = new[] { act, work, mem };
        Assert.Equal(3, log.Entries.Count);
        for (var i = 0; i < 3; i++)
        {
            var r = results[i];
            Assert.Equal(lang, r.Language);
            Assert.Equal(new Trigger(TriggerSource.UserWords, text), r.Trigger);
            Assert.False(string.IsNullOrWhiteSpace(r.Why));
            Assert.False(r.Degraded);
            var e = log.Entries[i];
            Assert.Equal(r.Kind, e.Kind);
            Assert.Equal(r.Trigger, e.Trigger);
            Assert.Equal(r.Why, e.Why);
            Assert.False(string.IsNullOrWhiteSpace(e.Summary));
        }
    }

    [Fact]
    public async Task Every_decision_in_a_mixed_conversation_is_logged_and_none_is_missing()
    {
        var log = new ListTriggerLog();
        var answers = new Queue<string>(new[]
        {
            Kit.Reply("hinglish", "Haan bolo"), Kit.Act("hinglish", "open_app", "chrome"), Kit.Work("hindi", "रिपोर्ट लिखो"),
            Kit.Remember("english", "meeting at 5"), Kit.Reply("english", "Done."), Kit.Act("english", "volume_set", "system", args: new() { ["level"] = "30" }),
            "garbage", Kit.Act("english", "open_app", "x", confidence: 0.2),
        });
        var engine = new ConversationEngine(new ModelConversationPlanner((_, _) => Task.FromResult(answers.Dequeue())), log);
        var results = new List<TurnResult>();
        for (var i = 0; i < 8; i++) results.Add(await engine.TurnAsync($"turn number {i} please", Kit.Ctx()));

        var decisions = results.Where(r => r.Kind != TurnKind.Reply).ToList();
        Assert.Equal(4, decisions.Count);
        Assert.Equal(decisions.Count, log.Entries.Count);
        Assert.All(decisions, d => Assert.NotNull(d.Trigger));
        Assert.All(decisions, d => Assert.False(string.IsNullOrWhiteSpace(d.Why)));
        Assert.Equal(decisions.Select(d => d.Trigger), log.Entries.Select(e => e.Trigger));
        Assert.True(results[6].Degraded);                       // garbage: degraded, no decision
        Assert.True(results[7].IsClarifyingQuestion);           // low confidence: a question, no decision
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task A_cited_standing_instruction_present_in_the_context_is_the_trigger(LanguageCode lang, string wire, string text)
    {
        var log = new ListTriggerLog();
        var ctx = Kit.Ctx(instructions: new[] { new StandingInstruction("si_morning", "every morning run the news research") });
        var r = await Kit.Engine(Kit.Work(wire, "run the morning news research", instruction: "si_morning", why: "standing instruction si_morning"), log)
            .TurnAsync(text, ctx);
        Assert.Equal(TurnKind.Work, r.Kind);
        Assert.Equal(lang, r.Language);
        Assert.Equal(new Trigger(TriggerSource.StandingInstruction, "si_morning"), r.Trigger);
        Assert.Equal(r.Trigger, Assert.Single(log.Entries).Trigger);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task A_cited_standing_instruction_not_in_the_context_is_rejected(LanguageCode lang, string wire, string text)
    {
        var log = new ListTriggerLog();
        var ctx = Kit.Ctx(lang, instructions: new[] { new StandingInstruction("si_morning", "x") });
        var r = await Kit.Engine(Kit.Act(wire, "send_email", "boss", instruction: "si_evil"), log).TurnAsync(text, ctx);
        Assert.True(r.Degraded);
        Assert.Equal(PlannerErrors.Invalid, r.Error);
        Assert.Null(r.Action);
        Assert.Equal(ConversationReplies.Degraded(lang), r.ReplyText);
        Assert.Empty(log.Entries);

        // the engine re-checks packets from any planner, not only the model planner
        var bad = new ConversationPlanPacket(TurnKind.Act, lang, null, new ActionRequest("send_email", "boss", new Dictionary<string, string>()), null, null,
            0.95, false, "", PrivacyClass.Private, false, "custom") { StandingInstructionId = "si_evil", Why = "because" };
        var custom = new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(bad, null)));
        var r2 = await new ConversationEngine(custom, log).TurnAsync(text, ctx);
        Assert.True(r2.Degraded);
        Assert.Null(r2.Action);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task A_plan_without_why_from_another_planner_gets_a_plain_why_from_its_trigger()
    {
        var log = new ListTriggerLog();
        var p = new ConversationPlanPacket(TurnKind.Remember, LanguageCode.Hinglish, null, null, null, new MemoryItem("chai bina cheeni", "food"),
            0.9, false, "", PrivacyClass.Private, false, "custom");
        var r = await new ConversationEngine(new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(p, null))), log)
            .TurnAsync("yaad rakhna main chai bina cheeni peeta hoon", Kit.Ctx());
        Assert.Equal(TurnKind.Remember, r.Kind);
        Assert.Contains("yaad rakhna main chai bina cheeni peeta hoon", r.Why);
        Assert.Single(log.Entries);
    }

    [Fact]
    public async Task Trigger_words_are_clipped()
    {
        var log = new ListTriggerLog();
        var text = "please " + string.Concat(Enumerable.Repeat("open the notepad file now ", 40));
        var r = await Kit.Engine(Kit.Act("english", "open_app", "notepad"), log).TurnAsync(text, Kit.Ctx());
        Assert.True(r.Trigger!.Value.Length <= ConversationEngine.TriggerWordsMax);
        Assert.StartsWith("please open the notepad", r.Trigger.Value);
    }

    [Theory]
    [InlineData("stop all tasks now")]
    [InlineData("सब काम बंद करो")]
    [InlineData("notepad khol do aur sab band karo")]
    public async Task The_engine_never_routes_on_intent_words_only_the_packet_decides(string text)
    {
        var log = new ListTriggerLog();
        // no ears and the model says this is a reply: words that look like orders do not become actions
        var r = await Kit.Engine(Kit.Reply("english", "You mentioned stopping. Should I?", clarifying: true), log).TurnAsync(text, Kit.Ctx());
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.Null(r.Action);
        Assert.Empty(log.Entries);
        // and an innocent sentence becomes an act only because the packet says so
        var a = await Kit.Engine(Kit.Act("english", "open_app", "calculator"), log).TurnAsync("hmm", Kit.Ctx());
        Assert.Equal(TurnKind.Act, a.Kind);
    }

    // ---- clarify ----

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Low_confidence_asks_one_short_question_in_the_users_language_instead_of_acting(LanguageCode lang, string wire, string text)
    {
        var log = new ListTriggerLog();
        // 2026-12-14: a catalogue action (an invented "delete_file" is now rejected by the action catalogue before the confidence rule)
        var r = await Kit.Engine(Kit.Act(wire, "open_folder", "notes", confidence: 0.4), log).TurnAsync(text, Kit.Ctx());
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.True(r.IsClarifyingQuestion);
        Assert.Equal(ConversationReplies.Clarify(lang), r.ReplyText);
        Assert.Equal(lang, r.Language);
        Assert.Null(r.Action);
        Assert.Null(r.Trigger);
        Assert.False(r.Degraded);
        Assert.Equal(TurnOutcomeBy.Model, r.By);
        Assert.Empty(log.Entries);
        Assert.Equal(1, r.ReplyText!.Count(ch => ch == '?'));   // exactly ONE question
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task The_models_own_clarifying_question_is_used(LanguageCode lang, string wire, string text)
    {
        var q = lang switch { LanguageCode.Hindi => "कौन सी फ़ाइल?", LanguageCode.Hinglish => "Kaunsi file?", _ => "Which file?" };
        var r = await Kit.Engine(Kit.Reply(wire, q, confidence: 0.3, clarifying: true), new ListTriggerLog()).TurnAsync(text, Kit.Ctx());
        Assert.Equal(q, r.ReplyText);
        Assert.True(r.IsClarifyingQuestion);
    }

    [Fact]
    public async Task The_clarify_threshold_is_injected()
    {
        var log = new ListTriggerLog();
        var r = await Kit.Engine(Kit.Act("hinglish", "open_app", "notepad", confidence: 0.4), log, threshold: 0.3).TurnAsync("notepad khol do", Kit.Ctx());
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Single(log.Entries);
        Assert.Equal(0.3, Kit.Engine("{}", log, threshold: 0.3).ClarifyThreshold);
        Assert.Equal(ConversationEngine.DefaultClarifyThreshold, Kit.Engine("{}", log, threshold: double.NaN).ClarifyThreshold);
    }

    // ---- (d) degraded honesty ----

    [Theory]
    [InlineData("what is the capital of France?", LanguageCode.English)]
    [InlineData("फ्रांस की राजधानी क्या है?", LanguageCode.Hindi)]
    [InlineData("France ki capital kya hai?", LanguageCode.Hinglish)]
    public async Task No_model_is_an_honest_labelled_degraded_turn_that_does_not_answer(string text, LanguageCode lang)
    {
        var log = new ListTriggerLog();
        var r = await new ConversationEngine(new ModelConversationPlanner(null), log).TurnAsync(text, Kit.Ctx(lang));   // lang = the person's setting
        Assert.Equal(TurnOutcomeBy.Rules, r.By);
        Assert.True(r.Degraded);
        Assert.Equal(PlannerErrors.NoModel, r.Error);
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.Equal(lang, r.Language);
        Assert.Equal(ConversationReplies.Degraded(lang), r.ReplyText);
        Assert.DoesNotContain("Paris", r.ReplyText);
        Assert.DoesNotContain("पेरिस", r.ReplyText);
        Assert.Null(r.Action); Assert.Null(r.Work); Assert.Null(r.Memory); Assert.Null(r.Trigger); Assert.Null(r.Plan);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public void Degraded_lines_say_she_cannot_think_and_did_not_act_in_three_languages()
    {
        Assert.Contains("can't think right now", ConversationReplies.Degraded(LanguageCode.English));
        Assert.Contains("did not act", ConversationReplies.Degraded(LanguageCode.English));
        Assert.Contains("soch nahi paa rahi", ConversationReplies.Degraded(LanguageCode.Hinglish));
        Assert.Contains("koi kaam nahi kiya", ConversationReplies.Degraded(LanguageCode.Hinglish));
        Assert.Contains("सोच नहीं पा रही", ConversationReplies.Degraded(LanguageCode.Hindi));
        Assert.Contains("कोई काम नहीं किया", ConversationReplies.Degraded(LanguageCode.Hindi));
        Assert.DoesNotMatch("[ऀ-ॿ]", ConversationReplies.Degraded(LanguageCode.Hinglish));
        Assert.DoesNotMatch("[ऀ-ॿ]", ConversationReplies.Clarify(LanguageCode.Hinglish));
        Assert.Matches("[ऀ-ॿ]", ConversationReplies.Clarify(LanguageCode.Hindi));
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Invalid_answer_timeout_and_planner_fault_are_degraded(LanguageCode lang, string wire, string text)
    {
        _ = wire;
        var log = new ListTriggerLog();
        var ctx = Kit.Ctx(lang);
        var invalid = await Kit.Engine("<html>not json</html>", log).TurnAsync(text, ctx);
        Assert.Equal(PlannerErrors.Invalid, invalid.Error);

        var never = new TaskCompletionSource<string>();
        var timeout = await new ConversationEngine(new ModelConversationPlanner((_, _) => never.Task, TimeSpan.FromMilliseconds(100)), log).TurnAsync(text, ctx);
        Assert.Equal(PlannerErrors.Timeout, timeout.Error);

        var throwing = await new ConversationEngine(new ScriptedPlanner((_, _, _) => throw new InvalidOperationException("boom")), log).TurnAsync(text, ctx);
        Assert.Equal(PlannerErrors.ModelFailed, throwing.Error);

        var nullResult = await new ConversationEngine(new ScriptedPlanner((_, _, _) => Task.FromResult<PlannerResult>(null!)), log).TurnAsync(text, ctx);
        Assert.Equal(PlannerErrors.ModelFailed, nullResult.Error);

        foreach (var r in new[] { invalid, timeout, throwing, nullResult })
        {
            Assert.True(r.Degraded);
            Assert.Equal(TurnOutcomeBy.Rules, r.By);
            Assert.Equal(lang, r.Language);
            Assert.Equal(ConversationReplies.Degraded(lang), r.ReplyText);
            Assert.Null(r.Action);
        }
        Assert.Empty(log.Entries);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Caller_cancellation_is_degraded_with_no_reply_text(LanguageCode lang, string wire, string text)
    {
        _ = wire;
        var log = new ListTriggerLog();
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var planner = new ModelConversationPlanner(async (_, t) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, t); return ""; }, TimeSpan.FromSeconds(30));
        var turn = new ConversationEngine(planner, log).TurnAsync(text, Kit.Ctx(lang), cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        var r = await turn.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(r.Degraded);
        Assert.Equal(PlannerErrors.Cancelled, r.Error);
        Assert.Null(r.ReplyText);
        Assert.Equal(lang, r.Language);

        var calls = new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(null, PlannerErrors.NoModel)));
        var pre = await new ConversationEngine(calls, log).TurnAsync(text, Kit.Ctx(), new CancellationToken(true));
        Assert.Equal(PlannerErrors.Cancelled, pre.Error);
        Assert.Equal(0, calls.Calls);
        Assert.Empty(log.Entries);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task A_decision_that_cannot_be_logged_is_not_returned(LanguageCode lang, string wire, string text)
    {
        var r = await Kit.Engine(Kit.Act(wire, "open_app", "notepad"), new ThrowingTriggerLog()).TurnAsync(text, Kit.Ctx());
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.Null(r.Action);
        Assert.Null(r.Trigger);
        Assert.True(r.Degraded);
        Assert.Equal(ConversationErrors.TriggerLogFailed, r.Error);
        Assert.Equal(ConversationReplies.NotRecorded(lang), r.ReplyText);

        var c = await new ConversationEngine(CountingPlanner("{}"), new ThrowingTriggerLog(), Kit.Ears(Kit.EarsStopAll)).TurnAsync(text, Kit.Ctx());
        Assert.Null(c.Action);
        Assert.Equal(ConversationErrors.TriggerLogFailed, c.Error);
    }

    // ---- misc ----

    [Fact]
    public void The_trigger_log_and_planner_are_required()
    {
        Assert.Throws<ArgumentNullException>(() => new ConversationEngine(CountingPlanner("{}"), null!));
        Assert.Throws<ArgumentNullException>(() => new ConversationEngine(null!, new ListTriggerLog()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task An_empty_turn_calls_nothing(string? text)
    {
        var planner = CountingPlanner("{}");
        var r = await new ConversationEngine(planner, new ListTriggerLog()).TurnAsync(text!, null!);
        Assert.Equal(ConversationErrors.EmptyTurn, r.Error);
        Assert.Null(r.ReplyText);
        Assert.Equal(0, planner.Calls);
    }

    [Fact]
    public void No_mission_type_exists_in_the_conversation_engine()
    {
        var types = typeof(ConversationEngine).Assembly.GetTypes().Where(t => t.Namespace == "VAANI.Brain.Conversation");
        Assert.DoesNotContain(types, t => t.Name.Contains("Mission", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(new[] { "Reply", "Act", "Work", "Remember" }, Enum.GetNames<TurnKind>());
    }
}
