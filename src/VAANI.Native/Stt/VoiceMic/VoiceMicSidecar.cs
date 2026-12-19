// Vaani starts and stops the voicemic sidecar (tools/voicemic-sidecar/server.py) as ITS OWN child process: started on demand, ready when it
// prints its ready line (model loaded, bound loopback port), restarted ONCE after a crash (a second crash is a typed fault), killed with its
// whole process tree on Dispose. The child is put in a Windows job object closed by Vaani's exit (KILL_ON_JOB_CLOSE) and also watches Vaani's
// process id (--parent-pid), so no orphan stays behind even when Vaani itself is killed. Only the process Vaani started is ever stopped.
// Logs: stt.sidecar {event=start|ready|crash|restart|stop|fault, ...} - never audio, never text.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Diagnostics;

namespace VAANI.Native.Stt.VoiceMic;

/// <summary>How to run the sidecar. Keywords are validated (non-empty, no comma) when the arguments are built.</summary>
public sealed record VoiceMicSidecarOptions(string PythonPath, string ScriptPath, string ModelPath)
{
    public IReadOnlyList<string> Keywords { get; init; } = VoiceMicKeywords.All;
    public int Threads { get; init; } = 2;
    public string? Language { get; init; }
    public int EndSilenceMs { get; init; } = 600;
    /// <summary>"cactus" (the real model) or "fake" (voicemic's model-less engine, for wiring tests).</summary>
    public string Engine { get; init; } = "cactus";
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromSeconds(45);
    /// <summary>The sidecar exits when this process ends (0 = no watch).</summary>
    public int ParentPid { get; init; } = Environment.ProcessId;

    /// <summary>Same options = same running sidecar (a change of any of these restarts it).</summary>
    public string Key => string.Join("|", PythonPath, ScriptPath, ModelPath, string.Join(",", Keywords), Threads, Language, EndSilenceMs, Engine);

    public IReadOnlyList<string> BuildArguments()
    {
        VoiceMicKeywords.Validate(Keywords);
        var a = new List<string>
        {
            "-I", ScriptPath, "--host", "127.0.0.1", "--port", "0", "--engine", Engine is "fake" ? "fake" : "cactus",
            "--threads", Math.Clamp(Threads, 1, 16).ToString(CultureInfo.InvariantCulture),
            "--end-silence-ms", Math.Clamp(EndSilenceMs, 100, 5000).ToString(CultureInfo.InvariantCulture),
            "--keywords", string.Join(",", Keywords),
        };
        if (Engine is not "fake") { a.Add("--model"); a.Add(ModelPath); }
        if (!string.IsNullOrWhiteSpace(Language)) { a.Add("--language"); a.Add(Language!); }
        if (ParentPid > 0) { a.Add("--parent-pid"); a.Add(ParentPid.ToString(CultureInfo.InvariantCulture)); }
        return a;
    }

    /// <summary>Environment of the child: telemetry off, Hugging Face offline (no download at run time), UTF-8 pipes.</summary>
    public static IReadOnlyDictionary<string, string> ChildEnvironment { get; } = new Dictionary<string, string>
    {
        ["CACTUS_TELEMETRY"] = "0", ["HF_HUB_OFFLINE"] = "1", ["HF_HUB_DISABLE_TELEMETRY"] = "1",
        ["PYTHONIOENCODING"] = "utf-8", ["PYTHONUTF8"] = "1", ["PYTHONUNBUFFERED"] = "1",
    };
}

/// <summary>A started child process as the sidecar manager sees it (fakes in tests).</summary>
public interface IVoiceMicProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    int? ExitCode { get; }
    event Action<string>? StdoutLine;
    event Action<string>? StderrLine;
    event Action? Exited;
    /// <summary>Kills the process and everything it started.</summary>
    void Kill();
    long? WorkingSetBytes { get; }
    long? PeakWorkingSetBytes { get; }
}

public interface IVoiceMicProcessLauncher
{
    IVoiceMicProcess Start(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment);
}

