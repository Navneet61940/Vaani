using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using VAANI.App.Composition;
using VAANI.Diagnostics;
using VAANI.Diagnostics.Probes;
using VAANI.Storage;

namespace VAANI.Shell.Startup;

/// <summary>
/// Process-wide diagnostics set-up (docs/DIAGNOSTICS.md). <see cref="Initialize"/> configures the rolling log writer, the redaction (the Windows
/// SecretRedactor is plugged in here) and the core probes; it is idempotent. <see cref="Service"/> is what Settings > Diagnostics and the CLI use;
/// the runtime probes (audio, speech, voices, settings, audit) are added to <see cref="Registry"/> by the runtime factory, or by
/// <see cref="RegisterOfflineProbes"/> in the headless CLI where no runtime exists.
/// </summary>
public static class DiagnosticsBootstrap
{
    private static readonly object Gate = new();
    private static bool _initialized;
    private static RollingJsonLogWriter? _writer;
    private static DiagnosticsService? _service;
    private static Dictionary<string, string> _settingsCache = new();
    private static DateTime _settingsCacheAt = DateTime.MinValue;

    /// <summary>The registry the probes live in (shared with VAANI.Wiring).</summary>
    public static DiagnosticsRegistry Registry => DiagnosticsRegistry.Default;

    /// <summary>The ONE diagnostics service for this process (health check, export plan, export).</summary>
    public static IDiagnosticsService Service
    {
        get
        {
            // DX lead fix: reading the service must NOT start the log writer, restore support mode from the stored settings or purge voice takes
            // (that touched the real profile from unit tests). The app calls Initialize() at start-up before any view exists; anything that reads
            // Service earlier (tests, selftests) gets a passive service: core probes only, no writer.
            lock (Gate)
            {
                if (_service is null)
                {
                    RegisterCoreProbes(null);
                    _service = new DiagnosticsService(Registry, new DiagnosticsServiceOptions { Writer = null, LogsDirectory = DiagnosticsPaths.Logs, AppVersion = AppVersion });
                }
                return _service;
            }
        }
    }

    private static void RegisterCoreProbes(RollingJsonLogWriter? writer)
    {
        var registry = Registry;
        registry.Add(new SystemProbe());
        registry.Add(new VersionProbe());
        registry.Add(new DiagnosticsStateProbe(writer, () => DiagnosticsPaths.Logs, VoiceTakeStore.Default));
        registry.Add(new NetworkProbe());
    }

    /// <summary>The process log writer (null before <see cref="Initialize"/> or when logging could not start).</summary>
    public static RollingJsonLogWriter? Writer { get { lock (Gate) return _writer; } }

    /// <summary>Version shown in app.start and in the zip: informational version of the executable, else the assembly version.</summary>
    public static string AppVersion
    {
        get
        {
            var a = Assembly.GetEntryAssembly() ?? typeof(DiagnosticsBootstrap).Assembly;
            return a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? a.GetName().Version?.ToString() ?? "unknown";
        }
    }

    /// <summary>Configures logging, redaction and the core probes once. <paramref name="writeLogs"/> false = the process reads and exports only (the headless CLI
    /// still writes its own small log file so a failed export is visible, but never rolls other files away).</summary>
    public static void Initialize(bool writeLogs = true)
    {
        lock (Gate)
        {
            if (_initialized) return;
            _initialized = true;
            try { LogRedaction.AddRedactor(VAANI.Security.SecretRedactor.Redact); } catch (Exception) { /* built-in rules still apply */ }
            if (writeLogs)
            {
                try
                {
                    _writer = new RollingJsonLogWriter(DiagnosticsPaths.Logs);
                    VaaniLog.Configure(_writer);
                }
                catch (Exception) { _writer = null; }   // the Health check reports the log folder problem (DiagnosticsStateProbe)
            }
            RestoreSupportMode();
            try { VoiceTakeStore.Default.PurgeWhenOff(); } catch (Exception) { }

            RegisterCoreProbes(_writer);
            _service = new DiagnosticsService(Registry, new DiagnosticsServiceOptions { Writer = _writer, LogsDirectory = DiagnosticsPaths.Logs, AppVersion = AppVersion });
        }
    }

    /// <summary>Adds the probes that need no running runtime (CLI): settings and audit read from the database, audio / speech / voices from the machine.</summary>
    public static void RegisterOfflineProbes()
    {
        var paths = VaaniPaths.Default();
        VAANI.Wiring.Diagnostics.DiagnosticsWiring.RegisterOfflineProbes(Registry, paths.DatabasePath);
    }

    /// <summary>Support mode survives a restart only while its stored UTC expiry (setting diagnostics.supportMode.untilUtc) is in the future.</summary>
    public static void RestoreSupportMode()
    {
        try
        {
            var raw = StoredSetting(SupportMode.SettingKey);
            if (!string.IsNullOrWhiteSpace(raw) && DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var until))
                SupportMode.Set(until);
            else SupportMode.Set(null);
        }
        catch (Exception) { SupportMode.Set(null); }
    }

    /// <summary>One stored setting, read straight from the database (read only, cached for 5 s, never creates the database). Null = unset or unreadable.</summary>
    public static string? StoredSetting(string key)
    {
        try
        {
            lock (Gate)
            {
                if (DateTime.UtcNow - _settingsCacheAt > TimeSpan.FromSeconds(5))
                {
                    var path = VaaniPaths.Default().DatabasePath;
                    var map = new Dictionary<string, string>();
                    if (File.Exists(path))
                    {
                        var all = Task.Run(() => new SettingsRepository(new VaaniDatabase(path)).GetAllAsync()).GetAwaiter().GetResult();
                        foreach (var kv in all) map[kv.Key] = kv.Value;
                    }
                    _settingsCache = map; _settingsCacheAt = DateTime.UtcNow;
                }
                return _settingsCache.TryGetValue(key, out var v) ? v : null;
            }
        }
        catch (Exception) { return null; }
    }

    /// <summary>Flushes and closes the log (app exit).</summary>
    public static void Shutdown()
    {
        RollingJsonLogWriter? w;
        lock (Gate) { w = _writer; }
        try { w?.FlushAsync(TimeSpan.FromSeconds(2)).Wait(TimeSpan.FromSeconds(3)); } catch (Exception) { }
        try { w?.Dispose(); } catch (Exception) { }
    }
}
