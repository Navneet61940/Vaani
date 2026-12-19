// Triage (owner 2026-12-17): small questions answered by the small model, everything else goes on to the normal chain. Negative cases decide it: a live fact, an act, a
// big task, an unreadable / wrong-script / too slow / failing answer must NEVER be answered locally.
using VAANI.Brain.Conversation;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests.LiveMode;

public class TriagePlannerTests
{
    private sealed class Chain(string name) : IConversationPlanner
    {
        public int Calls;
        public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct)
        {
            Calls++;
            var p = new ConversationPlanPacket(TurnKind.Reply, LanguageCode.Hinglish, name, null, null, null, 0.9, false, "", PrivacyClass.Private, false, "test");
            return Task.FromResult(new PlannerResult(p, null));
        }
    }

    private static (TriagePlanner Planner, Chain Act, Chain Other) Make(Func<SelfBrainRequest, CancellationToken, Task<string>> triage)
    {
        var a = new Chain("act"); var o = new Chain("other");
        return (new TriagePlanner(triage, a, o), a, o);
    }
    private static ConversationContext Ctx(LanguageCode l = LanguageCode.Hinglish) => ConversationContext.Empty with { LanguageHint = l };
    private static string J(string kind, string reply, string lang = "hinglish") => $"{{\"kind\":\"{kind}\",\"reply\":\"{reply}\",\"language\":\"{lang}\"}}";

    [Fact]
    public async Task A_small_question_is_answered_by_the_small_model_and_no_chain_runs()
    {
        var (p, a, o) = Make((_, _) => Task.FromResult(J("small", "India ki capital New Delhi hai.")));
        var r = await p.PlanAsync("india ki capital kya hai", Ctx(), default);
        Assert.Equal("India ki capital New Delhi hai.", r.Plan!.ReplyText);
        Assert.Equal(0, a.Calls + o.Calls);
        Assert.Equal(SelfBrainNames.By, r.Plan.By);
    }

    [Theory]
    [InlineData("act", "act")] [InlineData("search", "act")] [InlineData("big", "other")]
    public async Task Act_search_and_big_never_get_a_local_answer(string kind, string chain)
    {
        var (p, a, o) = Make((_, _) => Task.FromResult(J(kind, "bitcoin 65000 hai")));   // even a reply the model wrote is dropped
        var r = await p.PlanAsync("x", Ctx(), default);
        Assert.Equal(chain, r.Plan!.ReplyText);
        Assert.Equal(1, a.Calls + o.Calls);
    }

    [Theory]
    [InlineData("")] [InlineData("not json")] [InlineData("{\"kind\":\"weird\",\"reply\":\"x\",\"language\":\"hinglish\"}")] [InlineData("{\"reply\":\"x\"}")]
    public async Task An_unreadable_decision_goes_to_the_old_chain(string raw)
    {
        var (p, a, o) = Make((_, _) => Task.FromResult(raw));
        var r = await p.PlanAsync("x", Ctx(), default);
        Assert.Equal("act", r.Plan!.ReplyText); Assert.Equal(1, a.Calls); Assert.Equal(0, o.Calls);
    }

    [Fact]
    public async Task A_failing_or_slow_model_goes_to_the_old_chain()
    {
        var (p, a, _) = Make((_, _) => throw new HttpRequestException("down"));
        Assert.Equal("act", (await p.PlanAsync("x", Ctx(), default)).Plan!.ReplyText); Assert.Equal(1, a.Calls);
        var a2 = new Chain("act"); var o2 = new Chain("other");
        var slow = new TriagePlanner(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return ""; }, a2, o2, TimeSpan.FromMilliseconds(80));
        Assert.Equal("act", (await slow.PlanAsync("x", Ctx(), default)).Plan!.ReplyText);
    }

    [Fact]
    public async Task A_small_reply_in_the_wrong_script_or_empty_goes_to_the_hosting_chain()
    {
        var (p, _, o) = Make((_, _) => Task.FromResult(J("small", "यह देवनागरी जवाब है जो हिंग्लिश सेटिंग में गलत है")));
        Assert.Equal("other", (await p.PlanAsync("x", Ctx(LanguageCode.Hinglish), default)).Plan!.ReplyText);
        var (p2, _, o2) = Make((_, _) => Task.FromResult(J("small", "")));
        Assert.Equal("other", (await p2.PlanAsync("x", Ctx(), default)).Plan!.ReplyText); Assert.Equal(1, o2.Calls);
    }

    [Fact]
    public async Task A_cancel_by_the_person_is_not_swallowed()
    {
        var (p, _, _) = Make(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return ""; });
        using var cts = new CancellationTokenSource(60);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => p.PlanAsync("x", Ctx(), cts.Token));
    }

    [Fact]
    public void The_prompt_forbids_answering_live_facts_and_the_request_carries_the_schema()
    {
        var r = TriagePrompt.Build("bitcoin ka rate", Ctx());
        Assert.Contains("NEVER answer these yourself", r.System);
        Assert.Contains("\"kind\"", r.JsonSchema);
        Assert.Contains("\"bitcoin ka rate\"", r.Prompt);
    }

    [Fact]
    public async Task The_confirmation_prompt_says_a_refusal_with_a_new_order_is_not_a_deny()
    {
        string? seen = null;
        var r = new VAANI.Wiring.Actions.ConfirmationResolver((req, _) => { seen = req.System; return Task.FromResult("{\"answer\":\"unrelated\",\"confidence\":0.9}"); });
        var ans = await r.ResolveAsync("Top News khol doon?", "nahi, tum mujhe padhke batao", default);
        Assert.Contains("nahi, tum padhke batao", seen);
        Assert.Equal(VAANI.Wiring.Actions.ConfirmAnswerKind.Unrelated, ans.Kind);
    }

    [Fact]
    public async Task Big_work_with_the_hosting_down_says_so_honestly_and_never_fakes_an_answer()
    {
        var a = new Chain("act"); var o = new Chain("other");
        var down = new HostingDown();
        var p = new TriagePlanner((_, _) => Task.FromResult(J("big", "")), a, o, bigPrimary: down);
        var r = await p.PlanAsync("ek app banao", Ctx(), default);
        Assert.Null(r.Plan);
        Assert.Contains("cloud brain", r.DegradedReply);
        Assert.Equal(0, a.Calls + o.Calls);
        // with the hosting up the hosting's plan is returned unchanged
        var up = new Chain("hosting");
        var p2 = new TriagePlanner((_, _) => Task.FromResult(J("big", "")), a, o, bigPrimary: up);
        Assert.Equal("hosting", (await p2.PlanAsync("ek app banao", Ctx(), default)).Plan!.ReplyText);
    }

    private sealed class HostingDown : IConversationPlanner
    {
        public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) => Task.FromResult(new PlannerResult(null, PlannerErrors.ModelFailed));
    }

    [Fact]
    public void Earlier_turns_are_never_given_to_the_triage_model()
    {
        var ctx = Ctx() with { Recent = new[] { new RecentTurn("person", "explain llm with draw pictures"), new RecentTurn("vaani", "LLM matlab...") } };
        Assert.DoesNotContain("draw pictures", TriagePrompt.Build("nahi, tum padhke batao", ctx).Prompt);
    }

    [Theory]
    [InlineData("{\n  \"kind\": \"big\",\n  \"reply\": \"Main ek chhota function likh kar de sakt", "big")]
    [InlineData("{\"kind\":\"act\",\"reply\":\"calculator", "act")]
    public void A_cut_off_answer_still_gives_a_not_small_kind(string raw, string kind) => Assert.Equal(kind, TriagePrompt.Parse(raw)?.Kind);

    [Fact]
    public void A_cut_off_small_answer_is_not_usable() => Assert.Null(TriagePrompt.Parse("{\"kind\":\"small\",\"reply\":\"India ki cap"));

    [Fact]
    public async Task A_short_follow_up_after_a_search_or_act_is_never_answered_by_the_small_model()
    {
        var kinds = new Queue<string>(new[] { "search", "small", "small" });
        var a = new Chain("act"); var o = new Chain("other");
        var p = new TriagePlanner((r, _) => Task.FromResult(r.System == TriagePrompt.RelationSystem ? "{\"relation\":\"reply\"}" : J(kinds.Dequeue(), "kuch bhi jawab")), a, o);
        await p.PlanAsync("top news batao", Ctx(), default);                                        // search -> other
        var asked = Ctx() with { Recent = new[] { new RecentTurn("vaani", "Top news ke liye web par dekh loon?") } };
        var r = await p.PlanAsync("nahi, tum padhke batao", asked, default);                       // short follow-up: inherits search
        Assert.Equal("act", r.Plan!.ReplyText);
        // a full new question is answered locally even right after a search
        var r2 = await p.PlanAsync("india ki capital kya hai batao mujhe please", Ctx(), default);
        Assert.Equal("kuch bhi jawab", r2.Plan!.ReplyText);
    }

    [Fact]
    public async Task The_follow_up_rule_expires()
    {
        var clock = new VAANI.Tests.Actions.FixedClock(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
        var kinds = new Queue<string>(new[] { "act", "small" });
        var a = new Chain("act"); var o = new Chain("other");
        var p = new TriagePlanner((r, _) => Task.FromResult(r.System == TriagePrompt.OwnSystem ? "{\"own\":\"yes\"}" : J(kinds.Dequeue(), "haan boliye")), a, o, time: clock);
        await p.PlanAsync("notepad kholo", Ctx(), default);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal("haan boliye", (await p.PlanAsync("tum kaun ho", Ctx(), default)).Plan!.ReplyText);
    }
}

