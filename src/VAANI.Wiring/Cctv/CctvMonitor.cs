// Owner 2026-12-15 (CCTV): the watch. One supervised loop per camera while watching is on:
//   connect = deviceInfo (login) + the empty-scene picture (baseline) + the event stream; the camera's heartbeats keep it "online"; no data for
//   HeartbeatTimeout = offline, reconnect with a growing pause (2 s .. 30 s). A REFUSED LOGIN stops that camera's loop at once (Hikvision locks the
//   account after 5 wrong logins): it waits until the person changes the camera (cctv_add again), never retries by itself.
//   Movement events of one moment (Settle) are judged together: the camera's own smart class (detectionTarget human / vehicle) first, plus Vaani's
//   picture check (SceneCheck) on the attached picture or a fresh snapshot. A person = camera says human, or the picture shows an upright person-size
//   shape (and the camera did not call it a vehicle). A new person while no visit is open = ONE alert (text only: the sink tells the person); more
//   events of the same visit are counted, not announced again. NO picture is written to disk: each one is looked at in memory and dropped. A visit ends when the camera is quiet for VisitQuiet AND the picture is empty again
//   (never a fixed cooldown). The empty-scene picture is refreshed while nothing happens.
//   A camera without an event stream (or with motion detection switched off) is watched by its picture every PollInterval instead (said in status).
// Everything that happened is appended to <data>\cctv\events.jsonl (person / ignored / visit end / camera offline / online / login refused).
using System.Text.Json;
using System.Text.Json.Serialization;
using VAANI.Native.Camera;

namespace VAANI.Wiring.Cctv;

public enum CctvEventKind { Person, Ignored, VisitEnded, Offline, Online, AuthFailed, Identified }

