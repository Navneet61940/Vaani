// Owner 2026-12-15 (CCTV, Hikvision): the ISAPI client. Design ported from skill pack core/cctv.mjs (read, not copied):
//   - HTTP Digest (MD5, qop=auth) written here, never HttpClient's own credential handling: a 401 is answered exactly ONCE per request. Hikvision locks
//     the account after 5 wrong logins, so a refused login is reported at once (IsapiErrorKind.Auth) and the caller must not try again by itself;
//   - GET /ISAPI/System/deviceInfo, GET /ISAPI/Streaming/channels/<ch>01/picture (JPEG), GET /ISAPI/System/Video/inputs/channels/<ch>/motionDetection,
//     GET /ISAPI/Event/notification/alertStream (long-lived multipart/mixed: alerts, heartbeats, attached pictures; see AlertStreamParser);
//   - plain HTTP to a camera on THIS network only (loopback, private, link-local addresses or a name that resolves to one): Digest over the internet
//     would expose the login, so a public address is refused with the reason.
// The password is held only in this object's memory (from the DPAPI store); it is never logged, never put in an exception text.
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Wiring.Cctv;

public enum IsapiErrorKind { Offline, Timeout, Auth, NotSupported, Http, NotLocal, BadPicture }

public sealed class IsapiException(IsapiErrorKind kind, string message, int status = 0) : Exception(message)
{
    public IsapiErrorKind Kind { get; } = kind;
    public int Status { get; } = status;
}

/// <summary>What /ISAPI/System/deviceInfo says.</summary>
public sealed record IsapiDeviceInfo(string? DeviceName, string? Model, string? SerialNumber, string? FirmwareVersion, string? DeviceType, string? MacAddress);

/// <summary>An open alertStream: read <see cref="Body"/> with an <see cref="AlertStreamParser"/>; dispose to close it.</summary>
public sealed class IsapiStream(HttpResponseMessage response, Stream body, string boundary) : IDisposable
{
    public Stream Body { get; } = body;
    public string Boundary { get; } = boundary;
    public void Dispose()
    {
        try { Body.Dispose(); } catch (Exception) { }
        try { response.Dispose(); } catch (Exception) { }
    }
}

public static partial class Digest
{
    [GeneratedRegex(@"(\w+)\s*=\s*(?:""([^""]*)""|([^,\s]+))", RegexOptions.CultureInvariant)]
    private static partial Regex Pair();

    /// <summary>The fields of a "Digest ..." challenge (lower-case names), or null when it is not Digest.</summary>
    public static Dictionary<string, string>? ParseChallenge(string? header)
    {
        if (string.IsNullOrWhiteSpace(header) || !header.TrimStart().StartsWith("Digest ", StringComparison.OrdinalIgnoreCase)) return null;
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Pair().Matches(header.TrimStart()[7..])) d[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
        return d.ContainsKey("nonce") && d.ContainsKey("realm") ? d : null;
    }

    public static string Md5Hex(string s) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    /// <summary>The Authorization header value for one request (RFC 2617 / 7616 with MD5; qop=auth when offered).</summary>
    public static string Header(string user, string password, string method, string uri, IReadOnlyDictionary<string, string> ch, int nc, string cnonce)
    {
        var ha1 = Md5Hex($"{user}:{ch["realm"]}:{password}");
        var ha2 = Md5Hex($"{method}:{uri}");
        string? qop = null;
        if (ch.TryGetValue("qop", out var q) && q.Length > 0)
        {
            var opts = q.Split(',').Select(x => x.Trim()).ToList();
            qop = opts.Contains("auth") ? "auth" : opts[0];
        }
        var ncs = nc.ToString("x8");
        var response = qop is null ? Md5Hex($"{ha1}:{ch["nonce"]}:{ha2}") : Md5Hex($"{ha1}:{ch["nonce"]}:{ncs}:{cnonce}:{qop}:{ha2}");
        var sb = new StringBuilder();
        sb.Append($"Digest username=\"{user}\", realm=\"{ch["realm"]}\", nonce=\"{ch["nonce"]}\", uri=\"{uri}\", algorithm=MD5, response=\"{response}\"");
        if (ch.TryGetValue("opaque", out var opaque)) sb.Append($", opaque=\"{opaque}\"");
        if (qop is not null) sb.Append($", qop={qop}, nc={ncs}, cnonce=\"{cnonce}\"");
        return sb.ToString();
    }
}

