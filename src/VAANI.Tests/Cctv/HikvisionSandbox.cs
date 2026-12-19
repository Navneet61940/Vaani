// Owner 2026-12-15 (CCTV sandbox): EMULATED Hikvision IP cameras on 127.0.0.1 that speak ISAPI like the real devices, for the tests and the live demo
// (tools\cctv-sandbox links this file). Design ported from skill pack tests/sandbox/hikvision-sandbox.mjs (read, not copied). These are NOT real
// cameras: what they prove is that Vaani speaks the protocol and decides correctly on the pictures / events such a camera sends.
//   - HTTP/1.1 over a plain TcpListener (no URL ACL needed); Digest auth (MD5, qop=auth, nonce expiry -> stale=TRUE); the account LOCKS after 5 wrong
//     logins for 30 minutes (like Hikvision firmware) and the sandbox counts every failed login;
//   - GET /ISAPI/System/deviceInfo; GET /ISAPI/Streaming/channels/101/picture (a JPEG of the scene NOW: background, the actors, lighting, sensor noise,
//     an OSD clock); GET/PUT /ISAPI/System/Video/inputs/channels/1/motionDetection; GET /ISAPI/Event/notification/alertStream = multipart/mixed with
//     heartbeats (videoloss inactive), VMD alerts while something moves, and on smart cameras fielddetection alerts with detectionTarget human / vehicle
//     plus the picture;
//   - actors: person (walks in, stays, walks out), cat, car, light change. The sandbox only shows what a camera would see and send; deciding whether a
//     person came is Vaani's job.
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using VAANI.Native.Camera;

namespace VAANI.Tests.Cctv;

public sealed record SandboxCameraDef(string Id, string Name, string Model, bool Smart, string Scene);

public sealed class SandboxActor
{
    public required string Kind { get; init; }   // person | cat | car | light
    public DateTimeOffset Start { get; init; }
    public double X0 { get; init; } = -60;
    public double X1 { get; init; } = 320;
    public double X2 { get; init; } = 720;
    public double Foot { get; init; }
    public double Size { get; init; }
    public double WalkMs { get; init; } = 2500;
    public double DwellMs { get; init; } = 2000;
    public double Factor { get; init; } = 1.35;
    public double DurMs { get; init; } = 6000;
    /// <summary>A person shown as this real photo (head and shoulders) instead of the drawn figure.</summary>
    public BgraPicture? Photo { get; init; }
    public double TotalMs => Kind == "light" ? DurMs : WalkMs * 2 + DwellMs;
}

