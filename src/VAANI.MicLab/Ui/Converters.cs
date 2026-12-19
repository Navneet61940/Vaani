using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace VAANI.MicLab.Ui;

internal static class Palette
{
    public static readonly Color Primary = Color.FromRgb(0x0B, 0x3C, 0xF2), PrimaryHi = Color.FromRgb(0x5B, 0x7B, 0xFF), Pulse = Color.FromRgb(0xFF, 0x8F, 0x3C),
        Ok = Color.FromRgb(0x12, 0xA3, 0x6A), Warn = Color.FromRgb(0xD9, 0x8A, 0x0B), Bad = Color.FromRgb(0xD9, 0x38, 0x3A),
        InkSoft = Color.FromRgb(0xA9, 0xB1, 0xD6), Night3 = Color.FromRgb(0x16, 0x25, 0x6F);

    public static Color Of(ChipTone t) => t switch
    {
        ChipTone.Primary => PrimaryHi, ChipTone.Ok => Ok, ChipTone.Warn => Warn, ChipTone.Bad => Bad, ChipTone.Pulse => Pulse, _ => InkSoft,
    };

    public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}

/// <summary>ChipTone to a foreground (default) or a translucent background brush (Background = true).</summary>
public sealed class ToneBrushConverter : IValueConverter
{
    public bool Background { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var c = Palette.Of(value is ChipTone t ? t : ChipTone.Neutral);
        if (Background) c = Color.FromArgb(0x33, c.R, c.G, c.B);
        return Palette.Frozen(c);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible when the count is 0 (empty-state text), collapsed otherwise.</summary>
public sealed class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is int n && n == 0 ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class NotNullToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Meter colour by level: up to -12 dBFS blue-ish, -12..-3 warn, above -3 bad.</summary>
public sealed class LevelBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var norm = value is double d ? d : 0;
        var db = MainViewModel.MinDbfs + norm * -MainViewModel.MinDbfs;
        return Palette.Frozen(db > -3 ? Palette.Bad : db > -12 ? Palette.Warn : Palette.Ok);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Stacked horizontal bar drawn from <see cref="TimingSegment"/>s (widths proportional to ms).</summary>
public sealed class SegmentBar : FrameworkElement
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(nameof(Segments), typeof(IReadOnlyList<TimingSegment>), typeof(SegmentBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<TimingSegment>? Segments { get => (IReadOnlyList<TimingSegment>?)GetValue(SegmentsProperty); set => SetValue(SegmentsProperty, value); }

    protected override Size MeasureOverride(Size availableSize) => new(double.IsInfinity(availableSize.Width) ? 200 : availableSize.Width, 14);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x06, 0x0B, 0x22)), new Pen(new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)), 1), new Rect(0.5, 0.5, w - 1, h - 1), 5, 5);
        var segs = Segments;
        if (segs is null) return;
        var total = segs.Sum(s => Math.Max(0, s.Ms));
        if (total <= 0) return;
        var x = 2.0; var avail = w - 4;
        dc.PushClip(new RectangleGeometry(new Rect(2, 2, avail, h - 4), 3, 3));
        foreach (var s in segs)
        {
            var sw = avail * Math.Max(0, s.Ms) / total;
            if (sw <= 0) continue;
            var c = s.Tone == ChipTone.Neutral ? Color.FromRgb(0x6B, 0x74, 0xA8) : Palette.Of(s.Tone);
            dc.DrawRectangle(new SolidColorBrush(c), null, new Rect(x, 2, Math.Max(0, sw - 1), h - 4));
            x += sw;
        }
        dc.Pop();
    }
}