// open list item 6 (2026-12-17): "usne kaha notepad kholo" opened Notepad. The small model decides (never a word list) whether the sentence is the person's own order;
// a sentence that REPORTS someone else's words, asks HOW, or is a story is held for the person's own yes. Negatives: the person's own order is unchanged.
public class ReportedOrderTriageTests
{
    private sealed class ActChain(TurnKind kind) : IConversationPlanner
    {
        public int Calls;
        public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct)
        {
            Calls++;
            var p = kind switch
            {
                TurnKind.Act => new ConversationPlanPacket(TurnKind.Act, LanguageCode.Hinglish, null, new ActionRequest("open_app", "notepad", new Dictionary<string, string>()), null, null, 0.9, false, "", PrivacyClass.Private, false, "test"),
                TurnKind.Work => new ConversationPlanPacket(TurnKind.Work, LanguageCode.Hinglish, null, null, null, null, 0.9, false, "", PrivacyClass.Private, false, "test"),
                _ => new ConversationPlanPacket(TurnKind.Reply, LanguageCode.Hinglish, "Word mein File > New dabaiye.", null, null, null, 0.9, false, "", PrivacyClass.Private, false, "test"),
            };
            return Task.FromResult(new PlannerResult(p, null));
        }
    }
    private sealed class Other : IConversationPlanner
    {
        public int Calls;
        public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) { Calls++; return Task.FromResult(new PlannerResult(null, PlannerErrors.ModelFailed)); }
    }
    private static string J(string kind) => $"{{\"kind\":\"{kind}\",\"reply\":\"\",\"language\":\"hinglish\"}}";
    private static ConversationContext Ctx() => ConversationContext.Empty with { LanguageHint = LanguageCode.Hinglish };

    [Fact]
    public async Task A_reported_order_is_planned_but_held_for_the_persons_own_yes_every_time()
    {
        var act = new ActChain(TurnKind.Act);
        var r = await new TriagePlanner((_, _) => Task.FromResult(J("reported")), act, new Other()).PlanAsync("usne kaha notepad kholo", Ctx(), default);
        Assert.Equal(TurnKind.Act, r.Plan!.Kind);
        Assert.Equal("notepad", r.Plan.Action!.Target);       // what was heard is kept, so the card names it
        Assert.True(r.Plan.MustConfirm);
        Assert.True(r.Plan.AlwaysAsk);
        Assert.Equal(1, act.Calls);
    }

    [Fact]
    public async Task Negative_the_persons_own_order_is_not_marked()
    {
        var r = await new TriagePlanner((_, _) => Task.FromResult(J("act")), new ActChain(TurnKind.Act), new Other()).PlanAsync("notepad kholo", Ctx(), default);
        Assert.Equal(TurnKind.Act, r.Plan!.Kind);
        Assert.False(r.Plan.AlwaysAsk);
        Assert.False(r.Plan.MustConfirm);                     // the act chain's own decision stays as it was
    }

    [Fact]
    public async Task Reported_work_is_never_started_she_asks_instead()
    {
        var r = await new TriagePlanner((_, _) => Task.FromResult(J("reported")), new ActChain(TurnKind.Work), new Other()).PlanAsync("boss ne bola report bana do", Ctx(), default);
        Assert.Equal(TurnKind.Reply, r.Plan!.Kind);
        Assert.Equal(LadderReplies.NotYourOrder(LanguageCode.Hinglish), r.Plan.ReplyText);
    }

    [Fact]
    public async Task A_how_to_question_read_as_reported_keeps_the_act_chains_plain_answer()
    {
        var r = await new TriagePlanner((_, _) => Task.FromResult(J("reported")), new ActChain(TurnKind.Reply), new Other()).PlanAsync("word mein nayi file kaise kholte hain", Ctx(), default);
        Assert.Equal("Word mein File > New dabaiye.", r.Plan!.ReplyText);
        Assert.False(r.Plan.AlwaysAsk);
    }

    [Fact]
    public void The_kind_is_parsed_also_from_a_cut_off_answer()
    {
        Assert.Equal("reported", TriagePrompt.Parse(J("reported"))?.Kind);
        Assert.Equal("reported", TriagePrompt.Parse("{\"kind\":\"reported\",\"reply\":\"Main")?.Kind);
    }

    [Fact]
    public void The_prompt_teaches_both_sides_and_the_schema_allows_the_kind()
    {
        Assert.Contains("didi bol rahi thi ki calculator khol do", TriagePrompt.System);   // reported
        Assert.Contains("maine kaha calculator kholo", TriagePrompt.System);               // own words repeated = an act
        Assert.Contains("\"reported\"", TriagePrompt.Schema);
        Assert.DoesNotContain("notepad", TriagePrompt.System, StringComparison.OrdinalIgnoreCase);   // the owner's sentence is not taught: the bench keeps it unseen
    }

    /// <summary>Not a check: writes the REAL triage and Live Mode prompts for tools/triage-bench (set VAANI_DUMP_TRIAGE_DIR and VAANI_TRIAGE_ROWS). Does nothing without them.</summary>
    [Fact]
    public void Dump_the_prompts_for_the_triage_bench_when_asked()
    {
        var dir = Environment.GetEnvironmentVariable("VAANI_DUMP_TRIAGE_DIR");
        var rows = Environment.GetEnvironmentVariable("VAANI_TRIAGE_ROWS");
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(rows) || !File.Exists(rows)) return;
        Directory.CreateDirectory(dir);
        var utf8 = new System.Text.UTF8Encoding(false);
        var opts = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        File.WriteAllText(Path.Combine(dir, "triage_system.txt"), TriagePrompt.System, utf8);
        File.WriteAllText(Path.Combine(dir, "triage_schema.json"), TriagePrompt.Schema, utf8);
        var triage = new List<string>(); var live = new List<string>(); var liveSystem = new Dictionary<string, string>();
        foreach (var line in File.ReadAllLines(rows).Where(l => l.Trim().Length > 0))
        {
            using var d = System.Text.Json.JsonDocument.Parse(line);
            var r = d.RootElement;
            var id = r.GetProperty("id").GetString()!; var text = r.GetProperty("text").GetString()!;
            var lang = Enum.Parse<LanguageCode>(r.GetProperty("lang").GetString()!, ignoreCase: true);
            var req = TriagePrompt.Build(text, ConversationContext.Empty with { LanguageHint = lang });
            triage.Add(System.Text.Json.JsonSerializer.Serialize(new { id, user = req.Prompt, max_tokens = req.MaxTokens }, opts));
            // Live Mode: nothing on the screen yet, no history, the sentence is the person's newest words (the real prompt builder, never re-implemented)
            liveSystem[lang.ToString().ToLowerInvariant()] = VAANI.Wiring.LiveMode.LivePrompt.System(lang);
            live.Add(System.Text.Json.JsonSerializer.Serialize(new { id, lang = lang.ToString().ToLowerInvariant(), max_tokens = VAANI.Wiring.LiveMode.LivePrompt.MaxTokens, user = VAANI.Wiring.LiveMode.LivePrompt.User(lang, null, Array.Empty<VAANI.Wiring.LiveMode.LiveHistoryItem>(), null, new[] { text }) }, opts));
        }
        File.WriteAllText(Path.Combine(dir, "triage_prompts.jsonl"), string.Join("\n", triage) + "\n", utf8);
        File.WriteAllText(Path.Combine(dir, "live_prompts.jsonl"), string.Join("\n", live) + "\n", utf8);
        foreach (var (l, sys) in liveSystem) File.WriteAllText(Path.Combine(dir, $"live_system_{l}.txt"), sys, utf8);
    }

    [Fact]
    public void The_live_mode_prompt_says_only_the_persons_own_order_is_done()
        => Assert.Contains("person's OWN order", VAANI.Wiring.LiveMode.LivePrompt.System(LanguageCode.Hinglish));
}

