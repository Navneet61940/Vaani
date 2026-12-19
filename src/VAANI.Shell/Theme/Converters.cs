using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Theme;

/// <summary>bool -> Visibility; ConverterParameter "invert" flips it.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var b = value is true;
        if (parameter is string s && s == "invert") b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>string/null -> Visibility (empty = Collapsed); ConverterParameter "invert" flips it.</summary>
public sealed class HasTextToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var has = value is string s && !string.IsNullOrWhiteSpace(s);
        if (parameter is string p && p == "invert") has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>UserLanguage -> the selector text in the display language (Hinglish / Hindi / English; there is no "Auto").</summary>
public sealed class LanguageNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is UserLanguage l ? LanguageLongName(l) : "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();

    public static string LanguageLongName(UserLanguage l) => UiText.Get(l switch
    {
        UserLanguage.English => "settings.language.en",
        UserLanguage.Hindi => "settings.language.hi",
        _ => "settings.language.hinglish",
    });
}

/// <summary>IsUser (bool) -> "You" / "Vaani" in the current UI language.</summary>
public sealed class BoolToWhoConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        UiText.Get(value is true ? "turn.you" : "turn.vaani");
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>AvatarState -> heartbeat PulseMode (Thinking / Working tighten; others breathe slowly).</summary>
public sealed class AvatarStateToPulseConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is AvatarState s && (s == AvatarState.Thinking || s == AvatarState.Working) ? PulseMode.Working : PulseMode.Idle;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Vaani's own mark as an image source (drawn by <see cref="VAANI.Shell.Assets.IcoGenerator"/>, no image file). A failure must never crash the shell.</summary>
public static class LogoLoader
{
    /// <summary>Returns null (and the caller shows a text mark) when the mark cannot be drawn.</summary>
    public static ImageSource? TryLoad() => Render();

    /// <summary>The mark for a dark window or panel (the same mark: it reads on both).</summary>
    public static ImageSource? TryLoadForDark() => Render();

    private static ImageSource? Render()
    {
        try
        {
            if (System.Windows.Application.Current is { } app && !app.Dispatcher.CheckAccess()) return app.Dispatcher.Invoke(() => VAANI.Shell.Assets.IcoGenerator.RenderMark(128));
            return VAANI.Shell.Assets.IcoGenerator.RenderMark(128);
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>value.ToString() == ConverterParameter (used by the navigation rail).</summary>
public sealed class StringEqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Mic state to a short word for UIA help text.</summary>
public sealed class MicStateWordConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is MicState s ? s.ToString().ToLowerInvariant() : "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Mic label for the button: just the state ("Mic off", "Listening...", "Heard"). The reason / heard text stays in the tooltip
/// (the full MicViewModel.Label), so the button text never truncates. "Mic off - why" -> "Mic off"; "Heard: text" -> "Heard".
/// </summary>
public sealed class MicShortLabelConverter : IValueConverter
{
    public static string Short(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return "";
        var s = label.Trim();
        var cut = s.IndexOf(" - ", StringComparison.Ordinal);
        if (cut > 0) s = s[..cut];
        var colon = s.IndexOf(':');
        if (colon > 0) s = s[..colon];
        return s;
    }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Short(value as string);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
