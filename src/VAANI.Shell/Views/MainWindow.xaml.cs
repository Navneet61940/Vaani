using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VAANI.Render.Hologram;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Views;

/// <summary>
/// Main window. Code-behind: attach the avatar visual, place the Talk stage from the pure <see cref="StageLayout"/>, drive the stage
/// caption and the honest model line, wire Ctrl+K. No business logic (the ribbon loads the logo; view models own the state).
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>Ctrl+K: go to Talk and focus the message box.</summary>
    public static readonly RoutedUICommand FocusInputCommand =
        new("Focus the message box", nameof(FocusInputCommand), typeof(MainWindow));

    private readonly StageCaptionController _caption;
    private MainViewModel? _vm;
    private RenderedAvatarSurface? _rendered;
    private StageLayoutResult? _layout;
    private StageMode? _lastMode;
    /// <summary>Width of the floating work drawer (DIPs).</summary>
    public const double DrawerWidth = 360;

    public MainWindow()
    {
        InitializeComponent();
        CommandBindings.Add(new CommandBinding(FocusInputCommand, (_, _) => FocusInput()));
        _caption = new StageCaptionController(StageSubtitle, StageSubtitleHost, LiveCaptionHost);
        DataContextChanged += (_, e) => Bind(e.NewValue as MainViewModel);
        ContentHost.SizeChanged += (_, _) => ApplyStageLayout();
        SizeChanged += (_, _) => ApplyStageLayout();
        UiText.LanguageChanged += OnLanguageChanged;
        Loaded += (_, _) => { AttachAvatar(); ApplyStageLayout(); UpdateStateText(); };
        // voice: the wake word is required whenever the window is not the active, visible window (docs/UX_VOICE_BINDINGS.md)
        Activated += (_, _) => _vm?.OnWindowActiveChanged(true);
        Deactivated += (_, _) => _vm?.OnWindowActiveChanged(false);
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) _vm?.OnWindowActiveChanged(false); };
        IsVisibleChanged += (_, e) => _vm?.OnWindowActiveChanged(e.NewValue is true && IsActive);
        Closed += (_, _) => { UiText.LanguageChanged -= OnLanguageChanged; _caption.Dispose(); Bind(null); if (_rendered is not null) _rendered.InfoChanged -= UpdateModelNote; };
    }

    /// <summary>The layout applied last (tests and diagnostics).</summary>
    public StageLayoutResult? StageLayoutApplied => _layout;

    /// <summary>Moves to Talk and puts the caret in the input box.</summary>
    public void FocusInput()
    {
        (DataContext as MainViewModel)?.Navigate("Talk");
        Dispatcher.BeginInvoke(new Action(() => ConversationPane.FocusInput()), DispatcherPriority.Loaded);
    }

    private void Bind(MainViewModel? vm)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = vm;
        if (_vm is null) return;
        _vm.PropertyChanged += OnVmChanged;
        _caption.OnReply(_vm.LatestReply);
        _caption.OnLive(_vm.LiveCaption);
        UpdateStateText();
        ApplyStageLayout();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.LatestReply): _caption.OnReply(_vm.LatestReply); break;
            case nameof(MainViewModel.LiveCaption): _caption.OnLive(_vm.LiveCaption); break;
            case nameof(MainViewModel.PresenceState): UpdateStateText(); break;
            case nameof(MainViewModel.IsPresenceCollapsed): ApplyStageLayout(animate: true); break;
            case nameof(MainViewModel.CurrentSection):
            case nameof(MainViewModel.IsWorkDrawerOpen): ApplyStageLayout(); break;
        }
    }

    private void OnLanguageChanged() => Dispatcher.BeginInvoke(new Action(() => { UpdateStateText(); UpdateModelNote(); }));

    /// <summary>Places the stage, avatar, caption and conversation from <see cref="StageLayout"/> and sizes the avatar bitmap to match.</summary>
    private void ApplyStageLayout(bool animate = false)
    {
        var collapsed = _vm?.IsPresenceCollapsed ?? false;
        double ww = ActualWidth > 0 ? ActualWidth : Width, wh = ActualHeight > 0 ? ActualHeight : Height;
        // narrow windows: tighter frame, the conversation becomes a bottom sheet on the window edge
        bool narrow = ww < StageLayout.NarrowBelowWidth;
        var frame = narrow ? new Thickness(8, 8, 8, 0) : new Thickness(16);
        if (FrameGrid.Margin != frame) FrameGrid.Margin = frame;
        var ribbonGap = new Thickness(0, 0, 0, narrow ? 8 : 12);
        if (Ribbon.Margin != ribbonGap) Ribbon.Margin = ribbonGap;
        var railGap = new Thickness(0, 0, narrow ? 8 : 16, 0);
        if (RailPane.Margin != railGap) RailPane.Margin = railGap;

        double cw = ContentHost.ActualWidth, ch = ContentHost.ActualHeight;
        if (cw <= 0 || ch <= 0) return;
        double dpi = 1.0;
        try { dpi = VisualTreeHelper.GetDpi(this).DpiScaleX; } catch (InvalidOperationException) { }
        bool talk = (_vm?.CurrentSection ?? "Talk") == "Talk";
        double drawer = _vm is { IsWorkDrawerOpen: true } && talk ? DrawerWidth : 0;
        var l = StageLayout.Compute(cw, ch, ww, wh, collapsed, dpi, drawer);
        _layout = l;

        Place(StageZone, l.Stage, null);
        Place(PresenceHost, l.Avatar, l.Stage);
        Place(CaptionZone, l.Caption, l.Stage);
        Place(ConversationPane, l.ConversationPanel, null);
        PlaceGlow(l);
        PresenceToggle.Margin = new Thickness(0, 4, Math.Max(0, l.Stage.Right - l.Avatar.Right) + 4, 0);
        StageNote.Visibility = Visibility.Collapsed; // hide the "AI / Avatar: model" line on the stage (still in Settings > About)
        // the model line needs room beside the collapse button; on a small stage only the AI chip stays
        StageModelNote.Visibility = l.Avatar.Width >= 420 ? Visibility.Visible : Visibility.Collapsed;
        StageNote.MaxWidth = Math.Max(0, l.Avatar.Width - 150);
        // the subtitle overlays the figure's cropped edge in the narrow layout: smaller type there
        double captionSize = l.Mode == StageMode.Wide ? 24 : 19;
        foreach (var t in new[] { StageSubtitle, LiveCaption }) { t.FontSize = captionSize; t.LineHeight = captionSize * 1.33; t.MaxHeight = captionSize * 1.33 * 2 + 1; }

        // Talk: the drawer goes where the layout put it (own column / stage side / above the input bar); other sections: right edge, full height
        if (talk && !l.Drawer.IsEmpty)
        {
            WorkDrawerHost.HorizontalAlignment = HorizontalAlignment.Left; WorkDrawerHost.VerticalAlignment = VerticalAlignment.Top;
            Place(WorkDrawerHost, l.Drawer, null);
        }
        else
        {
            WorkDrawerHost.HorizontalAlignment = HorizontalAlignment.Right; WorkDrawerHost.VerticalAlignment = VerticalAlignment.Stretch;
            WorkDrawerHost.Margin = new Thickness(0); WorkDrawerHost.Width = DrawerWidth; WorkDrawerHost.Height = double.NaN;
        }

        _rendered?.SetStage(l.RenderWidth, l.RenderHeight, l.Framing);

        if (animate && _lastMode is not null && _lastMode != l.Mode && !Motion.ReduceMotion)
        {
            var dur = new Duration(TimeSpan.FromMilliseconds(220));
            StageZone.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1.0, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            ConversationPane.BeginAnimation(OpacityProperty, new DoubleAnimation(0.6, 1.0, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        _lastMode = l.Mode;
    }

    private static void Place(FrameworkElement el, StageRect r, StageRect? origin)
    {
        double ox = origin?.X ?? 0, oy = origin?.Y ?? 0;
        var m = new Thickness(r.X - ox, r.Y - oy, 0, 0);
        if (el.Margin != m) el.Margin = m;
        if (el.Width != r.Width) el.Width = r.Width;
        if (el.Height != r.Height) el.Height = r.Height;
    }

    /// <summary>The glow sits behind her chest: centred on the avatar area, a little above its middle, larger than the figure.</summary>
    private void PlaceGlow(StageLayoutResult l)
    {
        var a = l.Avatar;
        double w, h, cy;
        // kept inside the stage: a glow clipped by its layout slot would show a hard edge
        if (l.Mode == StageMode.Collapsed) { w = a.Width; h = a.Height; cy = a.Y + a.Height * 0.5; }
        else if (l.Mode == StageMode.Narrow) { w = Math.Min(a.Width, a.Height * 1.4); h = a.Height; cy = a.Y + a.Height * 0.5; }
        else { w = Math.Min(a.Width, a.Height * 0.9); h = a.Height * 0.92; cy = a.Y + a.Height * 0.47; }
        var r = new StageRect(a.X + (a.Width - w) / 2, cy - h / 2, w, h);
        Place(StageGlowLayer, r, l.Stage);
    }

    private void UpdateStateText()
    {
        var s = _vm?.PresenceState ?? AvatarState.Idle;
        StageStateText.Text = UiText.Get("stage.state." + s.ToString().ToLowerInvariant());
    }

    private void UpdateModelNote()
    {
        if (_rendered is null) { StageModelNote.Text = UiText.Get("stage.model.none"); return; }
        var info = _rendered.Current;
        var line = AvatarDiagnostics.AboutLine(info);
        var attribution = AvatarDiagnostics.Attribution(info);
        StageModelNote.Text = string.IsNullOrEmpty(attribution) ? line : line + " · " + attribution;
        StageModelNote.ToolTip = _rendered.CaptionText;
    }

    /// <summary>The avatar visual comes back from the overlay (overlay mode hands it to the overlay window and takes it back when the full window opens).</summary>
    public void ReattachAvatar()
    {
        if (Application.Current is App { Avatar: { } handle })
        {
            if (handle.Visual.Parent is ContentControl cc && !ReferenceEquals(cc, PresenceHost)) cc.Content = null;
            PresenceHost.Content = handle.Visual;
            ApplyStageLayout();
        }
    }

    private void AttachAvatar()
    {
        // The App owns the avatar surface so the view models and this window push to the same instance.
        if (Application.Current is App { Avatar: { } handle })
        {
            if (handle.Visual.Parent is null) PresenceHost.Content = handle.Visual;
            if (handle.Surface is RenderedAvatarSurface r && !ReferenceEquals(r, _rendered))
            {
                _rendered = r;
                // transparent where there is no light: the window backdrop and the stage glow show through, no rectangle
                r.StageBackground = BackgroundMode.PremultipliedAlpha;
                r.InfoChanged += UpdateModelNote;
                StageGlowLayer.EnvelopeSource = () => r.Hologram.SpeechEnvelope;
            }
            UpdateModelNote();
            return;
        }
        // No App surface (previews, tests): host the same labelled placeholder control.
        PresenceHost.Content = new AvatarHost();
        UpdateModelNote();
    }

    /// <summary>Owner 2026-12-18: the « button in the corner takes Vaani back to the avatar window (the one that opens first by default). Hiding this window brings the overlay back (App.IsVisibleChanged); Ctrl+Shift+P still collapses the panel.</summary>
    private void OnBackToAvatar(object sender, RoutedEventArgs e) => Hide();
}
