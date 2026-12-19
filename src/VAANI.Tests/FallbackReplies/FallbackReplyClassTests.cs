// Owner report 2026-12-15 (hosting brain unreachable on his profile): "tum kya kar sakte ho?" -> an internet offer for the sentence itself; "yes" ->
// "Mujhe pakka samajh nahi aaya ... Haan ya na?"; "nhi" -> the SAME question again; "it is your features?" -> "pichla sawal chhod diya aur kuch nahi
// kiya". Plus the examiner's case: an invalid planner action ended with a "hosting" line and the real task never started. One test class per
// failure CLASS, each with its negative case, in English / Hindi / Hinglish.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Reflex;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Models;
using VAANI.Tests.Actions;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.SelfBrainLadder;
using VAANI.Wiring.Actions;
using Xunit;

namespace VAANI.Tests.FallbackReplies;

public class ClosedAnswerTests
{
    [Theory]
    [InlineData("yes")] [InlineData("Yes!")] [InlineData("yesss")] [InlineData("ok")] [InlineData("okk")] [InlineData("okay vaani")] [InlineData("sure, go ahead")]
    [InlineData("haan")] [InlineData("haaan")] [InlineData("ha")] [InlineData("haan ji")] [InlineData("theek hai")] [InlineData("thik h")] [InlineData("ok kar do")]
    [InlineData("haan theek hai")] [InlineData("bilkul")] [InlineData("हाँ")] [InlineData("हां जी")] [InlineData("ठीक है")] [InlineData("जी हाँ, कर दो")]
    public void A_whole_yes_is_yes(string text) => Assert.Equal(ClosedAnswerKind.Yes, ClosedAnswer.Read(text));

    [Theory]
    [InlineData("no")] [InlineData("No.")] [InlineData("nooo")] [InlineData("nope")] [InlineData("cancel")] [InlineData("no thanks")] [InlineData("don't")]
    [InlineData("nahi")] [InlineData("nhi")] [InlineData("nahin")] [InlineData("na")] [InlineData("mat karo")] [InlineData("nahi rehne do")] [InlineData("abhi nahi")]
    [InlineData("नहीं")] [InlineData("नही")] [InlineData("मत करो")] [InlineData("नहीं, रहने दो")]
    public void A_whole_no_is_no(string text) => Assert.Equal(ClosedAnswerKind.No, ClosedAnswer.Read(text));

    [Theory]
    [InlineData("")] [InlineData("   ")] [InlineData("haan... nahi")] [InlineData("theek hai ruko")] [InlineData("ठीक है ruko")] [InlineData("haan par Chrome mein")]
    [InlineData("yes... on second thought, don't")] [InlineData("shayad")] [InlineData("it is your features?")] [InlineData("stop")] [InlineData("hmm pata nahi")]
    [InlineData("no idea what the capital of india is")]
    public void Anything_else_is_not_a_closed_answer(string text) => Assert.Null(ClosedAnswer.Read(text));
}

public class CapabilityQuestionTests
{
    [Theory]
    [InlineData("tum kya kar sakte ho?")] [InlineData("it is your features?")] [InlineData("what can you do")] [InlineData("What can you do, Vaani?")]
    [InlineData("what are your features")] [InlineData("what do you do")] [InlineData("kya kya kar sakti ho")] [InlineData("aapke features kya hain")]
    [InlineData("tumhari capabilities batao")] [InlineData("तुम क्या कर सकती हो?")] [InlineData("आपके फीचर्स क्या हैं")] [InlineData("आप क्या-क्या कर सकती हैं")]
    public void A_question_about_her_own_abilities_is_recognised(string text) => Assert.True(CapabilityQuestion.Matches(text), text);

    [Theory]
    [InlineData("what can you do with excel")] [InlineData("tum kya kar rahi ho")] [InlineData("tum kar sakti ho?")] [InlineData("features")] [InlineData("who are you")]
    [InlineData("open notepad")] [InlineData("can you")] [InlineData("what can I do about my wifi")] [InlineData("capital of india kya hai")] [InlineData("")]
    [InlineData("yes")] [InlineData("मौसम क्या है")]
    public void Other_sentences_are_not(string text) => Assert.False(CapabilityQuestion.Matches(text), text);
}

