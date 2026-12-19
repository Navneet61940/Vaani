// voicemic as Vaani's optional speech-to-text engine (stt.engine = voicemic): keywords, the wire protocol, loopback only, the
// client against a FAKE sidecar (real loopback WebSocket in the test), the sidecar process manager against a FAKE launcher (ready / timeout /
// exit before ready / crash -> one restart -> typed fault / kill on dispose), the real job-object launcher (no orphan), the confidence policy,
// engine selection and "no text in logs". No model, no Python, no microphone, no network beyond 127.0.0.1.
using System.Diagnostics;
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Diagnostics;
using VAANI.Native.Mic;
using VAANI.Native.Stt;
using VAANI.Native.Stt.VoiceMic;
using VAANI.Native.Tts;
using VAANI.Security;
using VAANI.Tests.Diagnostics;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Native.Stt.VoiceMic;

public class VoiceMicKeywordTests
{
    [Fact]
    public void The_fixed_keywords_are_exactly_the_wake_phrases_of_Vaani()
    {
        Assert.Equal(new[] { "Vaani", "वाणी", "Hi Vaani", "wake up Vaani" }, VoiceMicKeywords.All);
    }

    [Theory]
    [InlineData("")] [InlineData("  ")] [InlineData("a,b")]
    public void An_empty_keyword_or_one_with_a_comma_is_refused_by_the_sidecar_options(string bad)
    {
        var o = new VoiceMicSidecarOptions("py", "s.py", "m.cact") { Keywords = new[] { "Vaani", bad } };
        Assert.Throws<ArgumentException>(() => o.BuildArguments());
        Assert.Throws<ArgumentException>(() => new VoiceMicSidecar(o, new FakeLauncher()));
    }

    [Fact]
    public void The_sidecar_script_binds_loopback_only()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "voicemic-sidecar", "server.py"));
        Assert.Contains("LOOPBACK_HOSTS = (\"127.0.0.1\", \"::1\", \"localhost\")", script);
        Assert.Contains("HF_HUB_OFFLINE", script);
    }

    [Fact]
    public void Default_arguments_carry_loopback_port_zero_the_keywords_and_the_parent_pid()
    {
        var a = new VoiceMicSidecarOptions(@"C:\py\python.exe", @"C:\k\server.py", @"C:\m\shruti.cact") { ParentPid = 4242 }.BuildArguments();
        Assert.Equal("-I", a[0]);
        Assert.Equal("127.0.0.1", a[a.ToList().IndexOf("--host") + 1]);
        Assert.Equal("0", a[a.ToList().IndexOf("--port") + 1]);
        Assert.Equal("Vaani,वाणी,Hi Vaani,wake up Vaani", a[a.ToList().IndexOf("--keywords") + 1]);
        Assert.Equal("4242", a[a.ToList().IndexOf("--parent-pid") + 1]);
        Assert.Equal(@"C:\m\shruti.cact", a[a.ToList().IndexOf("--model") + 1]);
        Assert.Equal("0", VoiceMicSidecarOptions.ChildEnvironment["CACTUS_TELEMETRY"]);
        Assert.Equal("1", VoiceMicSidecarOptions.ChildEnvironment["HF_HUB_OFFLINE"]);
    }
}

public class VoiceMicProtocolTests
{
    [Fact]
    public void Partial_final_and_stopped_events_parse()
    {
        var p = VoiceMicProtocol.Parse("{\"type\":\"partial\",\"committed\":\"hi\",\"pending\":\"kun\",\"language\":\"hi\",\"pass_ms\":41.5,\"lag_ms\":120,\"audio_seconds\":1.0}")!;
        Assert.Equal("partial", p.Type); Assert.Equal("hi kun", p.PartialText); Assert.Equal(41.5, p.PassMs); Assert.Equal(120, p.LagMs); Assert.Equal("hi", p.Language);
        var f = VoiceMicProtocol.Parse("{\"type\":\"final\",\"text\":\"Hi Vaani.\",\"raw_text\":\"hi vaani\",\"language\":null,\"start\":0,\"end\":1.2,\"reason\":\"silence\"}")!;
        Assert.Equal("Hi Vaani.", f.Text); Assert.Equal("silence", f.Reason); Assert.Null(f.Language);
        var s = VoiceMicProtocol.Parse("{\"type\":\"stopped\",\"stats\":{\"realtime_factor\":9.5,\"engine_passes\":3}}")!;
        Assert.Equal(9.5, s.Stats!.RealtimeFactor); Assert.Equal(3, s.Stats.EnginePasses);
        Assert.Null(VoiceMicProtocol.Parse("not json")); Assert.Null(VoiceMicProtocol.Parse("{\"no\":1}")); Assert.Null(VoiceMicProtocol.Parse("[1]"));
    }

