// Vaani's own small brain as a managed child process (2026-12-14, Jarvis contract rung 2): the bundled llama.cpp llama-server
// ({app}\selfbrain\llama\llama-server.exe) with the bundled Qwen3.5-2B (<models>\selfbrain\Qwen3.5-2B-Q4_K_M.gguf), CPU only.
//   - started LAZILY in the background on the first ladder call, never at app start (no RAM cost while the hosting answers);
//   - loopback only: --host 127.0.0.1 and a free port picked by binding 127.0.0.1:0; no web UI (--no-webui);
//   - -ngl 0 -t <cores/2> -c 8192 -np 1 --jinja (thinking is switched off per request: chat_template_kwargs enable_thinking=false, as measured
//     in the SB bench); --cache-ram 512 bounds the prompt cache (llama-server's default is 8 GiB);
//   - put in a Windows job object with KILL_ON_JOB_CLOSE (the handle is held by Vaani, so the server dies with Vaani however Vaani ends;
//     llama-server has no --parent-pid of its own); Dispose kills ONLY the process this object started (by its handle / job);
//   - ready = GET /health answers 200 (the model is loaded); load_ms is logged with selfbrain.state;
//   - a crash restarts it lazily on the next call after a back-off (2 s, doubling, max 60 s); more than MaxRestarts crashes = a sticky typed fault;
//   - RAM guard: when less than ~3 GB of physical memory is free the server is NOT started (typed reason NotEnoughMemory);
//   - missing files are a typed fault (FilesMissing) and a health item, never a crash. Nothing is ever downloaded.
// Logs: selfbrain.state {state, pid, port, load_ms, reason} - never prompt text, never paths of the person's files.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using VAANI.Brain.SelfBrain;
using VAANI.Diagnostics;
using VAANI.Native.Stt.VoiceMic;

namespace VAANI.Native.SelfBrain;

public sealed record SelfBrainServerOptions(string ServerPath, string ModelPath)
{
    public int Threads { get; init; } = DefaultThreads;
    public int ContextSize { get; init; } = 8192;
    public int Parallel { get; init; } = 1;
    /// <summary>Layers on the GPU (-ngl). 0 = CPU only (the default). SelfBrainPaths.GpuLayersFor sets 99 only when a GPU backend is shipped next to the server AND a device with enough free memory is listed.</summary>
    public int GpuLayers { get; init; }
    /// <summary>The ONE llama.cpp device to use (e.g. "Vulkan0"): with an integrated GPU next to the real one llama.cpp would otherwise split the layers over both. Null = no --device argument.</summary>
    public string? GpuDevice { get; init; }
    public int CacheRamMiB { get; init; } = 512;
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromSeconds(120);
    /// <summary>The RAM guard: free physical memory below this = the server is not started (default 3 GiB; SB measured the 2B at 2.26 GB working set).</summary>
    public long MinFreeRamBytes { get; init; } = 3L * 1024 * 1024 * 1024;
    /// <summary>Crashes after which the fault is sticky (until <see cref="SelfBrainServer.ResetFault"/>).</summary>
    public int MaxRestarts { get; init; } = 3;
    public TimeSpan FirstBackoff { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan HealthInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Half the logical cores (at least 1), as the owner asked (-t cores/2).</summary>
    public static int DefaultThreads => Math.Max(1, Environment.ProcessorCount / 2);

    public IReadOnlyList<string> BuildArguments(int port) => (GpuLayers > 0 && !string.IsNullOrWhiteSpace(GpuDevice) ? new[] { "--device", GpuDevice!, "-sm", "none" } : Array.Empty<string>()).Concat(new[]
    {
        "-m", ModelPath, "--host", "127.0.0.1", "--port", port.ToString(CultureInfo.InvariantCulture),
        "-ngl", Math.Clamp(GpuLayers, 0, 999).ToString(CultureInfo.InvariantCulture), "-t", Math.Clamp(Threads, 1, 64).ToString(CultureInfo.InvariantCulture),
        "-c", Math.Max(512, ContextSize).ToString(CultureInfo.InvariantCulture), "-np", Math.Max(1, Parallel).ToString(CultureInfo.InvariantCulture),
        "--no-webui", "--jinja", "--cache-ram", Math.Max(0, CacheRamMiB).ToString(CultureInfo.InvariantCulture),
    }).ToArray();
}

public enum SelfBrainState { NotStarted, Starting, Ready, Crashed, Faulted, Stopped }

/// <summary>Is the server healthy (GET /health = 200)? Fakes in tests.</summary>
public interface ISelfBrainHealthCheck
{
    Task<bool> IsHealthyAsync(Uri baseUrl, CancellationToken ct);
}

public sealed class HttpSelfBrainHealthCheck : ISelfBrainHealthCheck, IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(3) };

    public async Task<bool> IsHealthyAsync(Uri baseUrl, CancellationToken ct)
    {
        try
        {
            using var r = await _http.GetAsync(new Uri(baseUrl, "/health"), ct).ConfigureAwait(false);
            return r.StatusCode == HttpStatusCode.OK;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return false; }
    }

    public void Dispose() => _http.Dispose();
}

