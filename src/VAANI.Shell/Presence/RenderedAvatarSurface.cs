using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Linq;
using VAANI.Avatar;
using VAANI.Render;
using VAANI.Render.Device;
using VAANI.Render.Face;
using VAANI.Render.Hologram;
using VAANI.Render.Portrait;
using VAANI.Render.Vrm;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.Presence;

/// <summary>
/// The real presence: hosts <see cref="AvatarRenderer"/> (Direct3D 11, hardware with WARP fallback), renders offscreen,
/// reads back straight-alpha BGRA into a <see cref="WriteableBitmap"/> and composites it at ~30 fps. If the renderer cannot
/// initialise (model missing, no device) it shows the orb, clearly labelled as a fallback, and IsRendererAttached is false.
/// UI-thread only (all renderer calls happen on the dispatcher thread that owns this control).
/// Model choice: an explicit <c>modelPath</c> is loaded as given (a failure shows the orb); otherwise the setting avatar.model.path, else the first
/// *.vrm in %LOCALAPPDATA%\Vaani\avatar, else the built-in clay bust. A VRM that cannot be used is reported (typed reason) and the clay bust is shown.
/// A VRM is drawn by the hologram pipeline with the face engine (emotion, visemes, blink, gaze) and spring-bone hair attached.
/// </summary>
public sealed class RenderedAvatarSurface : UserControl, IAvatarSurface, IAvatarModelControl, IDisposable
{
    public const string ModelRelativePath = "Assets/avatar/base.glb";
    public const int DefaultRenderSize = 512;
    public const double TargetFps = 30.0;
    /// <summary>Below this host height (DIPs) the full body is too small to read a face: the bust framing is used.</summary>
    public const double BustBelowHeight = 260;
    /// <summary>Seconds a shown emotion is held when nothing is being spoken, then the face returns to neutral.</summary>
    public const double EmotionHoldSeconds = 6.0;

    private readonly string? _explicitPath;
    private readonly string? _avatarFolder;
    private readonly DevicePreference _preference;
    private readonly int _size;
    private readonly DispatcherTimer _timer;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _caption = new();
    private readonly TextBlock _notice = new();
    private readonly Grid _root = new();
    private readonly Stopwatch _clock = new();
    private readonly HologramControl _hologram = new();
    private AvatarRenderer? _renderer;
    private IPortraitAnimator? _portrait;   // the person's own photo or head scan (docs/AVATAR.md); null = the built-in head
    private bool _portraitTried;
    private string? _portraitNote;
    private FaceDriver? _face;
    private WriteableBitmap? _bitmap;
    private AvatarHost? _fallback;
    private AvatarState _state = AvatarState.Idle;
    private AvatarOptions _options = AvatarOptions.Default;
    private AvatarModelInfo _info = AvatarModelInfo.ClayBust;
    private AvatarFraming _framing = AvatarFraming.FullBody;
    private bool _framingPinned, _lipSyncKnown, _visemeData;
    private int _stageW, _stageH;   // 0 = the original sizing (DefaultRenderSize, 9:16 full body / square bust)
    private bool _stopped, _suspended, _minimized, _hidden, _disposed;
    private double _lastTick, _emotionHold;
    private Window? _window;

