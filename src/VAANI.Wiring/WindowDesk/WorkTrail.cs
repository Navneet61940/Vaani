// Owner 2026-12-15 (Work Trail, docs/PLAN_WORKTRAIL_WINDOWDESK_2026-12-15.md): the memory of what Vaani did with the person's windows, with a cursor,
// so "wapas jao" (back) and "phir se aage" (forward) work like browser history. Each reversible step keeps the BEFORE and AFTER state of every window it
// touched; back applies BEFORE, forward applies AFTER. A step that cannot be undone (opening an app: Vaani never closes an app, unsaved work) is kept as a
// MARKER: back / forward pass over it and SAY so, they never pretend it was undone. A window that closed since is reported "closed, not restored".
// A new step after going back drops the forward branch (said aloud by the caller). The trail is written to <data>\work-trail.json (bounded, atomic).
using System.Text.Json;
using VAANI.Native.Screen;

namespace VAANI.Wiring.WindowDesk;

public sealed record TrailWindow(long Hwnd, string Title, string Process, int Pid, WindowState Before, WindowState After);

/// <param name="Reversible">false = a marker (an app was opened): kept in the story, never undone.</param>
/// <param name="FocusBefore">The window that had the keyboard before / after (0 = unknown): back / forward give it back.</param>
public sealed record TrailStep(string Id, DateTimeOffset AtUtc, string Kind, string Description, IReadOnlyList<TrailWindow> Windows, bool Reversible = true, long FocusBefore = 0, long FocusAfter = 0);

public enum TrailOutcome { Restored, Constrained, Closed, Failed }

public sealed record TrailApplied(string Title, TrailOutcome Outcome, string Detail);

/// <summary><paramref name="Moved"/> = how many reversible steps were undone / redone; <paramref name="PassedOver"/> = markers the cursor went over (not undone).</summary>
public sealed record TrailMove(bool Ok, int Moved, string Detail, IReadOnlyList<TrailApplied> Applied, IReadOnlyList<string> PassedOver, string? StepDescription);

public sealed record TrailView(int Total, int Cursor, IReadOnlyList<TrailStep> Recent, bool CanBack, bool CanForward, string? LoadNote);

public sealed class WorkTrail
{
    public const int MaxSteps = 200;
    private readonly string? _file;
    private readonly IWindowDesk _desk;
    private readonly TimeProvider _time;
    private readonly object _sync = new();
    private List<TrailStep> _steps = new();
    private int _cursor;                       // steps[0.._cursor) are applied; steps[_cursor..) can be redone
    private string? _loadNote;

    private sealed record Saved(int Cursor, List<TrailStep> Steps);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public WorkTrail(string? file, IWindowDesk desk, TimeProvider? time = null)
    {
        _file = file; _desk = desk; _time = time ?? TimeProvider.System;
        Load();
    }

    public string NewId() => Guid.NewGuid().ToString("N")[..10];
    public DateTimeOffset Now => _time.GetUtcNow();

    public TrailView View(int recent = 8)
    {
        lock (_sync)
            return new TrailView(_steps.Count, _cursor, _steps.Skip(Math.Max(0, _steps.Count - recent)).ToList(), _steps.Take(_cursor).Any(s => s.Reversible), _steps.Skip(_cursor).Any(s => s.Reversible), _loadNote);
    }

    public IReadOnlyList<TrailStep> Steps { get { lock (_sync) return _steps.ToList(); } }
    public int Cursor { get { lock (_sync) return _cursor; } }

    /// <summary>Adds a step at the cursor. Returns true when it dropped a forward branch (steps that had been undone and not redone).</summary>
    public bool Record(TrailStep step)
    {
        lock (_sync)
        {
            var dropped = _cursor < _steps.Count && _steps.Skip(_cursor).Any(s => s.Reversible);
            if (_cursor < _steps.Count) _steps.RemoveRange(_cursor, _steps.Count - _cursor);
            _steps.Add(step);
            if (_steps.Count > MaxSteps) _steps.RemoveRange(0, _steps.Count - MaxSteps);
            _cursor = _steps.Count;
            Save();
            return dropped;
        }
    }

    /// <summary>Undoes up to <paramref name="times"/> reversible steps (markers on the way are passed over and reported).</summary>
    public TrailMove Back(int times = 1) => Move(times, back: true);

