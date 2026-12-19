using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using VAANI.Brain.Screen;

namespace VAANI.Shell.Overlay;

/// <summary>Where the controller draws. The real one is <see cref="ScreenLensWindowSink"/>; tests use a recording fake.</summary>
public interface IOverlaySink
{
    void Show(IReadOnlyList<OverlayShape> shapes, ScreenRect? screenPhysical);
    void Clear();
}

/// <summary>One-shot timer port so the TTL can be driven by a fake clock in tests (no real waits).</summary>
public interface ILensScheduler
{
    /// <summary>Runs <paramref name="action"/> once after <paramref name="delay"/>; disposing cancels it.</summary>
    IDisposable Schedule(TimeSpan delay, Action action);
}

/// <summary>Real scheduler: System.Threading.Timer, one shot.</summary>
public sealed class ThreadingLensScheduler : ILensScheduler
{
    public IDisposable Schedule(TimeSpan delay, Action action)
    {
        Timer? t = null;
        t = new Timer(_ => { t?.Dispose(); action(); }, null, delay, Timeout.InfiniteTimeSpan);
        return t;
    }
}

/// <summary>Adapter: draws on the real <see cref="ScreenLensWindow"/> on its dispatcher thread (window created lazily).</summary>
public sealed class ScreenLensWindowSink : IOverlaySink
{
    private readonly Dispatcher _dispatcher;
    private ScreenLensWindow? _window;
    public ScreenLensWindowSink(Dispatcher dispatcher) { _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher)); }

    public void Show(IReadOnlyList<OverlayShape> shapes, ScreenRect? screenPhysical) =>
        _dispatcher.Invoke(() => { _window ??= new ScreenLensWindow(); _window.ShowOverlay(shapes, screenPhysical); });

    public void Clear() => _dispatcher.Invoke(() => _window?.ClearOverlay());

    public void Close() => _dispatcher.Invoke(() => { _window?.Close(); _window = null; });
}

public enum LensState { Off, Reading, Showing }

/// <summary>What one toggle / explain did, in words the person can be told (language = the requested one).</summary>
public sealed record LensOutcome(LensState State, string Message, ScreenExplainResult? Result = null)
{
    public bool Ok => Result is null ? State == LensState.Off : Result.Ok && State == LensState.Showing;
}

/// <summary>
/// Screen Lens feed: IScreenContextSource + ScreenModel -> ScreenCompanion (CompanionScreen) -> overlay sink (ScreenLensWindow).
/// Ctrl+Alt+O calls <see cref="ToggleAsync"/>: off -> reads the foreground window, asks the model, draws grounded shapes;
/// on -> clears. The overlay clears itself after the TTL (injected scheduler + the store's clock).
/// A null model is the honest-unavailable case: the companion answers NO_MODEL and nothing is drawn.
/// </summary>
public sealed class ScreenLensController : IDisposable
{
    public const string DefaultRequest = "Explain what is on this screen.";
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(30);   // owner QA 2026-12-18: boxes drawn over the person's own page (a PDF) must not stay for 10 minutes

    private readonly ScreenCompanion _companion;
    private readonly IOverlaySink _sink;
    private readonly ILensScheduler _scheduler;
    private readonly object _gate = new();
    private IDisposable? _ttlTimer;
    private CancellationTokenSource? _reading;
    private int _generation;
    private LensState _state = LensState.Off;

