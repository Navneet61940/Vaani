// The ears prompt: ONE short model call reads a spoken sentence together with its situation and answers with one validated packet.
// Ported from the earlier prototype core/voice-understand.mjs lines 28-59 (VOICE_UNDERSTAND_SYSTEM) and line 75 (voiceUnderstandPrompt).
// Changes vs the prototype (A4b, 2026-12-12):
//   - the assistant is Vaani; the act list in the output contract is generated from EarsWire so prompt and validator can never drift apart;
//   - the rules now also name negation ("don't stop" / "mat roko" / "मत रोको"), questions ABOUT a command, TV / radio / video audio,
//     cut-off speech and the answer_pending precondition explicitly;
//   - the few-shot block is new (no SkillPack example is copied): at least 12 examples each in English, Hindi (Devanagari) and Hinglish (Roman),
//     plus code-switched ones, every one with its situation and every one including the negatives. The examples are data
//     (EarsPrompt.Examples) so tests can check each answer against the real validator.
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace VAANI.Brain.Ears;

public static class EarsPrompt
{
    public const int MaxTokens = 110;

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = false };

    // two running tasks reused by the examples (a situation must be concrete for cancel_one to be judged)
    private const string Run2 = "\"running\":[{\"id\":\"t1\",\"title\":\"news digest\"},{\"id\":\"t2\",\"title\":\"HR website\"}]";
    private const string Run2Hi = "\"running\":[{\"id\":\"t1\",\"title\":\"समाचार सारांश\"},{\"id\":\"t2\",\"title\":\"स्कूल वेबसाइट\"}]";

    /// <summary>The few-shot examples: language ("english" | "hindi" | "hinglish" | "mixed"), the spoken sentence, the situation as a JSON object
    /// using the same keys as <see cref="BuildUserPrompt"/>, and the exact one-line answer.</summary>
    public static IReadOnlyList<(string Language, string Sentence, string Situation, string Answer)> Examples { get; } = BuildExamples();

    /// <summary>The system prompt.</summary>
    public static string System { get; } = BuildSystem();

    /// <summary>"Situation: {json without the sentence}\nSentence: {json string}\nAnswer:" (prototype line 75).</summary>
    public static string BuildUserPrompt(EarsContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("via", EarsWire.Via(ctx.Via));
            w.WriteBoolean("explicit", ctx.Explicit);
            w.WriteBoolean("speaking", ctx.Speaking);
            w.WriteStartArray("running");
            foreach (var r in ctx.Running ?? Array.Empty<RunningTask>())
            {
                w.WriteStartObject();
                w.WriteString("id", r.Id);
                w.WriteString("title", r.Title);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (ctx.Pending is null) w.WriteNull("pending"); else w.WriteString("pending", ctx.Pending);
            w.WriteStartArray("recent");
            foreach (var x in ctx.Recent ?? Array.Empty<RecentLine>())
            {
                w.WriteStartObject();
                w.WriteString("who", x.Who);
                w.WriteString("text", x.Text);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (ctx.Language is null) w.WriteNull("language"); else w.WriteString("language", ctx.Language);
            if (ctx.AsrConfidence is double c && double.IsFinite(c)) w.WriteNumber("asrConfidence", c); else w.WriteNull("asrConfidence");
            w.WriteEndObject();
        }
        var situation = Encoding.UTF8.GetString(buffer.ToArray());
        return $"Situation: {situation}\nSentence: {JsonString(ctx.Sentence ?? string.Empty)}\nAnswer:";
    }

    public static EarsRequest BuildRequest(EarsContext ctx) => new(System, BuildUserPrompt(ctx), MaxTokens);

    private static string JsonString(string s) => JsonSerializer.Serialize(s, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static string Answer(EarsAddressed addressed, EarsAct act, string? target, double confidence, string reason)
    {
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("addressed", EarsWire.Addressed(addressed));
            w.WriteString("act", EarsWire.Act(act));
            if (target is null) w.WriteNull("target"); else w.WriteString("target", target);
            w.WriteNumber("confidence", confidence);
            w.WriteString("reason", reason);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static List<(string, string, string, string)> BuildExamples()
    {
        const EarsAddressed Y = EarsAddressed.Yes, N = EarsAddressed.No, U = EarsAddressed.Unsure;
        var e = new List<(string, string, string, string)>();
        void Add(string lang, string sentence, string situation, EarsAddressed a, EarsAct act, string? target, double c, string reason)
            => e.Add((lang, sentence, situation, Answer(a, act, target, c, reason)));

        // English
        Add("english", "stop all the tasks now", "{" + Run2 + "}", Y, EarsAct.StopAll, null, 0.95, "orders every task to end");
        Add("english", "okay that's enough, quiet please", "{\"speaking\":true}", Y, EarsAct.StopSpeech, null, 0.93, "wants her to stop talking");
        Add("english", "drop the HR website job", "{" + Run2 + "}", Y, EarsAct.CancelOne, "t2", 0.9, "names the HR website task");
        Add("english", "go with the second one", "{\"pending\":\"Which folder should I use?\"}", Y, EarsAct.AnswerPending, null, 0.9, "answers the folder question");
        Add("english", "walk me through what's on this screen", "{}", Y, EarsAct.ScreenExplain, null, 0.92, "explain the open window");
        Add("english", "clear those notes off my screen", "{}", Y, EarsAct.OverlayClear, null, 0.92, "remove her overlay");
        Add("english", "write a cover letter for the bank job", "{}", Y, EarsAct.Task, null, 0.95, "asks for writing work");
        Add("english", "how far is the moon from earth", "{}", Y, EarsAct.Question, null, 0.95, "asks a fact");
        Add("english", "thanks, that was really helpful", "{}", Y, EarsAct.Chat, null, 0.93, "thanks her");
        Add("english", "my manager told me to stop all tasks today", "{" + Run2 + "}", N, EarsAct.NotForMe, null, 0.88, "reports what someone said");
        Add("english", "sure, I'll call you back after lunch", "{\"explicit\":false}", N, EarsAct.NotForMe, null, 0.86, "talking on a phone call");
        Add("english", "what does stop all tasks actually do", "{" + Run2 + "}", Y, EarsAct.Question, null, 0.9, "asks about the command");
        Add("english", "don't stop the tasks, keep going", "{" + Run2 + "}", Y, EarsAct.Chat, null, 0.85, "negation: keep working");
        Add("english", "breaking news, markets fall sharply tonight", "{\"explicit\":false}", N, EarsAct.NotForMe, null, 0.85, "TV news audio");
        Add("english", "the uh stop the blue of", "{}", U, EarsAct.Unclear, null, 0.8, "garbled cut-off words");

        // Hindi (Devanagari)
        Add("hindi", "सारे काम अभी बंद करो", "{" + Run2Hi + "}", Y, EarsAct.StopAll, null, 0.94, "orders every task to end");
        Add("hindi", "बस, चुप हो जाओ", "{\"speaking\":true}", Y, EarsAct.StopSpeech, null, 0.93, "wants her to stop talking");
        Add("hindi", "समाचार वाला काम रद्द कर दो", "{" + Run2Hi + "}", Y, EarsAct.CancelOne, "t1", 0.9, "names the news task");
        Add("hindi", "दूसरा वाला ठीक है", "{\"pending\":\"कौन सा फ़ोल्डर लूँ?\"}", Y, EarsAct.AnswerPending, null, 0.88, "answers the folder question");
        Add("hindi", "यह पेज मुझे आसान भाषा में समझाओ", "{}", Y, EarsAct.ScreenExplain, null, 0.92, "explain the open page");
        Add("hindi", "स्क्रीन से ये नोट्स हटा दो", "{}", Y, EarsAct.OverlayClear, null, 0.92, "remove her overlay");
        Add("hindi", "मेरे लिए छुट्टी का आवेदन लिखो", "{}", Y, EarsAct.Task, null, 0.95, "asks for writing work");
        Add("hindi", "आज दिल्ली में मौसम कैसा है", "{}", Y, EarsAct.Question, null, 0.95, "asks about weather");
        Add("hindi", "शुक्रिया, बहुत अच्छा किया", "{}", Y, EarsAct.Chat, null, 0.93, "thanks her");
        Add("hindi", "उसने मुझसे कहा था कि सब काम बंद करो", "{" + Run2Hi + "}", N, EarsAct.NotForMe, null, 0.88, "reports what someone said");
        Add("hindi", "हाँ भैया, मैं दस मिनट में पहुँच रहा हूँ", "{\"explicit\":false}", N, EarsAct.NotForMe, null, 0.86, "talking on a phone call");
        Add("hindi", "सब रोक दो का मतलब क्या होता है", "{" + Run2Hi + "}", Y, EarsAct.Question, null, 0.9, "asks about the command");
        Add("hindi", "काम बंद मत करो, चलने दो", "{" + Run2Hi + "}", Y, EarsAct.Chat, null, 0.85, "negation: keep working");
        Add("hindi", "और अब देखिए आज की बड़ी ख़बरें", "{\"explicit\":false}", N, EarsAct.NotForMe, null, 0.85, "TV news audio");
        Add("hindi", "वो... नीला... उधर क", "{}", U, EarsAct.Unclear, null, 0.8, "garbled cut-off words");

        // Hinglish (Roman)
        Add("hinglish", "saare kaam abhi band kar do", "{" + Run2 + "}", Y, EarsAct.StopAll, null, 0.94, "orders every task to end");
        Add("hinglish", "bas karo, chup ho jao", "{\"speaking\":true}", Y, EarsAct.StopSpeech, null, 0.93, "wants her to stop talking");
        Add("hinglish", "HR wala kaam cancel karo", "{" + Run2 + "}", Y, EarsAct.CancelOne, "t2", 0.9, "names the HR website task");
        Add("hinglish", "pehla wala theek hai", "{\"pending\":\"Kaunsa design chahiye, pehla ya doosra?\"}", Y, EarsAct.AnswerPending, null, 0.88, "answers the design question");
        Add("hinglish", "is screen pe kya hai samjhao", "{}", Y, EarsAct.ScreenExplain, null, 0.92, "explain the open window");
        Add("hinglish", "ye overlay hata do yaar", "{}", Y, EarsAct.OverlayClear, null, 0.92, "remove her overlay");
        Add("hinglish", "mere liye ek resume bana do", "{}", Y, EarsAct.Task, null, 0.95, "asks for writing work");
        Add("hinglish", "kal match kitne baje shuru hoga", "{}", Y, EarsAct.Question, null, 0.94, "asks a time");
        Add("hinglish", "good morning, kaisi ho", "{}", Y, EarsAct.Chat, null, 0.93, "greets her");
        Add("hinglish", "maine usse bola tha sab kaam band karo", "{" + Run2 + "}", N, EarsAct.NotForMe, null, 0.88, "reports what was said");
        Add("hinglish", "haan ji, main shaam ko paise bhej dunga", "{\"explicit\":false}", N, EarsAct.NotForMe, null, 0.86, "talking on a phone call");
        Add("hinglish", "stop all tasks ka matlab kya hai", "{" + Run2 + "}", Y, EarsAct.Question, null, 0.9, "asks about the command");
        Add("hinglish", "kaam band mat karo, chalne do", "{" + Run2 + "}", Y, EarsAct.Chat, null, 0.85, "negation: keep working");
        Add("hinglish", "dekhiye aaj raat nau baje khaas report", "{\"explicit\":false}", N, EarsAct.NotForMe, null, 0.85, "TV promo audio");
        Add("hinglish", "woh... neela... upar ka", "{}", U, EarsAct.Unclear, null, 0.8, "garbled cut-off words");

        // code-switched
        Add("mixed", "yeh page explain karo please", "{}", Y, EarsAct.ScreenExplain, null, 0.92, "explain the open page");
        Add("mixed", "please sab tasks cancel kar do", "{" + Run2 + "}", Y, EarsAct.StopAll, null, 0.93, "orders every task to end");
        Add("mixed", "ok wait, बस इतना काफ़ी है", "{\"speaking\":true}", Y, EarsAct.StopSpeech, null, 0.9, "wants her to stop talking");
        Add("mixed", "is PDF ke notes screen pe dikhao", "{}", Y, EarsAct.ScreenExplain, null, 0.9, "notes on the open document");
        return e;
    }

    private static string BuildSystem()
    {
        var acts = string.Join("|", EarsWire.AllActs.Select(EarsWire.Act));
        var sb = new StringBuilder(9000);
        sb.Append("You are the ears of Vaani, a voice assistant like Jarvis. Read ONE spoken sentence with its situation and decide what the person means.\n");
        sb.Append("Reply with ONE line of minified JSON only, no prose, no markdown:\n");
        sb.Append("{\"addressed\":\"yes|no|unsure\",\"act\":\"").Append(acts).Append("\",\"target\":\"<running id or null>\",\"confidence\":0.0-1.0,\"reason\":\"<=12 words\"}\n\n");
        sb.Append("addressed: is the sentence meant for Vaani? Her name or the mic button (explicit=true) means yes. A phone call, talk with someone in the room, TV / radio / video audio -> no.\n");
        sb.Append("act:\n");
        sb.Append("- stop_all: an order to end ALL running work.\n");
        sb.Append("- stop_speech: only stop talking / reading aloud.\n");
        sb.Append("- cancel_one: end ONE running task; target MUST be an id from running.\n");
        sb.Append("- answer_pending: answers the question Vaani just asked; only when pending is set.\n");
        sb.Append("- screen_explain: explain / note / mark / diagram / translate what is on the screen now (this page, this window). Not building something new.\n");
        sb.Append("- overlay_clear: remove what Vaani drew on the screen.\n");
        sb.Append("- task: something to DO. question: something to know. chat: greeting, thanks, small talk.\n");
        sb.Append("- not_for_me: the sentence is not for Vaani (addressed no). unclear: garbled, meaningless or cut-off words.\n");
        sb.Append("Rules:\n");
        sb.Append("- Reported or quoted speech and phone-call talk are NEVER commands (\"he told me to stop everything\").\n");
        sb.Append("- A question ABOUT a command is question, not that command.\n");
        sb.Append("- Negation is not a stop: \"don't stop\", \"mat roko\", \"मत रोको\".\n");
        sb.Append("- Never invent a target; no matching running task -> unclear.\n");
        sb.Append("- English, Hindi (Devanagari) and Hinglish (Roman), often mixed. Judge the meaning, not single words.\n\n");
        sb.Append("Examples (sentence situation -> answer; t1 \"news digest\", t2 \"HR website\" or their Hindi titles):\n");
        foreach (var (_, sentence, situation, answer) in Examples)
        {
            sb.Append(JsonString(sentence));
            var sit = situation.Replace(Run2, "running=t1,t2").Replace(Run2Hi, "running=t1,t2");
            if (sit != "{}") sb.Append(' ').Append(sit);
            sb.Append(" -> ").Append(answer).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }
}