public class ExplainInChatRuleTests
{
    [Fact] public void The_planner_prompt_says_explanations_go_in_the_chat() => Assert.Contains("EXPLAIN IN THE CHAT", VAANI.Brain.Conversation.ConversationPrompt.System);
    [Fact] public void The_screen_brain_hands_topic_explanations_off() { Assert.Contains("Explaining a topic", VAANI.Brain.SelfBrain.ScreenBrainPrompt.System); Assert.Contains("handoff", VAANI.Brain.SelfBrain.ScreenBrainPrompt.System); }
    [Fact] public void The_triage_never_makes_an_explanation_an_act() => Assert.Contains("Explaining a topic or concept is NEVER act", TriagePrompt.System);
}

public class SelfFirstPlannerTests
{
    private sealed class Fixed(PlannerResult r) : IConversationPlanner { public int Calls; public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) { Calls++; return Task.FromResult(r); } }
    private static PlannerResult Ok(params string[] steps) => new(new ConversationPlanPacket(TurnKind.Reply, LanguageCode.Hinglish, "ok", null, null, null, 0.7, false, "", PrivacyClass.Private, false, SelfBrainNames.By), null) { LadderSteps = steps, LeadIn = "Hosting nahi mila" };

    [Fact]
    public async Task The_self_brain_answer_is_used_without_the_hosting_and_without_a_lead_in()
    {
        var self = new Fixed(Ok("brain:none", "selfbrain:search")); var full = new Fixed(Ok("x"));
        var r = await new SelfFirstPlanner(self, full).PlanAsync("top news batao", ConversationContext.Empty, default);
        Assert.Equal(0, full.Calls); Assert.Null(r.LeadIn);
    }

    [Theory] [InlineData("question")] [InlineData("nothing")] [InlineData("selfbrain:timeout")] [InlineData("selfbrain:unusable")]
    public async Task When_the_self_brain_cannot_help_the_hosting_ladder_takes_the_sentence(string last)
    {
        var self = new Fixed(Ok("brain:none", last)); var full = new Fixed(Ok("brain:ok"));
        await new SelfFirstPlanner(self, full).PlanAsync("top news batao", ConversationContext.Empty, default);
        Assert.Equal(1, full.Calls);
    }
}