    [Theory]
    [InlineData("127.0.0.1", true)] [InlineData("127.0.0.2", true)] [InlineData("::1", true)] [InlineData("[::1]", true)]
    [InlineData("localhost", false)] [InlineData("10.0.0.5", false)] [InlineData("192.168.1.7", false)] [InlineData("0.0.0.0", false)] [InlineData("example.com", false)] [InlineData("", false)]
    public void Only_loopback_addresses_are_accepted(string host, bool ok)
    {
        Assert.Equal(ok, VoiceMicProtocol.IsLoopbackHost(host));
        if (ok) Assert.StartsWith("ws://", VoiceMicProtocol.VoiceUri(host.Trim('[', ']'), 5000, null).ToString());
        else Assert.Equal(VoiceMicFaultKind.NotLoopback, Assert.Throws<VoiceMicException>(() => VoiceMicProtocol.VoiceUri(host, 5000, null)).Kind);
    }

    [Fact]
    public async Task The_client_refuses_to_connect_anywhere_but_loopback()
    {
        foreach (var u in new[] { "ws://192.168.1.5:9000/voice", "ws://example.com/voice", "wss://127.0.0.1:9000/voice", "ws://localhost:9000/voice" })
        {
            var e = await Assert.ThrowsAsync<VoiceMicException>(() => VoiceMicSession.ConnectAsync(new Uri(u), TimeSpan.FromSeconds(2), CancellationToken.None));
            Assert.Equal(VoiceMicFaultKind.NotLoopback, e.Kind);
        }
    }

    [Theory]
    [InlineData("en", "en")] [InlineData("hi", "hi")] [InlineData("hinglish", "hi")] [InlineData("auto", "hi")] [InlineData("", "hi")] [InlineData(null, "hi")]   // owner 2026-12-13: never null (no auto-detect); no / auto tag = Hinglish = hi
    public void Language_tags_map_to_the_sidecar(string? tag, string? expected) => Assert.Equal(expected, VoiceMicProtocol.MapLanguage(tag));
}

/// <summary>Builds a transcriber whose sidecar is started by a fake launcher that points at a fake WebSocket sidecar.</summary>
internal sealed class VoiceMicRig : IAsyncDisposable
{
    public readonly FakeVoiceMicServer Server = new();
    public readonly FakeLauncher Launcher = new();
    public readonly Dictionary<string, string?> Settings = new() { ["stt.voicemic.python"] = @"C:\fake\python.exe", ["stt.voicemic.model"] = @"C:\fake\shruti.cact", ["stt.voicemic.script"] = @"C:\fake\server.py" };
    public readonly VoiceMicTranscriber Transcriber;
    public TimeSpan ReadyTimeout = TimeSpan.FromSeconds(10);

    public VoiceMicRig()
    {
        Launcher.Port = Server.Port;
        Transcriber = new VoiceMicTranscriber(k => Settings.TryGetValue(k, out var v) ? v : null,
            o => new VoiceMicSidecar(o with { ReadyTimeout = ReadyTimeout }, Launcher, _ => true),
            fileExists: _ => true, pythonCandidates: () => Array.Empty<string>(), defaultModel: @"C:\fake\shruti.cact", defaultScript: () => @"C:\fake\server.py",
            fileLength: _ => 29_546_527)
        { FinishTimeout = TimeSpan.FromSeconds(3), ConnectTimeout = TimeSpan.FromSeconds(3) };
    }

    public static short[] Tone(int samples, short amp = 6000) => Enumerable.Range(0, samples).Select(i => (short)(i % 40 < 20 ? amp : -amp)).ToArray();

