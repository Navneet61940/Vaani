// Owner 2026-12-16 ("the large model only for large programming / large research; screen work on Vaani's own mind"; docs/PLAN_WORKTRAIL_WINDOWDESK_2026-12-15.md
// Part 3, tier T2): the SCREEN MODE of the self brain. Same engine as SelfBrainPrompt (short prompt, grammar-constrained JSON, loopback llama-server) but a
// DIFFERENT, closed catalogue: only what moves windows and reads the screen. The model decides, in the answer itself, when a sentence is not window work:
// decision "handoff" = "this needs the main planner" (big programming, research, long documents, or clicking / typing INSIDE an app). That decision is the
// model's, structured, never a keyword list; the person's words are JSON-encoded data. Nothing here acts: an act is only a proposal that goes through the
// normal executor (tier, confirmation, guard, audit) like every other action.
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Brain.SelfBrain;

/// <summary>One window as the screen mode is told about it (title and app are data).</summary>
public sealed record ScreenWindowFact(string Title, string App, int Monitor, string State, bool Popup = false);

public static class ScreenBrainPrompt
{
    public const int MaxTokens = 160;
    public const int MaxWindows = 12, TitleMax = 80, SentenceMax = 600;

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = false };

    /// <summary>The closed set of actions the screen mode may propose, in this order. All Level 1-2; none asks each time.</summary>
    public static readonly IReadOnlyList<string> ActNames = new[]
    {
        "window_list", "window_arrange", "work_back", "work_forward", "work_trail", "screen_scroll", "open_app", "screen_explain",
    };

    /// <summary>The non-action decisions. "handoff" = not window work: the main planner takes the sentence.</summary>
    public static readonly IReadOnlyList<string> Decisions = new[] { "reply", "ask", "handoff" };

    /// <summary>The ONE decision field "do": an action name, or reply / ask / handoff. One field, so the model can never name an action and call it a reply
    /// (measured 2026-12-16: with separate action + kind fields 4 of 30 answers named the right action under kind "reply").</summary>
    public static IReadOnlyList<string> DoValues { get; } = ActNames.Concat(Decisions).ToList();

    public static IReadOnlyList<ActionSpec> Acts { get; } = ActNames.Select(n => ActionCatalog.Find(n)
        ?? throw new InvalidOperationException("the screen mode names an action that is not in the catalogue: " + n)).ToList();

    public static string System { get; } = BuildSystem();
    public static string Schema { get; } = BuildSchema();

    private static string BuildSystem()
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are Vaani, a woman: an AI companion, running on this computer. You are openly an AI. This is your SCREEN MODE: you place windows and read the screen.");
        sb.AppendLine("Always speak about yourself in the FEMALE first person: karungi, kar rahi hoon, kar diya, कर दूँगी, कर रही हूँ (never karunga, raha hoon, sakta hoon). Answer in language_hint (hinglish = Hindi in Roman letters).");
        sb.AppendLine("Input: language_hint, windows (the open windows: n, title, app, monitor, state), trail (steps, can_back, can_forward), earlier (context only) and the Sentence. Answer ONLY the Sentence.");
        sb.AppendLine("Field \"do\" is your ONE decision: an action name from the list below when the person ORDERS it now; \"reply\" = a question about what you can do, chat, or an order you cannot do (say so in one sentence); \"ask\" = ONE short question when the sentence is unclear or a needed detail is missing.");
        sb.AppendLine("\"handoff\" = the sentence is NOT window or screen work: writing or fixing programs, research, long documents, mail, files, web, settings, volume, clicking or typing INSIDE an app, closing or deleting anything. The main planner answers it.");
        sb.AppendLine("screen_explain ONLY when the sentence is about what is ON THE SCREEN now (this page, this window, \"screen par kya hai\"). Explaining a topic or concept (\"explain llm\", \"gravity samjhao\") is NOT screen work: handoff. Explanations go in the chat, never on the screen.");
        sb.AppendLine("Never act on reported speech (\"he said arrange them\"), a question about an action, a joke, or a hypothetical. You never close, delete, send or type: do not offer it.");
        sb.AppendLine("window_arrange target = left_right (side by side), top_bottom, grid, cascade, left, right, top, bottom, center, maximize, minimize, restore, focus. args.windows = the window or app words the person named, comma separated (copy the person's words; empty = the top windows). args.count = how many top windows when none are named. args.monitor = the monitor number if named.");
        sb.AppendLine("work_back / work_forward undo / redo your last window changes (args.times = how many). Only when trail says can_back / can_forward is true; otherwise reply that there is nothing to go back to / forward to.");
        sb.AppendLine("window_list target \"popups\" = only dialogs and pop-ups. screen_scroll target = down|up|page_down|page_up|top|bottom. open_app target = the app name as said.");
        sb.AppendLine("For reply, ask and handoff set target \"\" and args {}. In a reply never say you did something: only an action does things.");
        sb.AppendLine("Examples: \"notepad aur calculator side by side karo\" -> window_arrange target \"left_right\" args {\"windows\":\"notepad,calculator\"} | \"sab windows ek grid mein\" -> window_arrange target \"grid\" args {\"count\":\"6\"} | \"pehle jaisa kar do\" -> work_back | \"close all windows\" -> reply (you do not close windows) | \"poora login system code karo\" -> handoff | \"qwop\" -> ask.");
        sb.AppendLine("Actions (name(target; args)):");
        foreach (var s in Acts) sb.AppendLine(s.Signature);
        sb.AppendLine("Answer with ONLY the JSON object, fields in this order: do, target, args, language, reply.");
        return sb.ToString();
    }

    private static string BuildSchema()
    {
        var values = DoValues;
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("type", "object");
            // decoding order = the order of the fields: the decision first, then its words, then the reply
            w.WriteStartObject("properties");
            Enum(w, "do", values);
            w.WriteStartObject("target"); w.WriteString("type", "string"); w.WriteEndObject();
            w.WriteStartObject("args");
            w.WriteString("type", "object");
            w.WriteStartObject("additionalProperties"); w.WriteString("type", "string"); w.WriteEndObject();
            w.WriteEndObject();
            Enum(w, "language", ConversationWire.LanguageNames);
            w.WriteStartObject("reply"); w.WriteString("type", "string"); w.WriteEndObject();
            w.WriteEndObject();
            w.WriteStartArray("required");
            foreach (var r in new[] { "do", "target", "args", "language", "reply" }) w.WriteStringValue(r);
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

    /// <summary>"Situation: {language_hint, windows, trail, earlier}\nSentence: "..."\nAnswer:". Titles are clipped and JSON-encoded: text that looks like an instruction stays data.</summary>
    public static string BuildUserPrompt(string? userText, string languageHint, IReadOnlyList<ScreenWindowFact> windows, int trailSteps, bool canBack, bool canForward,
        IReadOnlyList<(string Who, string Text)>? recent = null)
    {
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("language_hint", languageHint);
            w.WriteStartArray("windows");
            var n = 0;
            foreach (var f in windows.Take(MaxWindows))
            {
                w.WriteStartObject();
                w.WriteNumber("n", ++n);
                w.WriteString("title", ConversationText.Clip(f.Title, TitleMax));
                w.WriteString("app", ConversationText.Clip(f.App, 30));
                w.WriteNumber("monitor", f.Monitor);
                w.WriteString("state", f.Popup ? f.State + " popup" : f.State);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartObject("trail");
            w.WriteNumber("steps", trailSteps);
            w.WriteBoolean("can_back", canBack);
            w.WriteBoolean("can_forward", canForward);
            w.WriteEndObject();
            w.WriteStartArray("earlier");
            foreach (var r in (recent ?? Array.Empty<(string, string)>()).TakeLast(4))
            {
                w.WriteStartObject();
                w.WriteString("who", string.Equals(r.Who, "vaani", StringComparison.OrdinalIgnoreCase) ? "vaani" : "person");
                w.WriteString("text", ConversationText.Clip(r.Text, 200));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        var situation = Encoding.UTF8.GetString(buffer.ToArray());
        var sentence = JsonSerializer.Serialize(ConversationText.Clip(userText, SentenceMax), new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return $"Situation: {situation}\nSentence: {sentence}\nAnswer:";
    }
}