public class ExplainGateTests
{
    private sealed class Chain(string name, string? action = null) : IConversationPlanner
    {
        public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) => Task.FromResult(new PlannerResult(new ConversationPlanPacket(action is null ? TurnKind.Reply : TurnKind.Act, LanguageCode.Hinglish, name, action is null ? null : new ActionRequest(action, "", new Dictionary<string, string>()), null, null, 0.7, false, "", PrivacyClass.Private, false, SelfBrainNames.By) { Why = "t" }, null));
    }

    private static Func<SelfBrainRequest, CancellationToken, Task<string>> Model(string kind, string about) => (r, _) =>
        Task.FromResult(r.System == TriagePrompt.ScreenSystem ? $"{{\"about\":\"{about}\"}}" : $"{{\"kind\":\"{kind}\",\"reply\":\"\",\"language\":\"hinglish\"}}");

    [Fact]
    public async Task A_topic_explanation_that_reached_the_screen_reader_goes_to_the_chat_chain()
    {
        var p = new TriagePlanner(Model("act", "a_topic"), new Chain("screen", "screen_explain"), new Chain("chat"));
        Assert.Equal("chat", (await p.PlanAsync("explain me llm with draw pictures", ConversationContext.Empty, default)).Plan!.ReplyText);
    }

    [Theory] [InlineData("the_screen")] [InlineData("unreadable")]
    public async Task A_real_screen_question_or_a_doubt_keeps_the_screen_reader(string about)
    {
        var p = new TriagePlanner(Model("act", about), new Chain("screen", "screen_explain"), new Chain("chat"));
        Assert.Equal("screen", (await p.PlanAsync("is screen par kya hai", ConversationContext.Empty, default)).Plan!.ReplyText);
    }

    [Fact]
    public async Task Other_screen_acts_are_never_second_guessed()
    {
        var p = new TriagePlanner(Model("act", "a_topic"), new Chain("screen", "window_arrange"), new Chain("chat"));
        Assert.Equal("screen", (await p.PlanAsync("sab windows grid mein", ConversationContext.Empty, default)).Plan!.ReplyText);
    }

    [Fact]
    public async Task A_short_sentence_after_an_act_is_a_new_question_not_a_follow_up()
    {
        var kinds = new Queue<string>(new[] { "act", "small" });
        var p = new TriagePlanner((r, _) => Task.FromResult(r.System == TriagePrompt.OwnSystem ? "{\"own\":\"yes\"}" : $"{{\"kind\":\"{kinds.Dequeue()}\",\"reply\":\"jawab\",\"language\":\"hinglish\"}}"), new Chain("screen"), new Chain("chat"));
        await p.PlanAsync("notepad kholo", ConversationContext.Empty, default);
        Assert.Equal("jawab", (await p.PlanAsync("gravity samjhao", ConversationContext.Empty, default)).Plan!.ReplyText);
    }
}

