// WT 2026-12-14: the DOMAIN ALLOW-LIST of one web task. A task may act only on the site the person named (its registrable domain and its
// sub-domains) plus the few auth / CDN hosts known for that site. A page anywhere else = STOP and ask the person (WebFormEngine); the person's
// yes adds exactly that host for this task only. Only https, except plain http on the loopback address when the host process allows it
// (the local mock site of the end-to-end test).
namespace VAANI.Brain.WebTasks;

public sealed class WebSitePolicy
{
    /// <summary>Second-level public suffixes that need three labels for the registrable domain (india-first list; not the full PSL).</summary>
    private static readonly HashSet<string> TwoLabelSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "co.in", "org.in", "net.in", "ac.in", "edu.in", "gov.in", "nic.in", "res.in", "firm.in", "gen.in", "ind.in",
        "co.uk", "org.uk", "ac.uk", "gov.uk", "com.au", "net.au", "org.au", "co.jp", "com.br", "com.sg", "com.my", "co.za",
    };

    /// <summary>Known extra hosts per site (auth / CDN / form hosts the site itself sends the person to). Keyed by registrable domain.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> KnownExtras { get; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
    {
        // read-only dry run 2026-12-14 (docs/HACKATHON_REGISTRATION_RUNBOOK.md): the event pages live on hackindia.org and its sub-domains
        ["hackindia.org"] = new[] { "hackindia.org", "www.hackindia.org" },
    };

    /// <summary>Sign-in hosts of identity providers. A page there is a LOGIN WALL, never an allowed form host: Vaani reads it only to say "please sign
    /// in yourself" (she never types into it and never clicks there), whatever the task's allow-list says.</summary>
    public static IReadOnlyList<string> KnownAuthHosts { get; } = new[]
    {
        "accounts.google.com", "github.com", "login.microsoftonline.com", "login.live.com", "appleid.apple.com", "www.facebook.com", "www.linkedin.com",
        "auth0.com", "clerk.com", "accounts.clerk.dev", "firebaseapp.com", "cognito", "okta.com",
    };

    /// <summary>True when the host belongs to a known sign-in provider (exact host, a sub-domain of it, or a name that contains a provider marker).</summary>
    public static bool IsAuthHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var h = host.ToLowerInvariant();
        foreach (var a in KnownAuthHosts)
            if (h == a || h.EndsWith("." + a, StringComparison.Ordinal) || (!a.Contains('.') && h.Contains(a, StringComparison.Ordinal))) return true;
        return false;
    }

    private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _domains = new(StringComparer.OrdinalIgnoreCase);

    public bool AllowLoopbackHttp { get; }
    public string Site { get; }

    private WebSitePolicy(string site, bool allowLoopbackHttp)
    {
        Site = site;
        AllowLoopbackHttp = allowLoopbackHttp;
    }

    /// <summary>The policy for a task that starts at <paramref name="start"/>: its registrable domain (+ sub-domains) and the known extras.
    /// Null when the address is not acceptable at all (not https, credentials in it, an IP address other than loopback-in-test ...).</summary>
    public static WebSitePolicy? For(Uri start, bool allowLoopbackHttp = false)
    {
        if (Refusal(start, allowLoopbackHttp) is not null) return null;
        var host = start.IdnHost.ToLowerInvariant();
        var domain = RegistrableDomain(host);
        var p = new WebSitePolicy(domain, allowLoopbackHttp);
        p._domains.Add(domain);
        p._hosts.Add(host);
        if (KnownExtras.TryGetValue(domain, out var extra))
            foreach (var h in extra) p._hosts.Add(h);
        return p;
    }

    /// <summary>Why an address may never be used by a web task (null = fine).</summary>
    public static string? Refusal(Uri? u, bool allowLoopbackHttp = false)
    {
        if (u is null || !u.IsAbsoluteUri) return "not a full web address";
        if (!string.IsNullOrEmpty(u.UserInfo)) return "the address carries a user name or password";
        var loopback = u.IsLoopback;
        if (u.Scheme == Uri.UriSchemeHttps) { }
        else if (u.Scheme == Uri.UriSchemeHttp && loopback && allowLoopbackHttp) { }
        else return "only https web pages are allowed";
        if (u.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 && !(loopback && allowLoopbackHttp)) return "a bare IP address is not a site I can check";
        if (loopback && !allowLoopbackHttp) return "a page on this computer is not a web site";
        return null;
    }

    /// <summary>"www.hackindia.org" -> "hackindia.org", "a.b.example.co.in" -> "example.co.in", "127.0.0.1" -> "127.0.0.1".</summary>
    public static string RegistrableDomain(string host)
    {
        var h = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        if (h.Length == 0 || System.Net.IPAddress.TryParse(h, out _)) return h;
        var parts = h.Split('.');
        if (parts.Length <= 2) return h;
        var lastTwo = parts[^2] + "." + parts[^1];
        if (TwoLabelSuffixes.Contains(lastTwo) && parts.Length >= 3) return parts[^3] + "." + lastTwo;
        return lastTwo;
    }

    public static string? HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.IdnHost.ToLowerInvariant() : null;

    /// <summary>True when the page may be acted on in this task.</summary>
    public bool Allows(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (Refusal(u, AllowLoopbackHttp) is not null) return false;
        var host = u.IdnHost.ToLowerInvariant();
        if (IsAuthHost(host)) return false;   // a sign-in page is never a form host, even when it shares the site's domain list
        if (_hosts.Contains(host)) return true;
        foreach (var d in _domains)
            if (host == d || host.EndsWith("." + d, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>The person said yes to working on this host too (this task only).</summary>
    public void AllowHost(string host)
    {
        if (!string.IsNullOrWhiteSpace(host) && !IsAuthHost(host)) _hosts.Add(host.Trim().ToLowerInvariant());
    }

    public IReadOnlyCollection<string> Hosts => _hosts.Concat(_domains.Select(d => "*." + d)).ToList();
}
