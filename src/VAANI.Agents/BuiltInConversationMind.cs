using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using VAANI.Core.Models;

namespace VAANI.Agents;

public sealed record ConversationKnowledgeSnippet(string FileName, string Snippet);

public sealed record ConversationMindContext(
    string UserText,
    LanguageCode Language,
    IReadOnlyList<MemoryItem> Memories,
    IReadOnlyList<FocusTask> FocusTasks,
    IReadOnlyList<ExtensionSelectionMatch> MatchedExtensions,
    int TotalInstalledExtensions,
    IReadOnlyList<ConversationKnowledgeSnippet> KnowledgeHits,
    string? CloudOrLocalErrorDetail = null);

public sealed record ConversationMindReply(
    string Content,
    string Emotion,
    string Intent);

/// <summary>
/// VAANI's built-in conversational mind for natural everyday communication,
/// memory recall, greetings, time/date, quick math, status, and helpful guidance
/// even when no external cloud API or local LLM runtime is connected.
/// OfflineRuleMind semantics: this is the DEGRADED rule-based fallback mind
/// (<c>By = "rules"</c>). It is not the primary understanding path; a model-backed
/// <see cref="VAANI.Agents.Routing.IConversationMind"/> is preferred whenever a model is available.
/// </summary>
public sealed partial class BuiltInConversationMind : VAANI.Agents.Routing.IConversationMind
{
    /// <inheritdoc />
    public string By => "rules";

    /// <inheritdoc />
    public VAANI.Agents.Routing.ConversationPlan Plan(ConversationMindContext ctx)
    {
        var reply = Respond(ctx);
        var kind = reply.Intent == "intro"
            ? VAANI.Agents.Routing.ConversationTurnKind.Remember
            : VAANI.Agents.Routing.ConversationTurnKind.Reply;
        return new VAANI.Agents.Routing.ConversationPlan(kind, reply.Content, reply.Emotion, reply.Intent, By);
    }