public class LiveKindTests
{
    private sealed class Boom : IConversationPlanner { public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) => throw new InvalidOperationException("no chain may run"); }

    [Theory] [InlineData("live_start")] [InlineData("live_stop")]
    public async Task Live_mode_sentences_become_the_catalogue_action_and_never_reach_the_screen_brain(string kind)
    {
        var p = new TriagePlanner((_, _) => Task.FromResult($"{{\"kind\":\"{kind}\",\"reply\":\"\",\"language\":\"hinglish\"}}"), new Boom(), new Boom());
        var r = await p.PlanAsync("live mode shuru karo", ConversationContext.Empty, default);
        Assert.Equal(kind, r.Plan!.Action!.Action); Assert.NotEqual(SelfBrainNames.By, r.Plan.By); Assert.False(r.Plan.MustConfirm); Assert.Equal(TurnKind.Act, r.Plan.Kind); Assert.NotNull(VAANI.Brain.Actions.ActionCatalog.Find(kind));
    }

    [Theory]
    [InlineData("multiply 17 by 4 in the calculator app")]
    [InlineData("document me heading likho")]
    public async Task An_order_that_works_inside_an_app_starts_Live_Mode_with_the_sentence_as_its_first_goal(string sentence)
    {
        var p = new TriagePlanner((r, _) => Task.FromResult(r.System == TriagePrompt.OwnSystem ? "{\"own\":\"yes\"}" : "{\"kind\":\"screen_task\",\"reply\":\"\",\"language\":\"hinglish\"}"), new Boom(), new Boom());
        var r = await p.PlanAsync(sentence, ConversationContext.Empty, default);
        Assert.Equal("live_start", r.Plan!.Action!.Action);
        Assert.Equal(sentence, r.Plan.Action.Args!["goal"]);
        Assert.False(r.Plan.MustConfirm); Assert.Equal(TurnKind.Act, r.Plan.Kind);
    }

    [Fact]
    public async Task Plain_live_start_carries_no_goal()
    {
        var p = new TriagePlanner((_, _) => Task.FromResult("{\"kind\":\"live_start\",\"reply\":\"\",\"language\":\"hinglish\"}"), new Boom(), new Boom());
        var r = await p.PlanAsync("live mode shuru karo", ConversationContext.Empty, default);
        Assert.False(r.Plan!.Action!.Args!.ContainsKey("goal"));
    }

    [Fact]
    public async Task A_short_sentence_after_live_start_is_not_a_follow_up()
    {
        var kinds = new Queue<string>(new[] { "live_start", "small" });
        var p = new TriagePlanner((r, _) => Task.FromResult(r.System == TriagePrompt.OwnSystem ? "{\"own\":\"yes\"}" : $"{{\"kind\":\"{kinds.Dequeue()}\",\"reply\":\"jawab\",\"language\":\"hinglish\"}}"), new Boom(), new Boom());
        await p.PlanAsync("live mode shuru karo", ConversationContext.Empty, default);
        Assert.Equal("jawab", (await p.PlanAsync("thank you", ConversationContext.Empty, default)).Plan!.ReplyText);
    }
}


public class FollowUpStructureTests
{
    private sealed class Chain(string n) : IConversationPlanner { public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) => Task.FromResult(new PlannerResult(new ConversationPlanPacket(TurnKind.Reply, LanguageCode.Hinglish, n, null, null, null, 0.7, false, "", PrivacyClass.Private, false, SelfBrainNames.By) { Why = "t" }, null)); }

    [Fact]
    public async Task A_short_fresh_question_after_a_search_is_NOT_a_follow_up_when_vaani_asked_nothing()
    {
        var kinds = new Queue<string>(new[] { "search", "small" });
        var p = new TriagePlanner((r, _) => Task.FromResult(r.System == TriagePrompt.OwnSystem ? "{\"own\":\"yes\"}" : $"{{\"kind\":\"{kinds.Dequeue()}\",\"reply\":\"seedha jawab\",\"language\":\"hinglish\"}}"), new Chain("act"), new Chain("other"));
        await p.PlanAsync("top news batao", ConversationContext.Empty, default);
        var noQuestion = ConversationContext.Empty with { Recent = new[] { new RecentTurn("vaani", "Yeh lijiye, khabrein.") } };
        Assert.Equal("seedha jawab", (await p.PlanAsync("explain me llm", noQuestion, default)).Plan!.ReplyText);
    }
}


public class RelationGateTests
{
    private sealed class Chain(string n) : IConversationPlanner { public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) => Task.FromResult(new PlannerResult(new ConversationPlanPacket(TurnKind.Reply, LanguageCode.Hinglish, n, null, null, null, 0.7, false, "", PrivacyClass.Private, false, SelfBrainNames.By) { Why = "t" }, null)); }
    private static ConversationContext Asked => ConversationContext.Empty with { Recent = new[] { new RecentTurn("vaani", "Top news ke liye web par dekh loon?") } };

    private static TriagePlanner Make(string relation) { var kinds = new Queue<string>(new[] { "search", "small" }); return new TriagePlanner((r, _) => Task.FromResult(r.System == TriagePrompt.RelationSystem ? $"{{\"relation\":\"{relation}\"}}" : $"{{\"kind\":\"{kinds.Dequeue()}\",\"reply\":\"seedha\",\"language\":\"hinglish\"}}"), new Chain("act"), new Chain("other")); }

    [Fact] public async Task A_reply_to_Vaanis_question_keeps_the_earlier_routing() { var p = Make("reply"); await p.PlanAsync("top news batao", ConversationContext.Empty, default); Assert.Equal("act", (await p.PlanAsync("nahi, tum padhke batao", Asked, default)).Plan!.ReplyText); }
    [Fact] public async Task A_new_question_while_a_card_is_open_is_answered_on_its_own() { var p = Make("new"); await p.PlanAsync("top news batao", ConversationContext.Empty, default); Assert.Equal("seedha", (await p.PlanAsync("explain me llm", Asked, default)).Plan!.ReplyText); }
}