public class CapabilityAnswerTests
{
    private static readonly LanguageCode[] Langs = { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish };

    [Theory]
    [InlineData(LanguageCode.English)] [InlineData(LanguageCode.Hindi)] [InlineData(LanguageCode.Hinglish)]
    public void Only_actions_with_a_handler_here_are_named_grouped_truthfully_in_the_persons_language(LanguageCode l)
    {
        var (screen, spoken) = CapabilityAnswer.Build(new[] { "get_time", "open_app", "web_search", "settings_get" }, l);
        // the handlers that exist are named
        Assert.Contains(l switch { LanguageCode.English => "open apps", LanguageCode.Hindi => "ऐप", _ => "apps" }, screen);
        Assert.Contains(l switch { LanguageCode.English => "search the internet", LanguageCode.Hindi => "इंटरनेट", _ => "internet par" }, screen);
        // what has no handler is NOT promised (no camera, mail, code or self-update handler was given)
        Assert.DoesNotContain("CCTV", screen);
        Assert.DoesNotContain("Outlook", screen);
        Assert.DoesNotContain(l == LanguageCode.Hindi ? "कोड बदलना और टेस्ट" : l == LanguageCode.English ? "change and test code" : "code badalna aur test", screen);
        Assert.DoesNotContain(l == LanguageCode.English ? "my own code" : l == LanguageCode.Hindi ? "अपना कोड" : "apna code", screen);
        // she says she is an AI, in the female first person, in the right script
        Assert.Contains("AI", screen);
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(screen));
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(spoken));
        Assert.Equal(l == LanguageCode.Hindi, screen.Any(c => c >= 'ऀ' && c <= 'ॿ'));
        Assert.False(ReplyScript.Violates(screen, l), screen);
        Assert.True(spoken.Length < screen.Length);
    }

    [Fact]
    public void A_handler_the_catalogue_does_not_know_is_never_advertised_and_the_stop_orders_are_always_there()
    {
        var (screen, _) = CapabilityAnswer.Build(new[] { "teleport_user" }, LanguageCode.English);
        Assert.DoesNotContain("teleport", screen);
        Assert.Contains("stop everything", screen);
    }

    [Fact]
    public void Every_catalogue_action_is_in_exactly_one_group_line_or_is_a_known_stop_order()
    {
        // a new catalogue action without a line here would silently never be named: this test makes that visible
        var all = ActionCatalog.All.Concat(ActionCatalog.Contextual).Select(a => a.Name).ToList();
        var (everything, _) = CapabilityAnswer.Build(all, LanguageCode.English);
        foreach (var name in all.Where(n => n is not ("cctv_remove" or "cctv_forget")))
        {
            var (one, _) = CapabilityAnswer.Build(new[] { name }, LanguageCode.English);
            var (none, _) = CapabilityAnswer.Build(Array.Empty<string>(), LanguageCode.English);
            Assert.True(one.Length > none.Length || CapabilityAnswer.BuiltIn.Contains(name), "not named in the capability answer: " + name);
        }
        Assert.Contains("CCTV", everything);
    }
}

public class LookupShapeTests
{
    [Theory]
    [InlineData("capital of india")] [InlineData("modi ki umar kitni hai")] [InlineData("aaj delhi ka mausam kaisa hai")] [InlineData("bharat ki rajdhani kaunsi hai bata do")]
    [InlineData("who won the world cup in 2011")] [InlineData("दिल्ली का मौसम कैसा है")]
    public void A_question_about_the_world_may_be_offered_the_internet(string text) => Assert.True(LookupShape.MayBeWebLookup(text), text);

    [Theory]
    [InlineData("tum kya kar sakte ho?")] [InlineData("it is your features?")] [InlineData("yes")] [InlineData("nhi")] [InlineData("mera wifi password kya hai")]
    [InlineData("kal ki meeting kab hai yaad hai tumhe")] [InlineData("notepad kholo")] [InlineData("open chrome")] [InlineData("hello")] [InlineData("what is my ip")]
    [InlineData("तुम क्या कर सकती हो")] [InlineData("मेरी फ़ाइल कहाँ है")] [InlineData("")]
    public void A_sentence_about_her_or_the_person_a_bare_answer_or_an_order_is_never_offered_the_internet(string text) =>
        Assert.False(LookupShape.MayBeWebLookup(text), text);
}

