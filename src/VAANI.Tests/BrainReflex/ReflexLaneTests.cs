// Tests for VAANI.Brain.Reflex. Negative cases ported from SkillPack tests/unit/reflex-lane.test.mjs (socialReply / quickAck / SentenceStream).
using VAANI.Brain.Reflex;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests.BrainReflex;

internal sealed class FixedTime : TimeProvider
{
    private readonly DateTimeOffset _now;
    public FixedTime(DateTimeOffset now) { _now = now; }
    public override DateTimeOffset GetUtcNow() => _now.ToUniversalTime();
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

public sealed class SocialReflexTests
{
    private static readonly SocialReflex Social = new(new FixedTime(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero)));

    public static IEnumerable<object[]> Positives() => new[]
    {
        new object[] { "How are you?", ReflexKind.HowAreYou, LanguageCode.English },
        new object[] { "how are you today", ReflexKind.HowAreYou, LanguageCode.English },
        new object[] { "Hey Vaani, how are you", ReflexKind.HowAreYou, LanguageCode.English },
        new object[] { "hello there how are you doing", ReflexKind.HowAreYou, LanguageCode.English },
        new object[] { "thank you so much", ReflexKind.Thanks, LanguageCode.English },
        new object[] { "ok thanks a lot", ReflexKind.Thanks, LanguageCode.English },
        new object[] { "Good morning!", ReflexKind.GoodMorning, LanguageCode.English },
        new object[] { "good night", ReflexKind.GoodNight, LanguageCode.English },
        new object[] { "who are you", ReflexKind.WhoAreYou, LanguageCode.English },
        new object[] { "what is your name?", ReflexKind.WhoAreYou, LanguageCode.English },
        new object[] { "bye", ReflexKind.Goodbye, LanguageCode.English },
        new object[] { "kaise ho", ReflexKind.HowAreYou, LanguageCode.Hinglish },
        new object[] { "aap kaise hain?", ReflexKind.HowAreYou, LanguageCode.Hinglish },
        new object[] { "hello kya haal chaal hai", ReflexKind.HowAreYou, LanguageCode.Hinglish },
        new object[] { "shukriya", ReflexKind.Thanks, LanguageCode.Hinglish },
        new object[] { "theek hai dhanyavad", ReflexKind.Thanks, LanguageCode.Hinglish },
        new object[] { "namaste", ReflexKind.Hello, LanguageCode.Hinglish },
        new object[] { "tumhara naam kya hai", ReflexKind.WhoAreYou, LanguageCode.Hinglish },
        new object[] { "aap kaun hain", ReflexKind.WhoAreYou, LanguageCode.Hinglish },
        new object[] { "alvida", ReflexKind.Goodbye, LanguageCode.Hinglish },
        new object[] { "कैसे हो", ReflexKind.HowAreYou, LanguageCode.Hindi },
        new object[] { "आप कैसे हैं?", ReflexKind.HowAreYou, LanguageCode.Hindi },
        new object[] { "नमस्ते कैसे हो", ReflexKind.HowAreYou, LanguageCode.Hindi },
        new object[] { "धन्यवाद", ReflexKind.Thanks, LanguageCode.Hindi },
        new object[] { "बहुत शुक्रिया।", ReflexKind.Thanks, LanguageCode.Hindi },
        new object[] { "नमस्ते", ReflexKind.Hello, LanguageCode.Hindi },
        new object[] { "तुम कौन हो", ReflexKind.WhoAreYou, LanguageCode.Hindi },
        new object[] { "आपका नाम क्या है?", ReflexKind.WhoAreYou, LanguageCode.Hindi },
        new object[] { "अलविदा", ReflexKind.Goodbye, LanguageCode.Hindi },
        new object[] { "शुभ रात्रि", ReflexKind.GoodNight, LanguageCode.Hindi },
    };

    [Theory]
    [MemberData(nameof(Positives))]
    public void WholeSocialUtteranceIsAnsweredInTheUsersLanguage(string said, ReflexKind kind, LanguageCode lang)
    {
        var r = Social.TryReply(said);
        Assert.True(r.Matched, said);
        Assert.Equal(kind, r.Kind);
        Assert.Equal(lang, r.Language);
        Assert.Equal("rules", r.By);
        Assert.True(r.Reply.Length > 8);
        if (lang == LanguageCode.Hindi) Assert.Matches("[ऀ-ॿ]", r.Reply);
        else Assert.DoesNotMatch("[ऀ-ॿ]", r.Reply);
    }

