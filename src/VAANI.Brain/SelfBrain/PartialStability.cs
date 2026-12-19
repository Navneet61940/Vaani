// Skydive S5: tells when the words heard so far have stopped changing for a moment (and are long enough to be worth reading), so the small model is not started on every
// letter. Pure and clock-driven (TimeProvider), so tests do not wait.
namespace VAANI.Brain.SelfBrain;

public sealed class PartialStability : IDisposable
{
    public static readonly TimeSpan DefaultQuiet = TimeSpan.FromMilliseconds(350);
    public const int DefaultMinWords = 3;

    private readonly TimeProvider _time;
    private readonly TimeSpan _quiet;
    private readonly int _minWords;
    private readonly Action<string> _stable;
    private readonly object _lock = new();
    private ITimer? _timer;
    private string _text = "";
    private string _fired = "";
    private bool _disposed;

    public PartialStability(Action<string> stable, TimeProvider? time = null, TimeSpan? quiet = null, int minWords = DefaultMinWords)
    {
        _stable = stable ?? throw new ArgumentNullException(nameof(stable));
        _time = time ?? TimeProvider.System;
        _quiet = quiet is { } q && q > TimeSpan.Zero ? q : DefaultQuiet;
        _minWords = Math.Max(1, minWords);
    }

    /// <summary>A new partial caption arrived. Restarts the quiet timer; the callback fires once per distinct stable text.</summary>
    public void Offer(string partial)
    {
        if (string.IsNullOrWhiteSpace(partial)) return;
        lock (_lock)
        {
            if (_disposed) return;
            _text = partial.Trim();
            _timer?.Dispose();
            _timer = _time.CreateTimer(_ => Fire(), null, _quiet, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The sentence is final (or the turn ended): nothing pending may fire any more.</summary>
    public void Reset()
    {
        lock (_lock) { _timer?.Dispose(); _timer = null; _text = ""; _fired = ""; }
    }

    private void Fire()
    {
        string text;
        lock (_lock)
        {
            if (_disposed) return;
            text = _text;
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            if (words < _minWords || string.Equals(text, _fired, StringComparison.Ordinal)) return;
            _fired = text;
        }
        try { _stable(text); } catch (Exception) { /* a failed read never disturbs listening */ }
    }

    public void Dispose() { lock (_lock) { _disposed = true; _timer?.Dispose(); _timer = null; } }
}
