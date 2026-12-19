// A non-blocking, thread-safe copy of the settings store for code that must read a setting synchronously (the speech-to-text probe, the wake-word setting).
// It is loaded with await once, and refreshed in the background when it is older than MaxAge or on demand; a reader never waits for the store.
// Limit: a change in Settings is seen on the first read after the refresh finished (at most about MaxAge + one store read later).
using System.Collections.Concurrent;

namespace VAANI.Wiring.Voice;

public sealed class SettingsSnapshot
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(2);
    private readonly Func<CancellationToken, Task<IReadOnlyDictionary<string, string>?>> _load;
    private volatile IReadOnlyDictionary<string, string> _values = new Dictionary<string, string>();
    private long _loadedAt = long.MinValue;
    private int _refreshing;

    public SettingsSnapshot(Func<CancellationToken, Task<IReadOnlyDictionary<string, string>?>> load) => _load = load ?? throw new ArgumentNullException(nameof(load));

    /// <summary>Loads now (awaited). A failing store leaves the previous values in place.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            var all = await _load(ct).ConfigureAwait(false);
            if (all is not null) _values = new Dictionary<string, string>(all, StringComparer.Ordinal);
        }
        catch (Exception e) when (e is not OperationCanceledException) { System.Diagnostics.Trace.TraceWarning("VAANI voice: settings refresh failed: " + e.Message); }
        finally { Interlocked.Exchange(ref _loadedAt, Environment.TickCount64); }
    }

    /// <summary>Starts a background refresh (at most one at a time); never blocks and never throws.</summary>
    public void RefreshInBackground()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        _ = Task.Run(async () => { try { await RefreshAsync().ConfigureAwait(false); } finally { Volatile.Write(ref _refreshing, 0); } });
    }

    /// <summary>The current value, or null. Starts a background refresh when the copy is older than <see cref="MaxAge"/>.</summary>
    public string? Get(string key)
    {
        if (Environment.TickCount64 - Interlocked.Read(ref _loadedAt) > MaxAge.TotalMilliseconds) RefreshInBackground();
        return _values.TryGetValue(key, out var v) ? v : null;
    }

    /// <summary>The wake-word setting: true / false / "1" / "0" (case-insensitive); null when unset or unreadable.</summary>
    public static bool? ParseBool(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v.Trim();
        if (bool.TryParse(v, out var b)) return b;
        return v == "1" ? true : v == "0" ? false : null;
    }
}
