// G2: the work trail (back / forward) on a fake desk: both directions, several steps, branch drop, markers, closed / hung windows, restart, bounds.
using VAANI.Native.Screen;
using VAANI.Wiring.WindowDesk;
using Xunit;

namespace VAANI.Tests.WindowDesk;

public class WorkTrailTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-trail-" + Guid.NewGuid().ToString("N")[..8]);
    private string File_ => Path.Combine(_dir, "work-trail.json");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static (FakeWindowDesk Desk, WindowDeskService Svc, FakeWin A, FakeWin B, FakeWin C) Setup(string? file = null)
    {
        var d = new FakeWindowDesk();
        var a = d.Add("Untitled - Notepad", "notepad", new DeskRect(50, 50, 700, 500));
        var b = d.Add("Calculator", "calculator", new DeskRect(900, 80, 400, 600));
        var c = d.Add("Google Chrome", "chrome", new DeskRect(300, 200, 1000, 700));
        var svc = new WindowDeskService(d, new WorkTrail(file, d), new HashSet<int>());
        return (d, svc, a, b, c);
    }

    [Fact]
    public void Back_restores_the_old_places_and_forward_puts_the_arranged_ones_again()
    {
        var (d, svc, a, b, _) = Setup();
        var before = (a.Rect, b.Rect);
        Assert.True(svc.Arrange("left_right", "notepad,calculator", null, null).Ok);
        var arranged = (a.Rect, b.Rect);
        Assert.NotEqual(before, arranged);
        Assert.Equal(new DeskRect(0, 0, 960, 1040), a.Rect);
        Assert.Equal(new DeskRect(960, 0, 960, 1040), b.Rect);

        var back = svc.Trail.Back();
        Assert.True(back.Ok); Assert.Equal(1, back.Moved);
        Assert.Equal(before, (a.Rect, b.Rect));                                  // BACK works

        var fwd = svc.Trail.Forward();
        Assert.True(fwd.Ok);
        Assert.Equal(arranged, (a.Rect, b.Rect));                                // FORWARD works
    }

    [Fact]
    public void Several_steps_go_back_and_forward_one_by_one_and_in_one_call()
    {
        var (_, svc, a, b, c) = Setup();
        var start = (a.Rect, b.Rect, c.Rect);
        svc.Arrange("left_right", "notepad,calculator", null, null);   var s1 = (a.Rect, b.Rect, c.Rect);
        svc.Arrange("grid", "notepad,calculator,chrome", null, null);  var s2 = (a.Rect, b.Rect, c.Rect);
        svc.Arrange("cascade", "notepad,calculator,chrome", null, null); var s3 = (a.Rect, b.Rect, c.Rect);
        Assert.NotEqual(s2, s3);

        Assert.Equal(1, svc.Trail.Back().Moved); Assert.Equal(s2, (a.Rect, b.Rect, c.Rect));
        Assert.Equal(1, svc.Trail.Back().Moved); Assert.Equal(s1, (a.Rect, b.Rect, c.Rect));
        Assert.Equal(1, svc.Trail.Back().Moved); Assert.Equal(start, (a.Rect, b.Rect, c.Rect));
        Assert.False(svc.Trail.Back().Ok);                                        // the start: nothing more to go back to

        Assert.Equal(2, svc.Trail.Forward(2).Moved); Assert.Equal(s2, (a.Rect, b.Rect, c.Rect));
        Assert.Equal(1, svc.Trail.Forward().Moved); Assert.Equal(s3, (a.Rect, b.Rect, c.Rect));
        Assert.False(svc.Trail.Forward().Ok);                                     // the end: nothing more to go forward to
        Assert.Equal(3, svc.Trail.Back(3).Moved); Assert.Equal(start, (a.Rect, b.Rect, c.Rect));   // three at once
    }

    [Fact]
    public void A_new_change_after_going_back_drops_the_forward_branch_and_says_so()
    {
        var (_, svc, a, _, _) = Setup();
        svc.Arrange("left", "notepad", null, null);
        svc.Arrange("right", "notepad", null, null);
        svc.Trail.Back();
        var o = svc.Arrange("top", "notepad", null, null);
        Assert.True(o.Ok); Assert.True(o.DroppedForward);
        Assert.False(svc.Trail.Forward().Ok);
        Assert.Equal(new DeskRect(0, 0, 1920, 520), a.Rect);
    }

    [Fact]
    public void Back_over_an_opened_app_passes_it_and_says_it_was_not_undone()
    {
        var (_, svc, a, _, _) = Setup();
        var start = a.Rect;
        svc.Arrange("left", "notepad", null, null);
        svc.Trail.Record(WindowDeskWiring.AppOpenedStep(svc.Trail, "Calculator"));       // a marker: Vaani opened an app
        var m = svc.Trail.Back();
        Assert.True(m.Ok); Assert.Equal(1, m.Moved);
        Assert.Equal(new[] { "opened Calculator" }, m.PassedOver);
        Assert.Equal(start, a.Rect);
        Assert.Equal(0, svc.Trail.Cursor);
        // forward re-applies the arrangement first; the marker is only ever passed over (never "re-opened") and said so
        var f = svc.Trail.Forward(); Assert.True(f.Ok); Assert.Empty(f.PassedOver);
        Assert.Equal(new DeskRect(0, 0, 960, 1040), a.Rect);
        var f2 = svc.Trail.Forward(); Assert.False(f2.Ok); Assert.Equal(new[] { "opened Calculator" }, f2.PassedOver);
    }

    [Fact]
    public void Only_markers_behind_is_an_honest_no()
    {
        var (_, svc, _, _, _) = Setup();
        svc.Trail.Record(WindowDeskWiring.AppOpenedStep(svc.Trail, "Paint"));
        var m = svc.Trail.Back();
        Assert.False(m.Ok); Assert.Equal(0, m.Moved); Assert.Single(m.PassedOver);
    }

    [Fact]
    public void A_window_that_was_closed_is_reported_closed_not_silently_skipped()
    {
        var (d, svc, a, b, _) = Setup();
        svc.Arrange("left_right", "notepad,calculator", null, null);
        d.Close(b.Hwnd);
        var m = svc.Trail.Back();
        Assert.True(m.Ok);
        Assert.Contains(m.Applied, x => x.Title == "Calculator" && x.Outcome == TrailOutcome.Closed);
        Assert.Contains(m.Applied, x => x.Title == "Untitled - Notepad" && x.Outcome == TrailOutcome.Restored);
        Assert.Equal(new DeskRect(50, 50, 700, 500), a.Rect);
    }

    [Fact]
    public void When_every_window_is_hung_nothing_moves_and_the_cursor_stays()
    {
        var (_, svc, a, _, _) = Setup();
        svc.Arrange("left", "notepad", null, null);
        a.Hung = true;
        var m = svc.Trail.Back();
        Assert.False(m.Ok);
        Assert.Equal(1, svc.Trail.Cursor);
        a.Hung = false;
        Assert.True(svc.Trail.Back().Ok);                                         // it works once the app answers again
    }

    [Fact]
    public void The_trail_survives_a_restart_and_a_window_is_found_again_by_process_and_title()
    {
        Directory.CreateDirectory(_dir);
        var (d, svc, a, _, _) = Setup(File_);
        svc.Arrange("left", "notepad", null, null);
        var arranged = a.Rect;
        // "restart": a new trail object over the same file, and the window has a NEW handle (the app was restarted by the person)
        var hwndOld = a.Hwnd; a.Hwnd = 7777;
        var trail2 = new WorkTrail(File_, d);
        Assert.Equal(1, trail2.Cursor);
        var m = trail2.Back();
        Assert.True(m.Ok);
        Assert.Equal(new DeskRect(50, 50, 700, 500), a.Rect);
        Assert.NotEqual(hwndOld, a.Hwnd);
    }

    [Fact]
    public void A_corrupt_trail_file_gives_an_empty_trail_and_a_note_never_a_crash()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(File_, "{ this is not json");
        var t = new WorkTrail(File_, new FakeWindowDesk());
        var v = t.View();
        Assert.Equal(0, v.Total);
        Assert.NotNull(v.LoadNote);
        Assert.False(t.Back().Ok);
    }

    [Fact]
    public void The_trail_is_bounded_and_keeps_the_newest_steps()
    {
        var (_, svc, _, _, _) = Setup();
        for (var i = 0; i < WorkTrail.MaxSteps + 25; i++) svc.Arrange(i % 2 == 0 ? "left" : "right", "notepad", null, null);
        var v = svc.Trail.View();
        Assert.Equal(WorkTrail.MaxSteps, v.Total);
        Assert.Equal(WorkTrail.MaxSteps, v.Cursor);
    }

    [Fact]
    public void Focus_is_given_back_to_the_window_that_had_it_before()
    {
        var (d, svc, a, b, _) = Setup();
        d.Fg = a.Hwnd;
        Assert.True(svc.Arrange("focus", "calculator", null, null).Ok);
        Assert.Equal(b.Hwnd, d.Fg);
        Assert.True(svc.Trail.Back().Ok);
        Assert.Equal(a.Hwnd, d.Fg);
        Assert.True(svc.Trail.Forward().Ok);
        Assert.Equal(b.Hwnd, d.Fg);
    }

    [Fact]
    public void Maximise_and_minimise_are_undone_to_the_exact_earlier_state()
    {
        var (_, svc, a, b, _) = Setup();
        var ra = a.Rect;
        Assert.True(svc.Arrange("maximize", "notepad", null, null).Ok);
        Assert.Equal(DeskShow.Maximized, a.Show);
        Assert.True(svc.Arrange("minimize", "calculator", null, null).Ok);
        Assert.Equal(DeskShow.Minimized, b.Show);
        svc.Trail.Back(); Assert.Equal(DeskShow.Normal, b.Show);
        svc.Trail.Back(); Assert.Equal(DeskShow.Normal, a.Show); Assert.Equal(ra, a.Rect);
        svc.Trail.Forward(2); Assert.Equal(DeskShow.Maximized, a.Show); Assert.Equal(DeskShow.Minimized, b.Show);
    }
}
