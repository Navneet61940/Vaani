// SEC-04 (docs/SECURITY_FINDINGS.md): destination validation for the research web fetch.
// Validation is done on parsed Uri + resolved IPAddress values, never on string prefixes. Every resolved
// address must be public; one bad address rejects the whole host (defends mixed A/AAAA answers).
using System.Net;
using System.Net.Sockets;

namespace VAANI.Research;

/// <summary>Resolves a host name to addresses. Injected so tests need no network.</summary>
public interface IHostResolver
{
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct);
}

public sealed class SystemHostResolver : IHostResolver
{
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
        => await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
}

/// <summary>Limits for one research fetch.</summary>
public sealed record ResearchFetchOptions(
    int MaxRedirects = 5,
    long MaxBytes = 2L * 1024 * 1024,
    TimeSpan? Timeout = null)
{
    public TimeSpan EffectiveTimeout => Timeout ?? TimeSpan.FromSeconds(20);
}

public static class SsrfGuard
{
    /// <summary>Returns null when the address is a public unicast address; otherwise a secret-free reason.</summary>
    public static string? CheckAddress(IPAddress ip)
    {
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv4MappedToIPv6) return CheckAddress(ip.MapToIPv4());
            var b = ip.GetAddressBytes();
            if (ip.Equals(IPAddress.IPv6Any)) return "unspecified address";
            if (ip.Equals(IPAddress.IPv6Loopback)) return "loopback address";
            if (ip.IsIPv6LinkLocal || (b[0] == 0xfe && (b[1] & 0xc0) == 0x80)) return "link-local address";
            if (ip.IsIPv6SiteLocal || (b[0] == 0xfe && (b[1] & 0xc0) == 0xc0)) return "site-local address";
            if ((b[0] & 0xfe) == 0xfc) return "private (unique-local) address";
            if (b[0] == 0xff) return "multicast address";
            // Wave 7 (EXB-26): IPv6 special-use ranges
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8) return "documentation address (2001:db8::/32)";
            if (b[0] == 0x01 && b[1] == 0x00 && IsZero(b, 2, 6)) return "discard-only address (100::/64)";
            // 6to4 2002::/16 embeds an IPv4 address in bytes 2..5
            if (b[0] == 0x20 && b[1] == 0x02)
                return CheckAddress(new IPAddress(b[2..6])) is { } six ? $"6to4-embedded {six}" : null;
            if (IsZero(b, 0, 12)) return CheckAddress(new IPAddress(b[12..16])) is { } r ? $"IPv4-compatible {r}" : null;
            // NAT64 64:ff9b::/96 embeds an IPv4 address.
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && IsZero(b, 4, 8))
                return CheckAddress(new IPAddress(b[12..16])) is { } n ? $"NAT64-embedded {n}" : null;
            return null;
        }
        if (ip.AddressFamily != AddressFamily.InterNetwork) return "unsupported address family";
        var a = ip.GetAddressBytes();
        if (a[0] == 0) return "unspecified address";
        if (a[0] == 127) return "loopback address";
        if (a[0] == 10) return "private address (10.0.0.0/8)";
        if (a[0] == 169 && a[1] == 254) return "link-local address (incl. cloud metadata)";
        if (a[0] == 172 && a[1] >= 16 && a[1] <= 31) return "private address (172.16.0.0/12)";
        if (a[0] == 192 && a[1] == 168) return "private address (192.168.0.0/16)";
        if (a[0] == 100 && a[1] >= 64 && a[1] <= 127) return "shared address space (100.64.0.0/10)";
        // Wave 7 (EXB-26): IANA special-use ranges that are never a public destination (RFC 6890 / 5737 / 2544 / 7526).
        if (a[0] == 192 && a[1] == 0 && a[2] == 0) return "IETF protocol assignment address (192.0.0.0/24)";
        if (a[0] == 192 && a[1] == 0 && a[2] == 2) return "documentation address (192.0.2.0/24, TEST-NET-1)";
        if (a[0] == 198 && a[1] == 51 && a[2] == 100) return "documentation address (198.51.100.0/24, TEST-NET-2)";
        if (a[0] == 203 && a[1] == 0 && a[2] == 113) return "documentation address (203.0.113.0/24, TEST-NET-3)";
        if (a[0] == 198 && (a[1] == 18 || a[1] == 19)) return "benchmarking / proxy fake-DNS address (198.18.0.0/15)";
        if (a[0] == 192 && a[1] == 88 && a[2] == 99) return "deprecated 6to4 relay anycast address (192.88.99.0/24)";
        if (a[0] >= 224 && a[0] <= 239) return "multicast address";
        if (a[0] >= 240) return "reserved/broadcast address";
        return null;
    }

    /// <summary>
    /// Validates scheme and resolves the host. Returns null when every resolved address is public; otherwise a reason.
    /// A host that does not resolve is refused (fail closed).
    /// </summary>
    public static async Task<string?> CheckUriAsync(Uri uri, IHostResolver resolver, CancellationToken ct)
    {
        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return $"scheme '{(uri.IsAbsoluteUri ? uri.Scheme : "relative")}' is not http/https";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "URL carries user info";

        IReadOnlyList<IPAddress> addrs;
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            var text = uri.Host.Trim('[', ']');
            var zone = text.IndexOf('%');
            if (zone >= 0) text = text[..zone];
            if (!IPAddress.TryParse(text, out var lit)) return "host is not a valid IP address";
            addrs = [lit];
        }
        else
        {
            try { addrs = await resolver.ResolveAsync(uri.DnsSafeHost, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return "host did not resolve"; }
            if (addrs.Count == 0) return "host did not resolve";
        }

        foreach (var ip in addrs)
        {
            var bad = CheckAddress(ip);
            if (bad is not null) return $"host resolves to a {bad}";
        }
        return null;
    }

    /// <summary>Opens the transport to ONE already-validated address (a seam for tests; production opens a TCP socket).</summary>
    public delegate ValueTask<Stream> ConnectToAddress(IPAddress address, int port, CancellationToken ct);

    /// <summary>
    /// HttpClient for the research fetch: no automatic redirects (the engine follows and re-checks each hop) and a connect-time check.
    /// DNS-rebinding defence: <see cref="SocketsHttpHandler.ConnectCallback"/> resolves the host AGAIN at the moment of connecting, refuses when
    /// ANY answer is non-public, and then connects to the very address it validated (never to the name), so an answer that changes between the
    /// pre-check and the connection cannot reach a private address. Proxy use is off (a proxy would resolve the name itself).
    /// </summary>
    public static HttpClient CreateSafeClient(IHostResolver? resolver = null, ConnectToAddress? connect = null)
    {
        var res = resolver ?? new SystemHostResolver();
        var open = connect ?? OpenTcp;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectCallback = async (ctx, ct) =>
            {
                var ep = ctx.DnsEndPoint;
                IReadOnlyList<IPAddress> addrs;
                if (IPAddress.TryParse(ep.Host.Trim('[', ']'), out var literal)) addrs = [literal];
                else
                {
                    try { addrs = await res.ResolveAsync(ep.Host, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { throw new HttpRequestException("Blocked: the host did not resolve."); }
                }
                if (addrs.Count == 0) throw new HttpRequestException("Blocked: the host did not resolve.");
                foreach (var ip in addrs)
                    if (CheckAddress(ip) is { } bad) throw new HttpRequestException($"Blocked at connect time: host resolves to a {bad}.");
                Exception? last = null;
                foreach (var ip in addrs)
                {
                    try { return await open(ip, ep.Port, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { last = ex; }
                }
                throw new HttpRequestException("Could not connect to the validated address.", last);
            }
        };
        return new HttpClient(handler);
    }

    private static async ValueTask<Stream> OpenTcp(IPAddress address, int port, CancellationToken ct)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    private static bool IsZero(byte[] b, int from, int count)
    {
        for (var i = from; i < from + count; i++) if (b[i] != 0) return false;
        return true;
    }
}