    public static IEnumerable<object[]> Negatives() => new[]
    {
        // ported from SkillPack reflex-lane.test.mjs
        "how are you going to build the portal", "how are you going to build it", "how are the servers doing", "thanks, now open chrome",
        "good morning, what is on my calendar", "hello, create a student portal", "who are you working with on the report",
        "what is your name in the config file", "who is the prime minister", "how is the weather",
        "bye bye the old database, delete it", "what time is it", "tell me a joke", "", "   ", new string('x', 80),
        // new: reported speech, mixed turns, thanks with a task, Hinglish and Hindi
        "thanks for nothing but fix the bug", "he said hello to me", "she asked how are you yesterday", "mera naam Ravi hai aur hello",
        "hello main Ravi hoon", "aap kaise ho gaye", "kaise banaoge ye app", "shukriya ab chrome kholo", "dhanyavad lekin ye kaam abhi karo",
        "tum kaun ho jo mujhe order do", "alvida purana database delete kar do",
        "कैसे बनाओगे यह ऐप", "धन्यवाद अब क्रोम खोलो", "नमस्ते मेरा नाम रवि है", "तुम कौन होते हो ये फ़ाइल हटाने वाले", "उसने कहा नमस्ते", "अलविदा पुराना डेटाबेस मिटा दो",
        "good morning to you too my friend how was your weekend",
    }.Select(s => new object[] { s });

    [Theory]
    [MemberData(nameof(Negatives))]
    public void AnythingElseIsNeverAnsweredByTheReflex(string said)
    {
        Assert.False(Social.TryReply(said).Matched, said);
        Assert.False(Social.TryReply(said, LanguageCode.Hinglish).Matched, said);
    }

    [Fact]
    public void WhoAreYouSaysVaaniAiCompanionAndNeverHuman_InAllThreeLanguages()
    {
        var en = Social.TryReply("who are you").Reply;
        Assert.Contains("Vaani", en); Assert.Contains("AI companion", en); Assert.Contains("Vaani", en); Assert.Contains("not a human", en);
        var hg = Social.TryReply("tum kaun ho").Reply;
        Assert.Contains("Vaani", hg); Assert.Contains("AI", hg); Assert.Contains("Vaani", hg); Assert.Contains("insaan nahin", hg);
        var hi = Social.TryReply("तुम कौन हो").Reply;
        Assert.Contains("वाणी", hi); Assert.Contains("एआई", hi); Assert.Contains("मौरवी टेक्नोलॉजी", hi); Assert.Contains("इंसान नहीं", hi);
    }

    [Fact]
    public void GenericHelloFollowsTheSessionLanguageHint_AndEnglishHelloUsesTheInjectedClock()
    {
        Assert.Equal("Hello. Good morning. How can I help?", Social.TryReply("hello").Reply);
        var evening = new SocialReflex(new FixedTime(new DateTimeOffset(2026, 12, 12, 19, 0, 0, TimeSpan.Zero)));
        Assert.Equal("Hello. Good evening. How can I help?", evening.TryReply("hi").Reply);
        Assert.Equal(LanguageCode.Hinglish, Social.TryReply("hello", LanguageCode.Hinglish).Language);
        Assert.Equal(LanguageCode.Hindi, Social.TryReply("hello", LanguageCode.Hindi).Language);
        Assert.Equal(LanguageCode.English, Social.TryReply("hello", LanguageCode.Auto).Language);
    }

    [Fact]
    public void NoMatchIsTypedAndHonest()
    {
        var r = Social.TryReply("build me a website");
        Assert.False(r.Matched); Assert.Equal(string.Empty, r.Reply); Assert.Equal(ReflexKind.None, r.Kind);
    }
}

public sealed class ClockReflexTests
{
    // Saturday 12 December 2026, 15:45
    private static readonly ClockReflex Clock = new(new FixedTime(new DateTimeOffset(2026, 12, 12, 15, 45, 0, TimeSpan.Zero)));