    public static ConversationMindReply Respond(ConversationMindContext ctx)
    {
        var raw = (ctx.UserText ?? string.Empty).Trim();
        var lower = raw.ToLowerInvariant();
        var clean = PunctuationRegex().Replace(lower, " ").Trim();
        clean = MultiSpaceRegex().Replace(clean, " ");

        var userName = FindUserName(ctx.Memories);
        var nameSuffix = string.IsNullOrWhiteSpace(userName) ? string.Empty : $", {userName}";

        // 1. User introduces their name ("my name is X", "call me X")
        var introMatch = NameIntroRegex().Match(raw);
        // Bug fix: an intro phrase inside reported speech ("usne kaha mera naam Ravi hai") is not the
        // user introducing themselves. The phrase must open the sentence (optionally after a greeting).
        if (introMatch.Success && IntroOpensSentence(raw, introMatch.Index))
        {
            var introduced = introMatch.Groups["name"].Value.Trim();
            if (introduced.Length is >= 2 and <= 32)
            {
                return ctx.Language switch
                {
                    LanguageCode.Hindi => new($"नमस्ते {introduced}! आपसे मिलकर अच्छा लगा। मैंने आपका नाम याद रख लिया है। बताइए, आज मैं आपकी कैसे मदद करूँ?", "happy", "intro"),
                    LanguageCode.Hinglish => new($"Nice to meet you, {introduced}! Maine aapka naam yaad rakh liya hai. Bataiye, aaj kya kaam karein?", "happy", "intro"),
                    _ => new($"Nice to meet you, {introduced}! I've noted your name. How can I help you today?", "happy", "intro")
                };
            }
        }

        // 2. Combined greeting + "how are you" (e.g. "Hi how are you", "hello kaise ho")
        var hasGreeting = IsGreeting(clean);
        var hasHowAreYou = IsHowAreYou(clean);

        if (hasGreeting && hasHowAreYou)
        {
            return ctx.Language switch
            {
                LanguageCode.Hindi => new($"नमस्ते{nameSuffix}! मैं बिल्कुल ठीक हूँ और आपकी मदद के लिए तैयार हूँ। आप कैसे हैं? आज किस चीज़ पर काम करना है?", "happy", "greeting_wellbeing"),
                LanguageCode.Hinglish => new($"Hi{nameSuffix}! Main bilkul theek hoon, thank you for asking! Aap kaise hain? Aaj kis kaam mein help karoon?", "happy", "greeting_wellbeing"),
                _ => new($"Hi{nameSuffix}! I'm doing great, thanks for asking. How are you doing today, and what would you like to work on?", "happy", "greeting_wellbeing")
            };
        }

        if (hasHowAreYou)
        {
            return ctx.Language switch
            {
                LanguageCode.Hindi => new($"मैं बहुत अच्छी हूँ{nameSuffix}, पूछने के लिए धन्यवाद! आप कैसे हैं?", "happy", "wellbeing"),
                LanguageCode.Hinglish => new($"Main badhiya hoon{nameSuffix}, shukriya! Aap kaise hain? Sab theek chal raha hai?", "happy", "wellbeing"),
                _ => new($"I'm doing really well{nameSuffix}, thanks for asking! Everything is running smoothly here. How are you?", "happy", "wellbeing")
            };
        }

        if (hasGreeting && clean.Split(' ').Length <= 5)
        {
            var timeGreeting = GetTimeOfDayGreeting(ctx.Language);
            return ctx.Language switch
            {
                LanguageCode.Hindi => new($"{timeGreeting}{nameSuffix}! मैं वाणी हूँ। बताइए, आज मैं आपकी क्या मदद कर सकती हूँ?", "happy", "greeting"),
                LanguageCode.Hinglish => new($"{timeGreeting}{nameSuffix}! Main VAANI hoon. Bataiye, aaj kis kaam mein madad karoon?", "happy", "greeting"),
                _ => new($"{timeGreeting}{nameSuffix}! I'm VAANI, right here with you. What would you like to do today?", "happy", "greeting")
            };
        }

        // 3. Farewell
        if (IsFarewell(clean))
        {
            return ctx.Language switch
            {
                LanguageCode.Hindi => new($"अलविदा{nameSuffix}! जब भी ज़रूरत हो, बस बुला लीजिएगा। अपना ख्याल रखिए!", "happy", "farewell"),
                LanguageCode.Hinglish => new($"Bye{nameSuffix}! Jab bhi zaroorat ho, bas message kar dena. Take care!", "happy", "farewell"),
                _ => new($"See you soon{nameSuffix}! Whenever you need me, I'll be right here. Take care!", "happy", "farewell")
            };
        }

        // 4. Thanks / appreciation
        if (IsThanks(clean))
        {
            return ctx.Language switch
            {
                LanguageCode.Hindi => new($"आपका स्वागत है{nameSuffix}! और कुछ मदद चाहिए तो बताइए।", "happy", "thanks"),
                LanguageCode.Hinglish => new($"You're most welcome{nameSuffix}! Aur koi kaam ho to bataiye.", "happy", "thanks"),
                _ => new($"You're very welcome{nameSuffix}! Let me know if there's anything else I can help with.", "happy", "thanks")
            };
        }

        // 5. User sharing how they feel ("i am fine", "i'm good", "tired", "stressed", "bored")
        if (IsUserFeelingPositive(clean))
        {
            return ctx.Language switch
            {
                LanguageCode.Hindi => new($"यह सुनकर बहुत अच्छा लगा{nameSuffix}! बताइए, आज हम साथ मिलकर क्या बनाएं या सीखें?", "happy", "user_mood_positive"),
                LanguageCode.Hinglish => new($"Yeh sunkar accha laga{nameSuffix}! Chaliye, aaj kya start karein?", "happy", "user_mood_positive"),
                _ => new($"Glad to hear that{nameSuffix}! Ready whenever you are — what's on your mind today?", "happy", "user_mood_positive")
            };
        }

        if (IsUserFeelingLow(clean))
        {
            return ctx.Language switch
            {
                LanguageCode.Hindi => new($"मैं समझ सकती हूँ{nameSuffix}। थोड़ा आराम कीजिए, और अगर कोई काम हल्का करना है तो मुझे बताइए — मैं संभाल लूँगी।", "calm", "user_mood_support"),
                LanguageCode.Hinglish => new($"Samajh sakti hoon{nameSuffix}. Thoda break le lijiye, aur jo kaam pending hai mujhe bataiye — main help kar doongi.", "calm", "user_mood_support"),
                _ => new($"I hear you{nameSuffix}. Take a breather if you need one — and if you want to offload any work or tasks to me, just say the word.", "calm", "user_mood_support")
            };
        }

        // 6. Identity / Who are you
        if (IsIdentityQuestion(clean))
        {
            return ctx.Language switch
            {
                LanguageCode.Hindi => new("मैं **VAANI** हूँ (एक ओपन-सोर्स असिस्टेंट) — आपकी ऑटोनॉमस Windows AI साथी। मैं बातचीत, कोडिंग, डॉक्यूमेंट्स, रिसर्च, प्लगइन्स/स्किल्स और ऑटोमेशन में आपकी मदद कर सकती हूँ।", "happy", "identity"),
                LanguageCode.Hinglish => new("Main **VAANI** hoon (open source) — aapki autonomous Windows AI companion. Main chat, coding, documents, research, plugins/skills aur task automation mein aapki madad kar sakti hoon.", "happy", "identity"),
                _ => new("I'm **VAANI** (open source) — your autonomous Windows AI companion. I'm built to chat with you, remember your preferences, manage tasks, work with documents & code, run plugins/skills, and automate your workflows.", "happy", "identity")
            };
        }

        // 7. Capabilities / Help
        if (IsCapabilitiesQuestion(clean))
        {
            return ctx.Language switch
            {
                LanguageCode.Hindi => new(
                    "मैं आपकी कई कामों में मदद कर सकती हूँ:\n" +
                    "- **बातचीत और याददाश्त:** सामान्य बातचीत, आपकी पसंद और जानकारी याद रखना\n" +
                    "- **डॉक्यूमेंट्स और कोड:** CSV, Excel, Word, PDF बनाना/अपडेट करना और वेब/ऐप कोड तैयार करना\n" +
                    "- **प्लगइन्स और स्किल्स:** ZIP से नए प्लगइन्स व स्किल्स जोड़कर उनका इस्तेमाल करना\n" +
                    "- **कनेक्टर्स और ऑटोमेशन:** YouTube Studio, सोशल अकाउंट्स, ईमेल, SMS/VoIP और शेड्यूल्ड टास्क्स\n" +
                    "- **गहरे AI उत्तर:** **Brain settings** में OpenRouter, Claude, Gemini, GPT या लोकल मॉडल जोड़ने पर मैं पूरी शक्ति से काम करती हूँ।",
                    "happy", "capabilities"),
                LanguageCode.Hinglish => new(
                    "Main kaafi cheezon mein aapki help kar sakti hoon:\n" +
                    "- **Basic chat & memory:** Aapki baatein, preferences aur tasks yaad rakhna\n" +
                    "- **Documents & coding:** CSV, Excel, Word, PDF banana/edit karna aur web/mobile apps build karna\n" +
                    "- **Plugins & Skills:** Multiple ZIP files import karke zaroorat ke hisaab se auto-use karna\n" +
                    "- **Connectors & Automation:** YouTube Studio, social accounts, email, SMS/VoIP aur scheduled tasks\n" +
                    "- **Deep AI reasoning:** **Brain settings** mein OpenRouter, Claude, Gemini, GPT ya local model connect kar dein.",
                    "happy", "capabilities"),
                _ => new(
                    "Here's what I can help you with:\n" +
                    "- **Everyday Chat & Memory:** Natural conversation, remembering your preferences, and tracking focus tasks\n" +
                    "- **Documents & Coding:** Creating/editing CSV, Excel, Word, and PDF files, plus scaffolding & testing web/mobile apps\n" +
                    "- **Plugins & Skills:** Importing ZIP bundles from the **Plugins** & **Skills** drawers and applying them automatically\n" +
                    "- **Connectors & Scheduling:** Managing YouTube Studio, social accounts, email, SMS/VoIP, and automated schedules\n" +
                    "- **Deep AI Models:** Connect **OpenRouter, Claude, Gemini, GPT**, or a local runtime in **Brain settings** whenever you want full frontier reasoning.",
                    "happy", "capabilities")
            };
        }

        // 8. User asks "what is my name" / "what do you remember"
        if (clean.Contains("my name") || clean.Contains("mera naam") || clean.Contains("who am i"))
        {
            if (!string.IsNullOrWhiteSpace(userName))
            {
                return ctx.Language switch
                {
                    LanguageCode.Hindi => new($"आपका नाम **{userName}** है — मुझे अच्छी तरह याद है!", "happy", "memory_name"),
                    LanguageCode.Hinglish => new($"Aapka naam **{userName}** hai — mujhe bilkul yaad hai!", "happy", "memory_name"),
                    _ => new($"Your name is **{userName}** — I remember!", "happy", "memory_name")
                };
            }

            return ctx.Language switch
            {
                LanguageCode.Hindi => new("आपने अभी तक मुझे अपना नाम नहीं बताया है। बस कहिए \"My name is ...\" और मैं याद रख लूँगी!", "curious", "memory_name_unknown"),
                LanguageCode.Hinglish => new("Aapne abhi tak apna naam nahi bataya hai. Bas bol dijiye \"My name is ...\" aur main yaad rakh loongi!", "curious", "memory_name_unknown"),
                _ => new("You haven't told me your name yet! Just say \"My name is ...\" and I'll remember it.", "curious", "memory_name_unknown")
            };
        }

        if (clean.Contains("remember") && (clean.Contains("what do you") || clean.Contains("about me") || clean.Contains("my memory")))
        {
            if (ctx.Memories.Count == 0)
            {
                return new("I don't have any saved personal memories yet. Tell me your preferences or add items in the **Memory** drawer and I'll remember them.", "curious", "memory_list");
            }

            var preview = string.Join("\n", ctx.Memories.Take(6).Select(m => $"- **{m.Key}:** {m.Content}"));
            return new($"Here's what I currently remember ({ctx.Memories.Count} saved item(s)):\n{preview}", "happy", "memory_list");
        }

        // 9. Current Time / Date
        if (IsTimeOrDateQuestion(clean))
        {
            var now = DateTime.Now;
            var asksTime = clean.Contains("time") || clean.Contains("baje") || clean.Contains("samay");
            var asksDate = clean.Contains("date") || clean.Contains("day") || clean.Contains("tarikh") || clean.Contains("din");

            if (asksTime && !asksDate)
            {
                return new($"It's currently **{now:hh:mm tt}** ({now:dddd, dd MMM yyyy}).", "happy", "time");
            }

            return new($"Today is **{now:dddd, dd MMMM yyyy}**, and the local time is **{now:hh:mm tt}**.", "happy", "date");
        }

        // 10. Quick Math ("what is 25 * 4", "12 + 34", "(10 + 5) * 3")
        if (TryEvaluateSimpleMath(raw, out var mathExpr, out var mathAnswer))
        {
            return new($"`{mathExpr}` = **{mathAnswer}**", "happy", "math");
        }

        // 11. Focus Tasks / Plugins / Skills / Status
        if (clean.Contains("my task") || clean.Contains("focus task") || clean.Contains("todo list"))
        {
            var pending = ctx.FocusTasks.Where(t => !t.IsDone).ToList();
            if (pending.Count == 0)
            {
                return new("You have no pending focus tasks right now! You can add one anytime in the **Focus** panel.", "happy", "tasks");
            }

            var list = string.Join("\n", pending.Take(6).Select(t => $"- {t.Title}"));
            return new($"You have **{pending.Count}** open focus task(s):\n{list}", "happy", "tasks");
        }

        if (clean.Contains("plugin") || clean.Contains("skill"))
        {
            if (ctx.MatchedExtensions.Count > 0)
            {
                var names = string.Join("\n", ctx.MatchedExtensions.Select(m => $"- **{m.Extension.Name}** ({m.Extension.Kind}): {m.Extension.Description}"));
                return new($"I found matching installed extensions for that:\n{names}\n\nYou can manage or import more ZIP bundles in the **Plugins** and **Skills** drawers.", "happy", "extensions");
            }

            return new($"You currently have **{ctx.TotalInstalledExtensions}** plugin/skill package(s) installed. Open the **Plugins** or **Skills** drawer in the left sidebar to import ZIP files — I'll automatically pick the right ones as we work.", "happy", "extensions");
        }

        if (clean is "status" or "system status" or "check status" or "are you there" or "you there" or "ping")
        {
            return new(
                $"I'm right here{nameSuffix} and ready!\n" +
                $"- **Built-in Conversation Mind:** Active\n" +
                $"- **Saved Memories:** {ctx.Memories.Count}\n" +
                $"- **Open Focus Tasks:** {ctx.FocusTasks.Count(t => !t.IsDone)}\n" +
                $"- **Installed Plugins & Skills:** {ctx.TotalInstalledExtensions}\n" +
                $"- **External AI Model:** Not connected yet (optional — configure OpenRouter, Claude, Gemini, GPT, or a local model server in **Brain settings** for deep reasoning).",
                "happy", "status");
        }

        // 12. Simple acknowledgements ("ok", "okay", "cool", "nice", "great", "got it", "yes", "no")
        if (IsSimpleAck(clean))
        {
            return ctx.Language switch
            {
                LanguageCode.Hindi => new($"बढ़िया{nameSuffix}! आगे क्या करना है, बताइए।", "happy", "ack"),
                LanguageCode.Hinglish => new($"Great{nameSuffix}! Aage kya karna hai, bataiye.", "happy", "ack"),
                _ => new($"Got it{nameSuffix}! What would you like to do next?", "happy", "ack")
            };
        }

        // 13. Only use Local Knowledge RAG when the user explicitly asks an explanation/definition
        //     and the snippet strongly matches the prompt (never hijack feedback or general chat).
        if (ctx.KnowledgeHits.Count > 0 && IsExplicitKnowledgeQuestion(clean))
        {
            var top = ctx.KnowledgeHits[0];
            var qTokens = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length >= 4 && w is not ("what" or "explain" or "tell" or "about" or "does" or "with" or "from"))
                .Distinct()
                .ToList();
            var snippetLower = (top.Snippet ?? string.Empty).ToLowerInvariant();
            var overlap = qTokens.Count(t => snippetLower.Contains(t));
            if (overlap >= 2)
            {
                return new(
                    $"From your local knowledge library (**{top.FileName}**):\n\n> {top.Snippet}",
                    "curious", "knowledge_hit");
            }
        }