public enum VoiceMicSidecarState { NotStarted, Starting, Ready, Restarting, Faulted, Stopped }

/// <summary>Where the ready sidecar listens.</summary>
public sealed record VoiceMicEndpoint(string Host, int Port, double? LoadMs, int ProcessId);

public sealed class VoiceMicSidecar : IAsyncDisposable, IDisposable
{
    private readonly VoiceMicSidecarOptions _o;
    private readonly IVoiceMicProcessLauncher _launcher;
    private readonly Func<string, bool> _exists;
    private readonly object _gate = new();
    private IVoiceMicProcess? _proc;
    private Task<VoiceMicEndpoint>? _starting;
    private VoiceMicEndpoint? _endpoint;
    private VoiceMicFault? _fault;
    private VoiceMicSidecarState _state = VoiceMicSidecarState.NotStarted;
    private int _crashes, _restarts, _attempt;
    private bool _disposed;
    private long? _lastPeak;

    public VoiceMicSidecar(VoiceMicSidecarOptions options, IVoiceMicProcessLauncher? launcher = null, Func<string, bool>? fileExists = null)
    {
        _o = options ?? throw new ArgumentNullException(nameof(options));
        VoiceMicKeywords.Validate(_o.Keywords);
        _launcher = launcher ?? new JobObjectProcessLauncher();
        _exists = fileExists ?? File.Exists;
    }

    public VoiceMicSidecarOptions Options => _o;
    public VoiceMicSidecarState State { get { lock (_gate) return _state; } }
    public VoiceMicFault? Fault { get { lock (_gate) return _fault; } }
    public VoiceMicEndpoint? Endpoint { get { lock (_gate) return _endpoint; } }
    public int Restarts { get { lock (_gate) return _restarts; } }
    public int Crashes { get { lock (_gate) return _crashes; } }
    public int? ProcessId { get { lock (_gate) return _proc is { HasExited: false } p ? p.Id : null; } }
    /// <summary>RAM of the running sidecar (working set / peak working set of the process Vaani started), null when not running.</summary>
    public long? WorkingSetBytes { get { lock (_gate) return _proc is { HasExited: false } p ? p.WorkingSetBytes : null; } }
    public long? PeakWorkingSetBytes { get { lock (_gate) return _proc is { HasExited: false } p ? p.PeakWorkingSetBytes ?? _lastPeak : _lastPeak; } }

    /// <summary>Raised after every state change (any thread).</summary>
    public event Action<VoiceMicSidecarState>? StateChanged;

    /// <summary>Starts the sidecar when needed and waits until it is ready. Throws <see cref="VoiceMicException"/> with a typed reason.</summary>
    public Task<VoiceMicEndpoint> EnsureReadyAsync(CancellationToken ct = default)
    {
        Task<VoiceMicEndpoint> t;
        lock (_gate)
        {
            if (_disposed) throw new VoiceMicException(VoiceMicFaultKind.Disposed, "the speech sidecar was closed");
            if (_fault is { } f) throw new VoiceMicException(f.Kind, f.Reason);
            if (_state == VoiceMicSidecarState.Ready && _endpoint is { } ep && _proc is { HasExited: false }) return Task.FromResult(ep);
            _starting ??= StartAsync(restart: false);
            t = _starting;
        }
        return t.WaitAsync(ct);
    }