    /// <summary>Redoes up to <paramref name="times"/> reversible steps that were undone.</summary>
    public TrailMove Forward(int times = 1) => Move(times, back: false);

    private TrailMove Move(int times, bool back)
    {
        times = Math.Clamp(times, 1, 10);
        var applied = new List<TrailApplied>(); var passed = new List<string>();
        var moved = 0; string? last = null;
        lock (_sync)
        {
            while (moved < times && (back ? _cursor > 0 : _cursor < _steps.Count))
            {
                var step = back ? _steps[_cursor - 1] : _steps[_cursor];
                if (!step.Reversible)
                {
                    _cursor += back ? -1 : 1;
                    passed.Add(step.Description);
                    continue;
                }
                var results = Apply(step, back);
                // consumed unless EVERY window failed for a reason other than being closed (then the step stays where it is, nothing half-moved)
                if (results.Count > 0 && results.All(r => r.Outcome == TrailOutcome.Failed))
                {
                    applied.AddRange(results);
                    Save();
                    return new TrailMove(false, moved, "the windows did not answer", applied, passed, step.Description);
                }
                _cursor += back ? -1 : 1;
                applied.AddRange(results);
                last = step.Description;
                moved++;
            }
            Save();
        }
        if (moved == 0)
            return new TrailMove(false, 0, passed.Count > 0 ? (back ? "only steps that cannot be undone are behind this point" : "only steps that cannot be redone are ahead") : (back ? "nothing to go back to" : "nothing to go forward to"), applied, passed, null);
        return new TrailMove(true, moved, "ok", applied, passed, last);
    }

    private List<TrailApplied> Apply(TrailStep step, bool back)
    {
        var res = new List<TrailApplied>();
        // back applies the windows in reverse order of the step (last moved first); forward in the order they were moved
        foreach (var w in back ? step.Windows.Reverse() : step.Windows)
        {
            var live = Resolve(w);
            if (live is null) { res.Add(new TrailApplied(w.Title, TrailOutcome.Closed, "closed, not restored")); continue; }
            PlaceResult r;
            try { r = _desk.Restore(live.Hwnd, back ? w.Before : w.After); }
            catch (Exception ex) { res.Add(new TrailApplied(w.Title, TrailOutcome.Failed, ex.GetType().Name)); continue; }
            res.Add(new TrailApplied(w.Title, !r.Ok ? TrailOutcome.Failed : r.Exact ? TrailOutcome.Restored : TrailOutcome.Constrained, r.Detail));
        }
        var focus = back ? step.FocusBefore : step.FocusAfter;
        if (focus != 0 && Resolve(focus) is { } f) { try { _desk.Focus(f.Hwnd); } catch (Exception) { } }
        return res;
    }

    /// <summary>The live window of a recorded one: the same handle of the same process, else the same process with the same title (after a restart of Vaani).</summary>
    private DeskWindow? Resolve(TrailWindow w)
    {
        if (_desk.Get((nint)w.Hwnd) is { } same && same.Pid == w.Pid) return same;
        return _desk.Windows().FirstOrDefault(x => x.Pid == w.Pid && string.Equals(x.Title, w.Title, StringComparison.Ordinal));
    }

    private DeskWindow? Resolve(long hwnd) => _desk.Get((nint)hwnd);

    private void Load()
    {
        if (string.IsNullOrWhiteSpace(_file) || !File.Exists(_file)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file), Json);
            if (saved is null) throw new JsonException("empty");
            _steps = saved.Steps.TakeLast(MaxSteps).ToList();
            _cursor = Math.Clamp(saved.Cursor, 0, _steps.Count);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // never a crash and never a silent reset: the trail starts empty and says why
            _steps = new(); _cursor = 0;
            _loadNote = "the saved work trail could not be read (" + ex.GetType().Name + "); it starts empty";
        }
    }

    private void Save()
    {
        if (string.IsNullOrWhiteSpace(_file)) return;
        try
        {
            var dir = Path.GetDirectoryName(_file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Saved(_cursor, _steps), Json));
            File.Move(tmp, _file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _loadNote = "the work trail could not be saved (" + ex.GetType().Name + "); it still works until Vaani closes";
        }
    }
}