    public async ValueTask DisposeAsync() { Transcriber.Dispose(); await Server.DisposeAsync(); }
}

public class VoiceMicClientTests
{
    [Fact]
    public async Task Partials_arrive_while_audio_streams_and_the_final_text_after_finish()
    {
        await using var rig = new VoiceMicRig();
        using var u = rig.Transcriber.BeginUtterance("auto");
        var partials = new List<string>(); var order = new List<string>();
        u.Partial += t => { lock (partials) { partials.Add(t); order.Add("partial"); } };
        for (var i = 0; i < 30; i++) u.Feed(VoiceMicRig.Tone(512));   // 15,360 samples = 30,720 bytes -> partials at 16,000 and 32,000? (one)
        for (var i = 0; i < 10; i++) u.Feed(VoiceMicRig.Tone(512));
        Assert.True(await Until(() => { lock (partials) return partials.Count >= 2; }));
        var r = await u.FinishAsync(CancellationToken.None);
        lock (partials) order.Add("final");
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("Hi Vaani open notepad", r.Transcript);
        Assert.Equal(VoiceMicTranscriber.FixedConfidence, r.Confidence);
        Assert.StartsWith("voicemic:shruti.cact;lang=hi;detected=hi", r.Engine);   // an "auto" tag is Hinglish (hi) now, never auto-detect
        Assert.Equal(new[] { "partial 1", "partial 2" }, partials.Take(2));
        Assert.Equal("final", order.Last());
        Assert.Equal(40 * 512 * 2, rig.Server.BinaryBytes);   // every queued block reached the sidecar, in order, before "stop"
        Assert.Equal("txt:stop", rig.Server.Received.Last());
        var m = u.Metrics!;
        Assert.Equal(40 * 512 / 16000.0, m.AudioSeconds, 3);
        Assert.Equal(2, m.Partials); Assert.Equal(2, m.Finals); Assert.Equal("hi", m.Language);
        Assert.Equal(41.5, m.MeanPassMs); Assert.Equal(42, m.MaxPassMs); Assert.Equal(102, m.LastLagMs); Assert.Equal(12.5, m.EngineRealtimeFactor);
        Assert.NotNull(m.FirstPartialMs); Assert.NotNull(m.FinalMs);
        Assert.Contains("/voice?rate=16000", rig.Server.Paths.Single());
    }

    [Fact]
    public async Task Pause_and_resume_reach_the_sidecar_in_order_with_the_audio()
    {
        await using var rig = new VoiceMicRig();
        rig.Server.PartialText = null;
        using var u = rig.Transcriber.BeginUtterance("hinglish");
        u.Feed(VoiceMicRig.Tone(512)); u.Pause(); u.Feed(VoiceMicRig.Tone(512)); u.Resume(); u.Feed(VoiceMicRig.Tone(512));
        await u.FinishAsync(CancellationToken.None);
        Assert.Equal(new[] { "bin:1024", "txt:pause", "bin:1024", "txt:resume", "bin:1024", "txt:stop" }, rig.Server.Received.ToArray());
        Assert.Contains("language=hi", rig.Server.Paths.Single());   // Hinglish is decoded as Hindi
    }

    [Fact]
    public async Task Nothing_heard_is_the_no_speech_result_not_a_failure_of_the_engine()
    {
        await using var rig = new VoiceMicRig();
        rig.Server.Finals.Clear();
        using var u = rig.Transcriber.BeginUtterance("auto");
        u.Feed(VoiceMicRig.Tone(512, 10));
        var r = await u.FinishAsync(CancellationToken.None);
        Assert.False(r.Succeeded);
        Assert.Equal(WhisperNetTranscriber.NoSpeechError, r.Error);
    }

    [Fact]
    public async Task A_whole_wav_goes_through_one_session()
    {
        await using var rig = new VoiceMicRig();
        var wav = PcmWavData.Build(VoiceMicRig.Tone(16000), 16000);
        var r = await rig.Transcriber.TranscribeWavAsync(wav, "en", "auto", CancellationToken.None);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("Hi Vaani open notepad", r.Transcript);
        Assert.Equal(32000, rig.Server.BinaryBytes);
        Assert.Contains("language=en", rig.Server.Paths.Single());
        Assert.NotNull(rig.Transcriber.LastMetrics);
    }