public sealed class SelfBrainServer : ISelfBrainEndpoint, IAsyncDisposable, IDisposable
{
    private readonly SelfBrainServerOptions _o;
    private readonly IVoiceMicProcessLauncher _launcher;
    private readonly ISelfBrainHealthCheck _health;
    private readonly Func<string, bool> _exists;
    private readonly Func<long?> _freeRam;
    private readonly Func<int> _freePort;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private IVoiceMicProcess? _proc;
    private Task<SelfBrainEndpointInfo>? _starting;
    private SelfBrainEndpointInfo? _endpoint;
    private SelfBrainFault? _fault;
    private SelfBrainState _state = SelfBrainState.NotStarted;
    private DateTimeOffset _notBefore = DateTimeOffset.MinValue;
    private int _crashes, _starts;
    private bool _disposed;

    public SelfBrainServer(SelfBrainServerOptions options, IVoiceMicProcessLauncher? launcher = null, ISelfBrainHealthCheck? health = null,
        Func<string, bool>? fileExists = null, Func<long?>? freeRamBytes = null, Func<int>? freePort = null, TimeProvider? time = null)
    {
        _o = options ?? throw new ArgumentNullException(nameof(options));
        _launcher = launcher ?? new JobObjectProcessLauncher();
        _health = health ?? new HttpSelfBrainHealthCheck();
        _exists = fileExists ?? File.Exists;
        _freeRam = freeRamBytes ?? FreeMemory.AvailablePhysicalBytes;
        _freePort = freePort ?? FreeLoopbackPort;
        _time = time ?? TimeProvider.System;
    }

    public SelfBrainServerOptions Options => _o;
    public SelfBrainState State { get { lock (_gate) return _state; } }
    public SelfBrainFault? Fault { get { lock (_gate) return _fault; } }
    public SelfBrainEndpointInfo? Endpoint { get { lock (_gate) return _endpoint; } }
    public int Crashes { get { lock (_gate) return _crashes; } }
    public int Starts { get { lock (_gate) return _starts; } }
    /// <summary>The id of the server process this object started, while it runs (null otherwise).</summary>
    public int? ProcessId { get { lock (_gate) return _proc is { HasExited: false } p ? p.Id : null; } }
    public long? WorkingSetBytes { get { lock (_gate) return _proc is { HasExited: false } p ? p.WorkingSetBytes : null; } }

    /// <summary>Raised after every state change (thread pool).</summary>
    public event Action<SelfBrainState>? StateChanged;

    /// <summary>Files present, enough free RAM, no sticky fault: null = it can run. Starts nothing.</summary>
    public SelfBrainFault? Preflight()
    {
        lock (_gate)
        {
            if (_disposed) return new(SelfBrainFaultKind.Disposed, "the self brain was closed");
            if (_fault is { } f) return f;
            // running already: its own RAM is in use, so the start guard does not apply any more
            if (_state == SelfBrainState.Ready && _proc is { HasExited: false }) return null;
        }
        return FilesFault() ?? RamFault();
    }

