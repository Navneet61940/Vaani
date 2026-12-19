// Owner 2026-12-17: "like Skydive on the Mac, now for Windows": by default only the avatar is on the screen: no title bar, no minimize / maximize, always on top, with a voice
// button, a move handle (drag the figure anywhere), a settings button and a "GUI" button that opens the full window. The avatar is the SAME visual the main window uses (moved
// between the two hosts), so its state, lip sync and face follow the conversation either way.
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using VAANI.Render.Hologram;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using VAANI.Shell.Startup;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Views;

public sealed class AvatarOverlayWindow : Window
{
    private static readonly (double W, double H)[] Sizes = { (230, 330), (320, 460), (430, 620) };

    private readonly MainViewModel _vm;
    private readonly ShellMode _mode;
    private readonly Action _openGui, _openSettings, _quit;
    private readonly ContentControl _host = new() { IsTabStop = false, Focusable = false };
    private readonly Border _bubble = new();
    private readonly TextBlock _bubbleText = new();
    private readonly Border _strip = new();
    // owner 2026-12-18: a visible "Vaani is thinking" pill (animated dots) while she works on something, so the person never wonders whether she heard
    private readonly Border _think = new();
    private readonly TextBlock _thinkText = new();
    private readonly DispatcherTimer _thinkTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };
    private int _thinkStep;
    private bool _hubBusy;
    private readonly Button _micButton = new();
    private readonly DispatcherTimer _bubbleTimer = new() { Interval = TimeSpan.FromSeconds(16) };

    public AvatarOverlayWindow(MainViewModel vm, ShellMode mode, Action openGui, Action openSettings, Action quit)
    {
        _vm = vm; _mode = mode; _openGui = openGui; _openSettings = openSettings; _quit = quit;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; Topmost = true; ShowActivated = false;
        AutomationProperties.SetName(this, "Vaani avatar overlay");
        Title = "Vaani";
        ApplySize(_mode.OverlaySize);
        BuildContent();
        ContextMenu = BuildMenu();
        // placed once the window has a handle (the check reads the real monitors), then the avatar's render size follows THIS monitor's DPI
        Loaded += (_, _) => { Place(); PushRenderSize(); };
        _bubbleTimer.Tick += (_, _) => { _bubbleTimer.Stop(); _bubble.Visibility = Visibility.Collapsed; };
        _vm.PropertyChanged += OnVm;
        _thinkTimer.Tick += (_, _) => { _thinkStep = (_thinkStep + 1) % 4; _thinkText.Text = UiText.Get("stage.state.thinking") + new string('.', _thinkStep); };
        VAANI.Wiring.LiveMode.LiveCompanionHub.Busy += OnHubBusy;
        Closed += (_, _) => { VAANI.Wiring.LiveMode.LiveCompanionHub.Busy -= OnHubBusy; _thinkTimer.Stop(); };
        _vm.Mic.PropertyChanged += (_, _) => UpdateMic();
        Closed += (_, _) => { _vm.PropertyChanged -= OnVm; _bubbleTimer.Stop(); };
        UiText.LanguageChanged += RefreshTexts;
        _homeTimer.Tick += (_, _) => { _homeTimer.Stop(); FlyHome(); };
        VAANI.Wiring.LiveMode.LiveCompanionHub.Target += OnLiveTarget;
        Closed += (_, _) => VAANI.Wiring.LiveMode.LiveCompanionHub.Target -= OnLiveTarget;
    }

    // ---- the companion flies to where Vaani acts (Live Mode), waits a moment, and goes home ----
    private readonly DispatcherTimer _homeTimer = new() { Interval = TimeSpan.FromMilliseconds(1800) };
    private (double Left, double Top)? _home;

    private void OnLiveTarget(int px, int py) => Dispatcher.BeginInvoke(new Action(() => FlyTo(px, py)));

    public void FlyTo(double screenPxX, double screenPxY)
    {
        if (!IsVisible) return;
        double dpi = 1.0; try { dpi = VisualTreeHelper.GetDpi(this).DpiScaleX; } catch (InvalidOperationException) { }
        _home ??= (Left, Top);
        var (l, t) = VAANI.Shell.Overlay.CompanionPlacement.Land(screenPxX / dpi, screenPxY / dpi, Width, Height,
            SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight);
        MoveTo(l, t, 420);
        _homeTimer.Stop(); _homeTimer.Start();
    }

    private void FlyHome() { if (_home is { } h) { MoveTo(h.Left, h.Top, 600); _home = null; } }

    private void MoveTo(double left, double top, int ms)
    {
        var ease = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut };
        BeginAnimation(LeftProperty, new System.Windows.Media.Animation.DoubleAnimation(left, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        BeginAnimation(TopProperty, new System.Windows.Media.Animation.DoubleAnimation(top, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
    }

    private void BuildContent()
    {
        var root = new Grid { Background = Brushes.Transparent };
        // dragging the figure moves the window (the whole overlay is the handle)
        root.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not Button) { _homeTimer.Stop(); _home = null; BeginAnimation(LeftProperty, null); BeginAnimation(TopProperty, null); try { DragMove(); _mode.SetPosition(Left, Top); } catch (InvalidOperationException) { } } };
        root.Children.Add(_host);

        _bubbleText.TextWrapping = TextWrapping.Wrap; _bubbleText.Foreground = Brushes.White; _bubbleText.FontSize = 14; _bubbleText.MaxHeight = 120;
        _bubbleText.TextTrimming = TextTrimming.CharacterEllipsis;
        _bubble.Child = _bubbleText; _bubble.Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x10, 0x1A, 0x3A)); _bubble.CornerRadius = new CornerRadius(14);
        _bubble.Padding = new Thickness(12, 8, 12, 8); _bubble.Margin = new Thickness(8, 0, 8, 12); _bubble.VerticalAlignment = VerticalAlignment.Bottom; _bubble.Visibility = Visibility.Collapsed;
        _bubble.IsHitTestVisible = false;
        root.Children.Add(_bubble);

        _thinkText.Foreground = Brushes.White; _thinkText.FontSize = 14; _thinkText.FontWeight = FontWeights.SemiBold; _thinkText.MinWidth = 120;
        var dot = new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(Color.FromRgb(0x7F, 0xD4, 0xFF)), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        var tr = new StackPanel { Orientation = Orientation.Horizontal }; tr.Children.Add(dot); tr.Children.Add(_thinkText);
        _think.Child = tr; _think.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x10, 0x1A, 0x3A)); _think.CornerRadius = new CornerRadius(16); _think.Padding = new Thickness(12, 6, 14, 6);
        _think.HorizontalAlignment = HorizontalAlignment.Center; _think.VerticalAlignment = VerticalAlignment.Bottom; _think.Margin = new Thickness(0, 0, 0, 8);
        _think.IsHitTestVisible = false; _think.Visibility = Visibility.Collapsed;
        root.Children.Add(_think);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _micButton.Click += (_, _) => _vm.Conversation.MicCommand.Execute(null);
        row.Children.Add(Make(_micButton, "", "overlay.mic"));
        row.Children.Add(Make(new Button(), "", "overlay.settings", (_, _) => _openSettings()));
        row.Children.Add(Make(new Button(), "", "overlay.gui", (_, _) => _openGui()));
        row.Children.Add(Make(new Button(), "", "overlay.quit", (_, _) => _quit()));
        _strip.Child = row; _strip.Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x10, 0x1A, 0x3A)); _strip.CornerRadius = new CornerRadius(24); _strip.Padding = new Thickness(8, 4, 8, 4);
        _strip.HorizontalAlignment = HorizontalAlignment.Center; _strip.VerticalAlignment = VerticalAlignment.Top; _strip.Margin = new Thickness(0, 4, 0, 0); _strip.Opacity = 0;
        void Fade(double to) => _strip.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(150)));
        root.MouseEnter += (_, _) => Fade(1); root.MouseLeave += (_, _) => Fade(0);
        root.Children.Add(_strip);
        Content = root;
        UpdateMic();
    }

    private static Button Make(Button b, string glyph, string key, RoutedEventHandler? click = null)
    {
        b.Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        b.Width = 40; b.Height = 40; b.Margin = new Thickness(2); b.BorderThickness = new Thickness(0); b.Cursor = Cursors.Hand;
        b.Template = IconButtonTemplate();
        b.ToolTip = UiText.Get(key); b.Tag = key;
        AutomationProperties.SetName(b, UiText.Get(key)); AutomationProperties.SetAutomationId(b, "Overlay_" + key.Split('.')[1]);
        if (click is not null) b.Click += click;
        return b;
    }

    private static ControlTemplate IconButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Bg");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(20));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(cp);
        var t = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), "Bg"));
        t.Triggers.Add(hover);
        return t;
    }

    private ContextMenu BuildMenu()
    {
        var m = new ContextMenu();
        void Add(string key, Action a) { var i = new MenuItem { Header = UiText.Get(key), Tag = key }; i.Click += (_, _) => a(); m.Items.Add(i); }
        Add("overlay.gui", _openGui); Add("overlay.settings", _openSettings);
        m.Items.Add(new Separator());
        Add("overlay.size.small", () => Resize(0)); Add("overlay.size.medium", () => Resize(1)); Add("overlay.size.large", () => Resize(2));
        m.Items.Add(new Separator());
        Add("overlay.quit", _quit);
        return m;
    }

    private void RefreshTexts()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (Content is Grid) foreach (var b in LogicalTreeHelper.GetChildren(_strip.Child as DependencyObject ?? this)) if (b is Button bt && bt.Tag is string k) { bt.ToolTip = UiText.Get(k); AutomationProperties.SetName(bt, UiText.Get(k)); }
            if (ContextMenu is { } cm) foreach (var o in cm.Items) if (o is MenuItem mi && mi.Tag is string k) mi.Header = UiText.Get(k);
        }));
    }

    private void UpdateMic()
    {
        var on = _vm.Mic.State == MicState.Listening;
        if (_micButton.Content is TextBlock t) { t.Text = on ? "" : ""; t.Foreground = on ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)) : Brushes.White; }
        _micButton.ToolTip = UiText.Get(on ? "overlay.mic.stop" : "overlay.mic");
    }

    private void OnHubBusy(bool on) => Dispatcher.BeginInvoke(new Action(() => { _hubBusy = on; RefreshThinking(); }));

    private void RefreshThinking()
    {
        var show = (_hubBusy || _vm.PresenceState is AvatarState.Thinking or AvatarState.Working) && _vm.PresenceState != AvatarState.Speaking;
        if (show == (_think.Visibility == Visibility.Visible)) return;
        _think.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) { _thinkStep = 0; _thinkText.Text = UiText.Get("stage.state.thinking"); _thinkTimer.Start(); } else _thinkTimer.Stop();
    }

    private void OnVm(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.PresenceState)) { Dispatcher.BeginInvoke(new Action(RefreshThinking)); return; }
        if (e.PropertyName != nameof(MainViewModel.LatestReply)) return;
        var text = _vm.LatestReply;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (string.IsNullOrWhiteSpace(text)) { _bubble.Visibility = Visibility.Collapsed; return; }
            _bubbleText.Text = text; _bubble.Visibility = Visibility.Visible; _bubbleTimer.Stop(); _bubbleTimer.Start();
        }));
    }

    private void ApplySize(int size)
    {
        var (w, h) = Sizes[Math.Clamp(size, 0, 2)];
        Width = w; Height = h;
        PushRenderSize();
    }

    private void Resize(int size) { _mode.SetSize(size); ApplySize(size); Place(keepPosition: true); }

    private void PushRenderSize()
    {
        double dpi = 1.0; try { dpi = VisualTreeHelper.GetDpi(this).DpiScaleX; } catch (InvalidOperationException) { }
        if (Application.Current is App { Avatar.Surface: RenderedAvatarSurface r })
        {
            r.StageBackground = BackgroundMode.PremultipliedAlpha;
            r.SetStage((int)(Width * dpi), (int)(Height * dpi), VAANI.Render.AvatarFraming.FullBody);
        }
    }

    /// <summary>Open list item 3 (2026-12-17): dragged to another monitor, the avatar's pixels change; the render size is pushed again for the new DPI.</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        PushRenderSize();
    }

    /// <summary>The remembered place is kept when enough of her shows on ANY monitor (open list item 3: the old check knew only the primary monitor, so a place on a
    /// second monitor was lost at every start); otherwise the primary monitor's bottom-right corner.</summary>
    private void Place(bool keepPosition = false)
    {
        var wa = SystemParameters.WorkArea;   // the primary monitor (DIPs)
        if (_mode.OverlayAt is { } p)
        {
            Left = p.Left; Top = p.Top;
            var onScreen = VAANI.Shell.Overlay.OverlayPlacement.WindowVisibleEnough(new System.Windows.Interop.WindowInteropHelper(this).Handle)
                // no handle / the call failed: the older primary-monitor check
                ?? (p.Left > wa.Left - Width + 40 && p.Left < wa.Right - 40 && p.Top > wa.Top - 10 && p.Top < wa.Bottom - 40);
            if (onScreen) return;
        }
        Left = wa.Right - Width - 24; Top = wa.Bottom - Height - 8;
    }

    /// <summary>Takes the avatar visual from wherever it is and shows it here.</summary>
    public void AttachAvatar()
    {
        if (Application.Current is not App { Avatar: { } handle }) return;
        if (handle.Visual.Parent is ContentControl oldHost && !ReferenceEquals(oldHost, _host)) oldHost.Content = null;
        else if (handle.Visual.Parent is Panel pnl) pnl.Children.Remove(handle.Visual);
        _host.Content = handle.Visual;
        PushRenderSize();
    }

    /// <summary>Lets the avatar visual go (the main window is taking it).</summary>
    public void DetachAvatar() => _host.Content = null;
}
