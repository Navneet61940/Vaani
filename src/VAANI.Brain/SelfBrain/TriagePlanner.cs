// Owner 2026-12-17 ("small questions must be answered by the self brain, the cloud brain only for large tasks"; Vaani was slow because EVERY sentence waited for the main brain).
// A planner in FRONT of the normal chain. The generic small model (Qwen3.5-2B, a second local server) reads the sentence once, in ~0.3 s on a GPU / ~1.5 s on a CPU:
//   small  -> it answers by itself (greetings, chit-chat, about her, a timeless fact or simple explanation, a short poem / joke);
//   act    -> the window / screen / app chain (the screen brain first, then the normal chain), exactly as before;
//   search / big / anything else (unreadable, too slow, a fault, a wrong-script reply) -> the normal chain (the main brain).
// Measured 2026-12-17 on the real model: 40 sentences dev + 32 unseen = 30/32 kind-correct, the 2 misses both went to the main brain (the safe side); the free-answer
// 2B INVENTED live facts (bitcoin rate, weather, "10 baje hain") when it was allowed to answer them, so the prompt forbids it and a 'small' answer is only taken for the
// timeless kind. The decision small-vs-not is the MODEL's (no word list). Never throws; any failure = the normal chain.
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Brain.SelfBrain;

public static class TriagePrompt
{
    public const int ShortFollowUpWords = 5, MaxTokens = 260, SentenceMax = 400, RecentMax = 2, RecentTextMax = 160, ReplyMax = 500;
    public static readonly IReadOnlyList<string> Kinds = new[] { "small", "act", "search", "big", "live_start", "live_stop", "screen_task", "files", "history", "remember", "recall", "reported" };

    private static readonly global::System.Text.RegularExpressions.Regex LongWriting = new(
        @"\b(?:story|stories|kahani|kahaani|kissa|essay|article|speech|letter|novel|script|biography)\b|कहानी|किस्सा|निबंध|\b\d{2,}\s*(?:characters?|chars?|words?|shabd|akshar|lines?|pages?)\b|\b(?:long|lamb[iae]|bada|badi)\s+(?:story|poem|kavita|kahani|essay|article|letter)\b",
        global::System.Text.RegularExpressions.RegexOptions.IgnoreCase | global::System.Text.RegularExpressions.RegexOptions.CultureInvariant, global::System.TimeSpan.FromMilliseconds(100));

    /// <summary>A request to WRITE or TELL something of length (a story, an essay, N characters / words): never answered by the small model.</summary>
    public static bool NeedsLongWriting(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try { return LongWriting.IsMatch(text); } catch (global::System.Text.RegularExpressions.RegexMatchTimeoutException) { return false; }
    }

    public static string System { get; } =
        "You are the quick triage of Vaani, a woman AI companion on the person's computer . Decide in ONE JSON object how the sentence is handled. Fields in this order: kind, reply, language.\n" +
        "kind = \"act\": the person orders or asks something about THIS computer or the present moment: open / close an app, volume, brightness, time, date, day, battery, windows (arrange, undo, redo), scrolling, reading what is on the screen. Explaining a topic or concept is NEVER act (it is small or big and the explanation is written in the chat). reply = \"\". NEVER answer these yourself.\n" +
        "kind = \"search\": anything that changes or needs a live source: news, weather, prices, rates (gold, bitcoin, dollar, stocks), scores and match results, who holds an office now, 'abhi', 'aaj ka', 'latest'. reply = \"\". NEVER answer these yourself, you do not know them.\n" +
        "kind = \"big\": ONLY large work: building or fixing programs, apps and websites, long documents or reports, stories of any length, essays, letters, anything with a length asked for (words / characters / pages), long multi-step research. Everything smaller is not big. reply = \"\".\n" +
        "kind = \"small\": ONLY greetings, thanks, chit-chat, about you (who are you, what can you do), a short answer to a timeless fact or a simple explanation (maths, science, grammar, definitions, geography), a short poem or joke (NEVER a story: every story, short or long, is big), and a bare 'stop / wait / ok / no'. Put the answer in reply: 1-3 short sentences, warm, honest. If you are not SURE it is timeless, it is not small.\n" +
        "kind = \"live_start\": the person asks to switch Live Mode ON (live screen mode: you watch the screen and work step by step on what they say). kind = \"live_stop\": switch Live Mode OFF. reply = \"\".\n" +
        "kind = \"screen_task\": the order is to DO something INSIDE a program or web page that is (or will be) on the screen, not only to open it: type or write text in an app, calculate / press buttons in the calculator, click something, search or play something on a site, fill a form, scroll a page, edit a document. Examples: \"multiply 17 by 4 in the calculator app\", \"document me heading likho\", \"type my address in the editor\", \"youtube par bhajan chalao\", \"shopping site par shoes dhundo\". Opening or closing a program alone (\"open calculator\", \"chrome kholo\") is act, not screen_task. A question about whether you CAN do it is small. reply = \"\". NEVER say it is done: the screen work happens after.\n" +
        "kind = \"files\": the person asks what files or folders are inside one of their folders (Desktop, Downloads, Documents, Pictures, Music, Videos). reply = that folder word in English lower case (desktop, downloads, documents, pictures, music, videos), or the path they said. NOT files: a question about what was DONE or ASKED EARLIER is history.\n" +
        "kind = \"history\": the person asks what you did for them or what they asked you EARLIER (the last days): 'kal kya kiya', 'kaunsi files organize karwayi thi', 'pichhle hafte wala sales kaam', 'jo gaana kal chalaya tha', 'meri history dikhao', or asks to REPEAT an earlier request. reply = the 1-4 keywords of WHAT they look for in English or as they said it (sales, organize files, song), or \"\" when they ask for everything.\n" +
        "kind = \"remember\": the person asks you to remember or note something about themself. reply = that fact as ONE short sentence in English about THE PERSON (\"The person's name is Raj and he drinks tea without sugar.\"). A password, PIN, OTP, card number or key is never remembered: that is small and you politely refuse.\n" +
        "kind = \"reported\": the sentence contains an order, but it is NOT the person's own order to you now: they only report or quote what SOMEONE ELSE said or asked (a friend, a brother, the boss, 'he', 'she', 'they'), ask HOW something is done, or talk about it as a hypothetical, a story or a joke. reply = \"\". It IS the person's own order (act, not reported) when they say it themselves, repeat their own words ('I said ...', 'maine kaha ...'), or take the other person's words as their own request ('... so please do it').\n" +
        "kind = \"recall\": the person asks something ABOUT THEMSELF that only they could have told you (my name, what I like, what I told you to remember, my notes). reply = \"\". NOT recall: questions about you (tum kaun ho) or general facts.\n" +
        "language = hinglish (Hindi in Roman letters, never Devanagari), hindi (Devanagari) or english, as in language_hint. Speak as a woman (karungi, kar rahi hoon, samajh gayi). Never invent facts. If unsure between small and big choose big.\n" +
        "Examples: \"mera desktop par kaun si files hain\" -> files (reply desktop) | \"maine kal tumse kaunsi files organize karwayi thi\" -> history (reply organize files) | \"pichhle hafte kya kaam kiya tha\" -> history (reply \"\") | \"kal wala gaana phir chala do\" -> history (reply gaana) | \"sales wala kaam dikhao\" -> history (reply sales) | \"yaad rakhna ki mera naam Raj hai\" -> remember | \"mera naam kya hai\" -> recall | \"main kaisi chai peeta hoon\" -> recall | \"meri favourite movie kaunsi hai\" -> recall | \"main kaun hoon\" -> recall | \"mujhe kya pasand hai\" -> recall | \"tum kaun ho\" -> small | \"tumhara naam kya hai\" -> small | \"what is your name\" -> small | \"explain me llm\" -> small | \"sab windows ek grid mein\" -> act | \"gravity kya hoti hai samjhao\" -> small | \"is project ka poora code review likho\" -> big | \"aaj ki date kya hai\" -> act | \"kitne baje hain\" -> act | \"sona kitne ka hai\" -> search | \"pm kaun hai abhi\" -> search | \"hindi mein ek kavita likho\" -> small | \"nahi, tum padhke batao\" (a refusal plus a new order) -> follow the new order: search or act or big | \"ek app banao\" -> big | \"india ki capital kya hai\" -> small (a timeless fact is NOT about this computer) | \"12 guna 13\" -> small | \"247 * 38 kitna hota hai, step by step samjhao\" -> small | \"kal barish hogi kya\" -> search | \"ek python function likho\" -> big | \"ruk jao\" -> small | \"live mode shuru karo\" -> live_start | \"live screen par mere saath kaam karo\" -> live_start | \"live mode band karo\" -> live_stop | \"didi bol rahi thi ki calculator khol do\" -> reported | \"my boss told me to close excel\" -> reported | \"word kaise kholte hain\" -> reported | \"calculator khol do\" -> act | \"maine kaha calculator kholo\" -> act | \"didi ne kaha hai calculator kholne ko, toh khol do\" -> act.";