public sealed class SandboxCamera
{
    public const int W = 640, H = 360;
    public SandboxCameraDef Def { get; }
    public int Port { get; private set; }
    public string User { get; }
    public string Password { get; }
    public TimeSpan Heartbeat { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan NonceLife { get; init; } = TimeSpan.FromSeconds(60);
    public bool Vmd { get; set; } = true;
    public bool Frozen { get; set; }
    public bool Online => _listener is not null;
    public int Requests, FailedLogins, LockedRequests, Snapshots, VmdAlerts, SmartAlerts, Heartbeats;
    public string Serial { get; }
    public string Mac { get; }

    private readonly List<SandboxActor> _actors = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _nonces = new();
    private readonly List<StreamClient> _streams = new();
    private readonly object _sync = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _accept, _ticker;
    private DateTimeOffset _lockUntil, _lastHb, _lastVmd;
    private int _fails;
    private readonly Dictionary<SandboxActor, DateTimeOffset> _lastSmart = new();

    private sealed class StreamClient(TcpClient client, Stream stream)
    {
        public readonly TcpClient Client = client;
        public readonly Stream Stream = stream;
        public readonly SemaphoreSlim Gate = new(1, 1);
    }

    public SandboxCamera(SandboxCameraDef def, string user, string password)
    {
        Def = def;
        User = user;
        Password = password;
        Serial = Regex.Replace(def.Model, "[^A-Za-z0-9-]", "") + "20240611AAWR" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
        Mac = "44:19:b6:" + string.Join(":", RandomNumberGenerator.GetBytes(3).Select(b => b.ToString("x2")));
    }

    private string Realm => $"IP Camera({Serial[^5..]})";

    public void Start(int port = 0)
    {
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Loopback, port == 0 ? Port : port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        var ct = _cts.Token;
        _accept = Task.Run(() => AcceptLoop(_listener, ct));
        _ticker = Task.Run(() => TickLoop(ct));
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch (Exception) { }
        _listener = null;
        lock (_sync) { foreach (var s in _streams) try { s.Client.Close(); } catch (Exception) { } _streams.Clear(); }
        try { await Task.WhenAll(new[] { _accept, _ticker }.Where(t => t is not null)!).WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { }
    }

    /// <summary>Who walks in when a "person" enters (null = the drawn figure); a real photo makes the person / face models see a real person.</summary>
    public BgraPicture? PersonPhoto { get; set; }

    public SandboxActor Enter(string kind, double walkMs = 2500, double dwellMs = 2000, double? x1 = null, BgraPicture? photo = null)
    {
        var a = new SandboxActor
        {
            Photo = kind == "person" ? photo ?? PersonPhoto : null,
            Kind = kind, Start = DateTimeOffset.UtcNow, WalkMs = walkMs, DwellMs = dwellMs, X1 = x1 ?? 320,
            Foot = kind == "cat" ? 335 : 330, Size = kind switch { "person" => 170, "cat" => 22, "car" => 70, _ => 0 },
        };
        lock (_sync) _actors.Add(a);
        return a;
    }

    public void Clear() { lock (_sync) _actors.Clear(); }

    public int StreamCount { get { lock (_sync) return _streams.Count; } }

    // ------------------------------------------------------------ pictures

    private sealed class Img(int w, int h)
    {
        public readonly int Wd = w, Ht = h;
        public readonly byte[] P = new byte[w * h * 3];
        public void Rect(double x, double y, double w, double h, (int R, int G, int B) c)
        {
            int x0 = Math.Max(0, (int)x), y0 = Math.Max(0, (int)y), x1 = Math.Min(Wd, (int)(x + w)), y1 = Math.Min(Ht, (int)(y + h));
            for (int j = y0; j < y1; j++) for (int i = x0; i < x1; i++) { int k = (j * Wd + i) * 3; P[k] = (byte)c.R; P[k + 1] = (byte)c.G; P[k + 2] = (byte)c.B; }
        }
        public void VGrad(int y, int h, (int, int, int) a, (int, int, int) b)
        {
            for (int j = 0; j < h; j++)
            {
                double t = (double)j / Math.Max(1, h - 1);
                Rect(0, y + j, Wd, 1, ((int)(a.Item1 + (b.Item1 - a.Item1) * t), (int)(a.Item2 + (b.Item2 - a.Item2) * t), (int)(a.Item3 + (b.Item3 - a.Item3) * t)));
            }
        }
        public void Ellipse(double cx, double cy, double rx, double ry, (int, int, int) c)
        {
            for (int j = (int)Math.Floor(cy - ry); j <= cy + ry; j++)
                for (int i = (int)Math.Floor(cx - rx); i <= cx + rx; i++)
                    if (Math.Pow((i - cx) / rx, 2) + Math.Pow((j - cy) / ry, 2) <= 1) Rect(i, j, 1, 1, c);
        }
        public double Lum(double x, double y)
        {
            int k = ((Math.Clamp((int)y, 0, Ht - 1)) * Wd + Math.Clamp((int)x, 0, Wd - 1)) * 3;
            return 0.299 * P[k] + 0.587 * P[k + 1] + 0.114 * P[k + 2];
        }
        public void Scale(double f) { for (int i = 0; i < P.Length; i++) P[i] = (byte)Math.Min(255, Math.Round(P[i] * f)); }
        public void Noise(int a, uint seed)
        {
            uint s = seed;
            for (int i = 0; i < P.Length; i++) { s = s * 1664525 + 1013904223; int v = P[i] + (int)((s >> 24) % (uint)(2 * a + 1)) - a; P[i] = (byte)Math.Clamp(v, 0, 255); }
        }
    }

    private static void DrawScene(Img img, string scene)
    {
        switch (scene)
        {
            case "gate":
                img.VGrad(0, 150, (120, 160, 205), (185, 205, 225)); img.Rect(0, 150, W, 210, (128, 128, 124)); img.Rect(0, 110, 180, 120, (170, 120, 90));
                img.Rect(460, 110, 180, 120, (170, 120, 90)); for (int x = 190; x < 450; x += 22) img.Rect(x, 100, 6, 135, (60, 62, 66)); img.Rect(180, 100, 280, 8, (60, 62, 66));
                img.Rect(0, 232, W, 4, (200, 200, 190));
                break;
            case "parking":
                img.Rect(0, 0, W, H, (70, 72, 76)); img.Rect(0, 0, W, 70, (40, 42, 46)); for (int x = 40; x < W; x += 120) img.Rect(x, 180, 4, 180, (220, 210, 90));
                img.Rect(70, 200, 90, 70, (150, 30, 35)); img.Rect(430, 205, 95, 68, (30, 70, 140)); for (int x = 0; x < W; x += 160) img.Rect(x + 70, 10, 30, 8, (235, 235, 220));
                break;
            default:   // yard
                img.VGrad(0, 120, (130, 170, 210), (180, 205, 225)); img.VGrad(120, 240, (70, 120, 55), (50, 95, 40)); for (int x = 0; x < W; x += 18) img.Rect(x, 95, 8, 60, (140, 110, 80));
                img.Rect(0, 105, W, 6, (120, 95, 70)); img.Rect(500, 40, 18, 150, (90, 65, 45)); img.Ellipse(509, 50, 70, 50, (40, 90, 40));
                break;
        }
    }

    private static (double X, double Foot, double Hgt, bool Moving)? Pos(SandboxActor a, DateTimeOffset t)
    {
        var dt = (t - a.Start).TotalMilliseconds;
        if (dt < 0 || dt > a.TotalMs) return null;
        double x; bool moving = true;
        if (dt < a.WalkMs) x = a.X0 + (a.X1 - a.X0) * (dt / a.WalkMs);
        else if (dt < a.WalkMs + a.DwellMs) { x = a.X1; moving = false; }
        else x = a.X1 + (a.X2 - a.X1) * ((dt - a.WalkMs - a.DwellMs) / a.WalkMs);
        return (x, a.Foot, a.Size, moving);
    }

    private static void DrawActor(Img img, SandboxActor a, DateTimeOffset t, Img bg)
    {
        if (Pos(a, t) is not { } p) return;
        var (x, foot, hgt, moving) = p;
        if (a.Kind == "person" && a.Photo is { } ph)
        {
            // the photo stands where the person stands: as high as the figure would be (0.9 of it), centred on x, feet on the ground line
            double h = hgt * 1.25, w = h * ph.Width / ph.Height, top = foot - h, left = x - w / 2;
            for (int j = Math.Max(0, (int)top); j < Math.Min(img.Ht, (int)(top + h)); j++)
                for (int i = Math.Max(0, (int)left); i < Math.Min(img.Wd, (int)(left + w)); i++)
                {
                    int sx = Math.Clamp((int)((i - left) / w * ph.Width), 0, ph.Width - 1), sy = Math.Clamp((int)((j - top) / h * ph.Height), 0, ph.Height - 1);
                    int k = (sy * ph.Width + sx) * 4;
                    img.Rect(i, j, 1, 1, (ph.Pixels[k + 2], ph.Pixels[k + 1], ph.Pixels[k]));
                }
        }
        else if (a.Kind == "person")
        {
            var dark = bg.Lum(x, foot - hgt * 0.5) > 110;
            var shirt = dark ? (40, 40, 110) : (235, 200, 40);
            var pants = dark ? (30, 30, 35) : (220, 220, 225);
            img.Ellipse(x, foot - hgt * 0.91, hgt * 0.07, hgt * 0.09, (200, 150, 120));
            img.Rect(x - hgt * 0.13, foot - hgt * 0.8, hgt * 0.26, hgt * 0.36, shirt);
            img.Rect(x - hgt * 0.17, foot - hgt * 0.78, hgt * 0.04, hgt * 0.3, shirt); img.Rect(x + hgt * 0.13, foot - hgt * 0.78, hgt * 0.04, hgt * 0.3, shirt);
            var sw = Math.Sin((t - a.Start).TotalMilliseconds / 180) * hgt * 0.03 * (moving ? 1 : 0);
            img.Rect(x - hgt * 0.11 + sw, foot - hgt * 0.44, hgt * 0.09, hgt * 0.44, pants); img.Rect(x + hgt * 0.02 - sw, foot - hgt * 0.44, hgt * 0.09, hgt * 0.44, pants);
        }
        else if (a.Kind == "cat")
        {
            var c = (30, 28, 26);
            img.Ellipse(x, foot - hgt * 0.5, hgt * 1.1, hgt * 0.45, c); img.Ellipse(x + hgt * 1.0, foot - hgt * 0.95, hgt * 0.4, hgt * 0.35, c); img.Rect(x - hgt * 1.6, foot - hgt * 0.9, hgt * 0.6, hgt * 0.15, c);
        }
        else if (a.Kind == "car")
        {
            img.Rect(x - hgt * 1.4, foot - hgt * 0.65, hgt * 2.8, hgt * 0.5, (200, 200, 205)); img.Rect(x - hgt * 0.8, foot - hgt, hgt * 1.6, hgt * 0.4, (60, 80, 100));
            img.Ellipse(x - hgt * 0.9, foot - hgt * 0.12, hgt * 0.2, hgt * 0.15, (20, 20, 20)); img.Ellipse(x + hgt * 0.9, foot - hgt * 0.12, hgt * 0.2, hgt * 0.15, (20, 20, 20));
        }
    }

    /// <summary>The camera's picture at time <paramref name="t"/> (JPEG).</summary>
    public Task<byte[]> FrameAsync(DateTimeOffset t)
    {
        List<SandboxActor> actors;
        lock (_sync) actors = _actors.ToList();
        var bg = new Img(W, H);
        DrawScene(bg, Def.Scene);
        var img = new Img(W, H);
        Buffer.BlockCopy(bg.P, 0, img.P, 0, bg.P.Length);
        foreach (var a in actors.Where(a => a.Kind != "light")) DrawActor(img, a, t, bg);
        var light = actors.FirstOrDefault(a => a.Kind == "light" && t >= a.Start && (t - a.Start).TotalMilliseconds <= a.DurMs);
        if (light is not null) img.Scale(light.Factor);
        img.Noise(3, (uint)(t.ToUnixTimeMilliseconds() / 40));
        // OSD: a black bar with the seconds as a moving mark (a real camera prints its clock there)
        img.Rect(8, 8, 300, 22, (0, 0, 0));
        img.Rect(14 + t.Second * 4, 12, 4, 14, (255, 255, 255));
        return ImageCodec.EncodeJpegAsync(img.P, W, H, 0.82);
    }

    // ------------------------------------------------------------ HTTP

    private async Task AcceptLoop(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(ct); }
            catch (Exception) { return; }
            _ = Task.Run(() => Serve(c, ct));
        }
    }

