// A4b: EarsReplies in English, Hinglish and Hindi. Ported from the earlier prototype tests/unit/voice-understand.test.mjs (controlReply assertions),
// extended to counts 0 / 1 / n, title clipping, Unclear and Confirm.
using VAANI.Brain.Ears;
using Xunit;

namespace VAANI.Tests.BrainEars;

public class A4bRepliesTests
{
    [Theory]
    [InlineData("hindi", EarsLanguage.Hindi)]
    [InlineData(" Hindi ", EarsLanguage.Hindi)]
    [InlineData("hinglish", EarsLanguage.Hinglish)]
    [InlineData("HINGLISH", EarsLanguage.Hinglish)]
    [InlineData("english", EarsLanguage.English)]
    [InlineData("tamil", EarsLanguage.English)]
    [InlineData("", EarsLanguage.English)]
    [InlineData(null, EarsLanguage.English)]
    public void ParseLanguage(string? s, EarsLanguage expected) => Assert.Equal(expected, EarsReplies.ParseLanguage(s));

    [Fact]
    public void StopAll_counts_zero_one_many_in_three_languages()
    {
        Assert.Equal("Nothing was running. I am listening.", EarsReplies.StopAll(EarsLanguage.English, 0));
        Assert.Equal("Done. I stopped 1 task.", EarsReplies.StopAll(EarsLanguage.English, 1));
        Assert.Equal("Done. I stopped 3 tasks.", EarsReplies.StopAll(EarsLanguage.English, 3));
        Assert.Equal("Abhi koi kaam nahi chal raha. Main sun rahi hoon.", EarsReplies.StopAll(EarsLanguage.Hinglish, 0));
        Assert.Equal("Ho gaya. 1 kaam rok diya.", EarsReplies.StopAll(EarsLanguage.Hinglish, 1));
        Assert.Contains("2 kaam", EarsReplies.StopAll(EarsLanguage.Hinglish, 2));
        Assert.Equal("Ho gaya. 2 kaam rok diye.", EarsReplies.StopAll(EarsLanguage.Hinglish, 2));
        Assert.Equal("अभी कोई काम नहीं चल रहा। मैं सुन रही हूँ।", EarsReplies.StopAll(EarsLanguage.Hindi, 0));
        Assert.Contains("कोई काम नहीं", EarsReplies.StopAll(EarsLanguage.Hindi, 0));
        Assert.Equal("हो गया। 1 काम रोक दिया।", EarsReplies.StopAll(EarsLanguage.Hindi, 1));
        Assert.Equal("हो गया। 5 काम रोक दिए।", EarsReplies.StopAll(EarsLanguage.Hindi, 5));
        Assert.Equal(EarsReplies.StopAll(EarsLanguage.English, 0), EarsReplies.StopAll(EarsLanguage.English, -2));
    }

    [Fact]
    public void CancelOne_names_the_task_and_clips_to_50()
    {
        Assert.Equal("Okay, I stopped \"top 5 news\".", EarsReplies.CancelOne(EarsLanguage.English, "top 5 news"));
        Assert.Equal("Theek hai, \"top 5 news\" rok diya.", EarsReplies.CancelOne(EarsLanguage.Hinglish, "top   5\nnews "));
        Assert.Equal("ठीक है, \"समाचार सारांश\" रोक दिया।", EarsReplies.CancelOne(EarsLanguage.Hindi, "समाचार सारांश"));
        var longTitle = new string('a', 80);
        Assert.Equal($"Okay, I stopped \"{new string('a', 50)}\".", EarsReplies.CancelOne(EarsLanguage.English, longTitle));
        foreach (var lang in Enum.GetValues<EarsLanguage>())
        {
            Assert.DoesNotContain(new string('a', 51), EarsReplies.CancelOne(lang, longTitle));
            Assert.DoesNotContain("\"\"", EarsReplies.CancelOne(lang, "  "));
        }
        // never cut inside a surrogate pair
        var emoji = new string('b', 49) + "\U0001F600tail";
        var clipped = EarsReplies.CancelOne(EarsLanguage.English, emoji);
        Assert.Contains(new string('b', 49) + "\"", clipped);
    }

    [Fact]
    public void StopSpeech_is_silent_in_every_language()
    {
        foreach (var lang in Enum.GetValues<EarsLanguage>()) Assert.Equal(string.Empty, EarsReplies.StopSpeech(lang));
    }

    [Fact]
    public void Unclear_asks_to_say_it_again_in_each_language()
    {
        Assert.Contains("say it again", EarsReplies.Unclear(EarsLanguage.English));
        Assert.Contains("phir se boliye", EarsReplies.Unclear(EarsLanguage.Hinglish));
        Assert.Contains("पाई", EarsReplies.Unclear(EarsLanguage.Hindi));       // female first person
        Assert.Contains("paayi", EarsReplies.Unclear(EarsLanguage.Hinglish));
        Assert.Contains("बोलिए", EarsReplies.Unclear(EarsLanguage.Hindi));
    }

    [Fact]
    public void Confirm_is_a_short_yes_no_question_in_each_language()
    {
        Assert.Equal("Should I stop all tasks?", EarsReplies.Confirm(EarsLanguage.English, EarsAct.StopAll, null));
        Assert.Equal("Saare kaam rok doon?", EarsReplies.Confirm(EarsLanguage.Hinglish, EarsAct.StopAll, null));
        Assert.Equal("क्या मैं सारे काम रोक दूँ?", EarsReplies.Confirm(EarsLanguage.Hindi, EarsAct.StopAll, null));
        Assert.Equal("Should I stop \"HR website\"?", EarsReplies.Confirm(EarsLanguage.English, EarsAct.CancelOne, "HR website"));
        Assert.Equal("\"HR website\" rok doon?", EarsReplies.Confirm(EarsLanguage.Hinglish, EarsAct.CancelOne, "HR website"));
        Assert.Equal("क्या मैं \"स्कूल वेबसाइट\" रोक दूँ?", EarsReplies.Confirm(EarsLanguage.Hindi, EarsAct.CancelOne, "स्कूल वेबसाइट"));
        Assert.Equal("Should I stop that task?", EarsReplies.Confirm(EarsLanguage.English, EarsAct.CancelOne, null));
        foreach (var lang in Enum.GetValues<EarsLanguage>())
            foreach (var act in EarsWire.AllActs)
            {
                var q = EarsReplies.Confirm(lang, act, "a task");
                Assert.False(string.IsNullOrWhiteSpace(q));
                Assert.EndsWith("?", q);
                Assert.True(q.Length <= 80, q);
                if (lang == EarsLanguage.Hindi) Assert.Contains(q, c => c >= 'ऀ' && c <= 'ॿ');
                else Assert.DoesNotContain(q, c => c >= 'ऀ' && c <= 'ॿ');
            }
        Assert.DoesNotContain(new string('x', 51), EarsReplies.Confirm(EarsLanguage.English, EarsAct.CancelOne, new string('x', 90)));
    }
}
