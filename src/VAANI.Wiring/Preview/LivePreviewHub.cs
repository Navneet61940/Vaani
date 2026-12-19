// Owner 2026-12-15 (Live Preview). The hub between a running code task and the preview window: it HEARS the task (ICodeTaskObserver), keeps one
// immutable state (which folder, which file changed last and its diff, the changed files, the last test, what the live view shows) and raises Changed.
// The window (VAANI.Shell) only renders that state; it is opened / closed ONLY through the window bridge when the person asks (preview_show /
// preview_hide). When a code task starts and the window is not open, Vaani OFFERS it once in words ("live preview dekhna hai?"); she never opens a
// window nobody asked for. A dev-server URL is shown only when the person names it (the loop cannot start servers); Vaani never starts a server.
using VAANI.Core.Models;

namespace VAANI.Wiring.Preview;

public enum PreviewLiveKind { None, File, Url }

public enum PreviewWindowCommand { Show, ShowLarge, Hide }

public sealed record PreviewTest(string Command, bool Started, bool Passed, string Summary);

/// <summary>What the preview window shows. <see cref="Revision"/> grows with every change: the live view reloads when it grows.</summary>
public sealed record LivePreviewState
{
    public int Revision { get; init; }
    public string? TaskId { get; init; }
    /// <summary>The folder the window follows (a running task's folder or the folder the person named).</summary>
    public string? Root { get; init; }
    public CodeTaskKind? Kind { get; init; }
    public string Title { get; init; } = "";
    public bool Running { get; init; }
    /// <summary>How the task ended (null while it runs or when only a folder is watched).</summary>
    public string? End { get; init; }
    public IReadOnlyList<string> ChangedFiles { get; init; } = Array.Empty<string>();
    public int Edits { get; init; }
    /// <summary>The file shown on the left (relative to <see cref="Root"/>).</summary>
    public string? File { get; init; }
    public LineDiffResult? Diff { get; init; }
    /// <summary>True when <see cref="Diff"/> is a change; false when the left side only shows the page file (nothing changed yet).</summary>
    public bool IsChange { get; init; }
    public PreviewTest? LastTest { get; init; }
    public PreviewLiveKind LiveKind { get; init; }
    public Uri? LiveUri { get; init; }
    /// <summary>A problem the window must say in words (a file could not be read), or null.</summary>
    public string? Problem { get; init; }

    public static LivePreviewState Empty { get; } = new();
}

/// <summary>Where preview_show / preview_hide reach the window. The shell attaches <see cref="Target"/> / <see cref="IsShown"/>; without a shell (tests,
/// a headless run) both stay null and the actions say honestly that no preview window is available.</summary>
public sealed class PreviewWindowBridge
{
    public Func<PreviewWindowCommand, bool>? Target { get; set; }
    public Func<bool>? IsShown { get; set; }
    public bool Attached => Target is not null;

    public bool Send(PreviewWindowCommand command)
    {
        var t = Target;
        if (t is null) return false;
        try { return t(command); } catch (Exception) { return false; }
    }

    public bool Shown
    {
        get
        {
            var s = IsShown;
            if (s is null) return false;
            try { return s(); } catch (Exception) { return false; }
        }
    }
}

public sealed class LivePreviewHub : ICodeTaskObserver
{
    private readonly object _sync = new();
    private LivePreviewState _state = LivePreviewState.Empty;
    private readonly List<string> _changed = new();
    private readonly HashSet<string> _offered = new(StringComparer.Ordinal);
    private Uri? _devUrl;
    private string? _devRoot;
    private string? _pinnedPage;
    private string? _lastHtml;

    /// <param name="dataFolder">Where the live view keeps its browser profile (&lt;data&gt;\preview). Null = the window's default.</param>
    public LivePreviewHub(string? dataFolder = null) => DataFolder = dataFolder;

    public string? DataFolder { get; }
    public PreviewWindowBridge Window { get; } = new();

    /// <summary>Says a short line to the person (the runtime's chat announcement): the one-time offer of the preview when a code task starts.</summary>
    public Action<string, LanguageCode>? Offer { get; set; }

    public LivePreviewState Current { get { lock (_sync) return _state; } }

    /// <summary>The person's last sentence that offered the preview actions (PreviewWiring.Hint), or null.</summary>
    public string? LastAsk { get; set; }

