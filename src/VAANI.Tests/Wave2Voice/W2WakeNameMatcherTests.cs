using VAANI.Core.Language;
using Xunit;

namespace VAANI.Tests.Wave2Voice;

public class W2WakeNameMatcherTests
{
    [Theory]
    // Roman
    [InlineData("vaani")]
    [InlineData("VAANI")]
    [InlineData("Vani")]
    [InlineData("Vaanee")]
    [InlineData("vaanie")]
    [InlineData("vaanii")]
    [InlineData("vānī")]
    // Devanagari
    [InlineData("वाणी")]
    [InlineData("वानी")]
    [InlineData("वाणि")]
    [InlineData("वा‍णी")]   // zero-width joiner inside the word
    public void IsName_AcceptsSttVariantsInBothScripts(string word)
    {
        Assert.True(WakeNameMatcher.IsName(word), word);
    }

    [Theory]
    [InlineData("van")]
    [InlineData("vanya")]
    [InlineData("vanilla")]
    [InlineData("vanish")]
    [InlineData("vanity")]
    [InlineData("bani")]
    [InlineData("rani")]
    [InlineData("vaan")]
    [InlineData("वन")]
    [InlineData("वनिता")]
    [InlineData("बानी")]
    [InlineData("रानी")]
    [InlineData("")]
    public void IsName_RejectsNearMisses(string word)
    {
        Assert.False(WakeNameMatcher.IsName(word), word);
    }

    [Theory]
    [InlineData("hey vaani what time is it", 1)]
    [InlineData("hi vaanee", 1)]
    [InlineData("vaani ji ek baat batao", 0)]
    [InlineData("हे वाणी आज का मौसम बताओ", 1)]
    [InlineData("सुनो वाणी", 1)]
    [InlineData("ok vaanii, lights on", 1)]
    [InlineData("vaani's son", 0)]
    public void Find_ReportsTokenIndex(string text, int index)
    {
        var hit = WakeNameMatcher.Find(text);
        Assert.True(hit.Found);
        Assert.Equal(index, hit.TokenIndex);
    }

    [Fact]
    public void Find_GluedHonorific_IsFlagged()
    {
        var hit = WakeNameMatcher.Find("vaaniji suno");
        Assert.True(hit.Found);
        Assert.True(hit.HonorificGlued);
    }

    [Theory]
    [InlineData("I moved to a new country")]
    [InlineData("count the shanti kanti votes")]
    [InlineData("kuch nahi hua")]
    [InlineData("घर में शांति है")]
    [InlineData("")]
    [InlineData(null)]
    public void Find_NoName(string? text)
    {
        Assert.False(WakeNameMatcher.Find(text).Found);
    }

    [Fact]
    public void Tokenize_SplitsMixedScriptAndIsBounded()
    {
        var t = WakeNameMatcher.Tokenize("heyवाणी");
        Assert.Equal(2, t.Count);
        Assert.Equal(WakeNameScript.Roman, t[0].Script);
        Assert.Equal(WakeNameScript.Devanagari, t[1].Script);

        var huge = string.Concat(Enumerable.Repeat("ab ", 100_000)) + "vaani";
        Assert.False(WakeNameMatcher.Find(huge).Found);   // the name beyond MaxChars is not read
    }
}
