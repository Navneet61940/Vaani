// Tester PC 2026-12-13: the planner's handling of an unusable reply - the one bounded retry (remote budget only), brain.unusable with the shape class
// (never the text), the raw head ONLY in support mode, the shape on the turn result, the Brain note, and the hosting's 4,000-character system cut.
using System.Text.Json.Nodes;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Diagnostics;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Diagnostics;
using VAANI.Wiring.Models;
using Xunit;

namespace VAANI.Tests.BrainConversation;

/// <summary>Records support texts whatever the global support mode says (the planner's own gate is what is under test).</summary>
internal sealed class SupportCaptureLog : IVaaniLog
{
    public readonly List<(string Event, string Fields)> Lines = new();
    public readonly List<(string Event, IReadOnlyDictionary<string, string> Texts)> Support = new();
    public bool IsEnabled(KLogLevel level) => true;
    public void Write(KLogLevel level, string eventName, object? fields = null, Exception? error = null)
    { lock (Lines) Lines.Add((eventName, fields is null ? "" : System.Text.Json.JsonSerializer.Serialize(fields))); }
    public void WriteSupportText(string eventName, object? fields, IReadOnlyDictionary<string, string> texts) { lock (Support) Support.Add((eventName, texts)); }
    public ITurnScope BeginTurn(string kind) => NullVaaniLog.Instance.BeginTurn(kind);
}

public sealed class PlannerUnusableReplyTests
{
    private const string Sentinel = "SENTINEL-RAW-REPLY-1213";
    private static readonly TimeSpan Remote = TimeSpan.FromSeconds(90);

    private sealed class Script
    {
        private readonly Queue<string> _answers;
        public readonly List<ModelRequest> Requests = new();
        public string? Finish, Model = "qwen4-35b-a3b";
        public Script(params string[] answers) => _answers = new Queue<string>(answers);
        public Task<string> Call(ModelRequest r, CancellationToken ct)
        {
            lock (Requests) Requests.Add(r);
            var a = _answers.Count > 1 ? _answers.Dequeue() : _answers.Peek();
            ModelReplyCapture.Report(Finish ?? "stop", Model, "local-test", string.IsNullOrWhiteSpace(a));
            if (string.IsNullOrWhiteSpace(a)) throw new InvalidOperationException("The model answered with empty text.");
            return Task.FromResult(a);
        }
    }

    private static ModelConversationPlanner RemotePlanner(Script s, bool support = false) =>
        new(s.Call, () => Remote) { SupportModeOn = () => support };

    [Fact]
    public async Task On_a_remote_budget_an_unusable_reply_gets_ONE_retry_with_the_reminder_and_the_same_system_prompt()
    {
        var s = new Script("I think you want the time.", Kit.Reply("hinglish", "Abhi saat baje hain."));
        var r = await RemotePlanner(s).PlanAsync("abhi kya time hua hai", Kit.Ctx(), CancellationToken.None);
        Assert.NotNull(r.Plan);
        Assert.Equal(2, r.Attempts);
        Assert.Equal(2, s.Requests.Count);
        Assert.Equal(s.Requests[0].System, s.Requests[1].System);
        Assert.StartsWith(ConversationPrompt.RetryReminder, s.Requests[1].Prompt);
        Assert.EndsWith(s.Requests[0].Prompt, s.Requests[1].Prompt);   // the sentence stays the last thing the model reads
    }