public sealed class IsapiClient : IDisposable
{
    public string Host { get; }
    public int Port { get; }
    public string User { get; }
    public int Channel { get; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(8);

    private readonly string _password;
    private readonly HttpClient _http;
    private readonly object _sync = new();
    private Dictionary<string, string>? _challenge;
    private int _nc;

    /// <summary>Counts the requests that carried a login (tests: a wrong password costs exactly one).</summary>
    public int AuthenticatedAttempts { get; private set; }

    public IsapiClient(string host, int port, string user, string password, int channel = 1, HttpMessageHandler? handler = null)
    {
        Host = (host ?? "").Trim();
        Port = port;
        User = user ?? "";
        _password = password ?? "";
        Channel = channel < 1 ? 1 : channel;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(6) })
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Null when <paramref name="host"/> is on this network (loopback / private / link-local, or a name resolving only to such addresses); else why not.</summary>
    public static async Task<string?> NotLocalReasonAsync(string host, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host)) return "no camera address was given";
        IPAddress[] addrs;
        if (IPAddress.TryParse(host.Trim().Trim('[', ']'), out var ip)) addrs = new[] { ip };
        else
        {
            try { addrs = await Dns.GetHostAddressesAsync(host.Trim(), ct).ConfigureAwait(false); }
            catch (SocketException) { return $"the name \"{host}\" could not be found on this network"; }
        }
        if (addrs.Length == 0) return $"the name \"{host}\" could not be found on this network";
        foreach (var a in addrs)
            if (!IsLocal(a)) return $"{host} is not an address on this network ({a}); a camera login over the internet in plain HTTP would expose the password";
        return null;
    }

    public static bool IsLocal(IPAddress a)
    {
        if (IPAddress.IsLoopback(a)) return true;
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (a.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }
        return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6UniqueLocal;
    }

    private Uri UriOf(string path) => new($"http://{(Host.Contains(':') && !Host.StartsWith('[') ? "[" + Host + "]" : Host)}:{Port}{path}");

    private HttpRequestMessage Build(HttpMethod method, string path, string? body)
    {
        var req = new HttpRequestMessage(method, UriOf(path));
        req.Headers.ConnectionClose = false;
        lock (_sync)
        {
            if (_challenge is not null)
            {
                _nc++;
                AuthenticatedAttempts++;
                req.Headers.TryAddWithoutValidation("Authorization", Digest.Header(User, _password, method.Method, path, _challenge, _nc, Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant()));
            }
        }
        if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, "application/xml");
        return req;
    }

    private async Task<HttpResponseMessage> OnceAsync(HttpMethod method, string path, string? body, bool stream, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = Build(method, path, body);
        try
        {
            var resp = await _http.SendAsync(req, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
            return resp;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IsapiException(IsapiErrorKind.Timeout, $"no answer from the camera {Host}:{Port} in {timeout.TotalSeconds:0} s"); }
        catch (HttpRequestException ex) { throw new IsapiException(IsapiErrorKind.Offline, $"the camera {Host}:{Port} is not reachable ({(ex.InnerException as SocketException)?.SocketErrorCode.ToString() ?? ex.HttpRequestError.ToString()})"); }
    }

    /// <summary>One ISAPI request. A 401 challenge is answered ONCE (a first challenge or an expired nonce); a second 401 = wrong user / password.</summary>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? body = null, bool stream = false, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var t = timeout ?? Timeout;
        var r = await OnceAsync(method, path, body, stream, t, ct).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.Unauthorized)
        {
            var header = r.Headers.WwwAuthenticate.Select(h => h.ToString()).FirstOrDefault(h => h.StartsWith("Digest", StringComparison.OrdinalIgnoreCase));
            r.Dispose();
            var ch = Digest.ParseChallenge(header);
            if (ch is null) throw new IsapiException(IsapiErrorKind.Auth, "the camera asked for a login type other than Digest", 401);
            lock (_sync) { _challenge = ch; _nc = 0; }
            r = await OnceAsync(method, path, body, stream, t, ct).ConfigureAwait(false);
            if (r.StatusCode == HttpStatusCode.Unauthorized)
            {
                r.Dispose();
                lock (_sync) _challenge = null;
                throw new IsapiException(IsapiErrorKind.Auth, "the camera refused the login (wrong user name or password)", 401);
            }
        }
        if ((int)r.StatusCode >= 400)
        {
            var text = stream ? "" : await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var status = (int)r.StatusCode;
            r.Dispose();
            if (status == 403 && text.Contains("notSupport", StringComparison.OrdinalIgnoreCase)) throw new IsapiException(IsapiErrorKind.NotSupported, $"{path} is not supported by this camera", 403);
            if (status == 404) throw new IsapiException(IsapiErrorKind.NotSupported, $"{path} does not exist on this camera", 404);
            var sub = Xml.Tag(text, "subStatusCode");
            throw new IsapiException(IsapiErrorKind.Http, $"{method} {path} -> HTTP {status}{(sub is null ? "" : " (" + sub + ")")}", status);
        }
        return r;
    }

    public async Task<IsapiDeviceInfo> DeviceInfoAsync(CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Get, "/ISAPI/System/deviceInfo", ct: ct).ConfigureAwait(false);
        var x = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return new IsapiDeviceInfo(Xml.Tag(x, "deviceName"), Xml.Tag(x, "model"), Xml.Tag(x, "serialNumber"), Xml.Tag(x, "firmwareVersion"), Xml.Tag(x, "deviceType"), Xml.Tag(x, "macAddress"));
    }

    /// <summary>The picture path of the camera's main stream of its channel (channel 1 = 101).</summary>
    public string PicturePath => $"/ISAPI/Streaming/channels/{Channel}01/picture";

    /// <summary>One JPEG of what the camera sees now.</summary>
    public async Task<byte[]> SnapshotAsync(CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Get, PicturePath, timeout: TimeSpan.FromSeconds(12), ct: ct).ConfigureAwait(false);
        var bytes = await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (!VAANI.Native.Camera.ImageCodec.LooksLikeJpeg(bytes)) throw new IsapiException(IsapiErrorKind.BadPicture, "the camera's picture is not a JPEG");
        return bytes;
    }

    /// <summary>Whether motion detection (VMD) is switched on for the channel; null when the camera does not offer it.</summary>
    public async Task<bool?> MotionDetectionAsync(CancellationToken ct)
    {
        try
        {
            using var r = await SendAsync(HttpMethod.Get, $"/ISAPI/System/Video/inputs/channels/{Channel}/motionDetection", ct: ct).ConfigureAwait(false);
            var x = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var e = Xml.Tag(x, "enabled");
            return e is null ? null : string.Equals(e, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (IsapiException ex) when (ex.Kind == IsapiErrorKind.NotSupported) { return null; }
    }

    /// <summary>Opens the event stream (stays open; the camera sends alerts and heartbeats).</summary>
    public async Task<IsapiStream> AlertStreamAsync(CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Get, "/ISAPI/Event/notification/alertStream", stream: true, timeout: TimeSpan.FromSeconds(15), ct: ct).ConfigureAwait(false);
        var ctype = r.Content.Headers.ContentType;
        var boundary = ctype?.Parameters.FirstOrDefault(p => string.Equals(p.Name, "boundary", StringComparison.OrdinalIgnoreCase))?.Value?.Trim('"') ?? "boundary";
        var body = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return new IsapiStream(r, body, boundary);
    }
}

public static partial class Xml
{
    /// <summary>The inner text of the first &lt;tag&gt; (any namespace prefix), trimmed; null when absent.</summary>
    public static string? Tag(string? xml, string tag)
    {
        if (string.IsNullOrEmpty(xml)) return null;
        var m = Regex.Match(xml, $@"<(?:\w+:)?{Regex.Escape(tag)}(?:\s[^>]*)?>([\s\S]*?)</(?:\w+:)?{Regex.Escape(tag)}>", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value.Trim()) : null;
    }
}
