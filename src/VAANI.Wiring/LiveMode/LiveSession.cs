// Owner 2026-12-17 (docs/PLAN_LIVE_MODE_2026-12-17.md): the LIVE MODE session. One explicit yes (live_start, Level 3, asked every time) opens it for a bounded time and
// a bounded number of steps; inside it the person's VOICE drives screen steps without a card per step. It is NOT a permission upgrade for the always-ask list (LiveRisk),
// it never bypasses NonDestructiveGuard / sensitive-window / password-field refusals (they run inside ScreenActionService on every step) and it ends by itself.
namespace VAANI.Wiring.LiveMode;

public sealed record LiveSessionInfo(string Id, DateTimeOffset StartedAt, DateTimeOffset EndsAt, int MaxSteps, int StepsUsed);

public sealed class LiveSession
{
    public const int DefaultMinutes = 10, MaxMinutes = 30, DefaultMaxSteps = 40, MaxStepsCap = 150;

    private readonly TimeProvider _time;
    private readonly object _sync = new();
    private string? _id;
    private DateTimeOffset _started, _ends;
    private int _maxSteps, _used, _seq;

    public LiveSession(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Raised (outside the lock) when a session starts or ends; reason = started | stopped | expired | used_up | kill_switch | global_stop | takeover | sensitive.</summary>
    public event Action<LiveSessionInfo?, string>? Changed;

    /// <summary>Owner 2026-12-18 ("why does she leave live mode after 10 minutes; she must react to my voice until I stop it"): the default is OPEN-ENDED, no clock and no step budget;
    /// it ends only when the person stops it, the kill switch / E-STOP / sensitive window ends it. Safety stays per step (always-ask list, takeover pause, 12 steps per goal).
    /// A caller that passes minutes / maxSteps still gets that bound.</summary>
    public LiveSessionInfo Start(int minutes = 0, int maxSteps = 0)
    {
        LiveSessionInfo info;
        lock (_sync)
        {
            _id = "live" + Interlocked.Increment(ref _seq) + "-" + _time.GetUtcNow().ToUnixTimeSeconds();
            _started = _time.GetUtcNow();
            _ends = minutes <= 0 ? DateTimeOffset.MaxValue : _started.AddMinutes(Math.Clamp(minutes, 1, MaxMinutes));
            _maxSteps = maxSteps <= 0 ? int.MaxValue : Math.Clamp(maxSteps, 1, MaxStepsCap);
            _used = 0;
            info = Snapshot()!;
        }
        Raise(info, "started");
        return info;
    }

    /// <summary>The running session, or null (one past its time is ended here, so a stale one can never cover anything).</summary>
    public LiveSessionInfo? Current()
    {
        LiveSessionInfo? ended = null, cur;
        lock (_sync)
        {
            if (_id is not null && _time.GetUtcNow() >= _ends) { ended = Snapshot(); _id = null; }
            cur = Snapshot();
        }
        if (ended is not null) Raise(null, "expired");
        return cur;
    }

    public bool IsActive => Current() is not null;

    public LiveSessionInfo? Stop(string reason = "stopped")
    {
        LiveSessionInfo? was;
        lock (_sync) { was = Snapshot(); _id = null; }
        if (was is not null) Raise(null, reason);
        return was;
    }

    /// <summary>Counts ONE step against the budget. False = no session, expired, or the budget is used up (then the session ends).</summary>
    public bool TryUseStep(out string? sessionId)
    {
        sessionId = null;
        LiveSessionInfo? ended = null; string? why = null; bool ok;
        lock (_sync)
        {
            if (_id is null) return false;
            if (_time.GetUtcNow() >= _ends) { ended = Snapshot(); _id = null; why = "expired"; ok = false; }
            else if (_used >= _maxSteps) { ended = Snapshot(); _id = null; why = "used_up"; ok = false; }
            else { _used++; sessionId = _id; ok = true; }
        }
        if (ended is not null) Raise(null, why!);
        return ok;
    }

    private LiveSessionInfo? Snapshot() => _id is null ? null : new LiveSessionInfo(_id, _started, _ends, _maxSteps, _used);

    private void Raise(LiveSessionInfo? info, string reason)
    {
        try { Changed?.Invoke(info, reason); } catch (Exception) { /* a listener must never break the loop */ }
    }
}