public class NoBrainLadderTests
{
    private static RecordingPlanner Down(string error = PlannerErrors.ModelFailed) => new(null, error);

    [Theory]
    [InlineData(LanguageCode.English)] [InlineData(LanguageCode.Hindi)] [InlineData(LanguageCode.Hinglish)]
    public async Task The_owners_sentence_with_no_brain_gets_the_plain_reason_and_the_fix_never_an_internet_offer(LanguageCode l)
    {
        var ladder = new BrainLadder(Down(), null, () => true);
        var r = await ladder.PlanAsync("tum kya kar sakte ho?", Kit.Ctx(l), CancellationToken.None);
        Assert.Null(r.Plan);
        Assert.Equal(new[] { "brain:unreachable", "selfbrain:missing", "nothing" }, r.LadderSteps);
        Assert.Equal(LadderReplies.NoBrain(l, BrainMiss.Unreachable, SelfBrainCallFailure.NotInstalled), r.DegradedReply);
        Assert.Contains("Settings > Brain", r.DegradedReply);
    }

    [Fact]
    public async Task Negative_a_real_lookup_question_still_gets_the_internet_offer()
    {
        var r = await new BrainLadder(Down(), null, () => true).PlanAsync("capital of india kya hai", Kit.Ctx(LanguageCode.Hinglish), CancellationToken.None);
        Assert.Equal(SelfBrainNames.WebSearch, r.Plan!.Action!.Action);
        Assert.True(r.Plan.MustConfirm);
        Assert.Equal("web:offered", r.LadderSteps[^1]);
    }

    public static IEnumerable<object[]> Lines()
    {
        var seen = new HashSet<string>();
        foreach (var l in new[] { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish })
            foreach (var m in Enum.GetValues<BrainMiss>())
                foreach (var f in new SelfBrainCallFailure?[] { SelfBrainCallFailure.NotInstalled, SelfBrainCallFailure.NotEnoughMemory })
                    if (seen.Add(LadderReplies.NoBrain(l, m, f))) yield return new object[] { l, LadderReplies.NoBrain(l, m, f) };
    }

    [Theory]
    [MemberData(nameof(Lines))]
    public void Every_no_brain_line_is_one_question_female_in_its_script_names_the_fix_and_what_she_can_still_do(LanguageCode l, string line)
    {
        Assert.Equal(1, line.Count(c => c == '?'));
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(line));
        Assert.Equal(l == LanguageCode.Hindi, line.Any(c => c >= 'ऀ' && c <= 'ॿ'));
        Assert.Contains("Settings > Brain", line);
        Assert.Contains(l switch { LanguageCode.English => "time", LanguageCode.Hindi => "समय", _ => "time" }, line);
        Assert.True(line.Length <= 260, line);
    }

    [Theory]
    [InlineData(LanguageCode.English)] [InlineData(LanguageCode.Hindi)] [InlineData(LanguageCode.Hinglish)]
    public void An_unusable_brain_answer_is_never_said_as_a_connection_problem(LanguageCode l)
    {
        string[] marks = { "reach", "पहुँच", "pahunch" };
        foreach (var m in marks)
        {
            Assert.DoesNotContain(m, LadderReplies.BrainMissed(l, BrainMiss.Unusable));
            Assert.DoesNotContain(m, LadderReplies.BrainToSelf(l, BrainMiss.Unusable));
        }
        // negative: a real connection miss still says that the brain could not be reached
        Assert.Contains(l == LanguageCode.Hindi ? "पहुँच" : l == LanguageCode.English ? "reach" : "pahunch", LadderReplies.BrainMissed(l, BrainMiss.Unreachable));
    }
}

