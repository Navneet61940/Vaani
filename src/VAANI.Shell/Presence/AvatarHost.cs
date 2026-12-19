using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.Presence;

/// <summary>
/// Placeholder presence: a static, honestly labelled orb drawn with WPF. IsRendererAttached is false until the
/// Direct3D11 avatar renderer is attached (see <see cref="AvatarSurfaces"/> for the one-line swap).
/// </summary>
public sealed class AvatarHost : UserControl, IAvatarSurface
{
    private readonly Ellipse _halo = new();
    private readonly Ellipse _core = new();
    private readonly Ellipse _pulse = new();
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TextBlock _label = new();
    private readonly TextBlock _notice = new();
    private AvatarState _state = AvatarState.Idle;
    private bool _stopped;
    private AvatarVisualSpec _spec;

    public AvatarHost()
    {
        _spec = AvatarVisualSpec.For(_state, false, SystemParameters.ClientAreaAnimation);
        _halo.Width = _halo.Height = 150;
        _halo.Fill = new RadialGradientBrush(Color.FromRgb(0x0B, 0x3C, 0xF2), Colors.Transparent) { GradientOrigin = new Point(.5, .5) };
        _core.Width = _core.Height = 92;
        _core.Fill = new RadialGradientBrush(Color.FromRgb(0x5B, 0x7B, 0xFF), Color.FromRgb(0x0B, 0x14, 0x42)) { GradientOrigin = new Point(.4, .35) };
        _core.Stroke = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        _pulse.Width = _pulse.Height = 18;
        _pulse.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x8F, 0x3C));    // Pulse
        _pulse.RenderTransformOrigin = new Point(.5, .5);
        _pulse.RenderTransform = _scale;
        _halo.RenderTransformOrigin = new Point(.5, .5);

        var orb = new Grid { Width = 150, Height = 150 };
        orb.Children.Add(_halo); orb.Children.Add(_core); orb.Children.Add(_pulse);

        _label.Text = AvatarVisualSpec.RendererNotAttachedText;
        _label.FontFamily = new FontFamily(Tokens.FontChain);
        _label.FontSize = Tokens.CaptionSize;
        _label.Foreground = new SolidColorBrush(Color.FromRgb(0xA9, 0xB1, 0xD6));
        _label.HorizontalAlignment = HorizontalAlignment.Center;
        _notice.FontFamily = _label.FontFamily; _notice.FontSize = Tokens.CaptionSize;
        _notice.Foreground = _label.Foreground; _notice.HorizontalAlignment = HorizontalAlignment.Center;
        _notice.TextWrapping = TextWrapping.Wrap; _notice.TextAlignment = TextAlignment.Center;
        _notice.Visibility = Visibility.Collapsed;

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(orb); stack.Children.Add(_label); stack.Children.Add(_notice);
        Content = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = stack };

        Focusable = false;
        AutomationProperties.SetAutomationId(this, "PresenceSurface");
        AutomationProperties.SetName(this, "Vaani presence, avatar renderer not attached");
        Apply();
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        Unloaded += (_, _) => SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
    }

    public AvatarState State { get => _state; set { _state = value; Apply(); } }

    public string Notice
    {
        get => _notice.Text;
        set { _notice.Text = value ?? ""; _notice.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible; UpdateAutomationName(); }
    }

    public bool IsRendererAttached => false;

    /// <summary>Stop-all is active: the pulse goes flat.</summary>
    public bool Stopped { get => _stopped; set { _stopped = value; Apply(); } }

    /// <summary>The visual spec currently applied (for tests and diagnostics).</summary>
    public AvatarVisualSpec CurrentSpec => _spec;

    private void OnSystemParameterChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) Dispatcher.BeginInvoke(new Action(Apply));
    }

    private void Apply()
    {
        _spec = AvatarVisualSpec.For(_state, _stopped, SystemParameters.ClientAreaAnimation);
        _halo.Opacity = _spec.HaloOpacity;
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        if (_spec.Animated)
        {
            var anim = new DoubleAnimation(_spec.ScaleMin, _spec.ScaleMax, TimeSpan.FromSeconds(_spec.PulsePeriodSeconds / 2))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }
        else { _scale.ScaleX = _scale.ScaleY = 1.0; }
        UpdateAutomationName();
    }

    private void UpdateAutomationName() =>
        AutomationProperties.SetName(this, "Vaani presence, " + _spec.StateName + ", " + AvatarVisualSpec.RendererNotAttachedText + (string.IsNullOrEmpty(_notice.Text) ? "" : ". " + _notice.Text));
}
