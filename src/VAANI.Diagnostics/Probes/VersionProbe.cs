// version.json: Vaani version / informational version (build), install folder (redacted), data root (redacted).
// diagnostics.json: the logger's own state (log folder writable, files, bytes, dropped lines) and support mode.
using System.Reflection;
using System.Text.Json.Nodes;

namespace VAANI.Diagnostics.Probes;

public sealed class VersionProbe : ProbeBase
{
    public override string Name => "version";
    private readonly Assembly? _assembly;
    public VersionProbe(Assembly? assembly = null) => _assembly = assembly;

    protected override Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var a = _assembly ?? Assembly.GetEntryAssembly() ?? typeof(VersionProbe).Assembly;
        var o = new JsonObject
        {
            ["app"] = a.GetName().Name,
            ["version"] = a.GetName().Version?.ToString(),
            ["informational_version"] = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            ["install_folder"] = LogRedaction.Apply(AppContext.BaseDirectory),
            ["data_root"] = LogRedaction.Apply(DiagnosticsPaths.Root),
            ["data_dir_override"] = Environment.GetEnvironmentVariable(DiagnosticsPaths.DataDirEnv) is { Length: > 0 },
            ["process_id"] = Environment.ProcessId,
            ["is_64bit_process"] = Environment.Is64BitProcess,
        };
        try
        {
            var path = a.Location;
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) o["build_time_utc"] = File.GetLastWriteTimeUtc(path).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        }
        catch (Exception) { /* a single-file app has no Location */ }
        o["payload"] = PayloadFacts(_installDir ?? AppContext.BaseDirectory, _logsDir ?? DiagnosticsPaths.Logs);
        return Task.FromResult(new ProbeOutcome(o, Array.Empty<HealthItem>()));
    }

    private readonly string? _installDir, _logsDir;

    /// <param name="installDir">Folder with payload-manifest.json (tests). Null = the app folder.</param>
    /// <param name="logsDir">Folder with payload-verify-result.json (tests). Null = the data root's logs.</param>
    public VersionProbe(Assembly? assembly, string? installDir, string? logsDir) : this(assembly) { _installDir = installDir; _logsDir = logsDir; }

    /// <summary>The installer's offline payload: payload-manifest.json next to Vaani.exe (id, file name, destination kind, bytes, sha256 per file)
    /// and the installer's check of it (logs\payload-verify-result.json: state, count, failed ids). Known fields only, never a full path.</summary>
    public static JsonObject PayloadFacts(string installDir, string logsDir)
    {
        var r = new JsonObject();
        try
        {
            var mf = Path.Combine(installDir, "payload-manifest.json");
            if (!File.Exists(mf)) r["manifest"] = "absent";
            else
            {
                var m = JsonNode.Parse(File.ReadAllText(mf)) as JsonObject;
                var files = new JsonArray();
                foreach (var f in (m?["files"] as JsonArray) ?? new JsonArray())
                    files.Add(new JsonObject
                    {
                        ["id"] = f?["id"]?.GetValue<string>(), ["file"] = Path.GetFileName(f?["path"]?.GetValue<string>() ?? ""), ["dest"] = f?["dest"]?.GetValue<string>(),
                        ["bytes"] = f?["bytes"]?.GetValue<long>(), ["sha256"] = f?["sha256"]?.GetValue<string>(),
                    });
                r["manifest"] = "present";
                r["vaani_version"] = m?["vaani_version"]?.GetValue<string>();
                r["built_utc"] = m?["built_utc"]?.GetValue<string>();
                r["total_bytes"] = m?["total_bytes"]?.GetValue<long>();
                r["llama_cpp"] = m?["llama_cpp"]?.DeepClone();
                r["voicemic"] = m?["voicemic"]?.DeepClone();
                r["files"] = files;
            }
        }
        catch (Exception e) { r["manifest_error"] = e.GetType().Name; }
        try
        {
            var vf = Path.Combine(logsDir, "payload-verify-result.json");
            if (File.Exists(vf) && new FileInfo(vf).Length < 16384 && JsonNode.Parse(File.ReadAllText(vf)) is JsonObject v)
                r["installer_check"] = new JsonObject
                {
                    ["state"] = v["state"]?.GetValue<string>(), ["checked"] = v["checked"]?.GetValue<int>(), ["at"] = v["at"]?.GetValue<string>(),
                    ["failed"] = v["failed"] is JsonArray fa ? new JsonArray(fa.Select(x => (JsonNode?)JsonValue.Create(x?.ToString())).ToArray()) : new JsonArray(),
                };
            else r["installer_check"] = "not_run";
        }
        catch (Exception e) { r["installer_check_error"] = e.GetType().Name; }
        return r;
    }
}

/// <summary>The logger's own state. Health ids: logs, support_mode.</summary>
public sealed class DiagnosticsStateProbe : ProbeBase
{
    public override string Name => "diagnostics";
    private readonly RollingJsonLogWriter? _writer;
    private readonly Func<string> _logsDir;
    private readonly IVoiceTakeStore? _takes;

    public DiagnosticsStateProbe(RollingJsonLogWriter? writer = null, Func<string>? logsDirectory = null, IVoiceTakeStore? takes = null)
    {
        _writer = writer; _logsDir = logsDirectory ?? (() => writer?.Directory ?? DiagnosticsPaths.Logs); _takes = takes;
    }

    protected override Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var health = new List<HealthItem>();
        var dir = _logsDir();
        var o = new JsonObject { ["log_folder"] = LogRedaction.Apply(dir) };

        // can the folder be written? (create + delete a probe file)
        string? writeProblem = null;
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N")[..8]);
            File.WriteAllText(probe, "x"); File.Delete(probe);
        }
        catch (Exception e) { writeProblem = e.GetType().Name + ": " + LogRedaction.Apply(e.Message); }
        o["writable"] = writeProblem is null;
        if (writeProblem is not null) o["write_error"] = writeProblem;
        try
        {
            var files = Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles(RollingJsonLogWriter.FilePrefix + "*" + RollingJsonLogWriter.FileExtension) : Array.Empty<FileInfo>();
            o["log_files"] = files.Length; o["log_bytes"] = files.Sum(f => f.Length);
        }
        catch (Exception e) { o["files_error"] = e.GetType().Name; }
        if (_writer is not null)
        {
            o["writer_disabled"] = _writer.IsDisabled; o["writer_error"] = _writer.LastError; o["dropped_lines"] = _writer.DroppedCount; o["min_level"] = _writer.MinLevel.ToString();
        }
        var problem = writeProblem ?? (_writer is { IsDisabled: true } ? "the logger stopped after a disk error: " + _writer.LastError : null);
        health.Add(problem is null
            ? new HealthItem("logs", HealthStatus.Green, "health.logs.title", "log folder is writable: " + LogRedaction.Apply(dir))
            : new HealthItem("logs", HealthStatus.Red, "health.logs.title", problem, "health.logs.fix"));

        var until = SupportMode.ExpiresUtc;
        o["support_mode"] = new JsonObject { ["on"] = until is not null, ["until_utc"] = until?.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), ["voice_takes_kept"] = _takes?.List().Count };
        health.Add(until is null
            ? new HealthItem("support_mode", HealthStatus.Green, "health.support_mode.title", "support mode is off: no recognised text and no audio is kept")
            : new HealthItem("support_mode", HealthStatus.Amber, "health.support_mode.title", "support mode is ON until " + until.Value.ToString("yyyy-MM-dd HH:mm 'UTC'") + ": recognised text and voice takes are kept", "health.support_mode.fix"));
        return Task.FromResult(new ProbeOutcome(o, health));
    }
}