public sealed record CctvEvent
{
    public required string Id { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required CctvEventKind Kind { get; init; }
    public required string CameraId { get; init; }
    public required string CameraName { get; init; }
    public required DateTimeOffset At { get; init; }
    /// <summary>Only for events written by an older Vaani: the watch keeps no picture now (owner 2026-12-15).</summary>
    public string? Snapshot { get; init; }
    public IReadOnlyList<string> ConfirmedBy { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Events { get; init; } = Array.Empty<string>();
    public string? CameraTarget { get; init; }
    public string? Why { get; init; }
    /// <summary>VisitEnded: the Id of the Person event that opened the visit.</summary>
    public string? VisitId { get; init; }
    public int Seen { get; init; }
    /// <summary>Known people recognised by face (names), and faces seen that match nobody known.</summary>
    public IReadOnlyList<string> Known { get; init; } = Array.Empty<string>();
    public int Strangers { get; init; }
    public int Faces { get; init; }
}

public sealed class CctvMonitorOptions
{
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan VisitQuiet { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan VisitRecheck { get; init; } = TimeSpan.FromMilliseconds(1500);
    public TimeSpan HeartbeatTimeout { get; init; } = TimeSpan.FromSeconds(35);
    public TimeSpan BaselineRefresh { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan QuietBeforeBaseline { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan Tick { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan BackoffMin { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan BackoffMax { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>The events file (append-only JSON lines).</summary>
public sealed class CctvEventLog(string dir)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly object _sync = new();
    public string FilePath { get; } = Path.Combine(dir, "events.jsonl");

    /// <summary>Appends one event; false (and the reason) when it could not be written.</summary>
    public bool Append(CctvEvent e, out string? problem)
    {
        problem = null;
        try
        {
            lock (_sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, JsonSerializer.Serialize(e, Json) + "\n");
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem = ex.GetType().Name + ": " + ex.Message; return false; }
    }

    public IReadOnlyList<CctvEvent> Read(DateTimeOffset since)
    {
        if (!File.Exists(FilePath)) return Array.Empty<CctvEvent>();
        var list = new List<CctvEvent>();
        string[] lines;
        lock (_sync) lines = File.ReadAllLines(FilePath);
        foreach (var l in lines)
        {
            if (string.IsNullOrWhiteSpace(l)) continue;
            try { if (JsonSerializer.Deserialize<CctvEvent>(l, Json) is { } e && e.At >= since) list.Add(e); }
            catch (JsonException) { /* a half-written last line after a crash: skipped, the rest stays readable */ }
        }
        return list;
    }
}

/// <summary>What the watch knows about one camera now.</summary>
public sealed record CameraLiveStatus(string CameraId, string Name, string Status, string? Problem, string? Model, bool PictureOnly, bool VisitOpen, DateTimeOffset? LastData);

public sealed class CctvMonitor
{
    private readonly CameraRegistry _registry;
    private readonly CctvEventLog _log;
    private readonly Action<CctvEvent> _sink;
    private readonly TimeProvider _time;
    private readonly CctvMonitorOptions _o;
    private readonly Func<CameraEntry, IsapiClient> _clientFor;
    private readonly object _sync = new();
    private readonly Dictionary<string, Cam> _cams = new();
    private CancellationTokenSource? _run;

    public CctvMonitor(CameraRegistry registry, string dir, Action<CctvEvent> sink, TimeProvider? time = null, CctvMonitorOptions? options = null,
        Func<CameraEntry, IsapiClient>? clientFor = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _log = new CctvEventLog(dir);
        _sink = sink ?? (_ => { });
        _time = time ?? TimeProvider.System;
        _o = options ?? new CctvMonitorOptions();
        _clientFor = clientFor ?? (c => registry.ClientFor(c));
    }

    public CctvEventLog Log => _log;

    /// <summary>Vaani's person detector + face identification (null or without models = camera events + the picture-change check only).</summary>
    public CctvVision? Vision { get; init; }

    private async Task<Sight?> LookAsync(byte[] jpg, CancellationToken ct)
    {
        if (Vision is null) return null;
        try { return await Vision.LookAsync(jpg, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is InvalidDataException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            VAANI.Diagnostics.VaaniLog.Warn("cctv.vision_failed", new { error = ex.GetType().Name });
            return null;
        }
    }
    public bool Running { get { lock (_sync) return _run is not null; } }
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>Stops a running watch (its RunAsync returns). False when none ran.</summary>
    public bool Stop()
    {
        CancellationTokenSource? r;
        lock (_sync) r = _run;
        if (r is null) return false;
        try { r.Cancel(); } catch (ObjectDisposedException) { }
        return true;
    }

    public IReadOnlyList<CameraLiveStatus> Status()
    {
        lock (_sync) return _cams.Values.Select(c => c.View()).ToList();
    }

    /// <summary>The last empty-scene picture grid of a camera the watch holds (null = none yet).</summary>
    public LumaGrid? BaselineOf(string cameraId)
    {
        lock (_sync) return _cams.TryGetValue(cameraId, out var c) ? c.Baseline : null;
    }

    /// <summary>Watches every camera of the registry until <paramref name="ct"/> or <see cref="Stop"/>; follows cameras added / removed / changed meanwhile.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_sync)
        {
            if (_run is not null) { run.Dispose(); throw new InvalidOperationException("the CCTV watch is already running"); }
            _run = run;
        }
        StartedAt = _time.GetUtcNow();
        var changed = new SemaphoreSlim(0);
        void OnChanged() { try { changed.Release(); } catch (ObjectDisposedException) { } }
        _registry.Changed += OnChanged;
        try
        {
            while (!run.IsCancellationRequested)
            {
                Reconcile(run.Token);
                try { await changed.WaitAsync(run.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            _registry.Changed -= OnChanged;
            List<Cam> all;
            lock (_sync) { all = _cams.Values.ToList(); _cams.Clear(); _run = null; }
            foreach (var c in all) c.Cancel();
            try { await Task.WhenAll(all.Select(c => c.Loop ?? Task.CompletedTask)).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
            catch (Exception) { /* a camera loop that does not end in 10 s is left to its cancelled token */ }
            foreach (var c in all) c.Client.Dispose();
            run.Dispose();
            changed.Dispose();
        }
    }

    private void Reconcile(CancellationToken runToken)
    {
        var want = _registry.All.ToDictionary(c => c.Id);
        var stop = new List<Cam>();
        var start = new List<Cam>();
        lock (_sync)
        {
            foreach (var (id, cam) in _cams.ToList())
                if (!want.TryGetValue(id, out var e) || e != cam.Entry) { stop.Add(cam); _cams.Remove(id); }
            foreach (var (id, e) in want)
                if (!_cams.ContainsKey(id))
                {
                    var c = new Cam(e, _clientFor(e), CancellationTokenSource.CreateLinkedTokenSource(runToken));
                    _cams[id] = c;
                    start.Add(c);
                }
        }
        foreach (var c in stop) { c.Cancel(); _ = c.Loop?.ContinueWith(_ => c.Client.Dispose(), TaskScheduler.Default); }
        foreach (var c in start)
        {
            c.Loop = Task.Run(() => CameraLoopAsync(c, c.Token));
            c.Ticker = Task.Run(() => TickLoopAsync(c, c.Token));
        }
    }

    // ---------------------------------------------------------------- one camera

    private sealed class Cam(CameraEntry entry, IsapiClient client, CancellationTokenSource cts)
    {
        public readonly CameraEntry Entry = entry;
        public readonly IsapiClient Client = client;
        public CancellationToken Token => cts.Token;
        public Task? Loop, Ticker;
        public string Status = "connecting";
        public string? Problem;
        public IsapiDeviceInfo? Info;
        public LumaGrid? Baseline;
        public DateTimeOffset BaselineAt, LastData, LastEventAt;
        public bool PictureOnly;
        public bool Checking;
        public bool EverOnline;
        public Batch? Pending;
        public Visit? Open;
        public void Cancel() { try { cts.Cancel(); } catch (ObjectDisposedException) { } }
        public CameraLiveStatus View() => new(Entry.Id, Entry.Name, Status, Problem, Info?.Model ?? Entry.Model, PictureOnly, Open is not null, LastData == default ? null : LastData);
    }

    private sealed class Batch(DateTimeOffset t0)
    {
        public readonly DateTimeOffset T0 = t0;
        public readonly List<string> Events = new();
        public string? Target;
        public byte[]? Picture;
    }

    private sealed class Visit(string id, DateTimeOffset at)
    {
        public readonly string Id = id;
        public readonly DateTimeOffset At = at;
        public int Seen = 1;
        public readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase);
        public DateTimeOffset LastCheck = at;
    }

    private async Task CameraLoopAsync(Cam c, CancellationToken ct)
    {
        var backoff = _o.BackoffMin;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var info = await c.Client.DeviceInfoAsync(ct).ConfigureAwait(false);
                var baseline = await GridOf(await c.Client.SnapshotAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                var motion = await c.Client.MotionDetectionAsync(ct).ConfigureAwait(false);
                IsapiStream? stream = null;
                try { stream = await c.Client.AlertStreamAsync(ct).ConfigureAwait(false); }
                catch (IsapiException ex) when (ex.Kind == IsapiErrorKind.NotSupported) { stream = null; }
                lock (c)
                {
                    c.Info = info;
                    c.Baseline = baseline;
                    c.BaselineAt = _time.GetUtcNow();
                    c.LastData = _time.GetUtcNow();
                    c.PictureOnly = stream is null || motion == false;
                }
                SetStatus(c, "online", stream is null ? "this camera sends no event stream: I check its picture every " + _o.PollInterval.TotalSeconds.ToString("0.#") + " s"
                    : motion == false ? "motion detection is off on the camera: I also check its picture every " + _o.PollInterval.TotalSeconds.ToString("0.#") + " s" : null);
                backoff = _o.BackoffMin;
                if (stream is null)
                {
                    await PollLoopAsync(c, ct).ConfigureAwait(false);   // returns on a camera problem (status set there), then the pause below
                    if (ct.IsCancellationRequested) break;
                }
                else
                {
                    using (stream)
                    using (var pollStop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        var poll = motion == false ? Task.Run(() => PollLoopAsync(c, pollStop.Token), CancellationToken.None) : Task.CompletedTask;
                        var why = await ReadStreamAsync(c, stream, ct).ConfigureAwait(false);
                        pollStop.Cancel();
                        try { await poll.ConfigureAwait(false); } catch (Exception) { }
                        if (ct.IsCancellationRequested) break;
                        SetStatus(c, "offline", why);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (IsapiException ex) when (ex.Kind == IsapiErrorKind.Auth)
            {
                // one refused login is the last one: this camera waits for the person (a changed entry restarts it)
                SetStatus(c, "login_refused", ex.Message);
                return;
            }
            catch (IsapiException ex) when (ex.Kind == IsapiErrorKind.NotLocal) { SetStatus(c, "refused", ex.Message); return; }
            catch (Exception ex) when (ex is IsapiException or IOException or HttpRequestException or InvalidDataException or OperationCanceledException)
            {
                SetStatus(c, "offline", ex is OperationCanceledException ? "no answer from the camera" : ex.Message);
            }
            try { await Task.Delay(backoff, _time, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            backoff = TimeSpan.FromTicks(Math.Min(_o.BackoffMax.Ticks, backoff.Ticks * 2));
        }
    }

    /// <summary>Reads the event stream until it ends (returns why) or the camera is silent for HeartbeatTimeout.</summary>
    private async Task<string> ReadStreamAsync(Cam c, IsapiStream stream, CancellationToken ct)
    {
        var parser = new AlertStreamParser(stream.Boundary);
        var buf = new byte[64 * 1024];
        while (!ct.IsCancellationRequested)
        {
            int n;
            using (var watch = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                watch.CancelAfter(_o.HeartbeatTimeout);
                try { n = await stream.Body.ReadAsync(buf, watch.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return $"no heartbeat from the camera for {_o.HeartbeatTimeout.TotalSeconds:0} s"; }
                catch (IOException) { return "the event stream broke"; }
                catch (HttpRequestException) { return "the event stream broke"; }
            }
            if (n == 0) return "the camera closed the event stream";
            lock (c) c.LastData = _time.GetUtcNow();
            foreach (var a in parser.Feed(buf.AsSpan(0, n))) OnAlert(c, a);
        }
        return "stopped";
    }

    private void OnAlert(Cam c, CameraAlert a)
    {
        if (a.Heartbeat || !a.IsMovement) return;
        Batch? startJudge = null;
        lock (c)
        {
            c.LastEventAt = _time.GetUtcNow();
            if (c.Pending is null) { c.Pending = new Batch(_time.GetUtcNow()); startJudge = c.Pending; }
            var q = c.Pending;
            q.Events.Add(a.EventType);
            if (a.Target is { } t) q.Target = q.Target == "human" ? "human" : t;
            if (a.Picture is { Length: > 0 } pic) q.Picture = pic;
        }
        if (startJudge is not null)
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(_o.Settle, _time, c.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                lock (c) c.Pending = null;
                await JudgeAsync(c, startJudge, c.Token).ConfigureAwait(false);
            });
    }

    private async Task PollLoopAsync(Cam c, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(_o.PollInterval, _time, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            try
            {
                var jpg = await c.Client.SnapshotAsync(ct).ConfigureAwait(false);
                lock (c) c.LastData = _time.GetUtcNow();
                LumaGrid? baseline;
                lock (c) baseline = c.Baseline;
                var v = SceneCheck.Analyze(baseline, await GridOf(jpg, ct).ConfigureAwait(false));
                if (!v.Person) continue;
                var b = new Batch(_time.GetUtcNow()) { Picture = jpg };
                b.Events.Add("picture");
                lock (c) c.LastEventAt = _time.GetUtcNow();
                await JudgeAsync(c, b, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (IsapiException ex) when (ex.Kind == IsapiErrorKind.Auth) { SetStatus(c, "login_refused", ex.Message); c.Cancel(); return; }
            catch (Exception ex) when (ex is IsapiException or IOException or InvalidDataException or HttpRequestException) { SetStatus(c, "offline", ex.Message); return; }
        }
    }

    private async Task JudgeAsync(Cam c, Batch q, CancellationToken ct)
    {
        byte[]? pic = q.Picture;
        SceneVerdict scene;
        LumaGrid? baseline;
        lock (c) baseline = c.Baseline;
        try
        {
            pic ??= await c.Client.SnapshotAsync(ct).ConfigureAwait(false);
            scene = SceneCheck.Analyze(baseline, await GridOf(pic, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is IsapiException or IOException or InvalidDataException or HttpRequestException or OperationCanceledException)
        {
            scene = new SceneVerdict(false, "no picture: " + ex.Message, 1, 0, null, Array.Empty<SceneShape>());
        }
        var cameraHuman = q.Target == "human";
        var cameraOther = q.Target is not null && q.Target != "human";
        Sight? sight = null;
        if (pic is not null) { try { sight = await LookAsync(pic, ct).ConfigureAwait(false); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; } }
        // with the person detector, it decides (with the camera's own AI); without it, the picture-change check does
        var person = sight is not null ? cameraHuman || sight.AnyPerson
            : cameraHuman || (!cameraOther && scene.Person) || (cameraOther && scene.Person && q.Target != "vehicle");
        var events = q.Events.Distinct().ToList();
        var now = _time.GetUtcNow();
        if (!person)
        {
            Record(new CctvEvent
            {
                Id = NewId("ig"), Kind = CctvEventKind.Ignored, CameraId = c.Entry.Id, CameraName = c.Entry.Name, At = q.T0, Events = events, CameraTarget = q.Target,
                Why = (cameraOther ? $"the camera classified it as {q.Target}; " : "") + (sight is not null ? "person detector: nobody" : "picture check: " + scene.Reason),
            });
            return;
        }
        Visit visit;
        lock (c)
        {
            if (c.Open is { } open)
            {
                // the same visit: one alert, not one per event; a known face seen later in the visit is told once
                open.Seen++;
                var newNames = sight?.Known.Where(n => open.Known.Add(n)).ToList();
                if (newNames is { Count: > 0 })
                    _ = Task.Run(() => Record(new CctvEvent
                    {
                        Id = NewId("id"), Kind = CctvEventKind.Identified, CameraId = c.Entry.Id, CameraName = c.Entry.Name, At = _time.GetUtcNow(), VisitId = open.Id,
                        Known = newNames, Faces = sight!.Faces, Strangers = sight.Strangers,
                    }));
                return;
            }
            visit = c.Open = new Visit(NewId("v"), q.T0);
            if (sight is not null) foreach (var n in sight.Known) visit.Known.Add(n);
        }
        // owner 2026-12-15: NO picture is kept by the watch (his NVR records): the picture was looked at in memory only; the event keeps text
        var confirmed = new List<string>();
        if (cameraHuman) confirmed.Add("camera AI (human)");
        if (sight is { AnyPerson: true }) confirmed.Add("Vaani person detector");
        else if (sight is null && scene.Person) confirmed.Add("Vaani picture check");
        Record(new CctvEvent
        {
            Id = visit.Id, Kind = CctvEventKind.Person, CameraId = c.Entry.Id, CameraName = c.Entry.Name, At = visit.At, ConfirmedBy = confirmed,
            Events = events, CameraTarget = q.Target, Why = pic is null ? "no picture of the moment" : sight is not null ? $"person detector: {sight.Persons} person(s), {sight.Faces} face(s), {sight.Milliseconds:0} ms" : scene.Reason,
            Known = sight?.Known ?? Array.Empty<string>(), Strangers = sight?.Strangers ?? 0, Faces = sight?.Faces ?? 0,
        });
    }

    private async Task TickLoopAsync(Cam c, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(_o.Tick, _time, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            var now = _time.GetUtcNow();
            Visit? open;
            bool check = false, refresh = false;
            lock (c)
            {
                open = c.Open;
                if (c.Checking || c.Status != "online") continue;
                if (open is not null && now - c.LastEventAt >= _o.VisitQuiet && now - open.LastCheck >= _o.VisitRecheck) { check = true; c.Checking = true; }
                else if (open is null && c.Pending is null && now - c.LastEventAt >= _o.QuietBeforeBaseline && now - c.BaselineAt >= _o.BaselineRefresh) { refresh = true; c.Checking = true; }
            }
            if (!check && !refresh) continue;
            try
            {
                var jpgNow = await c.Client.SnapshotAsync(ct).ConfigureAwait(false);
                var grid = await GridOf(jpgNow, ct).ConfigureAwait(false);
                LumaGrid? b;
                lock (c) b = c.Baseline;
                var v = SceneCheck.Analyze(b, grid);
                var someone = check && await LookAsync(jpgNow, ct).ConfigureAwait(false) is { } sNow ? sNow.AnyPerson : v.Person;
                if (check)
                {
                    if (someone) { lock (c) open!.LastCheck = _time.GetUtcNow(); }
                    else
                    {
                        lock (c) c.Open = null;
                        Record(new CctvEvent
                        {
                            Id = NewId("ve"), Kind = CctvEventKind.VisitEnded, CameraId = c.Entry.Id, CameraName = c.Entry.Name, At = _time.GetUtcNow(), VisitId = open!.Id,
                            Seen = open.Seen, Why = "the camera is quiet and the picture is empty again",
                        });
                    }
                }
                else
                {
                    lock (c)
                    {
                        if (!v.Person) c.Baseline = grid;
                        c.BaselineAt = _time.GetUtcNow();
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IsapiException or IOException or InvalidDataException or HttpRequestException or OperationCanceledException)
            {
                // a visit stays open while its end cannot be seen; tried again at the next tick
                if (ex is IsapiException { Kind: IsapiErrorKind.Auth }) { SetStatus(c, "login_refused", ex.Message); c.Cancel(); return; }
            }
            finally { lock (c) c.Checking = false; }
        }
    }

    private void SetStatus(Cam c, string status, string? problem)
    {
        string prev;
        bool wasOnline;
        lock (c)
        {
            prev = c.Status;
            wasOnline = c.EverOnline;
            c.Status = status;
            c.Problem = problem;
            if (status == "online") c.EverOnline = true;
        }
        if (prev == status) return;
        CctvEventKind? kind = status switch
        {
            "online" when prev is "offline" or "login_refused" => CctvEventKind.Online,
            "offline" when prev == "online" || (prev == "connecting" && !wasOnline) => CctvEventKind.Offline,
            "login_refused" => CctvEventKind.AuthFailed,
            _ => null,
        };
        if (kind is { } k) Record(new CctvEvent { Id = NewId("c"), Kind = k, CameraId = c.Entry.Id, CameraName = c.Entry.Name, At = _time.GetUtcNow(), Why = problem });
    }

    private void Record(CctvEvent e)
    {
        if (!_log.Append(e, out var problem))
            VAANI.Diagnostics.VaaniLog.Warn("cctv.event_not_saved", new { kind = e.Kind.ToString(), error = problem });
        try { _sink(e); } catch (Exception) { /* telling the person never breaks the watch */ }
    }

    private static async Task<LumaGrid> GridOf(byte[] jpeg, CancellationToken ct) => await ImageCodec.LumaGridAsync(jpeg, 8, ct).ConfigureAwait(false);

    private static string NewId(string p) => p + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4];

    internal static string Safe(string name)
    {
        var s = new string(name.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
        return s.Length == 0 ? "camera" : s.Length > 40 ? s[..40] : s;
    }
}