    /// <param name="model">Null = no language model is ready (honest: the lens says so and draws nothing).</param>
    public ScreenLensController(IScreenContextSource source, ScreenModel? model, IOverlaySink sink, ILensScheduler? scheduler = null,
        TimeProvider? time = null, TimeSpan? ttl = null, ScreenLang defaultLang = ScreenLang.English)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(sink);
        _sink = sink; _scheduler = scheduler ?? new ThreadingLensScheduler();
        Ttl = ttl ?? DefaultTtl; DefaultLang = defaultLang; ModelAvailable = model is not null;
        var t = time ?? TimeProvider.System;
        _companion = new ScreenCompanion(model, source, new OverlayStore(t, Ttl), t);
    }

    public TimeSpan Ttl { get; }
    public ScreenLang DefaultLang { get; set; }
    public bool ModelAvailable { get; }
    public LensState State { get { lock (_gate) return _state; } }
    public bool IsOn => State != LensState.Off;
    /// <summary>The last message for the Screen Lens panel (reply, honest failure, or "cleared").</summary>
    public string LastMessage { get; private set; } = "";
    public VAANI.Brain.Screen.Overlay? Current => _companion.Current();

    /// <summary>Raised after every state change (may be on a timer thread for the TTL clear).</summary>
    public event Action<LensOutcome>? Changed;

    /// <summary>Off -> explain + draw; on (or reading) -> clear. This is the Ctrl+Alt+O entry point.</summary>
    public Task<LensOutcome> ToggleAsync(string? request = null, ScreenLang? lang = null, CancellationToken ct = default)
        => IsOn ? Task.FromResult(Clear(lang)) : ExplainAsync(request, lang, ct);

    /// <summary>Reads the screen, asks the model, draws. On any failure nothing is drawn and the message says why.</summary>
    public async Task<LensOutcome> ExplainAsync(string? request = null, ScreenLang? lang = null, CancellationToken ct = default)
    {
        CancellationTokenSource cts; int gen;
        lock (_gate)
        {
            _reading?.Cancel();
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _reading = cts; gen = ++_generation; _state = LensState.Reading;
            CancelTtl();
        }
        ScreenExplainResult r;
        try
        {
            r = await _companion.ExplainAsync(string.IsNullOrWhiteSpace(request) ? DefaultRequest : request!, lang, DefaultLang, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_gate) { if (gen == _generation) _state = LensState.Off; }
            return Publish(new LensOutcome(LensState.Off, LastMessage = "Screen Lens was cancelled."));
        }
        lock (_gate)
        {
            if (gen != _generation) return new LensOutcome(LensState.Off, "Screen Lens was cleared while reading.");   // superseded or cleared
            if (!r.Ok || r.Overlay is null)
            {
                _state = LensState.Off;
                return Publish(new LensOutcome(LensState.Off, LastMessage = r.Reply, r));
            }
            _state = LensState.Showing;
        }
        try { _sink.Show(r.Overlay.Shapes, r.Overlay.Screen); }
        catch (Exception ex)
        {
            lock (_gate) { _state = LensState.Off; }
            return Publish(new LensOutcome(LensState.Off, LastMessage = "The overlay could not be drawn: " + ex.Message, r));
        }
        lock (_gate) { if (gen == _generation) _ttlTimer = _scheduler.Schedule(Ttl, () => ExpireIfCurrent(gen)); }
        LastMessage = r.Reply;
        return Publish(new LensOutcome(LensState.Showing, r.Reply, r));
    }

    /// <summary>Clears the overlay now (also cancels a read in progress and the TTL timer).</summary>
    public LensOutcome Clear(ScreenLang? lang = null)
    {
        lock (_gate) { _generation++; _reading?.Cancel(); CancelTtl(); _state = LensState.Off; }
        var c = _companion.Clear(lang ?? DefaultLang);
        _sink.Clear();
        return Publish(new LensOutcome(LensState.Off, LastMessage = c.Reply));
    }

    private void ExpireIfCurrent(int gen)
    {
        lock (_gate) { if (gen != _generation || _state != LensState.Showing) return; _generation++; _ttlTimer = null; _state = LensState.Off; }
        _companion.Clear(DefaultLang);
        _sink.Clear();
        Publish(new LensOutcome(LensState.Off, LastMessage = "Screen Lens cleared (time is up)."));
    }

    private void CancelTtl() { _ttlTimer?.Dispose(); _ttlTimer = null; }

    private LensOutcome Publish(LensOutcome o) { Changed?.Invoke(o); return o; }

    public void Dispose() { lock (_gate) { _generation++; _reading?.Cancel(); CancelTtl(); _state = LensState.Off; } _sink.Clear(); }
}
