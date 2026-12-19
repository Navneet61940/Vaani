// Port of SkillPacks tests/unit/screen-explain.test.mjs lines 55-91 (languages, explain, failures, store)
// and tests/unit/screen-voice-integration.test.mjs lines 31-45 (three languages, honest unreadable screen) at the companion level.
using VAANI.Brain.Screen;
using Xunit;

namespace VAANI.Tests.BrainScreen;

public class A6bCompanionTests
{
    private static ScreenCompanion Make(A6bScriptedModel? model, ScreenContext? ctx, A6bFakeTime? time = null)
    {
        var t = time ?? new A6bFakeTime();
        return new ScreenCompanion(model?.Delegate, new A6bFakeSource(ctx), new OverlayStore(t), t);
    }

    [Fact]
    public void Say_table_three_languages_with_hindi_grammar()
    {
        Assert.Matches("Maine 2 cheezen", ScreenSay.For(ScreenLang.Hinglish).Placed(2, 0));
        Assert.Equal("Maine 1 cheez aapki screen par rakhi hain.", ScreenSay.For(ScreenLang.Hinglish).Placed(1, 0));
        Assert.Equal("Maine 3 cheezen aapki screen par rakhi hain; 2 screen se match nahi hui, isliye chhod di.", ScreenSay.For(ScreenLang.Hinglish).Placed(3, 2));
        Assert.Equal("I put 1 item on your screen.", ScreenSay.For(ScreenLang.English).Placed(1, 0));
        Assert.Equal("I put 2 items on your screen; 1 could not be matched to the screen and were left out.", ScreenSay.For(ScreenLang.English).Placed(2, 1));
        // Hindi: singular "चीज़ रखी है" vs plural "चीज़ें रखी हैं" (ज + nukta U+093C)
        const string cheez = "\u091A\u0940\u091C\u093C";
        Assert.Equal($"मैंने आपकी स्क्रीन पर 1 {cheez} रखी है।", ScreenSay.For(ScreenLang.Hindi).Placed(1, 0));
        Assert.Equal($"मैंने आपकी स्क्रीन पर 2 {cheez}\u0947\u0902 रखी हैं।", ScreenSay.For(ScreenLang.Hindi).Placed(2, 0));
        Assert.Equal($"मैंने आपकी स्क्रीन पर 1 {cheez} रखी है; 1 स्क्रीन से मेल नहीं खाईं, इसलिए छोड़ दीं।", ScreenSay.For(ScreenLang.Hindi).Placed(1, 1));
        Assert.Matches("मैंने", ScreenSay.For(ScreenLang.Hindi).Placed(1, 1));
        Assert.Equal("Overlay hata diya.", ScreenSay.For(ScreenLang.Hinglish).Cleared);
        Assert.Equal("Overlay hidden.", ScreenSay.For(ScreenLang.English).Cleared);
        Assert.Equal("ओवरले हटा दिया।", ScreenSay.For(ScreenLang.Hindi).Cleared);
        Assert.Equal("हटाने के लिए कुछ नहीं था।", ScreenSay.For(ScreenLang.Hindi).None);
        Assert.Equal("Hatane ke liye kuch nahi tha.", ScreenSay.For(ScreenLang.Hinglish).None);
        Assert.Equal("There was nothing to hide.", ScreenSay.For(ScreenLang.English).None);
        Assert.Equal("I could not do that: x", ScreenSay.For(ScreenLang.English).Fail("x"));
        Assert.Equal("Main yeh nahi kar paayi: x", ScreenSay.For(ScreenLang.Hinglish).Fail("x"));
        Assert.Equal("मैं यह नहीं कर पाई: x", ScreenSay.For(ScreenLang.Hindi).Fail("x"));
        foreach (var l in ScreenLanguage.All) Assert.False(string.IsNullOrWhiteSpace(ScreenSay.For(l).TextOnly));
    }

    [Fact]
    public void Prompt_carries_the_language_rule_for_all_three()
    {
        var ctx = A6bFx.Ctx();
        foreach (var l in ScreenLanguage.All) Assert.Contains(ScreenLanguage.LangRule(l), ScreenPrompts.PromptFor("explain", l, ctx));
    }

