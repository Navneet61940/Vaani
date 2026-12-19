using System;
using System.Globalization;

namespace VAANI.Shell.Theme;

/// <summary>
/// Design tokens as plain hex strings (docs/DESIGN_DIRECTION.md section 3). Pure C#, no WPF types,
/// so tests can check contrast without a UI thread. Theme.Dark.xaml must carry the same values.
/// </summary>
public static class Tokens
{
    public const string Night0 = "#070C26";
    public const string Night1 = "#0B1442";
    public const string Night2 = "#0E1A55";
    /// <summary>White at 8 % opacity (0x14 = 20/255).</summary>
    public const string Line = "#14FFFFFF";
    public const string Ink = "#F4F6FF";
    public const string InkSoft = "#A9B1D6";
    public const string InkMuted = "#8A94C2";
    public const string Primary = "#0B3CF2";
    public const string PrimaryHi = "#5B7BFF";
    public const string Pulse = "#FF8F3C";
    public const string Ok = "#12A36A";
    public const string Warn = "#D98A0B";
    public const string Bad = "#D9383A";
    public const string Cyan = "#38E1FF";
    public const string Violet = "#8B5CFF";
    /// <summary>Violet end of the accent gradient, deepened so white text on it stays AA.</summary>
    public const string VioletDeep = "#6B3FF0";
    /// <summary>Glass (Night1-ish) top / bottom gradient stops, 80 % and 92 % alpha (#AARRGGBB).</summary>
    public const string GlassTop = "#CC111C57";
    public const string GlassBottom = "#CC0B1442";
    public const string GlassStrongTop = "#EB131F5E";
    public const string GlassStrongBottom = "#EB0B1442";
    /// <summary>User bubble gradient stops (white text sits on these).</summary>
    public const string UserBubbleA = "#1E3FD0";
    public const string UserBubbleB = "#5B3FD8";

    public const double TitleSize = 20;
    public const double SubtitleSize = 24;
    public const double DisplaySize = 28;
    public const double CaptionSize = 12;
    public const double BodySize = 15;
    public const double CardTitleSize = 17;
    public const double PresenceSize = 22;
    public const double LineHeightFactor = 1.45;

    public const string FontChain = "Segoe UI Variable Text, Segoe UI, Nirmala UI";

    /// <summary>WCAG relative luminance of an sRGB colour given as #RRGGBB or #AARRGGBB (alpha ignored).</summary>
    public static double RelativeLuminance(string hex)
    {
        var (r, g, b) = Parse(hex);
        static double Lin(int c)
        {
            var s = c / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }

    /// <summary>WCAG 2.x contrast ratio between two opaque colours, always &gt;= 1.</summary>
    public static double ContrastRatio(string hexA, string hexB)
    {
        var a = RelativeLuminance(hexA);
        var b = RelativeLuminance(hexB);
        var hi = Math.Max(a, b);
        var lo = Math.Min(a, b);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static (int r, int g, int b) Parse(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex[0] != '#')
            throw new FormatException($"Colour '{hex}' must start with '#'.");
        var h = hex.AsSpan(1);
        if (h.Length == 8) h = h[2..];
        if (h.Length != 6) throw new FormatException($"Colour '{hex}' must be #RRGGBB or #AARRGGBB.");
        return (
            int.Parse(h[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            int.Parse(h[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            int.Parse(h[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }
}