    private async Task Serve(TcpClient client, CancellationToken ct)
    {
        var stream = client.GetStream();
        var keep = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var head = await ReadHead(stream, ct);
                if (head is null) break;
                var lines = head.Split("\r\n");
                var first = lines[0].Split(' ');
                if (first.Length < 2) break;
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in lines.Skip(1)) { var i = line.IndexOf(':'); if (i > 0) headers[line[..i].Trim()] = line[(i + 1)..].Trim(); }
                var body = "";
                if (headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var n) && n > 0)
                {
                    var b = new byte[n]; int got = 0;
                    while (got < n) { var r = await stream.ReadAsync(b.AsMemory(got, n - got), ct); if (r == 0) break; got += r; }
                    body = Encoding.UTF8.GetString(b, 0, got);
                }
                if (Frozen) { await Task.Delay(Timeout.Infinite, ct); }
                Interlocked.Increment(ref Requests);
                var method = first[0];
                var url = first[1];
                if (!await AuthOk(stream, method, url, headers, ct)) continue;
                var path = url.Split('?')[0];
                if (path == "/ISAPI/Event/notification/alertStream")
                {
                    await Write(stream, "HTTP/1.1 200 OK\r\nContent-Type: multipart/mixed; boundary=boundary\r\nConnection: keep-alive\r\n\r\n", ct);
                    var sc = new StreamClient(client, stream);
                    lock (_sync) _streams.Add(sc);
                    await SendPart(sc, AlertXml("videoloss", "inactive", "videoloss alarm", null), null);
                    Interlocked.Increment(ref Heartbeats);
                    keep = true;
                    return;   // the ticker writes to it from now on
                }
                await Handle(stream, method, path, body, ct);
            }
        }
        catch (Exception) { }
        finally { if (!keep) try { client.Close(); } catch (Exception) { } }
    }

    private static async Task<string?> ReadHead(Stream s, CancellationToken ct)
    {
        var buf = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var r = await s.ReadAsync(one, ct);
            if (r == 0) return null;
            buf.Add(one[0]);
            if (buf.Count >= 4 && buf[^1] == '\n' && buf[^2] == '\r' && buf[^3] == '\n' && buf[^4] == '\r') return Encoding.ASCII.GetString(buf.ToArray(), 0, buf.Count - 4);
            if (buf.Count > 16384) return null;
        }
    }

    private static Task Write(Stream s, string text, CancellationToken ct) => s.WriteAsync(Encoding.UTF8.GetBytes(text), ct).AsTask();

    private static async Task Reply(Stream s, int code, string reason, string ctype, byte[] body, CancellationToken ct, string? extra = null)
    {
        await Write(s, $"HTTP/1.1 {code} {reason}\r\nContent-Type: {ctype}\r\nContent-Length: {body.Length}\r\n{extra}Connection: keep-alive\r\n\r\n", ct);
        await s.WriteAsync(body, ct);
    }

    private Task Xml(Stream s, string xml, CancellationToken ct, int code = 200, string reason = "OK") =>
        Reply(s, code, reason, "application/xml; charset=\"UTF-8\"", Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + xml), ct);

    private async Task Challenge(Stream s, bool stale, CancellationToken ct)
    {
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _nonces[nonce] = DateTimeOffset.UtcNow;
        var locked = _lockUntil > DateTimeOffset.UtcNow;
        var body = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><userCheck><statusValue>401</statusValue><statusString>Unauthorized</statusString><lockStatus>{(locked ? "lock" : "unlock")}</lockStatus></userCheck>");
        await Reply(s, 401, "Unauthorized", "application/xml", body, ct, $"WWW-Authenticate: Digest qop=\"auth\", realm=\"{Realm}\", nonce=\"{nonce}\", stale=\"{(stale ? "TRUE" : "FALSE")}\"\r\n");
    }

    private async Task<bool> AuthOk(Stream s, string method, string url, Dictionary<string, string> headers, CancellationToken ct)
    {
        if (!headers.TryGetValue("Authorization", out var h) || !h.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase)) { await Challenge(s, false, ct); return false; }
        var o = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(h[7..], @"(\w+)=(?:""([^""]*)""|([^,\s]+))")) o[m.Groups[1].Value] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
        if (!o.TryGetValue("nonce", out var nonce) || !_nonces.TryGetValue(nonce, out var issued)) { await Challenge(s, false, ct); return false; }
        if (DateTimeOffset.UtcNow - issued > NonceLife) { _nonces.TryRemove(nonce, out _); await Challenge(s, true, ct); return false; }
        if (_lockUntil > DateTimeOffset.UtcNow) { Interlocked.Increment(ref LockedRequests); await Challenge(s, false, ct); return false; }
        static string Md5(string x) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(x))).ToLowerInvariant();
        var ha1 = Md5($"{User}:{Realm}:{Password}");
        var ha2 = Md5($"{method}:{o.GetValueOrDefault("uri")}");
        var want = o.TryGetValue("qop", out var qop) ? Md5($"{ha1}:{nonce}:{o.GetValueOrDefault("nc")}:{o.GetValueOrDefault("cnonce")}:{qop}:{ha2}") : Md5($"{ha1}:{nonce}:{ha2}");
        if (o.GetValueOrDefault("username") != User || o.GetValueOrDefault("response") != want || o.GetValueOrDefault("uri") != url)
        {
            Interlocked.Increment(ref FailedLogins);
            if (++_fails >= 5) { _lockUntil = DateTimeOffset.UtcNow.AddMinutes(30); _fails = 0; }
            await Challenge(s, false, ct);
            return false;
        }
        _fails = 0;
        return true;
    }

    private const string Ns = "version=\"2.0\" xmlns=\"http://www.hikvision.com/ver20/XMLSchema\"";

    private async Task Handle(Stream s, string method, string path, string body, CancellationToken ct)
    {
        if (path == "/ISAPI/System/deviceInfo")
        {
            await Xml(s, $"<DeviceInfo {Ns}><deviceName>{Def.Name}</deviceName><model>{Def.Model}</model><serialNumber>{Serial}</serialNumber><macAddress>{Mac}</macAddress><firmwareVersion>V5.7.15</firmwareVersion><firmwareReleasedDate>build 240322</firmwareReleasedDate><deviceType>IPCamera</deviceType></DeviceInfo>", ct);
            return;
        }
        if (path is "/ISAPI/Streaming/channels/101/picture" or "/ISAPI/Streaming/channels/1/picture")
        {
            Interlocked.Increment(ref Snapshots);
            await Reply(s, 200, "OK", "image/jpeg", await FrameAsync(DateTimeOffset.UtcNow), ct);
            return;
        }
        if (path == "/ISAPI/System/Video/inputs/channels/1/motionDetection")
        {
            if (method == "PUT")
            {
                var m = Regex.Match(body, "<enabled>(true|false)</enabled>");
                if (!m.Success) { await Xml(s, "<ResponseStatus><statusCode>6</statusCode><subStatusCode>badXmlContent</subStatusCode></ResponseStatus>", ct, 400, "Bad Request"); return; }
                Vmd = m.Groups[1].Value == "true";
                await Xml(s, $"<ResponseStatus {Ns}><statusCode>1</statusCode><statusString>OK</statusString><subStatusCode>ok</subStatusCode></ResponseStatus>", ct);
                return;
            }
            await Xml(s, $"<MotionDetection {Ns}><id>1</id><enabled>{(Vmd ? "true" : "false")}</enabled><samplingInterval>2</samplingInterval></MotionDetection>", ct);
            return;
        }
        await Xml(s, $"<ResponseStatus {Ns}><statusCode>4</statusCode><statusString>Invalid Operation</statusString><subStatusCode>notSupport</subStatusCode></ResponseStatus>", ct, 403, "Forbidden");
    }

    private string AlertXml(string type, string state, string desc, string? target) =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<EventNotificationAlert {Ns}>\n<ipAddress>127.0.0.1</ipAddress>\n<portNo>{Port}</portNo>\n<protocol>HTTP</protocol>\n<macAddress>{Mac}</macAddress>\n<channelID>1</channelID>\n<dateTime>{DateTimeOffset.Now:yyyy-MM-ddTHH:mm:sszzz}</dateTime>\n<activePostCount>1</activePostCount>\n<eventType>{type}</eventType>\n<eventState>{state}</eventState>\n<eventDescription>{desc}</eventDescription>\n"
        + (target is null ? "" : $"<DetectionRegionList><DetectionRegionEntry><regionID>1</regionID><sensitivityLevel>50</sensitivityLevel><detectionTarget>{target}</detectionTarget></DetectionRegionEntry></DetectionRegionList>\n<picNum>1</picNum>\n")
        + "</EventNotificationAlert>\n";

    private async Task SendPart(StreamClient sc, string xml, byte[]? jpg)
    {
        await sc.Gate.WaitAsync();
        try
        {
            var x = Encoding.UTF8.GetBytes(xml);
            var head = Encoding.ASCII.GetBytes($"--boundary\r\nContent-Type: application/xml; charset=\"UTF-8\"\r\nContent-Length: {x.Length}\r\n\r\n");
            await sc.Stream.WriteAsync(head);
            await sc.Stream.WriteAsync(x);
            await sc.Stream.WriteAsync("\r\n"u8.ToArray());
            if (jpg is not null)
            {
                await sc.Stream.WriteAsync(Encoding.ASCII.GetBytes($"--boundary\r\nContent-Type: image/jpeg\r\nContent-Length: {jpg.Length}\r\n\r\n"));
                await sc.Stream.WriteAsync(jpg);
                await sc.Stream.WriteAsync("\r\n"u8.ToArray());
            }
            await sc.Stream.FlushAsync();
        }
        catch (Exception)
        {
            lock (_sync) _streams.Remove(sc);
            try { sc.Client.Close(); } catch (Exception) { }
        }
        finally { sc.Gate.Release(); }
    }

    private async Task Broadcast(string xml, byte[]? jpg)
    {
        List<StreamClient> all;
        lock (_sync) all = _streams.ToList();
        foreach (var s in all) await SendPart(s, xml, jpg);
    }

    private async Task TickLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { return; }
            if (Frozen) continue;
            var t = DateTimeOffset.UtcNow;
            try
            {
                if (t - _lastHb >= Heartbeat) { _lastHb = t; await Broadcast(AlertXml("videoloss", "inactive", "videoloss alarm", null), null); Interlocked.Increment(ref Heartbeats); }
                List<SandboxActor> moving;
                lock (_sync)
                {
                    _actors.RemoveAll(a => (t - a.Start).TotalMilliseconds > a.TotalMs + 2000);
                    moving = _actors.Where(a => a.Kind == "light" ? (t - a.Start).TotalMilliseconds is >= 0 and < 1500 : Pos(a, t)?.Moving == true).ToList();
                }
                if (Vmd && moving.Count > 0 && t - _lastVmd >= TimeSpan.FromSeconds(1)) { _lastVmd = t; await Broadcast(AlertXml("VMD", "active", "Motion alarm", null), null); Interlocked.Increment(ref VmdAlerts); }
                if (Def.Smart)
                    foreach (var a in moving.Where(a => a.Kind is "person" or "car"))
                    {
                        if (_lastSmart.TryGetValue(a, out var last) && t - last < TimeSpan.FromSeconds(2)) continue;
                        _lastSmart[a] = t;
                        await Broadcast(AlertXml("fielddetection", "active", "fielddetection alarm", a.Kind == "person" ? "human" : "vehicle"), await FrameAsync(t));
                        Interlocked.Increment(ref SmartAlerts);
                    }
            }
            catch (Exception) { }
        }
    }
}

