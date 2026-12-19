using System;
using System.Globalization;
using System.Windows.Data;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Presence;

/// <summary>Mic level 0..1 -> scale of the level ring around the mic button (1 .. 1.45). NaN / out of range clamp.</summary>
public sealed class MicLevelToScaleConverter : IValueConverter
{
    public const double MaxGrow = 0.45;
    public static double Scale(double level) => 1.0 + MaxGrow * Math.Sqrt(Clamp(level));
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Scale(value is double d ? d : 0);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    internal static double Clamp(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;
}

/// <summary>Mic level 0..1 -> opacity of the level ring (0.15 at silence .. 1 at full level).</summary>
public sealed class MicLevelToOpacityConverter : IValueConverter
{
    public static double Opacity(double level) => 0.15 + 0.85 * Math.Sqrt(MicLevelToScaleConverter.Clamp(level));
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Opacity(value is double d ? d : 0);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Mic state -> the pulse of the listening ring (tight pulse while listening, still otherwise; Motion honours reduced motion).</summary>
public sealed class MicStateToPulseConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is MicState.Listening ? PulseMode.Working : PulseMode.Stopped;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