    public bool HasServerFile => !string.IsNullOrWhiteSpace(_o.ServerPath) && _exists(_o.ServerPath);
    public bool HasModelFile => !string.IsNullOrWhiteSpace(_o.ModelPath) && _exists(_o.ModelPath);

    /// <summary>The missing file (server or model), or null.</summary>
    public SelfBrainFault? FilesFault()
    {
        if (string.IsNullOrWhiteSpace(_o.ServerPath) || !_exists(_o.ServerPath))
            return new(SelfBrainFaultKind.FilesMissing, "llama-server.exe was not found in the install folder (selfbrain\\llama)");
        if (string.IsNullOrWhiteSpace(_o.ModelPath) || !_exists(_o.ModelPath))
            return new(SelfBrainFaultKind.FilesMissing, "the self brain model file " + Path.GetFileName(_o.ModelPath) + " was not found in the models folder (models\\selfbrain)");
        return null;
    }

    private SelfBrainFault? RamFault()
    {
        long? free;
        try { free = _freeRam(); } catch (Exception) { free = null; }
        if (free is { } f && f < _o.MinFreeRamBytes)
            return new(SelfBrainFaultKind.NotEnoughMemory, $"only {f / (1024 * 1024)} MB of RAM is free; the self brain needs about {_o.MinFreeRamBytes / (1024 * 1024)} MB");
        return null;
    }

    public Task<SelfBrainEndpointInfo> EnsureReadyAsync(CancellationToken ct)
    {
        Task<SelfBrainEndpointInfo> t;
        lock (_gate)
        {
            if (_disposed) throw new SelfBrainUnavailableException(SelfBrainFaultKind.Disposed, "the self brain was closed");
            if (_fault is { } f) throw new SelfBrainUnavailableException(f.Kind, f.Reason);
            if (_state == SelfBrainState.Ready && _endpoint is { } ep && _proc is { HasExited: false }) return Task.FromResult(ep);
            if (_starting is null)
            {
                var wait = _notBefore - _time.GetUtcNow();
                if (wait > TimeSpan.Zero)
                    throw new SelfBrainUnavailableException(SelfBrainFaultKind.BackingOff, $"the self brain stopped unexpectedly; the next start is in {Math.Ceiling(wait.TotalSeconds):0} s");
                _starting = StartAsync();
            }
            t = _starting;
        }
        return t.WaitAsync(ct);
    }

