// Skydive S3: Esc twice. The detector is pure; the real global hook is proven separately (and honestly labelled) by hand, not here.
using VAANI.Native.Screen;
using Xunit;

namespace VAANI.Tests.Wave5Screen;

public class EscDoubleTapTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(int ms) => T0.AddMilliseconds(ms);

    [Fact]
    public void Two_separate_presses_inside_the_window_fire_once_and_the_third_starts_over()
    {
        var d = new EscDoubleTapDetector();
        Assert.False(d.Feed(true, true, At(0))); d.Feed(true, false, At(40));
        Assert.True(d.Feed(true, true, At(300)));  d.Feed(true, false, At(340));
        Assert.False(d.Feed(true, true, At(500)));                      // a third press is the FIRST of a new pair
        d.Feed(true, false, At(540));
        Assert.True(d.Feed(true, true, At(700)));
    }

    [Fact]
    public void A_held_key_with_auto_repeat_is_not_a_double_tap()
    {
        var d = new EscDoubleTapDetector();
        Assert.False(d.Feed(true, true, At(0)));
        for (var ms = 30; ms < 600; ms += 30) Assert.False(d.Feed(true, true, At(ms)));   // repeat key-downs, no key-up between
    }

    [Fact]
    public void Too_slow_and_any_other_key_in_between_do_not_count()
    {
        var d = new EscDoubleTapDetector();
        d.Feed(true, true, At(0)); d.Feed(true, false, At(30));
        Assert.False(d.Feed(true, true, At(1500)));                      // outside the 700 ms window
        d.Feed(true, false, At(1530));
        d.Feed(false, true, At(1600)); d.Feed(false, false, At(1620));   // the person typed a letter
        Assert.False(d.Feed(true, true, At(1700)));                      // the pair was broken
    }
}