/// <summary>Several emulated cameras (Main Gate + Parking = smart AcuSense models, Back Yard = basic VMD-only model).</summary>
public sealed class HikvisionSandbox : IAsyncDisposable
{
    public static readonly SandboxCameraDef[] Defaults =
    {
        new("cam1", "Main Gate", "DS-2CD2386G2-ISU/SL", true, "gate"),
        new("cam2", "Parking", "DS-2CD2T47G2-L", true, "parking"),
        new("cam3", "Back Yard", "DS-2CD1023G0E-I", false, "yard"),
    };

    public IReadOnlyList<SandboxCamera> Cameras { get; }

    private HikvisionSandbox(IReadOnlyList<SandboxCamera> cams) => Cameras = cams;

    public static HikvisionSandbox Start(IEnumerable<SandboxCameraDef>? defs = null, int basePort = 0, string user = "admin", Func<SandboxCameraDef, string>? passwordOf = null,
        TimeSpan? heartbeat = null)
    {
        var list = new List<SandboxCamera>();
        int i = 0;
        foreach (var d in defs ?? Defaults)
        {
            var c = new SandboxCamera(d, user, passwordOf?.Invoke(d) ?? $"Hik@{d.Id}2026") { Heartbeat = heartbeat ?? TimeSpan.FromSeconds(10) };
            c.Start(basePort == 0 ? 0 : basePort + i);
            list.Add(c);
            i++;
        }
        return new HikvisionSandbox(list);
    }

    public SandboxCamera this[string id] => Cameras.First(c => c.Def.Id == id || c.Def.Name.Equals(id, StringComparison.OrdinalIgnoreCase));

    public async ValueTask DisposeAsync() { foreach (var c in Cameras) await c.StopAsync(); }
}