    /// <summary>Raised after every state change, on the thread that changed it (the window marshals to its own thread).</summary>
    public event Action<LivePreviewState>? Changed;

    // ---------------- the task's events ----------------

    public void Started(CodeTaskStart start)
    {
        LivePreviewState s;
        lock (_sync)
        {
            _changed.Clear();
            _lastHtml = null;
            var root = Norm(start.Root);
            if (_devRoot is not null && !string.Equals(_devRoot, root, StringComparison.OrdinalIgnoreCase)) { _devUrl = null; _devRoot = null; }
            if (_pinnedPage is not null && !IsInside(root, _pinnedPage)) _pinnedPage = null;
            s = _state = new LivePreviewState
            {
                Revision = _state.Revision + 1, TaskId = start.TaskId, Root = root, Kind = start.Kind, Title = start.Title, Running = true,
                File = _pinnedPage is { } p ? Rel(root, p) : null, Diff = _pinnedPage is { } pp ? Whole(pp) : null,
            };
            s = _state = WithLive(s, null);
        }
        Raise(s);
        // the one-time OFFER (never an open): only when a window exists to show and it is not already open
        bool offer;
        lock (_sync) offer = Window.Attached && !Window.Shown && _offered.Add(start.TaskId);
        if (offer) { try { Offer?.Invoke(PreviewText.Offer(start.Language, start.Title), start.Language); } catch (Exception) { } }
    }

