// Owner 2026-12-16 (Skydive item S1, docs/PLAN_WORKTRAIL_WINDOWDESK_2026-12-15.md Part 2): ONE approval for a whole stretch of window / screen work, instead of a yes for every step.
// What it is NOT: a permission upgrade. A session only lifts the "ask first" of the SMALL self brain's acts (TurnResult.MustConfirm) for a CLOSED, low-risk scope. It never
// covers a Level 3 / 4 action, an action that asks each time, a request the handler rated riskier than its base tier, or anything outside the scope list; it ends by itself
// (time, number of acts), on "stop session", on the kill switch, and by the global stop (S3). Starting one is itself an ask-each-time Level-3 action (typed yes when spoken
// below 0.80), so the person always knows what they allowed, for how long. Every act that ran under a session is audited with the session id.
using VAANI.Core.Models;

namespace VAANI.Wiring.Actions;

public sealed record TaskSessionInfo(string Id, DateTimeOffset StartedAt, DateTimeOffset EndsAt, int MaxActs, int ActsUsed, IReadOnlyList<string> Scope);

public sealed class TaskSession
{
    /// <summary>The ONLY actions a session can cover: placing windows, listing them, undo / redo of that, reading the trail, scrolling, explaining the screen.
    /// open_app, typing, clicking, mail, files, settings, anything that sends or deletes is NOT here and keeps asking.</summary>
    public static readonly IReadOnlyList<string> Scope = new[] { "window_list", "window_arrange", "work_back", "work_forward", "work_trail", "screen_scroll", "screen_explain" };

    public const int DefaultMinutes = 10, MaxMinutes = 60, MaxActsCap = 100, DefaultMaxActs = 40;

    private readonly TimeProvider _time;
    private readonly object _sync = new();
    private string? _id;
    private DateTimeOffset _started, _ends;
    private int _maxActs, _used;
    private int _seq;

    public TaskSession(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Raised (outside the lock) when a session starts or ends; "reason" is a short word (stopped, expired, used_up, kill_switch, global_stop).</summary>
    public event Action<TaskSessionInfo?, string>? Changed;

    public TaskSessionInfo Start(int minutes = DefaultMinutes, int maxActs = DefaultMaxActs)
    {
        var m = Math.Clamp(minutes, 1, MaxMinutes);
        var n = Math.Clamp(maxActs, 1, MaxActsCap);
        TaskSessionInfo info;
        lock (_sync)
        {
            _id = "ts" + Interlocked.Increment(ref _seq) + "-" + _time.GetUtcNow().ToUnixTimeSeconds();
            _started = _time.GetUtcNow(); _ends = _started.AddMinutes(m); _maxActs = n; _used = 0;
            info = Snapshot()!;
        }
        Raise(info, "started");
        return info;
    }

    /// <summary>The running session, or null (a session past its time is ended here, so a stale one can never cover anything).</summary>
    public TaskSessionInfo? Current()
    {
        TaskSessionInfo? ended = null;
        TaskSessionInfo? cur;
        lock (_sync)
        {
            if (_id is not null && _time.GetUtcNow() >= _ends) { ended = Snapshot(); _id = null; }
            cur = Snapshot();
        }
        if (ended is not null) Raise(null, "expired");
        return cur;
    }

    public bool IsActive => Current() is not null;

    /// <summary>Ends the session. Returns what it was, or null when none ran.</summary>
    public TaskSessionInfo? Stop(string reason = "stopped")
    {
        TaskSessionInfo? was;
        lock (_sync) { was = Snapshot(); _id = null; }
        if (was is not null) Raise(null, reason);
        return was;
    }

    /// <summary>True when a running session covers this act NOW, and then counts it. <paramref name="tier"/> is the tier of THIS request (handler tier or its
    /// request risk, the higher one); an act that asks each time, or is above Level 2, is never covered.</summary>
    public bool TryCover(string action, PermissionTier tier, bool asksEachTime, out string? sessionId)
    {
        sessionId = null;
        if (asksEachTime || tier > PermissionTier.Level2Assist || !Scope.Contains(action, StringComparer.Ordinal)) return false;
        TaskSessionInfo? ended = null; string? endReason = null;
        bool ok;
        lock (_sync)
        {
            if (_id is null) return false;
            if (_time.GetUtcNow() >= _ends) { ended = Snapshot(); _id = null; endReason = "expired"; ok = false; }
            else
            {
                _used++; sessionId = _id; ok = true;
                if (_used >= _maxActs) { ended = Snapshot(); _id = null; endReason = "used_up"; }   // this act still runs; the next one asks again
            }
        }
        if (ended is not null) Raise(null, endReason!);
        return ok;
    }

    private TaskSessionInfo? Snapshot() => _id is null ? null : new TaskSessionInfo(_id, _started, _ends, _maxActs, _used, Scope);

    private void Raise(TaskSessionInfo? info, string reason)
    {
        try { Changed?.Invoke(info, reason); } catch (Exception) { /* a listener must never break the executor */ }
    }
}