    [Fact]
    public async Task A_sidecar_that_never_finishes_gives_a_typed_failure_in_time()
    {
        await using var rig = new VoiceMicRig();
        rig.Server.HangOnStop = true;
        using var u = rig.Transcriber.BeginUtterance("auto");
        u.Feed(VoiceMicRig.Tone(512));
        var sw = Stopwatch.StartNew();
        var r = await u.FinishAsync(CancellationToken.None);
        Assert.False(r.Succeeded);
        Assert.Contains("did not finish within", r.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Cancelling_the_finish_throws_and_drops_the_connection()
    {
        await using var rig = new VoiceMicRig();
        rig.Server.HangOnStop = true;
        using var u = rig.Transcriber.BeginUtterance("auto");
        u.Feed(VoiceMicRig.Tone(512));
        using var cts = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => u.FinishAsync(cts.Token));
    }

    [Fact]
    public async Task Missing_files_are_typed_failures_and_nothing_is_started()
    {
        await using var rig = new VoiceMicRig();
        var t = new VoiceMicTranscriber(k => k == "stt.voicemic.python" ? @"C:\nowhere\python.exe" : null, o => new VoiceMicSidecar(o, rig.Launcher, _ => false),
            fileExists: p => p.EndsWith("server.py", StringComparison.Ordinal), pythonCandidates: () => Array.Empty<string>(), defaultModel: @"C:\nowhere\shruti.cact",
            defaultScript: () => @"C:\k\server.py");
        Assert.Equal(VoiceMicProbeKind.PythonMissing, t.Probe().Kind);
        var r = await t.TranscribeWavAsync(PcmWavData.Build(VoiceMicRig.Tone(8000), 16000), "auto", "auto", CancellationToken.None);
        Assert.False(r.Succeeded);
        Assert.Contains("python.exe was not found", r.Error);
        Assert.Empty(rig.Launcher.Started);
        var noModel = new VoiceMicTranscriber(_ => null, null, fileExists: p => !p.EndsWith(".cact", StringComparison.Ordinal), pythonCandidates: () => new[] { @"C:\py.exe" },
            defaultModel: @"C:\x\shruti.cact", defaultScript: () => @"C:\k\server.py");
        Assert.Equal(VoiceMicProbeKind.ModelMissing, noModel.Probe().Kind);
        Assert.Contains("voicemic download", noModel.Probe().Reason);
        var tiny = new VoiceMicTranscriber(_ => null, null, fileExists: _ => true, pythonCandidates: () => new[] { @"C:\py.exe" }, defaultModel: @"C:\x\shruti.cact",
            defaultScript: () => @"C:\k\server.py", fileLength: _ => 1000);
        Assert.Equal(VoiceMicProbeKind.ModelInvalid, tiny.Probe().Kind);
    }

    [Fact]
    public async Task A_second_speaker_on_the_same_sidecar_gets_busy()
    {
        await using var server = new FakeVoiceMicServer { HangOnStop = true };
        var uri = VoiceMicProtocol.VoiceUri("127.0.0.1", server.Port, null);
        await using var first = await VoiceMicSession.ConnectAsync(uri, TimeSpan.FromSeconds(3), CancellationToken.None);
        var e = await Assert.ThrowsAsync<VoiceMicException>(() => VoiceMicSession.ConnectAsync(uri, TimeSpan.FromSeconds(3), CancellationToken.None));
        Assert.Equal(VoiceMicFaultKind.Busy, e.Kind);
    }

    [Fact]
    public async Task No_recognised_text_reaches_any_log_line()
    {
        var log = new RecordingLog();
        await using var rig = new VoiceMicRig();
        rig.Server.Finals = new List<string> { "SECRETWORDS pay rent" };
        rig.Server.PartialText = n => "SECRETPARTIAL " + n;
        using (VaaniLog.Capture(log))
        {
            using var u = rig.Transcriber.BeginUtterance("auto");
            for (var i = 0; i < 40; i++) u.Feed(VoiceMicRig.Tone(512));
            var r = await u.FinishAsync(CancellationToken.None);
            Assert.Equal("SECRETWORDS pay rent", r.Transcript);
        }
        Assert.Contains(log.Entries, e => e.Event == "stt.sidecar");
        foreach (var e in log.Entries)
        {
            var j = e.Fields?.ToJsonString() ?? "";
            Assert.DoesNotContain("SECRET", j);
        }
    }

    internal static async Task<bool> Until(Func<bool> cond, int ms = 5000)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end) { if (cond()) return true; await Task.Delay(10); }
        return cond();
    }
}

