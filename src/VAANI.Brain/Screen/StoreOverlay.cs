// Port of the original screen-explain design OverlayStore (lines 152-157): keeps the current overlay for a TTL; clear().
// Clock = injectable TimeProvider (tests use a fake one).
namespace VAANI.Brain.Screen;

public sealed class OverlayStore
{
    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private Overlay? _cur;
    private int _seq;

    public TimeSpan Ttl { get; }

    public OverlayStore(TimeProvider? time = null, TimeSpan? ttl = null)
    {
        _time = time ?? TimeProvider.System;
        Ttl = ttl ?? TimeSpan.FromMinutes(10);
    }

    /// <summary>Stores the overlay as the current one (a previous one is replaced); assigns "ov_n", created and expiry times.</summary>
    public Overlay Set(Overlay overlay)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            _cur = overlay with { Id = $"ov_{++_seq}", CreatedAt = now, ExpiresAt = now + Ttl };
            return _cur;
        }
    }

    /// <summary>The current overlay, or null when none / expired (an expired one is dropped).</summary>
    public Overlay? Get()
    {
        lock (_gate)
        {
            if (_cur is not null && _time.GetUtcNow() > _cur.ExpiresAt) _cur = null;
            return _cur;
        }
    }

    /// <summary>True when an overlay was there (JS clear returns !!cur, expiry not checked).</summary>
    public bool Clear()
    {
        lock (_gate) { var had = _cur is not null; _cur = null; return had; }
    }
}
