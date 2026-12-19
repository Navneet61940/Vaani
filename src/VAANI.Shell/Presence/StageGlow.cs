using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.Presence;

/// <summary>How the breathing glow behind the figure moves in one presence state (pure, unit tested).</summary>
/// <param name="MinOpacity">Opacity at the bottom of a breath.</param>
/// <param name="MaxOpacity">Opacity at the top of a breath (also the still value when motion is reduced).</param>
/// <param name="PeriodSeconds">One full breath (in + out).</param>
/// <param name="Scale">Peak scale of the glow (1 = at rest).</param>
/// <param name="Violet">0 = cyan core, 1 = violet core.</param>
/// <param name="FollowsSpeech">True while speaking: the speech envelope drives the opacity instead of the clock.</param>
public readonly record struct StageGlowSpec(double MinOpacity, double MaxOpacity, double PeriodSeconds, double Scale, double Violet, bool FollowsSpeech)
{
    /// <summary>
    /// Idle = slow and calm; listening = brighter and attentive; thinking/working = tighter, violet; speaking = pulses with the
    /// voice; E-STOP (stopped) = dim and still.
    /// </summary>
    public static StageGlowSpec For(AvatarState state, bool stopped)
    {
        if (stopped) return new(0.18, 0.18, 0, 1.0, 0.0, false);
        return state switch
        {
            AvatarState.Listening => new(0.62, 0.92, 1.6, 1.06, 0.15, false),
            AvatarState.Thinking => new(0.42, 0.72, 0.9, 1.03, 0.85, false),
            AvatarState.Working => new(0.42, 0.68, 1.1, 1.03, 0.7, false),
            AvatarState.Speaking => new(0.50, 0.95, 0.7, 1.05, 0.35, true),
            _ => new(0.34, 0.56, 4.0, 1.03, 0.4, false),
        };
    }

    /// <summary>Opacity for a speech envelope level 0..1 (NaN/out of range clamp).</summary>
    public double ForEnvelope(double level)
    {
        var l = double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        return MinOpacity + (MaxOpacity - MinOpacity) * Math.Sqrt(l);
    }
}

/// <summary>
/// The breathing radial glow behind Vaani on the Talk stage (cyan/violet). Purely decorative and hit-test invisible. Its tempo and
/// brightness follow <see cref="State"/>; while speaking it pulses with the speech envelope when <see cref="EnvelopeSource"/> is
/// set. Transitions are 200 ms; with reduced motion it holds a still glow per state.
/// </summary>
public sealed class StageGlow : Grid
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(nameof(State), typeof(AvatarState), typeof(StageGlow),
        new PropertyMetadata(AvatarState.Idle, (d, _) => ((StageGlow)d).Apply()));
    public static readonly DependencyProperty StoppedProperty = DependencyProperty.Register(nameof(Stopped), typeof(bool), typeof(StageGlow),
        new PropertyMetadata(false, (d, _) => ((StageGlow)d).Apply()));

    private static readonly Color Cyan = Color.FromRgb(0x38, 0xE1, 0xFF);
    private static readonly Color Violet = Color.FromRgb(0x8B, 0x5C, 0xFF);
    private static readonly Color Primary = Color.FromRgb(0x0B, 0x3C, 0xF2);

    private readonly Ellipse _halo = new() { IsHitTestVisible = false };
    private readonly Ellipse _core = new() { IsHitTestVisible = false };
    private readonly GradientStop _coreStop = new(Cyan, 0);
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly DispatcherTimer _speech;
    private StageGlowSpec _spec = StageGlowSpec.For(AvatarState.Idle, false);

    public StageGlow()
    {
        IsHitTestVisible = false;
        Focusable = false;
        // outer halo: wide, low, violet-to-primary
        _halo.Fill = new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x55, Violet.R, Violet.G, Violet.B), 0),
            new(Color.FromArgb(0x30, Primary.R, Primary.G, Primary.B), 0.45),
            new(Color.FromArgb(0x00, Primary.R, Primary.G, Primary.B), 1),
        });
        // core: the light that falls on her, cyan or violet by state
        var core = new RadialGradientBrush(new GradientStopCollection
        {
            _coreStop,
            new(Color.FromArgb(0x40, Cyan.R, Cyan.G, Cyan.B), 0.35),
            new(Color.FromArgb(0x00, Primary.R, Primary.G, Primary.B), 1),
        });
        _core.Fill = core;
        _core.Margin = new Thickness(0);
        _halo.RenderTransformOrigin = _core.RenderTransformOrigin = new Point(0.5, 0.5);
        _core.RenderTransform = _scale;
        Children.Add(_halo);
        Children.Add(_core);
        _speech = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000.0 / 30) };
        _speech.Tick += (_, _) => FollowSpeech();
        Loaded += (_, _) => Apply();
        Unloaded += (_, _) => { _speech.Stop(); BeginAnimation(OpacityProperty, null); _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null); _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null); };
        Apply();
    }

    public AvatarState State { get => (AvatarState)GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public bool Stopped { get => (bool)GetValue(StoppedProperty); set => SetValue(StoppedProperty, value); }

    /// <summary>Reads the live speech envelope 0..1 (the rendered presence's hologram envelope). Null = breathe on the clock.</summary>
    public Func<double>? EnvelopeSource { get; set; }

    /// <summary>The spec currently applied (tests).</summary>
    public StageGlowSpec Spec => _spec;

    private void Apply()
    {
        _spec = StageGlowSpec.For(State, Stopped);
        var c = Mix(Cyan, Violet, _spec.Violet);
        _coreStop.Color = Color.FromArgb(0xB0, c.R, c.G, c.B);
        _speech.Stop();
        var reduced = Motion.ReduceMotion || !IsLoaded;
        var to = new Duration(TimeSpan.FromMilliseconds(reduced ? 1 : 200));
        if (reduced || _spec.PeriodSeconds <= 0)
        {
            BeginAnimation(OpacityProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            Opacity = reduced ? (_spec.MinOpacity + _spec.MaxOpacity) / 2 : _spec.MaxOpacity;
            _scale.ScaleX = _scale.ScaleY = 1;
            return;
        }
        if (_spec.FollowsSpeech && EnvelopeSource is not null)
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(_spec.MinOpacity, to));
            _speech.Start();
            return;
        }
        var half = new Duration(TimeSpan.FromSeconds(_spec.PeriodSeconds / 2));
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(_spec.MinOpacity, _spec.MaxOpacity, half)
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
        var s = new DoubleAnimation(1.0, _spec.Scale, half) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, s);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, s);
    }

    private void FollowSpeech()
    {
        if (EnvelopeSource is null) { _speech.Stop(); return; }
        double level;
        try { level = EnvelopeSource(); } catch (Exception) { level = 0; }
        BeginAnimation(OpacityProperty, null);
        // light smoothing so the glow breathes with syllables rather than flickering per frame
        Opacity = Opacity * 0.6 + _spec.ForEnvelope(level) * 0.4;
        var sc = 1.0 + (_spec.Scale - 1.0) * Math.Clamp(double.IsFinite(level) ? level : 0, 0, 1);
        _scale.ScaleX = _scale.ScaleY = sc;
    }

    private static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }
}