public class CapabilityEngineTests
{
    [Theory]
    [InlineData(LanguageCode.English, "it is your features?")] [InlineData(LanguageCode.Hindi, "तुम क्या कर सकती हो?")] [InlineData(LanguageCode.Hinglish, "tum kya kar sakte ho?")]
    public async Task The_question_is_answered_from_the_handlers_with_no_planner_call(LanguageCode l, string text)
    {
        var planner = new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(null, PlannerErrors.ModelFailed)));
        var engine = new ConversationEngine(planner, new ListTriggerLog()) { CapabilityAnswer = lang => CapabilityAnswer.Build(new[] { "open_app" }, lang) };
        var r = await engine.TurnAsync(text, Kit.Ctx(l));
        Assert.Equal(0, planner.Calls);
        Assert.Equal(TurnOutcomeBy.Reflex, r.By);
        Assert.False(r.Degraded);
        Assert.Equal(CapabilityAnswer.Build(new[] { "open_app" }, l).Screen, r.ReplyText);
        Assert.NotNull(r.SpokenText);
    }

    [Fact]
    public async Task Negative_a_task_sentence_still_goes_to_the_planner()
    {
        var planner = new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(null, PlannerErrors.ModelFailed)));
        var engine = new ConversationEngine(planner, new ListTriggerLog()) { CapabilityAnswer = lang => CapabilityAnswer.Build(new[] { "open_app" }, lang) };
        await engine.TurnAsync("what can you do with excel", Kit.Ctx(LanguageCode.English));
        Assert.Equal(1, planner.Calls);
    }
}

public class ConfirmWithoutBrainTests
{
    private static ConfirmationResolver Down() => new((_, _) => throw new HttpRequestException("hosting unreachable"));

    [Theory]
    [InlineData("yes", ConfirmAnswerKind.Confirm)] [InlineData("haan", ConfirmAnswerKind.Confirm)] [InlineData("ha", ConfirmAnswerKind.Confirm)] [InlineData("ok", ConfirmAnswerKind.Confirm)]
    [InlineData("theek hai", ConfirmAnswerKind.Confirm)] [InlineData("हाँ", ConfirmAnswerKind.Confirm)]
    [InlineData("nhi", ConfirmAnswerKind.Deny)] [InlineData("nahi", ConfirmAnswerKind.Deny)] [InlineData("no", ConfirmAnswerKind.Deny)] [InlineData("cancel", ConfirmAnswerKind.Deny)]
    [InlineData("नहीं", ConfirmAnswerKind.Deny)]
    public async Task With_the_brain_down_a_closed_answer_is_read_as_that_answer(string text, ConfirmAnswerKind expected)
    {
        var a = await Down().ResolveAsync("Internet par \"x\" dhoondh loon?", text, default);
        Assert.Equal(expected, a.Kind);
        Assert.Equal(ConfirmationResolver.ClosedAnswerError, a.Error);
    }

    [Theory]
    [InlineData("it is your features?")] [InlineData("haan par Chrome mein")] [InlineData("tum kya kar sakte ho")]
    public async Task With_the_brain_down_anything_else_is_a_new_request_not_another_yes_no_question(string text)
    {
        var a = await Down().ResolveAsync("q", text, default);
        Assert.Equal(ConfirmAnswerKind.Unrelated, a.Kind);
        Assert.Equal(ConfirmationResolver.ModelUnavailableError, a.Error);
    }

    [Fact]
    public async Task Negative_a_working_model_still_decides_even_for_a_closed_word()
    {
        var r = new ConfirmationResolver((_, _) => Task.FromResult("{\"answer\":\"deny\",\"confidence\":0.9}"));
        Assert.Equal(ConfirmAnswerKind.Deny, (await r.ResolveAsync("q", "haan", default)).Kind);
    }

