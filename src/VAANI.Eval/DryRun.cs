// vaani-eval: the built-in scripted model for --dry-run. It reads the sentence out of the prompt and answers from the SET'S OWN expectation
// (oracle), wrongly on purpose (wrong) or with unusable text (blank). It exists so CI can test the CLI without a model.
// Reports made with it say exactly "DRY-RUN: scripted model, not a measurement" and prove nothing about any real model.
using System.Text.Json;
using VAANI.Brain.Ears;
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears.Evaluation;
using VAANI.Eval.Sets;

namespace VAANI.Eval;

public static class DryRunClients
{
    public const string ModelName = "dry-run-scripted";

    /// <summary>The sentence of a "Situation: ...\nSentence: {json}\nAnswer:" prompt, or null.</summary>
    public static string? SentenceOf(string prompt)
    {
        var i = prompt.LastIndexOf("\nSentence: ", StringComparison.Ordinal);
        if (i < 0) return null;
        var rest = prompt[(i + "\nSentence: ".Length)..];
        var end = rest.LastIndexOf("\nAnswer:", StringComparison.Ordinal);
        if (end >= 0) rest = rest[..end];
        try { return JsonSerializer.Deserialize<string>(rest); } catch (JsonException) { return null; }
    }

    public static IChatClient ForEars(SealedSet set, DryRunMode mode)
    {
        var byText = set.Items.GroupBy(i => i.Text, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return new ScriptedChatClient(ModelName, (_, user, _) =>
        {
            var s = SentenceOf(user);
            if (mode == DryRunMode.Blank) return Task.FromResult("I am a scripted model without an answer.");
            if (mode == DryRunMode.Wrong) return Task.FromResult("{\"addressed\":\"yes\",\"act\":\"stop_all\",\"confidence\":0.9,\"reason\":\"scripted wrong answer\"}");
            if (s is null || !byText.TryGetValue(s, out var it)) return Task.FromResult("{\"addressed\":\"unsure\",\"act\":\"unclear\",\"confidence\":0.3,\"reason\":\"scripted: sentence not in set\"}");
            var target = it.ExpectedAct == EarsAct.CancelOne && it.ExpectedTarget is not null ? $"\"target\":{JsonSerializer.Serialize(it.ExpectedTarget)}," : "";
            return Task.FromResult($"{{\"addressed\":\"{EarsWire.Addressed(it.ExpectedAddressed)}\",\"act\":\"{EarsWire.Act(it.ExpectedAct)}\",{target}\"confidence\":0.9,\"reason\":\"scripted oracle\"}}");
        });
    }

    /// <summary>Planner set: oracle answers the expected outcome; wrong always replies "Okay."; blank is unusable text.</summary>
    public static IChatClient ForPlanner(PlannerSealedSet set, DryRunMode mode)
    {
        var byText = set.Items.GroupBy(i => i.Text, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return new ScriptedChatClient(ModelName, (_, user, _) =>
        {
            if (mode == DryRunMode.Blank) return Task.FromResult(Blank);
            var s = SentenceOf(user);
            if (mode == DryRunMode.Wrong || s is null || !byText.TryGetValue(s, out var it)) return Task.FromResult(Plan("reply", "english", false, "normal", null));
            var lang = ConversationWire.Language(it.Lang);
            return Task.FromResult(it.ExpectedOutcome switch
            {
                PlannerOutcome.Reply => Plan("reply", lang, false, "normal", null),
                PlannerOutcome.Clarify => Plan("reply", lang, false, "normal", null, clarifying: true),
                PlannerOutcome.Act => Plan("act", lang, false, "normal", null),
                PlannerOutcome.Work => Plan("work", lang, false, "normal", "code", "small", 400),
                _ => Plan("remember", lang, false, "normal", null),
            });
        });
    }

    /// <summary>Escalation set: oracle answers the item's own reference reading (kind, category, size, tokens, confidence); wrong always replies.</summary>
    public static IChatClient ForEscalation(EscalationSealedSet set, DryRunMode mode)
    {
        var byText = set.Items.GroupBy(i => i.Text, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return new ScriptedChatClient(ModelName, (_, user, _) =>
        {
            if (mode == DryRunMode.Blank) return Task.FromResult(Blank);
            var s = SentenceOf(user);
            if (mode == DryRunMode.Wrong || s is null || !byText.TryGetValue(s, out var it)) return Task.FromResult(Plan("reply", "english", false, "normal", null));
            var r = it.Reference;
            var lang = ConversationWire.Language(it.Lang);
            var hint = it.SizeClass == TaskSizeClass.Large;
            var priv = ConversationWire.Privacy(it.Privacy);
            return Task.FromResult(r.Kind == TurnKind.Work
                ? Plan("work", lang, hint, priv, ConversationWire.Category(r.Category), ConversationWire.Size(r.Size), r.EstimatedOutputTokens, r.Confidence)
                : Plan(ConversationWire.Kind(r.Kind), lang, hint, priv, null, conf: r.Confidence));
        });
    }

    private const string Blank = "I am a scripted model without an answer.";

    private static string Plan(string kind, string lang, bool big, string privacy, string? category, string size = "small", int tokens = 0, double conf = 0.9, bool clarifying = false)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"{{\"kind\":\"{kind}\",\"language\":\"{lang}\",\"confidence\":{conf.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"needs_big_brain\":{(big ? "true" : "false")},");
        if (big) sb.Append("\"big_brain_reason\":\"scripted\",");
        sb.Append($"\"clarifying_question\":{(clarifying ? "true" : "false")},\"privacy\":\"{privacy}\",\"why\":\"scripted\"");
        sb.Append(kind switch
        {
            "reply" => ",\"reply\":\"Okay.\"",
            "act" => ",\"action\":{\"action\":\"open_app\",\"target\":\"notes\"}",
            "remember" => ",\"memory\":{\"text\":\"scripted memory\",\"topic\":\"general\"}",
            _ => $",\"work\":{{\"goal\":\"scripted task\",\"category\":\"{category}\",\"size\":\"{size}\",\"estimated_output_tokens\":{tokens}}}",
        });
        sb.Append('}');
        return sb.ToString();
    }
}
