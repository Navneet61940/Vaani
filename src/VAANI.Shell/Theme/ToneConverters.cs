using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Theme;

/// <summary>
/// Tone word ("ok", "warn", "bad", "info", "muted"; see <see cref="StatusTone"/>) -> a design-token brush. ConverterParameter: "fg" (default, the solid token colour),
/// "bg" (the same colour at about 15 % for a chip fill) or "edge" (about 60 % for a chip border). Colours come from <see cref="Tokens"/>, the same values as Tokens.xaml.
/// </summary>
public sealed class ToneBrushConverter : IValueConverter
{
    private static readonly Dictionary<string, Brush> Cache = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var tone = value as string ?? StatusTone.Muted;
        var mode = parameter as string ?? "fg";
        var key = tone + "|" + mode;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var b)) return b;
            var hex = tone switch
            {
                StatusTone.Ok => Tokens.Ok, StatusTone.Warn => Tokens.Warn, StatusTone.Bad => Tokens.Bad, StatusTone.Info => Tokens.Cyan, _ => Tokens.InkMuted,
            };
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var alpha = mode switch { "bg" => (byte)0x26, "edge" => (byte)0x99, _ => (byte)0xFF };
            var brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            brush.Freeze();
            Cache[key] = brush;
            return brush;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
