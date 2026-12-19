// SU 2026-12-14: colours of the redesigned Settings page. Flat and colourful (owner style rule: not glossy / 3D), from the Vaani brand
// tokens (brand tokens: primary #0B3CF2, navy #0B1442 / #0E1A55, accent #FF8F3C, ok / warn / bad, light surfaces
// #FFFFFF / #F5F7FC, ink #12131A / #5B6172). Dark (default) follows the app's night palette; Light is the brand's own light look. When Windows
// runs a high-contrast theme the page takes the system colours instead. Every key is a SolidColorBrush the page reads with DynamicResource,
// so switching colours restyles the open page at once. SettingsContrastTests checks the text pairs (AA 4.5:1, large / icons 3:1).
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace VAANI.Shell.Theme;

public static class SettingsPalette
{
    /// <summary>The brush keys every palette defines (the XAML uses exactly these).</summary>
    public static readonly IReadOnlyList<string> Keys = new[]
    {
        "St.Page", "St.Rail", "St.Card", "St.CardHover", "St.Field", "St.Border", "St.BorderStrong", "St.Ink", "St.InkSoft", "St.InkMuted",
        "St.Primary", "St.OnPrimary", "St.Accent", "St.Selected", "St.Hover", "St.Focus", "St.TrackOff", "St.Knob",
        "St.Vaani", "St.VaaniBg", "St.OkBg", "St.OkInk", "St.WarnBg", "St.WarnInk", "St.BadBg", "St.BadInk", "St.InfoBg", "St.InfoInk",
        "St.ToastBg", "St.ToastInk", "St.ToastAction", "St.LogoPlate", "St.DropBg", "St.DropBorder",
    };

    public static readonly IReadOnlyDictionary<string, string> Dark = new Dictionary<string, string>
    {
        ["St.Page"] = "#090F33", ["St.Rail"] = "#0B1442", ["St.Card"] = "#111B55", ["St.CardHover"] = "#16226A", ["St.Field"] = "#0B1442",
        ["St.Border"] = "#26327A", ["St.BorderStrong"] = "#3A4796", ["St.Ink"] = "#F4F6FF", ["St.InkSoft"] = "#C0C7EA", ["St.InkMuted"] = "#A3ACD8",
        ["St.Primary"] = "#3D63FF", ["St.OnPrimary"] = "#FFFFFF", ["St.Accent"] = "#9DB0FF", ["St.Selected"] = "#1E2C86", ["St.Hover"] = "#18246E",
        ["St.Focus"] = "#38E1FF", ["St.TrackOff"] = "#34408A", ["St.Knob"] = "#FFFFFF",
        ["St.Vaani"] = "#FFB27A", ["St.VaaniBg"] = "#3D2A1F",
        ["St.OkBg"] = "#0E3B36", ["St.OkInk"] = "#7EEBC0", ["St.WarnBg"] = "#40331A", ["St.WarnInk"] = "#FFCB7A", ["St.BadBg"] = "#47192A", ["St.BadInk"] = "#FF9EA0",
        ["St.InfoBg"] = "#16306E", ["St.InfoInk"] = "#A9C4FF",
        ["St.ToastBg"] = "#F4F6FF", ["St.ToastInk"] = "#12131A", ["St.ToastAction"] = "#0B3CF2", ["St.LogoPlate"] = "#F4F6FF",
        ["St.DropBg"] = "#0E1A55", ["St.DropBorder"] = "#5B7BFF",
    };

    public static readonly IReadOnlyDictionary<string, string> Light = new Dictionary<string, string>
    {
        ["St.Page"] = "#F5F7FC", ["St.Rail"] = "#FFFFFF", ["St.Card"] = "#FFFFFF", ["St.CardHover"] = "#F8FAFF", ["St.Field"] = "#F5F7FC",
        ["St.Border"] = "#E3E7F3", ["St.BorderStrong"] = "#C5CCE0", ["St.Ink"] = "#12131A", ["St.InkSoft"] = "#4E5466", ["St.InkMuted"] = "#5F6679",
        ["St.Primary"] = "#0B3CF2", ["St.OnPrimary"] = "#FFFFFF", ["St.Accent"] = "#0B3CF2", ["St.Selected"] = "#E6ECFF", ["St.Hover"] = "#EEF2FF",
        ["St.Focus"] = "#0B3CF2", ["St.TrackOff"] = "#B9C1D9", ["St.Knob"] = "#FFFFFF",
        ["St.Vaani"] = "#9A4A0C", ["St.VaaniBg"] = "#FFE8D3",
        ["St.OkBg"] = "#E1F5EC", ["St.OkInk"] = "#0A6B45", ["St.WarnBg"] = "#FFF0D6", ["St.WarnInk"] = "#7A4C00", ["St.BadBg"] = "#FDE6E6", ["St.BadInk"] = "#A8232A",
        ["St.InfoBg"] = "#E6ECFF", ["St.InfoInk"] = "#1238C9",
        ["St.ToastBg"] = "#0B1442", ["St.ToastInk"] = "#FFFFFF", ["St.ToastAction"] = "#9DB0FF", ["St.LogoPlate"] = "#FFFFFF",
        ["St.DropBg"] = "#EEF2FF", ["St.DropBorder"] = "#0B3CF2",
    };