    /// <summary>The device actions with the confirmation model DOWN (the hosting brain unreachable, as on the owner's PC).</summary>
    private sealed class DownRig
    {
        public readonly DeviceRig Dev = new();
        public readonly ListAudit Audit = new();
        public readonly TurnExecutor Exec;
        public DownRig()
        {
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 11, 0, 0, TimeSpan.FromHours(5.5)));
            Exec = new TurnExecutor(new ActionPorts(DeviceActionHandlers.Create(Dev.Ports, clock).ToList(), null, null, null, null),
                new VAANI.Security.PermissionManager(new VAANI.Security.NonDestructiveGuard()), (_, _) => throw new HttpRequestException("hosting unreachable"), clock) { Audit = Audit };
        }
    }

    private static TurnResult LadderOffer(string target) =>
        new(TurnKind.Act, LanguageCode.Hinglish, null, new ActionRequest("open_website", target, new Dictionary<string, string>()), null, null,
            new Trigger(TriggerSource.UserWords, "the person's words"), "no brain understood the sentence: offered, asked first", TurnOutcomeBy.SelfBrain, false, null, null, null)
        { MustConfirm = true, LadderSteps = new[] { "brain:unreachable", "selfbrain:missing", "web:offered" } };

    [Fact]
    public async Task A_no_clears_the_offer_and_the_same_fallback_offer_is_not_made_again()
    {
        var rig = new DownRig();
        var first = await rig.Exec.ExecuteAsync(LadderOffer("https://some-new-shop.example"), "t1", CancellationToken.None);
        Assert.True(first.NeedsConfirmation);
        var no = await rig.Exec.TryResolvePendingAsync("nhi", CancellationToken.None);
        Assert.True(no.Handled);
        Assert.False(rig.Exec.HasPending);
        Assert.Empty(rig.Dev.Shell.Calls);

        var again = await rig.Exec.ExecuteAsync(LadderOffer("https://some-new-shop.example"), "t2", CancellationToken.None);
        Assert.False(again.NeedsConfirmation);
        Assert.False(rig.Exec.HasPending);
        Assert.Contains("dobara nahi pooch rahi", again.SpokenReply);
        Assert.Contains(rig.Audit.Rows, x => x.Outcome == "not_offered_again");
    }

    [Fact]
    public async Task Negative_the_persons_own_request_or_another_target_is_still_asked()
    {
        var rig = new DownRig();
        await rig.Exec.ExecuteAsync(LadderOffer("https://some-new-shop.example"), "t1", CancellationToken.None);
        await rig.Exec.TryResolvePendingAsync("no", CancellationToken.None);
        var other = await rig.Exec.ExecuteAsync(LadderOffer("https://another-shop.example"), "t2", CancellationToken.None);
        Assert.True(other.NeedsConfirmation);
        await rig.Exec.TryResolvePendingAsync("nahi", CancellationToken.None);
        var own = await rig.Exec.ExecuteAsync(ExecRig.Act("open_website", "https://some-new-shop.example"), "t3", CancellationToken.None);
        Assert.True(own.NeedsConfirmation);   // the planner understood the person's own request: asked as usual
    }

    [Fact]
    public async Task A_yes_with_the_brain_down_runs_the_offer_she_just_made_once()
    {
        var rig = new DownRig();
        await rig.Exec.ExecuteAsync(LadderOffer("https://some-new-shop.example"), "t1", CancellationToken.None);
        var yes = await rig.Exec.TryResolvePendingAsync("yes", CancellationToken.None);
        Assert.True(yes.Handled);
        Assert.Single(rig.Dev.Shell.Calls);
        Assert.False(rig.Exec.HasPending);
    }

    [Theory]
    [InlineData(LanguageCode.English, "ask me again")] [InlineData(LanguageCode.Hindi, "फिर से कहिए")] [InlineData(LanguageCode.Hinglish, "phir se boliye")]
    public async Task A_question_given_up_after_unclear_answers_says_what_she_can_do_next(LanguageCode l, string next)
    {
        var rig = new ExecRig();
        for (var i = 0; i < 6; i++) rig.Confirm.Enqueue("{\"answer\":\"confirm\",\"confidence\":0.3}");
        var held = await rig.Exec.ExecuteAsync(ExecRig.Act("open_website", "https://some-new-shop.example", l) with { MustConfirm = true }, "t1", CancellationToken.None);
        Assert.True(held.NeedsConfirmation);
        PendingResolution last = PendingResolution.NotHandled;
        for (var i = 0; i < 6 && rig.Exec.HasPending; i++) last = await rig.Exec.TryResolvePendingAsync("hmm well", CancellationToken.None);
        Assert.False(rig.Exec.HasPending);
        Assert.Empty(rig.Dev.Shell.Calls);
        var said = last.Outcome!.ActFailure ?? last.Outcome.SpokenReply ?? "";
        Assert.Contains(next, said);
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(said));
    }
}

