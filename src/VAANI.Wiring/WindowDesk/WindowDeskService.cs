// Owner 2026-12-15 (Window Desk): the logic behind window_list / window_arrange / work_back / work_forward / work_trail, with NO text for the person
// (the handlers speak). It decides which windows are in play (policy), where they go (LayoutMath), applies it through IWindowDesk, READS THE RESULT BACK,
// and records every reversible change in the WorkTrail. Policy: Vaani's own windows, password managers / credential prompts and the Windows shell are never
// listed, moved or recorded; nothing here sends input to another app or closes a window.
using VAANI.Native.Screen;

namespace VAANI.Wiring.WindowDesk;

public enum DeskError { None, UnknownLayout, NoWindows, NotFound, TooMany, BadMonitor, AllFailed, NoDesk }

public sealed record WindowLine(string Title, string App, TrailOutcome Outcome, string Detail);

public sealed record ArrangeOutcome(bool Ok, DeskError Error, string Layout, IReadOnlyList<WindowLine> Lines, bool DroppedForward, string? Info = null, IReadOnlyList<string>? Missing = null);

public sealed record ListedWindow(int N, string Title, string App, int Monitor, DeskShow State, bool Popup);

public sealed class WindowDeskService
{
    /// <summary>Layouts that are a SHOW state or a focus change, not a rectangle.</summary>
    public static readonly IReadOnlySet<string> ShowOps = new HashSet<string>(StringComparer.Ordinal) { "maximize", "minimize", "restore", "focus" };

    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost", "LockApp", "LogonUI", "CredentialUIBroker", "consent",
    };

    private readonly IWindowDesk _desk;
    private readonly ScreenReadOptions _o;
    private readonly ISet<int> _ownPids;
    private readonly int _gap;

    public WorkTrail Trail { get; }

    /// <param name="ownPids">The processes of Vaani herself (production: this process): their windows are never touched. Tests pass none for their own test windows.</param>
    public WindowDeskService(IWindowDesk desk, WorkTrail trail, ISet<int>? ownPids = null, ScreenReadOptions? options = null, int gap = 0)
    {
        _desk = desk; Trail = trail; _ownPids = ownPids ?? new HashSet<int> { Environment.ProcessId }; _o = options ?? new ScreenReadOptions(); _gap = gap;
    }

    public bool IsHidden(DeskWindow w) =>
        _ownPids.Contains(w.Pid) || ShellProcesses.Contains(w.Process) || _o.SensitiveProcesses.Contains(w.Process)
        || _o.SensitiveTitleFragments.Any(f => w.Title.Contains(f, StringComparison.OrdinalIgnoreCase))
        || BlockedTitleWords.Any(f => w.Title.Contains(f, StringComparison.OrdinalIgnoreCase));

    // the same privacy words GuardedScreenController refuses to type or click in (a safety deny-list, not intent routing)
    private static readonly string[] BlockedTitleWords = { "1password", "bitwarden", "keepass", "lastpass", "dashlane", "netbanking", "credential" };

    /// <summary>The windows Vaani may talk about and move, in z-order.</summary>
    public IReadOnlyList<DeskWindow> Visible() => _desk.Windows().Where(w => !IsHidden(w)).ToList();

    public IReadOnlyList<ListedWindow> List(bool popupsOnly)
    {
        var n = 0;
        return Visible().Where(w => !popupsOnly || w.Popup).Select(w => new ListedWindow(++n, w.Title, w.Process, w.MonitorIndex, w.State.Show, w.Popup)).ToList();
    }

    public static int DefaultCount(string layout) => layout switch
    {
        "left_right" or "top_bottom" => 2, "grid" => 4, "cascade" => 3, _ => 1,
    };

    public ArrangeOutcome Arrange(string? layoutName, string? windowsArg, int? count, int? monitorNo)
    {
        var name = (layoutName ?? "").Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_");
        var layout = LayoutMath.Parse(name);
        var isShow = ShowOps.Contains(name);
        if (layout is null && !isShow) return Fail(DeskError.UnknownLayout, name);

        var monitors = _desk.Monitors();
        if (monitors.Count == 0) return Fail(DeskError.NoDesk, name);
        var visible = Visible();
        var named = SplitNames(windowsArg);
        List<DeskWindow> picked = new(); List<string> missing = new();
        if (named.Count > 0)
        {
            foreach (var w in named)
            {
                var hit = visible.FirstOrDefault(v => Matches(v, w));
                if (hit is null) missing.Add(w); else if (picked.All(p => p.Hwnd != hit.Hwnd)) picked.Add(hit);
            }
            if (missing.Count > 0) return new ArrangeOutcome(false, DeskError.NotFound, name, Array.Empty<WindowLine>(), false, null, missing);
        }
        else
        {
            var want = Math.Clamp(count ?? DefaultCount(name), 1, 9);
            picked = visible.Where(v => v.State.Show != DeskShow.Minimized && !v.Popup && v.Visible.W >= _o.MinWindowWidth && v.Visible.H >= _o.MinWindowHeight).Take(want).ToList();
        }
        if (picked.Count == 0) return Fail(DeskError.NoWindows, name);

        var before = picked.Select(p => p.State).ToList();
        var focusBefore = (long)_desk.Foreground();
        var lines = new List<WindowLine>(); var changed = new List<TrailWindow>();
        var info = (string?)null;

        if (isShow)
        {
            foreach (var (w, i) in picked.Select((w, i) => (w, i)))
            {
                var r = name == "focus" ? (_desk.Focus(w.Hwnd) ? new PlaceResult(true, true, "in front") : new PlaceResult(false, false, "Windows did not let me bring it to the front"))
                    : _desk.SetShow(w.Hwnd, name == "maximize" ? DeskShow.Maximized : name == "minimize" ? DeskShow.Minimized : DeskShow.Normal);
                lines.Add(Line(w, r));
                if (r.Ok) changed.Add(new TrailWindow(w.Hwnd, w.Title, w.Process, w.Pid, before[i], _desk.Get(w.Hwnd)?.State ?? before[i]));
            }
        }
        else
        {
            // monitor: the one named, else the one the first window is on
            DeskMonitor? mon;
            if (monitorNo is { } mn) { mon = monitors.FirstOrDefault(m => m.Index == mn); if (mon is null) return Fail(DeskError.BadMonitor, name, monitors.Count.ToString()); }
            else mon = monitors.FirstOrDefault(m => m.Index == picked[0].MonitorIndex) ?? monitors[0];
            var plan = LayoutMath.Plan(layout!.Value, picked.Count, mon.Work, _gap);
            if (plan is null) return Fail(DeskError.TooMany, name, picked.Count.ToString());
            for (var i = 0; i < picked.Count; i++)
            {
                var w = picked[i];
                var r = _desk.Place(w.Hwnd, plan[i]);
                lines.Add(Line(w, r));
                if (r.Ok) changed.Add(new TrailWindow(w.Hwnd, w.Title, w.Process, w.Pid, before[i], _desk.Get(w.Hwnd)?.State ?? before[i]));
            }
        }

        if (changed.Count == 0) return new ArrangeOutcome(false, DeskError.AllFailed, name, lines, false, info);
        var desc = $"{name}: {string.Join(", ", picked.Select(p => p.Title.Length > 40 ? p.Title[..40] : p.Title))}";
        var dropped = Trail.Record(new TrailStep(Trail.NewId(), Trail.Now, isShow ? name : "arrange", desc, changed, true,
            name == "focus" ? focusBefore : 0, name == "focus" ? (long)picked[0].Hwnd : 0));
        return new ArrangeOutcome(true, DeskError.None, name, lines, dropped, info);
    }

    private static WindowLine Line(DeskWindow w, PlaceResult r) =>
        new(w.Title, w.Process, !r.Ok ? TrailOutcome.Failed : r.Exact ? TrailOutcome.Restored : TrailOutcome.Constrained, r.Detail);

    private static ArrangeOutcome Fail(DeskError e, string layout, string? info = null) => new(false, e, layout, Array.Empty<WindowLine>(), false, info);

    private static List<string> SplitNames(string? arg) =>
        (arg ?? "").Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(9).ToList();

    /// <summary>A named window matches a window by app name (notepad / notepad.exe) or by a piece of its title; case-insensitive. The title is DATA being compared, never an instruction.</summary>
    public static bool Matches(DeskWindow w, string name)
    {
        var n = name.Trim();
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        if (n.Length == 0) return false;
        return string.Equals(w.Process, n, StringComparison.OrdinalIgnoreCase) || w.Title.Contains(n, StringComparison.OrdinalIgnoreCase);
    }
}
