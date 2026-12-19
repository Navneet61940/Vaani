// Owner rule 2026-12-13: Vaani (a woman) ALWAYS speaks of herself in the feminine first person in Hindi and Hinglish. FeminineVoiceGuard repairs
// only first-person masculine forms whose subject is Vaani; quoted speech, other people, the person addressed, code, URLs, file names and English stay.
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;
using VAANI.Diagnostics;
using VAANI.Tests.Diagnostics;
using VAANI.Tests.Eval;
using Xunit;

namespace VAANI.Tests.BrainConversation;

public sealed class FeminineVoiceGuardTests
{
    public static TheoryData<string, string> Fixes => new()
    {
        // Hinglish (Roman)
        { "Main kal tak kar dunga.", "Main kal tak kar dungi." },
        { "Theek hai, main abhi karunga.", "Theek hai, main abhi karungi." },
        { "Main aapko bataunga.", "Main aapko bataungi." },
        { "Main soch raha hoon.", "Main soch rahi hoon." },
        { "Haan, main kar sakta hoon.", "Haan, main kar sakti hoon." },
        { "Main samajh gaya.", "Main samajh gayi." },
        { "Main aapki madad karna chahta hoon.", "Main aapki madad karna chahti hoon." },
        { "Main roz yeh kaam karta hoon.", "Main roz yeh kaam karti hoon." },
        { "Main sach bolta hoon.", "Main sach bolti hoon." },
        { "Main thak gaya tha.", "Main thak gayi thi." },
        { "Main soch raha tha ki aap kya chahenge.", "Main soch rahi thi ki aap kya chahenge." },
        { "Abhi check kar raha hoon.", "Abhi check kar rahi hoon." },
        { "Ek minute, dekh raha hoon.", "Ek minute, dekh rahi hoon." },
        { "Kal subah yaad dila dunga.", "Kal subah yaad dila dungi." },
        { "Main yahin rahunga.", "Main yahin rahungi." },
        { "Main file bhej dunga aur aapko bata dunga.", "Main file bhej dungi aur aapko bata dungi." },
        { "Main jaanta hoon.", "Main jaanti hoon." },
        { "Main aa gaya hoon.", "Main aa gayi hoon." },
        { "Main aapke liye kar sakta hoon.", "Main aapke liye kar sakti hoon." },
        { "Mai kar raha hu.", "Mai kar rahi hu." },
        { "MAIN KARUNGA", "MAIN KARUNGI" },
        { "Karunga.", "Karungi." },
        { "Main bhool gaya tha, sorry.", "Main bhool gayi thi, sorry." },
        { "Main aapki baat samajh sakta hoon aur madad karunga.", "Main aapki baat samajh sakti hoon aur madad karungi." },
        { "Main ab tayyar hoon, shuru karoonga.", "Main ab tayyar hoon, shuru karoongi." },
        { "Okay, main check karke bata dunga.", "Okay, main check karke bata dungi." },
        { "Main kar dunga. Rahul bola: \"main kar dunga\".", "Main kar dungi. Rahul bola: \"main kar dunga\"." },
        { "Aapka note save ho gaya. Main aapko kal yaad dilaunga.", "Aapka note save ho gaya. Main aapko kal yaad dilaungi." },
        { "Main pura report padh raha hoon, thoda ruko.", "Main pura report padh rahi hoon, thoda ruko." },
        { "Sorry, main nahi jaanta tha.", "Sorry, main nahi jaanti thi." },
        { "Main aapka intezaar kar raha tha.", "Main aapka intezaar kar rahi thi." },
        { "Haan ji, main sun raha hoon.", "Haan ji, main sun rahi hoon." },
        // Hindi (Devanagari)
        { "मैं कल तक कर दूँगा।", "मैं कल तक कर दूँगी।" },
        { "मैं आपकी मदद कर सकता हूँ।", "मैं आपकी मदद कर सकती हूँ।" },
        { "मैं सोच रहा हूँ।", "मैं सोच रही हूँ।" },
        { "मैं समझ गया।", "मैं समझ गई।" },
        { "मैं थक गया था।", "मैं थक गई थी।" },
        { "अभी देख रहा हूँ।", "अभी देख रही हूँ।" },
        { "मैं आपको बताऊँगा।", "मैं आपको बताऊँगी।" },
        { "मैं यह काम रोज़ करता हूँ।", "मैं यह काम रोज़ करती हूँ।" },
        { "मैं जानता हूँ।", "मैं जानती हूँ।" },
        { "मैं करूंगा।", "मैं करूंगी।" },
        { "मैं आपकी बात समझता हूँ।", "मैं आपकी बात समझती हूँ।" },
        { "मैं वहाँ जाऊँगा और फ़ाइल भेज दूँगा।", "मैं वहाँ जाऊँगी और फ़ाइल भेज दूँगी।" },
        { "ठीक है, मैं अभी कर रहा हूँ।", "ठीक है, मैं अभी कर रही हूँ।" },
        { "मैं आपका इंतज़ार कर रहा था।", "मैं आपका इंतज़ार कर रही थी।" },
        { "मैं नहीं जानता।", "मैं नहीं जानती।" },
        { "मैं आ गया हूँ।", "मैं आ गई हूँ।" },
    };