    [Fact]
    public async Task Explain_one_call_grounded_overlay_stored_reply_says_what_was_placed_and_left_out()
    {
        var m = new A6bScriptedModel(A6bFx.Good(extraItems: """{"type":"note","anchor":"o404","text":"ghost"}"""));
        var c = Make(m, A6bFx.Ctx());
        var r = await c.ExplainAsync("explain this page", ScreenLang.English);
        Assert.True(r.Ok); Assert.Single(m.Calls); Assert.Single(r.Dropped!);
        Assert.Matches("I put 2 items on your screen; 1 could not be matched", r.Reply);
        Assert.StartsWith("This is a quarterly summary. ", r.Reply);
        Assert.Equal(c.Current()!.Id, r.Overlay!.Id);
        Assert.Equal("Quarterly report - Word", r.Overlay.Window.Title);
        Assert.Contains(r.Overlay.Shapes, s => s is OverlayDiagram);
        Assert.Equal("en-US", r.OcrLang); Assert.Null(r.Code); Assert.Equal("explain this page", r.Overlay.Request);
        Assert.Equal(ScreenPrompts.ExplainSystem, m.Calls[0].System);
        Assert.Contains("Window text:", m.Calls[0].Prompt);
    }

    [Fact]
    public async Task Hindi_wrong_script_is_sent_back_once_second_answer_used()
    {
        var m = new A6bScriptedModel(A6bFx.OneNote("Revenue means sales income"), A6bFx.OneNote("राजस्व का मतलब बिक्री से आय है"));
        var c = Make(m, A6bFx.Ctx());
        var r = await c.ExplainAsync("इसे समझाओ", ScreenLang.Hindi);
        Assert.True(r.Ok); Assert.Equal(2, m.Calls.Count);
        Assert.Matches("were not in hindi", m.Calls[1].Prompt);
        Assert.Contains(ScreenLanguage.LangRule(ScreenLang.Hindi), m.Calls[1].Prompt);
        Assert.DoesNotContain("rejected", m.Calls[0].Prompt);
        Assert.Empty(r.Limits!);
        Assert.EndsWith(ScreenSay.For(ScreenLang.Hindi).Placed(1, 0), r.Reply);
    }

    [Fact]
    public async Task Hinglish_roman_answer_accepted_first_time()
    {
        var m = new A6bScriptedModel(A6bFx.OneNote("Revenue ka matlab hai bikri se kamai"));
        var r = await Make(m, A6bFx.Ctx()).ExplainAsync("isse samjhao", ScreenLang.Hinglish);
        Assert.True(r.Ok); Assert.Single(m.Calls); Assert.Matches("Maine 1 cheez", r.Reply);
    }

    [Fact]
    public async Task Hinglish_devanagari_answer_twice_is_kept_with_an_honest_limit()
    {
        var bad = A6bFx.OneNote("राजस्व बढ़ गया");
        var m = new A6bScriptedModel(bad, bad);
        var r = await Make(m, A6bFx.Ctx()).ExplainAsync("isse samjhao", ScreenLang.Hinglish);
        Assert.True(r.Ok); Assert.Equal(2, m.Calls.Count);
        Assert.Contains(r.Limits!, l => l.Contains("not fully in hinglish"));
    }

    [Theory]
    [InlineData("isko Hinglish mein samjhao", ScreenLang.Hinglish)]
    [InlineData("इस पेज को हिंदी में समझाओ", ScreenLang.Hindi)]
    [InlineData("explain this page to me", ScreenLang.English)]
    public async Task Language_is_picked_from_the_request_when_not_given(string request, ScreenLang expected)
    {
        var answer = expected switch
        {
            ScreenLang.Hindi => A6bFx.OneNote("हर साल 24 दिन की छुट्टी मिलती है।"),
            ScreenLang.Hinglish => A6bFx.OneNote("Har saal 24 din ki chhutti milti hai."),
            _ => A6bFx.OneNote("Employees get 24 days of leave."),
        };
        var m = new A6bScriptedModel(answer);
        var r = await Make(m, A6bFx.Ctx()).ExplainAsync(request);
        Assert.True(r.Ok); Assert.Equal(expected, r.Lang);
        Assert.Contains($"Language: {ScreenLanguage.ToWire(expected)}.", m.Calls[0].Prompt);
        Assert.Equal(expected, r.Overlay!.Lang);
        Assert.EndsWith(ScreenSay.For(expected).Placed(1, 0), r.Reply);
    }

