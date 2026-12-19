using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Native.Screen;
using VAANI.Wiring.Models;

namespace VAANI.Shell.Overlay;

/// <summary>
/// Self-contained Screen Lens wiring: real foreground-window reader + the runtime's Screen model + the click-through overlay window.
/// Hotkey Ctrl+Alt+O calls <see cref="ToggleFromHotkey"/>. <see cref="Changed"/> is always raised on the UI thread (the lens
/// may publish from a TTL timer thread). No model = honest message, nothing drawn. App startup (3 lines):
///   _lens = ScreenLensWiring.Create(Dispatcher, models /* ModelDelegates? */, o => vm.ScreenLensLastExplanation = o.Message);
///   _hotkeys = new HotkeyService(() => _lens.ToggleFromHotkey(), stopAll);
///   OnExit: _lens.Dispose();
/// </summary>
public sealed class ScreenLensWiring : IDisposable
{
    public const string NoModelMessage = "Screen Lens cannot explain the screen: no language model is ready.";
    private const int ScreenMaxTokens = 1200;

    private readonly Action<Action> _post;
    private readonly IOverlaySink _sink;
    private int _disposed;

    public ScreenLensController Lens { get; }
    /// <summary>Raised on the UI thread after every lens state change.</summary>
    public event Action<LensOutcome>? Changed;

    public ScreenLensWiring(IScreenContextSource source, ScreenModel? model, IOverlaySink sink, Action<Action> postToUi,
        ILensScheduler? scheduler = null, TimeProvider? time = null, Action<LensOutcome>? onChanged = null)
    {
        ArgumentNullException.ThrowIfNull(postToUi);
        _post = postToUi;
        if (onChanged is not null) Changed += onChanged;
        Lens = new ScreenLensController(new VAANI.Native.Screen.RedactingScreenContextSource(source), model, sink, scheduler, time); // EXC-06: secrets on screen never reach the model
        Lens.Changed += o => _post(() => Changed?.Invoke(o));
        _sink = sink;
    }

    /// <summary>Real wiring. <paramref name="models"/> null (no gateway) = the lens answers honestly that no model is ready.</summary>
    public static ScreenLensWiring Create(Dispatcher dispatcher, ModelDelegates? models, Action<LensOutcome>? onChanged = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        return new ScreenLensWiring(new WindowsScreenContextSource(), AdaptModel(models), new ScreenLensWindowSink(dispatcher),
            a => { if (dispatcher.CheckAccess()) a(); else dispatcher.BeginInvoke(a); }, onChanged: onChanged);
    }

    /// <summary>The Screen-role model delegate as the Brain's ScreenModel; null when there is no model source.</summary>
    public static ScreenModel? AdaptModel(ModelDelegates? models)
    {
        if (models is null) return null;
        var f = models.For(ModelRole.Screen);
        return (system, prompt, ct) => f(new ModelRequest(system, prompt, ScreenMaxTokens), ct);
    }

    public Task<LensOutcome> ToggleAsync(CancellationToken ct = default) => Lens.ToggleAsync(ct: ct);

    /// <summary>Fire-and-forget entry for the global hotkey. A failure is published, never swallowed.</summary>
    public void ToggleFromHotkey() => _ = RunAsync();

    private async Task RunAsync()
    {
        try { await Lens.ToggleAsync().ConfigureAwait(false); }
        catch (Exception ex)
        {
            _post(() => Changed?.Invoke(new LensOutcome(LensState.Off, "Screen Lens failed: " + ex.Message)));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Lens.Dispose();
        if (_sink is ScreenLensWindowSink s) s.Close();
    }
}
