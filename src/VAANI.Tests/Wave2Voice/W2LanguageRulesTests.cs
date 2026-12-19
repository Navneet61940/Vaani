using VAANI.Core.Language;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests.Wave2Voice;

/// <summary>The degraded fallback (By = "rules"): every rule W1-W3, S1-S2 has positive AND negative tests in all three languages.</summary>
public class W2LanguageRulesTests
{
    private static bool Wakes(string text)
    {
        var r = LanguageUnderstandingService.RulesOnly(text);
        Assert.Equal("rules", r.By);
        Assert.Equal("rules", r.Packet.By);
        return LanguagePolicy.Decide(r.Packet, r.NameHit, LanguageCode.Auto, text).AddressedToVaani;
    }

    // ---- W1: greeting + name ----

    [Theory]
    [InlineData("hey vaani what is the time")]
    [InlineData("Hi Vaanee, lights on")]
    [InlineData("ok vanee set an alarm")]
    [InlineData("hello vaany")]
    [InlineData("namaste vaanie")]
    [InlineData("hey vaani ji, music chalao")]
    [InlineData("hey vaaniji suno")]
    [InlineData("हे वाणी आज का मौसम बताओ")]
    [InlineData("सुनो वाणी, गाना चलाओ")]
    [InlineData("अरे वाणि जी")]
    [InlineData("arre vaani mera status batao")]
    public void W1_GreetingPlusName_Wakes(string text) => Assert.True(Wakes(text), text);

    [Theory]
    // about Vaani, all three languages
    [InlineData("Vaani is a character in the Mahabharata")]
    [InlineData("वाणी महाभारत की पात्र है")]
    [InlineData("vaani mahabharat ki patra hai")]
    // questions about her
    [InlineData("who is vaani")]
    [InlineData("वाणी कौन थी")]
    [InlineData("vaani kaun thi")]
    // reported speech
    [InlineData("usne kaha vaani ko bulao")]
    [InlineData("उसने कहा वाणी को बुलाओ")]
    [InlineData("my sister said hey vaani is fun")]
    // name without a greeting / greeting without the name / near-miss names
    [InlineData("vaani what is the time")]
    [InlineData("hey what is the time")]
    [InlineData("hey country what is the time")]
    [InlineData("hi kanti")]
    [InlineData("हे शांति")]
    [InlineData("he vaani")]   // Roman "he" is an English pronoun, not a greeting
    public void W1_Negatives_DoNotWake(string text) => Assert.False(Wakes(text), text);

    // ---- W2: descriptive word right after the name ----

    [Theory]
    [InlineData("hey vaani is it raining")]          // documented fail-closed cost
    [InlineData("hi vaani's son was brave")]
    [InlineData("hey vaani ka beta kaun tha")]
    [InlineData("hey vaani ji ki kahani")]
    [InlineData("हे वाणी की कहानी सुनाओ")]
    [InlineData("hey vaani aur karna")]
    public void W2_DescriptiveNext_DoesNotWake(string text) => Assert.False(Wakes(text), text);

    [Theory]
    [InlineData("hey vaani kahani sunao")]
    [InlineData("हे वाणी कहानी सुनाओ")]
    [InlineData("hey vaani tell me a story")]
    public void W2_Positive_OrdinaryNextWord_Wakes(string text) => Assert.True(Wakes(text), text);

    // ---- W3: reported speech / about anywhere ----

    [Theory]
    [InlineData("hey vaani, usne kaha tha ki aaj chhutti hai")]
    [InlineData("hey vaani tell me about the mahabharata")]   // documented fail-closed cost of "about"
    [InlineData("हे वाणी, उसने बताया कि कल छुट्टी है")]
    [InlineData("hey vaani he told me to call")]
    public void W3_ReportedOrAboutAnywhere_DoesNotWake(string text) => Assert.False(Wakes(text), text);

    // ---- S1: switch requests ----

    [Theory]
    [InlineData("hindi mein bolo", LanguageSwitchRequest.Hindi)]
    [InlineData("हिंदी में बोलो", LanguageSwitchRequest.Hindi)]
    [InlineData("हिन्दी में बात करो", LanguageSwitchRequest.Hindi)]
    [InlineData("speak english", LanguageSwitchRequest.English)]
    [InlineData("please speak in english", LanguageSwitchRequest.English)]
    [InlineData("switch to english", LanguageSwitchRequest.English)]
    [InlineData("english mein baat karo", LanguageSwitchRequest.English)]
    [InlineData("angrezi mein bolo", LanguageSwitchRequest.English)]
    [InlineData("अंग्रेज़ी में बात करो", LanguageSwitchRequest.English)]
    [InlineData("अंग्रेजी में बोलो", LanguageSwitchRequest.English)]
    [InlineData("hinglish mein baat karo", LanguageSwitchRequest.Hinglish)]
    [InlineData("talk in hinglish", LanguageSwitchRequest.Hinglish)]
    [InlineData("english only please", LanguageSwitchRequest.English)]
    public void S1_SwitchRequest_Recognised(string text, LanguageSwitchRequest expected)
    {
        Assert.Equal(expected, LanguageRules.Read(text).SwitchRequest);
    }

    [Theory]
    [InlineData("I love hindi songs")]                       // language named, no request shape
    [InlineData("hindi film dekhi kal")]
    [InlineData("हिंदी फ़िल्म अच्छी थी")]
    [InlineData("english teacher aayi thi")]
    [InlineData("hindi mein bolo ya english mein")]          // two languages: ambiguous
    public void S1_NoRequestShape_IsNone(string text) => Assert.Equal(LanguageSwitchRequest.None, LanguageRules.Read(text).SwitchRequest);

    // ---- S2: blockers ----

    [Theory]
    [InlineData("hindi mein mat bolo")]                      // negation
    [InlineData("हिंदी में मत बोलो")]
    [InlineData("don't speak english")]
    [InlineData("english mein nahi bolna")]
    [InlineData("usne kaha hindi mein bolo")]                // reported speech
    [InlineData("उसने कहा हिंदी में बोलो")]
    [InlineData("my boss said speak in english")]
    [InlineData("iska hindi mein matlab batao")]             // translation / meaning
    [InlineData("translate this to hindi mein")]
    [InlineData("इसका हिंदी में मतलब बताओ")]
    [InlineData("can you speak english")]                    // question
    [InlineData("kya tum hindi mein bol sakti ho")]
    [InlineData("क्या तुम हिंदी में बोल सकती हो")]
    [InlineData("hindi mein bolo?")]
    public void S2_Blockers_NoSwitch(string text) => Assert.Equal(LanguageSwitchRequest.None, LanguageRules.Read(text).SwitchRequest);

    // ---- L1: language ----

    [Theory]
    [InlineData("what is the weather today", SpokenLanguage.English)]
    [InlineData("आज मौसम कैसा है", SpokenLanguage.Hindi)]
    [InlineData("aaj mausam kaisa hai bhai", SpokenLanguage.Hinglish)]
    public void L1_Language_FromDetector(string text, SpokenLanguage expected)
    {
        var p = LanguageRules.Read(text);
        Assert.Equal(expected, p.Language);
        Assert.Equal(LanguageRules.RulesConfidence, p.Confidence);
        Assert.Equal("rules", p.By);
    }

    [Fact]
    public void Detector_PublicApi_Unchanged()
    {
        Assert.Equal(LanguageCode.English, VaaniLanguageDetector.Detect(null));
        Assert.Equal("hinglish", VaaniLanguageDetector.ToDisplayCode(LanguageCode.Hinglish));
    }
}
