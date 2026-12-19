using System;
using System.Globalization;
using System.Windows.Data;

namespace VAANI.Shell.Theme;

/// <summary>Small converters of the redesigned Settings page.</summary>
public static class SettingsViewConverters
{
    /// <summary>bool -> "ok" / "bad" (a TonePill Tag).</summary>
    public static readonly IValueConverter OkTone = new Fn(v => v is true ? "ok" : "bad");
    /// <summary>bool -> !bool.</summary>
    public static readonly IValueConverter Not = new Fn(v => v is not true);

    private sealed class Fn(Func<object?, object?> f) : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => f(value);
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
