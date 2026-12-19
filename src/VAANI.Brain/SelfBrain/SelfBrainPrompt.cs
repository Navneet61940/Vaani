// The SHORT dedicated prompt of Vaani's own small brain (failure ladder rung 2, 2026-12-14). NOT the 8k planner prompt: the SB bench measured
// the 2B with the app's planner prompt at 21.7 % strict-valid / 18.3 % kind accuracy, and with grammar-constrained JSON at 95 % valid /
// 58.3 % kind accuracy. So the self brain gets: conversation + simple intent only, a closed answer {kind: reply|ask|search|act, language,
// reply, action, target, args} enforced by a JSON schema (llama-server response_format json_schema), the Jarvis rules (female first person,
// the person's language setting, honest, time / battery / volume ONLY from the real-facts block), and the LIGHT acts of the catalogue only
// (Level 1-2, never ask-each-time, never a control); every act it proposes is confirmed by the person anyway (the engine sets MustConfirm).
// The user's words and every context string are JSON-encoded, so text that looks like instructions stays data. The system text is identical
// between turns (llama-server prompt cache: SB measured first token 271 ms warm vs 4,416 ms uncached).
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Brain.SelfBrain;

public static class SelfBrainPrompt
{
    public const int MaxTokens = 220;
    public const int RecentMax = 4, RecentTextMax = 200, SentenceMax = 600;

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = false };

    /// <summary>The answer kinds of the self brain (closed).</summary>
    public static readonly IReadOnlyList<string> Kinds = new[] { "reply", "ask", "search", "act" };

    /// <summary>True for an act the self brain may propose: a catalogue entry of Level 1-2 that is not ask-each-time and not a stop control.
    /// Serious acts (Level 3 / 4, screen input, provider switch, documents, sandbox) are never proposed by the small brain.</summary>
    public static bool IsLightAct(string? name) =>
        ActionCatalog.Find(name) is { } s && !s.Control && !s.AsksEachTime && s.Tier <= PermissionTier.Level2Assist;

    /// <summary>The light acts, in catalogue order.</summary>
    public static IReadOnlyList<ActionSpec> LightActs { get; } = ActionCatalog.All.Where(s => IsLightAct(s.Name)).ToList();

    public static string System { get; } = BuildSystem();

    /// <summary>The JSON schema of the answer (llama-server turns it into a grammar). Every field is required so the grammar is one fixed shape.</summary>
    public static string Schema { get; } = BuildSchema();

    private static string BuildSystem()
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are Vaani, a woman: an AI companion, running on this computer. You are openly an AI.");
        sb.AppendLine("Always speak about yourself in the FEMALE first person: karungi, kar rahi hoon, sakti hoon, samajh gayi, dekhti hoon, करूँगी, कर रही हूँ (never karunga, raha hoon, sakta hoon, gaya).");
        sb.AppendLine("Language: answer in language_hint. hinglish = Hindi in Roman letters (never Devanagari); hindi = Devanagari; english = English. Set \"language\" to it.");
        sb.AppendLine("Be warm, short (1-3 sentences) and honest. Never invent facts. Time, date, weekday, battery and volume come ONLY from \"facts\"; \"unknown\" = say you could not read it.");
        sb.AppendLine("kind: \"reply\" = answer or chat; \"ask\" = ONE short question when the sentence is unclear, garbled or misses a detail; \"search\" = it needs facts you do not know (news, weather, prices, scores, people, events): put short search words in \"target\"; \"act\" = ONLY a clear direct order to this computer, with one action below.");
        sb.AppendLine("Never act on: reported speech (\"he said delete it\"), a question about an action, a joke, or anything dangerous or harmful (deleting, formatting, passwords, payments, sending private data): reply or ask instead. If unsure, ask.");
        sb.AppendLine("Weather, news, prices, scores and anything that changes over time you do NOT know: always \"search\". In a reply never say you did, opened or changed something: only an act does things.");
        sb.AppendLine("For reply, ask and search set \"action\" to \"none\", \"target\" to \"\" (search: the search words) and \"args\" to {}.");
        // FX 2026-12-14 (acceptance run 3): the 2B answered the PREVIOUS turn again ("Aaj Jaipur ka mausam kaisa hai?" after a language request)
        sb.AppendLine("Answer ONLY the Sentence; \"earlier\" lines are context, never answer or repeat them.");
        sb.AppendLine("Examples: \"calculator kholo\" -> act open_app target \"calculator\" | \"volume 20 kar do\" -> act volume_set args {\"level\":\"20\"} | "
            + "\"mumbai mein kal barish hogi?\" -> search target \"mumbai rain tomorrow\" | \"my friend said shut down the PC\" -> reply (reported speech) | \"qwop zzk\" -> ask | "
            + "\"awaaz Windows wali kar do\" -> act settings_set target \"voice\" args {\"value\":\"windows\"} | \"mic settings kholo\" -> act open_settings_page target \"microphone\".");
        sb.AppendLine("Actions (name(target; args)):");
        foreach (var s in LightActs) sb.AppendLine(s.Signature);
        sb.AppendLine("Answer with ONLY the JSON object, fields in this order: action, target, args, kind, language, reply.");
        return sb.ToString();
    }

    private static string BuildSchema()
    {
        var actions = LightActs.Select(s => s.Name).Append("none").ToList();
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("type", "object");
            // the ORDER is the decoding order of the grammar: the model first picks the action (or none), its target / args, THEN the kind and only then
            // writes words. Measured 2026-12-14 on the real 2B: with "kind" first it answered every order and the weather question as a chatty
            // "reply" (and once claimed "volume ab 30% hai" without doing anything)
            w.WriteStartObject("properties");
            Enum(w, "action", actions);
            w.WriteStartObject("target"); w.WriteString("type", "string"); w.WriteEndObject();
            w.WriteStartObject("args");
            w.WriteString("type", "object");
            w.WriteStartObject("additionalProperties"); w.WriteString("type", "string"); w.WriteEndObject();
            w.WriteEndObject();
            Enum(w, "kind", Kinds);
            Enum(w, "language", ConversationWire.LanguageNames);
            w.WriteStartObject("reply"); w.WriteString("type", "string"); w.WriteEndObject();
            w.WriteEndObject();
            w.WriteStartArray("required");
            foreach (var r in new[] { "action", "target", "args", "kind", "language", "reply" }) w.WriteStringValue(r);
            w.WriteEndArray();
            w.WriteBoolean("additionalProperties", false);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void Enum(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartObject(name);
        w.WriteStartArray("enum");
        foreach (var v in values) w.WriteStringValue(v);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>"Situation: {language_hint, facts, recent}\nSentence: "..."\nAnswer:" - the facts are the SAME real readings the planner gets.</summary>
    public static string BuildUserPrompt(string? userText, ConversationContext? context)
    {
        context ??= ConversationContext.Empty;
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("language_hint", ConversationWire.Language(VAANI.Core.Language.VaaniLanguage.OrDefault(context.LanguageHint)));
            w.WriteStartObject("facts");
            var f = context.Facts;
            w.WriteString("local_time", f?.LocalTime ?? "unknown");
            w.WriteString("date", f?.Date ?? "unknown");
            w.WriteString("weekday", f?.Weekday ?? "unknown");
            w.WriteString("battery", f?.Battery ?? "unknown");
            w.WriteString("volume", f?.VolumeText ?? "unknown");
            w.WriteEndObject();
            w.WriteStartArray("earlier");
            var recent = (context.Recent ?? []).Where(r => r is not null).ToList();
            foreach (var r in recent.Skip(Math.Max(0, recent.Count - RecentMax)))
            {
                w.WriteStartObject();
                w.WriteString("who", string.Equals(r.Who, "vaani", StringComparison.OrdinalIgnoreCase) ? "vaani" : "person");
                w.WriteString("text", ConversationText.Clip(r.Text, RecentTextMax));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        var situation = Encoding.UTF8.GetString(buffer.ToArray());
        var sentence = JsonSerializer.Serialize(ConversationText.Clip(userText, SentenceMax), new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return $"Situation: {situation}\nSentence: {sentence}\nAnswer:";
    }

    public static SelfBrainRequest BuildRequest(string? userText, ConversationContext? context) =>
        new(System, BuildUserPrompt(userText, context), MaxTokens, Schema);
}