    [Fact]
    public async Task Failure_NO_MODEL_before_the_screen_is_read()
    {
        var src = new A6bFakeSource(A6bFx.Ctx());
        var c = new ScreenCompanion(null, src);
        var r = await c.ExplainAsync("x");
        Assert.False(r.Ok); Assert.Equal(ScreenFailureCode.NoModel, r.Code); Assert.Equal("NO_MODEL", r.CodeWire); Assert.Equal(0, src.Reads);
        Assert.Equal("I could not do that: no language model is ready", r.Reply);
        Assert.Null(c.Current());
    }

    [Fact]
    public async Task Failure_SCREEN_UNREADABLE_says_the_real_reason()
    {
        var m = new A6bScriptedModel("{}");
        var r = await Make(m, ScreenContext.Failure("The handle is invalid")).ExplainAsync("x");
        Assert.Equal("SCREEN_UNREADABLE", r.CodeWire); Assert.Matches("handle is invalid", r.Reply); Assert.Empty(m.Calls);
        var r2 = await Make(m, null).ExplainAsync("x");
        Assert.Equal(ScreenFailureCode.ScreenUnreadable, r2.Code); Assert.Equal("the screen could not be read", r2.Error);
        // Hindi / Hinglish failure reply keep the reason
        var rh = await Make(m, ScreenContext.Failure("locked")).ExplainAsync("x", ScreenLang.Hindi);
        Assert.Equal("मैं यह नहीं कर पाई: locked", rh.Reply);
        var rg = await Make(m, ScreenContext.Failure("locked")).ExplainAsync("x", ScreenLang.Hinglish);
        Assert.Equal("Main yeh nahi kar paayi: locked", rg.Reply);
    }

    [Fact]
    public async Task Failure_NOTHING_TO_READ_names_the_window_and_the_notes()
    {
        var r = await Make(new A6bScriptedModel(), A6bFx.Empty()).ExplainAsync("x");
        Assert.Equal("NOTHING_TO_READ", r.CodeWire); Assert.Contains("\"Blank\"", r.Error); Assert.Contains("nothing readable was found in this window", r.Error);
    }

    [Fact]
    public async Task Failure_NO_GROUNDED_ITEMS_after_one_retry_and_nothing_is_shown()
    {
        var m = new A6bScriptedModel(A6bFx.Good().Replace("\"o1\"", "\"o9\"").Replace("\"type\":\"diagram\"", "\"type\":\"explode\""), A6bFx.Good().Replace("\"o1\"", "\"o8\"").Replace("\"type\":\"diagram\"", "\"type\":\"explode\""));
        var c = Make(m, A6bFx.Ctx());
        var r = await c.ExplainAsync("x");
        Assert.Equal("NO_GROUNDED_ITEMS", r.CodeWire); Assert.Equal(2, m.Calls.Count);
        Assert.Matches("no item was anchored to the screen", r.Error); Assert.Null(c.Current());
        Assert.Matches("rejected: no item was anchored", m.Calls[1].Prompt);
    }

    [Fact]
    public async Task Failure_BAD_MODEL_ANSWER_for_junk_twice_and_not_stored()
    {
        var m = new A6bScriptedModel("sorry I cannot", "still not json");
        var c = Make(m, A6bFx.Ctx());
        var r = await c.ExplainAsync("x");
        Assert.Equal("BAD_MODEL_ANSWER", r.CodeWire); Assert.Equal(2, m.Calls.Count); Assert.Contains("not valid JSON", m.Calls[1].Prompt);
        Assert.Null(c.Current());
    }

