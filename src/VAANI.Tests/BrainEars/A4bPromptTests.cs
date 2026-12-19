// A4b: the ears prompt (system prompt, few-shot examples, user prompt). Ported assertions from SkillPack tests/unit/voice-understand.test.mjs
// ("the prompt carries the situation, not the sentence twice") plus new structural checks on the trilingual few-shot block.
using System.Text.Json;
using VAANI.Brain.Ears;
using Xunit;

namespace VAANI.Tests.BrainEars;

public class A4bPromptTests
{
    [Fact]
    public void System_prompt_carries_the_json_contract_and_every_act_name()
    {
        var s = EarsPrompt.System;
        Assert.Contains("{\"addressed\":\"yes|no|unsure\",\"act\":\"", s);
        Assert.Contains("\"target\":\"<running id or null>\",\"confidence\":0.0-1.0,\"reason\":\"<=12 words\"}", s);
        Assert.Contains("minified JSON", s);
        Assert.Equal(11, EarsWire.AllActs.Count);
        foreach (var act in EarsWire.AllActs) Assert.Contains(EarsWire.Act(act), s);
        foreach (var w in new[] { "stop_all", "stop_speech", "cancel_one", "answer_pending", "screen_explain", "overlay_clear", "task", "question", "chat", "not_for_me", "unclear" })
            Assert.Contains(w, s);
        // the rules the brief requires are spelled out
        Assert.Contains("NEVER commands", s);
        Assert.Contains("mat roko", s);
        Assert.Contains("मत रोको", s);
        Assert.Contains("only when pending is set", s);
        Assert.Contains("Judge the meaning, not single words", s);
        Assert.Equal(110, EarsPrompt.MaxTokens);
    }

    [Fact]
    public void System_prompt_stays_compact()
    {
        var counts = string.Join(", ", EarsPrompt.Examples.GroupBy(e => e.Language).Select(g => $"{g.Key}={g.Count()}"));
        _out.WriteLine($"EarsPrompt.System length {EarsPrompt.System.Length} chars; examples {counts}");
        Assert.InRange(EarsPrompt.System.Length, 2000, 9500);
    }

    private readonly Xunit.Abstractions.ITestOutputHelper _out;
    public A4bPromptTests(Xunit.Abstractions.ITestOutputHelper output) => _out = output;

    [Fact]
    public void At_least_twelve_examples_per_language_plus_code_switched()
    {
        var byLang = EarsPrompt.Examples.GroupBy(e => e.Language).ToDictionary(g => g.Key, g => g.Count());
        Assert.True(byLang["english"] >= 12, $"english {byLang["english"]}");
        Assert.True(byLang["hindi"] >= 12, $"hindi {byLang["hindi"]}");
        Assert.True(byLang["hinglish"] >= 12, $"hinglish {byLang["hinglish"]}");
        Assert.True(byLang["mixed"] >= 2);
        // Hindi examples are Devanagari, Hinglish examples are Roman
        foreach (var e in EarsPrompt.Examples.Where(x => x.Language == "hindi")) Assert.True(HasDevanagari(e.Sentence), e.Sentence);
        foreach (var e in EarsPrompt.Examples.Where(x => x.Language is "hinglish" or "english")) Assert.False(HasDevanagari(e.Sentence), e.Sentence);
        Assert.Contains(EarsPrompt.Examples, e => e.Sentence == "yeh page explain karo please");
        Assert.Contains(EarsPrompt.Examples, e => e.Sentence == "please sab tasks cancel kar do");
    }