public class InvalidActionRetryTests
{
    private static Func<ModelRequest, CancellationToken, Task<string>> Sequence(List<ModelRequest> seen, params string[] answers)
    {
        var i = 0;
        return (r, _) => { lock (seen) seen.Add(r); return Task.FromResult(answers[Math.Min(i++, answers.Length - 1)]); };
    }

    [Fact]
    public async Task An_invalid_action_is_asked_once_more_with_the_validation_error_and_the_fixed_plan_is_used()
    {
        var seen = new List<ModelRequest>();
        var planner = new ModelConversationPlanner(Sequence(seen, Kit.Act("hinglish", "launch_app", "notepad"), Kit.Act("hinglish", "open_app", "notepad")), TimeSpan.FromSeconds(60)) { RetryOnUnusable = true };
        var r = await new ConversationEngine(planner, new ListTriggerLog()).TurnAsync("notepad chalu karo", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(2, seen.Count);
        Assert.Contains("launch_app", seen[1].Prompt);           // the validation error is named in the second request
        Assert.Contains("unknown_action", seen[1].Prompt);
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal("open_app", r.Action!.Action);
    }

    [Theory]
    [InlineData(LanguageCode.English, "english")] [InlineData(LanguageCode.Hindi, "hindi")] [InlineData(LanguageCode.Hinglish, "hinglish")]
    public async Task Still_invalid_after_the_retry_she_says_so_honestly_never_a_hosting_line(LanguageCode l, string wire)
    {
        var seen = new List<ModelRequest>();
        var planner = new ModelConversationPlanner(Sequence(seen, Kit.Act(wire, "send_sms", "bank")), TimeSpan.FromSeconds(60)) { RetryOnUnusable = true };
        var engine = new ConversationEngine(new BrainLadder(planner, null, () => true), new ListTriggerLog());
        var r = await engine.TurnAsync("bank ko sms bhejo", Kit.Ctx(l));
        Assert.Equal(2, seen.Count);
        Assert.Equal(ConversationErrors.ActionRejected, r.Error);
        Assert.Equal(ConversationReplies.CannotDoYet(l), r.ReplyText);
        Assert.Null(r.LeadIn);
        Assert.DoesNotContain("osting", r.ReplyText);
    }

    [Fact]
    public async Task An_unusable_brain_answer_with_an_offered_action_for_the_sentence_starts_that_action_after_a_yes()
    {
        var planner = new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(null, PlannerErrors.Invalid) { Shape = "no_json" }));
        var engine = new ConversationEngine(new BrainLadder(planner, null, () => false), new ListTriggerLog())
        {
            RejectedActRescue = _ => new ActionRequest("read_document", @"C:\Users\me\notes.txt", new Dictionary<string, string>()),
        };
        var r = await engine.TurnAsync(@"C:\Users\me\notes.txt padh kar summary do", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal("read_document", r.Action!.Action);
        Assert.True(r.MustConfirm);
        Assert.Null(r.LeadIn);
        Assert.Equal("brain:unusable", r.LadderSteps[0]);
    }

    [Fact]
    public async Task Negative_without_an_offered_action_the_unusable_answer_ends_with_one_question_and_no_hosting_blame()
    {
        var planner = new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(null, PlannerErrors.Invalid) { Shape = "no_json" }));
        var r = await new ConversationEngine(new BrainLadder(planner, null, () => false), new ListTriggerLog()).TurnAsync("kuch karo", Kit.Ctx(LanguageCode.English));
        Assert.True(r.IsClarifyingQuestion);
        Assert.DoesNotContain("hosting", (r.LeadIn ?? "") + r.ReplyText, StringComparison.OrdinalIgnoreCase);
    }
}
