// Loopback-only rule for local providers (local providers: nothing leaves the machine).
// Validation is on the parsed Uri + IPAddress, never on string prefixes, so look-alikes such as localhost.evil.com,
// 127.0.0.1.nip.io or userinfo tricks (http://127.0.0.1@evil.com) are rejected.
using System.Net;
using System.Net.Sockets;

namespace VAANI.Brain.Gateway;

public static class LoopbackEndpoint
{
    public static bool IsLoopback(Uri? uri) => Check(uri) is null;

    public static bool IsLoopback(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsLoopback(uri);

    /// <summary>Returns null when the endpoint is a plain loopback http(s) URL; otherwise a secret-free reason.</summary>
    public static string? Check(Uri? uri)
    {
        if (uri is null) return "endpoint is missing";
        if (!uri.IsAbsoluteUri) return "endpoint is not an absolute URL";
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return $"scheme '{uri.Scheme}' is not http/https";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "endpoint carries user info";

        switch (uri.HostNameType)
        {
            case UriHostNameType.Dns:
                return string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : $"host '{uri.Host}' is not localhost / 127.0.0.0/8 / ::1";
            case UriHostNameType.IPv4:
            case UriHostNameType.IPv6:
                var hostText = uri.Host.Trim('[', ']');
                var zone = hostText.IndexOf('%');
                if (zone >= 0) hostText = hostText[..zone];
                if (!IPAddress.TryParse(hostText, out var ip)) return $"host '{uri.Host}' is not a valid IP address";
                if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                return IPAddress.IsLoopback(ip) ? null : $"address '{uri.Host}' is not a loopback address";
            default:
                return $"host '{uri.Host}' is not a loopback address";
        }
    }
}