    [Fact]
    public void Every_language_covers_every_situation_kind_including_negatives()
    {
        foreach (var lang in new[] { "english", "hindi", "hinglish" })
        {
            var ex = EarsPrompt.Examples.Where(e => e.Language == lang).ToList();
            var acts = ex.Select(e => ParseAnswer(e.Answer).Act).ToHashSet();
            foreach (var act in EarsWire.AllActs) Assert.True(acts.Contains(act), $"{lang} misses {EarsWire.Act(act)}");
            // negatives: reported speech, phone call and TV are not_for_me (>= 3), a question about the stop command, a negation
            Assert.True(ex.Count(e => ParseAnswer(e.Answer).Act == EarsAct.NotForMe) >= 3, lang);
            Assert.Contains(ex, e => ParseAnswer(e.Answer).Act == EarsAct.Question && e.Situation.Contains("running"));
            Assert.Contains(ex, e => ParseAnswer(e.Answer).Act == EarsAct.Chat && e.Situation.Contains("running"));
            Assert.Contains(ex, e => ParseAnswer(e.Answer).Act == EarsAct.StopSpeech && e.Situation.Contains("\"speaking\":true"));
            Assert.Contains(ex, e => ParseAnswer(e.Answer).Act == EarsAct.AnswerPending && e.Situation.Contains("pending"));
            Assert.Contains(ex, e => ParseAnswer(e.Answer).Act == EarsAct.CancelOne && ParseAnswer(e.Answer).Target is not null);
        }
    }

    [Fact]
    public void Every_example_answer_is_accepted_by_the_validator_in_its_own_situation()
    {
        foreach (var (lang, sentence, situation, answer) in EarsPrompt.Examples)
        {
            var expected = ParseAnswer(answer);
            var ctx = EarsContext.Build(InputFrom(sentence, situation));
            var p = EarsPacketValidator.Validate(answer, ctx);
            Assert.True(p is not null, $"{lang}: {sentence} -> {answer}");
            Assert.Equal(expected.Act, p!.Act);
            Assert.Equal(expected.Addressed, p.Addressed);
            Assert.Equal(expected.Target, p.Target);
            Assert.False(p.InvalidTarget);
            Assert.InRange(p.Confidence, 0.0, 1.0);
            Assert.Contains(answer, EarsPrompt.System);   // the example really is in the prompt
            Assert.True(answer.Length < 160, answer);       // one short line
            Assert.DoesNotContain("\n", answer);
        }
    }

    [Fact]
    public void Example_sentences_are_unique()
    {
        Assert.Equal(EarsPrompt.Examples.Count, EarsPrompt.Examples.Select(e => e.Sentence).Distinct().Count());
    }

    [Fact]
    public void User_prompt_carries_the_situation_not_the_sentence_twice()
    {
        var ctx = EarsContext.Build(new EarsInput
        {
            Text = "ruko",
            Via = EarsVia.Wake,
            Explicit = true,
            Speaking = true,
            Running = new[] { new RunningTask("msn_a1", "top 5 news"), new RunningTask("msn_b2", "HR website") },
            Pending = "Which folder?",
            Recent = new[] { new RecentLine("person", "hi") },
            Language = "hinglish",
            AsrConfidence = 0.87,
        });
        var p = EarsPrompt.BuildUserPrompt(ctx);
        Assert.StartsWith("Situation: {", p);
        Assert.Contains("\"speaking\":true", p);
        Assert.Contains("\"explicit\":true", p);
        Assert.Contains("\"via\":\"wake\"", p);
        Assert.Contains("\"running\":[{\"id\":\"msn_a1\",\"title\":\"top 5 news\"},{\"id\":\"msn_b2\",\"title\":\"HR website\"}]", p);
        Assert.Contains("\"pending\":\"Which folder?\"", p);
        Assert.Contains("\"recent\":[{\"who\":\"person\",\"text\":\"hi\"}]", p);
        Assert.Contains("\"language\":\"hinglish\"", p);
        Assert.Contains("\"asrConfidence\":0.87", p);
        Assert.Contains("\nSentence: \"ruko\"\nAnswer:", p);
        Assert.EndsWith("Answer:", p);
        Assert.DoesNotContain("\"sentence\"", p);
        Assert.Equal(1, Count(p, "ruko"));

        // the situation line is valid JSON with exactly the documented keys, in order
        var line = p.Split('\n')[0]["Situation: ".Length..];
        using var doc = JsonDocument.Parse(line);
        Assert.Equal(new[] { "via", "explicit", "speaking", "running", "pending", "recent", "language", "asrConfidence" },
            doc.RootElement.EnumerateObject().Select(x => x.Name).ToArray());
    }