    [Fact]
    public async Task The_retry_is_bounded_to_one_and_a_still_unusable_reply_stays_a_degraded_turn_with_its_shape()
    {
        var s = new Script("still prose, no json at all");
        var engine = new ConversationEngine(RemotePlanner(s), new ListTriggerLog());
        var t = await engine.TurnAsync("kal ki meeting ke baare mein batao", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(2, s.Requests.Count);
        Assert.True(t.Degraded);
        Assert.Equal(PlannerErrors.Invalid, t.Error);
        Assert.Equal(PlanReplyShapes.NoJson, t.UnusableShape);
        Assert.Equal(ConversationReplies.Degraded(LanguageCode.Hinglish), t.ReplyText);
    }

    [Fact]
    public async Task A_local_12_s_brain_keeps_one_call_per_turn_and_an_explicit_off_switch_also_means_one_call()
    {
        var s1 = new Script("garbage");
        Assert.Equal(PlannerErrors.Invalid, (await new ModelConversationPlanner(s1.Call).PlanAsync("x", Kit.Ctx(), CancellationToken.None)).Error);
        Assert.Single(s1.Requests);
        var s2 = new Script("garbage");
        await new ModelConversationPlanner(s2.Call, () => Remote) { RetryOnUnusable = false }.PlanAsync("x", Kit.Ctx(), CancellationToken.None);
        Assert.Single(s2.Requests);
    }

    [Fact]
    public async Task A_reasoning_preamble_is_rescued_without_a_retry_and_logged_as_rescued()
    {
        var log = new RecordingLog();
        var s = new Script("The person asks the time; answer briefly.\n\n" + Kit.Reply("english", "It is seven."));
        PlannerResult r;
        using (VaaniLog.Capture(log)) r = await RemotePlanner(s).PlanAsync("what time is it", Kit.Ctx(), CancellationToken.None);
        Assert.NotNull(r.Plan);
        Assert.True(r.Rescued);
        Assert.Equal(PlanReplyShapes.ProseThenJson, r.Shape);
        Assert.Single(s.Requests);
        var e = Assert.Single(log.Named("brain.unusable"));
        Assert.True(e.Fields!["rescued"]!.GetValue<bool>());
        Assert.Equal(PlanReplyShapes.ProseThenJson, e.Fields["shape"]!.GetValue<string>());
    }

    [Fact]
    public async Task Brain_unusable_carries_shape_length_finish_reason_and_model_and_never_the_raw_text_outside_support_mode()
    {
        var log = new RecordingLog();
        var raw = "Okay " + Sentinel + " {\"kind\":\"reply\",\"language\":\"english\",\"reply\":\"" + Sentinel;
        var s = new Script(raw) { Finish = "length" };
        using (VaaniLog.Capture(log)) await RemotePlanner(s, support: false).PlanAsync("hello " + Sentinel, Kit.Ctx(), CancellationToken.None);
        var lines = log.Named("brain.unusable");
        Assert.Equal(2, lines.Count);   // first reply + the one retry
        Assert.Equal(PlanReplyShapes.TruncatedJson, lines[0].Fields!["shape"]!.GetValue<string>());
        Assert.Equal(raw.Length, lines[0].Fields!["length"]!.GetValue<int>());
        Assert.Equal("length", lines[0].Fields!["finish_reason"]!.GetValue<string>());
        Assert.Equal("qwen4-35b-a3b", lines[0].Fields!["model"]!.GetValue<string>());
        Assert.True(lines[0].Fields!["retried"]!.GetValue<bool>());
        Assert.False(lines[1].Fields!["retried"]!.GetValue<bool>());
        foreach (var e in log.Entries) Assert.DoesNotContain(Sentinel, e.Fields?.ToJsonString() ?? "");
        Assert.Empty(log.SupportTexts);

        var cap = new SupportCaptureLog();
        using (VaaniLog.Capture(cap)) await RemotePlanner(new Script(raw), support: false).PlanAsync("x", Kit.Ctx(), CancellationToken.None);
        Assert.Empty(cap.Support);   // the planner itself never even asks for a support line while support mode is off
        Assert.All(cap.Lines, l => Assert.DoesNotContain(Sentinel, l.Fields));
    }

    [Fact]
    public async Task In_support_mode_only_the_first_400_characters_go_to_the_support_text_log()
    {
        var cap = new SupportCaptureLog();
        var raw = "Prose " + Sentinel + " " + new string('y', 900);
        using (VaaniLog.Capture(cap)) await RemotePlanner(new Script(raw), support: true).PlanAsync("x", Kit.Ctx(), CancellationToken.None);
        Assert.Equal(2, cap.Support.Count);
        var head = cap.Support[0].Texts["raw_head"];
        Assert.Equal(ModelConversationPlanner.SupportRawChars, head.Length);
        Assert.StartsWith("Prose " + Sentinel, head);
        Assert.All(cap.Lines, l => Assert.DoesNotContain(Sentinel, l.Fields));   // the normal lines still never carry it
    }

    [Fact]
    public async Task An_empty_reply_is_the_shape_empty_and_gets_the_one_retry()
    {
        var s = new Script("", Kit.Reply("english", "Here I am."));
        var r = await RemotePlanner(s).PlanAsync("hello", Kit.Ctx(), CancellationToken.None);
        Assert.NotNull(r.Plan);
        Assert.Equal(2, s.Requests.Count);
        var s2 = new Script("");
        var r2 = await RemotePlanner(s2).PlanAsync("hello", Kit.Ctx(), CancellationToken.None);
        Assert.Equal(PlannerErrors.ModelFailed, r2.Error);
        Assert.Equal(PlanReplyShapes.Empty, r2.Shape);
        Assert.Equal(2, s2.Requests.Count);
    }

    [Fact]
    public async Task The_shape_class_goes_on_the_turn_summary()
    {
        var log = new RecordingLog();
        using (VaaniLog.Capture(log))
        using (VaaniLog.BeginTurn("typed"))
            await RemotePlanner(new Script("[" + Kit.Reply("english", "x") + "]")).PlanAsync("x", Kit.Ctx(), CancellationToken.None);
        var turn = Assert.Single(log.Turns);
        Assert.Equal(PlanReplyShapes.ArrayNotObject, turn.Extra["brain_unusable"]);
        Assert.Equal(2, turn.Extra["planner_attempts"]);
    }

    [Fact]
    public void The_brain_note_names_the_shape_class_and_keeps_the_old_words_without_one()
    {
        var withShape = new BrainUnavailable(BrainReasonClass.BrainFailed, BrainFailureKind.BadResponse, null, "openrouter") { Shape = "schema_invalid:confidence" };
        var note = BrainNoteText.Note(withShape, UiLanguage.English);
        Assert.Contains("the answer was not in the format I need (schema_invalid:confidence)", note);
        var old = BrainNoteText.Note(withShape with { Shape = null }, UiLanguage.English);
        Assert.Contains("its answer could not be used", old);
        Assert.Contains("(prose_then_json)", BrainNoteText.Note(withShape with { Shape = "prose_then_json" }, UiLanguage.Hinglish));
        Assert.Contains("(prose_then_json)", BrainNoteText.Note(withShape with { Shape = "prose_then_json" }, UiLanguage.Hindi));
    }

    [Fact]
    public void The_diagnoser_puts_the_turns_shape_on_the_reason()
    {
        var d = new BrainReasonDiagnoser(new BrainCallOutcomes());
        var mark = d.Mark();
        var turn = new TurnResult(VAANI.Brain.Conversation.TurnKind.Reply, LanguageCode.English, "x", null, null, null, null, null, TurnOutcomeBy.Rules, true, PlannerErrors.Invalid, null, null)
        { UnusableShape = PlanReplyShapes.ProseThenJson };
        var why = d.Diagnose(turn, mark)!;
        Assert.Equal(BrainFailureKind.BadResponse, why.Failure);
        Assert.Equal(PlanReplyShapes.ProseThenJson, why.Shape);
    }
}