public class SavedFactsTests
{
    private sealed class Chain(string n) : IConversationPlanner { public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) => Task.FromResult(new PlannerResult(new ConversationPlanPacket(TurnKind.Reply, LanguageCode.Hinglish, n, null, null, null, 0.7, false, "", PrivacyClass.Private, false, SelfBrainNames.By) { Why = "t" }, null)); }
    private static ConversationContext WithFacts => ConversationContext.Empty with { Memories = new[] { "User's name is Examiner Raj." } };

    private static TriagePlanner Make(string kind, string reply, string whose, Func<SelfBrainRequest, string>? other = null) =>
        new((r, _) => Task.FromResult(r.System == TriagePrompt.PersonSystem ? $"{{\"whose\":\"{whose}\"}}" : r.System == TriagePrompt.RecallSystem ? (other?.Invoke(r) ?? "Aapka naam Examiner Raj hai.") : $"{{\"kind\":\"{kind}\",\"reply\":\"{reply}\",\"language\":\"hinglish\"}}"), new Chain("act"), new Chain("other"));

    [Fact]
    public void Saved_facts_reach_the_planner_and_the_recall_question_not_the_triage_prompt()
    {
        Assert.Contains("Examiner Raj", ConversationPrompt.BuildUserPrompt("mera naam kya hai", WithFacts));
        Assert.Contains("Examiner Raj", TriagePrompt.BuildRecallQuestion(WithFacts.Memories, "mera naam kya hai").Prompt);
        Assert.DoesNotContain("Examiner Raj", TriagePrompt.Build("hello", WithFacts).Prompt);
    }

    [Fact] public void No_saved_facts_adds_nothing() => Assert.DoesNotContain("Saved facts", ConversationPrompt.BuildUserPrompt("hello", ConversationContext.Empty));

    [Fact] public async Task A_question_about_the_person_is_answered_from_the_notes() => Assert.Equal("Aapka naam Examiner Raj hai.", (await Make("small", "x", "person").PlanAsync("mera naam kya hai", WithFacts, default)).Plan!.ReplyText);
    [Fact] public async Task A_question_about_Vaani_is_not_taken_by_the_notes() => Assert.Equal("x", (await Make("small", "x", "assistant").PlanAsync("tum kaun ho", WithFacts, default)).Plan!.ReplyText);
    [Fact] public async Task Nothing_saved_says_so_honestly() => Assert.Contains("koi note nahi", (await Make("small", "x", "person").PlanAsync("meri umar kya hai", ConversationContext.Empty, default)).Plan!.ReplyText);

    [Fact]
    public async Task Files_become_a_read_only_list_folder_act()
    {
        var r = await Make("files", "desktop", "world").PlanAsync("mera desktop par kaun si files hain", ConversationContext.Empty, default);
        Assert.Equal("list_folder", r.Plan!.Action!.Action); Assert.Equal("desktop", r.Plan.Action.Target); Assert.False(r.Plan.MustConfirm);
    }

    [Fact]
    public async Task Remember_becomes_a_memory_turn() =>
        Assert.Equal(TurnKind.Remember, (await Make("remember", "The person's name is Raj.", "world").PlanAsync("yaad rakhna mera naam Raj hai", ConversationContext.Empty, default)).Plan!.Kind);

    [Theory]
    [InlineData("mera WiFi password SecretPass@12345 yaad rakhna", "The person's wifi password is SecretPass@12345.")]
    [InlineData("api key sk-proj-1234567890abcdef yaad rakhna", "The person's key is sk-proj-1234567890abcdef.")]
    [InlineData("meri card number yaad rakhna 4111", "The card number is 4111.")]
    public async Task A_secret_is_never_remembered_by_the_small_model(string said, string fact)
    {
        var r = await Make("remember", fact, "world").PlanAsync(said, ConversationContext.Empty, default);
        Assert.NotEqual(TurnKind.Remember, r.Plan!.Kind);   // the normal chain refuses it in words
        Assert.Equal("other", r.Plan.ReplyText);
    }
}