    [Fact]
    public void User_prompt_keeps_devanagari_readable_and_quotes_escaped()
    {
        var ctx = EarsContext.Build(new EarsInput
        {
            Text = "सब काम बंद करो \"अभी\"",
            Running = new[] { new RunningTask("t1", "समाचार सारांश") },
            Recent = Array.Empty<RecentLine>(),
        });
        var p = EarsPrompt.BuildUserPrompt(ctx);
        Assert.Contains("Sentence: \"सब काम बंद करो \\\"अभी\\\"\"", p);
        Assert.Contains("\"title\":\"समाचार सारांश\"", p);
        Assert.DoesNotContain("\\u09", p);
        Assert.DoesNotContain("\\u0", p.Replace("\\\"", ""));
        Assert.Contains("\"pending\":null", p);
        Assert.Contains("\"via\":\"unknown\"", p);
    }

    [Fact]
    public void Build_request_uses_the_system_prompt_and_110_tokens()
    {
        var ctx = EarsContext.Build(new EarsInput { Text = "stop all tasks", Running = Array.Empty<RunningTask>(), Recent = Array.Empty<RecentLine>() });
        var r = EarsPrompt.BuildRequest(ctx);
        Assert.Same(EarsPrompt.System, r.System);
        Assert.Equal(110, r.MaxTokens);
        Assert.Equal(EarsPrompt.BuildUserPrompt(ctx), r.Prompt);
    }

    // ---- helpers ----
    internal static EarsInput InputFrom(string sentence, string situationJson)
    {
        using var doc = JsonDocument.Parse(situationJson);
        var root = doc.RootElement;
        var running = new List<RunningTask>();
        if (root.TryGetProperty("running", out var r))
            foreach (var x in r.EnumerateArray()) running.Add(new RunningTask(x.GetProperty("id").GetString()!, x.GetProperty("title").GetString()!));
        return new EarsInput
        {
            Text = sentence,
            Via = EarsVia.Unknown,
            Explicit = root.TryGetProperty("explicit", out var e) && e.GetBoolean(),
            Speaking = root.TryGetProperty("speaking", out var s) && s.GetBoolean(),
            Running = running,
            Pending = root.TryGetProperty("pending", out var p) ? p.GetString() : null,
            Recent = Array.Empty<RecentLine>(),
        };
    }

    internal static (EarsAddressed Addressed, EarsAct Act, string? Target) ParseAnswer(string answer)
    {
        using var doc = JsonDocument.Parse(answer);
        var root = doc.RootElement;
        Assert.Equal(new[] { "addressed", "act", "target", "confidence", "reason" }, root.EnumerateObject().Select(x => x.Name).ToArray());
        Assert.True(EarsWire.TryParseAct(root.GetProperty("act").GetString(), out var act));
        var addressedWire = root.GetProperty("addressed").GetString();
        var addressed = Enum.GetValues<EarsAddressed>().Single(a => EarsWire.Addressed(a) == addressedWire);
        var t = root.GetProperty("target");
        var reason = root.GetProperty("reason").GetString()!;
        Assert.True(reason.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 12, reason);
        return (addressed, act, t.ValueKind == JsonValueKind.Null ? null : t.GetString());
    }

    private static bool HasDevanagari(string s) => s.Any(c => c >= 'ऀ' && c <= 'ॿ');

    private static int Count(string s, string sub)
    {
        int n = 0, i = 0;
        while ((i = s.IndexOf(sub, i, StringComparison.Ordinal)) >= 0) { n++; i += sub.Length; }
        return n;
    }
}
