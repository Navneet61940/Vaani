using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows.Threading;
using VAANI.Diagnostics;

namespace VAANI.Shell.Startup;

/// <summary>Crash handlers, the crash marker, app.start / app.stop and the performance counters (UI stall heartbeat, memory every 5 minutes).</summary>
public sealed class DiagnosticsRuntime : IDisposable
{
    public const int StallThresholdMs = 200;
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan MemoryInterval = TimeSpan.FromMinutes(5);

    private readonly Stopwatch _uptime = Stopwatch.StartNew();
    private DispatcherTimer? _heartbeat;
    private long _lastBeat;
    private Timer? _memory;
    private bool _handlersInstalled;

    /// <summary>Logs app.start (version, build, exe, os, argument KINDS) and, when the last run ended in a crash, app.previous_crash.</summary>
    public void LogStart(string[] args)
    {
        try
        {
            var previous = ConsumeCrashMarker();
            if (previous is not null) VaaniLog.Warn("app.previous_crash", previous);
            VaaniLog.Info("app.start", new
            {
                version = DiagnosticsBootstrap.AppVersion, exe = Environment.ProcessPath, os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                dotnet = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, culture = CultureInfo.CurrentCulture.Name,
                arg_kinds = args.Where(a => a.StartsWith("--", StringComparison.Ordinal)).Select(a => a.Split('=')[0]).ToArray(),
                support_mode = SupportMode.IsOn, data_root_overridden = Environment.GetEnvironmentVariable(DiagnosticsPaths.DataDirEnv) is { Length: > 0 },
            });
            LogMemory();
        }
        catch (Exception) { /* logging never throws */ }
    }

    public void LogStop()
    {
        try { VaaniLog.Info("app.stop", new { uptime_ms = _uptime.ElapsedMilliseconds }); } catch (Exception) { }
    }

    // ------------------------------------------------------------------ crash handlers

    public void InstallCrashHandlers(System.Windows.Application app)
    {
        if (_handlersInstalled) return;
        _handlersInstalled = true;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => OnCrash("appdomain", e.ExceptionObject as Exception, e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) => OnCrash("unobserved_task", e.Exception, false);
        app.DispatcherUnhandledException += (_, e) => OnCrash("dispatcher", e.Exception, true);   // not marked handled: behaviour is unchanged, it is only recorded
    }

    private static void OnCrash(string source, Exception? ex, bool fatal)
    {
        try
        {
            VaaniLog.Fatal("crash.unhandled", new { source, fatal }, ex);
            if (fatal) WriteCrashMarker(source, ex);
            DiagnosticsBootstrap.Writer?.FlushAsync(TimeSpan.FromSeconds(2)).Wait(TimeSpan.FromSeconds(3));   // the process may be ending: get the line to disk
        }
        catch (Exception) { /* a crash handler never throws */ }
    }

    private static void WriteCrashMarker(string source, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(DiagnosticsPaths.Logs);
            var o = new JsonObject { ["t"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), ["source"] = source, ["type"] = ex?.GetType().FullName };
            File.WriteAllText(DiagnosticsPaths.CrashMarker, o.ToJsonString(), new UTF8Encoding(false));
        }
        catch (Exception) { }
    }

    /// <summary>Reads and removes logs\crash.marker. Returns the fields for app.previous_crash, or null when the last run ended normally.</summary>
    public static object? ConsumeCrashMarker()
    {
        try
        {
            var path = DiagnosticsPaths.CrashMarker;
            if (!File.Exists(path)) return null;
            string? t = null, type = null, source = null;
            try
            {
                var n = JsonNode.Parse(File.ReadAllText(path));
                t = n?["t"]?.GetValue<string>(); type = n?["type"]?.GetValue<string>(); source = n?["source"]?.GetValue<string>();
            }
            catch (Exception) { /* an unreadable marker still means "the last run crashed" */ }
            try { File.Delete(path); } catch (Exception) { }
            return new { marker_time = t, type, source };
        }
        catch (Exception) { return null; }
    }

    // ------------------------------------------------------------------ performance counters

    /// <summary>Starts the UI stall heartbeat (a dispatcher timer every 100 ms: a gap above 200 ms beyond the interval is logged as perf.ui_stall) and the 5-minute memory sample.</summary>
    public void StartPerfCounters(Dispatcher dispatcher)
    {
        try
        {
            _lastBeat = Stopwatch.GetTimestamp();
            _heartbeat = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = HeartbeatInterval };
            _heartbeat.Tick += (_, _) =>
            {
                var now = Stopwatch.GetTimestamp();
                var gap = Stopwatch.GetElapsedTime(_lastBeat, now).TotalMilliseconds - HeartbeatInterval.TotalMilliseconds;
                _lastBeat = now;
                if (gap > StallThresholdMs) VaaniLog.Warn("perf.ui_stall", new { stall_ms = (long)gap });
            };
            _heartbeat.Start();
            _memory = new Timer(_ => LogMemory(), null, MemoryInterval, MemoryInterval);
        }
        catch (Exception) { /* performance counters are optional */ }
    }

    private static void LogMemory()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            VaaniLog.Info("perf.memory", new
            {
                working_set_mb = p.WorkingSet64 / 1048576, private_mb = p.PrivateMemorySize64 / 1048576, gc_heap_mb = GC.GetTotalMemory(false) / 1048576,
                threads = p.Threads.Count, handles = p.HandleCount,
            });
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        try { _heartbeat?.Stop(); } catch (Exception) { }
        try { _memory?.Dispose(); } catch (Exception) { }
    }
}
