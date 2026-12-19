using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Brain.Screen;
using VAANI.Shell.Overlay;
using VAANI.Wiring.Models;
using Xunit;

namespace VAANI.Tests.Shell.Overlay;

public class ScreenLensWiringTests
{
    private sealed class Sink : IOverlaySink
    {
        public int Shows, Clears;
        public void Show(IReadOnlyList<OverlayShape> shapes, ScreenRect? r) => Shows++;
        public void Clear() => Clears++;
    }

    private sealed class Source : IScreenContextSource
    {
        public Task<ScreenContext?> ReadAsync(CancellationToken ct) => Task.FromResult<ScreenContext?>(ScreenContextTools.Normalize("""
        { "ok": true, "window": { "title": "Report", "process": "WINWORD", "x": 100, "y": 50, "w": 1000, "h": 700, "screen": { "x": 0, "y": 0, "w": 1920, "h": 1080 } },
          "ocr": [ { "text": "Revenue grew 12 percent in Q3", "x": 160, "y": 200, "w": 420, "h": 24, "words": [ { "t": "Revenue", "x": 160, "y": 200, "w": 80, "h": 24 } ] } ],
          "uia": [] }
        """));
    }

    private sealed class NoSchedule : ILensScheduler { public IDisposable Schedule(TimeSpan d, Action a) => new Nop(); private sealed class Nop : IDisposable { public void Dispose() { } } }

    private const string Good = """{"title":"Report","spoken":"A quarterly summary.","items":[{"type":"note","anchor":"o1","text":"Revenue means sales income."}]}""";

    private static (ScreenLensWiring w, Sink sink, Queue<Action> ui, List<LensOutcome> seen) Make(ScreenModel? model)
    {
        var sink = new Sink(); var ui = new Queue<Action>(); var seen = new List<LensOutcome>();
        var w = new ScreenLensWiring(new Source(), model, sink, a => ui.Enqueue(a), new NoSchedule(), onChanged: seen.Add);
        return (w, sink, ui, seen);
    }

    [Fact]
    public async Task Null_model_is_an_honest_message_and_nothing_is_drawn()
    {
        var (w, sink, ui, seen) = Make(null);
        var o = await w.ToggleAsync();
        Assert.False(o.Ok);
        Assert.Equal(LensState.Off, o.State);
        Assert.Contains("no language model is ready", o.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, sink.Shows);
        Assert.False(w.Lens.ModelAvailable);
        while (ui.Count > 0) ui.Dequeue()();
        Assert.Contains(seen, s => s.Message.Contains("no language model is ready", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Changed_is_marshalled_through_the_ui_post_never_raised_inline()
    {
        var (w, sink, ui, seen) = Make((s, p, ct) => Task.FromResult(Good));
        var o = await w.ToggleAsync();
        Assert.True(o.Ok);
        Assert.Equal(1, sink.Shows);
        Assert.Empty(seen);                    // queued for the UI thread, not run on the lens thread
        Assert.True(ui.Count >= 1);
        while (ui.Count > 0) ui.Dequeue()();
        Assert.Single(seen);
        Assert.Equal(LensState.Showing, seen[0].State);
    }

    [Fact]
    public async Task Second_toggle_clears_the_overlay()
    {
        var (w, sink, ui, seen) = Make((s, p, ct) => Task.FromResult(Good));
        await w.ToggleAsync();
        var off = await w.ToggleAsync();
        Assert.Equal(LensState.Off, off.State);
        Assert.True(sink.Clears >= 1);
    }

    [Fact]
    public void Adapt_model_null_delegates_gives_null_model()
    {
        Assert.Null(ScreenLensWiring.AdaptModel(null));
    }

    [Fact]
    public async Task Gateway_without_provider_fails_honestly_through_the_real_delegate()
    {
        var model = ScreenLensWiring.AdaptModel(new ModelDelegates(() => null));
        Assert.NotNull(model);
        var (w, sink, _, _) = Make(model);
        var o = await w.ToggleAsync();
        Assert.False(o.Ok);
        Assert.Equal(0, sink.Shows);
        Assert.False(string.IsNullOrWhiteSpace(o.Message));
    }

    [Fact]
    public void Dispose_clears_the_overlay_and_is_idempotent()
    {
        var (w, sink, _, _) = Make(null);
        w.Dispose(); w.Dispose();
        Assert.True(sink.Clears >= 1);
    }

    [Fact]
    public void Hotkey_toggle_publishes_a_failure_instead_of_swallowing_it()
    {
        var sink = new Sink(); var ui = new Queue<Action>(); var seen = new List<LensOutcome>();
        var w = new ScreenLensWiring(new ThrowingSource(), (s, p, ct) => Task.FromResult(Good), sink, a => ui.Enqueue(a), new NoSchedule(), onChanged: seen.Add);
        w.ToggleFromHotkey();
        SpinWait.SpinUntil(() => { lock (ui) return ui.Count > 0; }, 5000);
        while (ui.Count > 0) ui.Dequeue()();
        Assert.Contains(seen, s => s.State == LensState.Off && s.Message.Contains("reader exploded"));
        Assert.Equal(0, sink.Shows);
    }

    private sealed class ThrowingSource : IScreenContextSource
    {
        public Task<ScreenContext?> ReadAsync(CancellationToken ct) => throw new InvalidOperationException("reader exploded");
    }
}