    [Theory]
    [InlineData("what time is it?", LanguageCode.English, "It is 3:45 PM.")]
    [InlineData("What is the time", LanguageCode.English, "It is 3:45 PM.")]
    [InlineData("abhi kitne baje hain", LanguageCode.Hinglish, "Abhi dopahar ke 3:45 baje hain.")]
    [InlineData("time kya hai", LanguageCode.Hinglish, "Abhi dopahar ke 3:45 baje hain.")]
    [InlineData("अभी कितने बजे हैं?", LanguageCode.Hindi, "अभी दोपहर के 3:45 बजे हैं।")]
    [InlineData("समय क्या है", LanguageCode.Hindi, "अभी दोपहर के 3:45 बजे हैं।")]
    public void TimeQuestions_AreAnsweredFromTheInjectedClock(string said, LanguageCode lang, string reply)
    {
        var r = Clock.TryAnswer(said);
        Assert.True(r.Matched); Assert.Equal(ReflexKind.Time, r.Kind); Assert.Equal(lang, r.Language); Assert.Equal("rules", r.By); Assert.Equal(reply, r.Reply);
    }

    [Theory]
    [InlineData("what is the date today", LanguageCode.English, "Today is Saturday, 12 December 2026.")]
    [InlineData("aaj kya date hai", LanguageCode.Hinglish, "Aaj 12 December 2026 hai, Shanivaar.")]
    [InlineData("आज की तारीख क्या है?", LanguageCode.Hindi, "आज 12 दिसंबर 2026 है, शनिवार।")]
    public void DateQuestions(string said, LanguageCode lang, string reply)
    {
        var r = Clock.TryAnswer(said);
        Assert.True(r.Matched); Assert.Equal(ReflexKind.Date, r.Kind); Assert.Equal(lang, r.Language); Assert.Equal(reply, r.Reply);
    }

    [Theory]
    [InlineData("what day is it today", LanguageCode.English, "Today is Saturday.")]
    [InlineData("aaj kaun sa din hai", LanguageCode.Hinglish, "Aaj Shanivaar hai.")]
    [InlineData("आज कौन सा दिन है", LanguageCode.Hindi, "आज शनिवार है।")]
    public void DayQuestions(string said, LanguageCode lang, string reply)
    {
        var r = Clock.TryAnswer(said);
        Assert.True(r.Matched); Assert.Equal(ReflexKind.Day, r.Kind); Assert.Equal(lang, r.Language); Assert.Equal(reply, r.Reply);
    }

    [Fact]
    public void MorningAndMidnightUseTwelveHourClock()
    {
        var c = new ClockReflex(new FixedTime(new DateTimeOffset(2026, 12, 12, 0, 5, 0, TimeSpan.Zero)));
        Assert.Equal("It is 12:05 AM.", c.TryAnswer("what time is it").Reply);
        Assert.Equal("Abhi raat ke 12:05 baje hain.", c.TryAnswer("time kya hai").Reply);
    }

    [Theory]
    [InlineData("what time is the meeting")]
    [InlineData("what time is it in Tokyo")]
    [InlineData("what time does the shop open and also open chrome")]
    [InlineData("set a timer for what time is it")]
    [InlineData("he asked what time is it")]
    [InlineData("meeting ka time kya hai kal")]
    [InlineData("kal kitne baje meeting hai")]
    [InlineData("aaj ki date par mail bhejo")]
    [InlineData("समय क्या है और फिर क्रोम खोलो")]
    [InlineData("मीटिंग का समय क्या है")]
    [InlineData("आज की तारीख में रिपोर्ट बनाओ")]
    [InlineData("what is the date of the Mughal empire")]
    [InlineData("how are you")]
    [InlineData("")]
    public void NotAWholeClockQuestion_IsNeverAnsweredByTheReflex(string said)
        => Assert.False(Clock.TryAnswer(said).Matched, said);
}

public sealed class ReflexLaneFacadeTests
{
    private readonly ReflexLane _lane = new(new FixedTime(new DateTimeOffset(2026, 12, 12, 15, 45, 0, TimeSpan.Zero)));

    [Fact]
    public void SocialThenClockThenNothing()
    {
        Assert.Equal(ReflexKind.HowAreYou, _lane.Try("how are you").Kind);
        Assert.Equal(ReflexKind.Time, _lane.Try("time kya hai").Kind);
        Assert.Equal(ReflexKind.Date, _lane.Try("आज की तारीख क्या है").Kind);
        Assert.False(_lane.Try("how are you going to build it").Matched);
        Assert.False(_lane.Try("write a poem about rain").Matched);
    }
}