        // 14. Matched Plugin/Skill hint if available
        if (ctx.MatchedExtensions.Count > 0)
        {
            var extLines = string.Join("\n", ctx.MatchedExtensions.Select(m =>
                $"- **{m.Extension.Name}** (`{m.Extension.Kind}`, score {m.MatchScore}, {m.MatchedReason}): {m.Extension.Description}"));
            return new(
                $"I auto-picked these installed Plugin(s)/Skill(s) for your task:\n{extLines}\n\n" +
                "Their instructions are loaded and ready — connect a Cloud API key or local model in **Settings → AI Models & APIs** to execute full AI generation with them.",
                "happy", "extension_hint");
        }

        // 15. Warm, concise conversational fallback (instead of raw technical error dump)
        return ctx.Language switch
        {
            LanguageCode.Hindi => new(
                $"मैंने आपकी बात समझ ली{nameSuffix}! सामान्य बातचीत, याददाश्त, टास्क्स और लोकल टूल्स के लिए मैं अभी तैयार हूँ।\n\n" +
                "इस विषय पर गहरे और विस्तृत AI उत्तर के लिए **Brain settings** में **OpenRouter, Claude, Gemini, GPT** या लोकल मॉडल (a local model server) जोड़ दें।",
                "curious", "fallback"),
            LanguageCode.Hinglish => new(
                $"Maine aapki baat sun li{nameSuffix}! Basic conversation, memory, tasks aur local tools ke liye main abhi ready hoon.\n\n" +
                "Is topic par deep AI answer ke liye **Brain settings** mein **OpenRouter, Claude, Gemini, GPT** ya local model (a local model server) connect kar dein.",
                "curious", "fallback"),
            _ => new(
                $"I hear you{nameSuffix}! I'm running on my built-in conversational mind right now, so I can chat, remember things, manage your tasks, and run local tools.\n\n" +
                "For deep open-ended AI answers on this request, add an API key (**OpenRouter, Claude, Gemini, or GPT**) or start a local model in **Brain settings**.",
                "curious", "fallback")
        };
    }

    private static string? FindUserName(IReadOnlyList<MemoryItem> memories)
    {
        var hit = memories.FirstOrDefault(m =>
            m.Key.Equals("user_name", StringComparison.OrdinalIgnoreCase) ||
            m.Key.Equals("name", StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrWhiteSpace(hit?.Content) ? null : hit.Content.Trim();
    }

    private static string GetTimeOfDayGreeting(LanguageCode lang)
    {
        var hour = DateTime.Now.Hour;
        return lang switch
        {
            LanguageCode.Hindi => hour switch
            {
                < 12 => "सुप्रभात",
                < 17 => "नमस्कार",
                _ => "शुभ संध्या"
            },
            LanguageCode.Hinglish => hour switch
            {
                < 12 => "Good morning",
                < 17 => "Good afternoon",
                _ => "Good evening"
            },
            _ => hour switch
            {
                < 12 => "Good morning",
                < 17 => "Good afternoon",
                _ => "Good evening"
            }
        };
    }

    private static bool IntroOpensSentence(string raw, int matchIndex)
    {
        var prefix = raw[..matchIndex].Trim();
        if (prefix.Length == 0) return true;
        var last = prefix[^1];
        if (last is '.' or '!' or '?' or ',' or ';' or ':' or '।') return true;
        var cleanPrefix = MultiSpaceRegex().Replace(PunctuationRegex().Replace(prefix.ToLowerInvariant(), " ").Trim(), " ");
        return IsGreeting(cleanPrefix);
    }

    private static bool IsGreeting(string clean)
    {
        string[] greetings =
        [
            "hi", "hello", "hey", "hii", "hiii", "helo", "hola", "yo",
            "good morning", "good afternoon", "good evening", "gm",
            "namaste", "namaskar", "pranam", "ram ram", "salam", "hi vaani", "hello vaani", "hey vaani"
        ];
        return greetings.Any(g => clean == g || clean.StartsWith(g + " ", StringComparison.Ordinal));
    }

    private static bool IsHowAreYou(string clean)
    {
        string[] phrases =
        [
            "how are you", "how r u", "how are u", "hows it going", "how is it going",
            "how do you do", "whats up", "what is up", "wassup", "sup",
            "kaise ho", "kaisi ho", "kya haal", "kya hal", "sab theek", "aap kaise", "tum kaise", "तुम कैसी हो", "आप कैसी हैं", "कैसी हो", "कैसे हो"
        ];
        return phrases.Any(clean.Contains);
    }

    private static bool IsFarewell(string clean)
    {
        string[] phrases = ["bye", "goodbye", "good bye", "see you", "see ya", "good night", "gn", "take care", "alvida", "phir milenge", "chalta hoon"];
        return phrases.Any(p => clean == p || clean.StartsWith(p + " ", StringComparison.Ordinal));
    }

    private static bool IsThanks(string clean)
    {
        string[] phrases = ["thanks", "thank you", "thx", "ty", "shukriya", "dhanyawad", "dhanyavaad", "appreciated", "धन्यवाद", "शुक्रिया"];
        return phrases.Any(p => Regex.IsMatch(clean, $@"(?:^|\s){Regex.Escape(p)}(?:$|\s)"));
    }

    private static bool IsUserFeelingPositive(string clean)
    {
        string[] phrases = ["i am fine", "im fine", "i am good", "im good", "doing great", "doing well", "all good", "main theek", "sab badhiya", "badhiya hoon"];
        return phrases.Any(clean.Contains);
    }

    private static bool IsUserFeelingLow(string clean)
    {
        string[] phrases = ["i am tired", "im tired", "so tired", "stressed", "i am sad", "im sad", "bored", "not feeling well", "thak gaya", "thak gayi", "pareshan"];
        return phrases.Any(clean.Contains);
    }

    private static bool IsIdentityQuestion(string clean)
    {
        string[] phrases = ["who are you", "what is your name", "whats your name", "introduce yourself", "about yourself", "tum kaun", "aap kaun", "who made you", "who created you", "tumhara naam", "aapka naam"];
        return phrases.Any(clean.Contains);
    }

    private static bool IsCapabilitiesQuestion(string clean)
    {
        string[] phrases = ["what can you do", "how can you help", "your features", "your capabilities", "kya kar sakti", "kya kar sakte", "help me"];
        return clean == "help" || phrases.Any(clean.Contains);
    }

    private static bool IsTimeOrDateQuestion(string clean)
    {
        string[] phrases = ["what time", "current time", "whats the time", "what is the date", "todays date", "today date", "what day is", "kitne baje", "kya time", "aaj kya tarikh", "aaj kaun sa din"];
        return phrases.Any(clean.Contains);
    }

    private static bool IsSimpleAck(string clean)
    {
        string[] acks = ["ok", "okay", "okk", "cool", "nice", "great", "awesome", "super", "got it", "understood", "fine", "alright", "theek hai", "thik hai", "accha", "acha", "haan", "yes", "yup", "ji"];
        return acks.Contains(clean);
    }

    private static bool IsExplicitKnowledgeQuestion(string clean)
    {
        string[] prefixes = ["what is ", "explain ", "define ", "tell me about ", "how does ", "notes on "];
        return prefixes.Any(clean.StartsWith);
    }

    private static bool TryEvaluateSimpleMath(string raw, out string expression, out string formattedResult)
    {
        expression = string.Empty;
        formattedResult = string.Empty;

        var m = MathExprRegex().Match(raw);
        if (!m.Success) return false;

        var candidate = m.Groups["expr"].Value.Trim();
        if (!candidate.Any(c => c is '+' or '-' or '*' or '/')) return false;

        try
        {
            using var dt = new DataTable();
            var val = dt.Compute(candidate, null);
            if (val is null || val == DBNull.Value) return false;

            var num = Convert.ToDouble(val, CultureInfo.InvariantCulture);
            if (double.IsNaN(num) || double.IsInfinity(num)) return false;

            expression = candidate;
            formattedResult = Math.Abs(num - Math.Round(num)) < 1e-9
                ? Math.Round(num).ToString("0", CultureInfo.InvariantCulture)
                : num.ToString("0.####", CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            return false;
        }
    }

    [GeneratedRegex(@"[^\p{L}\p{N}\s]")]
    private static partial Regex PunctuationRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"(?i)\b(?:my name is|call me|you can call me|mera naam)\s+(?<name>[A-Za-z][A-Za-z\s'-]{1,28}?)(?:[\.\!\?,]|$)")]
    private static partial Regex NameIntroRegex();

    [GeneratedRegex(@"(?i)(?:^|(?:what\s+is|calculate|calc|solve|compute)\s+)(?<expr>[\d\.\s\(\)\+\-\*\/]{3,40})[\?\s]*$")]
    private static partial Regex MathExprRegex();
}
