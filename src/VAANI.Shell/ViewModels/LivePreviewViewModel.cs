// Owner 2026-12-15 (Live Preview): the view-model of the Live Preview window. It turns the hub's immutable state (VAANI.Wiring.Preview.LivePreviewState)
// into what the window shows: header (title, folder, status), the LEFT side (the file that changed last, every line, the change highlighted, scrolled
// to the first changed line) and the RIGHT side (the live page URI that reloads when Revision grows; or, for a project without a web page, the changed
// files and the last test). No window needed: tests drive Apply() directly.
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using VAANI.Shell.Theme;
using VAANI.Wiring.Preview;

namespace VAANI.Shell.ViewModels;

/// <summary>One line on the left side. <see cref="Kind"/> = "same" / "added" / "removed" (the XAML colours by it).</summary>
public sealed record PreviewDiffLineViewModel(string Kind, string Marker, string Number, string Text)
{
    public bool IsChange => Kind != "same";
}

public sealed class LivePreviewViewModel : ObservableBase
{
    private readonly Action<Action> _post;
    private LivePreviewState _state = LivePreviewState.Empty;

    public LivePreviewViewModel(Action<Action>? post = null) => _post = Poster(post);

    /// <summary>Follows a hub: the current state now, every later state through the post delegate (the UI thread).</summary>
    public IDisposable Attach(LivePreviewHub hub)
    {
        ArgumentNullException.ThrowIfNull(hub);
        Action<LivePreviewState> h = s => _post(() => Apply(s));
        hub.Changed += h;
        Apply(hub.Current);
        return new Unsubscribe(() => hub.Changed -= h);
    }

    private sealed class Unsubscribe(Action a) : IDisposable
    {
        private Action? _a = a;
        public void Dispose() => System.Threading.Interlocked.Exchange(ref _a, null)?.Invoke();
    }

    public ObservableCollection<PreviewDiffLineViewModel> DiffLines { get; } = new();
    public ObservableCollection<string> ChangedFiles { get; } = new();

    private string _title = "", _folder = "", _status = "", _statusTone = "muted", _fileText = "", _countsText = "", _emptyText = "", _testText = "", _testTone = "muted";
    private string _liveText = "", _problem = "", _editsText = "";
    private bool _hasDiff, _hasLive, _hasTask, _isRunning;
    private int _firstChange = -1, _revision;
    private Uri? _liveUri;