public class VoiceMicSidecarTests
{
    private static VoiceMicSidecarOptions Opts(TimeSpan? ready = null) =>
        new(@"C:\fake\python.exe", @"C:\fake\server.py", @"C:\fake\shruti.cact") { ReadyTimeout = ready ?? TimeSpan.FromSeconds(10), ParentPid = 1234 };

    [Fact]
    public async Task Ready_line_gives_the_loopback_endpoint_and_the_load_time()
    {
        var l = new FakeLauncher { Port = 45678 };
        using var s = new VoiceMicSidecar(Opts(), l, _ => true);
        var ep = await s.EnsureReadyAsync();
        Assert.Equal("127.0.0.1", ep.Host); Assert.Equal(45678, ep.Port); Assert.Equal(99, ep.LoadMs);
        Assert.Equal(VoiceMicSidecarState.Ready, s.State);
        Assert.Same(ep, await s.EnsureReadyAsync());   // started once, on demand
        Assert.Single(l.Started);
        Assert.Equal(@"C:\fake\python.exe", l.LastFile);
        Assert.Equal(150L * 1024 * 1024, s.WorkingSetBytes);
    }

    [Fact]
    public async Task Never_ready_is_a_typed_timeout_and_the_child_is_stopped()
    {
        var l = new FakeLauncher { OnStart = _ => { } };
        using var s = new VoiceMicSidecar(Opts(TimeSpan.FromMilliseconds(300)), l, _ => true);
        var e = await Assert.ThrowsAsync<VoiceMicException>(() => s.EnsureReadyAsync());
        Assert.Equal(VoiceMicFaultKind.ReadyTimeout, e.Kind);
        Assert.Equal(1, l.Started[0].Kills);
        Assert.Equal(VoiceMicSidecarState.Faulted, s.State);
        // sticky: the next call does not wait again, it reports the fault at once (until ResetFault)
        Assert.Equal(VoiceMicFaultKind.ReadyTimeout, (await Assert.ThrowsAsync<VoiceMicException>(() => s.EnsureReadyAsync())).Kind);
        Assert.Single(l.Started);
        s.ResetFault();
        l.OnStart = null; l.Port = 4000;
        Assert.Equal(4000, (await s.EnsureReadyAsync()).Port);
    }

    [Fact]
    public async Task Exit_before_ready_reports_the_sidecars_own_reason()
    {
        var l = new FakeLauncher { OnStart = p => { p.SayFatal("model file not found: x"); p.Crash(3); } };
        using var s = new VoiceMicSidecar(Opts(), l, _ => true);
        var e = await Assert.ThrowsAsync<VoiceMicException>(() => s.EnsureReadyAsync());
        Assert.Equal(VoiceMicFaultKind.ExitedBeforeReady, e.Kind);
        Assert.Contains("model file not found", e.Message);
        Assert.Contains("exit code 3", e.Message);
    }

    [Fact]
    public async Task A_crash_restarts_once_and_a_second_crash_is_a_typed_fault()
    {
        var log = new RecordingLog();
        using var _ = VaaniLog.Capture(log);
        var l = new FakeLauncher { Port = 5001 };
        using var s = new VoiceMicSidecar(Opts(), l, _ => true);
        await s.EnsureReadyAsync();
        l.Started[0].Crash(9);
        Assert.True(await VoiceMicClientTests.Until(() => s.State == VoiceMicSidecarState.Ready && l.Started.Count == 2));
        Assert.Equal(1, s.Restarts);
        Assert.Equal(5001, (await s.EnsureReadyAsync()).Port);
        l.Started[1].Crash(9);
        Assert.True(await VoiceMicClientTests.Until(() => s.State == VoiceMicSidecarState.Faulted));
        Assert.Equal(2, l.Started.Count);   // no second restart
        var e = await Assert.ThrowsAsync<VoiceMicException>(() => s.EnsureReadyAsync());
        Assert.Equal(VoiceMicFaultKind.Crashed, e.Kind);
        Assert.Equal(VoiceMicFaultKind.Crashed, s.Fault!.Kind);
        var events = log.Named("stt.sidecar").Select(x => x.Fields!["event"]!.GetValue<string>()).ToList();
        foreach (var ev in new[] { "start", "ready", "crash", "restart", "fault" }) Assert.Contains(ev, events);
    }

