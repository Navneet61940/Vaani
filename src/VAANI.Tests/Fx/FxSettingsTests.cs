// FX 2026-12-14, acceptance run 3 classes E1 (language switch saved but not applied; "pehle jaisa kar do" = a normal set), E2 (mic settings: nothing
// opened), E7 (the internet ask line) and the hidden cloud settings of D. Real TurnExecutor + PermissionManager + audit; fakes for every store / page.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Tests.Actions;
using VAANI.Tests.SelfBrainLadder;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Assembly;
using Xunit;

namespace VAANI.Tests.FxWave;

internal sealed class LiveFakeStore : ISelfSettingsStore, ISelfSettingsLiveCheck
{
    public readonly FakeSettingsStore Inner = new();
    public string? NotLive;
    public Task<string?> ReadAsync(string key, CancellationToken ct) => Inner.ReadAsync(key, ct);
    public Task<string?> WriteAsync(string key, string value, CancellationToken ct) => Inner.WriteAsync(key, value, ct);
    public string? NotLiveReason(string key, string stored) => NotLive;
}

internal sealed class FakeVaaniSettings : IVaaniSettingsOpener
{
    public readonly List<string> Opened = new();
    public bool Works = true;
    public bool Open(string category) { Opened.Add(category); return Works; }
}

public class FxSettingsTests
{
    private static ActionRequest Set(string target, string value) => new("settings_set", target, new Dictionary<string, string> { ["value"] = value });

    private static (ExecRig Rig, LiveFakeStore Store, SettingsSetHandler Set) Rig()
    {
        var store = new LiveFakeStore();
        store.Inner.Values["conversation.language"] = "hinglish";
        store.Inner.Values["voice.engine"] = "piper";
        var set = new SettingsSetHandler(store, () => @"C:\Users\asha");
        return (new ExecRig(new SettingsGetHandler(store), set), store, set);
    }

    private static TurnResult Act(ActionRequest r, LanguageCode l = LanguageCode.Hinglish) =>
        new(TurnKind.Act, l, null, r, null, null, new Trigger(TriggerSource.UserWords, "words"), "asked", TurnOutcomeBy.Model, false, null, null, null);

    // ---------------------------------------------------------------- E1: "kar di" only when live; every change offers the undo

    [Theory]
    [InlineData(LanguageCode.Hinglish, "kar di", "Pehle jaisa kar dun?")]
    [InlineData(LanguageCode.English, "I changed", "Shall I put it back as it was?")]
    [InlineData(LanguageCode.Hindi, "कर दी", "पहले जैसा कर दूँ?")]
    public async Task A_live_change_is_confirmed_and_offers_the_undo(LanguageCode lang, string done, string undoOffer)
    {
        var (rig, _, _) = Rig();
        var o = await rig.Exec.ExecuteAsync(Act(Set("language", "hi"), lang), "t1", CancellationToken.None);
        Assert.Null(o.ActFailure);
        Assert.Contains(done, o.SpokenReply);
        Assert.EndsWith(undoOffer, o.SpokenReply);
    }

    [Theory]
    [InlineData(LanguageCode.Hinglish, "kar di")]
    [InlineData(LanguageCode.English, "I changed")]
    [InlineData(LanguageCode.Hindi, "कर दी।")]
    public async Task A_saved_but_not_live_change_never_says_done(LanguageCode lang, string doneWords)
    {
        var (rig, store, _) = Rig();
        store.NotLive = "the running conversation still uses Hinglish";
        var o = await rig.Exec.ExecuteAsync(Act(Set("language", "hi"), lang), "t1", CancellationToken.None);
        Assert.NotNull(o.ActFailure);
        Assert.DoesNotContain(doneWords, o.SpokenReply);
        Assert.EndsWith("?", o.SpokenReply);
    }

    [Theory]
    [InlineData("previous")]
    [InlineData("undo")]
    [InlineData("pehle jaisa")]
    [InlineData("PREVIOUS")]
    [InlineData("hinglish")]     // the value it had before her change = the undo
    [InlineData("Hinglish")]
    public async Task Putting_the_last_change_back_is_an_undo(string value)
    {
        var (rig, store, set) = Rig();
        await rig.Exec.ExecuteAsync(Act(Set("language", "hi")), "t1", CancellationToken.None);
        Assert.Equal("conversation.language", set.LastChange!.Key);
        var o = await rig.Exec.ExecuteAsync(Act(Set("language", value)), "t2", CancellationToken.None);
        Assert.Null(o.ActFailure);
        Assert.Contains("wapas", o.SpokenReply);
        Assert.Equal("hinglish", store.Inner.Values["conversation.language"]);
        Assert.Null(set.LastChange);
    }

