// Owner acceptance run1 (2026-12-14): 28 of 34 turns "brain_unusable schema_invalid:confidence" on the hosting brain, no second chance on the key route.
// (1) The ONE bounded repair retry: a NEAR-VALID reply (an object that missed / broke named fields, or was cut off) is asked again with a reminder that
//     names exactly those fields (closed names, never the reply text), only within the remaining budget, never twice.
// (2) The missing-confidence policy, decided on LIVE evidence: after the system-text fit Qwen4 gave "confidence" in 25 of 25 replies (live round 1),
//     so the field stays REQUIRED: a reply without it is never a plan (never an act), it gets the repair retry, and low confidence never acts.
//     "privacy" is never invented as "normal": a missing privacy is the fail-safe "private".
using System.Text.Json.Nodes;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Diagnostics;
using VAANI.Tests.Diagnostics;
using Xunit;

namespace VAANI.Tests.BrainConversation;

public sealed class PlanRepairAndConfidenceTests
{
    private const string Sentinel = "SENTINEL-REPLY-TEXT-1214";
    private static readonly TimeSpan Remote = TimeSpan.FromSeconds(90);

    private static string Without(string json, params string[] keys)
    {
        var o = (JsonObject)JsonNode.Parse(json)!;
        foreach (var k in keys) o.Remove(k);
        return o.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static string With(string json, string key, JsonNode? value)
    {
        var o = (JsonObject)JsonNode.Parse(json)!;
        o[key] = value;
        return o.ToJsonString();
    }

    private static string ReplyNoConfidence(string text = "Canberra hai.") => Without(Kit.Reply("hinglish", text), "confidence");
    private static string ActOpenDownloads(double confidence = 0.9) => Kit.Act("hinglish", "open_folder", "downloads", confidence);

    private sealed class Script
    {
        private readonly Queue<string> _answers;
        public readonly List<ModelRequest> Requests = new();
        public Script(params string[] answers) => _answers = new Queue<string>(answers);
        public Task<string> Call(ModelRequest r, CancellationToken ct)
        {
            lock (Requests) Requests.Add(r);
            var a = _answers.Count > 1 ? _answers.Dequeue() : _answers.Peek();
            ModelReplyCapture.Report("stop", "qwen4-35b-a3b", "local-test", string.IsNullOrWhiteSpace(a));
            return Task.FromResult(a);
        }
    }

    private static ModelConversationPlanner Hosting(Script s) => new(s.Call, () => Remote);

    // ---- diagnosis: closed field names ----

    [Fact]
    public void A_reply_without_confidence_is_diagnosed_as_missing_confidence()
    {
        var raw = ReplyNoConfidence();
        var p = PlanRepair.Diagnose(raw, ModelConversationPlanner.Assess(raw, Kit.Ctx()));
        Assert.Equal(new[] { "confidence" }, p.Missing);
        Assert.Empty(p.Invalid);
        Assert.False(p.CutOff);
    }

    [Fact]
    public void Several_missing_fields_are_listed_in_contract_order()
    {
        var raw = Without(Kit.Reply("hinglish", "hi"), "confidence", "privacy", "language");
        var p = PlanRepair.Diagnose(raw, ModelConversationPlanner.Assess(raw, Kit.Ctx()));
        Assert.Equal(new[] { "language", "confidence", "privacy" }, p.Missing);
    }

    [Fact]
    public void The_hostings_old_shape_text_instead_of_reply_is_missing_reply_language_and_confidence()
    {
        const string raw = "{\"kind\":\"reply\",\"text\":\"Good morning!\"}";   // live baseline, before the fit
        var p = PlanRepair.Diagnose(raw, ModelConversationPlanner.Assess(raw, Kit.Ctx()));
        Assert.Equal(new[] { "language", "reply", "confidence", "privacy" }, p.Missing);
    }

    [Fact]
    public void A_kind_that_is_not_a_closed_value_is_named_as_invalid()
    {
        const string raw = "{\"kind\":\"clarifying_question\",\"language\":\"hinglish\",\"reply\":\"Kaunsi file?\",\"confidence\":0.4,\"privacy\":\"private\",\"clarifying_question\":true}";
        var p = PlanRepair.Diagnose(raw, ModelConversationPlanner.Assess(raw, Kit.Ctx()));
        Assert.Equal(new[] { "kind" }, p.Invalid);
        Assert.Empty(p.Missing);
    }

    [Fact]
    public void An_act_without_why_and_a_work_without_its_brief_are_named()
    {
        var act = Without(ActOpenDownloads(), "why");
        Assert.Contains("why", PlanRepair.Diagnose(act, ModelConversationPlanner.Assess(act, Kit.Ctx())).Missing);
        var work = Without(Kit.Work("english", "a report"), "work");
        Assert.Contains("work", PlanRepair.Diagnose(work, ModelConversationPlanner.Assess(work, Kit.Ctx())).Missing);
        var remember = Without(Kit.Remember("english", "I like tea"), "memory");
        Assert.Contains("memory", PlanRepair.Diagnose(remember, ModelConversationPlanner.Assess(remember, Kit.Ctx())).Missing);
    }

    [Fact]
    public void A_reply_cut_off_before_the_closing_brace_is_diagnosed_as_cut_off()
    {
        var raw = Kit.Reply("hinglish", "Bilkul! Inflation ka matlab hai " + new string('x', 300))[..200];
        var p = PlanRepair.Diagnose(raw, ModelConversationPlanner.Assess(raw, Kit.Ctx()));
        Assert.True(p.CutOff);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Canberra, Australia ki capital hai.")]
    [InlineData("Kind: \"reply\"  Nahi, main ye kar nahi sakti.")]
    public void Prose_or_an_empty_reply_has_no_named_fields_so_the_generic_reminder_is_used(string raw)
    {
        var p = PlanRepair.Diagnose(raw, ModelConversationPlanner.Assess(raw, Kit.Ctx()));
        Assert.True(p.IsEmpty);
        var first = new ModelRequest("sys", "Sentence: \"x\"", 400);
        Assert.StartsWith(ConversationPrompt.RetryReminder, ConversationPrompt.BuildRepairRequest(first, p).Prompt);
    }

    [Fact]
    public void Diagnose_never_throws_on_garbage()
    {
        Assert.True(PlanRepair.Diagnose(null, null).IsEmpty);
        Assert.True(PlanRepair.Diagnose("[1,2,3]", null).IsEmpty);
        Assert.True(PlanRepair.Diagnose("}}} no object here", null).IsEmpty);
        var open = PlanRepair.Diagnose("{{{{", null);                 // an object that never closes reads as cut off: the reminder asks for a short, closed answer
        Assert.True(open.CutOff);
        Assert.Empty(open.Missing);
    }

    // ---- the reminder ----

    [Fact]
    public void The_reminder_names_the_fields_and_asks_for_the_complete_object_and_never_echoes_the_reply()
    {
        var raw = ReplyNoConfidence(Sentinel);
        var p = PlanRepair.Diagnose(raw, ModelConversationPlanner.Assess(raw, Kit.Ctx()));
        var text = ConversationPrompt.RepairReminder(p);
        Assert.Contains("it missed the field confidence", text);
        Assert.Contains("COMPLETE JSON object", text);
        Assert.Contains("\"confidence\"", text);
        Assert.Contains("\"privacy\"", text);
        Assert.DoesNotContain(Sentinel, text);
    }

    [Fact]
    public void The_repair_request_keeps_the_system_prompt_and_the_sentence_last()
    {
        var first = ConversationPrompt.BuildRequest("What is the capital of Australia?", Kit.Ctx());
        var p = new PlanRepairProblems(new[] { "confidence", "privacy" }, Array.Empty<string>(), false);
        var again = ConversationPrompt.BuildRepairRequest(first, p);
        Assert.Equal(first.System, again.System);
        Assert.Equal(first.MaxTokens, again.MaxTokens);
        Assert.EndsWith(first.Prompt, again.Prompt);
        Assert.StartsWith("Reminder: your last answer could not be used: it missed the fields confidence, privacy.", again.Prompt);
    }

    [Fact]
    public void Cut_off_and_invalid_have_their_own_words()
    {
        var text = ConversationPrompt.RepairReminder(new PlanRepairProblems(Array.Empty<string>(), new[] { "kind" }, true));
        Assert.Contains("the field kind had a value that the format does not allow", text);
        Assert.Contains("cut off", text);
        Assert.Contains("1200 characters", text);
        Assert.Equal("invalid:kind;cut_off", new PlanRepairProblems(Array.Empty<string>(), new[] { "kind" }, true).Describe());
    }

    // ---- the planner: ONE bounded repair retry ----

    [Fact]
    public async Task A_reply_without_confidence_gets_ONE_repair_retry_naming_confidence_and_the_complete_answer_is_used()
    {
        var s = new Script(ReplyNoConfidence(), Kit.Reply("hinglish", "Canberra hai."));
        var r = await Hosting(s).PlanAsync("Australia ki capital?", Kit.Ctx(), CancellationToken.None);
        Assert.NotNull(r.Plan);
        Assert.Equal(2, r.Attempts);
        Assert.Equal(2, s.Requests.Count);
        Assert.Contains("missed the field confidence", s.Requests[1].Prompt);
        Assert.Equal(s.Requests[0].System, s.Requests[1].System);
        Assert.EndsWith(s.Requests[0].Prompt, s.Requests[1].Prompt);
        Assert.Equal(0.9, r.Plan!.Confidence);
    }

    [Fact]
    public async Task The_repair_is_bounded_to_one_and_a_second_near_valid_reply_is_an_honest_degraded_turn_without_an_act()
    {
        var s = new Script(Without(ActOpenDownloads(), "confidence"));
        var log = new ListTriggerLog();
        var engine = new ConversationEngine(Hosting(s), log);
        var t = await engine.TurnAsync("downloads kholo", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(2, s.Requests.Count);
        Assert.True(t.Degraded);
        Assert.Equal(TurnKind.Reply, t.Kind);
        Assert.Null(t.Action);
        Assert.Empty(log.Entries);                                  // nothing was recorded as an act
        Assert.Equal(PlanReplyShapes.SchemaInvalid("confidence"), t.UnusableShape);
    }

    [Fact]
    public async Task On_the_local_12_s_budget_there_is_no_repair_retry()
    {
        var s = new Script(ReplyNoConfidence(), Kit.Reply("hinglish", "Canberra hai."));
        var r = await new ModelConversationPlanner(s.Call).PlanAsync("x", Kit.Ctx(), CancellationToken.None);
        Assert.Null(r.Plan);
        Assert.Single(s.Requests);
    }

    [Fact]
    public async Task No_repair_retry_when_less_than_the_minimum_budget_is_left()
    {
        var time = new ManualTimeProvider();
        var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var planner = new ModelConversationPlanner((_, _) => { Interlocked.Increment(ref calls); return first.Task; }, () => TimeSpan.FromSeconds(20), time);
        var turn = planner.PlanAsync("x", Kit.Ctx(), CancellationToken.None);
        for (var i = 0; i < 20; i++) await Task.Yield();
        time.Advance(TimeSpan.FromSeconds(19.5));                    // only 0.5 s of the 20 s budget left
        first.SetResult(ReplyNoConfidence());
        var r = await turn.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(r.Plan);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_cut_off_reply_is_repaired_with_the_cut_off_reminder()
    {
        var s = new Script(Kit.Reply("hinglish", "Bilkul! " + new string('x', 400))[..150], Kit.Reply("hinglish", "Chhota jawab."));
        var r = await Hosting(s).PlanAsync("inflation samjhao", Kit.Ctx(), CancellationToken.None);
        Assert.NotNull(r.Plan);
        Assert.Contains("cut off", s.Requests[1].Prompt);
    }

    [Fact]
    public async Task Brain_unusable_logs_the_closed_repair_ask_and_never_the_reply_text()
    {
        var log = new RecordingLog();
        var s = new Script(ReplyNoConfidence(Sentinel), Kit.Reply("hinglish", "ok"));
        using (VaaniLog.Capture(log)) await Hosting(s).PlanAsync("x", Kit.Ctx(), CancellationToken.None);
        var e = Assert.Single(log.Named("brain.unusable"));
        Assert.Equal("missing:confidence", e.Fields!["repair_ask"]!.GetValue<string>());
        Assert.True(e.Fields["retried"]!.GetValue<bool>());
        Assert.DoesNotContain(log.Entries, x => x.Fields?.ToJsonString().Contains(Sentinel, StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task A_catalogue_rejection_is_retried_ONCE_naming_the_error_and_then_returned_as_the_rejection()
    {
        // 2026-12-15 (examiner: an invalid action ended the turn and the real task never started): one more attempt that names the validation error
        var s = new Script(Kit.Act("english", "open_calculator", "calc"));
        var r = await Hosting(s).PlanAsync("open the calculator", Kit.Ctx(), CancellationToken.None);
        Assert.Equal(2, s.Requests.Count);
        Assert.Contains("open_calculator", s.Requests[1].Prompt);
        Assert.NotNull(r.Rejection);
    }

    // ---- missing / low confidence never acts ----

    [Theory]
    [InlineData("reply")]
    [InlineData("act")]
    [InlineData("work")]
    [InlineData("remember")]
    public void A_missing_confidence_is_never_a_plan_whatever_the_kind(string kind)
    {
        var full = kind switch
        {
            "reply" => Kit.Reply("english", "hi"),
            "act" => ActOpenDownloads(),
            "work" => Kit.Work("english", "a report"),
            _ => Kit.Remember("english", "I like tea"),
        };
        Assert.True(ConversationPlanValidator.Validate(full, Kit.Ctx()).Ok);
        var v = ConversationPlanValidator.Validate(Without(full, "confidence"), Kit.Ctx());
        Assert.False(v.Ok);
        Assert.Equal("confidence", PlanReplyShapes.FieldOf(v.Reason));
        Assert.Null(ModelConversationPlanner.Assess(Without(full, "confidence"), Kit.Ctx()).Plan);   // the normaliser never invents it either
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"0.9\"")]
    [InlineData("\"high\"")]
    [InlineData("1.5")]
    [InlineData("-0.1")]
    [InlineData("true")]
    public void A_confidence_that_is_not_a_number_in_0_1_is_never_a_plan(string value)
    {
        var raw = With(ActOpenDownloads(), "confidence", JsonNode.Parse(value));
        Assert.False(ConversationPlanValidator.Validate(raw, Kit.Ctx()).Ok);
        Assert.Null(ModelConversationPlanner.Assess(raw, Kit.Ctx()).Plan);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.3)]
    [InlineData(0.59)]
    public async Task A_low_confidence_act_becomes_one_question_and_nothing_is_recorded_or_done(double confidence)
    {
        var log = new ListTriggerLog();
        var engine = new ConversationEngine(new ModelConversationPlanner(Kit.Model(ActOpenDownloads(confidence))), log);
        var t = await engine.TurnAsync("downloads kholo", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Reply, t.Kind);
        Assert.True(t.IsClarifyingQuestion);
        Assert.Null(t.Action);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task At_the_threshold_the_act_goes_through_so_the_floor_is_exactly_the_documented_one()
    {
        var log = new ListTriggerLog();
        var engine = new ConversationEngine(new ModelConversationPlanner(Kit.Model(ActOpenDownloads(ConversationEngine.DefaultClarifyThreshold))), log);
        var t = await engine.TurnAsync("downloads kholo", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Act, t.Kind);
        Assert.Single(log.Entries);
    }

    [Fact]
    public async Task A_missing_confidence_on_the_hosting_budget_is_repaired_and_a_low_repaired_value_still_does_not_act()
    {
        var s = new Script(Without(ActOpenDownloads(), "confidence"), ActOpenDownloads(0.2));
        var log = new ListTriggerLog();
        var t = await new ConversationEngine(Hosting(s), log).TurnAsync("downloads kholo", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(2, s.Requests.Count);
        Assert.Equal(TurnKind.Reply, t.Kind);
        Assert.True(t.IsClarifyingQuestion);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public void A_missing_privacy_is_the_fail_safe_private_never_normal()
    {
        var v = ConversationPlanValidator.Validate(Without(Kit.Reply("english", "hi"), "privacy"), Kit.Ctx());
        Assert.True(v.Ok);
        Assert.Equal(PrivacyClass.Private, v.Packet!.Privacy);
        Assert.False(ConversationPlanValidator.Validate(With(Kit.Reply("english", "hi"), "privacy", "public"), Kit.Ctx()).Ok);
    }
}
