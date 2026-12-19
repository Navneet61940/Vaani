// Owner 2026-12-15 (CCTV): the watch against EMULATED Hikvision cameras (HikvisionSandbox, 127.0.0.1): a person at a smart camera is ONE alert
// (camera AI + photo) and the visit ends when the picture is empty again; a person at a basic VMD-only camera is found by Vaani's picture check; a cat
// and a light change are ignored; a wrong password stops that camera after ONE failed login (no retries that would lock the account); a camera that
// goes away is reported and found again.
using System.Collections.Concurrent;
using VAANI.Wiring.Cctv;
using VAANI.Wiring.Secrets;
using Xunit;

namespace VAANI.Tests.Cctv;

internal sealed class PlainProtector : ISecretProtector
{
    public string Protect(string plain) => "enc:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plain));
    public string Unprotect(string cipher) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cipher[4..]));
}

internal sealed class WatchRig : IAsyncDisposable
{
    public readonly string Dir = Path.Combine(Path.GetTempPath(), "vaani-cctvw-" + Guid.NewGuid().ToString("N"));
    public readonly HikvisionSandbox Sandbox;
    public readonly CameraRegistry Registry;
    public readonly CctvMonitor Monitor;
    public readonly ConcurrentQueue<CctvEvent> Events = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _run;

    public static readonly CctvMonitorOptions Fast = new()
    {
        Settle = TimeSpan.FromMilliseconds(200), VisitQuiet = TimeSpan.FromMilliseconds(1500), VisitRecheck = TimeSpan.FromMilliseconds(400), Tick = TimeSpan.FromMilliseconds(200),
        HeartbeatTimeout = TimeSpan.FromSeconds(3), BackoffMin = TimeSpan.FromMilliseconds(300), BackoffMax = TimeSpan.FromSeconds(1), BaselineRefresh = TimeSpan.FromMinutes(10),
        PollInterval = TimeSpan.FromMilliseconds(500),
    };

    public WatchRig()
    {
        Directory.CreateDirectory(Dir);
        Sandbox = HikvisionSandbox.Start(heartbeat: TimeSpan.FromSeconds(1));
        Registry = new CameraRegistry(Path.Combine(Dir, "cctv"), new PlainProtector());
        Monitor = new CctvMonitor(Registry, Path.Combine(Dir, "cctv"), e => Events.Enqueue(e), null, Fast);
    }

    public CameraEntry Add(string camId, string? password = null)
    {
        var cam = Sandbox[camId];
        return Registry.Upsert(new CameraEntry { Id = Registry.NewId(), Name = cam.Def.Name, Host = "127.0.0.1", Port = cam.Port }, password ?? cam.Password);
    }

    public void Start() => _run = Task.Run(() => Monitor.RunAsync(_cts.Token));

    public async Task<bool> Until(Func<bool> cond, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (cond()) return true; await Task.Delay(100); }
        return cond();
    }

    public async Task Online(params string[] names) =>
        Assert.True(await Until(() => names.All(n => Monitor.Status().Any(s => s.Name == n && s.Status == "online")), 15), string.Join("; ", Monitor.Status().Select(s => s.Name + "=" + s.Status + " " + s.Problem)));

    public List<CctvEvent> Of(CctvEventKind k, string? cam = null) => Events.Where(e => e.Kind == k && (cam is null || e.CameraName == cam)).ToList();

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_run is not null) try { await _run.WaitAsync(TimeSpan.FromSeconds(15)); } catch (Exception) { }
        await Sandbox.DisposeAsync();
        try { Directory.Delete(Dir, true); } catch (Exception) { }
    }
}