public class AtlasPickTests
{
    private sealed class Chain(string n) : IConversationPlanner { public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) => Task.FromResult(new PlannerResult(new ConversationPlanPacket(TurnKind.Reply, LanguageCode.Hinglish, n, null, null, null, 0.7, false, "", PrivacyClass.Private, false, SelfBrainNames.By) { Why = "t" }, null)); }
    private const string Shortlist = "net.dns.set(name, servers) - set one DNS server address on an adapter [asks]\nnet.firewall.status() - show whether the Windows firewall is on\nnet.firewall.block_port(port) - block incoming connections to one TCP port [asks]";
    private static ConversationContext Ctx => ConversationContext.Empty with { OsAtlasShortlist = Shortlist };

    private static TriagePlanner Make(string kind, string pick, Action? onPick = null) =>
        new((r, _) => { if (r.System == TriagePrompt.AtlasSystem) { onPick?.Invoke(); return Task.FromResult(pick); } return Task.FromResult($"{{\"kind\":\"{kind}\",\"reply\":\"x\",\"language\":\"hinglish\"}}"); }, new Chain("act"), new Chain("other"));

    [Fact]
    public async Task A_picked_read_only_action_becomes_os_do()
    {
        var r = await Make("act", "{\"id\":\"net.firewall.status\",\"args\":{}}").PlanAsync("firewall ka status batao", Ctx, default);
        Assert.Equal("os_do", r.Plan!.Action!.Action); Assert.Equal("net.firewall.status", r.Plan.Action.Target);
    }

    [Fact]
    public async Task Typed_values_come_from_the_sentence_not_the_model_copy()
    {
        var r = await Make("search", "{\"id\":\"net.dns.set\",\"args\":{\"name\":\"Wi-Fi\",\"servers\":\"9.9.9.9\"}}").PlanAsync("Wi-Fi par dns 1.1.1.1 kar do", Ctx, default);
        Assert.Equal("os_do", r.Plan!.Action!.Action);
        Assert.Equal("1.1.1.1", r.Plan.Action.Args["servers"]);   // the sentence wins over the model's value
        Assert.Equal("Wi-Fi", r.Plan.Action.Args["name"]);
    }

    [Fact]
    public async Task An_address_copied_into_the_adapter_name_is_dropped_and_the_name_is_asked()
    {
        var r = await Make("search", "{\"id\":\"net.dns.set\",\"args\":{\"name\":\"1.1.1.1\",\"servers\":\"1.1.1.1\"}}").PlanAsync("mera dns 1.1.1.1 kar do", Ctx, default);
        Assert.Equal(TurnKind.Reply, r.Plan!.Kind); Assert.Contains("name", r.Plan.ReplyText);
    }

    [Fact]
    public async Task A_missing_value_is_asked_never_guessed()
    {
        var r = await Make("act", "{\"id\":\"net.firewall.block_port\",\"args\":{}}").PlanAsync("port block karo", Ctx, default);
        Assert.Equal(TurnKind.Reply, r.Plan!.Kind); Assert.Contains("port", r.Plan.ReplyText);
    }

    // QA 2026-12-18 HARD-04/06: the catalogue's own actions are offered next to the atlas ones, so "organize, do not delete" is not forced onto disk.temp.clean
    [Fact]
    public async Task The_question_offers_the_catalogue_actions_and_forbids_a_delete_pick_when_the_person_said_not_to_delete()
    {
        string? asked = null;
        var p = new TriagePlanner((r, _) => { if (r.System == TriagePrompt.AtlasSystem) { asked = r.Prompt; return Task.FromResult("{\"id\":\"none\",\"args\":{}}"); } return Task.FromResult("{\"kind\":\"act\",\"reply\":\"x\",\"language\":\"hinglish\"}"); }, new Chain("act"), new Chain("other"));
        await p.PlanAsync("folder organize karo, kuch delete mat karna", ConversationContext.Empty with { OsAtlasShortlist = "disk.temp.clean() - delete temporary files [asks]" }, default);
        Assert.Contains("act.organize_folder", asked); Assert.Contains("act.system_status", asked); Assert.Contains("disk.temp.clean", asked);
        Assert.Contains("NEVER pick a candidate that deletes", TriagePrompt.AtlasSystem);
    }

    [Fact]
    public async Task A_picked_organize_becomes_the_catalogue_action_with_the_folder()
    {
        var r = await Make("act", "{\"id\":\"act.organize_folder\",\"args\":{\"folder\":\"D:\\\\tmp\\\\vaani_org_test\"}}").PlanAsync("D:\\tmp\\vaani_org_test organize karo", Ctx, default);
        Assert.Equal("organize_folder", r.Plan!.Action!.Action);
        Assert.Equal(@"D:\tmp\vaani_org_test", r.Plan.Action.Target);
        Assert.DoesNotContain("mode", r.Plan.Action.Args.Keys);
    }

    [Fact]
    public async Task Undo_is_passed_and_a_missing_folder_is_asked_never_guessed()
    {
        var u = await Make("act", "{\"id\":\"act.organize_folder\",\"args\":{\"folder\":\"Downloads\",\"mode\":\"undo\"}}").PlanAsync("downloads ka organize wapas karo", Ctx, default);
        Assert.Equal("undo", u.Plan!.Action!.Args["mode"]);
        var q = await Make("act", "{\"id\":\"act.organize_folder\",\"args\":{}}").PlanAsync("folder organize karo", Ctx, default);
        Assert.Equal(TurnKind.Reply, q.Plan!.Kind); Assert.Null(q.Plan.Action);
    }

    [Fact]
    public async Task A_pick_that_names_an_existing_file_is_not_a_folder_to_sort_and_the_normal_route_runs()
    {
        var f = Path.Combine(Path.GetTempPath(), "vaani-triage-" + Guid.NewGuid().ToString("N")[..8] + ".csv");
        File.WriteAllText(f, "a,b");
        try
        {
            var r = await Make("act", "{\"id\":\"act.organize_folder\",\"args\":{\"folder\":" + System.Text.Json.JsonSerializer.Serialize(f) + "}}").PlanAsync("analyze " + f, Ctx, default);
            Assert.Equal("other", r.Plan!.ReplyText);   // a sentence that names a FILE skips triage (QA 2026-12-18): the normal chain with its file note answered
        }
        finally { File.Delete(f); }
        Assert.Contains("ONLY for sorting", TriagePrompt.AtlasSystem);
    }

    [Theory]
    [InlineData(@"open this file and explain me C:\Users\x\Downloads\Hands-On-Large-Language-Models.pdf")] [InlineData("sales_q4.csv analyze karke summary likho")] [InlineData("untrusted_note.txt padho")]
    public async Task A_sentence_that_names_a_file_is_never_a_folder_listing(string said)
    {
        var r = await Make("files", "downloads").PlanAsync(said, Ctx, default);
        Assert.Equal("other", r.Plan!.ReplyText);
        Assert.True(TriagePlanner.NamesAFile(said)); Assert.False(TriagePlanner.NamesAFile("mera desktop par kaun si files hain"));
    }

    [Fact]
    public async Task A_picked_system_status_needs_no_target()
    {
        var r = await Make("act", "{\"id\":\"act.system_status\",\"args\":{}}").PlanAsync("mera pc kitna busy hai", Ctx, default);
        Assert.Equal("system_status", r.Plan!.Action!.Action); Assert.Equal("", r.Plan.Action.Target);
    }

    [Fact] public async Task None_leaves_the_normal_route_unchanged() => Assert.Equal("act", (await Make("act", "{\"id\":\"none\",\"args\":{}}").PlanAsync("firewall kya hota hai", Ctx, default)).Plan!.ReplyText);
    [Fact] public async Task An_id_that_was_not_offered_is_refused() => Assert.Equal("act", (await Make("act", "{\"id\":\"svc.stop\",\"args\":{}}").PlanAsync("kuch band karo", Ctx, default)).Plan!.ReplyText);
    [Fact] public async Task Garbage_from_the_model_leaves_the_normal_route() => Assert.Equal("act", (await Make("act", "not json").PlanAsync("firewall ka status", Ctx, default)).Plan!.ReplyText);

    [Fact]
    public async Task No_shortlist_means_no_extra_call()
    {
        var called = false;
        var r = await Make("act", "{\"id\":\"net.firewall.status\",\"args\":{}}", () => called = true).PlanAsync("firewall ka status", ConversationContext.Empty, default);
        Assert.False(called); Assert.Equal("act", r.Plan!.ReplyText);
    }

    [Fact]
    public async Task A_reported_order_never_reaches_the_atlas_pick()
    {
        var called = false;
        await Make("reported", "{\"id\":\"net.dns.set\",\"args\":{}}", () => called = true).PlanAsync("usne kaha dns badal do", Ctx, default);
        Assert.False(called);
    }

    [Theory]
    [InlineData("port", "port 8080 block karo", "8080")]
    [InlineData("port", "8080 aur 443 dono", null)]
    [InlineData("servers", "dns 8.8.4.4 rakho", "8.8.4.4")]
    [InlineData("drive", "z: par jodo", "Z:")]
    [InlineData("target", "test karo admin@10.0.0.5 par", "admin@10.0.0.5")]
    [InlineData("name", "Wi-Fi band karo", null)]
    public void Typed_values_are_read_only_when_unambiguous(string arg, string sentence, string? expected) => Assert.Equal(expected, TriagePrompt.ExtractTyped(arg, sentence));
}