    /// <summary>Forgets a sticky fault (after the person changed a setting or pressed Check): the next use starts the sidecar again.</summary>
    public void ResetFault()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _fault = null; _crashes = 0;
            if (_state == VoiceMicSidecarState.Faulted) _state = VoiceMicSidecarState.NotStarted;
        }
    }

    /// <summary>Preflight without starting anything: the python, script and model files exist.</summary>
    public VoiceMicFault? Preflight()
    {
        if (string.IsNullOrWhiteSpace(_o.PythonPath) || !_exists(_o.PythonPath))
            return new(VoiceMicFaultKind.PythonMissing, $"python.exe was not found ('{_o.PythonPath}'); set stt.voicemic.python to the python of the voicemic venv");
        if (string.IsNullOrWhiteSpace(_o.ScriptPath) || !_exists(_o.ScriptPath))
            return new(VoiceMicFaultKind.ScriptMissing, $"the sidecar script was not found ('{_o.ScriptPath}')");
        if (_o.Engine is not "fake" && (string.IsNullOrWhiteSpace(_o.ModelPath) || !_exists(_o.ModelPath)))
            return new(VoiceMicFaultKind.ModelMissing, $"the voicemic model file was not found ('{_o.ModelPath}'); run 'voicemic download' once or set stt.voicemic.model");
        return null;
    }

    private async Task<VoiceMicEndpoint> StartAsync(bool restart)
    {
        await Task.Yield();   // never run the start on the caller's (audio) thread
        var pre = Preflight();
        if (pre is not null) throw SetFault(pre);
        IVoiceMicProcess proc;
        int attempt;
        var ready = new TaskCompletionSource<VoiceMicEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderr = new Queue<string>();
        string? fatal = null;
        var sw = Stopwatch.StartNew();
        lock (_gate)
        {
            attempt = ++_attempt;
            SetState(restart ? VoiceMicSidecarState.Restarting : VoiceMicSidecarState.Starting);
        }
        try { proc = _launcher.Start(_o.PythonPath, _o.BuildArguments(), VoiceMicSidecarOptions.ChildEnvironment); }
        catch (Exception e) when (e is not VoiceMicException)
        {
            throw SetFault(new(VoiceMicFaultKind.StartFailed, "the speech sidecar could not be started (" + e.GetType().Name + ": " + Short(e.Message) + ")"));
        }
        proc.StdoutLine += line =>
        {
            var ev = VoiceMicProtocol.Parse(line);
            if (ev is { Type: "ready", Port: > 0 }) ready.TrySetResult(ev);
            else if (ev is { Type: "fatal" }) fatal = Short(ev.Message);
        };
        proc.StderrLine += line => { lock (stderr) { stderr.Enqueue(line); while (stderr.Count > 6) stderr.Dequeue(); } };
        proc.Exited += () => ready.TrySetException(new InvalidOperationException("exited"));
        lock (_gate)
        {
            if (_disposed) { SafeKill(proc); throw new VoiceMicException(VoiceMicFaultKind.Disposed, "the speech sidecar was closed"); }
            _proc = proc;
        }
        VaaniLog.Info("stt.sidecar", new { @event = restart ? "restart" : "start", pid = proc.Id, attempt, engine = _o.Engine, threads = _o.Threads, keywords = _o.Keywords.Count });
        if (proc.HasExited) ready.TrySetException(new InvalidOperationException("exited"));

        VoiceMicEvent ok;
        try { ok = await ready.Task.WaitAsync(_o.ReadyTimeout).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            SafeKill(proc);
            throw SetFault(new(VoiceMicFaultKind.ReadyTimeout, $"the speech sidecar was not ready within {_o.ReadyTimeout.TotalSeconds:0} s and was stopped"));
        }
        catch (InvalidOperationException)
        {
            await Task.Delay(50).ConfigureAwait(false);   // let the last stderr / stdout lines arrive
            string tail; lock (stderr) tail = stderr.Count == 0 ? "" : stderr.Last();
            var why = fatal ?? (tail.Length > 0 ? Short(tail) : "no message");
            throw SetFault(new(VoiceMicFaultKind.ExitedBeforeReady, $"the speech sidecar stopped before it was ready (exit code {Code(proc)}): {why}"));
        }

        var endpoint = new VoiceMicEndpoint("127.0.0.1", ok.Port!.Value, ok.LoadMs, proc.Id);
        lock (_gate)
        {
            if (_disposed) { SafeKill(proc); throw new VoiceMicException(VoiceMicFaultKind.Disposed, "the speech sidecar was closed"); }
            _endpoint = endpoint; _starting = null;
            SetState(VoiceMicSidecarState.Ready);
        }
        proc.Exited += () => OnExited(proc);
        if (proc.HasExited) OnExited(proc);
        VaaniLog.Info("stt.sidecar", new { @event = "ready", pid = proc.Id, attempt, load_ms = ok.LoadMs, startup_ms = sw.ElapsedMilliseconds, port = ok.Port });
        return endpoint;
    }

    private void OnExited(IVoiceMicProcess proc)
    {
        bool restart;
        lock (_gate)
        {
            if (!ReferenceEquals(_proc, proc) || _disposed || _state != VoiceMicSidecarState.Ready) return;
            _lastPeak = proc.PeakWorkingSetBytes ?? _lastPeak;
            _crashes++;
            _endpoint = null; _proc = null;
            restart = _crashes == 1;
            VaaniLog.Warn("stt.sidecar", new { @event = "crash", pid = proc.Id, exit_code = proc.ExitCode, crashes = _crashes });
            if (restart) { _restarts++; _starting = StartAsync(restart: true); }
        }
        try { proc.Dispose(); } catch (Exception) { }
        if (restart)
        {
            Task<VoiceMicEndpoint>? t; lock (_gate) t = _starting;
            _ = t?.ContinueWith(static x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        else SetFault(new(VoiceMicFaultKind.Crashed, $"the speech sidecar stopped unexpectedly again (exit code {Code(proc)}) after its one restart"));
    }

    private VoiceMicException SetFault(VoiceMicFault f)
    {
        lock (_gate)
        {
            if (!_disposed) { _fault = f; _starting = null; _endpoint = null; SetState(VoiceMicSidecarState.Faulted); }
            if (_proc is { } p && f.Kind is not VoiceMicFaultKind.Crashed) { SafeKill(p); _proc = null; }
        }
        VaaniLog.Warn("stt.sidecar", new { @event = "fault", kind = f.Kind.ToString() });
        return new VoiceMicException(f.Kind, f.Reason);
    }

    // under _gate
    private void SetState(VoiceMicSidecarState s)
    {
        if (_state == s) return;
        _state = s;
        var h = StateChanged;
        if (h is not null) ThreadPool.QueueUserWorkItem(_ => { try { h(s); } catch (Exception) { } });
    }

    private static string Code(IVoiceMicProcess p) { try { return p.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "?"; } catch (Exception) { return "?"; } }
    private static string Short(string? s) { s = (s ?? "").Trim(); return s.Length > 300 ? s[..300] : s; }

    private void SafeKill(IVoiceMicProcess p)
    {
        try { _lastPeak = p.PeakWorkingSetBytes ?? _lastPeak; } catch (Exception) { }
        try { if (!p.HasExited) p.Kill(); } catch (Exception) { }
        try { p.Dispose(); } catch (Exception) { }
    }

    /// <summary>Stops the sidecar this object started (and its process tree). Idempotent.</summary>
    public void Dispose()
    {
        IVoiceMicProcess? p;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            p = _proc; _proc = null; _endpoint = null; _starting = null;
            SetState(VoiceMicSidecarState.Stopped);
        }
        if (p is not null)
        {
            var pid = p.Id;
            SafeKill(p);
            VaaniLog.Info("stt.sidecar", new { @event = "stop", pid });
        }
    }

    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}