    [Fact]
    public async Task An_undo_without_a_named_setting_is_the_setting_she_changed_last()
    {
        var (rig, store, _) = Rig();
        await rig.Exec.ExecuteAsync(Act(Set("voice", "windows")), "t1", CancellationToken.None);
        var o = await rig.Exec.ExecuteAsync(Act(Set("it", "previous")), "t2", CancellationToken.None);
        Assert.Null(o.ActFailure);
        Assert.Equal("piper", store.Inner.Values["voice.engine"]);
    }

    [Fact]
    public async Task A_value_that_was_never_the_old_one_is_a_normal_change()
    {
        var (rig, store, set) = Rig();
        await rig.Exec.ExecuteAsync(Act(Set("language", "hi")), "t1", CancellationToken.None);
        var o = await rig.Exec.ExecuteAsync(Act(Set("language", "en")), "t2", CancellationToken.None);
        Assert.Contains("Pehle jaisa kar dun?", o.SpokenReply);
        Assert.Equal("en", store.Inner.Values["conversation.language"]);
        Assert.Equal("hi", set.LastChange!.Before);
    }

    [Fact]
    public async Task Nothing_to_undo_says_so_and_writes_nothing()
    {
        var (rig, store, _) = Rig();
        var o = await rig.Exec.ExecuteAsync(Act(Set("language", "previous")), "t1", CancellationToken.None);
        Assert.NotNull(o.ActFailure);
        Assert.Empty(store.Inner.Writes);
    }

    [Theory]
    [InlineData("previous", true)] [InlineData("undo", true)] [InlineData("Before", true)] [InlineData("पहले जैसा", true)] [InlineData(" pehle jaisi ", true)]
    [InlineData("hindi", false)] [InlineData("", false)] [InlineData(null, false)] [InlineData("prev", false)]
    public void The_undo_words_are_a_closed_list(string? v, bool undo) => Assert.Equal(undo, SettingsSetHandler.IsPreviousWord(v));

    [Fact]
    public void The_planner_hint_names_the_last_change_and_how_to_undo_it()
    {
        var hint = VaaniRuntimeFactory.TurnHintText(new SelfSettingChange("conversation.language", "hinglish", "hi", DateTimeOffset.UtcNow), "pehle jaisa kar do");
        Assert.Contains("language", hint);
        Assert.Contains("\"previous\"", hint);
        Assert.Contains("Hinglish", hint);
        Assert.True(hint!.Length < 500);
    }

    [Theory]
    [InlineData("openrouter ka model badal do", "cloud_model")]
    [InlineData("change the brain model", "cloud_model")]
    [InlineData("mic ki settings khol do", "vaani_listen")]
    [InlineData("open settings", "vaani_listen")]
    public void Hidden_settings_and_pages_are_named_only_when_the_sentence_is_about_them(string sentence, string expected) =>
        Assert.Contains(expected, VaaniRuntimeFactory.TurnHintText(null, sentence));

    [Theory]
    [InlineData("aaj ka mausam kaisa hai")]
    [InlineData("hello vaani")]
    [InlineData("")]
    public void No_hint_for_other_sentences(string sentence) => Assert.Null(VaaniRuntimeFactory.TurnHintText(null, sentence));

    [Fact]
    public void Hints_go_into_the_turn_message_never_the_system_text()
    {
        var ctx = VAANI.Tests.BrainConversation.Kit.Ctx() with { TurnHints = "Your last own settings change: language" };
        var p = ConversationPrompt.BuildUserPrompt("pehle jaisa kar do", ctx);
        Assert.Contains(ConversationPrompt.TurnHintsHeader, p);
        Assert.DoesNotContain("last own settings change", ConversationPrompt.System);
        Assert.Equal("", ConversationPrompt.HintLines(VAANI.Tests.BrainConversation.Kit.Ctx()));
        Assert.True(ConversationPrompt.HintLines(ctx with { TurnHints = new string('x', 2000) }).Length <= ConversationPrompt.TurnHintsMax + 100);
    }

    [Fact]
    public void The_planner_system_text_did_not_grow_with_the_hidden_settings()
    {
        Assert.DoesNotContain("cloud_model", ConversationPrompt.System);
        Assert.DoesNotContain("vaani_listen", ConversationPrompt.System);
        Assert.True(ConversationPrompt.System.Length <= 9000, "system " + ConversationPrompt.System.Length);
    }