    public static TheoryData<string> Unchanged => new()
    {
        // other people, the person addressed, plural, already feminine, neutral ergative
        "Woh kal karega.",
        "Aap kar sakte hain.",
        "Mera bhai gaya.",
        "Rahul aa raha hai.",
        "Aap thak gaye honge.",
        "Tu kya kar raha hai?",
        "Kya aap kal aayenge?",
        "Bhai, tum kab aaoge?",
        "Sir, aap kaise hain? Aap thake hue lag rahe hain.",
        "Mujhe lagta hai woh aa raha hai.",
        "Mera dost bolta hai ki woh kal aayega.",
        "Woh soch raha tha.",
        "Main aur Rahul kal jayenge.",
        "Main aapki madad kar sakti hoon.",
        "Main kar dungi.",
        "Main samajh gayi.",
        "Maine kar diya.",
        "Aap bata sakte hain ki file kahan hai?",
        "मैंने कर दिया।",
        "वह कल आएगा।",
        "आप कर सकते हैं।",
        "मेरा भाई गया।",
        "मैं आपकी मदद कर सकती हूँ।",
        "क्या आप थक गए हैं?",
        // a verb stem before a feminine helper, and a second clause about something else (found by the repo scan)
        "Main ise cancel nahi kar sakti - aisa koi chalu kaam nahi dikh raha.",
        "Main pata nahi laga paayi ki kisi dimaag ne jawab kyun nahi diya.",
        "मैं पता नहीं लगा पाई कि किसी दिमाग़ ने जवाब क्यों नहीं दिया।",
        "Main kaam kar rahi thi, aur model jawab nahi de raha tha.",
        "Main pata karke batati hoon.",
        // quoted speech and reported speech (unsure: left as it is)
        "Usne kaha, \"main kar dunga.\"",
        "Rahul ne kaha ki main kal aaunga.",
        "Mera bhai bola ki main thak gaya hoon.",
        "Papa ne bola tha ki main ghar jaunga.",
        "He said: main kar dunga",
        "उसने कहा कि मैं कल आऊँगा।",
        "“मैं कर दूँगा” उसने लिखा।",
        // code, URLs, file names, English
        "```\nmain karunga\n```",
        "See https://example.com/main/karunga for details.",
        "`karunga` is a Hindi verb.",
        "Open D:\\Projects\\main\\karunga.txt now.",
        "Open main.py and run it.",
        "The main problem was solved.",
        "Main menu kholiye.",
        "Main road pe jaam laga hai.",
        "Hello, how are you?",
    };

    public static TheoryData<string> English => new()
    {
        "I will do it tomorrow.", "The main gate is closed.", "Visit the Lunga river.", "I am thinking about it.", "Bunga is a name.",
        "He was tired and I was too.", "Main points: speed, safety.", "I'm going home.", "Done, your note is saved.",
    };

    [Theory, MemberData(nameof(Fixes))]
    public void A_masculine_first_person_form_of_Vaani_is_made_feminine(string input, string expected)
    {
        var r = FeminineVoiceGuard.Apply(input);
        Assert.Equal(expected, r.Text);
        Assert.True(r.Fixed > 0);
    }

    [Theory, MemberData(nameof(Fixes))]
    public void The_guard_is_idempotent(string input, string expected)
    {
        _ = input;
        var again = FeminineVoiceGuard.Apply(expected);
        Assert.Equal(expected, again.Text);
        Assert.Equal(0, again.Fixed);
    }

    [Theory, MemberData(nameof(Unchanged))]
    public void Text_about_others_quotes_code_and_unsure_sentences_is_never_changed(string input)
    {
        var r = FeminineVoiceGuard.Apply(input);
        Assert.Equal(input, r.Text);
        Assert.Equal(0, r.Fixed);
    }

    [Theory, MemberData(nameof(English))]
    public void English_is_never_altered(string input) => Assert.Equal(input, FeminineVoiceGuard.Apply(input).Text);