/// <summary>
/// Real launcher: python.exe with redirected pipes, no window, assigned to a job object with KILL_ON_JOB_CLOSE (the job handle is held by this
/// process, so the child tree dies when Vaani exits in any way). Kill() kills the job and the process tree.
/// </summary>
public sealed class JobObjectProcessLauncher : IVoiceMicProcessLauncher
{
    public IVoiceMicProcess Start(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(fileName) is { Length: > 0 } d && Directory.Exists(d) ? d : AppContext.BaseDirectory,
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        foreach (var kv in environment) psi.Environment[kv.Key] = kv.Value;
        var job = JobHandle.Create();
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        try
        {
            if (!p.Start()) throw new InvalidOperationException("the process did not start");
        }
        catch
        {
            p.Dispose(); job?.Dispose();
            throw;
        }
        job?.Assign(p);
        return new RealProcess(p, job);
    }

    private sealed class RealProcess : IVoiceMicProcess
    {
        private readonly Process _p;
        private readonly JobHandle? _job;
        private readonly int _id;
        private int _disposed;
        public RealProcess(Process p, JobHandle? job)
        {
            _p = p; _job = job; _id = p.Id;
            p.OutputDataReceived += (_, e) => { if (e.Data is { } l) StdoutLine?.Invoke(l); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is { } l) StderrLine?.Invoke(l); };
            p.Exited += (_, _) => Exited?.Invoke();
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
        }
        public int Id => _id;
        public bool HasExited { get { try { return _p.HasExited; } catch (Exception) { return true; } } }
        public int? ExitCode { get { try { return _p.HasExited ? _p.ExitCode : null; } catch (Exception) { return null; } } }
        public event Action<string>? StdoutLine;
        public event Action<string>? StderrLine;
        public event Action? Exited;
        public long? WorkingSetBytes { get { try { _p.Refresh(); return ChildTreeSum(p => p.WorkingSet64); } catch (Exception) { return null; } } }
        public long? PeakWorkingSetBytes { get { try { _p.Refresh(); return ChildTreeSum(p => p.PeakWorkingSet64); } catch (Exception) { return null; } } }

