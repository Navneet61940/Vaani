// SelfBrainServer lifecycle with a fake llama-server process and a fake /health (no real server is started here): lazy start, the exact
// command line (loopback, free port, -ngl 0 -t cores/2 -c 8192 -np 1 --no-webui --jinja), health wait + load_ms, reuse, one start for
// concurrent callers, missing files and the RAM guard as typed faults (nothing launched), crash -> back-off -> restart, too many crashes ->
// sticky fault + reset, ready timeout, dispose stops only its own process. One REAL test: the job-object launcher kills its child when the
// job handle closes (what happens when Vaani ends), using a harmless cmd.exe / ping child that this test alone started.
using VAANI.Brain.SelfBrain;
using VAANI.Native.SelfBrain;
using VAANI.Native.Stt.VoiceMic;
using VAANI.Tests.Diagnostics;
using Xunit;

namespace VAANI.Tests.SelfBrainLadder;

public class SelfBrainServerTests
{
    private const long GB = 1024L * 1024 * 1024;

    private sealed class Rig
    {
        public readonly FakeLauncher Launcher = new();
        public readonly FakeHealth Health = new();
        public readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase) { @"C:\app\selfbrain\llama\llama-server.exe", @"C:\m\selfbrain\Qwen3.5-2B-Q4_K_M.gguf" };
        public long FreeRam = 8 * GB;
        public readonly SettableClock Clock = new(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));
        public int Port = 51234;
        public SelfBrainServer Server;

        public Rig(Func<SelfBrainServerOptions, SelfBrainServerOptions>? tune = null)
        {
            var o = new SelfBrainServerOptions(@"C:\app\selfbrain\llama\llama-server.exe", @"C:\m\selfbrain\Qwen3.5-2B-Q4_K_M.gguf")
            {
                HealthInterval = TimeSpan.FromMilliseconds(5), ReadyTimeout = TimeSpan.FromSeconds(5), FirstBackoff = TimeSpan.FromSeconds(2),
            };
            Server = new SelfBrainServer(tune?.Invoke(o) ?? o, Launcher, Health, f => Files.Contains(f), () => FreeRam, () => Port, Clock);
        }
    }

    [Fact]
    public void Creating_the_server_starts_nothing()
    {
        var rig = new Rig();
        Assert.Equal(SelfBrainState.NotStarted, rig.Server.State);
        Assert.Empty(rig.Launcher.Starts);
        Assert.Null(rig.Server.Preflight());
    }

    [Fact]
    public async Task The_first_call_starts_llama_server_on_loopback_with_the_measured_flags()
    {
        var rig = new Rig();
        rig.Health.UnhealthyFor = 3;   // "loading model" for three probes
        var ep = await rig.Server.EnsureReadyAsync(CancellationToken.None);
        var (file, args) = Assert.Single(rig.Launcher.Starts);
        Assert.EndsWith("llama-server.exe", file);
        var a = string.Join(" ", args);
        Assert.Contains(@"-m C:\m\selfbrain\Qwen3.5-2B-Q4_K_M.gguf", a);
        Assert.Contains("--host 127.0.0.1", a);
        Assert.Contains("--port 51234", a);
        Assert.Contains("-ngl 0", a);
        Assert.Contains("-t " + Math.Max(1, Environment.ProcessorCount / 2), a);
        Assert.Contains("-c 8192", a);
        Assert.Contains("-np 1", a);
        Assert.Contains("--no-webui", a);
        Assert.Contains("--jinja", a);
        Assert.Contains("--cache-ram 512", a);
        Assert.DoesNotContain("0.0.0.0", a);
        Assert.Equal(new Uri("http://127.0.0.1:51234/"), ep.BaseUrl);
        Assert.True(ep.BaseUrl.IsLoopback);
        Assert.NotNull(ep.LoadMs);
        Assert.Equal(4, rig.Health.Checks);
        Assert.Equal(SelfBrainState.Ready, rig.Server.State);
        Assert.Equal(rig.Launcher.Processes[0].Id, rig.Server.ProcessId);
    }

    [Fact]
    public async Task A_ready_server_is_reused_and_concurrent_first_calls_start_it_once()
    {
        var rig = new Rig();
        rig.Health.UnhealthyFor = 5;
        var all = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => rig.Server.EnsureReadyAsync(CancellationToken.None)));
        Assert.Single(rig.Launcher.Starts);
        Assert.All(all, e => Assert.Equal(all[0].BaseUrl, e.BaseUrl));
        await rig.Server.EnsureReadyAsync(CancellationToken.None);
        Assert.Single(rig.Launcher.Starts);
        Assert.Equal(1, rig.Server.Starts);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task A_missing_server_or_model_file_is_a_typed_sticky_fault_and_nothing_is_launched(bool serverMissing, bool modelMissing)
    {
        var rig = new Rig();
        if (serverMissing) rig.Files.Remove(@"C:\app\selfbrain\llama\llama-server.exe");
        if (modelMissing) rig.Files.Remove(@"C:\m\selfbrain\Qwen3.5-2B-Q4_K_M.gguf");
        Assert.Equal(SelfBrainFaultKind.FilesMissing, rig.Server.Preflight()!.Kind);
        var e = await Assert.ThrowsAsync<SelfBrainUnavailableException>(() => rig.Server.EnsureReadyAsync(CancellationToken.None));
        Assert.Equal(SelfBrainFaultKind.FilesMissing, e.Kind);
        Assert.Empty(rig.Launcher.Starts);
        Assert.Equal(SelfBrainState.Faulted, rig.Server.State);
        Assert.Equal(!serverMissing, rig.Server.HasServerFile);
        Assert.Equal(!modelMissing, rig.Server.HasModelFile);
        // sticky until reset; after the files are back and the person resets, it starts
        rig.Files.Add(@"C:\app\selfbrain\llama\llama-server.exe"); rig.Files.Add(@"C:\m\selfbrain\Qwen3.5-2B-Q4_K_M.gguf");
        await Assert.ThrowsAsync<SelfBrainUnavailableException>(() => rig.Server.EnsureReadyAsync(CancellationToken.None));
        rig.Server.ResetFault();
        await rig.Server.EnsureReadyAsync(CancellationToken.None);
        Assert.Single(rig.Launcher.Starts);
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(2L)]
    [InlineData(3L)]
    public async Task The_RAM_guard_refuses_to_start_below_about_3_GB_with_a_typed_reason_and_retries_when_memory_is_free(long gb)
    {
        var rig = new Rig { FreeRam = gb * GB - 1 };
        var pre = rig.Server.Preflight();
        Assert.Equal(SelfBrainFaultKind.NotEnoughMemory, pre!.Kind);
        Assert.Contains("MB", pre.Reason);
        var e = await Assert.ThrowsAsync<SelfBrainUnavailableException>(() => rig.Server.EnsureReadyAsync(CancellationToken.None));
        Assert.Equal(SelfBrainFaultKind.NotEnoughMemory, e.Kind);
        Assert.Empty(rig.Launcher.Starts);
        rig.FreeRam = 6 * GB;   // not sticky: memory came free
        await rig.Server.EnsureReadyAsync(CancellationToken.None);
        Assert.Single(rig.Launcher.Starts);
    }

    [Fact]
    public async Task Once_running_its_own_RAM_use_does_not_trip_the_start_guard()
    {
        var rig = new Rig();
        await rig.Server.EnsureReadyAsync(CancellationToken.None);
        rig.FreeRam = 1 * GB;
        Assert.Null(rig.Server.Preflight());
        await rig.Server.EnsureReadyAsync(CancellationToken.None);
        Assert.Single(rig.Launcher.Starts);
    }

    [Fact]
    public async Task A_launch_failure_is_typed_never_a_crash()
    {
        var rig = new Rig();
        rig.Launcher.Throw = true;
        var e = await Assert.ThrowsAsync<SelfBrainUnavailableException>(() => rig.Server.EnsureReadyAsync(CancellationToken.None));
        Assert.Equal(SelfBrainFaultKind.StartFailed, e.Kind);
    }

    [Fact]
    public async Task A_server_that_exits_before_it_is_healthy_is_typed_and_backs_off()
    {
        var rig = new Rig();
        rig.Launcher.ExitImmediately = true;
        var e = await Assert.ThrowsAsync<SelfBrainUnavailableException>(() => rig.Server.EnsureReadyAsync(CancellationToken.None));
        Assert.Equal(SelfBrainFaultKind.ExitedBeforeReady, e.Kind);
        Assert.Equal(1, rig.Server.Crashes);
        var b = await Assert.ThrowsAsync<SelfBrainUnavailableException>(() => rig.Server.EnsureReadyAsync(CancellationToken.None));
        Assert.Equal(SelfBrainFaultKind.BackingOff, b.Kind);
        Assert.Single(rig.Launcher.Starts);
    }

    [Fact]
    public async Task A_server_that_never_gets_healthy_is_stopped_after_the_ready_timeout()
    {
        var rig = new Rig(o => o with { ReadyTimeout = TimeSpan.FromMilliseconds(150) });
        rig.Health.Never = true;
        var e = await Assert.ThrowsAsync<SelfBrainUnavailableException>(() => rig.Server.EnsureReadyAsync(CancellationToken.None));
        Assert.Equal(SelfBrainFaultKind.ReadyTimeout, e.Kind);
        Assert.True(rig.Launcher.Processes[0].Killed);
        Assert.Null(rig.Server.ProcessId);
    }

    [Fact]
    public async Task A_crash_after_ready_restarts_lazily_after_the_back_off()
    {
        var rig = new Rig();
        await rig.Server.EnsureReadyAsync(CancellationToken.None);
        rig.Launcher.Processes[0].Exit(7);
        Assert.Equal(SelfBrainState.Crashed, rig.Server.State);
        Assert.Equal(1, rig.Server.Crashes);
        var b = await Assert.ThrowsAsync<SelfBrainUnavailableException>(() => rig.Server.EnsureReadyAsync(CancellationToken.None));
        Assert.Equal(SelfBrainFaultKind.BackingOff, b.Kind);
        rig.Clock.Advance(TimeSpan.FromSeconds(3));
        rig.Port = 51235;
        var ep = await rig.Server.EnsureReadyAsync(CancellationToken.None);
        Assert.Equal(2, rig.Launcher.Starts.Count);
        Assert.Equal(51235, ep.BaseUrl.Port);
        Assert.Equal(SelfBrainState.Ready, rig.Server.State);
    }

    [Fact]
    public async Task The_back_off_doubles_and_too_many_crashes_are_a_sticky_fault_until_reset()
    {
        var rig = new Rig(o => o with { MaxRestarts = 2 });
        for (var i = 0; i < 3; i++)
        {
            await rig.Server.EnsureReadyAsync(CancellationToken.None);
            rig.Launcher.Processes[^1].Exit(9);
            rig.Clock.Advance(TimeSpan.FromSeconds(10));
        }
        Assert.Equal(SelfBrainState.Faulted, rig.Server.State);
        var e = await Assert.ThrowsAsync<SelfBrainUnavailableException>(() => rig.Server.EnsureReadyAsync(CancellationToken.None));
        Assert.Equal(SelfBrainFaultKind.Crashed, e.Kind);
        Assert.Equal(SelfBrainFaultKind.Crashed, rig.Server.Preflight()!.Kind);
        rig.Server.ResetFault();
        await rig.Server.EnsureReadyAsync(CancellationToken.None);
        Assert.Equal(4, rig.Launcher.Starts.Count);
    }

    [Fact]
    public async Task Dispose_stops_only_the_process_it_started_and_is_idempotent()
    {
        var rig = new Rig();
        var other = new FakeProcess();   // a process this server did not start
        await rig.Server.EnsureReadyAsync(CancellationToken.None);
        var mine = rig.Launcher.Processes[0];
        rig.Server.Dispose();
        rig.Server.Dispose();
        Assert.True(mine.Killed);
        Assert.False(other.Killed);
        Assert.Equal(SelfBrainState.Stopped, rig.Server.State);
        var e = await Assert.ThrowsAsync<SelfBrainUnavailableException>(() => rig.Server.EnsureReadyAsync(CancellationToken.None));
        Assert.Equal(SelfBrainFaultKind.Disposed, e.Kind);
    }

    [Fact]
    public async Task The_state_line_is_logged_with_load_ms_and_never_a_path()
    {
        var log = new RecordingLog();
        using (VAANI.Diagnostics.VaaniLog.Capture(log))
        {
            var rig = new Rig();
            await rig.Server.EnsureReadyAsync(CancellationToken.None);
            rig.Server.Dispose();
        }
        var lines = log.Named("selfbrain.state");
        Assert.Contains(lines, l => l.Fields!["state"]!.ToString() == "ready" && l.Fields["load_ms"] is not null);
        Assert.Contains(lines, l => l.Fields!["state"]!.ToString() == "stopped");
        Assert.DoesNotContain(lines, l => l.Fields!.ToJsonString().Contains(@"C:\\m", StringComparison.Ordinal));
    }

    [Fact]
    public void Default_threads_are_half_the_cores()
    {
        Assert.Equal(Math.Max(1, Environment.ProcessorCount / 2), SelfBrainServerOptions.DefaultThreads);
        Assert.Equal(8192, new SelfBrainServerOptions("s", "m").ContextSize);
        Assert.Equal(3L * GB, new SelfBrainServerOptions("s", "m").MinFreeRamBytes);
    }

    [Theory]
    [InlineData(@"D:\models", null, @"D:\models\selfbrain\Qwen3.5-2B-Q4_K_M.gguf")]
    [InlineData(null, @"E:\kdata", @"E:\kdata\models\selfbrain\Qwen3.5-2B-Q4_K_M.gguf")]
    [InlineData(null, null, @"C:\Users\x\AppData\Local\Vaani\models\selfbrain\Qwen3.5-2B-Q4_K_M.gguf")]
    [InlineData(@"D:\models", @"E:\kdata", @"D:\models\selfbrain\Qwen3.5-2B-Q4_K_M.gguf")]
    public void The_model_is_found_where_the_installer_puts_it(string? modelsEnv, string? dataEnv, string expected)
    {
        string? Env(string k) => k == "VAANI_MODELS_DIR" ? modelsEnv : k == "VAANI_DATA_DIR" ? dataEnv : null;
        Assert.Equal(expected, SelfBrainPaths.ModelPath(SelfBrainPaths.ModelsDir(Env, @"C:\Users\x\AppData\Local")));
    }

    [Fact]
    public void The_server_is_found_next_to_the_app_in_selfbrain_llama()
    {
        Assert.Equal(@"C:\Program Files\Vaani\selfbrain\llama\llama-server.exe", SelfBrainPaths.ServerPath(@"C:\Program Files\Vaani"));
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "selfbrain", "llama", "llama-server.exe"), SelfBrainPaths.ServerPath());
    }

    [Fact]
    public void A_free_loopback_port_is_a_real_port_number()
    {
        var p = SelfBrainServer.FreeLoopbackPort();
        Assert.InRange(p, 1024, 65535);
    }

    [Fact]
    public void Free_memory_is_read_from_Windows()
    {
        var free = FreeMemory.AvailablePhysicalBytes();
        Assert.NotNull(free);
        Assert.True(free > 0);
    }

    [Fact]
    public async Task REAL_a_child_in_the_job_object_dies_when_the_job_handle_closes_like_when_Vaani_ends()
    {
        // a harmless long-running child (ping to loopback for ~30 s), started ONLY by this test, through the real job-object launcher
        var launcher = new JobObjectProcessLauncher();
        var ping = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "PING.EXE");
        var p = launcher.Start(ping, new[] { "-n", "30", "127.0.0.1" }, new Dictionary<string, string>());
        var pid = p.Id;
        Assert.False(p.HasExited);
        p.Dispose();   // closes the job handle (KILL_ON_JOB_CLOSE) - exactly what the OS does when Vaani's process ends
        var gone = false;
        for (var i = 0; i < 50 && !gone; i++)
        {
            try { using var probe = System.Diagnostics.Process.GetProcessById(pid); gone = probe.HasExited; }
            catch (ArgumentException) { gone = true; }
            if (!gone) await Task.Delay(100);
        }
        Assert.True(gone, "the child outlived its job handle");
    }
}
