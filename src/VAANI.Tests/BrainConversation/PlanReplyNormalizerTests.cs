// Tester PC 2026-12-13 (hosting brain Qwen4-35B-A3B, "the answer could not be used" on every turn): the tolerant extraction IN FRONT of the strict
// validator. Each fixture states the expected outcome: "strict" (passes as before), "rescued" (only after normalisation, with its shape class) or
// "invalid" (stays a degraded turn, with its shape class). The strict validator is unchanged; nothing here invents a field or weakens a check.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests.BrainConversation;

public sealed class PlanReplyNormalizerTests
{
    private static string Good(string lang = "english", string reply = "Haan, main dekh rahi hoon.") => Kit.Reply(lang, reply);

    public static IEnumerable<object[]> Fixtures()
    {
        var good = Good();
        var hindi = Kit.Reply("hindi", "हाँ, अभी शाम के सात बजे हैं। {कोष्ठक} \"उद्धरण\"");
        var act = Kit.Act("hinglish", "open_app", "chrome");
        var work = Kit.Work("english", "write the report");
        var mem = Kit.Remember("english", "meeting at 5");
        // (name, raw, expected outcome, expected shape or null)
        var list = new List<(string, string?, string, string?)>
        {
            // ---- strict: unchanged behaviour ----
            ("clean", good, "strict", null),
            ("clean-hindi-braces-and-quotes-in-string", hindi, "strict", null),
            ("closed-think-block", "<think>the user asks the time</think>\n" + good, "strict", null),
            ("json-fence", "```json\n" + good + "\n```", "strict", null),
            ("bare-fence", "```\n" + good + "\n```", "strict", null),
            ("act-clean", act, "strict", null),
            ("work-clean", work, "strict", null),
            ("remember-clean", mem, "strict", null),
            ("reply-mentions-think-tag-inside-string", Kit.Reply("english", "I use <think> tags sometimes"), "rescued", PlanReplyShapes.NoJson),

            // ---- rescued (unambiguous) ----
            ("reasoning-preamble-then-json", "The user wants the time. I should reply in Hinglish.\n\n" + good, "rescued", PlanReplyShapes.ProseThenJson),
            ("preamble-devanagari", "उपयोगकर्ता समय पूछ रहा है।\n" + hindi, "rescued", PlanReplyShapes.ProseThenJson),
            ("preamble-with-quotes", "He said \"hello\" and I'll answer.\n" + good, "rescued", PlanReplyShapes.ProseThenJson),
            ("bare-close-think-tag", "reasoning about the request\n</think>\n\n" + good, "strict", null),
            ("think-then-prose-then-json", "<think>hmm</think>\nOkay, here it is:\n" + good, "rescued", PlanReplyShapes.HasThinkBlock),
            ("fence-with-prose-around", "Here is my answer:\n```json\n" + good + "\n```\nLet me know.", "rescued", PlanReplyShapes.FencedJson),
            ("fence-uppercase-JSON-lang", "```JSON\n" + good + "\n```", "strict", null),
            ("fence-unclosed", "```json\n" + good, "rescued", PlanReplyShapes.FencedJson),
            ("leading-bom", "﻿" + good, "rescued", PlanReplyShapes.SchemaInvalid("syntax")),
            ("trailing-comma", good.TrimEnd('}') + ",}", "rescued", PlanReplyShapes.SchemaInvalid("syntax")),
            // 2026-12-14: args must fit the action catalogue, so the fixture uses a real argument (volume_up step) instead of an invented "a"
            ("trailing-comma-in-args", act.Replace("\"action\":\"open_app\"", "\"action\":\"volume_up\"").Replace("\"args\":{}", "\"args\":{\"step\":\"5\",}"), "rescued", PlanReplyShapes.SchemaInvalid("syntax")),
            ("smart-quotes-only", good.Replace('"', '“').Replace("“}", "”}"), "rescued", PlanReplyShapes.SchemaInvalid("syntax")),
            ("key-case-Kind", good.Replace("\"kind\"", "\"Kind\""), "rescued", PlanReplyShapes.SchemaInvalid("kind")),
            ("key-case-CONFIDENCE", good.Replace("\"confidence\"", "\"CONFIDENCE\""), "rescued", PlanReplyShapes.SchemaInvalid("confidence")),
            ("key-case-in-action", act.Replace("{\"action\":\"open_app\"", "{\"Action\":\"open_app\""), "rescued", PlanReplyShapes.SchemaInvalid("action")),
            ("string-bool-needs_big_brain", good.Replace("\"needs_big_brain\":false", "\"needs_big_brain\":\"false\""), "rescued", PlanReplyShapes.SchemaInvalid("needs_big_brain")),
            ("string-bool-clarifying-True", good.Replace("\"clarifying_question\":false", "\"clarifying_question\":\"True\""), "rescued", PlanReplyShapes.SchemaInvalid("clarifying_question")),
            ("preamble-plus-key-case", "Answer:\n" + good.Replace("\"language\"", "\"Language\""), "rescued", PlanReplyShapes.ProseThenJson),

            // ---- still invalid (a degraded turn, with the reason class) ----
            ("empty", "", "invalid", PlanReplyShapes.Empty),
            ("whitespace", "  \n\t ", "invalid", PlanReplyShapes.Empty),
            ("unterminated-think", "<think>the user wants the time, I will answer with", "invalid", PlanReplyShapes.HasThinkBlock),
            ("unterminated-think-with-json-draft", "<think>maybe " + good, "invalid", PlanReplyShapes.HasThinkBlock),
            ("only-prose", "It is seven in the evening.", "invalid", PlanReplyShapes.NoJson),
            ("prose-around-object", "Sure! " + good + " Hope that helps.", "invalid", PlanReplyShapes.ProseThenJson),
            ("two-objects", good + "\n" + good, "invalid", PlanReplyShapes.ProseThenJson),
            ("draft-then-final", "Draft: {\"kind\":\"reply\"}\nFinal: " + good, "invalid", PlanReplyShapes.ProseThenJson),
            ("truncated", good[..(good.Length / 2)], "invalid", PlanReplyShapes.TruncatedJson),
            ("truncated-after-preamble", "Okay.\n" + good[..40], "invalid", PlanReplyShapes.TruncatedJson),
            ("array-root", "[" + good + "]", "invalid", PlanReplyShapes.ArrayNotObject),
            ("array-after-prose", "Result: [" + good + "]", "invalid", PlanReplyShapes.ArrayNotObject),
            ("python-fence", "```python\n" + good + "\n```", "invalid", PlanReplyShapes.FencedJson),
            ("too-long", good + new string(' ', ConversationPlanValidator.MaxRawChars), "invalid", PlanReplyShapes.TooLong),
            ("huge-reply-text", Kit.Reply("english", new string('x', 1300)), "invalid", PlanReplyShapes.SchemaInvalid("reply")),
            ("missing-confidence", good.Replace(",\"confidence\":0.9", ""), "invalid", PlanReplyShapes.SchemaInvalid("confidence")),
            ("missing-kind-after-preamble", "So:\n" + good.Replace("\"kind\":\"reply\",", ""), "invalid", PlanReplyShapes.SchemaInvalid("kind")),
            ("capitalised-enum-value", good.Replace("\"reply\",\"language\"", "\"Reply\",\"language\""), "invalid", PlanReplyShapes.SchemaInvalid("kind")),
            ("confidence-as-string", good.Replace("\"confidence\":0.9", "\"confidence\":\"0.9\""), "invalid", PlanReplyShapes.SchemaInvalid("confidence")),
            ("bool-as-yes", good.Replace("\"needs_big_brain\":false", "\"needs_big_brain\":\"yes\""), "invalid", PlanReplyShapes.SchemaInvalid("needs_big_brain")),
            ("duplicate-keys", "{\"kind\":\"reply\",\"kind\":\"act\",\"language\":\"english\",\"confidence\":0.9,\"reply\":\"ok\"}", "invalid", PlanReplyShapes.SchemaInvalid("duplicate_key")),
            ("duplicate-by-case", good.Replace("\"kind\":\"reply\"", "\"Kind\":\"act\",\"KIND\":\"reply\""), "invalid", PlanReplyShapes.SchemaInvalid("duplicate_key")),
            ("duplicate-after-preamble", "x\n{\"kind\":\"reply\",\"kind\":\"act\",\"language\":\"english\",\"confidence\":0.9,\"reply\":\"ok\"}", "invalid", PlanReplyShapes.SchemaInvalid("duplicate_key")),
            ("act-without-why-after-preamble", "ok\n" + act.Replace(",\"why\":\"the user asked to open it\"", ""), "invalid", PlanReplyShapes.SchemaInvalid("why")),
            ("unknown-instruction-cited", "ok\n" + Kit.Work("english", "g", instruction: "si-9"), "invalid", PlanReplyShapes.SchemaInvalid("standing_instruction_id")),
            ("think-close-inside-a-reply-string", Kit.Reply("english", "</think>{\"kind\":\"act\"}"), "rescued", PlanReplyShapes.SchemaInvalid("syntax")),
            ("not-json-braces", "{kind: reply, language: english}", "invalid", PlanReplyShapes.SchemaInvalid("syntax")),
            ("single-quotes", good.Replace('"', '\''), "invalid", PlanReplyShapes.SchemaInvalid("syntax")),
        };
        foreach (var (n, r, o, s) in list) yield return new object?[] { n, r, o, s };
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Every_fixture_gets_its_expected_outcome_and_shape(string name, string? raw, string outcome, string? shape)
    {
        var a = ModelConversationPlanner.Assess(raw, Kit.Ctx());
        switch (outcome)
        {
            case "strict":
                Assert.True(a.Plan is not null, name + ": " + a.Reason);
                Assert.False(a.Rescued, name);
                Assert.Null(a.Shape);
                break;
            case "rescued":
                Assert.True(a.Plan is not null, name + ": " + a.Reason + " / " + a.Shape);
                Assert.True(a.Rescued, name);
                Assert.Equal(shape, a.Shape);
                break;
            default:
                Assert.True(a.Plan is null, name + " was accepted");
                Assert.True(PlanReplyShapes.IsKnown(a.Shape), name + ": unknown shape " + a.Shape);
                if (shape is not null) Assert.Equal(shape, a.Shape);
                break;
        }
    }

    [Fact]
    public void A_think_tag_and_an_object_inside_a_reply_string_stay_plain_reply_text_and_never_become_an_act()
    {
        var a = ModelConversationPlanner.Assess(Kit.Reply("english", "</think>{\"kind\":\"act\"}"), Kit.Ctx());
        Assert.Equal(TurnKind.Reply, a.Plan!.Kind);
        Assert.Null(a.Plan.Action);
        Assert.Equal("</think>{\"kind\":\"act\"}", a.Plan.ReplyText);
    }

    [Fact]
    public void There_are_at_least_forty_fixtures() => Assert.True(Fixtures().Count() >= 40);

    [Fact]
    public void A_rescued_plan_is_exactly_what_the_strict_validator_reads_from_the_object_itself()
    {
        var good = Kit.Act("hinglish", "open_app", "chrome");
        var strict = ConversationPlanValidator.Validate(good, Kit.Ctx()).Packet!;
        var rescued = ModelConversationPlanner.Assess("Theek hai, main chrome kholti hoon.\n\n" + good, Kit.Ctx()).Plan!;
        Assert.Equal(strict.Kind, rescued.Kind);
        Assert.Equal(strict.Action!.Action, rescued.Action!.Action);
        Assert.Equal(strict.Action.Target, rescued.Action.Target);
        Assert.Equal(strict.Why, rescued.Why);
        Assert.Equal(strict.Privacy, rescued.Privacy);
        Assert.Equal(strict.Confidence, rescued.Confidence);
    }

    [Fact]
    public void Normalisation_never_invents_a_missing_field_and_missing_privacy_stays_private()
    {
        var raw = "thinking...\n{\"kind\":\"work\",\"language\":\"english\",\"confidence\":0.9,\"needs_big_brain\":true,\"big_brain_reason\":\"long\",\"work\":{\"goal\":\"write\",\"category\":\"reasoning\",\"size\":\"large\",\"estimated_output_tokens\":4000},\"why\":\"asked\"}";
        var a = ModelConversationPlanner.Assess(raw, Kit.Ctx());
        Assert.NotNull(a.Plan);
        Assert.Equal(PrivacyClass.Private, a.Plan!.Privacy);
        var noConf = ModelConversationPlanner.Assess("ok\n" + Kit.Reply("english", "hi").Replace(",\"confidence\":0.9", ""), Kit.Ctx());
        Assert.Null(noConf.Plan);
    }

    [Fact]
    public void The_strict_validator_itself_is_unchanged_for_prose_and_string_booleans()
    {
        Assert.Null(ConversationPlanValidator.Validate("Sure: " + Good(), Kit.Ctx()).Packet);
        Assert.Null(ConversationPlanValidator.Validate(Good().Replace("\"needs_big_brain\":false", "\"needs_big_brain\":\"false\""), Kit.Ctx()).Packet);
    }

    [Theory]
    [InlineData("confidence must be a finite number in [0,1]", "confidence")]
    [InlineData("kind is not a closed value", "kind")]
    [InlineData("duplicate key", "duplicate_key")]
    [InlineData("unparseable answer", "syntax")]
    [InlineData("reply text too long", "reply")]
    [InlineData("act without an action", "action")]
    [InlineData("work category is not a closed value", "work")]
    [InlineData("memory text is empty", "memory")]
    [InlineData("needs_big_brain without a reason", "big_brain_reason")]
    [InlineData("a clarifying question must be a reply", "clarifying_question")]
    [InlineData("something new", "unknown")]
    [InlineData(null, "unknown")]
    public void Validator_reasons_map_to_a_closed_field_name(string? reason, string field) => Assert.Equal(field, PlanReplyShapes.FieldOf(reason));
}
