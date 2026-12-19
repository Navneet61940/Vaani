// A4b: the degraded-mode fallback (RuleControl). Ported from the earlier prototype tests/unit/voice-understand.test.mjs
// ("degraded mode is closed, labelled by:rules, and never fires on reported speech or questions"), extended to all three languages and
// to the negation bug fix. Every positive rule has negative cases.
using VAANI.Brain.Ears;
using Xunit;

namespace VAANI.Tests.BrainEars;

public class A4bRuleControlTests
{
    [Theory]
    [InlineData("stop all tasks")]
    [InlineData("cancel everything")]
    [InlineData("Stop all the tasks!")]
    [InlineData("no, stop everything")]
    [InlineData("sab kaam band karo")]
    [InlineData("saare task rok do")]
    [InlineData("sab kaam band karo na")]
    [InlineData("सब काम बंद करो")]
    [InlineData("सब रोक दो")]
    [InlineData("सब रोक दो।")]
    public void Plain_stop_everything_orders_match_in_all_three_languages(string s)
    {
        var p = RuleControl.TryMatch(s);
        Assert.NotNull(p);
        Assert.Equal(EarsAct.StopAll, p!.Act);
        Assert.Equal(EarsAddressed.Yes, p.Addressed);
        Assert.Null(p.Target);
        Assert.Equal(0.75, p.Confidence);
        Assert.Equal("plain stop-everything order (fallback)", p.Reason);
        Assert.Equal("rules", p.By);
    }

    [Theory]
    // reported speech
    [InlineData("I told him to stop all tasks")]
    [InlineData("he said cancel everything")]
    [InlineData("maine usko bola sab kaam band karo")]
    [InlineData("usne kaha sab kaam band karo")]
    [InlineData("मैंने उसे कहा सब काम बंद करो")]
    [InlineData("उसने बोला सब रोक दो")]
    // questions about the command
    [InlineData("what does stop all tasks mean")]
    [InlineData("stop all tasks means")]
    [InlineData("stop all tasks kya hota hai")]
    [InlineData("sab kaam band kyon karna hai")]
    [InlineData("सब रोक दो का मतलब क्या है")]
    [InlineData("सब काम क्यों बंद करें")]
    // negation (bug fix vs the prototype: these fired stop_all there)
    [InlineData("don't stop all tasks")]
    [InlineData("do not stop all tasks")]
    [InlineData("never cancel everything")]
    [InlineData("sab kaam band mat karo")]
    [InlineData("sab kaam band nahi karna")]
    [InlineData("सब काम बंद मत करो")]
    [InlineData("सब काम बंद नहीं करना")]
    // too long (> 7 words)
    [InlineData("please stop all the tasks that are running right now")]
    [InlineData("yaar sab kaam abhi ke abhi band kar do please")]
    [InlineData("अभी के अभी सारे काम बंद कर दो मेरे लिए")]
    // a stop word but no "all" word
    [InlineData("stop")]
    [InlineData("ruko")]
    [InlineData("रुको")]
    [InlineData("stop the news task")]
    [InlineData("news wala kaam band karo")]
    // an "all" word but no stop word
    [InlineData("all tasks")]
    [InlineData("sab kaam ho gaye")]
    [InlineData("सब काम हो गया")]
    // "all" + stop but 4+ words and no work word
    [InlineData("stop everything you are doing")]
    // unrelated
    [InlineData("build a website for all tasks")]
    [InlineData("good morning")]
    [InlineData("top 5 news batao")]
    [InlineData("मौसम कैसा है")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!! ???")]
    [InlineData(null)]
    public void Everything_else_is_null(string? s)
    {
        Assert.Null(RuleControl.TryMatch(s));
    }

    [Fact]
    public void Normalisation_matches_skillpack_and_keeps_devanagari_marks()
    {
        Assert.Equal("stop all tasks", RuleControl.Normalize("  STOP, all... tasks!! "));
        Assert.Equal("सब रोक दो", RuleControl.Normalize("सब  रोक दो।"));
        Assert.Equal("don t stop", RuleControl.Normalize("don't stop"));
        // a zero-width joiner inside a word does not split it (bug fix vs the prototype)
        Assert.Equal("सब काम", RuleControl.Normalize("सब का‍म"));
        // fullwidth letters fold through NFKC
        Assert.Equal("stop all", RuleControl.Normalize("ＳＴＯＰ ＡＬＬ"));
        Assert.NotNull(RuleControl.TryMatch("ＳＴＯＰ ＡＬＬ"));
    }

    [Fact]
    public void Nukta_spelling_variants_both_match()
    {
        // precomposed U+0959 vs base + nukta: both normalise to the same token
        Assert.NotNull(RuleControl.TryMatch("सब काम ख़त्म करो"));
        Assert.NotNull(RuleControl.TryMatch("सब काम ख़त्म करो"));
        Assert.NotNull(RuleControl.TryMatch("सब काम खत्म करो"));
    }
}