    // ---------------------------------------------------------------- D: Vaani changes the cloud model herself (settings_set, asks first)

    [Theory]
    [InlineData("qwen/qwen4-35b-a3b", "qwen/qwen4-35b-a3b")]
    [InlineData(" Meta/Muse-Ember-1.1:free ", "meta/muse-ember-1.1:free")]
    [InlineData("openai/gpt-4o-mini", "openai/gpt-4o-mini")]
    public void A_model_id_is_normalised(string raw, string stored)
    {
        var v = SelfSettings.Normalize(SelfSettings.Find("cloud_model")!, raw);
        Assert.True(v.Ok, v.Error);
        Assert.Equal(stored, v.Stored);
    }

    [Theory]
    [InlineData("gpt4")] [InlineData("qwen/")] [InlineData("/x")] [InlineData("a/b c")] [InlineData("https://evil/x")] [InlineData("a/b;rm")] [InlineData("")]
    public void A_bad_model_id_is_refused(string raw) => Assert.False(SelfSettings.Normalize(SelfSettings.Find("cloud_model")!, raw).Ok);

    [Fact]
    public async Task Changing_the_cloud_model_asks_first_and_can_be_undone()
    {
        var store = new FakeSettingsStore();
        store.Values["gateway.provider.openrouter.model"] = "qwen/qwen4-35b-a3b";
        var rig = new ExecRig(new SettingsSetHandler(store, () => @"C:\Users\asha"));
        var held = await rig.Exec.ExecuteAsync(Act(Set("cloud_model", "openai/gpt-4o-mini"), LanguageCode.English), "t1", CancellationToken.None);
        Assert.True(held.NeedsConfirmation);
        Assert.Empty(store.Writes);
        rig.Confirm.Enqueue(ExecRig.Yes());
        var done = await rig.Exec.TryResolvePendingAsync("yes", CancellationToken.None);
        Assert.Null(done.Outcome!.ActFailure);
        Assert.Equal("openai/gpt-4o-mini", store.Values["gateway.provider.openrouter.model"]);
        Assert.Contains(rig.Audit.Rows, r => r.Action == "settings_set" && r.Outcome == "done");
    }

    [Fact]
    public void The_retired_cloud_brain_switch_is_gone_because_a_provider_is_its_own_switch()
    {
        Assert.Null(SelfSettings.Find("cloud_brain"));
        Assert.Null(SelfSettings.Find("cloud.openrouter.brain"));
    }

    // ---------------------------------------------------------------- E2: open the page the person asked for