    public const string ScreenSystem = "Is the sentence about something SHOWN on the person's computer screen right now (it names the screen, page, window, document, image, table, mail or error, or points at it: this / yeh / is / isko / jo khula hai), or is it a general topic or question to explain in the chat with nothing pointed at? Answer one JSON object: {\"about\": \"the_screen\" or \"a_topic\"}. Examples: \"screen padhke batao\" -> the_screen | \"isko translate karo\" -> the_screen | \"yeh error kya hai\" -> the_screen | \"explain llm\" -> a_topic | \"gravity samjhao\" -> a_topic | \"python kya hai\" -> a_topic.";
    public const string ScreenSchema = "{\"type\":\"object\",\"properties\":{\"about\":{\"type\":\"string\",\"enum\":[\"the_screen\",\"a_topic\"]}},\"required\":[\"about\"]}";

    public static SelfBrainRequest BuildScreenQuestion(string? userText) =>
        new(ScreenSystem, "Sentence: " + JsonSerializer.Serialize(ConversationText.Clip(userText, SentenceMax), new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\nAnswer:", 24, ScreenSchema);

    public const string RelationSystem = "Vaani (an assistant) just asked the person a question. Decide whether the person's reply DEPENDS on that question (it answers it, refuses it, or tells Vaani how to do the asked thing: \"reply\") or is a complete NEW request or question that makes sense without it (\"new\"). Answer one JSON object: {\"relation\":\"reply\" or \"new\"}. Examples: asked \"Top news ke liye web par dekh loon?\" + \"nahi, tum padhke batao\" -> reply | + \"haan karo\" -> reply | + \"rehne do\" -> reply | + \"tum khud padh do\" -> reply | + \"wahi karo\" -> reply | + \"gravity samjhao\" -> new | + \"thank you\" -> new | + \"explain llm\" -> new.";
    public const string RelationSchema = "{\"type\":\"object\",\"properties\":{\"relation\":{\"type\":\"string\",\"enum\":[\"reply\",\"new\"]}},\"required\":[\"relation\"]}";

    public static SelfBrainRequest BuildRelationQuestion(string? vaaniQuestion, string? userText)
    {
        var o = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        return new(RelationSystem, "Vaani asked: " + JsonSerializer.Serialize(ConversationText.Clip(vaaniQuestion, 200), o) + "\nPerson replied: " + JsonSerializer.Serialize(ConversationText.Clip(userText, SentenceMax), o) + "\nAnswer:", 24, RelationSchema);
    }

    public const string RecallSystem = "You answer ONE question that the person asks about themself, using ONLY the saved facts. Address the person as aap / aapka (never main). One short sentence in Hinglish (Hindi in Roman letters). "
        + "If the facts do not contain the answer, reply exactly: Is baare mein mere paas koi note nahi hai. Never invent. Example: facts: User's name is Raj. | question: mera naam kya hai | answer: Aapka naam Raj hai.";
    public const string PersonSystem = "Whose information does the sentence ask for? Answer one JSON object {\"whose\":\"person\"|\"assistant\"|\"world\"}. "
        + "person = the one TALKING: their own name, likes, habits, family, plans, things they told you or asked you to remember (the words mera / meri / main / my / I). "
        + "assistant = YOU, the assistant Vaani: who you are, your name, what you can do, even with a greeting (the words tum / tumhara / aap / you / your). "
        + "world = anything else: general facts, calculations, explanations, chit-chat, orders. "
        + "Examples: \"mera naam kya hai\" -> person | \"main kaisi chai peeta hoon\" -> person | \"meri favourite movie kaunsi hai\" -> person | \"what is my name\" -> person | "
        + "\"tum kaun ho\" -> assistant | \"tumhara naam kya hai\" -> assistant | \"namaste vaani, tum kaun ho aur kya kya kar sakti ho\" -> assistant | \"what is your name\" -> assistant | "
        + "\"india ki capital kya hai\" -> world | \"247 * 38 step by step samjhao\" -> world | \"hello\" -> world | \"explain llm\" -> world | \"ek joke sunao\" -> world | \"main ek app banana chahta hoon\" -> world.";
    public const string PersonSchema = "{\"type\":\"object\",\"properties\":{\"whose\":{\"type\":\"string\",\"enum\":[\"person\",\"assistant\",\"world\"]}},\"required\":[\"whose\"]}";
    public static SelfBrainRequest BuildPersonQuestion(string? userText) => new(PersonSystem, "Sentence: " + JsonSerializer.Serialize(ConversationText.Clip(userText, SentenceMax), new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\nAnswer:", 24, PersonSchema);
    public const string NoNote = "Is baare mein mere paas koi note nahi hai.";

    // owner 2026-12-17 (network control): the computer actions of the OS atlas (Wi-Fi, adapters, DNS, firewall, shares, services ...) are picked by a SECOND narrow call whose grammar
    // only allows the ids the engine's shortlist offered (or "none"); the 2B alone chose settings_get / window_list / web_search for these sentences
    public const string AtlasSystem =
        "Decide whether the person asks Vaani to DO or SHOW something on THIS PC now, and which candidate does it. Candidates are lines 'id(args) - what it does'. "
        + "An order or request to do, change, check, list or show something (\"... dikhao\", \"... batao\", \"... karo\", \"is it on\") is a match: pick the candidate that does exactly that. "
        + "none ONLY when: the sentence asks what a thing is or how it works, is a story, a joke or a hypothetical, was said by another person, asks what Vaani can do, or no candidate fits. "
        + "A candidate matches ONLY if it does what the sentence asks. When the sentence says not to delete / remove / clean anything, NEVER pick a candidate that deletes, removes or cleans; pick the one that only moves or shows, or none. "
        + "args: name = an adapter or Wi-Fi network name, servers = a DNS address, port = a port number, host = a host name or address, folder = the folder path or name the sentence gives (Downloads, Desktop, D:\\x), mode = undo only when the person asks to put a sort back, query = keywords or title of earlier work, kind = work|code|file|system|research|app|settings|memory|screen, days = 1 to 10; copy only values the sentence gives and leave the rest out. "
        + "Examples for the [catalogue] candidates: 'Downloads folder organize karo' -> act.organize_folder {folder:Downloads}; 'D:\\x ki files type ke hisaab se chhant do, kuch delete mat karna' -> act.organize_folder {folder:D:\\x}; "
        + "'pichhla organize wapas karo' -> act.organize_folder {mode:undo}; 'mera PC kitna busy hai, CPU RAM disk batao' -> act.system_status; 'live CPU, RAM, C: and E: disk free space and the top 5 memory processes' -> act.system_status (ONE call answers all of them; a single-metric atlas command such as a process list would leave the rest out); "
        + "'kal maine kya kaam kiya' -> act.work_history {days:2}; 'sales wala kaam dikhao' -> act.work_history {query:sales}; 'pichhle hafte kaunsi files organize ki' -> act.work_history {kind:file}. "
        + "act.organize_folder is ONLY for sorting / organizing / tidying the loose files of a folder; it is none for analysing, reading, summarising or writing a file or report, building an app, fixing code or research, even when the sentence names a folder or file path: "
        + "'D:\\x\\sales.csv analyze karke D:\\x\\summary.md likho' -> none; 'ek todo app banao D:\\x me' -> none; 'D:\\proj ka bug fix karo' -> none. "
        + "Examples: 'meri ip kya hai' -> net.ip.show; 'dns cache saaf karo' -> net.dns.flush; 'port 22 kholne wala rule hatao' -> net.firewall.unblock_port {port:22}; "
        + "'port 9000 ko block karo' -> net.firewall.block_port {port:9000}; 'Ethernet adapter chalu karo' -> net.adapter.enable {name:Ethernet}; 'dns 8.8.8.8 rakh do Wi-Fi par' -> net.dns.set {name:Wi-Fi, servers:8.8.8.8}; "
        + "'kya tum firewall rule laga sakti ho' -> none; 'dns kya hota hai' -> none; 'tum kya kya kar sakti ho' -> none; 'usne kaha wifi band karo' -> none. "
        + "Answer JSON only: {\"id\":\"<id or none>\",\"args\":{...}}.";

    // owner 2026-12-17 (open list item 6): the real 2B called 11 of 21 reported / quoted / how-to / hypothetical sentences an act in ONE triage call (bench G6.2). A second narrow call decides
    // only "is this the person's OWN order to Vaani right now?" before anything that acts runs; "no" = held for the person's own yes (the reported route).
    public const string OwnSystem =
        "Decide if the sentence is the speaker's OWN order or request to Vaani, to be done NOW. "
        + "yes: the speaker tells Vaani to do, show, list or check something on this PC now, including questions about this PC's own status or files (plain orders; the speaker repeating THEIR OWN order: 'maine kaha / maine bola na / मैंने कहा / I told you ...'; an order where he, she, him or her is only the object or the sender of a thing: 'the file he sent', 'mail to him', 'usne bheji file kholo'; or after repeating what someone said, the speaker adds 'so do it' / 'toh karo'). "
        + "no: the speaker only REPORTS or QUOTES what someone else said, asked or wrote (he, she, they, mummy, a friend, the boss, a message, an email, a video, a manual, a pop-up), "
        + "asks HOW something is done, asks what would happen IF, jokes, tells a story or talks about the past, or asks whether Vaani CAN do something. "
        + "Examples: 'unhone kaha tha ki browser band karo' -> no; 'didi ne bola pankha band karo' -> no; 'uska sms tha: abhi app khol do' -> no; 'uska message: file bhejo' -> no; 'what is the status of my disk' -> yes; 'how do I mute the speakers' -> no; 'agar main kahun lock karo to' -> no; 'screen lock karo' -> yes; "
        + "'bhai ne kaha chrome kholo, toh kholo' -> yes. Answer JSON only: {\"own\":\"yes\"} or {\"own\":\"no\"}.";
    public const string OwnSchema = "{\"type\":\"object\",\"properties\":{\"own\":{\"type\":\"string\",\"enum\":[\"yes\",\"no\"]}},\"required\":[\"own\"]}";
    public static SelfBrainRequest BuildOwnQuestion(string? userText) =>
        new(OwnSystem, "Sentence: " + JsonSerializer.Serialize(ConversationText.Clip(userText, SentenceMax), new JsonSerializerOptions { Encoder = global::System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\nAnswer:", 20, OwnSchema);

    public sealed record AtlasCandidate(string Id, IReadOnlyList<(string Name, bool Required)> Args);

    /// <summary>QA 2026-12-18: catalogue actions that have NO atlas entry but must be reachable from the triage pick (otherwise the 2B picked the nearest atlas
    /// action, e.g. "organize the folder, do not delete" -> disk.temp.clean). Ids start with "act."; the pick becomes the catalogue action itself.</summary>
    public const string NativePrefix = "act.";
    public static readonly string[] NativeLines =
    {
        "act.organize_folder(folder, mode?) - sort the loose files of a folder into sub-folders by type; only moves, never deletes; mode undo puts the last sort back [catalogue]",
        "act.system_status - show how busy this PC is: CPU, memory, disks and the programs using the most; pick it whenever the person asks for MORE THAN ONE of these together [catalogue]",
        "act.work_history(query?, kind?, days?) - look up what Vaani did or was asked in the last 10 days, by keyword, title or type [catalogue]",
    };
    public static readonly string[] NativeNames = { "organize_folder", "system_status", "work_history" };

    /// <summary>The shortlist lines "id(arg, arg?) - summary [tag]" or "pb.x - summary [troubleshoot]" as candidates (anything else is skipped).</summary>
    public static IReadOnlyList<AtlasCandidate> ParseShortlist(string? shortlist)
    {
        var list = new List<AtlasCandidate>();
        foreach (var line in (shortlist ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = global::System.Text.RegularExpressions.Regex.Match(line, @"^([a-z][a-z0-9_]*(?:\.[a-z0-9_]+)+)(?:\(([^)]*)\))? - ");
            if (!m.Success) continue;
            var args = m.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.EndsWith('?') ? (x[..^1], false) : (x, true)).ToList();
            list.Add(new AtlasCandidate(m.Groups[1].Value, args));
        }
        return list;
    }

    /// <summary>A value whose FORMAT is fixed (a port number, an IPv4 address, a drive letter, user@host, a UNC share) read straight from the sentence; null for free names (those come from the model).
    /// The executor validates every value again against the atlas pattern, so this never widens what can run.</summary>
    public static string? ExtractTyped(string argName, string? sentence)
    {
        var s = sentence ?? "";
        var rx = argName switch
        {
            "port" => @"(?<![\w.])\d{1,5}(?![\w.])",
            "servers" => @"(?<![\w.])(?:\d{1,3}\.){3}\d{1,3}(?![\w.])",
            "drive" => @"(?<![A-Za-z])[D-Zd-z]:(?![\\/\w])",
            "share" => @"\\\\[A-Za-z0-9][A-Za-z0-9._-]*\\[A-Za-z0-9][^\s]*",
            "target" => @"[A-Za-z0-9._-]+@[A-Za-z0-9][A-Za-z0-9.-]*",
            "source" => @"[A-Za-z0-9._-]+@[A-Za-z0-9][A-Za-z0-9.-]*:[^\s]+",
            _ => null,
        };
        if (rx is null) return null;
        var ms = global::System.Text.RegularExpressions.Regex.Matches(s, rx);
        if (ms.Count != 1) return null;                       // none or ambiguous: the model value or a question decides
        var v = ms[0].Value;
        return argName == "drive" ? v.ToUpperInvariant() : v;
    }

    public static string AtlasSchema(IReadOnlyList<AtlasCandidate> c)
    {
        var ids = string.Join(",", c.Select(x => JsonSerializer.Serialize(x.Id)).Append("\"none\""));
        var names = c.SelectMany(x => x.Args.Select(a => a.Name)).Distinct().ToList();
        var props = string.Join(",", names.Select(n => JsonSerializer.Serialize(n) + ":{\"type\":\"string\"}"));
        return "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\",\"enum\":[" + ids + "]},\"args\":{\"type\":\"object\",\"properties\":{" + props + "}}},\"required\":[\"id\"]}";
    }

    public static SelfBrainRequest BuildAtlasQuestion(string? shortlist, IReadOnlyList<AtlasCandidate> c, string? userText) =>
        new(AtlasSystem, "Candidates:\n" + string.Join("\n", (shortlist ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(8)) + "\nSentence: "
            + JsonSerializer.Serialize(ConversationText.Clip(userText, SentenceMax), new JsonSerializerOptions { Encoder = global::System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\nAnswer:", 120, AtlasSchema(c));

    public static SelfBrainRequest BuildRecallQuestion(IReadOnlyList<string> facts, string? userText) =>
        new(RecallSystem, "Facts: " + string.Join(" ", facts.Take(12).Select(f => ConversationText.Clip(f, 200))) + "\nQuestion: " + ConversationText.Clip(userText, SentenceMax) + "\nAnswer:", 90, null);

    public static string Schema { get; } =
        "{\"type\":\"object\",\"properties\":{\"kind\":{\"type\":\"string\",\"enum\":[\"small\",\"act\",\"search\",\"big\",\"live_start\",\"live_stop\",\"screen_task\",\"files\",\"history\",\"remember\",\"recall\",\"reported\"]},\"reply\":{\"type\":\"string\"},\"language\":{\"type\":\"string\",\"enum\":[\"hinglish\",\"hindi\",\"english\"]}},\"required\":[\"kind\",\"reply\",\"language\"]}";

    private static readonly JsonWriterOptions W = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = false };

    public static SelfBrainRequest Build(string? userText, ConversationContext? context)
    {
        context ??= ConversationContext.Empty;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, W))
        {
            w.WriteStartObject();
            w.WriteString("language_hint", ConversationWire.Language(VaaniLanguage.OrDefault(context.LanguageHint)));
            // no earlier turns: measured (real model, GUI 2026-12-17) that an earlier turn leaks into the answer or flips the kind; a short follow-up is handled by the planner's own rule
            w.WriteEndObject();
        }
        var sentence = JsonSerializer.Serialize(ConversationText.Clip(userText, SentenceMax), new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return new SelfBrainRequest(System, $"Situation: {Encoding.UTF8.GetString(ms.ToArray())}\nSentence: {sentence}\nAnswer:", MaxTokens, Schema);
    }

    /// <summary>(kind, reply) of a well-formed answer; null when it is not one (never guessed).</summary>
    public static (string Kind, string Reply)? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var a = raw.IndexOf('{'); var b = raw.LastIndexOf('}');
        if (a < 0 || b <= a)
            return KindOnly(raw);
        try
        {
            using var doc = JsonDocument.Parse(raw[a..(b + 1)]);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String) return null;
            var kind = k.GetString() ?? "";
            if (!Kinds.Contains(kind)) return null;
            var reply = r.TryGetProperty("reply", out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "").Trim() : "";
            return (kind, reply);
        }
        catch (JsonException) { return KindOnly(raw); }
    }

    /// <summary>An answer cut off by the token cap still says its kind first (the grammar writes it first): a NOT-small kind is usable, a 'small' one is not (its reply is incomplete).
    /// 'reported' is usable too (its reply is always empty), so a cut-off answer never turns someone else's words into the act chain's plain path.</summary>
    private static (string Kind, string Reply)? KindOnly(string raw)
    {
        var m = global::System.Text.RegularExpressions.Regex.Match(raw, "\"kind\"\\s*:\\s*\"(act|search|big|reported)\"");
        return m.Success ? (m.Groups[1].Value, "") : null;
    }
}

public sealed class TriagePlanner : IConversationPlanner
{
    /// <summary>The first fully-qualified path with a file extension written in the sentence that is NOT on disk (null when there is none, or the drive/folder cannot be checked).</summary>
    public static string? MissingFilePath(string? text)
    {
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text ?? "", @"[A-Za-z]:[\\/][^\s""'<>|?*]+\.[A-Za-z0-9]{2,5}"))
        {
            var p = m.Value.TrimEnd('.', ',', ';', ')');
            // the folder is there, the file is not: clearly missing
            try { var dir = Path.GetDirectoryName(p); if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && !File.Exists(p) && !Directory.Exists(p)) return p; } catch (Exception) { }
        }
        return null;
    }


    /// <summary>The longest drive path written in the sentence that starts with <paramref name="modelFolder"/> (so a shortened path is restored); otherwise the model's value unchanged.</summary>
    public static string FullPathFromText(string text, string modelFolder)
    {
        var start = modelFolder.TrimEnd('\\', '/');
        string best = modelFolder;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text ?? "", @"[A-Za-z]:[\\/][^\s""'<>|?*]+"))
        {
            var p = m.Value.TrimEnd('.', ',', ';', ')', '?', '!');
            if (p.Length > best.TrimEnd('\\', '/').Length && p.StartsWith(start, StringComparison.OrdinalIgnoreCase)) best = p;
        }
        return best;
    }


    public static readonly TimeSpan DefaultBudget = TimeSpan.FromSeconds(8);

    private readonly Func<SelfBrainRequest, CancellationToken, Task<string>> _triage;
    private readonly IConversationPlanner _actChain;
    private readonly IConversationPlanner _otherChain;
    private readonly IConversationPlanner _searchChain;
    private readonly TimeSpan _budget;
    private readonly TimeProvider _time;
    private readonly IConversationPlanner? _bigPrimary;
    private readonly object _sync = new();
    private string? _lastKind;
    private DateTimeOffset _lastAt;
    public static readonly TimeSpan FollowUpWindow = TimeSpan.FromSeconds(45);

    /// <summary>Short step labels for the diagnostics ("triage.small", "triage.act", "triage.big", "triage.fault"...); never carries the person's words.</summary>
    public Action<string>? OnStep { get; init; }

    /// <param name="triage">One call of the generic small model.</param>
    /// <param name="actChain">The chain for window / screen / app work (the screen brain, then the normal chain); also what runs when the triage could not decide.</param>
    /// <param name="searchChain">Live facts (news, weather, rates): the SELF brain first, the main brain only when it cannot (null = the act chain).</param>
    /// <param name="otherChain">The normal chain (the main brain) for search / big work.</param>
    public TriagePlanner(Func<SelfBrainRequest, CancellationToken, Task<string>> triage, IConversationPlanner actChain, IConversationPlanner otherChain, TimeSpan? budget = null, TimeProvider? time = null,
        IConversationPlanner? bigPrimary = null, IConversationPlanner? searchChain = null)
    {
        _bigPrimary = bigPrimary;
        _triage = triage; _actChain = actChain; _otherChain = otherChain; _searchChain = searchChain ?? actChain;
        _budget = budget is { } b && b > TimeSpan.Zero ? b : DefaultBudget; _time = time ?? TimeProvider.System;
    }

    public async Task<PlannerResult> PlanAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        context ??= ConversationContext.Empty;
        var lang = VaaniLanguage.OrDefault(context.LanguageHint);
        (string Kind, string Reply)? t = null;
        // owner QA 2026-12-18 (PDF path read as the Documents folder; "sales_q4.csv naam ka folder nahi mila"): a sentence that names a FILE (a path or a name
        // with an extension) is about that file (read_document / repo_fix / agents), never a folder listing: the normal chain with its per-turn file note decides
        // owner QA 2026-12-18 DOC-11: a FULL path to a file that is not there is answered at once and honestly (the chain used to say "I cannot read PDF files")
        if (MissingFilePath(userText) is { } gone)
        {
            Step("triage.file_missing");
            var msg = lang == LanguageCode.English ? $"I could not find that file: {gone}. Please check the name and the folder."
                : lang == LanguageCode.Hindi ? $"मुझे वह फ़ाइल नहीं मिली: {gone}। कृपया नाम और फ़ोल्डर देख लीजिए।"
                : $"Mujhe woh file nahi mili: {gone}. Naam aur folder ek baar check kar lo.";
            var miss = new ConversationPlanPacket(TurnKind.Reply, lang, msg, null, null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, "triage") { Why = "the named file does not exist (triage)" };
            return new PlannerResult(miss, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
        }
        if (NamesAFile(userText)) { Step("triage.names_file"); return await _otherChain.PlanAsync(userText, context, ct).ConfigureAwait(false); }
        if (!string.IsNullOrWhiteSpace(userText))
        {
            try
            {
                using var budget = new CancellationTokenSource(_budget, _time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, budget.Token);
                t = TriagePrompt.Parse(await _triage(TriagePrompt.Build(userText, context), linked.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { Step("triage.fault"); }
        }
        // a SHORT follow-up ("nahi, tum padhke batao", "haan", "wahi kar do") after a search / act / big turn inherits THAT routing: measured on the real model 4/8 for follow-ups, so the
        // small model never answers one by itself (a wrong local answer is worse than a slower right one)
        var kind = t?.Kind;
        if (kind == "small" && IsShort(userText) && VaaniJustAsked(context) && await DependsOnVaanisQuestionAsync(userText, context, ct).ConfigureAwait(false))
        {
            string? last; DateTimeOffset at;
            lock (_sync) { last = _lastKind; at = _lastAt; }
            if (last is not null && (last == "search" || last == "big" || last == "act") && _time.GetUtcNow() - at < FollowUpWindow) { kind = last; Step("triage.follow_up"); }
        }
        // a small answer is never given to a question about the PERSON (their name, likes, notes): the 2B would invent it; those are answered from the saved notes (measured 22/22 on the person side)
        if (kind == "small" && await AboutThePersonAsync(userText, ct).ConfigureAwait(false)) { kind = "recall"; Step("triage.person_gate"); }
        // owner 2026-12-18: "koi long story suno" was refused by the 2B ("I won't go on for hours"), then "3000 characters ki story" got "ek minute ruko" and nothing came. Vaani has TWO minds and
        // may never say no to writing: any story / long text request goes to the cloud brain, which actually writes it
        if (kind == "small" && TriagePrompt.NeedsLongWriting(userText)) { kind = "big"; Step("triage.long_writing"); }
        if (t is not null) lock (_sync) { _lastKind = kind; _lastAt = _time.GetUtcNow(); }
        // the catalogue's own candidates (organize_folder, system_status) ride along whenever the atlas has candidates; with NO shortlist there is no extra small-model call
        // (the planner, which sees these actions in its turn hints, decides)
        if (kind is "small" or "act" or "search" or "files" or "big" && !string.IsNullOrWhiteSpace(context.OsAtlasShortlist)
            && await TryAtlasAsync(userText, context, lang, ct).ConfigureAwait(false) is { } atlasResult) { Step("triage.atlas"); return atlasResult; }
        // the own-order gate: a sentence the triage would ACT on is held for the person's yes unless a second narrow call says it is the speaker's own order now; a "reported" label that the
        // gate reads as the speaker's own order is rescued to act (the 2B marks some own orders "reported"). A failed call changes nothing.
        if (kind is "act" or "live_start" or "screen_task" or "reported" && await OwnOrderAsync(userText, ct).ConfigureAwait(false) is { } own)
        {
            var was = kind;
            kind = own ? (kind == "reported" ? "act" : kind) : "reported";
            if (kind != was) Step("triage.own_gate_" + was + "_to_" + kind);
        }
        switch (kind)
        {
            case "small":
                var reply = t.Value.Reply;
                if (reply.Length > 0 && reply.Length <= TriagePrompt.ReplyMax && !ReplyScript.Violates(reply, lang))
                {
                    Step("triage.small");
                    var packet = new ConversationPlanPacket(TurnKind.Reply, lang, FeminineVoiceGuard.ApplyAndLog(reply), null, null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, SelfBrainNames.By)
                    { Why = "the small brain answered a small question (triage)" };
                    return new PlannerResult(packet, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
                }
                Step("triage.small_unusable");
                return await _otherChain.PlanAsync(userText, context, ct).ConfigureAwait(false);
            case "screen_task":
            case "live_start":
            case "live_stop":
            {
                // Live Mode is a catalogue action (live_start asks every time, live_stop is a read-level switch): the plan is built here, the screen brain does not know it and would open an app called "live mode"
                Step("triage." + kind);
                var liveArgs = new Dictionary<string, string>();
                // a live_start whose reply holds an order: the order rides along and Live Mode starts WITH it as its first goal (owner QA 2026-12-19: "calculate 345 + 222" only opened the calculator)
                if (kind == "screen_task" && ConversationText.Clip(userText, 300).Trim() is { Length: > 0 } goal) liveArgs["goal"] = goal;
                var live = new ConversationPlanPacket(TurnKind.Act, lang, null, new ActionRequest(kind == "screen_task" ? "live_start" : kind, "", liveArgs), null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, "triage")
                { MustConfirm = false, Why = kind is "live_start" or "screen_task" ? (kind == "screen_task" ? "the order works inside an app on the screen: Live Mode starts with it (triage)" : "the person asked to start Live Mode (triage)") : "the person asked to stop Live Mode (triage)" };
                return new PlannerResult(live, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
            }
            case "recall":
            {
                var facts = context.Memories ?? [];
                string? answer = null;
                if (facts.Count == 0) answer = TriagePrompt.NoNote;
                else
                {
                    try
                    {
                        using var b = new CancellationTokenSource(_budget, _time);
                        using var lk = CancellationTokenSource.CreateLinkedTokenSource(ct, b.Token);
                        answer = (await _triage(TriagePrompt.BuildRecallQuestion(facts, userText), lk.Token).ConfigureAwait(false))?.Trim();
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception) { answer = null; }
                }
                // the person gate (whose = person / assistant / world) measured 23/24, so a "no note" answer is given as it is
                if (string.Equals(answer, TriagePrompt.NoNote, StringComparison.Ordinal))
                    answer = lang == LanguageCode.English ? "I have no note about that." : lang == LanguageCode.Hindi ? "इस बारे में मेरे पास कोई नोट नहीं है।" : TriagePrompt.NoNote;
                if (string.IsNullOrWhiteSpace(answer) || answer.Length > TriagePrompt.ReplyMax || answer.Contains('{') || ReplyScript.Violates(answer, lang)) { Step("triage.recall_unusable"); return await _otherChain.PlanAsync(userText, context, ct).ConfigureAwait(false); }
                Step("triage.recall");
                var rec = new ConversationPlanPacket(TurnKind.Reply, lang, FeminineVoiceGuard.ApplyAndLog(answer), null, null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, SelfBrainNames.By)
                { Why = "the person asked about something they told Vaani (saved notes)" };
                return new PlannerResult(rec, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
            }
            case "files":
            {
                var folder = (t.Value.Reply ?? "").Trim();
                if (folder.Length == 0 || folder.Length > 120) { Step("triage.files_unusable"); return await _otherChain.PlanAsync(userText, context, ct).ConfigureAwait(false); }
                Step("triage.files");
                var list = new ConversationPlanPacket(TurnKind.Act, lang, null, new ActionRequest("list_folder", folder, new Dictionary<string, string>()), null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, "triage")
                { Why = "the person asked which files are in a folder (triage)" };
                return new PlannerResult(list, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
            }
            case "history":
            {
                // the last 10 days of what Vaani did / was asked (work_history, read only); reply = the keywords, "" = everything
                var words = (t.Value.Reply ?? "").Trim();
                if (words.Length > 120) { Step("triage.history_unusable"); return await _otherChain.PlanAsync(userText, context, ct).ConfigureAwait(false); }
                Step("triage.history");
                var hist = new ConversationPlanPacket(TurnKind.Act, lang, null, new ActionRequest("work_history", words, new Dictionary<string, string>()), null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, "triage")
                { Why = "the person asked what was done or asked earlier (triage)" };
                return new PlannerResult(hist, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
            }
            case "remember":
            {
                var fact = (t.Value.Reply ?? "").Trim();
                // a secret is never taken by the small model: the normal chain refuses it in words (QA TC-MEM-02); the store redacts again at write time
                if (fact.Length == 0 || fact.Length > 400 || SecretLike(userText) || SecretLike(fact)) { Step("triage.remember_unusable"); return await _otherChain.PlanAsync(userText, context, ct).ConfigureAwait(false); }
                Step("triage.remember");
                var mem = new ConversationPlanPacket(TurnKind.Remember, lang, null, null, null, new VAANI.Brain.Conversation.MemoryItem(fact, ""), BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, "triage")
                { Why = "the person asked Vaani to remember something about them (triage)" };
                return new PlannerResult(mem, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
            }
            case "reported":
            {
                // owner 2026-12-17 (open list item 6): the small model read the sentence as NOT the person's own order. Nothing runs from it: what the act chain would
                // do is held for the person's own yes every time (AlwaysAsk: no standing grant, no task session); work or a note is not started, she asks instead.
                Step("triage.reported");
                var heard = await GuardExplainAsync(await _actChain.PlanAsync(userText, context, ct).ConfigureAwait(false), userText, context, ct).ConfigureAwait(false);
                if (heard.Plan is not { } hp) return heard;
                if (hp.Kind == TurnKind.Act)
                    return heard with { Plan = hp with { MustConfirm = true, AlwaysAsk = true, Why = "the sentence reports someone else's words or asks about an order, so the act waits for the person's own yes (triage)" } };
                if (hp.Kind is TurnKind.Work or TurnKind.Remember)
                    return new PlannerResult(new ConversationPlanPacket(TurnKind.Reply, hp.Language, LadderReplies.NotYourOrder(hp.Language), null, null, null, BrainLadder.SelfBrainConfidence, false, "",
                        PrivacyClass.Private, true, SelfBrainNames.By) { Why = "the sentence reports someone else's words; asked before starting anything (triage)" }, null) { Attempts = heard.Attempts, LadderSteps = heard.LadderSteps };
                return heard;
            }
            case "act":
                Step("triage.act");
                return await GuardExplainAsync(await _actChain.PlanAsync(userText, context, ct).ConfigureAwait(false), userText, context, ct).ConfigureAwait(false);
            case "big" when _bigPrimary is not null:
                // big work needs the main brain; when it cannot take it the answer is the honest line, never a faked long answer from the small model
                Step("triage.big");
                var big = await _bigPrimary.PlanAsync(userText, context, ct).ConfigureAwait(false);
                if (big.Plan is not null || big.Rejection is not null || big.Error == PlannerErrors.Cancelled || ct.IsCancellationRequested) return big;
                Step("triage.big_hosting_down");
                return new PlannerResult(null, big.Error ?? PlannerErrors.NoModel) { Detail = big.Detail, Shape = big.Shape, DegradedReply = LadderReplies.BigNeedsBrain(lang, BrainLadder.Miss(big)) };
            case "search":
                // news / weather / rates are SMALL tasks, not cloud-brain work: the self brain's screen planner routes them to a web search and the page is read back (it has no local model round trip)
                Step("triage.search");
                return await GuardExplainAsync(await _searchChain.PlanAsync(userText, context, ct).ConfigureAwait(false), userText, context, ct).ConfigureAwait(false);
            case "big":
                Step("triage.big");
                return await _otherChain.PlanAsync(userText, context, ct).ConfigureAwait(false);
            default:
                if (t is null) Step("triage.unreadable");
                return await _actChain.PlanAsync(userText, context, ct).ConfigureAwait(false);   // could not decide: exactly the old behaviour
        }
    }

    /// <summary>The atlas pick: null = none of the offered computer actions is what the person asked (the normal route runs unchanged).</summary>
    private async Task<PlannerResult?> TryAtlasAsync(string userText, ConversationContext context, LanguageCode lang, CancellationToken ct)
    {
        // the catalogue's own actions first (they are exact), then up to six OS-atlas lines
        var shortlist = string.Join("\n", TriagePrompt.NativeLines.Concat((context.OsAtlasShortlist ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(6)));
        var cands = TriagePrompt.ParseShortlist(shortlist);
        if (cands.Count == 0) return null;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct); linked.CancelAfter(_budget);
            var raw = await _triage(TriagePrompt.BuildAtlasQuestion(shortlist, cands, userText), linked.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw ?? "");
            var id = doc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var cand = cands.FirstOrDefault(c => c.Id == id);
            if (cand is null) return null;
            var args = new Dictionary<string, string>();
            if (doc.RootElement.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object)
                foreach (var p in a.EnumerateObject())
                    if (cand.Args.Any(x => x.Name == p.Name) && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 and <= 120 } v) args[p.Name] = v.Trim();
            if (cand.Id.StartsWith(TriagePrompt.NativePrefix, StringComparison.Ordinal))
            {
                // a catalogue action: the plan IS that action (the executor asks first / refuses exactly as for any planned act)
                var name = cand.Id[TriagePrompt.NativePrefix.Length..];
                if (!TriagePrompt.NativeNames.Contains(name)) return null;
                var folder = args.TryGetValue("folder", out var fv) ? fv : "";
                // QA 2026-12-18 HARD-04: the small model returned the PARENT of "E:\Projects\X\messy_inbox". A full path the person wrote is theirs: when the model's folder is only the start of it, the whole path is used.
                if (name == "organize_folder" && folder.Length > 0) folder = FullPathFromText(userText, folder);
                // structural guard (no word list): a path that is an existing FILE is not a folder to sort; the sentence is about that file, so the normal route handles it
                if (name == "organize_folder" && folder.Length > 0 && Path.IsPathFullyQualified(folder) && File.Exists(folder)) return null;
                var native = new Dictionary<string, string>();
                if (args.TryGetValue("mode", out var mv) && string.Equals(mv, "undo", StringComparison.OrdinalIgnoreCase)) native["mode"] = "undo";
                if (name == "organize_folder" && folder.Length == 0)
                {
                    var ask = lang == LanguageCode.English ? "Which folder should I sort? Give me its name (Downloads, Desktop) or its full path."
                        : lang == LanguageCode.Hindi ? "कौन सा फ़ोल्डर छाँटूँ? उसका नाम (Downloads, Desktop) या पूरा पाथ बताइए।"
                        : "Kaun sa folder chhantun? Uska naam (Downloads, Desktop) ya poora path bata dijiye.";
                    var q = new ConversationPlanPacket(TurnKind.Reply, lang, ask, null, null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, "triage")
                    { Why = "organize_folder was chosen but no folder was given (triage)" };
                    return new PlannerResult(q, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
                }
                if (name == "work_history")
                    foreach (var k in new[] { "query", "kind", "days" })
                        if (args.TryGetValue(k, out var hv)) native[k] = hv;
                var np = new ConversationPlanPacket(TurnKind.Act, lang, null, new ActionRequest(name, name == "organize_folder" ? folder : "", native), null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, "triage")
                { Why = "the person asked for a catalogue action (triage pick)" };
                return new PlannerResult(np, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
            }
            foreach (var x in cand.Args)
                if (TriagePrompt.ExtractTyped(x.Name, userText) is { } typed) args[x.Name] = typed;   // a fixed-format value in the sentence beats the model's copy of it
            if (args.TryGetValue("name", out var nm) && args.TryGetValue("servers", out var sv) && nm == sv) args.Remove("name");   // the 2B copied the address into the adapter name
            var missing = cand.Args.Where(x => x.Required && !args.ContainsKey(x.Name)).Select(x => x.Name).ToList();
            if (missing.Count > 0)
            {
                var names = string.Join(", ", missing);
                var ask = lang == LanguageCode.English ? $"I need this from you first: {names}." : lang == LanguageCode.Hindi ? $"पहले मुझे यह बताइए: {names}।" : $"Pehle mujhe yeh bata dijiye: {names}.";
                var q = new ConversationPlanPacket(TurnKind.Reply, lang, ask, null, null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, "triage")
                { Why = "an OS action was chosen but an argument is missing (triage atlas)" };
                return new PlannerResult(q, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
            }
            var action = id!.StartsWith("pb.", StringComparison.Ordinal) ? "os_troubleshoot" : "os_do";
            var pk = new ConversationPlanPacket(TurnKind.Act, lang, null, new ActionRequest(action, id, args), null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, "triage")
            { Why = "the person asked for a computer action from the OS atlas (triage pick)" };
            return new PlannerResult(pk, null) { Attempts = 1, LadderSteps = new[] { "triage" } };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
    }

    /// <summary>true = the speaker's own order now; false = reported / quoted / how-to / hypothetical; null = the small model could not say (nothing changes).</summary>
    private async Task<bool?> OwnOrderAsync(string userText, CancellationToken ct)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct); linked.CancelAfter(_budget);
            var raw = await _triage(TriagePrompt.BuildOwnQuestion(userText), linked.Token).ConfigureAwait(false);
            var m = global::System.Text.RegularExpressions.Regex.Match(raw ?? "", "\"own\"\\s*:\\s*\"(yes|no)\"");
            return m.Success ? m.Groups[1].Value == "yes" : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
    }

    private async Task<bool> AboutThePersonAsync(string userText, CancellationToken ct)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct); linked.CancelAfter(_budget);
            var raw = await _triage(TriagePrompt.BuildPersonQuestion(userText), linked.Token).ConfigureAwait(false);
            return global::System.Text.RegularExpressions.Regex.IsMatch(raw ?? "", "\"whose\"\\s*:\\s*\"person\"");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return false; }
    }

    /// <summary>true = the sentence is about what is shown on the person's screen now; false = a topic to explain in the chat; null = the small model could not say (the screen reader stays).</summary>
    private async Task<bool?> AboutTheScreenAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct); linked.CancelAfter(_budget);
            var raw = await _triage(TriagePrompt.BuildScreenQuestion(userText), linked.Token).ConfigureAwait(false);
            var m = global::System.Text.RegularExpressions.Regex.Match(raw ?? "", "\"about\"\\s*:\\s*\"(the_screen|a_topic)\"");
            return m.Success ? m.Groups[1].Value == "the_screen" : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
    }

    /// <summary>STRUCTURAL signal, not a word list: Vaani's own last line was a question (a card, "dekh loon?") or a question is pending, so a short answer belongs to it.</summary>
    /// <summary>owner 2026-12-17 "explain only in the chat": the screen reader may NOT be used to explain a topic. When ANY route produced screen_explain the small model is asked ONE yes/no
    /// (is it about what is on THEIR screen?); "no" sends the sentence to the normal chain, which explains in the chat.</summary>
    private async Task<PlannerResult> GuardExplainAsync(PlannerResult r, string userText, ConversationContext context, CancellationToken ct)
    {
        if (r.Plan?.Action?.Action == "screen_explain" && await AboutTheScreenAsync(userText, context, ct).ConfigureAwait(false) == false)
        {
            Step("triage.explain_in_chat");
            return await _otherChain.PlanAsync(userText, context, ct).ConfigureAwait(false);
        }
        return r;
    }

    /// <summary>The small model decides (never a word list): is the short sentence a reply to what Vaani just asked, or a new request? A doubt = "new" (the sentence is handled on its own, as before).</summary>
    private async Task<bool> DependsOnVaanisQuestionAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        try
        {
            var q = !string.IsNullOrWhiteSpace(context.PendingQuestion) ? context.PendingQuestion : context.Recent.LastOrDefault(t => t.Who == "vaani")?.Text;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct); linked.CancelAfter(_budget);
            var raw = await _triage(TriagePrompt.BuildRelationQuestion(q, userText), linked.Token).ConfigureAwait(false);
            return global::System.Text.RegularExpressions.Regex.IsMatch(raw ?? "", "\"relation\"\\s*:\\s*\"reply\"");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return false; }
    }

    private static readonly global::System.Text.RegularExpressions.Regex SecretWords = new(@"(?<![\p{L}\p{N}])(pass\s*word|passwd|passcode|pin|otp|cvv|cvc|card\s*number|api\s*key|secret|token|पासवर्ड|पिन|ओटीपी)(?![\p{L}\p{N}])|sk-[A-Za-z0-9]{8,}",
        global::System.Text.RegularExpressions.RegexOptions.IgnoreCase | global::System.Text.RegularExpressions.RegexOptions.CultureInvariant | global::System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>A safety guard on what would be STORED (not a router): anything that looks like a secret never goes through the small model's remember path.</summary>
    private static readonly System.Text.RegularExpressions.Regex FileNamed = new(
        @"(?:[A-Za-z]:[\\/][^\s""'<>|*?]*|[\w\-.]+)\.(?:pdf|docx?|xlsx?|pptx?|csv|txt|md|json|xml|html?|rtf|odt|epub|png|jpe?g|gif|bmp|zip|py|cs|js|ts|mp3|mp4|wav)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>True when the sentence names a file (a path or a bare name with a known file extension).</summary>
    public static bool NamesAFile(string? s) => !string.IsNullOrEmpty(s) && FileNamed.IsMatch(s);

    private static bool SecretLike(string? s) => !string.IsNullOrEmpty(s) && SecretWords.IsMatch(s);

    private static bool VaaniJustAsked(ConversationContext? c)
    {
        if (c is null) return false;
        if (!string.IsNullOrWhiteSpace(c.PendingQuestion)) return true;
        var last = c.Recent?.LastOrDefault(t => t.Who == "vaani");
        return last is not null && last.Text.TrimEnd().EndsWith('?');
    }

    private static bool IsShort(string? text) => (text ?? "").Split(new[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length <= TriagePrompt.ShortFollowUpWords;

    private void Step(string s) { try { OnStep?.Invoke(s); } catch (Exception) { } }
}