    public string Title { get => _title; private set => Set(ref _title, value); }
    public string FolderText { get => _folder; private set => Set(ref _folder, value); }
    public string StatusText { get => _status; private set => Set(ref _status, value); }
    /// <summary>StatusTone: "info" (running) / "ok" / "warn" / "muted".</summary>
    public string StatusTone { get => _statusTone; private set => Set(ref _statusTone, value); }
    public bool HasTask { get => _hasTask; private set => Set(ref _hasTask, value); }
    public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }
    public string FileText { get => _fileText; private set => Set(ref _fileText, value); }
    public string CountsText { get => _countsText; private set => Set(ref _countsText, value); }
    public string EditsText { get => _editsText; private set => Set(ref _editsText, value); }
    public bool HasDiff { get => _hasDiff; private set => Set(ref _hasDiff, value); }
    /// <summary>What the left side says when it has no lines (idle / nothing changed yet).</summary>
    public string EmptyText { get => _emptyText; private set => Set(ref _emptyText, value); }
    /// <summary>Index of the first changed line in <see cref="DiffLines"/> (-1 = none): the window scrolls there.</summary>
    public int FirstChangeIndex { get => _firstChange; private set => Set(ref _firstChange, value); }
    public bool HasLive { get => _hasLive; private set => Set(ref _hasLive, value); }
    public Uri? LiveUri { get => _liveUri; private set => Set(ref _liveUri, value); }
    public string LiveText { get => _liveText; private set => Set(ref _liveText, value); }
    public string TestText { get => _testText; private set => Set(ref _testText, value); }
    /// <summary>StatusTone: "ok" / "bad" / "warn" / "muted".</summary>
    public string TestTone { get => _testTone; private set => Set(ref _testTone, value); }
    public string ProblemText { get => _problem; private set => Set(ref _problem, value); }
    /// <summary>Grows with every change of the hub's state: the live view reloads when it grows.</summary>
    public int Revision { get => _revision; private set => Set(ref _revision, value); }
    public LivePreviewState State => _state;

    /// <summary>The window says a live-view problem in words (the WebView2 runtime is missing, a link was kept inside the project).</summary>
    public void ReportLiveProblem(string text) => ProblemText = text ?? "";

    /// <summary>Shows one state (call on the UI thread).</summary>
    public void Apply(LivePreviewState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var revisionChanged = s.Revision != _state.Revision;
        var diffChanged = !ReferenceEquals(s.Diff, _state.Diff) || DiffLines.Count == 0 && s.Diff is { Lines.Count: > 0 };
        _state = s;
        HasTask = s.Root is not null;
        IsRunning = s.Running;
        Title = s.Root is null ? UiText.Get("preview.heading") : s.Title;
        FolderText = s.Root ?? "";
        (StatusText, StatusTone) = s.Root is null ? ("", "muted")
            : s.Running ? (UiText.Get("preview.status.running"), "info")
            : s.End is null ? (UiText.Get("preview.status.watching"), "muted")
            : s.End is "Finished" or "Saved" ? (UiText.Get("preview.status.done"), "ok")
            : (string.Format(CultureInfo.CurrentCulture, UiText.Get("preview.status.stopped"), s.End), "warn");

        // ---- left: the file and its last change ----
        FileText = s.File ?? "";
        EditsText = s.Edits > 0 ? string.Format(CultureInfo.CurrentCulture, UiText.Get("preview.edits"), s.Edits) : "";
        if (diffChanged)
        {
            DiffLines.Clear();
            if (s.Diff is { } d)
                foreach (var l in d.Lines)
                    DiffLines.Add(new PreviewDiffLineViewModel(
                        l.Kind switch { DiffKind.Added => "added", DiffKind.Removed => "removed", _ => "same" },
                        l.Kind switch { DiffKind.Added => "+", DiffKind.Removed => "-", _ => " " },
                        (l.Kind == DiffKind.Removed ? l.OldNumber : l.NewNumber).ToString(CultureInfo.InvariantCulture),
                        l.Text));
        }
        HasDiff = DiffLines.Count > 0;
        FirstChangeIndex = s.IsChange && s.Diff is { } dd ? dd.FirstChange : -1;
        CountsText = s.IsChange && s.Diff is { } dc
            ? string.Format(CultureInfo.CurrentCulture, UiText.Get(dc.Exact ? "preview.counts" : "preview.counts.inexact"), dc.Added, dc.Removed) : "";
        EmptyText = s.Root is null ? UiText.Get("preview.idle") : s.Diff is null ? UiText.Get("preview.nofile") : s.IsChange ? "" : UiText.Get("preview.nochange");

        // ---- right: the live page, or the changed files + the last test ----
        HasLive = s.LiveKind != PreviewLiveKind.None && s.LiveUri is not null;
        LiveUri = s.LiveUri;
        LiveText = s.LiveUri is { } u ? (u.IsFile ? u.LocalPath : u.ToString()) : (s.Root is null ? "" : UiText.Get("preview.nolive"));
        if (!ChangedFiles.SequenceEqual(s.ChangedFiles))
        {
            ChangedFiles.Clear();
            foreach (var f in s.ChangedFiles) ChangedFiles.Add(f);
        }
        (TestText, TestTone) = s.LastTest is not { } t ? (UiText.Get("preview.notest"), "muted")
            : !t.Started ? (string.Format(CultureInfo.CurrentCulture, UiText.Get("preview.test.notrun"), t.Summary), "warn")
            : t.Passed ? (string.Format(CultureInfo.CurrentCulture, UiText.Get("preview.test.passed"), t.Command + " - " + t.Summary), "ok")
            : (string.Format(CultureInfo.CurrentCulture, UiText.Get("preview.test.failed"), t.Command + " - " + t.Summary), "bad");
        ProblemText = s.Problem ?? "";
        if (revisionChanged || Revision == 0) Revision = s.Revision;
    }
}