    /// <summary>Forgets a sticky fault (the person fixed something): the next call starts the server again.</summary>
    public void ResetFault()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _fault = null; _crashes = 0; _notBefore = DateTimeOffset.MinValue;
            if (_state is SelfBrainState.Faulted or SelfBrainState.Crashed) SetState(SelfBrainState.NotStarted);
        }
    }

    private async Task<SelfBrainEndpointInfo> StartAsync()
    {
        await Task.Yield();   // never on the caller's thread
        try
        {
            // missing files / not enough RAM: typed, NOT sticky for RAM (memory may be free next time), sticky for files until ResetFault
            var files = FilesFault();
            if (files is not null) throw SetFault(files, sticky: true);
            var ram = RamFault();
            if (ram is not null) throw SetFault(ram, sticky: false);

            int port;
            try { port = _freePort(); }
            catch (Exception e) { throw SetFault(new(SelfBrainFaultKind.StartFailed, "no free loopback port (" + e.GetType().Name + ")"), sticky: false); }
            var started = _time.GetTimestamp();
            IVoiceMicProcess proc;
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stderr = new Queue<string>();
            lock (_gate) { _starts++; SetState(SelfBrainState.Starting); }
            try { proc = _launcher.Start(_o.ServerPath, _o.BuildArguments(port), new Dictionary<string, string>()); }
            catch (Exception e) { throw SetFault(new(SelfBrainFaultKind.StartFailed, "llama-server could not be started (" + e.GetType().Name + ")"), sticky: false); }
            proc.StderrLine += line => { lock (stderr) { stderr.Enqueue(line); while (stderr.Count > 4) stderr.Dequeue(); } };
            proc.Exited += () => exited.TrySetResult();
            lock (_gate)
            {
                if (_disposed) { SafeKill(proc); throw new SelfBrainUnavailableException(SelfBrainFaultKind.Disposed, "the self brain was closed"); }
                _proc = proc;
            }
            VaaniLog.Info("selfbrain.state", new { state = "starting", pid = proc.Id, port, threads = _o.Threads, ctx = _o.ContextSize });
            if (proc.HasExited) exited.TrySetResult();

            var baseUrl = new Uri("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/");
            using var deadline = new CancellationTokenSource(_o.ReadyTimeout, _time);
            while (true)
            {
                if (exited.Task.IsCompleted)
                {
                    lock (_gate) { if (ReferenceEquals(_proc, proc)) _proc = null; }
                    SafeKill(proc);
                    throw SetFault(new(SelfBrainFaultKind.ExitedBeforeReady, "llama-server stopped before it was ready (exit code " + Code(proc) + ")"), sticky: false, crash: true);
                }
                bool healthy;
                try { healthy = await _health.IsHealthyAsync(baseUrl, deadline.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { healthy = false; }
                if (healthy) break;
                if (deadline.IsCancellationRequested)
                {
                    lock (_gate) { if (ReferenceEquals(_proc, proc)) _proc = null; }
                    SafeKill(proc);
                    throw SetFault(new(SelfBrainFaultKind.ReadyTimeout, $"llama-server was not ready within {_o.ReadyTimeout.TotalSeconds:0} s and was stopped"), sticky: false, crash: true);
                }
                try { await Task.WhenAny(exited.Task, Task.Delay(_o.HealthInterval, _time, deadline.Token)).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }

            var loadMs = (long)_time.GetElapsedTime(started).TotalMilliseconds;
            var endpoint = new SelfBrainEndpointInfo(baseUrl, proc.Id, loadMs);
            lock (_gate)
            {
                if (_disposed) { SafeKill(proc); throw new SelfBrainUnavailableException(SelfBrainFaultKind.Disposed, "the self brain was closed"); }
                _endpoint = endpoint; _starting = null;
                SetState(SelfBrainState.Ready);
            }
            proc.Exited += () => OnExited(proc);
            if (proc.HasExited) OnExited(proc);
            VaaniLog.Info("selfbrain.state", new { state = "ready", pid = proc.Id, port, load_ms = loadMs });
            return endpoint;
        }
        finally
        {
            lock (_gate) { if (_state != SelfBrainState.Ready) _starting = null; }
        }
    }

    private void OnExited(IVoiceMicProcess proc)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_proc, proc) || _disposed) return;
            _proc = null; _endpoint = null;
            RegisterCrash();
            VaaniLog.Warn("selfbrain.state", new { state = "crash", pid = proc.Id, exit_code = Code(proc), crashes = _crashes });
        }
        try { proc.Dispose(); } catch (Exception) { }
    }

    // under _gate: a crash -> back-off before the next start; too many -> sticky fault
    private void RegisterCrash()
    {
        _crashes++;
        if (_crashes > _o.MaxRestarts)
        {
            _fault = new(SelfBrainFaultKind.Crashed, $"llama-server stopped unexpectedly {_crashes} times; it is not restarted again until the person resets it");
            SetState(SelfBrainState.Faulted);
            return;
        }
        var backoff = TimeSpan.FromTicks(Math.Min(_o.MaxBackoff.Ticks, _o.FirstBackoff.Ticks * (1L << Math.Min(20, _crashes - 1))));
        _notBefore = _time.GetUtcNow() + backoff;
        SetState(SelfBrainState.Crashed);
    }

    private SelfBrainUnavailableException SetFault(SelfBrainFault f, bool sticky, bool crash = false)
    {
        lock (_gate)
        {
            _starting = null; _endpoint = null;
            if (!_disposed)
            {
                if (sticky) { _fault = f; SetState(SelfBrainState.Faulted); }
                else if (crash) RegisterCrash();
                else SetState(SelfBrainState.NotStarted);
            }
        }
        VaaniLog.Warn("selfbrain.state", new { state = "fault", kind = f.Kind.ToString(), reason = f.Reason });
        return new SelfBrainUnavailableException(f.Kind, f.Reason);
    }

    // under _gate
    private void SetState(SelfBrainState s)
    {
        if (_state == s) return;
        _state = s;
        var h = StateChanged;
        if (h is not null) ThreadPool.QueueUserWorkItem(_ => { try { h(s); } catch (Exception) { } });
    }

    private static string Code(IVoiceMicProcess p) { try { return p.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "?"; } catch (Exception) { return "?"; } }

    private static void SafeKill(IVoiceMicProcess p)
    {
        try { if (!p.HasExited) p.Kill(); } catch (Exception) { }
        try { p.Dispose(); } catch (Exception) { }
    }

    /// <summary>A free loopback TCP port (bind 127.0.0.1:0, read it, release it).</summary>
    public static int FreeLoopbackPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try { return ((IPEndPoint)l.LocalEndpoint).Port; }
        finally { l.Stop(); }
    }

    /// <summary>Stops ONLY the server this object started (its handle / job). Idempotent.</summary>
    public void Dispose()
    {
        IVoiceMicProcess? p;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            p = _proc; _proc = null; _endpoint = null; _starting = null;
            SetState(SelfBrainState.Stopped);
        }
        if (p is not null)
        {
            var pid = p.Id;
            SafeKill(p);
            VaaniLog.Info("selfbrain.state", new { state = "stopped", pid });
        }
        (_health as IDisposable)?.Dispose();
    }

    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}