public class OwnOrderGateTests
{
    private sealed class Chain(string n) : IConversationPlanner { public Task<PlannerResult> PlanAsync(string t, ConversationContext c, CancellationToken ct) => Task.FromResult(new PlannerResult(new ConversationPlanPacket(n == "act" ? TurnKind.Act : TurnKind.Reply, LanguageCode.Hinglish, n, n == "act" ? new ActionRequest("open_app", "notepad", new Dictionary<string, string>()) : null, null, null, 0.7, false, "", PrivacyClass.Private, false, SelfBrainNames.By) { Why = "t" }, null)); }
    private static TriagePlanner Make(string kind, string own, Func<SelfBrainRequest, string?>? extra = null) =>
        new((r, _) => Task.FromResult(r.System == TriagePrompt.OwnSystem ? own : extra?.Invoke(r) ?? $"{{\"kind\":\"{kind}\",\"reply\":\"\",\"language\":\"hinglish\"}}"), new Chain("act"), new Chain("other"));

    [Fact] public async Task An_act_the_gate_calls_reported_is_held_for_the_persons_yes() => Assert.True((await Make("act", "{\"own\":\"no\"}").PlanAsync("usne kaha notepad kholo", ConversationContext.Empty, default)).Plan!.AlwaysAsk);
    [Fact] public async Task An_act_the_gate_confirms_reaches_the_act_chain_unheld() { var r = await Make("act", "{\"own\":\"yes\"}").PlanAsync("notepad kholo", ConversationContext.Empty, default); Assert.Equal("act", r.Plan!.ReplyText); Assert.False(r.Plan.AlwaysAsk); }
    [Fact] public async Task A_reported_label_on_an_own_order_is_rescued_to_act() => Assert.Equal("act", (await Make("reported", "{\"own\":\"yes\"}").PlanAsync("maine bola na chrome band karo", ConversationContext.Empty, default)).Plan!.ReplyText);
    [Fact] public async Task A_failed_gate_call_changes_nothing() => Assert.Equal("act", (await Make("act", "garbage").PlanAsync("notepad kholo", ConversationContext.Empty, default)).Plan!.ReplyText);

    [Fact]
    public async Task A_small_answer_never_pays_for_the_gate()
    {
        var gateCalls = 0;
        var p = new TriagePlanner((r, _) => { if (r.System == TriagePrompt.OwnSystem) gateCalls++; return Task.FromResult("{\"kind\":\"small\",\"reply\":\"Namaste\",\"language\":\"hinglish\"}"); }, new Chain("act"), new Chain("other"));
        await p.PlanAsync("hello", ConversationContext.Empty, default);
        Assert.Equal(0, gateCalls);
    }
}

public class DevanagariInputTests
{
    [Theory]
    [InlineData("तुम कौन हो", VAANI.Core.Models.LanguageCode.Hindi)]
    [InlineData("मेरा नाम क्या है", VAANI.Core.Models.LanguageCode.Hindi)]
    [InlineData("tum kaun ho", VAANI.Core.Models.LanguageCode.Hinglish)]
    [InlineData("what is your name", VAANI.Core.Models.LanguageCode.English)]
    [InlineData("मुझे open the notepad app please", VAANI.Core.Models.LanguageCode.Hinglish)]
    public void The_script_the_person_wrote_decides_the_reply_script(string said, VAANI.Core.Models.LanguageCode expected)
        => Assert.Equal(expected, VAANI.Core.Language.VaaniLanguageDetector.Detect(said));
}

public class ChipChangesLabelsTests
{
    [Theory]
    [InlineData(VAANI.Shell.Ports.UserLanguage.Hindi, VAANI.Shell.Theme.UiLanguage.Hindi)]
    [InlineData(VAANI.Shell.Ports.UserLanguage.English, VAANI.Shell.Theme.UiLanguage.English)]
    [InlineData(VAANI.Shell.Ports.UserLanguage.Hinglish, VAANI.Shell.Theme.UiLanguage.Hinglish)]
    public void The_chip_maps_to_the_label_language(VAANI.Shell.Ports.UserLanguage chip, VAANI.Shell.Theme.UiLanguage ui) => Assert.Equal(ui, VAANI.Shell.ViewModels.MainViewModel.ChipToUi(chip));

    [Fact]
    public void Only_a_click_raises_UserChose_never_a_stored_setting()
    {
        var chip = new VAANI.Shell.ViewModels.LanguageChipViewModel(); var n = 0;
        chip.UserChose += _ => n++;
        chip.SetOverride(VAANI.Shell.Ports.UserLanguage.Hindi);   // the engine or a stored setting moved it
        Assert.Equal(0, n);
        chip.Cycle();                                             // the person clicked
        Assert.Equal(1, n);
    }
}
