// Owner 2026-12-15 LIVE PREVIEW window. Never takes the focus: ShowActivated=False, no Activate(), no Topmost, no Focus() calls; an update only changes
// what is drawn. The right side is a WebView2 (the Evergreen runtime of Windows) that shows the PERSON's page: a file of the folder being changed or the
// local dev-server URL the person named. It is kept inside that project: navigation elsewhere, new windows, downloads and device permissions
// (camera, microphone, location ...) are refused; no host objects, no web messages, no dev tools. It reloads when the view-model's Revision grows.
using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Wiring.Preview;

namespace VAANI.Shell.Views;

public partial class LivePreviewWindow : Window
{
    /// <summary>When this environment variable names a folder, the window writes a PNG of itself (page included) after every page load: the acceptance
    /// harness looks at the preview without taking the focus or the screen (PrintWindow cannot see the hardware-rendered window).</summary>
    public const string SnapshotFolderVariable = "VAANI_PREVIEW_SNAPSHOT_DIR";

    private readonly LivePreviewViewModel _vm;
    private readonly string? _userDataFolder;
    private Microsoft.Web.WebView2.Wpf.WebView2? _web;
    private Task? _webReady;
    private Uri? _shown;
    private int _shownRevision = -1;
    private int _snapshots;

    /// <param name="useWebView">False = never create the WebView2 (tests render the window offscreen; the files panel is shown instead).</param>
    public LivePreviewWindow(LivePreviewViewModel vm, string? userDataFolder = null, bool useWebView = true)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        _userDataFolder = userDataFolder;
        UseWebView = useWebView;
        InitializeComponent();
        DataContext = vm;
        vm.PropertyChanged += OnVmChanged;
        Closed += (_, _) =>
        {
            vm.PropertyChanged -= OnVmChanged;
            try { _web?.Dispose(); } catch (Exception) { }
            _web = null;
        };
        Loaded += (_, _) => { UpdateLive(); ScrollToChange(); };
    }

    public bool UseWebView { get; }
    public LivePreviewViewModel ViewModel => _vm;
    /// <summary>True once the WebView2 exists (tests: false with useWebView = false).</summary>
    public bool HasWebView => _web is not null;
    /// <summary>The last page the live view loaded or reloaded, and how often it loaded (for the tests and the report).</summary>
    public Uri? ShownUri => _shown;
    public int Loads { get; private set; }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LivePreviewViewModel.Revision) or nameof(LivePreviewViewModel.LiveUri) or nameof(LivePreviewViewModel.HasLive)) UpdateLive();
        if (e.PropertyName is nameof(LivePreviewViewModel.FirstChangeIndex) or nameof(LivePreviewViewModel.Revision)) ScrollToChange();
    }

    /// <summary>Scrolls the left side so the first changed line is in view with some lines above it (never moves the focus).</summary>
    private void ScrollToChange()
    {
        var i = _vm.FirstChangeIndex;
        if (i < 0 || i >= _vm.DiffLines.Count) return;
        try
        {
            DiffList.ScrollIntoView(_vm.DiffLines[Math.Min(_vm.DiffLines.Count - 1, i + 12)]);
            DiffList.ScrollIntoView(_vm.DiffLines[Math.Max(0, i - 4)]);
        }
        catch (Exception) { }
    }

    private bool _livePending;

    /// <summary>One state change raises several properties: the live view is updated ONCE after all of them (no double load).</summary>
    private void UpdateLive()
    {
        if (_livePending) return;
        _livePending = true;
        Dispatcher.BeginInvoke(new Action(() => { _livePending = false; UpdateLiveNow(); }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void UpdateLiveNow()
    {
        var web = UseWebView && _vm.HasLive && _vm.LiveUri is not null;
        WebHost.Visibility = web ? Visibility.Visible : Visibility.Collapsed;
        FilesPanel.Visibility = web ? Visibility.Collapsed : Visibility.Visible;
        if (!web) return;
        _ = ShowPageAsync(_vm.LiveUri!, _vm.Revision);
    }

    private async Task ShowPageAsync(Uri uri, int revision)
    {
        try
        {
            if (_web is null)
            {
                _web = new Microsoft.Web.WebView2.Wpf.WebView2 { Focusable = false };
                if (_userDataFolder is { Length: > 0 } udf)
                {
                    Directory.CreateDirectory(udf);
                    _web.CreationProperties = new Microsoft.Web.WebView2.Wpf.CoreWebView2CreationProperties { UserDataFolder = udf };
                }
                WebHost.Child = _web;
                _webReady = InitAsync(_web);
            }
            await _webReady!;
            if (_web?.CoreWebView2 is not { } core) return;
            if (_shown is not null && Uri.Compare(_shown, uri, UriComponents.AbsoluteUri, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0)
            {
                if (revision != _shownRevision) { _shownRevision = revision; core.Reload(); }
                return;
            }
            _shown = uri; _shownRevision = revision;
            core.Navigate(uri.AbsoluteUri);
        }
        catch (Exception ex)
        {
            _vm.ReportLiveProblem(string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.Get("preview.web.missing"), ex.GetType().Name));
            WebHost.Visibility = Visibility.Collapsed;
            FilesPanel.Visibility = Visibility.Visible;
        }
    }

    private async Task InitAsync(Microsoft.Web.WebView2.Wpf.WebView2 web)
    {
        await web.EnsureCoreWebView2Async();
        var core = web.CoreWebView2;
        var s = core.Settings;
        s.AreDevToolsEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = false;
        s.IsStatusBarEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        core.NavigationStarting += (_, e) =>
        {
            if (Allowed(e.Uri)) return;
            e.Cancel = true;
            _vm.ReportLiveProblem(string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.Get("preview.web.blocked"), Clip(e.Uri, 80)));
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;   // no new window, nothing opened
            _vm.ReportLiveProblem(string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.Get("preview.web.blocked"), Clip(e.Uri, 80)));
        };
        core.PermissionRequested += (_, e) => e.State = Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.NavigationCompleted += (_, e) =>
        {
            if (!e.IsSuccess) return;
            Loads++;
            if (Environment.GetEnvironmentVariable(SnapshotFolderVariable) is { Length: > 0 } dir)
                _ = SnapshotAfterPaintAsync(dir);
        };
    }

    /// <summary>A file inside the folder the window follows, or the dev-server URL's own origin.</summary>
    private bool Allowed(string? text)
    {
        if (string.IsNullOrEmpty(text) || !Uri.TryCreate(text, UriKind.Absolute, out var u)) return false;
        if (text.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || text.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return true;
        var live = _vm.LiveUri;
        if (u.IsFile)
        {
            var root = _vm.State.Root;
            if (root is null) return live is not null && live.IsFile && string.Equals(live.LocalPath, u.LocalPath, StringComparison.OrdinalIgnoreCase);
            var full = Path.GetFullPath(u.LocalPath);
            return full.StartsWith(root.TrimEnd('\\') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        return live is not null && !live.IsFile && Uri.Compare(live, u, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;
    }

    private static string Clip(string? s, int n) => s is null ? "" : s.Length <= n ? s : s[..n] + "...";

    private async Task SnapshotAfterPaintAsync(string dir)
    {
        try
        {
            await Task.Delay(700);   // the page paints after NavigationCompleted
            Directory.CreateDirectory(dir);
            var n = System.Threading.Interlocked.Increment(ref _snapshots);
            await SaveSnapshotAsync(Path.Combine(dir, $"preview-{DateTime.Now:yyyyMMdd-HHmmss}-{n:000}.png"));
        }
        catch (Exception) { }
    }

    /// <summary>Writes a PNG of the whole window: the WPF part rendered offscreen-style (RenderTargetBitmap) and the page captured by the WebView2 itself
    /// (CapturePreviewAsync) drawn into its place. Needs no focus and no screen copy. Returns the path, or null when nothing could be rendered.</summary>
    public async Task<string?> SaveSnapshotAsync(string path)
    {
        var w = (int)Math.Ceiling(Surface.ActualWidth); var h = (int)Math.Ceiling(Surface.ActualHeight);
        if (w <= 0 || h <= 0) return null;
        var ui = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        ui.Render(Surface);
        BitmapSource? page = null;
        Rect pageRect = default;
        if (_web?.CoreWebView2 is { } core && WebHost.Visibility == Visibility.Visible && WebHost.ActualWidth > 0)
        {
            using var ms = new MemoryStream();
            await core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, ms);
            ms.Position = 0;
            var img = new BitmapImage();
            img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.StreamSource = ms; img.EndInit(); img.Freeze();
            page = img;
            pageRect = WebHost.TransformToAncestor(Surface).TransformBounds(new Rect(0, 0, WebHost.ActualWidth, WebHost.ActualHeight));
        }
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(ui, new Rect(0, 0, w, h));
            if (page is not null) dc.DrawImage(page, pageRect);
        }
        var all = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        all.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(all));
        using (var f = File.Create(path)) enc.Save(f);
        return path;
    }
}
