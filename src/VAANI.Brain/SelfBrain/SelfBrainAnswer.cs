// Reads the self brain's grammar-constrained answer {kind, language, reply, action, target, args} (SelfBrainPrompt.Schema). Strict: one JSON
// object, closed kind / language / action names; anything else is unusable (the ladder moves on, it never guesses). Pure, never throws.
using System.Text.Json;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Brain.SelfBrain;

public enum SelfBrainKind { Reply, Ask, Search, Act }

public sealed record SelfBrainAnswer(SelfBrainKind Kind, LanguageCode Language, string Reply, string? Action, string Target, IReadOnlyDictionary<string, string> Args)
{
    public const int ReplyMax = 1200, TargetMax = 300, ArgsMax = 6, ArgMax = 300;

    /// <summary>The answer, or null with <paramref name="reason"/> (a short closed reason, never the text).</summary>
    public static SelfBrainAnswer? Parse(string? raw, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(raw)) { reason = "empty"; return null; }
        var text = raw.Trim();
        var a = text.IndexOf('{');
        var b = text.LastIndexOf('}');
        if (a < 0 || b <= a) { reason = "no_json"; return null; }
        try
        {
            using var doc = JsonDocument.Parse(text[a..(b + 1)]);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { reason = "not_object"; return null; }
            var kindRaw = Str(root, "kind");
            SelfBrainKind kind;
            switch (kindRaw)
            {
                case "reply": kind = SelfBrainKind.Reply; break;
                case "ask": kind = SelfBrainKind.Ask; break;
                case "search": kind = SelfBrainKind.Search; break;
                case "act": kind = SelfBrainKind.Act; break;
                default: reason = "bad_kind"; return null;
            }
            ConversationWire.TryParseLanguage(Str(root, "language"), out var lang);   // Auto when missing: the person's setting is used anyway
            var reply = (Str(root, "reply") ?? "").Trim();
            if (reply.Length > ReplyMax) reply = ConversationText.Clip(reply, ReplyMax);
            var action = Str(root, "action")?.Trim();
            if (string.IsNullOrEmpty(action) || action == "none") action = null;
            var target = (Str(root, "target") ?? "").Trim();
            if (target.Length > TargetMax) target = ConversationText.Clip(target, TargetMax);
            var args = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("args", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in argsEl.EnumerateObject())
                {
                    if (args.Count >= ArgsMax) break;
                    if (!ConversationText.IsIdentifier(p.Name, ConversationPlanValidator.ArgKeyMax)) { reason = "bad_arg_name"; return null; }
                    var v = p.Value.ValueKind switch
                    {
                        JsonValueKind.String => p.Value.GetString() ?? "",
                        JsonValueKind.Number => p.Value.GetRawText(),
                        _ => null,
                    };
                    if (v is null) { reason = "bad_arg_value"; return null; }
                    args[p.Name] = ConversationText.Clip(v, ArgMax);
                }
            }
            // the grammar makes the model pick the action FIRST: a reply / ask that named a real action is that action (measured 2026-12-14: the 2B
            // wrote action volume_set + kind reply + "volume ab 30% hai" - the words claimed an act that never ran). As an act it is checked against
            // the catalogue and always confirmed by the person; its words are never shown as if it had been done.
            if (action is not null && kind is SelfBrainKind.Reply or SelfBrainKind.Ask) kind = SelfBrainKind.Act;
            switch (kind)
            {
                case SelfBrainKind.Reply or SelfBrainKind.Ask when reply.Length == 0:
                    reason = "no_reply"; return null;
                case SelfBrainKind.Act when action is null:
                    reason = "act_without_action"; return null;
                case SelfBrainKind.Search when target.Length == 0 && reply.Length == 0:
                    // a search without words: the ladder uses the person's sentence (sanitised) as the query
                    break;
            }
            return new SelfBrainAnswer(kind, lang, reply, kind == SelfBrainKind.Act ? action : null, target, args);
        }
        catch (JsonException) { reason = "bad_json"; return null; }
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
}
