// Owner 2026-12-18: "Go to the browser. Open YouTube." -> the model clicked the address bar four times (10 s each, 45 s) and then tried to open "YouTube" as an installed program.
// A well-known website named as an app is opened in the person's own browser by its address. Closed list + plain "name.com" addresses; nothing else is ever turned into an address.
using System.Text.RegularExpressions;

namespace VAANI.Wiring.LiveMode;

public static class LiveSites
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube"] = "https://www.youtube.com", ["you tube"] = "https://www.youtube.com", ["यूट्यूब"] = "https://www.youtube.com", ["google"] = "https://www.google.com", ["गूगल"] = "https://www.google.com",
        ["gmail"] = "https://mail.google.com", ["whatsapp web"] = "https://web.whatsapp.com", ["facebook"] = "https://www.facebook.com", ["instagram"] = "https://www.instagram.com",
        ["twitter"] = "https://x.com", ["github"] = "https://github.com", ["wikipedia"] = "https://www.wikipedia.org", ["amazon"] = "https://www.amazon.in", ["flipkart"] = "https://www.flipkart.com",
        ["google maps"] = "https://maps.google.com", ["maps"] = "https://maps.google.com", ["linkedin"] = "https://www.linkedin.com", ["netflix"] = "https://www.netflix.com", ["chatgpt"] = "https://chatgpt.com",
        ["google drive"] = "https://drive.google.com", ["drive"] = "https://drive.google.com", ["google meet"] = "https://meet.google.com",
    };

    private static readonly Regex Domain = new(@"^(?:https?://)?(?:www\.)?(?<d>[a-z0-9][a-z0-9-]{1,40}(?:\.[a-z0-9-]{2,20}){1,2})(?:/\S*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>An http(s) address with a real host: the only thing open_url may open.</summary>
    public static bool IsWebAddress(string? text) => Uri.TryCreate((text ?? "").Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && u.Host.Contains('.');

    /// <summary>The Latin-script names of the websites Vaani knows (YouTube, Gmail ...): they join the transcript corrector's vocabulary so a misheard "you tube" / "u tube" is put right.</summary>
    public static IReadOnlyList<string> SiteNames() => Known.Keys.Where(k => k.All(c => c < 128) && !k.Contains(' ')).ToList();

    public static bool TryUrl(string? name, out string url)
    {
        url = "";
        var n = (name ?? "").Trim().TrimEnd('.', ',', '!', '?').Trim();
        if (n.Length == 0) return false;
        if (Known.TryGetValue(n, out var u)) { url = u; return true; }
        if (Domain.IsMatch(n) && !n.Contains(' ')) { url = n.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? n : "https://" + n; return true; }
        return false;
    }
}
