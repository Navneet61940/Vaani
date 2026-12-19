using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Brain.Screen;
using VAANI.Shell.Overlay;
using Xunit;

namespace VAANI.Tests.Shell.Overlay;

public class ScreenLensFeedTests
{
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan t) => _now += t;
    }

    private sealed class Sink : IOverlaySink
    {
        public readonly List<IReadOnlyList<OverlayShape>> Shown = new();
        public int Clears;
        public Exception? ThrowOnShow;
        public void Show(IReadOnlyList<OverlayShape> shapes, ScreenRect? r) { if (ThrowOnShow is not null) throw ThrowOnShow; Shown.Add(shapes); }
        public void Clear() => Clears++;
    }

    private sealed class FakeScheduler : ILensScheduler
    {
        public TimeSpan? Delay; public Action? Pending; public int Cancelled;
        public IDisposable Schedule(TimeSpan delay, Action action) { Delay = delay; Pending = action; return new Handle(this); }
        public void Fire() { var a = Pending; Pending = null; a?.Invoke(); }
        private sealed class Handle : IDisposable { private readonly FakeScheduler _s; public Handle(FakeScheduler s) { _s = s; } public void Dispose() { _s.Pending = null; _s.Cancelled++; } }
    }

    private sealed class Source : IScreenContextSource
    {
        private readonly Func<ScreenContext?> _f; public int Reads;
        public Source(Func<ScreenContext?> f) { _f = f; }
        public Task<ScreenContext?> ReadAsync(CancellationToken ct) { Reads++; return Task.FromResult(_f()); }
    }

    private static ScreenContext Ctx() => ScreenContextTools.Normalize("""
    { "ok": true, "window": { "title": "Report", "process": "WINWORD", "x": 100, "y": 50, "w": 1000, "h": 700, "screen": { "x": 0, "y": 0, "w": 1920, "h": 1080 } },
      "ocr": [ { "text": "Revenue grew 12 percent in Q3", "x": 160, "y": 200, "w": 420, "h": 24, "words": [ { "t": "Revenue", "x": 160, "y": 200, "w": 80, "h": 24 } ] } ],
      "uia": [] }
    """);

    private const string Good = """{"title":"Report","spoken":"A quarterly summary.","items":[{"type":"note","anchor":"o1","text":"Revenue means sales income."}]}""";

    private sealed class Rig
    {
        public Clock Time = new(); public Sink Sink = new(); public FakeScheduler Sched = new(); public Source Src; public ScreenLensController C; public int ModelCalls;
        public Rig(Func<ScreenContext?>? ctx = null, bool model = true, string answer = Good, ScreenLang lang = ScreenLang.English)
        {
            Src = new Source(ctx ?? Ctx);
            ScreenModel? m = model ? (s, p, ct) => { ModelCalls++; return Task.FromResult(answer); } : null;
            C = new ScreenLensController(Src, m, Sink, Sched, Time, TimeSpan.FromMinutes(2), lang);
        }
    }

    [Fact]
    public async Task Draws_the_grounded_shapes_from_source_and_model()
    {
        var r = new Rig();
        var o = await r.C.ExplainAsync("explain");
        Assert.True(o.Ok); Assert.Equal(LensState.Showing, o.State);
        var shown = Assert.Single(r.Sink.Shown);
        Assert.NotEmpty(shown);
        Assert.Contains(shown, s => s is OverlayNote n && n.Lines.Any(l => l.Contains("sales income")));
        Assert.Equal(TimeSpan.FromMinutes(2), r.Sched.Delay);
        Assert.NotNull(r.C.Current);
    }

    [Fact]
    public async Task Ttl_expiry_clears_overlay_without_real_waits()
    {
        var r = new Rig();
        await r.C.ExplainAsync("explain");
        r.Time.Advance(TimeSpan.FromMinutes(3));
        Assert.Null(r.C.Current);                      // store drops the expired overlay
        r.Sched.Fire();
        Assert.Equal(1, r.Sink.Clears);
        Assert.Equal(LensState.Off, r.C.State);
        Assert.Contains("time is up", r.C.LastMessage);
    }

    [Fact]
    public async Task Clear_on_request_clears_and_cancels_ttl()
    {
        var r = new Rig();
        await r.C.ExplainAsync("explain");
        var o = r.C.Clear();
        Assert.Equal(LensState.Off, o.State);
        Assert.Equal(1, r.Sink.Clears);
        Assert.Null(r.Sched.Pending);
        Assert.Null(r.C.Current);
        r.Sched.Fire();                                // nothing pending: no double clear
        Assert.Equal(1, r.Sink.Clears);
    }

    [Fact]
    public async Task Stale_ttl_from_an_earlier_overlay_does_not_clear_the_new_one()
    {
        var r = new Rig();
        await r.C.ExplainAsync("one");
        var stale = r.Sched.Pending!;
        await r.C.ExplainAsync("two");
        stale();
        Assert.Equal(LensState.Showing, r.C.State);
        Assert.Equal(0, r.Sink.Clears);
    }

    [Fact]
    public async Task Toggle_on_then_off()
    {
        var r = new Rig();
        Assert.False(r.C.IsOn);
        var on = await r.C.ToggleAsync();
        Assert.Equal(LensState.Showing, on.State); Assert.True(r.C.IsOn);
        var off = await r.C.ToggleAsync();
        Assert.Equal(LensState.Off, off.State); Assert.False(r.C.IsOn);
        Assert.Equal(1, r.Sink.Clears);
        var again = await r.C.ToggleAsync();
        Assert.Equal(LensState.Showing, again.State);
        Assert.Equal(2, r.Sink.Shown.Count);
    }

    [Theory]
    [InlineData(ScreenLang.English, "no language model")]
    [InlineData(ScreenLang.Hinglish, "no language model")]
    [InlineData(ScreenLang.Hindi, "no language model")]
    public async Task Unavailable_model_gives_an_honest_message_and_no_shapes(ScreenLang lang, string why)
    {
        var r = new Rig(model: false, lang: lang);
        var o = await r.C.ToggleAsync();
        Assert.False(o.Ok); Assert.Equal(LensState.Off, o.State);
        Assert.Equal(ScreenFailureCode.NoModel, o.Result!.Code);
        Assert.Contains(why, o.Message);
        Assert.Empty(r.Sink.Shown);
        Assert.Equal(0, r.Src.Reads);                  // did not even read the screen
        Assert.False(r.C.ModelAvailable);
        Assert.Null(r.Sched.Delay);
    }

    [Fact]
    public async Task Source_failure_is_reported_not_faked()
    {
        var r = new Rig(() => ScreenContext.Failure("the window is locked"));
        var o = await r.C.ToggleAsync();
        Assert.False(o.Ok);
        Assert.Equal(ScreenFailureCode.ScreenUnreadable, o.Result!.Code);
        Assert.Contains("the window is locked", o.Message);
        Assert.Empty(r.Sink.Shown); Assert.Equal(0, r.ModelCalls);
        Assert.False(r.C.IsOn);
    }

    [Fact]
    public async Task Null_context_and_empty_screen_are_honest()
    {
        var a = new Rig(() => null);
        Assert.Equal(ScreenFailureCode.ScreenUnreadable, (await a.C.ToggleAsync()).Result!.Code);
        var b = new Rig(() => ScreenContextTools.Normalize("""{ "ok": true, "window": { "title": "Blank", "process": "x", "x": 0, "y": 0, "w": 800, "h": 600 }, "ocr": [], "uia": [] }"""));
        Assert.Equal(ScreenFailureCode.NothingToRead, (await b.C.ToggleAsync()).Result!.Code);
        Assert.Empty(a.Sink.Shown); Assert.Empty(b.Sink.Shown);
    }

    [Fact]
    public async Task Model_answer_with_nothing_grounded_draws_nothing()
    {
        var r = new Rig(answer: """{"title":"x","spoken":"y","items":[{"type":"note","anchor":"o99","text":"ghost"}]}""");
        var o = await r.C.ToggleAsync();
        Assert.False(o.Ok); Assert.Empty(r.Sink.Shown);
        Assert.Equal(ScreenFailureCode.NoGroundedItems, o.Result!.Code);
    }

    [Fact]
    public async Task Sink_failure_is_reported_and_state_returns_to_off()
    {
        var r = new Rig();
        r.Sink.ThrowOnShow = new InvalidOperationException("no display");
        var o = await r.C.ToggleAsync();
        Assert.False(o.Ok); Assert.Contains("no display", o.Message);
        Assert.Equal(LensState.Off, r.C.State); Assert.Null(r.Sched.Delay);
    }

    [Fact]
    public async Task Clear_while_reading_supersedes_the_read()
    {
        var gate = new TaskCompletionSource<string>();
        var sink = new Sink(); var sched = new FakeScheduler();
        var c = new ScreenLensController(new Source(Ctx), (s, p, ct) => gate.Task, sink, sched, new Clock());
        var read = c.ExplainAsync("x");
        Assert.Equal(LensState.Reading, c.State);
        c.Clear();
        gate.SetResult(Good);
        var o = await read;
        Assert.Equal(LensState.Off, o.State);
        Assert.Empty(sink.Shown);
        Assert.Null(sched.Delay);
    }
}