    public void FileChanged(CodeFileChange change)
    {
        var root = Norm(change.Root);
        var full = Path.GetFullPath(Path.Combine(root, change.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
        string? before = null, after = null, problem = null;
        try { after = File.ReadAllText(full); } catch (Exception ex) { problem = "the changed file could not be read (" + ex.GetType().Name + ")"; }
        if (!change.Created && change.BeforePath is { } bp)
        {
            try { before = File.ReadAllText(bp); } catch (Exception ex) { problem ??= "the copy from before the change could not be read (" + ex.GetType().Name + ")"; }
        }
        var diff = LineDiff.Compute(before ?? "", after ?? "");
        LivePreviewState s;
        lock (_sync)
        {
            if (_state.TaskId != change.TaskId) return;   // an event of a task the window no longer follows
            var rel = change.RelativePath.Replace('/', Path.DirectorySeparatorChar);
            if (!_changed.Contains(rel, StringComparer.OrdinalIgnoreCase)) _changed.Add(rel);
            if (IsHtml(full)) _lastHtml = full;
            s = _state with
            {
                Revision = _state.Revision + 1, File = rel, Diff = diff, IsChange = true, ChangedFiles = _changed.ToList(), Edits = _state.Edits + 1, Problem = problem,
            };
            s = _state = WithLive(s, full);
        }
        Raise(s);
    }

    public void TestRan(CodeTestResult test)
    {
        LivePreviewState s;
        lock (_sync)
        {
            if (_state.TaskId != test.TaskId) return;
            s = _state = _state with { Revision = _state.Revision + 1, LastTest = new PreviewTest(test.Command, test.Started, test.Passed, test.Summary) };
        }
        Raise(s);
    }

    public void Finished(CodeTaskEnd end)
    {
        LivePreviewState s;
        lock (_sync)
        {
            if (_state.TaskId != end.TaskId) return;
            s = _state = _state with { Revision = _state.Revision + 1, Running = false, End = end.End };
        }
        Raise(s);
    }

    // ---------------- what the person asked to see ----------------

    /// <summary>The person named a folder (or a page file in it) to preview. Null = refused (the reason in <paramref name="why"/>).</summary>
    public LivePreviewState? Watch(string folderOrFile, string? dataRoot, out string why)
    {
        why = "";
        string full;
        try { full = Path.GetFullPath(folderOrFile.Trim().Trim('"', '\'')).TrimEnd('\\', '/'); }
        catch (Exception) { why = "that is not a usable path"; return null; }
        string root; string? page = null;
        if (File.Exists(full)) { root = Path.GetDirectoryName(full)!; page = full; }
        else if (Directory.Exists(full)) root = full;
        else { why = "the folder or file was not found on this PC"; return null; }
        if (VAANI.Agents.RepoFix.RepoFolderPolicy.Refusal(root, dataRoot) is { } refusal) { why = refusal; return null; }
        LivePreviewState s;
        lock (_sync)
        {
            _pinnedPage = page is not null && IsHtml(page) ? page : null;
            var same = _state.Root is { } r && string.Equals(r, root, StringComparison.OrdinalIgnoreCase);
            if (same && _state.TaskId is not null)
            {
                // the folder of the running (or just finished) task: keep its last change (live 2026-12-15: "is page ko bada karo" named the folder
                // again and the finished task's diff was replaced by the plain file)
                s = _state = WithLive(_state with { Revision = _state.Revision + 1 }, null);
            }
            else
            {
                _changed.Clear(); _lastHtml = null;
                if (_devRoot is not null && !string.Equals(_devRoot, root, StringComparison.OrdinalIgnoreCase)) { _devUrl = null; _devRoot = null; }
                var show = page ?? FirstPage(root);
                s = new LivePreviewState { Revision = _state.Revision + 1, Root = root, Title = Path.GetFileName(root), File = show is null ? null : Rel(root, show), Diff = show is null ? null : Whole(show) };
                s = _state = WithLive(s, null);
            }
        }
        Raise(s);
        return s;
    }

    /// <summary>The person named the local dev-server URL of the project (http(s) on this PC only). Null = refused (<paramref name="why"/>).</summary>
    public LivePreviewState? UseDevServer(string url, out string why)
    {
        why = "";
        if (!IsLocalUrl(url, out var uri)) { why = "only a local dev-server address on this PC (http://localhost:PORT or http://127.0.0.1:PORT) can be shown"; return null; }
        LivePreviewState s;
        lock (_sync)
        {
            _devUrl = uri;
            _devRoot = _state.Root;
            s = _state = WithLive(_state with { Revision = _state.Revision + 1 }, null);
        }
        Raise(s);
        return s;
    }

    public static bool IsLocalUrl(string? text, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        if (!(u.IsLoopback || string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase))) return false;
        uri = u;
        return true;
    }

    // ---------------- helpers ----------------

    private void Raise(LivePreviewState s)
    {
        var h = Changed;
        if (h is null) return;
        foreach (var d in h.GetInvocationList().Cast<Action<LivePreviewState>>())
        {
            try { d(s); } catch (Exception) { /* a listener never breaks the task */ }
        }
    }

    /// <summary>The live view for a state: the person's dev URL, else the page that just changed, the page the person named, the last changed page of
    /// this task, index.html of the folder or of one of its direct sub-folders; else nothing (the window then shows the changed files and the test).</summary>
    private LivePreviewState WithLive(LivePreviewState s, string? justChanged)
    {
        if (_devUrl is not null) return s with { LiveKind = PreviewLiveKind.Url, LiveUri = _devUrl };
        if (s.Root is not { } root) return s with { LiveKind = PreviewLiveKind.None, LiveUri = null };
        var page = (justChanged is not null && IsHtml(justChanged) ? justChanged : null)
            ?? (_pinnedPage is { } p && File.Exists(p) ? p : null)
            ?? (_lastHtml is { } l && File.Exists(l) ? l : null)
            ?? FirstPage(root);
        return page is null ? s with { LiveKind = PreviewLiveKind.None, LiveUri = null } : s with { LiveKind = PreviewLiveKind.File, LiveUri = new Uri(page) };
    }

    private static readonly string[] SkipFolders = { "node_modules", ".git", "bin", "obj", ".vs", ".idea", "__pycache__" };

    /// <summary>index.html (or .htm) of the folder, else of its direct sub-folders in name order.</summary>
    public static string? FirstPage(string root)
    {
        foreach (var n in new[] { "index.html", "index.htm" }) { var f = Path.Combine(root, n); if (File.Exists(f)) return f; }
        try
        {
            foreach (var d in Directory.EnumerateDirectories(root).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (SkipFolders.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)) continue;
                foreach (var n in new[] { "index.html", "index.htm" }) { var f = Path.Combine(d, n); if (File.Exists(f)) return f; }
            }
        }
        catch (Exception) { }
        return null;
    }

    private static LineDiffResult? Whole(string file)
    {
        try { return LineDiff.Compute(File.ReadAllText(file), File.ReadAllText(file)); } catch (Exception) { return null; }
    }

    public static bool IsHtml(string path) => path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);

    private static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');

    private static string Rel(string root, string full) => Path.GetRelativePath(root, full);

    private static bool IsInside(string root, string file) =>
        Path.GetFullPath(file).StartsWith(root.TrimEnd('\\') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