        // a venv's python.exe is a small launcher that runs the real interpreter as its child: the RAM is the sum over the job's processes
        private long ChildTreeSum(Func<Process, long> f)
        {
            long sum = f(_p);
            foreach (var id in _job?.ProcessIds() ?? Array.Empty<int>())
            {
                if (id == _id) continue;
                try { using var c = Process.GetProcessById(id); sum += f(c); } catch (Exception) { }
            }
            return sum;
        }

        public void Kill()
        {
            try { _job?.Terminate(); } catch (Exception) { }
            try { if (!_p.HasExited) _p.Kill(entireProcessTree: true); } catch (Exception) { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { _p.StandardInput.Close(); } catch (Exception) { }
            _p.Dispose();
            _job?.Dispose();   // KILL_ON_JOB_CLOSE: anything still in the job ends here
        }
    }
}

/// <summary>A Windows job object with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE. Null on failure (the --parent-pid watch still applies).</summary>
internal sealed class JobHandle : IDisposable
{
    private IntPtr _h;
    private JobHandle(IntPtr h) => _h = h;

    public static JobHandle? Create()
    {
        try
        {
            var h = CreateJobObject(IntPtr.Zero, null);
            if (h == IntPtr.Zero) return null;
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = 0x2000 } };
            var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(h, 9 /* JobObjectExtendedLimitInformation */, ptr, (uint)size)) { CloseHandle(h); return null; }
            }
            finally { Marshal.FreeHGlobal(ptr); }
            return new JobHandle(h);
        }
        catch (Exception) { return null; }
    }

    public void Assign(Process p) { try { AssignProcessToJobObject(_h, p.Handle); } catch (Exception) { } }

    public void Terminate() { if (_h != IntPtr.Zero) TerminateJobObject(_h, 1); }

    public int[] ProcessIds()
    {
        if (_h == IntPtr.Zero) return Array.Empty<int>();
        const int max = 32;
        var size = 8 + max * IntPtr.Size;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryInformationJobObject(_h, 3 /* JobObjectBasicProcessIdList */, buf, (uint)size, IntPtr.Zero)) return Array.Empty<int>();
            var n = Math.Min(Marshal.ReadInt32(buf, 4), max);
            var ids = new int[n];
            for (var i = 0; i < n; i++) ids[i] = (int)Marshal.ReadIntPtr(buf, 8 + i * IntPtr.Size);
            return ids;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _h, IntPtr.Zero);
        if (h != IntPtr.Zero) CloseHandle(h);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS { public ulong a, b, c, d, e, f; }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length, IntPtr returned);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
}