    [Fact]
    public async Task Dispose_kills_only_the_child_it_started_and_closes_for_good()
    {
        var l = new FakeLauncher { Port = 5002 };
        var s = new VoiceMicSidecar(Opts(), l, _ => true);
        await s.EnsureReadyAsync();
        var child = l.Started[0];
        s.Dispose(); s.Dispose();
        Assert.Equal(1, child.Kills);
        Assert.True(child.Disposes >= 1);
        Assert.Equal(VoiceMicSidecarState.Stopped, s.State);
        Assert.Equal(VoiceMicFaultKind.Disposed, (await Assert.ThrowsAsync<VoiceMicException>(() => s.EnsureReadyAsync())).Kind);
        Assert.Single(l.Started);
    }

    [Fact]
    public async Task Missing_python_is_reported_without_starting_anything()
    {
        var l = new FakeLauncher();
        using var s = new VoiceMicSidecar(Opts(), l, p => !p.EndsWith("python.exe", StringComparison.Ordinal));
        Assert.Equal(VoiceMicFaultKind.PythonMissing, (await Assert.ThrowsAsync<VoiceMicException>(() => s.EnsureReadyAsync())).Kind);
        Assert.Empty(l.Started);
    }

    [Fact]
    public void The_real_launcher_kills_the_whole_child_tree_no_orphan_is_left()
    {
        var before = Process.GetProcessesByName("PING").Select(p => p.Id).ToHashSet();
        var proc = new JobObjectProcessLauncher().Start("cmd.exe", new[] { "/c", "ping -n 60 127.0.0.1" }, new Dictionary<string, string>());
        var cmdId = proc.Id;
        int[] pings = Array.Empty<int>();
        for (var i = 0; i < 100 && pings.Length == 0; i++) { Thread.Sleep(50); pings = Process.GetProcessesByName("PING").Select(p => p.Id).Where(id => !before.Contains(id)).ToArray(); }
        Assert.NotEmpty(pings);                       // cmd started its own child (like a venv python.exe starts the real interpreter)
        Assert.NotNull(proc.WorkingSetBytes);
        proc.Kill(); proc.Dispose();
        foreach (var id in pings.Append(cmdId))
        {
            var gone = false;
            for (var i = 0; i < 100 && !gone; i++) { try { using var p = Process.GetProcessById(id); gone = p.HasExited; } catch (ArgumentException) { gone = true; } if (!gone) Thread.Sleep(50); }
            Assert.True(gone, "process " + id + " is still running");
        }
    }
}

public class VoiceMicPolicyTests
{
    [Fact]
    public void The_fixed_confidence_passes_normal_commands_but_never_a_sensitive_act_on_its_own()
    {
        Assert.Equal(0.70, VoiceMicTranscriber.FixedConfidence);
        Assert.True(VoiceMicTranscriber.FixedConfidence >= PermissionManager.DefaultVoiceMinConfidence);   // a normal spoken command is acted on
        Assert.True(VoiceMicTranscriber.FixedConfidence < PermissionManager.VoiceSensitiveConfidence);     // Level 3 / 4 waits for a typed yes
        Assert.True(VoiceMicTranscriber.FixedConfidence < 0.85);                                            // the voice guard's destructive-verb bar
        Assert.True(PermissionManager.IsKnownConfidence(VoiceMicTranscriber.FixedConfidence));
    }

