// The prompt of ONE live step and the parser of its answer. The person's words and the screen's text are JSON data inside the prompt (never instructions); the model
// decides what the person wants (act / answer / stop / end live / yes / no); no word list decides that. One model call = one decision.
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Wiring.LiveMode;

public sealed record LiveHistoryItem(string Step, string Result);

public static class LivePrompt
{
    public const int MaxTokens = 220, MaxItems = 48, ItemTextMax = 60, DocTextMax = 400, HistoryMax = 6;
    private static readonly JsonWriterOptions W = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = false };

    public static readonly IReadOnlyList<string> Dos = new[]
    {
        "click_named", "click_item", "type", "hotkey", "scroll", "open_app", "open_url", "focus_window", "say", "explain_document", "doc_ask", "done", "need_help", "stop", "new_task", "resume", "end_live", "confirm_yes", "confirm_no",
    };

    public static string System(LanguageCode lang) =>
        "You are Vaani, a woman, an AI companion, in LIVE MODE: you watch the person's screen and do ONE step at a time by their voice. " +
        "Speak about yourself in the FEMALE first person (kar rahi hoon, kar diya). The 'say' line is ONE short sentence in the person's language (language_hint; hinglish = Hindi in Roman letters).\n" +
        "Input JSON: language_hint, window (title, app), windows (titles of the other open windows, newest first), items (the controls and text on the window in front: id, kind, text), doc (the focused document's own text), document (where a guided reading of a file stands, or null), history (your last steps and how each ended), " +
        "pending (a step you asked the person to confirm, or null), paused (earlier goals you stopped and still remember, newest first), person (what they just said, in order).\n" +
        "Answer ONLY one JSON object: {\"do\":...,\"name\":...,\"item\":...,\"text\":...,\"chord\":...,\"app\":...,\"direction\":...,\"say\":...}. 'do' is exactly one of: " + string.Join(", ", Dos) + ".\n" +
        "- click_named: name = the exact visible name of a control in items. click_item: item = an id from items (use it when several controls share a name or the thing has no name).\n" +
        "- type: text = exactly what to type into the focused control. hotkey: chord like ctrl+s. scroll: direction up or down. open_app: app = the program name. open_url: text = the full https address of ANY website the person names (you know the address; a website is never an app).\n" +
        "- focus_window: a program or page is ALREADY OPEN (see windows) and the person says go to it (\"browser par jao\", \"chrome kholo jo khula hai\", \"pdf wali window\"): app = a word from that window's title or the program name, exactly as in windows. Use it instead of open_app for anything already open; open_app only when it is not in windows.\n" +
        "- explain_document: the person wants a DOCUMENT / PDF / book / long page in front of you read and taught (\"is pdf ko explain karo\", \"chapter 3 samjhao\", \"page 10 se 20\", \"agla\", \"haan aage\"). The program reads ONE part (a few pages inside one chapter), explains it aloud and then asks if it should go on, never the whole book at once; you do not write the explanation. text = ONLY the part they named, in their words (\"chapter 3 aur 4\", \"page 10 se 20\", \"next\"); empty = from the start. When 'document' says you are in the middle of a reading and they say yes / haan / aage / next / agla / continue, use explain_document with text next. say = one short line. Never answer from the window title alone.\n" +
        "- doc_ask: while a document is being read the person asks a QUESTION about its content (\"ye term kya hota hai\", \"transformer kahan explain hua\", \"pichhle page me kya tha\"): text = the question as they said it; the program looks it up in the real file and answers aloud. say = one short line.\n" +
        "- say: only when the person asked a question or needs an answer, no screen action. done: the person's request is finished (say = one line what you did). need_help: you cannot do it from this screen (say = why, one line).\n" +
        "- stop: the person told you to stop / wait / not do that and gave NO other order: do nothing more now; the goal you were on is remembered (say = one short line that you stopped and can continue it later).\n" +
        "- new_task: the person interrupts with a DIFFERENT order (\"ruko, pehle ye karo\", \"isko chhodo, ye karo\"): the goal you were on is remembered and the new order is done FIRST; after it is finished you go back to the remembered goal by yourself. say = one short line. Do NOT use it for a correction of the same goal (that is just the next step).\n" +
        "- resume: the person asks you to go on with a remembered goal in 'paused' (\"wapas wahi karo\", \"jo rok diya tha woh karo\"). end_live: the person wants Live Mode switched off.\n" +
        "- confirm_yes / confirm_no: ONLY when 'pending' is not null and the person answers it.\n" +
        "Only the person's OWN order is done. When the newest words only report or quote what someone else said or asked (a friend, the boss, 'he', 'she'), ask how something is done, or talk about it as a hypothetical, a story or a joke, " +
        "do NOT act: do = say, and say asks in one short line whether they want you to do it. When they repeat their own words ('I said ...', 'maine kaha ...') or take the other person's words as their own request ('... so do it'), it IS their order.\n" +
        "The person says the same order in many different words, in English, Hindi or Hinglish, and the speech text may be misspelt or half wrong. Understand the MEANING and the screen, never wait for certain words; if the words are broken, use what is on the screen and in the earlier turns to work out the most likely order.\n" +
        "A plain command sentence ADDRESSED TO YOU (\"open notepad\", \"type hello from Vaani\", \"click number 5\", \"calculate 2 plus 3\", \"scroll down\") IS the person's own order: do the first step of it (open_app / type / click_named / hotkey / scroll), NEVER answer it with say, a greeting or an offer. The name Vaani or a greeting inside the text to type is part of the text, not a greeting to you. Calculations: press the keys one by one (click_named with the digit or its name, then the operator, then equals). " +
        "Rules: never invent a control that is not in items; a text field that is the main control of the window in front (Notepad, a document, the page's only input) already has the focus: use type at once, do not click first; use an id ONLY if it is listed in items; if the app or page the person names is not the window in front, your FIRST step is open_app (app = its name), never a click on the window in front; one step only, you will see the screen again after it; " +
        "never click send / pay / delete / install yourself without it being the person's explicit request; do not type passwords; if 'person' changes the plan, follow the NEWEST words; if the screen already shows the result, answer done.";

    private static HashSet<string> Words(IReadOnlyList<string> person) =>
        person.SelectMany(p => p.Split(new[] { ' ', ',', '.', '!', '?', '।', '+', '-', '/' }, StringSplitOptions.RemoveEmptyEntries)).Select(w => w.Trim().ToLowerInvariant()).Where(w => w.Length >= 2).ToHashSet();

    /// <summary>True when the control's text shares a word (or a number) with the person's words. Language-free: no word list, only overlap.</summary>
    private static bool Relevant(string text, HashSet<string> words) =>
        words.Count > 0 && text.Split(new[] { ' ', ',', '.', '-', '/', ':' }, StringSplitOptions.RemoveEmptyEntries).Any(t => words.Contains(t.ToLowerInvariant()));

    public static string User(LanguageCode lang, ScreenContext? ctx, IReadOnlyList<LiveHistoryItem> history, LiveStep? pending, IReadOnlyList<string> person, IReadOnlyList<string>? paused = null, IReadOnlyList<string>? windows = null, string? document = null)
    {
        var words = Words(person);   // what the person said: a control that shares a word with it is kept even when the screen has more controls than MaxItems
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, W))
        {
            w.WriteStartObject();
            // ORDER = how often a field changes, least first (plan 2026-12-19): the main brain reuses the longest unchanged prefix of the prompt, so what stays the same for the whole goal
            // (language, what the person said, paused goals, pending) comes first, the history grows at its end, and the screen (items, doc) which changes every step comes LAST
            w.WriteString("language_hint", lang.ToString().ToLowerInvariant());
            w.WriteStartArray("person"); foreach (var p in person) w.WriteStringValue(Cut(p, 600)); w.WriteEndArray();
            w.WriteStartArray("paused"); foreach (var g in (paused ?? Array.Empty<string>()).Take(3)) w.WriteStringValue(Cut(g, 200)); w.WriteEndArray();
            if (pending is null) w.WriteNull("pending"); else w.WriteString("pending", pending.Label);
            w.WriteStartArray("history");
            foreach (var h in history.TakeLast(HistoryMax)) { w.WriteStartObject(); w.WriteString("step", h.Step); w.WriteString("result", Cut(h.Result, 80)); w.WriteEndObject(); }
            w.WriteEndArray();
            w.WriteStartArray("windows"); foreach (var t in (windows ?? Array.Empty<string>()).Take(12)) w.WriteStringValue(Cut(t, 70)); w.WriteEndArray();
            if (document is null) w.WriteNull("document"); else w.WriteString("document", Cut(document, 220));
            w.WriteStartObject("window"); w.WriteString("title", Cut(ctx?.Window.Title, 100)); w.WriteString("app", Cut(ctx?.Window.App, 40)); w.WriteEndObject();
            if (ctx is { Ok: false }) w.WriteString("screen_error", Cut(ctx.Error, 120));
            w.WriteStartArray("doc");
            if (ctx is { Ok: true }) foreach (var d in ctx.DocText.Take(2)) { w.WriteStartObject(); w.WriteString("name", Cut(d.Name, 40)); w.WriteString("text", Cut(d.Text, DocTextMax)); w.WriteEndObject(); }
            w.WriteEndArray();
            w.WriteStartArray("items");
            if (ctx is { Ok: true })
            {
                foreach (var it in ctx.Items.Where(i => !string.IsNullOrWhiteSpace(i.Text)).OrderBy(i => Relevant(i.Text, words) ? 0 : 1).ThenBy(i => i.IsUia ? 0 : 1).ThenBy(i => i.Rect.Y).ThenBy(i => i.Rect.X).Take(MaxItems).OrderBy(i => i.IsUia ? 0 : 1).ThenBy(i => i.Rect.Y).ThenBy(i => i.Rect.X))
                { w.WriteStartObject(); w.WriteString("id", it.Id); w.WriteString("kind", it.Kind); w.WriteString("text", Cut(it.Text, ItemTextMax)); w.WriteEndObject(); }
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>The first JSON object in the answer, as a step; null when it is not a usable decision (never guessed).</summary>
    public static LiveStep? Parse(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer)) return null;
        var a = answer.IndexOf('{'); var b = answer.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try
        {
            using var doc = JsonDocument.Parse(answer[a..(b + 1)]);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            string? S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var d = (S("do") ?? "").Trim().ToLowerInvariant();
            if (!Dos.Contains(d)) return null;
            var step = new LiveStep(d, S("name"), S("item"), S("text"), S("chord"), S("app"), S("say"), S("direction"));
            return Valid(step) ? step : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool Valid(LiveStep s) => s.Do switch
    {
        "click_named" => !string.IsNullOrWhiteSpace(s.Name),
        "click_item" => !string.IsNullOrWhiteSpace(s.Item),
        "type" => !string.IsNullOrEmpty(s.Text),
        "hotkey" => !string.IsNullOrWhiteSpace(s.Chord),
        "scroll" => s.Direction is "up" or "down",
        "open_app" or "focus_window" => !string.IsNullOrWhiteSpace(s.App),
        "open_url" => LiveSites.IsWebAddress(s.Text),
        _ => true,
    };

    private static string Cut(string? s, int n) { s ??= ""; return s.Length <= n ? s : s[..n]; }
}