/// <summary>Free physical memory (GlobalMemoryStatusEx ullAvailPhys). Null when Windows does not answer.</summary>
public static class FreeMemory
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    public static long? AvailablePhysicalBytes()
    {
        try
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref m) ? (long)Math.Min(m.ullAvailPhys, long.MaxValue) : null;
        }
        catch (Exception) { return null; }
    }
}

/// <summary>Where the installer puts the self brain (installer\Vaani.iss): the server next to Vaani.exe in selfbrain\llama, the model in the models
/// folder's selfbrain sub-folder. The models folder follows the installer exactly: VAANI_MODELS_DIR, else VAANI_DATA_DIR\models, else
/// %LOCALAPPDATA%\Vaani\models.</summary>
public static class SelfBrainPaths
{
    public static string ServerPath(string? appDir = null) => Path.Combine(appDir ?? AppContext.BaseDirectory, "selfbrain", "llama", "llama-server.exe");

    public static string ModelsDir() => ModelsDir(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The same rule over a given environment reader (tests).</summary>
    public static string ModelsDir(Func<string, string?> env, string localAppData)
    {
        if (env("VAANI_MODELS_DIR") is { Length: > 0 } m) return m;
        if (env("VAANI_DATA_DIR") is { Length: > 0 } d) return Path.Combine(d, "models");
        return Path.Combine(localAppData, "Vaani", "models");
    }

    /// <summary>The fine-tuned screen brain when it is installed, else the generic 2B file.</summary>
    public static string ModelPath(string? modelsDir = null)
    {
        var dir = Path.Combine(modelsDir ?? ModelsDir(), "selfbrain");
        var screen = Path.Combine(dir, SelfBrainNames.ScreenBrainModelFileName);
        return File.Exists(screen) ? screen : Path.Combine(dir, SelfBrainNames.ModelFileName);
    }

    public static bool HasScreenBrain(string? modelsDir = null) => File.Exists(Path.Combine(modelsDir ?? ModelsDir(), "selfbrain", SelfBrainNames.ScreenBrainModelFileName));

    public static SelfBrainServerOptions DefaultOptions(string? appDir = null, string? modelsDir = null)
    {
        var server = ServerPath(appDir); var model = ModelPath(modelsDir);
        { var l = GpuLayersFor(server, model); return new(server, model) { GpuLayers = l, GpuDevice = l > 0 ? GpuDeviceFor(server) : null }; }
    }

    /// <summary>The generic small model (chat / triage) when it is installed next to the screen brain; null when the file is missing.</summary>
    public static SelfBrainServerOptions? TriageOptions(string? appDir = null, string? modelsDir = null)
    {
        var model = Path.Combine(modelsDir ?? ModelsDir(), "selfbrain", SelfBrainNames.ModelFileName);
        if (!File.Exists(model)) return null;
        var server = ServerPath(appDir);
        { var l = GpuLayersFor(server, model); return new(server, model) { GpuLayers = l, GpuDevice = l > 0 ? GpuDeviceFor(server) : null, ContextSize = 4096 }; }
    }

    private static readonly object GpuLock = new();
    private static readonly Dictionary<string, int> GpuCache = new();

    /// <summary>99 (all layers) when a GPU backend DLL (ggml-cuda / ggml-vulkan) is shipped next to the server AND <c>llama-server --list-devices</c> lists a device with enough
    /// free memory for this model (file size x 1.05 + 330 MiB, measured 2026-12-17: 1.5-1.6 GB per 2B Q4 model); else 0 (CPU, today's behaviour). VAANI_SELFBRAIN_GPU=0 forces the CPU. Measured 2026-12-17: 0.2-0.7 s per
    /// triage call on a GPU against 1-4 s on the CPU. The answer is cached per model; never throws.</summary>
    public static int GpuLayersFor(string serverPath, string modelPath)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("VAANI_SELFBRAIN_GPU") == "0") return 0;
            var dir = Path.GetDirectoryName(serverPath);
            if (string.IsNullOrEmpty(dir) || !File.Exists(serverPath)) return 0;
            if (!File.Exists(Path.Combine(dir, "ggml-cuda.dll")) && !File.Exists(Path.Combine(dir, "ggml-vulkan.dll"))) return 0;
            var key = serverPath + "|" + modelPath;
            lock (GpuLock) { if (GpuCache.TryGetValue(key, out var c)) return c; }
            var need = (long)((File.Exists(modelPath) ? new FileInfo(modelPath).Length / 1048576.0 : 1500) * 1.05 + 330);
            long free; lock (GpuLock) { free = FreeGpu(serverPath).FreeMiB - _claimedMiB; }
            var layers = free >= need ? 99 : 0;
            if (layers > 0) lock (GpuLock) _claimedMiB += need;   // two models share one small card (4 GB laptop): the second only gets the GPU when both fit
            VaaniLog.Info("selfbrain.gpu", new { layers, needMiB = need });
            lock (GpuLock) GpuCache[key] = layers;
            return layers;
        }
        catch (Exception) { return 0; }
    }

    private static long _claimedMiB;
    private static (string? Device, long FreeMiB)? _gpuCache;

    /// <summary>The device name (e.g. Vulkan0) with the most free memory, used for --device.</summary>
    public static string? GpuDeviceFor(string serverPath) { try { return FreeGpu(serverPath).Device; } catch (Exception) { return null; } }

    private static (string? Device, long FreeMiB) FreeGpu(string serverPath)
    {
        lock (GpuLock) { if (_gpuCache is { } c) return c; }
        var r = FreeGpuUncached(serverPath);
        lock (GpuLock) _gpuCache = r;
        return r;
    }

    private static (string? Device, long FreeMiB) FreeGpuUncached(string serverPath)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(serverPath, "--list-devices") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = System.Diagnostics.Process.Start(psi);
        if (p is null) return (null, 0);
        var text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        if (!p.WaitForExit(8000)) { try { p.Kill(true); } catch (Exception) { } return (null, 0); }
        long best = 0; string? dev = null;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"^\s*(\S+): .*\((\d+) MiB, (\d+) MiB free\)", System.Text.RegularExpressions.RegexOptions.Multiline))
        {
            var f = long.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (f > best) { best = f; dev = m.Groups[1].Value; }
        }
        return (dev, best);
    }
}