public sealed class CctvMonitorTests
{
    [Fact]
    public async Task A_person_at_a_smart_camera_is_ONE_alert_with_a_photo_and_the_visit_ends_when_the_picture_is_empty()
    {
        await using var r = new WatchRig();
        r.Add("cam1");
        r.Start();
        await r.Online("Main Gate");
        r.Sandbox["cam1"].Enter("person", walkMs: 800, dwellMs: 2500);
        Assert.True(await r.Until(() => r.Of(CctvEventKind.Person).Count > 0, 10), "no person alert");
        var p = r.Of(CctvEventKind.Person).Single();
        Assert.Equal("Main Gate", p.CameraName);
        Assert.Contains("camera AI (human)", p.ConfirmedBy);
        Assert.Contains("fielddetection", p.Events);
        Assert.Null(p.Snapshot);   // owner 2026-12-15: the watch keeps no picture (his NVR records)
        Assert.True(r.Monitor.Status().Single().VisitOpen);
        Assert.True(await r.Until(() => r.Of(CctvEventKind.VisitEnded).Count > 0, 15), "the visit did not end");
        var end = r.Of(CctvEventKind.VisitEnded).Single();
        Assert.Equal(p.Id, end.VisitId);
        Assert.True(end.At - p.At >= TimeSpan.FromSeconds(2.5), "the visit ended while the person was still there");
        Assert.Single(r.Of(CctvEventKind.Person));   // many events, one alert
        Assert.True(r.Sandbox["cam1"].SmartAlerts + r.Sandbox["cam1"].VmdAlerts > 2);
        // the history on disk has it
        var log = r.Monitor.Log.Read(DateTimeOffset.UtcNow.AddHours(-1));
        Assert.Contains(log, e => e.Kind == CctvEventKind.Person && e.Id == p.Id);
        Assert.Contains(log, e => e.Kind == CctvEventKind.VisitEnded && e.VisitId == p.Id);
        // nothing but the text files is on disk after a whole visit
        var files = Directory.GetFiles(Path.Combine(r.Dir, "cctv"), "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
        Assert.True(files.All(f => f is "cameras.json" or "events.jsonl"), string.Join(", ", files));
    }

    [Fact]
    public async Task A_person_at_a_basic_motion_only_camera_is_found_by_Vaanis_picture_check()
    {
        await using var r = new WatchRig();
        r.Add("cam3");
        r.Start();
        await r.Online("Back Yard");
        r.Sandbox["cam3"].Enter("person", walkMs: 1200, dwellMs: 3000);
        Assert.True(await r.Until(() => r.Of(CctvEventKind.Person).Count > 0, 12), "no person alert: " + string.Join(" | ", r.Events.Select(e => e.Kind + " " + e.Why)));
        var p = r.Of(CctvEventKind.Person).Single();
        Assert.Equal(new[] { "Vaani picture check" }, p.ConfirmedBy);
        Assert.Equal(0, r.Sandbox["cam3"].SmartAlerts);
    }

    [Fact]
    public async Task A_cat_and_a_light_change_are_checked_and_ignored()
    {
        await using var r = new WatchRig();
        r.Add("cam3");
        r.Start();
        await r.Online("Back Yard");
        r.Sandbox["cam3"].Enter("cat", walkMs: 1500, dwellMs: 1000);
        await Task.Delay(4500);
        r.Sandbox["cam3"].Enter("light");
        await Task.Delay(3500);
        Assert.Empty(r.Of(CctvEventKind.Person));
        Assert.NotEmpty(r.Of(CctvEventKind.Ignored));
        Assert.True(r.Sandbox["cam3"].VmdAlerts >= 2);
    }

    [Fact]
    public async Task A_car_at_a_smart_camera_is_not_a_person()
    {
        await using var r = new WatchRig();
        r.Add("cam2");
        r.Start();
        await r.Online("Parking");
        r.Sandbox["cam2"].Enter("car", walkMs: 1200, dwellMs: 1000);
        await Task.Delay(5000);
        Assert.Empty(r.Of(CctvEventKind.Person));
        Assert.Contains(r.Of(CctvEventKind.Ignored), e => e.CameraTarget == "vehicle");
    }

    [Fact]
    public async Task A_wrong_password_stops_that_camera_after_ONE_failed_login()
    {
        await using var r = new WatchRig();
        r.Add("cam1", password: "not-the-password");
        r.Add("cam2");
        r.Start();
        await r.Online("Parking");
        Assert.True(await r.Until(() => r.Of(CctvEventKind.AuthFailed).Count > 0, 10));
        await Task.Delay(3000);   // many backoff periods: still no second try
        Assert.Equal(1, r.Sandbox["cam1"].FailedLogins);
        Assert.Single(r.Of(CctvEventKind.AuthFailed));
        Assert.Equal("login_refused", r.Monitor.Status().Single(s => s.Name == "Main Gate").Status);
        // the person fixes the password: the changed camera is tried again (once) and comes online
        var e = r.Registry.Find("Main Gate")!;
        r.Registry.Upsert(e, r.Sandbox["cam1"].Password);
        await r.Online("Main Gate");
        Assert.Equal(1, r.Sandbox["cam1"].FailedLogins);
    }

    [Fact]
    public async Task A_camera_that_goes_away_is_reported_and_found_again()
    {
        await using var r = new WatchRig();
        r.Add("cam2");
        r.Start();
        await r.Online("Parking");
        var cam = r.Sandbox["cam2"];
        var port = cam.Port;
        await cam.StopAsync();
        Assert.True(await r.Until(() => r.Of(CctvEventKind.Offline).Count > 0, 10));
        cam.Start(port);
        Assert.True(await r.Until(() => r.Of(CctvEventKind.Online).Count > 0, 15));
        await r.Online("Parking");
    }

    [Fact]
    public async Task A_frozen_camera_is_offline_after_the_heartbeat_timeout()
    {
        await using var r = new WatchRig();
        r.Add("cam2");
        r.Start();
        await r.Online("Parking");
        r.Sandbox["cam2"].Frozen = true;
        Assert.True(await r.Until(() => r.Of(CctvEventKind.Offline).Count > 0, 10));
        Assert.Contains("heartbeat", r.Of(CctvEventKind.Offline).First().Why);
        r.Sandbox["cam2"].Frozen = false;
    }

    [Fact]
    public async Task Cameras_added_and_removed_while_watching_are_followed()
    {
        await using var r = new WatchRig();
        r.Add("cam2");
        r.Start();
        await r.Online("Parking");
        r.Add("cam1");
        await r.Online("Parking", "Main Gate");
        r.Registry.Remove(r.Registry.Find("Parking")!.Id);
        Assert.True(await r.Until(() => r.Monitor.Status().All(s => s.Name != "Parking"), 5));
        r.Monitor.Stop();
        Assert.True(await r.Until(() => !r.Monitor.Running, 10));
    }
}