public sealed class QuickAckTests
{
    private readonly QuickAckProvider _ack = new();

    [Fact]
    public void ThinkLineIsInTheUsersLanguage()
    {
        Assert.Equal("One moment.", _ack.Get(LanguageCode.English));
        Assert.Equal("Ek minute.", _ack.Get(LanguageCode.Hinglish));
        Assert.Equal("एक मिनट।", _ack.Get(LanguageCode.Hindi));
        Assert.Equal("One moment.", _ack.Get(LanguageCode.Auto));
    }

    [Fact]
    public void OtherKinds_AreShortAndNeverClaimAResult()
    {
        Assert.Equal("Let me check.", _ack.Get(LanguageCode.English, AckKind.Web));
        Assert.Equal("On it.", _ack.Get(LanguageCode.English, AckKind.Build));
        Assert.Equal("अभी देखती हूँ।", _ack.Get(LanguageCode.Hindi, AckKind.Web));
        Assert.Equal("Abhi banati hoon.", _ack.Get(LanguageCode.Hinglish, AckKind.Build));
        Assert.Equal(12, QuickAckProvider.AllPhrases.Count);
        foreach (var p in QuickAckProvider.AllPhrases)
        {
            Assert.True(p.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 4, p);
            Assert.DoesNotMatch("(?i)done|finished|ho gaya|हो गया|\\b(sir|bro|bhai|boss)\\b", p);
        }
        Assert.Equal(2500, QuickAckProvider.QuickAckMs);
    }
}

public sealed class SentenceStreamTests
{
    private static List<string> Run(params string[] tokens)
    {
        var s = new SentenceStream(); var got = new List<string>();
        foreach (var t in tokens) got.AddRange(s.Feed(t));
        got.AddRange(s.End());
        return got;
    }

    [Fact]
    public void SentencesComeOutWhenComplete_ThinkingNeverDoes_DecimalsAndAbbreviationsStayWhole()
    {
        var s = new SentenceStream(); var got = new List<string>(); var at = new List<int>();
        var tokens = new[] { "<think>", "The user asks", " about Tokyo.", "</think>", "The capital", " of Japan", " is Tokyo.", " It has", " about 14 million people", " (e.g.", " the 23 wards).", " Pi is 3.", "14 roughly.", " Dr.", " Rao agrees!", " Done" };
        for (var i = 0; i < tokens.Length; i++) foreach (var x in s.Feed(tokens[i])) { got.Add(x); at.Add(i); }
        got.AddRange(s.End());
        Assert.Equal(new[] { "The capital of Japan is Tokyo.", "It has about 14 million people (e.g. the 23 wards).", "Pi is 3.14 roughly.", "Dr. Rao agrees!", "Done" }, got);
        Assert.Equal(7, at[0]);
        Assert.Equal(5, s.Count);
    }

    [Fact]
    public void HindiDandaEndsASentence()
        => Assert.Equal(new[] { "जापान की राजधानी टोक्यो है।", "वहाँ बहुत लोग रहते हैं।" }, Run("जापान की राजधानी टोक्यो है। ", "वहाँ बहुत लोग रहते हैं। "));

    [Fact]
    public void HinglishAndQuestionAndExclamation()
        => Assert.Equal(new[] { "Aaj mausam bahut accha hai!", "Kya aap bahar chalna chahenge?", "Main taiyaar hoon." },
            Run("Aaj mausam bahut ", "accha hai! ", "Kya aap bahar chalna ", "chahenge? Main taiyaar", " hoon."));

    [Fact]
    public void DecimalIsNotSplit_ShortYesJoinsTheNextSentence()
    {
        Assert.Equal(new[] { "Version 3.5 is out now." }, Run("Version 3.5 is out", " now."));
        Assert.Equal(new[] { "Yes. Tokyo is the capital." }, Run("Yes. ", "Tokyo is the capital. "));
    }

    [Fact]
    public void AnAnswerCutOffInsideThinkingGivesNothing()
    {
        var c = new SentenceStream();
        Assert.Empty(c.Feed("<think>still thinking about"));
        Assert.Empty(c.End());
    }

    [Fact]
    public void EmptyAndNullPiecesAreIgnored()
    {
        var s = new SentenceStream();
        Assert.Empty(s.Feed(null)); Assert.Empty(s.Feed(string.Empty)); Assert.Empty(s.End()); Assert.Equal(0, s.Count);
    }
}