    [Theory]
    [InlineData(LanguageCode.Hinglish, "khol di hai")]
    [InlineData(LanguageCode.English, "I opened Windows Settings")]
    [InlineData(LanguageCode.Hindi, "खोल दी है")]
    public async Task The_microphone_opens_the_windows_page_and_her_listen_page(LanguageCode lang, string said)
    {
        var opener = new FakePageOpener();
        var own = new FakeVaaniSettings();
        var rig = new ExecRig(new OpenSettingsPageHandler(opener, new FakeMicProbe { Value = false }, null, own) { RecheckFor = TimeSpan.FromMilliseconds(30), RecheckEvery = TimeSpan.FromMilliseconds(10) });
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("open_settings_page", "microphone", lang), "t1", CancellationToken.None);
        Assert.Null(o.ActFailure);
        Assert.Equal("ms-settings:privacy-microphone", Assert.Single(opener.Opened));
        Assert.Equal("listen", Assert.Single(own.Opened));
        Assert.Contains(said, o.SpokenReply);
    }

    [Fact]
    public async Task A_working_microphone_still_opens_what_was_asked_and_says_it_works()
    {
        var opener = new FakePageOpener();
        var own = new FakeVaaniSettings();
        var o = await new ExecRig(new OpenSettingsPageHandler(opener, new FakeMicProbe { Value = true }, null, own)).Exec
            .ExecuteAsync(ExecRig.Act("open_settings_page", "microphone", LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.Single(opener.Opened);
        Assert.Contains("pehle se chalu", o.SpokenReply);
        Assert.Contains("Sunna aur bolna", o.SpokenReply);
    }

    [Fact]
    public async Task When_windows_does_not_open_she_says_only_what_really_opened()
    {
        var opener = new FakePageOpener { Outcome = LaunchOutcome.Failed };
        var own = new FakeVaaniSettings();
        var o = await new ExecRig(new OpenSettingsPageHandler(opener, null, null, own)).Exec
            .ExecuteAsync(ExecRig.Act("open_settings_page", "microphone", LanguageCode.English), "t1", CancellationToken.None);
        Assert.Contains("I opened my Settings page 'Listen & talk'", o.SpokenReply);
        Assert.Contains("did not open", o.SpokenReply);
    }

    [Fact]
    public async Task Nothing_opened_is_an_honest_failure()
    {
        var o = await new ExecRig(new OpenSettingsPageHandler(new FakePageOpener { Outcome = LaunchOutcome.Failed }, null, null, new FakeVaaniSettings { Works = false })).Exec
            .ExecuteAsync(ExecRig.Act("open_settings_page", "microphone", LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.NotNull(o.ActFailure);
        Assert.DoesNotContain("khol di", o.SpokenReply);
    }

    [Theory]
    [InlineData("vaani_listen", "listen")] [InlineData("vaani_brain", "brain")] [InlineData("vaani_language", "basic")] [InlineData("vaani_look", "look")]
    [InlineData("vaani_privacy", "privacy")] [InlineData("vaani_skills", "skills")] [InlineData("vaani_support", "support")] [InlineData("vaani", "home")]
    [InlineData("vaani settings", "home")] [InlineData("vaani-mic", "listen")]
    public async Task Her_own_pages_open_the_settings_hub_category(string target, string category)
    {
        var own = new FakeVaaniSettings();
        var opener = new FakePageOpener();
        var o = await new ExecRig(new OpenSettingsPageHandler(opener, null, null, own)).Exec.ExecuteAsync(ExecRig.Act("open_settings_page", target, LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.Null(o.ActFailure);
        Assert.Equal(category, Assert.Single(own.Opened));
        Assert.Empty(opener.Opened);
        Assert.Contains("khol diya", o.SpokenReply);
    }

    [Fact]
    public async Task Without_the_shell_her_own_page_is_not_claimed()
    {
        var o = await new ExecRig(new OpenSettingsPageHandler(new FakePageOpener(), null, null, null)).Exec.ExecuteAsync(ExecRig.Act("open_settings_page", "vaani_brain", LanguageCode.English), "t1", CancellationToken.None);
        Assert.NotNull(o.ActFailure);
        Assert.EndsWith("?", o.SpokenReply);
    }

    [Theory]
    [InlineData("microphone")] [InlineData("camera")] [InlineData("ms-settings:sound")] [InlineData("")] [InlineData("registry")]
    public void Windows_names_are_never_vaani_pages(string name) => Assert.Null(VaaniSettingsPages.Find(name));

    [Fact]
    public void Every_vaani_page_is_a_real_settings_hub_category()
    {
        foreach (var p in VaaniSettingsPages.All)
            Assert.Contains(VAANI.Shell.ViewModels.SettingsCatalog.Categories, c => c.Id == p.Category);
    }

    [Fact]
    public void The_bridge_says_false_until_the_shell_attaches()
    {
        var b = new VaaniSettingsBridge();
        Assert.False(b.Open("listen"));
        b.Target = c => c == "listen";
        Assert.True(b.Open("listen"));
        Assert.False(b.Open("brain"));
        b.Target = _ => throw new InvalidOperationException("window closed");
        Assert.False(b.Open("listen"));
    }

    // ---------------------------------------------------------------- E7: the short internet ask line in the setting's language

    public static IEnumerable<object[]> AskCases() =>
        from l in new[] { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish }
        from q in new[] { "Jaipur weather today", "aaj jaipur ka mausam", "latest news about ISRO", "ISRO ki khabar", "capital of india", "who won the match yesterday" }
        select new object[] { l, q };

    [Theory]
    [MemberData(nameof(AskCases))]
    public void The_internet_ask_line_is_short_and_in_the_setting_language(LanguageCode lang, string query)
    {
        var line = WebSearchHandler.AskLine(query, lang);
        var topic = VAANI.Wiring.Research.PublicQuery.Classify(query) is { Kind: not VAANI.Wiring.Research.PublicQueryKind.Web } q ? q.Subject : query;
        var frame = line.Replace(topic, "", StringComparison.OrdinalIgnoreCase);
        Assert.True(frame.Length < 55, $"frame '{frame}' is {frame.Length} chars");
        Assert.EndsWith("?", line);
        Assert.Equal(lang == LanguageCode.Hindi, line.Any(c => c >= '\u0900' && c <= '\u097F'));
    }

    [Fact]
    public void A_long_topic_is_clipped_in_the_ask_line()
    {
        var line = WebSearchHandler.AskLine(new string('a', 300) + " b", LanguageCode.Hinglish);
        Assert.True(line.Length < 55 + WebSearchHandler.AskTopicMax + 5);
    }
}
