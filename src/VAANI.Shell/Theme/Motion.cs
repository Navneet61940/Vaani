using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VAANI.Shell.Theme;

public enum PulseMode { Stopped, Idle, Working }

/// <summary>
/// Motion helpers (docs/DESIGN_DIRECTION.md section 5). Every animation is 150-250 ms (the breathing pulse excepted),
/// interruptible, and skipped when Windows has animations off (SystemParameters.ClientAreaAnimation = false).
/// </summary>
public static class Motion
{
    /// <summary>Test hook: null = follow the system setting.</summary>
    public static bool? ReducedOverride { get; set; }

    public static bool IsReduced => ReducedOverride ?? !SystemParameters.ClientAreaAnimation;

    public static Duration Short => new(TimeSpan.FromMilliseconds(IsReduced ? 1 : 200));

    /// <summary>
    /// True when animations must be skipped: Windows has client-area animations off, or a test forced it. Setting it overrides the
    /// system value (tests); <see cref="ResetReduceMotion"/> goes back to following Windows.
    /// </summary>
    public static bool ReduceMotion
    {
        get => IsReduced;
        set => ReducedOverride = value;
    }

    public static void ResetReduceMotion() => ReducedOverride = null;

    // ---- FadeInOnLoad: opacity 0 -> 1 and 8 px up over Motion.Base (200 ms) on Loaded; skipped (stays fully visible) with ReduceMotion ----
    public static readonly DependencyProperty FadeInOnLoadProperty =
        DependencyProperty.RegisterAttached("FadeInOnLoad", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnFadeInOnLoadChanged));
    public static bool GetFadeInOnLoad(DependencyObject d) => (bool)d.GetValue(FadeInOnLoadProperty);
    public static void SetFadeInOnLoad(DependencyObject d, bool v) => d.SetValue(FadeInOnLoadProperty, v);

    private static void OnFadeInOnLoadChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        fe.Loaded -= FadeLoaded;
        if (e.NewValue is true) fe.Loaded += FadeLoaded;
    }

    private static void FadeLoaded(object sender, RoutedEventArgs e)
    {
        var fe = (FrameworkElement)sender;
        fe.Loaded -= FadeLoaded; // once: a tab switch that re-loads the view must not replay the entrance
        if (ReduceMotion) { fe.BeginAnimation(UIElement.OpacityProperty, null); fe.Opacity = 1; return; }
        var tt = new TranslateTransform(0, 8);
        fe.RenderTransform = tt;
        var dur = new Duration(TimeSpan.FromMilliseconds(200)); // = Motion.Base in Tokens.xaml
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, dur) { EasingFunction = ease });
        fe.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
    }

    // ---- SlideIn: 8 px + fade on Loaded ----
    public static readonly DependencyProperty SlideInProperty =
        DependencyProperty.RegisterAttached("SlideIn", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnSlideInChanged));
    public static bool GetSlideIn(DependencyObject d) => (bool)d.GetValue(SlideInProperty);
    public static void SetSlideIn(DependencyObject d, bool v) => d.SetValue(SlideInProperty, v);

    private static void OnSlideInChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe || e.NewValue is not true) return;
        fe.Loaded -= SlideLoaded;
        fe.Loaded += SlideLoaded;
    }

    private static void SlideLoaded(object sender, RoutedEventArgs e)
    {
        var fe = (FrameworkElement)sender;
        fe.Loaded -= SlideLoaded;
        if (IsReduced) { fe.Opacity = 1; return; }
        var tt = new TranslateTransform(0, 8);
        fe.RenderTransform = tt;
        var dur = new Duration(TimeSpan.FromMilliseconds(200));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, dur) { EasingFunction = ease });
        fe.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
    }

    // ---- PulseMode: the heartbeat dot ----
    public static readonly DependencyProperty PulseModeProperty =
        DependencyProperty.RegisterAttached("PulseMode", typeof(PulseMode), typeof(Motion),
            new PropertyMetadata(PulseMode.Stopped, OnPulseChanged));
    public static PulseMode GetPulseMode(DependencyObject d) => (PulseMode)d.GetValue(PulseModeProperty);
    public static void SetPulseMode(DependencyObject d, PulseMode v) => d.SetValue(PulseModeProperty, v);

    private static void OnPulseChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement el) return;
        var mode = (PulseMode)e.NewValue;
        // Always clear first so a change interrupts the previous animation.
        el.BeginAnimation(UIElement.OpacityProperty, null);
        if (mode == PulseMode.Stopped) { el.Opacity = 0.35; return; }
        if (IsReduced) { el.Opacity = 1; return; }
        // 1.6 s breathing at idle, tighter (0.8 s) while she works.
        var seconds = mode == PulseMode.Idle ? 1.6 : 0.8;
        var anim = new DoubleAnimation(0.4, 1.0, new Duration(TimeSpan.FromSeconds(seconds / 2)))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        el.BeginAnimation(UIElement.OpacityProperty, anim);
    }
}