    [Fact]
    public void A_destructive_voice_command_heard_by_voicemic_is_refused_by_the_guard()
    {
        var guard = new NonDestructiveGuard();
        var g = guard.EvaluateInput("delete the old report", isVoiceInput: true, asrConfidence: VoiceMicTranscriber.FixedConfidence);
        Assert.True(g.IsBlocked, g.Reason);   // a spoken destructive verb at 0.70 is never executed
    }

    [Fact]
    public void A_level4_voice_request_heard_by_voicemic_needs_explicit_confirmation()
    {
        var pm = new PermissionManager(new NonDestructiveGuard());
        var d = pm.Authorize("vaani", "send money to the landlord", PermissionTier.Level4Sensitive, explicitUserConfirmed: false, isVoiceInput: true,
            asrConfidence: VoiceMicTranscriber.FixedConfidence);
        Assert.False(d.Allowed);
        Assert.True(d.RequiresExplicitConfirmation);
    }
}

public class SttEngineSelectionTests
{
    private sealed class FakeWhisper : IWavTranscriber, IDisposable
    {
        public int Calls; public bool Disposed;
        public Task<VoiceTranscription> TranscribeWavAsync(byte[] wav, string tag, string engine, CancellationToken ct)
        { Calls++; return Task.FromResult(new VoiceTranscription(true, "whisper text", 0.91, "whisper.net:fake", null)); }
        public void Dispose() => Disposed = true;
    }

    [Theory]
    [InlineData(null, SttEngineKind.Whisper)] [InlineData("", SttEngineKind.Whisper)] [InlineData("whisper", SttEngineKind.Whisper)] [InlineData("WHISPER", SttEngineKind.Whisper)]
    [InlineData("voicemic", SttEngineKind.VoiceMic)] [InlineData(" VoiceMic ", SttEngineKind.VoiceMic)] [InlineData("other", SttEngineKind.Whisper)]
    public void The_default_stays_whisper(string? raw, SttEngineKind kind) => Assert.Equal(kind, SttEngineSelector.Parse(raw));

    [Fact]
    public async Task The_setting_is_read_at_every_call_and_whisper_is_never_used_in_place_of_voicemic()
    {
        await using var rig = new VoiceMicRig();
        var whisper = new FakeWhisper();
        var sel = new SttEngineSelector(k => rig.Settings.TryGetValue(k, out var v) ? v : null, whisper, rig.Transcriber);
        var wav = PcmWavData.Build(VoiceMicRig.Tone(8000), 16000);
        Assert.False(sel.IsStreamingActive);
        Assert.Equal("whisper text", (await sel.TranscribeWavAsync(wav, "auto", "auto", CancellationToken.None)).Transcript);
        Assert.Throws<InvalidOperationException>(() => sel.BeginUtterance("auto"));

        rig.Settings["stt.engine"] = "voicemic";
        Assert.True(sel.IsStreamingActive);
        Assert.Equal("Hi Vaani open notepad", (await sel.TranscribeWavAsync(wav, "auto", "auto", CancellationToken.None)).Transcript);
        Assert.Equal(1, whisper.Calls);

        rig.Settings["stt.voicemic.python"] = @"C:\gone\python.exe";
        var gone = new SttEngineSelector(k => k == "stt.engine" ? "voicemic" : k == "stt.voicemic.python" ? @"C:\gone\python.exe" : null, whisper,
            new VoiceMicTranscriber(k => k == "stt.voicemic.python" ? @"C:\gone\python.exe" : null, null, fileExists: _ => false, pythonCandidates: () => Array.Empty<string>()));
        var r = await gone.TranscribeWavAsync(wav, "auto", "auto", CancellationToken.None);
        Assert.False(r.Succeeded);                 // honest failure ...
        Assert.Equal(1, whisper.Calls);           // ... and no silent fallback to Whisper
        var avail = new SelectableSttAvailability(gone, new FixedAvailability());
        Assert.Equal(SttAvailabilityKind.RuntimeMissing, avail.Availability.Kind);
        Assert.Contains("python.exe was not found", avail.Availability.Reason);
        sel.Dispose();
        Assert.True(whisper.Disposed);
    }

    private sealed class FixedAvailability : ISttAvailability
    {
        public SttAvailability Availability => new(SttAvailabilityKind.Installed, null, "ggml-small.bin");
        public SttAvailability Recheck() => Availability;
    }
}
