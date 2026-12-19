// Skydive S4 / S3 core: the pointer glides at the chosen speed and stops the moment the person moves the mouse. Pure logic + a fake injector / cursor: no real input.
using VAANI.Native.Screen;
using Xunit;

namespace VAANI.Tests.Wave5Screen;

public class MouseGlideTests
{
    private sealed class FakeInjector : IScreenInputInjector
    {
        public readonly List<(int X, int Y)> Moves = new(); public int Clicks, Typed, Chords;
        public Action<int, int>? OnMove;
        public void MoveTo(int ax, int ay) { Moves.Add((ax, ay)); OnMove?.Invoke(ax, ay); }
        public void LeftClick() => Clicks++;
        public void TypeText(string text) => Typed++;
        public void KeyChord(IReadOnlyList<ushort> vks) => Chords++;
    }

    // a pointer that follows the injector (like a real one), unless the "person" moves it
    private sealed class FakeCursor(VirtualScreenRect v) : ICursorReader
    {
        public int X = 0, Y = 0;
        public void Follow(int ax, int ay) { X = v.X + (int)Math.Round(ax * (v.W - 1) / 65535.0); Y = v.Y + (int)Math.Round(ay * (v.H - 1) / 65535.0); }
        public bool TryGet(out int x, out int y) { x = X; y = Y; return true; }
    }

    private static readonly VirtualScreenRect Screen = new(0, 0, 1920, 1080);

    [Fact]
    public void Instant_has_no_path_and_every_other_speed_ends_exactly_on_the_target()
    {
        Assert.Empty(MouseGlideMath.Path(0, 0, 30000, 30000, MouseSpeed.Instant));
        foreach (var s in new[] { MouseSpeed.Fast, MouseSpeed.Balanced, MouseSpeed.Deliberate })
        {
            var p = MouseGlideMath.Path(1000, 2000, 40000, 50000, s);
            Assert.True(p.Count >= 2);
            Assert.Equal((40000, 50000), p[^1]);
        }
    }

    [Fact]
    public void Slower_speeds_take_more_steps_and_a_short_move_takes_fewer_than_a_long_one()
    {
        int N(MouseSpeed s, int ex) => MouseGlideMath.Path(0, 0, ex, ex, s).Count;
        Assert.True(N(MouseSpeed.Fast, 60000) < N(MouseSpeed.Balanced, 60000));
        Assert.True(N(MouseSpeed.Balanced, 60000) < N(MouseSpeed.Deliberate, 60000));
        Assert.True(N(MouseSpeed.Balanced, 3000) < N(MouseSpeed.Balanced, 60000));
        var p = MouseGlideMath.Path(0, 0, 60000, 0, MouseSpeed.Balanced);
        Assert.True(p.Zip(p.Skip(1), (a, b) => b.X >= a.X).All(x => x), "the path never goes backwards");
    }

    [Theory]
    [InlineData("fast", MouseSpeed.Fast)] [InlineData("Balanced", MouseSpeed.Balanced)] [InlineData("deliberate", MouseSpeed.Deliberate)]
    [InlineData("slow", MouseSpeed.Deliberate)] [InlineData("", MouseSpeed.Instant)] [InlineData("warp", MouseSpeed.Instant)] [InlineData(null, MouseSpeed.Instant)]
    public void The_speed_setting_parses_and_an_unknown_word_means_instant_not_a_guess(string? text, MouseSpeed want) => Assert.Equal(want, MouseGlideMath.Parse(text));

    [Fact]
    public void A_glide_sends_many_small_moves_sleeps_between_them_and_ends_on_the_target()
    {
        var inner = new FakeInjector(); var cur = new FakeCursor(Screen); inner.OnMove = cur.Follow;
        var sleeps = 0;
        var g = new GlideInjector(inner, cur, () => Screen, MouseSpeed.Balanced, ms => sleeps += ms);
        g.MoveTo(40000, 30000);
        Assert.True(inner.Moves.Count > 5);
        Assert.Equal((40000, 30000), inner.Moves[^1]);
        Assert.True(sleeps > 0);
        g.LeftClick();
        Assert.Equal(1, inner.Clicks);
    }

    [Fact]
    public void When_the_person_moves_the_mouse_during_the_glide_it_stops_and_clicks_nothing()
    {
        var inner = new FakeInjector(); var cur = new FakeCursor(Screen); inner.OnMove = cur.Follow;
        var steps = 0;
        var g = new GlideInjector(inner, cur, () => Screen, MouseSpeed.Deliberate, _ => { if (++steps == 4) { cur.X += 300; cur.Y -= 200; } });   // the person grabs the mouse
        Assert.Throws<UserTookOverException>(() => g.MoveTo(60000, 60000));
        Assert.True(inner.Moves.Count < 8, "it stopped early");
        Assert.Equal(0, inner.Clicks);
        Assert.NotEqual((60000, 60000), inner.Moves[^1]);
    }

    [Fact]
    public void A_click_or_typing_after_the_person_moved_the_mouse_is_refused()
    {
        var inner = new FakeInjector(); var cur = new FakeCursor(Screen); inner.OnMove = cur.Follow;
        var g = new GlideInjector(inner, cur, () => Screen, MouseSpeed.Instant);
        g.MoveTo(20000, 20000);
        cur.X += 120;                                                 // the person moved it between the move and the click
        Assert.Throws<UserTookOverException>(() => g.LeftClick());
        Assert.Throws<UserTookOverException>(() => g.TypeText("x"));
        Assert.Throws<UserTookOverException>(() => g.KeyChord(new ushort[] { 0x11, 0x41 }));
        Assert.Equal(0, inner.Clicks + inner.Typed + inner.Chords);
    }

    [Fact]
    public void A_tiny_wobble_within_the_tolerance_is_not_a_take_over()
    {
        var inner = new FakeInjector(); var cur = new FakeCursor(Screen); inner.OnMove = cur.Follow;
        var g = new GlideInjector(inner, cur, () => Screen, MouseSpeed.Instant);
        g.MoveTo(20000, 20000);
        cur.X += MouseGlideMath.TakeoverTolerancePx;
        g.LeftClick();
        Assert.Equal(1, inner.Clicks);
    }
}
