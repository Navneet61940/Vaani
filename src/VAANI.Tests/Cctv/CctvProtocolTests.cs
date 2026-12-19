// Owner 2026-12-15 (CCTV): the protocol pieces on their own: Digest (RFC 2617 vector), the alertStream parser (parts split anywhere, pictures attached,
// heartbeats), the picture check on the emulated camera's real JPEGs (person yes; cat / car / light change no), the ISAPI client against the emulated
// camera (login, picture, ONE try on a wrong password), the local-network rule and the camera list (DPAPI, never the clear password on disk).
using System.Text;
using VAANI.Native.Camera;
using VAANI.Wiring.Cctv;
using VAANI.Wiring.Secrets;
using Xunit;

namespace VAANI.Tests.Cctv;

public sealed class CctvProtocolTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-cctv-" + Guid.NewGuid().ToString("N"));
    public CctvProtocolTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    [Fact]
    public void Digest_matches_the_RFC_2617_example()
    {
        var ch = Digest.ParseChallenge("Digest realm=\"testrealm@host.com\", qop=\"auth,auth-int\", nonce=\"dcd98b7102dd2f0e8b11d0f600bfb0c093\", opaque=\"5ccc069c403ebaf9f0171e9517f40e41\"")!;
        var h = Digest.Header("Mufasa", "Circle Of Life", "GET", "/dir/index.html", ch, 1, "0a4f113b");
        Assert.Contains("response=\"6629fae49393a05397450978507c4ef1\"", h);
        Assert.Contains("qop=auth, nc=00000001, cnonce=\"0a4f113b\"", h);
        Assert.Contains("opaque=\"5ccc069c403ebaf9f0171e9517f40e41\"", h);
        Assert.Null(Digest.ParseChallenge("Basic realm=\"x\""));
    }

    private static byte[] Part(string ctype, byte[] body, bool length = true) =>
        Encoding.ASCII.GetBytes($"--boundary\r\nContent-Type: {ctype}\r\n{(length ? $"Content-Length: {body.Length}\r\n" : "")}\r\n").Concat(body).Concat("\r\n"u8.ToArray()).ToArray();

    private static string Alert(string type, string state, string? target = null) =>
        $"<EventNotificationAlert version=\"2.0\"><channelID>1</channelID><eventType>{type}</eventType><eventState>{state}</eventState>"
        + (target is null ? "" : $"<DetectionRegionList><DetectionRegionEntry><detectionTarget>{target}</detectionTarget></DetectionRegionEntry></DetectionRegionList><picNum>1</picNum>")
        + "</EventNotificationAlert>";

    [Fact]
    public void The_alert_stream_parser_reads_parts_split_anywhere_and_attaches_the_picture()
    {
        var jpg = new byte[] { 0xFF, 0xD8, 1, 2, 3, 0xFF, 0xD9 };
        var all = Part("application/xml", Encoding.UTF8.GetBytes(Alert("videoloss", "inactive")))
            .Concat(Part("application/xml", Encoding.UTF8.GetBytes(Alert("VMD", "active"))))
            .Concat(Part("application/xml", Encoding.UTF8.GetBytes(Alert("fielddetection", "active", "human"))))
            .Concat(Part("image/jpeg", jpg))
            .Concat(Part("application/xml", Encoding.UTF8.GetBytes(Alert("linedetection", "active", "vehicle")), length: false))
            .Concat(Encoding.ASCII.GetBytes("--boundary\r\n")).ToArray();
        for (int chunk = 1; chunk <= 64; chunk *= 2)
        {
            var p = new AlertStreamParser("boundary");
            var got = new List<CameraAlert>();
            for (int i = 0; i < all.Length; i += chunk) got.AddRange(p.Feed(all.AsSpan(i, Math.Min(chunk, all.Length - i))));
            Assert.True(got.Count >= 3, $"chunk {chunk}: {got.Count}");
            Assert.True(got[0].Heartbeat);
            Assert.False(got[0].IsMovement);
            Assert.Equal("vmd", got[1].EventType);
            Assert.True(got[1].IsMovement);
            Assert.Equal("fielddetection", got[2].EventType);
            Assert.Equal("human", got[2].Target);
            Assert.Equal(jpg, got[2].Picture);
        }
    }

    [Fact]
    public void A_public_address_is_refused_and_local_ones_are_allowed()
    {
        Assert.True(IsapiClient.IsLocal(System.Net.IPAddress.Parse("192.168.1.64")));
        Assert.True(IsapiClient.IsLocal(System.Net.IPAddress.Parse("10.0.0.9")));
        Assert.True(IsapiClient.IsLocal(System.Net.IPAddress.Parse("172.20.1.1")));
        Assert.True(IsapiClient.IsLocal(System.Net.IPAddress.Loopback));
        Assert.False(IsapiClient.IsLocal(System.Net.IPAddress.Parse("8.8.8.8")));
        Assert.False(IsapiClient.IsLocal(System.Net.IPAddress.Parse("172.40.1.1")));
        Assert.Null(IsapiClient.NotLocalReasonAsync("127.0.0.1", default).Result);
        Assert.Contains("not an address on this network", IsapiClient.NotLocalReasonAsync("8.8.8.8", default).Result);
    }

    [Fact]
    public async Task The_client_logs_in_reads_the_device_and_a_JPEG_from_the_emulated_camera()
    {
        await using var sb = HikvisionSandbox.Start();
        var cam = sb["cam1"];
        using var c = new IsapiClient("127.0.0.1", cam.Port, "admin", cam.Password);
        var info = await c.DeviceInfoAsync(default);
        Assert.Equal("DS-2CD2386G2-ISU/SL", info.Model);
        Assert.Equal(cam.Serial, info.SerialNumber);
        var jpg = await c.SnapshotAsync(default);
        Assert.True(ImageCodec.LooksLikeJpeg(jpg));
        Assert.True(await c.MotionDetectionAsync(default));
        Assert.Equal(0, cam.FailedLogins);
    }

    [Fact]
    public async Task A_wrong_password_costs_exactly_ONE_login_on_the_camera()
    {
        await using var sb = HikvisionSandbox.Start();
        var cam = sb["cam1"];
        using var c = new IsapiClient("127.0.0.1", cam.Port, "admin", "wrong-password");
        var ex = await Assert.ThrowsAsync<IsapiException>(() => c.DeviceInfoAsync(default));
        Assert.Equal(IsapiErrorKind.Auth, ex.Kind);
        Assert.Equal(1, c.AuthenticatedAttempts);
        Assert.Equal(1, cam.FailedLogins);
        Assert.DoesNotContain("wrong-password", ex.Message);
    }

    [Fact]
    public async Task An_unreachable_camera_is_reported_as_offline()
    {
        await using var sb = HikvisionSandbox.Start();
        var cam = sb["cam2"];
        var port = cam.Port;
        await cam.StopAsync();
        using var c = new IsapiClient("127.0.0.1", port, "admin", cam.Password);
        var ex = await Assert.ThrowsAsync<IsapiException>(() => c.DeviceInfoAsync(default));
        Assert.Equal(IsapiErrorKind.Offline, ex.Kind);
    }

    private static async Task<SceneVerdict> Check(SandboxCamera cam, Func<DateTimeOffset, DateTimeOffset> at)
    {
        var t0 = DateTimeOffset.UtcNow;
        var empty = await ImageCodec.LumaGridAsync(await cam.FrameAsync(t0.AddSeconds(-30)));
        return SceneCheck.Analyze(empty, await ImageCodec.LumaGridAsync(await cam.FrameAsync(at(t0))));
    }

    [Fact]
    public async Task The_picture_check_sees_a_person_but_not_a_cat_a_car_or_a_light_change()
    {
        await using var sb = HikvisionSandbox.Start();
        foreach (var id in new[] { "cam1", "cam2", "cam3" })
        {
            var cam = sb[id];
            cam.Clear();
            var p = cam.Enter("person", walkMs: 1000, dwellMs: 5000);
            var person = await Check(cam, _ => p.Start.AddMilliseconds(2000));
            Assert.True(person.Person, id + ": " + person.Reason);
            cam.Clear();
            var cat = cam.Enter("cat", walkMs: 1000, dwellMs: 5000);
            var catV = await Check(cam, _ => cat.Start.AddMilliseconds(2000));
            Assert.False(catV.Person, id + " cat: " + catV.Reason);
            cam.Clear();
            var car = cam.Enter("car", walkMs: 1000, dwellMs: 5000);
            var carV = await Check(cam, _ => car.Start.AddMilliseconds(2000));
            Assert.False(carV.Person, id + " car: " + carV.Reason);
            cam.Clear();
            var light = cam.Enter("light");
            var lightV = await Check(cam, _ => light.Start.AddMilliseconds(500));
            Assert.False(lightV.Person, id + " light: " + lightV.Reason);
            cam.Clear();
            var none = await Check(cam, t => t);
            Assert.False(none.Person, id + " empty: " + none.Reason);
        }
    }

    [Fact]
    public void Without_an_empty_scene_picture_the_check_claims_nothing()
    {
        var v = SceneCheck.Analyze(null, new LumaGrid(2, 2, new double[4], 16, 16));
        Assert.False(v.Person);
        Assert.Contains("no empty-scene picture", v.Reason);
    }

    [Fact]
    public void The_camera_list_keeps_the_password_only_DPAPI_encrypted_and_finds_cameras_by_name_or_number()
    {
        var reg = new CameraRegistry(_dir, new DpapiSecretProtector());
        reg.Upsert(new CameraEntry { Id = reg.NewId(), Name = "Main Gate", Host = "192.168.1.64" }, "S3cret-Pass!");
        reg.Upsert(new CameraEntry { Id = reg.NewId(), Name = "Parking", Host = "192.168.1.65", Port = 8000 }, "Other-Pass#2");
        var text = File.ReadAllText(reg.FilePath);
        Assert.DoesNotContain("S3cret-Pass!", text);
        Assert.DoesNotContain("Other-Pass#2", text);
        var again = new CameraRegistry(_dir, new DpapiSecretProtector());
        Assert.Equal("S3cret-Pass!", again.PasswordOf(again.Find("gate")!));
        Assert.Equal("Parking", again.Find("2")!.Name);
        Assert.Equal("Parking", again.Find("camera 2")!.Name);
        Assert.Equal("Main Gate", again.Find("main gate")!.Name);
        Assert.Null(again.Find("kitchen"));
        Assert.DoesNotContain("S3cret", again.Find("gate")!.Public);
        Assert.True(again.Remove(again.Find("gate")!.Id));
        Assert.Single(again.All);
        Assert.DoesNotContain("Main Gate", File.ReadAllText(reg.FilePath));
    }
}