    public RenderedAvatarSurface(string? modelPath = null, DevicePreference preference = DevicePreference.Auto, int renderSize = DefaultRenderSize,
        AvatarOptions? options = null, string? avatarFolder = null)
    {
        AutomationProperties.SetAutomationId(this, "PresenceSurface");   // UIA: the acceptance harness finds the presence by id (run1 uia-tree: id='')
        _explicitPath = string.IsNullOrWhiteSpace(modelPath) ? null : modelPath;
        _avatarFolder = avatarFolder;
        _preference = preference;
        _size = renderSize;
        _options = options ?? AvatarOptions.Default;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1.0 / TargetFps) };
        _timer.Tick += (_, _) => RenderFrame();

        foreach (var t in new[] { _caption, _notice })
        {
            t.FontFamily = new FontFamily(Tokens.FontChain); t.FontSize = Tokens.CaptionSize;
            t.Foreground = new SolidColorBrush(Color.FromRgb(0xA9, 0xB1, 0xD6));
            t.HorizontalAlignment = HorizontalAlignment.Center; t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextAlignment = TextAlignment.Center;
        }
        _notice.Visibility = Visibility.Collapsed;
        // EXD (G5): the diagnostics line is not drawn under the avatar; it is in CaptionText, this control's tooltip and Settings > About.
        _caption.Visibility = Visibility.Collapsed;
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_image, 0); Grid.SetRow(_caption, 1); Grid.SetRow(_notice, 2);
        _root.Children.Add(_image); _root.Children.Add(_caption); _root.Children.Add(_notice);
        Content = _root;
        Focusable = false;

        Loaded += OnLoaded; Unloaded += OnUnloaded; IsVisibleChanged += OnVisibleChanged; SizeChanged += OnSizeChanged;
    }

    /// <summary>True when a real renderer is attached and producing frames.</summary>
    public bool IsRendererAttached => _renderer is { IsInitialized: true } || _portrait is not null;

    /// <summary>True while the person's own portrait pack is shown (instead of the built-in head).</summary>
    public bool IsPortrait => _portrait is not null;

    public string? InitializationError { get; private set; }
    /// <summary>"Hardware" / "Warp" plus adapter name once initialised; null on fallback.</summary>
    public string? DeviceDescription { get; private set; }
    public DeviceKind? Device { get; private set; }
    public string? CapabilityLabel { get; private set; }
    public AvatarCapabilities? Capabilities => _renderer?.Capabilities;
    public string CaptionText => _caption.Text;
    public bool IsFallback => _fallback is not null;
    public bool IsActive => _timer.IsEnabled;
    public bool IsSuspended => _suspended || _minimized || _hidden;
    public long FramesRendered { get; private set; }
    public WriteableBitmap? Bitmap => _bitmap;
    public AvatarPresenceState? RendererPresence => _renderer?.Presence;
    public AvatarEmotion? RendererEmotion => _renderer?.CurrentEmotion;
    public double MeasuredFps { get; private set; }

    /// <summary>The face driver of the loaded VRM (null for the clay bust / orb). For tests and diagnostics.</summary>
    public FaceDriver? Face => _face;
    /// <summary>Live hologram controls (quality, reduce motion, E-STOP tint, framing override).</summary>
    public HologramControl Hologram => _hologram;
    /// <summary>The VRM that is loaded, or null.</summary>
    public VrmModel? Vrm => _renderer?.VrmModel;
    /// <summary>The model failure of the last load attempt that fell back to the clay bust (typed text), or null.</summary>
    public string? ModelFailure { get; private set; }
    public AvatarOptions Options => _options;

    // ---------------------------------------------------------------- IAvatarModelControl
    public AvatarModelInfo Current => _info;
    public event Action? InfoChanged;

    /// <summary>Loads the model named by <paramref name="path"/> (empty = discover). Failure is reported through <see cref="Current"/>.Failure.</summary>
    public void ApplyModelPath(string path)
    {
        var p = path?.Trim() ?? "";
        if (string.Equals(p, _options.ModelPath, StringComparison.Ordinal) && (_renderer is not null || _fallback is not null) && ModelFailure is null) return;
        _options = _options with { ModelPath = p };
        Reload();
    }

    public void ApplyOptions(AvatarOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var pathChanged = !string.Equals(options.ModelPath, _options.ModelPath, StringComparison.Ordinal);
        var styleChanged = options.Style != _options.Style && (_renderer is not null || _portrait is not null || _fallback is not null);
        _options = options with { ModelPath = _options.ModelPath };
        ApplyLiveOptions();
        if (pathChanged) ApplyModelPath(options.ModelPath);
        else if (styleChanged) Reload();
    }

    private void ApplyLiveOptions()
    {
        var quality = _options.Quality switch { AvatarQuality.Low => HologramQuality.Low, AvatarQuality.High => HologramQuality.High, _ => HologramQuality.Medium };
        // The Windows "show animations in Windows" switch (the same signal the orb honours) also calms the hologram.
        _hologram.Settings = new HologramSettings(quality, _options.ReduceMotion || !SystemParameters.ClientAreaAnimation);
        if (_face is not null) _face.LatencyCompensationMs = AvatarOptions.ClampLatency(_options.LipSyncLatencyMs);
        ApplyPortraitLook();
    }

    /// <summary>The look (Hologram smoke / Natural) applies to the photo portrait only; the 3D scan and the built-in head ignore it.</summary>
    private void ApplyPortraitLook(bool redraw = true)
    {
        if (_portrait is CodeHologramRenderer ch) { ch.Framing = _options.CodeFraming switch { AvatarCodeFraming.FullBody => CodeHologramFraming.FullBody, AvatarCodeFraming.Bust => CodeHologramFraming.Bust, _ => CodeHologramFraming.Auto }; ch.ReduceMotion = _options.ReduceMotion || !SystemParameters.ClientAreaAnimation; return; }
        if (_portrait is not PhotoPortraitRenderer ph) return;
        ph.Look = _options.Look == AvatarLook.Natural ? PortraitLook.Natural : PortraitLook.HologramSmoke;
        ph.ReduceMotion = _options.ReduceMotion || !SystemParameters.ClientAreaAnimation;
        if (redraw && _bitmap is not null && _bitmap.PixelWidth == ph.Width && _bitmap.PixelHeight == ph.Height && !_timer.IsEnabled) RenderFrame(0.0);
    }

    public AvatarState State
    {
        get => _state;
        set
        {
            var from = _state;
            _state = value;
            if (_fallback is not null) { _fallback.State = value; return; }
            ApplyState(from);
        }
    }

    public string Notice
    {
        get => _notice.Text;
        set
        {
            _notice.Text = value ?? ""; _notice.ToolTip = value; _notice.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
            if (_fallback is not null) _fallback.Notice = value ?? "";
            UpdateAutomationName();
        }
    }

    public bool Stopped
    {
        get => _stopped;
        set { _stopped = value; if (_fallback is not null) _fallback.Stopped = value; else ApplyState(_state); }
    }

    /// <summary>Camera framing. Setting it pins it (no more automatic choice from the control's size).</summary>
    public AvatarFraming Framing
    {
        get => _framing;
        set { _framingPinned = true; SetFraming(value); }
    }

    /// <summary>
    /// Stage sizing from the shell's <see cref="VAANI.Shell.Theme.StageLayout"/>: the bitmap is rendered at exactly
    /// <paramref name="width"/> x <paramref name="height"/> (the avatar area's aspect, so nothing is letterboxed) with
    /// <paramref name="framing"/>. Pins the framing. Sizes are clamped to 64..1280 and rounded down to multiples of 8; on the WARP
    /// software device the size is scaled by <see cref="WarpStageScale"/> to keep the frame loop affordable. VRM only: the clay bust
    /// keeps its square frame.
    /// </summary>
    public void SetStage(int width, int height, AvatarFraming framing)
    {
        if (!Enum.IsDefined(framing)) throw new ArgumentOutOfRangeException(nameof(framing));
        _stageW = Fit(width); _stageH = Fit(height);
        _framingPinned = true;
        _framing = framing;
        ApplyTarget();
    }

    /// <summary>Scale applied to stage render sizes on the WARP software rasteriser.</summary>
    public const double WarpStageScale = 0.6;

    /// <summary>The background the hologram composites (default Black = the original output). The Talk stage uses
    /// <see cref="BackgroundMode.PremultipliedAlpha"/>: the frame is transparent where there is no light, so the window backdrop and the
    /// stage glow show through and no rectangle is visible; the bitmap is then Pbgra32.</summary>
    public BackgroundMode StageBackground
    {
        get => _hologram.Background;
        set { if (_hologram.Background == value) return; _hologram.Background = value; ApplyTarget(force: true); }
    }

    private static int Fit(int v) => Math.Clamp(v, 64, 1280) / 8 * 8;

    /// <summary>Applies framing, size and pixel format to the renderer and bitmap (no-op for the clay bust's framing/size).</summary>
    private void ApplyTarget(bool force = false)
    {
        if (_portrait is { } pr)
        {
            var (pw, ph) = PortraitSize();
            if (pr.Width != pw || pr.Height != ph || force || _bitmap is null)
            {
                pr.Resize(pw, ph); _bitmap = new WriteableBitmap(pw, ph, 96, 96, PixelFormats.Bgra32, null); _image.Source = _bitmap; RenderFrame(0.0);
            }
            return;
        }
        if (_renderer is not { } r) return;
        bool changed = force;
        if (r.ModelKind == AvatarModelKind.Vrm)
        {
            if (r.Framing != _framing) { r.Framing = _framing; changed = true; }
            var (w, h) = TargetSize(_framing);
            if (r.Width != w || r.Height != h) { r.Resize(w, h); changed = true; }
        }
        var fmt = BitmapFormat();
        if (_bitmap is null || _bitmap.PixelWidth != r.Width || _bitmap.PixelHeight != r.Height || _bitmap.Format != fmt)
        {
            _bitmap = new WriteableBitmap(r.Width, r.Height, 96, 96, fmt, null);
            _image.Source = _bitmap;
            changed = true;
        }
        if (changed) RenderFrame(0.0);
    }

    /// <summary>Premultiplied output (hologram, PremultipliedAlpha) needs Pbgra32; everything else is straight-alpha Bgra32.</summary>
    private PixelFormat BitmapFormat() =>
        _renderer is { ModelKind: AvatarModelKind.Vrm } && _hologram.Background == BackgroundMode.PremultipliedAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgra32;

    /// <summary>Loads the model and starts the frame loop. On any failure the labelled orb fallback is shown instead.</summary>
    public void Initialize()
    {
        if (_disposed || _renderer is not null || _fallback is not null) return;
        string? vrmFailure = null;
        // 1. the model the person asked for (or the first one in the avatar folder)
        string? target = _explicitPath; AvatarModelDiscovery.Result? disc = null;
        if (target is null)
        {
            disc = AvatarModelDiscovery.Resolve(_options.ModelPath, _avatarFolder);
            target = disc.Path; vrmFailure = disc.Failure;
        }
        if (target is not null)
        {
            try { AttachRenderer(target); }
            catch (Exception ex)
            {
                DisposeRenderer();
                if (_explicitPath is not null) { InitializationError = ex.GetType().Name + ": " + ex.Message; ShowFallback(); UpdateAutomationName(); RaiseInfo(); return; }
                vrmFailure = Describe(ex);
            }
        }
        // 2. the built-in clay bust
        if (_renderer is null)
        {
            ModelFailure = vrmFailure;
            try { AttachRenderer(Path.Combine(AppContext.BaseDirectory, ModelRelativePath.Replace('/', Path.DirectorySeparatorChar))); }
            catch (Exception ex)
            {
                DisposeRenderer();
                InitializationError = ex.GetType().Name + ": " + ex.Message;
                ShowFallback();
            }
        }
        else ModelFailure = null;
        UpdateAutomationName();
        RaiseInfo();
        TryStartPortrait(vrmChosen: _explicitPath is not null || (disc?.Path is not null));
    }

    // ---------------------------------------------------------------- the person's own look (docs/AVATAR.md): a photo (2.5D warp) or a head scan (D3D11)

    /// <summary>
    /// Which portrait to show. Style Photo: %LOCALAPPDATA%\Vaani\models\avatar\photo (VAANI_MODELS_DIR honoured). Style Scan3D: model.obj + textures in ...\avatar.
    /// Unset (Auto): the photo when one is installed, else the scan when one is installed, else the built-in head with no notice. A style the person chose
    /// whose pack is missing or unusable keeps the built-in head and says why (typed notice in <see cref="ModelFailure"/>). Loads off the UI thread, then swaps in.
    /// </summary>
    private void TryStartPortrait(bool vrmChosen)
    {
        if (_portraitTried || _disposed || vrmChosen || _portrait is not null) return;
        _portraitTried = true;
        var style = _options.Style;
        if (style == AvatarStyle.BuiltIn) { _portraitNote = "built-in head (chosen in Settings)"; return; }
        if (style == AvatarStyle.CodeHologram) { StartCodeHologram(); return; }
        var photoFolder = style is AvatarStyle.Auto or AvatarStyle.Photo ? PhotoPortraitPack.Locate(_avatarFolder is null ? null : Path.Combine(_avatarFolder, "photo")) : null;
        var scanFolder = style is AvatarStyle.Auto or AvatarStyle.Scan3D && photoFolder is null ? PortraitPack.Locate(_avatarFolder) : null;
        var dispatcher = Dispatcher;
        if (photoFolder is not null)
        {
            _ = Task.Run(() =>
            {
                PhotoPortraitPack pack;
                try { pack = PhotoPortraitPack.Load(photoFolder, PortraitImageDecoder.Decode); }
                catch (Exception ex)
                {
                    dispatcher.BeginInvoke(() => PortraitFailed("photo portrait not used: " + (ex is PortraitPackException ? ex.Message : ex.GetType().Name + ": " + ex.Message) + "; showing the built-in head"));
                    return;
                }
                dispatcher.BeginInvoke(() => AttachPortrait((w, h) => new PhotoPortraitRenderer(pack, w, h), "photo portrait from " + pack.Folder, "photo warp"));
            });
            return;
        }
        if (scanFolder is not null)
        {
            _ = Task.Run(() =>
            {
                PortraitPack pack;
                try { pack = PortraitPack.Load(scanFolder, PortraitImageDecoder.Decode); }
                catch (Exception ex)
                {
                    dispatcher.BeginInvoke(() => PortraitFailed("portrait pack not used: " + (ex is PortraitPackException ? ex.Message : ex.GetType().Name + ": " + ex.Message) + "; showing the built-in head"));
                    return;
                }
                dispatcher.BeginInvoke(() => AttachPortrait((w, h) => new PortraitRenderer(pack, _preference, w, h), "portrait head from " + pack.Folder + (pack.HasExpression ? "" : " (" + (pack.Note ?? "no expression morph") + ")"), "portrait pass"));
            });
            return;
        }
        _portraitNote = style switch
        {
            AvatarStyle.Photo => "photo portrait not found in " + PhotoPortraitPack.DefaultFolder() + " (needs " + PhotoPortraitProfile.FileName + " and the picture, see docs/AVATAR.md); showing the built-in head",
            AvatarStyle.Scan3D => "3D scan not found in " + PortraitPack.DefaultFolder() + " (needs model.obj and textures, see docs/AVATAR.md); showing the built-in head",
            _ => "built-in head (no photo or scan in " + PortraitPack.DefaultFolder() + ", see docs/AVATAR.md)",
        };
        if (style != AvatarStyle.Auto) { ModelFailure = _portraitNote; RaiseInfo(); }
    }

    /// <summary>
    /// The Code hologram needs no files: the figure is built in. When avatar\code holds reference.png and code-hologram-ref.json (the person's own look target,
    /// see docs/AVATAR.md) the reference-guided figure is used instead; a pair that cannot be used keeps the built-in figure and says so in the caption.
    /// </summary>
    private void StartCodeHologram()
    {
        var dispatcher = Dispatcher;
        var refFolder = HologramReference.Locate(Path.Combine(_avatarFolder ?? PortraitPack.DefaultFolder(), "code"));
        _ = Task.Run(() =>
        {
            HologramReference? reference = null; string note = "code hologram (built-in figure)";
            if (refFolder is not null)
            {
                try { reference = HologramReference.Load(refFolder, PortraitImageDecoder.Decode); note = "code hologram (reference-guided, from " + refFolder + ")"; }
                catch (Exception ex) { note = "code hologram (reference not used: " + (ex is PortraitPackException ? ex.Message : ex.GetType().Name) + "; built-in figure)"; }
            }
            dispatcher.BeginInvoke(() => AttachPortrait((w, h) => new CodeHologramRenderer(w, h, reference, CodeGlyphAtlasBuilder.TryBuild()), note, "code hologram (CPU)"));
        });
    }

    private void PortraitFailed(string note)
    {
        if (_disposed) return;
        _portraitNote = note; ModelFailure = note; RaiseInfo();
    }

    private void AttachPortrait(Func<int, int, IPortraitAnimator> create, string note, string capability)
    {
        if (_disposed) return;
        try
        {
            var (w, h) = PortraitSize();
            var p = create(w, h);
            _timer.Stop();
            DisposeRenderer();
            _portrait = p;
            ApplyPortraitLook(redraw: false);
            Device = p.DeviceKind; DeviceDescription = p.DeviceKind + " (" + p.AdapterName + ")"; CapabilityLabel = capability;
            _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            _image.Source = _bitmap;
            if (_fallback is not null) { _root.Children.Remove(_fallback); _fallback = null; if (!_root.Children.Contains(_image)) _root.Children.Insert(0, _image); }
            InitializationError = null; ModelFailure = null;
            _portraitNote = note;
            _lipSyncKnown = false; _visemeData = false; _emotionHold = 0;
            ApplyState(_state);
            RenderFrame(0.0);
            _clock.Restart(); _lastTick = 0;
            BuildInfo(); SetCaption(_portraitNote);
            UpdateAutomationName(); RaiseInfo(); UpdateTimer();
        }
        catch (Exception ex)
        {
            _portrait?.Dispose(); _portrait = null;
            PortraitFailed("portrait not used: " + ex.GetType().Name + ": " + ex.Message + "; showing the built-in head"); UpdateTimer();
        }
    }
    private (int W, int H) PortraitSize()
    {
        var (w, h) = TargetSize(AvatarFraming.Bust);
        return (Math.Max(64, w), Math.Max(64, h));
    }

    private static string Describe(Exception ex) => ex is VrmLoadException v ? v.Error + ": " + v.Reason : ex.GetType().Name + ": " + ex.Message;

    private void AttachRenderer(string path)
    {
        FaceDriver? face = null;
        var options = new AvatarRendererOptions
        {
            Device = _preference,
            Framing = _framing,
            PipelineFactory = d => new HologramPipeline(d, _hologram),
            NodeSolverFactory = scene => HologramPipeline.CreateNodeSolvers(scene, _hologram),
            PoseDriverFactory = scene => { face = new FaceDriver(); face.Bind(scene.Model); return face; },
        };
        var r = new AvatarRenderer(options);
        try
        {
            r.Initialize(path, _size, _size);
            Device = r.DeviceKind;   // TargetSize scales stage sizes on WARP
            if (r.ModelKind == AvatarModelKind.Vrm && (_stageW > 0 || _framing == AvatarFraming.FullBody)) { var (w, h) = TargetSize(_framing); r.Resize(w, h); }
        }
        catch { r.Dispose(); throw; }
        _renderer = r; _face = face;
        _bitmap = new WriteableBitmap(r.Width, r.Height, 96, 96, BitmapFormat(), null);   // straight alpha; premultiplied for the stage background
        _image.Source = _bitmap;
        Device = r.DeviceKind;
        DeviceDescription = r.DeviceKind + " (" + r.AdapterName + ")";
        CapabilityLabel = r.Capabilities.Label;
        _lipSyncKnown = false; _visemeData = false; _emotionHold = 0;
        ApplyLiveOptions();
        BuildInfo();
        ApplyState(_state);
        ApplyAutoFraming();
        RenderFrame(0.0);                         // first frame immediately so the zone is never blank
        _clock.Restart(); _lastTick = 0;
        UpdateTimer();
    }

    /// <summary>Stage size when the shell set one (scaled down on WARP); otherwise full body is a portrait frame like the reference
    /// video (9:16) and the bust (and three-quarter) square.</summary>
    private (int W, int H) TargetSize(AvatarFraming f)
    {
        if (_stageW > 0 && _stageH > 0)
        {
            if (Device == DeviceKind.Warp) return (Math.Max(64, (int)(_stageW * WarpStageScale) / 8 * 8), Math.Max(64, (int)(_stageH * WarpStageScale) / 8 * 8));
            return (_stageW, _stageH);
        }
        return f == AvatarFraming.FullBody ? ((int)Math.Round(_size * 0.5625), _size) : (_size, _size);
    }

    private void BuildInfo()
    {
        if (_portrait is not null) { _info = AvatarModelInfo.ClayBust with { Failure = null, Device = CapabilityLabel + " | device: " + DeviceDescription, PortraitLabel = _portrait is PhotoPortraitRenderer ? "Photo portrait" : _portrait is CodeHologramRenderer ? "Code hologram" : "3D scan" }; SetCaption(_portraitNote ?? "portrait head"); return; }
        if (_renderer is null) { _info = AvatarModelInfo.ClayBust with { Failure = ModelFailure }; return; }
        var caption = new List<string>();
        if (_renderer.VrmModel is { } vrm)
        {
            var gaps = _face?.Gaps.Select(g => g.MissingPreset).Distinct().ToList() ?? new List<string>();
            _info = AvatarInfoFactory.FromVrm(vrm, null, gaps, _visemeData, "device: " + DeviceDescription) with { LipSyncUnknown = !_lipSyncKnown };
        }
        else
        {
            _info = AvatarModelInfo.ClayBust with { Failure = ModelFailure, Device = _renderer.Capabilities.Label + " | device: " + DeviceDescription };
        }
        SetCaption(AvatarDiagnostics.Line(_info));
    }

    private void RaiseInfo()
    {
        if (_renderer is null) { _info = AvatarModelInfo.ClayBust with { Failure = ModelFailure ?? InitializationError }; }
        InfoChanged?.Invoke();
    }

    private void Reload()
    {
        if (_disposed) return;
        _timer.Stop();
        DisposeRenderer();
        if (_fallback is not null) { _root.Children.Remove(_fallback); _fallback = null; if (!_root.Children.Contains(_image)) _root.Children.Insert(0, _image); }
        _bitmap = null; _image.Source = null; InitializationError = null; _portraitTried = false;
        Initialize();
    }

    private void DisposeRenderer()
    {
        _renderer?.Dispose(); _renderer = null; _face = null;
        _portrait?.Dispose(); _portrait = null;
    }

    /// <summary>Stop (true) or resume (false) the frame loop, e.g. when the presence is collapsed.</summary>
    public void SetSuspended(bool suspended) { _suspended = suspended; UpdateTimer(); }

    // ---------------------------------------------------------------- shell -> face
    /// <summary>A mouth shape. "v0".."v21" are real SAPI visemes (VRM: the face engine); other ids are the legacy viseme set. No-op on the fallback orb.</summary>
    public void PushViseme(AvatarVisemeFrame frame)
    {
        _visemeFrames++;
        if (_portrait is not null) { _portrait.PushViseme(frame.VisemeId, frame.Weight); return; }
        if (_face is not null && _face.PushVisemeId(frame.VisemeId, frame.Weight)) return;
        _renderer?.PushViseme(frame);
    }

    public void PushEnvelope(float level, double timestampSeconds)
    {
        _envelopeFrames++; if (level > _envelopePeak) _envelopePeak = level;
        _hologram.SpeechEnvelope = level;
        if (_portrait is not null) { _portrait.SetEnvelope(level); return; }
        if (_face is not null) _face.PushEnvelope(float.IsNaN(level) ? 0f : Math.Clamp(level, 0f, 1f));
        else PushViseme(AvatarStateMapping.EnvelopeToViseme(level, timestampSeconds));
    }

    /// <summary>A new emotion for the face (the Brain enum, already constrained by EmotionPolicy). No face (clay bust) = nothing shown, nothing faked.</summary>
    public void PushEmotion(VAANI.Brain.Conversation.AvatarEmotion emotion, double intensity)
    {
        if (_portrait is not null)
        {
            var warm = emotion is VAANI.Brain.Conversation.AvatarEmotion.Happy or VAANI.Brain.Conversation.AvatarEmotion.Warm or VAANI.Brain.Conversation.AvatarEmotion.Amused;
            _portrait.Face.Smile = warm && double.IsFinite(intensity) ? (float)Math.Clamp(intensity, 0.0, 1.0) : 0f;
            _emotionHold = warm ? EmotionHoldSeconds : 0;
            return;
        }
        if (_face is null) return;
        var fe = Enum.TryParse<FaceEmotion>(emotion.ToString(), out var e) ? e : FaceEmotion.Neutral;
        _face.SetEmotion(fe, double.IsFinite(intensity) ? Math.Clamp(intensity, 0.0, 1.0) : 0.0);
        _emotionHold = fe == FaceEmotion.Neutral ? 0 : EmotionHoldSeconds;
    }

    /// <summary>The next utterance has real viseme data (true) or loudness only (false: lip-sync is approximate and labelled so).</summary>
    public void SetVisemeData(bool available)
    {
        _face?.BeginUtterance(available);
        if (_renderer is null) return;
        var changed = !_lipSyncKnown || _visemeData != available;
        _lipSyncKnown = true; _visemeData = available;
        if (changed && _renderer.VrmModel is not null) { BuildInfo(); InfoChanged?.Invoke(); }
    }

    public void SetLookAt(float x, float y) { if (_portrait is not null) { _portrait.Face.LookX = x; _portrait.Face.LookY = y; return; } _renderer?.SetLookAt(x, y); }

    /// <summary>Barge-in / stop speaking: halts the mouth now. The next Speaking state re-asserts presence.</summary>
    public void InterruptSpeech()
    {
        _hologram.SpeechEnvelope = 0f;
        LogUtterance();
        _portrait?.HaltLipSync();
        _renderer?.HaltLipSyncImmediate();
        _face?.EndUtterance();
    }

    private int _visemeFrames, _envelopeFrames; private float _envelopePeak; private double _maxOpenSeen;

    /// <summary>One line per utterance that moved the mouth: how many viseme / loudness frames arrived and how far the mouth opened (never the text).</summary>
    private void LogUtterance()
    {
        if (_visemeFrames == 0 && _envelopeFrames == 0) return;
        VAANI.Diagnostics.VaaniLog.Info("avatar.mouth", new { style = _portrait is null ? "other" : _portrait.GetType().Name, viseme_frames = _visemeFrames, envelope_frames = _envelopeFrames, envelope_peak = Math.Round(_envelopePeak, 2), max_open = Math.Round(_maxOpenSeen, 2) });
        _visemeFrames = _envelopeFrames = 0; _envelopePeak = 0; _maxOpenSeen = 0;
    }

    /// <summary>Renders one frame now (the timer calls this); public for tests and diagnostics.</summary>
    public void RenderFrame()
    {
        if (_portrait is null && _renderer is not { IsInitialized: true }) return;
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTick, 0.0, 0.1); _lastTick = now;
        RenderFrame(dt);
    }

    /// <summary>Renders one frame advancing the avatar clock by exactly <paramref name="dt"/> seconds (deterministic: used by the selftest sequence).</summary>
    public void RenderFrame(double dt)
    {
        if (_portrait is { } pr && _bitmap is not null)
        {
            if (_emotionHold > 0 && _state != AvatarState.Speaking) { _emotionHold -= dt; if (_emotionHold <= 0) { _emotionHold = 0; pr.Face.Smile = 0; } }
            pr.Update(dt); pr.Render();
            if (pr is PhotoPortraitRenderer ph && ph.MouthOpen > _maxOpenSeen) _maxOpenSeen = ph.MouthOpen;
            else if (pr is CodeHologramRenderer cr && cr.MouthOpen > _maxOpenSeen) _maxOpenSeen = cr.MouthOpen;
            _bitmap.WritePixels(new Int32Rect(0, 0, pr.Width, pr.Height), pr.ReadbackBgra(), pr.Width * 4, 0);
            FramesRendered++;
            if (dt > 0) MeasuredFps = MeasuredFps == 0 ? 1.0 / dt : MeasuredFps * 0.9 + (1.0 / dt) * 0.1;
            return;
        }
        if (_renderer is not { IsInitialized: true } r || _bitmap is null) return;
        if (_emotionHold > 0 && _state != AvatarState.Speaking)
        {
            _emotionHold -= dt;
            if (_emotionHold <= 0) { _emotionHold = 0; _face?.SetEmotion(FaceEmotion.Neutral, 0); }
        }
        r.Update(dt);
        r.RenderToTexture();
        var px = r.ReadbackBgra();
        _bitmap.WritePixels(new Int32Rect(0, 0, r.Width, r.Height), px, r.Width * 4, 0);
        FramesRendered++;
        if (dt > 0) MeasuredFps = MeasuredFps == 0 ? 1.0 / dt : MeasuredFps * 0.9 + (1.0 / dt) * 0.1;
    }

    /// <summary>Advances the avatar clock without drawing (face, physics, expression state). Used by the selftest between captures.</summary>
    public void Advance(double dt)
    {
        if (_portrait is { } pa) { pa.Update(dt); return; }
        if (_renderer is not { IsInitialized: true } r) return;
        if (_emotionHold > 0 && _state != AvatarState.Speaking)
        {
            _emotionHold -= dt;
            if (_emotionHold <= 0) { _emotionHold = 0; _face?.SetEmotion(FaceEmotion.Neutral, 0); }
        }
        r.Update(dt);
    }

    /// <summary>Writes the last rendered frame as a PNG (selftest). Returns false when nothing has been rendered.</summary>
    public bool SavePng(string path)
    {
        if (_bitmap is null || FramesRendered == 0) return false;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(_bitmap));
        using var fs = File.Create(path);
        enc.Save(fs);
        return true;
    }

    private void SetFraming(AvatarFraming f)
    {
        if (_renderer is { ModelKind: AvatarModelKind.Vrm } r && _framing != f)
        {
            _framing = f;
            r.Framing = f;
            var (w, h) = TargetSize(f);
            r.Resize(w, h);
            _bitmap = new WriteableBitmap(r.Width, r.Height, 96, 96, BitmapFormat(), null);
            _image.Source = _bitmap;
            RenderFrame(0.0);
        }
        else _framing = f;
    }

    private void ApplyAutoFraming()
    {
        if (_framingPinned || _renderer is not { ModelKind: AvatarModelKind.Vrm }) return;
        var h = ActualHeight;
        if (h > 0) SetFraming(h < BustBelowHeight ? AvatarFraming.Bust : AvatarFraming.FullBody);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplyAutoFraming();

    private void ApplyState(AvatarState from)
    {
        if (_portrait is { } pp)
        {
            var eff = _stopped ? AvatarState.Idle : _state;
            if (AvatarStateMapping.ShouldHaltLipSync(from, eff, _stopped)) { LogUtterance(); pp.HaltLipSync(); }
            pp.Face.Presence = _stopped ? PortraitPresence.Stopped : eff switch
            {
                AvatarState.Listening => PortraitPresence.Listening,
                AvatarState.Thinking or AvatarState.Working => PortraitPresence.Thinking,
                AvatarState.Speaking => PortraitPresence.Speaking,
                _ => PortraitPresence.Idle,
            };
            return;
        }
        if (_renderer is not { IsInitialized: true } r) return;
        var effective = _stopped ? AvatarState.Idle : _state;
        if (AvatarStateMapping.ShouldHaltLipSync(from, effective, _stopped)) { r.HaltLipSyncImmediate(); _face?.EndUtterance(); _hologram.SpeechEnvelope = 0f; }
        // Always re-assert: after HaltLipSyncImmediate the renderer sits in Interrupted until SetPresence is called again.
        r.SetPresence(AvatarStateMapping.ToPresence(effective));
        if (_face is not null)
        {
            // The face engine shows the REPLY's emotion (PushEmotion), never one guessed from the state (speaking is not "happy").
            _face.SetPresence(_stopped ? FacePresence.Stopped : effective switch
            {
                AvatarState.Listening => FacePresence.Listening,
                AvatarState.Thinking or AvatarState.Working => FacePresence.Thinking,
                AvatarState.Speaking => FacePresence.Speaking,
                _ => FacePresence.Idle,
            });
            if (from == AvatarState.Speaking && effective != AvatarState.Speaking) _emotionHold = Math.Min(_emotionHold == 0 ? 0 : _emotionHold, 1.5);
            if (_stopped) _face.SetEmotion(FaceEmotion.Serious, 0.5);
        }
        else r.SetEmotion(AvatarStateMapping.ToEmotion(effective));   // clay bust: the legacy bone-driven pose
        _hologram.EmergencyStopped = _stopped;
    }

    private void ShowFallback()
    {
        _fallback = new AvatarHost { State = _state, Stopped = _stopped };
        SetCaption("fallback orb: the 3D avatar renderer could not start (" + InitializationError + ")");
        _root.Children.Remove(_image);
        Grid.SetRow(_fallback, 0); _root.Children.Insert(0, _fallback);
        if (!string.IsNullOrEmpty(_notice.Text)) _fallback.Notice = _notice.Text;
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        bool run = (_renderer is { IsInitialized: true } || _portrait is not null) && !IsSuspended && !_disposed;
        if (run && !_timer.IsEnabled) { _lastTick = _clock.Elapsed.TotalSeconds; _timer.Start(); }
        else if (!run && _timer.IsEnabled) _timer.Stop();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_renderer is null && _fallback is null) Initialize();
        _window = Window.GetWindow(this);
        if (_window is not null)
        {
            _window.StateChanged += OnWindowStateChanged;
            _minimized = _window.WindowState == WindowState.Minimized;
        }
        UpdateTimer();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null) { _window.StateChanged -= OnWindowStateChanged; _window = null; }
    }

    private void OnWindowStateChanged(object? s, EventArgs e) { _minimized = _window?.WindowState == WindowState.Minimized; UpdateTimer(); }
    private void OnVisibleChanged(object s, DependencyPropertyChangedEventArgs e) { _hidden = !(bool)e.NewValue; UpdateTimer(); }

    /// <summary>The diagnostics line: one line with an ellipsis; the full text is in the tooltip and stays in <see cref="CaptionText"/>.</summary>
    private void SetCaption(string text) { _caption.Text = text; /* owner 2026-12-17: no hover tooltip over the avatar (details stay in Settings > About) */ }

    private void UpdateAutomationName() =>
        AutomationProperties.SetName(this, IsRendererAttached
            ? "Vaani presence, " + _state.ToString().ToLowerInvariant() + ", " + _caption.Text + (string.IsNullOrEmpty(_notice.Text) ? "" : ". " + _notice.Text)
            : "Vaani presence, fallback orb, " + _caption.Text);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        DisposeRenderer();
    }
}

/// <summary>Creates the rendered presence (falls back to the labelled orb inside the surface if the renderer cannot start).</summary>
public sealed class RenderedAvatarSurfaceFactory : IAvatarSurfaceFactory
{
    public AvatarSurfaceHandle Create()
    {
        var s = new RenderedAvatarSurface();
        s.Initialize();
        return new(s, s);
    }
}
