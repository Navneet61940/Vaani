using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Voice;

public sealed class OwnEchoGuardTests
{
    private long _t;
    private OwnEchoGuard Guard() => new(() => _t);

    [Fact]
    public void Her_own_sentence_coming_back_through_the_mic_is_an_echo()
    {
        var g = Guard(); g.Note("Abhi dopahar ke 4:47 baje hain, aur main madad ke liye taiyar hoon.");
        _t += 3000;
        Assert.True(g.IsEcho("abhi dopahar ke baje hain aur main madad ke liye"));
    }

    [Fact]
    public void A_new_order_is_not_an_echo_even_with_one_shared_word()
    {
        var g = Guard(); g.Note("Calculator khol rahi hoon.");
        _t += 2000;
        Assert.False(g.IsEcho("Notepad kholo aur likho hello"));
        Assert.False(g.IsEcho("haan"));            // too short to judge
    }

    [Fact]
    public void After_25_seconds_the_same_words_are_the_person_speaking()
    {
        var g = Guard(); g.Note("Abhi dopahar ke 4:47 baje hain");
        _t += 26_000;
        Assert.False(g.IsEcho("abhi dopahar ke baje hain"));
    }
}