    [Fact]
    public async Task Failure_MODEL_ERROR_carries_the_message_and_is_not_retried()
    {
        var m = new A6bScriptedModel(new InvalidOperationException("engine down"), "unused");
        var r = await Make(m, A6bFx.Ctx()).ExplainAsync("x");
        Assert.Equal("MODEL_ERROR", r.CodeWire); Assert.Contains("engine down", r.Error); Assert.Single(m.Calls);
    }

    [Fact]
    public async Task Retry_after_junk_then_good_answer_succeeds()
    {
        var m = new A6bScriptedModel("not json at all", A6bFx.Good());
        var r = await Make(m, A6bFx.Ctx()).ExplainAsync("x", ScreenLang.English);
        Assert.True(r.Ok); Assert.Equal(2, m.Calls.Count);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed_as_a_model_error()
    {
        using var cts = new CancellationTokenSource();
        var c = new ScreenCompanion((s, p, ct) => throw new OperationCanceledException(ct), new A6bFakeSource(A6bFx.Ctx()));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.ExplainAsync("x", ScreenLang.English, ScreenLang.English, cts.Token));
    }

    [Fact]
    public void Failure_code_wire_names_are_the_legacy_ones()
    {
        Assert.Equal(new[] { "NO_MODEL", "SCREEN_UNREADABLE", "NOTHING_TO_READ", "NO_GROUNDED_ITEMS", "BAD_MODEL_ANSWER", "MODEL_ERROR" },
            Enum.GetValues<ScreenFailureCode>().Select(x => x.ToWire()).ToArray());
    }

    [Fact]
    public async Task Store_ttl_expiry_clear_and_replacement()
    {
        var t = new A6bFakeTime();
        var c = Make(new A6bScriptedModel(A6bFx.Good(), A6bFx.Good()), A6bFx.Ctx(), t);
        var r1 = await c.ExplainAsync("x", ScreenLang.English);
        Assert.NotNull(c.Current());
        Assert.Equal(r1.Overlay!.CreatedAt + TimeSpan.FromMinutes(10), r1.Overlay.ExpiresAt);
        t.Advance(TimeSpan.FromMinutes(9)); Assert.NotNull(c.Current());
        t.Advance(TimeSpan.FromMinutes(2)); Assert.Null(c.Current());

        var r2 = await c.ExplainAsync("x", ScreenLang.English);
        Assert.NotEqual(r1.Overlay.Id, r2.Overlay!.Id);
        Assert.Equal("Overlay hata diya.", c.Clear(ScreenLang.Hinglish).Reply);
        var again = c.Clear(ScreenLang.English);
        Assert.False(again.Cleared); Assert.Equal("There was nothing to hide.", again.Reply); Assert.Null(c.Current());
    }

    [Fact]
    public void Store_set_get_clear_with_custom_ttl()
    {
        var t = new A6bFakeTime(); var s = new OverlayStore(t, TimeSpan.FromSeconds(30));
        Assert.Null(s.Get()); Assert.False(s.Clear());
        var ov = s.Set(new Overlay("", default, default, ScreenLang.English, "t", "s", A6bFx.Ctx().Window, A6bFx.Ctx().Screen, Array.Empty<OverlayShape>(), "r"));
        Assert.Equal("ov_1", ov.Id); Assert.Equal(t.GetUtcNow(), ov.CreatedAt);
        t.Advance(TimeSpan.FromSeconds(30)); Assert.NotNull(s.Get());
        t.Advance(TimeSpan.FromSeconds(1)); Assert.Null(s.Get());
        Assert.Equal("ov_2", s.Set(ov).Id);
        Assert.True(s.Clear()); Assert.Null(s.Get());
    }

    [Fact]
    public async Task Events_are_reported()
    {
        var events = new List<string>();
        var c = new ScreenCompanion(new A6bScriptedModel(A6bFx.Good()).Delegate, new A6bFakeSource(A6bFx.Ctx()), onEvent: (n, _) => events.Add(n));
        await c.ExplainAsync("x", ScreenLang.English); c.Clear();
        Assert.Equal(new[] { "OVERLAY_SHOWN", "OVERLAY_CLEARED" }, events);
    }
}
