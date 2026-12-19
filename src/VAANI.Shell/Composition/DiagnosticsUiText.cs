using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace VAANI.Shell.ViewModels;

/// <summary>
/// Small helpers shared by the Diagnostics view-models (DX-c). Defence in depth: every text that comes from a service (a reason, a
/// connection-check detail, a health detail) passes <see cref="Scrub"/> before the UI shows it, so a JWT or a session cookie can never reach the screen
/// even if a service forgot to redact it. The services themselves never carry the token in their typed results.
/// </summary>
public static class DiagnosticsUiText
{
    private static readonly Regex Jwt = new(@"eyJ[A-Za-z0-9_\-]{6,}\.[A-Za-z0-9_\-]{4,}\.[A-Za-z0-9_\-]*", RegexOptions.Compiled);
    private static readonly Regex CfCookie = new(@"(CF_Authorization|cf-access-token|cf-access-jwt-assertion)\s*[=:]\s*[^\s;,""']+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Bearer = new(@"\b(Bearer|Basic)\s+[A-Za-z0-9._\-+/=]{8,}", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Lower-case key part for UiText keys (kept here: the view-model folder must stay free of text matching).</summary>
    public static string Lower(string s) => s.ToLowerInvariant();

    public const string Removed = "<removed>";

    /// <summary>The text with any token-like value replaced by "&lt;removed&gt;". Null / empty give "".</summary>
    public static string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var t = Jwt.Replace(text, Removed);
        t = CfCookie.Replace(t, m => m.Groups[1].Value + "=" + Removed);
        t = Bearer.Replace(t, m => m.Groups[1].Value + " " + Removed);
        return t;
    }

    /// <summary>"512 B", "12 KB", "1.4 MB" (invariant culture; units are not translated).</summary>
    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        if (bytes < 1024L * 1024) return (bytes / 1024.0).ToString(bytes < 10 * 1024 ? "0.0" : "0", CultureInfo.InvariantCulture) + " KB";
        return (bytes / (1024.0 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
    }
}