    [Fact]
    public void An_unsure_sentence_is_counted_and_logged_without_its_text()
    {
        var log = new RecordingLog();
        string outText;
        using (VaaniLog.Capture(log))
            outText = FeminineVoiceGuard.ApplyAndLog("Rahul ne kaha ki main kal aaunga. Main kal aapko bataunga.");
        Assert.Equal("Rahul ne kaha ki main kal aaunga. Main kal aapko bataungi.", outText);
        var unsure = Assert.Single(log.Named("voice.gender_unsure"));
        Assert.Equal(1, unsure.Fields!["count"]!.GetValue<int>());
        var fixedLine = Assert.Single(log.Named("voice.gender_fixed"));
        Assert.Equal(1, fixedLine.Fields!["count"]!.GetValue<int>());
        foreach (var e in log.Entries) Assert.DoesNotContain("bataung", e.Fields?.ToJsonString() ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Nothing_to_fix_logs_nothing_and_null_or_empty_is_safe()
    {
        var log = new RecordingLog();
        using (VaaniLog.Capture(log))
        {
            Assert.Equal("Main kar dungi.", FeminineVoiceGuard.ApplyAndLog("Main kar dungi."));
            Assert.Equal("", FeminineVoiceGuard.ApplyAndLog(null));
            Assert.Equal("", FeminineVoiceGuard.ApplyAndLog(""));
        }
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task The_planner_repairs_the_model_reply_before_anyone_shows_or_speaks_it()
    {
        var planner = new ModelConversationPlanner(Kit.Model(Kit.Reply("hinglish", "Haan, main aapki madad kar sakta hoon. Main abhi check karunga.")));
        var r = await planner.PlanAsync("meri madad karo", Kit.Ctx(VAANI.Core.Models.LanguageCode.Hinglish), CancellationToken.None);
        Assert.Equal("Haan, main aapki madad kar sakti hoon. Main abhi check karungi.", r.Plan!.ReplyText);
    }

    [Fact]
    public void The_prompt_has_the_strict_rule_and_at_least_25_pairs_and_says_it_applies_to_the_voice()
    {
        var s = ConversationPrompt.System;
        Assert.Contains("Gender (STRICT)", s);
        Assert.Contains("spoken aloud by your voice", s);
        var pairs = ConversationPrompt.FemaleFirstPersonPairs;
        Assert.True(pairs.Count >= 25, "pairs: " + pairs.Count);
        foreach (var (m, f) in pairs) Assert.Contains(m + " -> " + f, s);
        Assert.Contains(pairs, p => p.Feminine.Any(c => c >= '\u0900' && c <= '\u097F'));
        Assert.Contains(pairs, p => p.Feminine.All(c => c < 128));
        // every pair the prompt teaches is also what the guard does
        foreach (var (m, f) in pairs)
        {
            var subject = m.StartsWith("main ", StringComparison.Ordinal) || m.StartsWith("मैं ", StringComparison.Ordinal) ? "" : m.Any(c => c >= '\u0900') ? "मैं " : "Main ";
            var fixedText = FeminineVoiceGuard.Apply(subject + m + (m.Any(c => c >= '\u0900') ? "।" : ".")).Text;
            var expected = subject + f + (f.Any(c => c >= '\u0900') ? "।" : ".");
            Assert.True(string.Equals(expected, fixedText, StringComparison.Ordinal), $"{m} -> {fixedText} (expected {expected})");
        }
    }

    // ---- the fixed lines in the repo: no Vaani first-person line may use a masculine form ----

    private static readonly Regex Literal = new("\"((?:[^\"\\\\\\r\\n]|\\\\.)*)\"", RegexOptions.CultureInvariant);

    [Fact]
    public void No_fixed_Vaani_line_in_the_repo_uses_a_masculine_first_person_form()
    {
        var root = Path.Combine(EvalKit.RepoRoot(), "src");
        var files = new List<string>
        {
            Path.Combine(root, "VAANI.Brain", "Conversation", "ConversationReplies.cs"),
            Path.Combine(root, "VAANI.Brain", "Ears", "RepliesEars.cs"),
            Path.Combine(root, "VAANI.Wiring", "Actions", "ExecutorText.cs"),
            Path.Combine(root, "VAANI.Shell", "ViewModels", "RuntimeText.cs"),
        };
        files.AddRange(Directory.GetFiles(Path.Combine(root, "VAANI.Shell", "Theme"), "UiText*.cs"));
        var bad = new List<string>();
        var scanned = 0;
        foreach (var f in files)
        {
            Assert.True(File.Exists(f), f);
            foreach (Match m in Literal.Matches(File.ReadAllText(f)))
            {
                var text = Regex.Unescape(m.Groups[1].Value);
                scanned++;
                if (FeminineVoiceGuard.CountMasculineFirstPerson(text) > 0) bad.Add(Path.GetFileName(f) + ": " + text);
            }
        }
        Assert.True(scanned > 500, "scanned " + scanned);
        Assert.True(bad.Count == 0, "masculine first-person lines:\n" + string.Join("\n", bad));
    }

    [Fact]
    public void The_scan_would_catch_a_masculine_line()
    {
        Assert.True(FeminineVoiceGuard.CountMasculineFirstPerson("Main yeh kar sakta hoon.") > 0);
        Assert.True(FeminineVoiceGuard.CountMasculineFirstPerson("मैं अभी बताऊँगा।") > 0);
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson("Main yeh kar sakti hoon."));
    }
}