    /// <summary>The flat category colours (a white icon sits on each; >= 3:1 against white).</summary>
    public static readonly IReadOnlyDictionary<string, string> CategoryColors = new Dictionary<string, string>
    {
        ["home"] = "#0B3CF2", ["basic"] = "#7C4DFF", ["brain"] = "#C2570B", ["listen"] = "#0E8A5A", ["look"] = "#D63A7A",
        ["skills"] = "#0277B6", ["privacy"] = "#0F7F75", ["support"] = "#55607A",
    };

    /// <summary>The text pairs that must stay readable (foreground, background, minimum ratio). Used by the contrast tests.</summary>
    public static readonly IReadOnlyList<(string Fg, string Bg, double Min)> TextPairs = new[]
    {
        ("St.Ink", "St.Page", 7.0), ("St.Ink", "St.Card", 7.0), ("St.Ink", "St.Rail", 7.0), ("St.InkSoft", "St.Card", 4.5), ("St.InkSoft", "St.Page", 4.5),
        ("St.InkMuted", "St.Card", 4.5), ("St.InkMuted", "St.Rail", 4.5), ("St.Ink", "St.Field", 4.5), ("St.InkSoft", "St.Field", 4.5), ("St.Accent", "St.Card", 4.5),
        ("St.OnPrimary", "St.Primary", 4.5), ("St.Ink", "St.Selected", 4.5), ("St.Ink", "St.Hover", 4.5), ("St.Vaani", "St.VaaniBg", 4.5), ("St.Vaani", "St.Card", 4.5),
        ("St.OkInk", "St.OkBg", 4.5), ("St.WarnInk", "St.WarnBg", 4.5), ("St.BadInk", "St.BadBg", 4.5), ("St.InfoInk", "St.InfoBg", 4.5),
        ("St.WarnInk", "St.Card", 4.5), ("St.BadInk", "St.Card", 4.5), ("St.OkInk", "St.Card", 4.5),
        ("St.ToastInk", "St.ToastBg", 4.5), ("St.ToastAction", "St.ToastBg", 4.5), ("St.Ink", "St.DropBg", 4.5),
        ("St.Focus", "St.Card", 3.0), ("St.Focus", "St.Page", 3.0), ("St.Primary", "St.Card", 3.0), ("St.BorderStrong", "St.Card", 1.3),
    };

    /// <summary>Builds the brush dictionary for the page. <paramref name="highContrast"/> (Windows high-contrast theme) uses the system colours.</summary>
    public static ResourceDictionary Build(bool light, bool highContrast = false)
    {
        var d = new ResourceDictionary();
        var src = light ? Light : Dark;
        foreach (var key in Keys) d[key] = Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(src[key])));
        if (highContrast)
        {
            var bg = new SolidColorBrush(SystemColors.WindowColor); var fg = new SolidColorBrush(SystemColors.WindowTextColor);
            var hi = new SolidColorBrush(SystemColors.HighlightColor); var hiText = new SolidColorBrush(SystemColors.HighlightTextColor);
            foreach (var k in new[] { "St.Page", "St.Rail", "St.Card", "St.CardHover", "St.Field", "St.OkBg", "St.WarnBg", "St.BadBg", "St.InfoBg", "St.VaaniBg", "St.DropBg", "St.LogoPlate" }) d[k] = Freeze(bg.Clone());
            foreach (var k in new[] { "St.Ink", "St.InkSoft", "St.InkMuted", "St.Accent", "St.OkInk", "St.WarnInk", "St.BadInk", "St.InfoInk", "St.Vaani", "St.Border", "St.BorderStrong", "St.TrackOff" }) d[k] = Freeze(fg.Clone());
            foreach (var k in new[] { "St.Primary", "St.Selected", "St.Hover", "St.Focus", "St.DropBorder" }) d[k] = Freeze(hi.Clone());
            d["St.OnPrimary"] = Freeze(hiText.Clone()); d["St.Knob"] = Freeze(hiText.Clone());
            d["St.ToastBg"] = Freeze(fg.Clone()); d["St.ToastInk"] = Freeze(bg.Clone()); d["St.ToastAction"] = Freeze(bg.Clone());
        }
        d["St.IsLight"] = light;
        return d;
    }

    public static Brush CategoryBrush(string? id) =>
        Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(id is not null && CategoryColors.TryGetValue(id, out var hex) ? hex : CategoryColors["home"])));

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
}

/// <summary>category id -> its flat colour brush (the rail badges, the section headers).</summary>
public sealed class CategoryBrushConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => SettingsPalette.CategoryBrush((parameter as string) ?? value as string);
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A resource key (string) -> the resource (the category icon geometry). Looks in the application, then the settings kit.</summary>
public sealed class IconKeyConverter : System.Windows.Data.IValueConverter
{
    private static ResourceDictionary? _kit;
    public object? Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        if (value is not string key) return null;
        try
        {
            _kit ??= new ResourceDictionary { Source = new Uri("/Vaani;component/Views/SettingsKit.xaml", UriKind.Relative) };
            return _kit[key];
        }
        catch (Exception) { return null; }
    }
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
