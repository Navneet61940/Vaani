// IDiagnosticsService: health check + the diagnostics zip (logs re-redacted, every probe's JSON, health.json, README.txt, manifest.json,
// optional support/ entries) with the redaction self-check: any finding deletes the zip and lists entry + rule + line.
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VAANI.Diagnostics.Probes;

namespace VAANI.Diagnostics;

public sealed class DiagnosticsServiceOptions
{
    /// <summary>Folder of the .jsonl logs (default <see cref="DiagnosticsPaths.Logs"/>).</summary>
    public string? LogsDirectory { get; init; }
    public string? VoiceTakesDirectory { get; init; }
    /// <summary>The process logger: flushed before the export and the target of <see cref="IDiagnosticsService.MinLevel"/>.</summary>
    public RollingJsonLogWriter? Writer { get; init; }
    public TimeSpan HealthTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public string AppVersion { get; init; } = "";
}

public sealed class DiagnosticsService : IDiagnosticsService
{
    public const string SupportTextEntry = "support/support-text.jsonl";
    private readonly DiagnosticsRegistry _registry;
    private readonly DiagnosticsServiceOptions _o;
    private KLogLevel _minLevel = KLogLevel.Info;

    public DiagnosticsService(DiagnosticsRegistry registry, DiagnosticsServiceOptions? options = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _o = options ?? new DiagnosticsServiceOptions();
    }

    public string LogFolder => _o.LogsDirectory ?? _o.Writer?.Directory ?? DiagnosticsPaths.Logs;
    private string TakesFolder => _o.VoiceTakesDirectory ?? Path.Combine(LogFolder, "voice-takes");

    public KLogLevel MinLevel
    {
        get => _o.Writer?.MinLevel ?? _minLevel;
        set { _minLevel = value; if (_o.Writer is not null) _o.Writer.MinLevel = value; }
    }

    // ------------------------------------------------------------------ plan

    public ExportPlan PlanExport()
    {
        var entries = new List<string> { "README.txt", "manifest.json", "health.json" };
        foreach (var p in _registry.Probes)
        {
            if (p is IDiagnosticProbeInfo info) entries.AddRange(info.EntryNames);
            else entries.Add(p.Name + ".json");
        }
        var logs = LogFiles();
        long bytes = 0;
        foreach (var f in logs) { entries.Add("logs/" + f.Name); bytes += f.Length; }
        var takes = Takes();
        var hasText = false;
        try { hasText = logs.Any(f => FileContainsSupportLine(f.FullName)); } catch (Exception) { }
        return new ExportPlan(entries.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), logs.Count, bytes, takes.Count, hasText, SupportMode.IsOn);
    }

    private List<FileInfo> LogFiles()
    {
        try
        {
            var dir = LogFolder;
            if (!Directory.Exists(dir)) return new List<FileInfo>();
            return new DirectoryInfo(dir).GetFiles(RollingJsonLogWriter.FilePrefix + "*" + RollingJsonLogWriter.FileExtension).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
        }
        catch (Exception) { return new List<FileInfo>(); }
    }

    private List<FileInfo> Takes()
    {
        try
        {
            var dir = TakesFolder;
            if (!Directory.Exists(dir)) return new List<FileInfo>();
            return new DirectoryInfo(dir).GetFiles("take-*.wav").OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
        }
        catch (Exception) { return new List<FileInfo>(); }
    }

    private static bool FileContainsSupportLine(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, Encoding.UTF8);
        string? line;
        while ((line = r.ReadLine()) is not null) if (IsSupportLine(line)) return true;
        return false;
    }

    private static bool IsSupportLine(string line) => line.Contains("\"support\":true", StringComparison.Ordinal);

    // ------------------------------------------------------------------ health

    public async Task<IReadOnlyList<HealthItem>> RunHealthCheckAsync(CancellationToken ct = default)
    {
        var results = await RunProbesAsync(new ProbeContext(_o.HealthTimeout, ForExport: false), ct).ConfigureAwait(false);
        var items = results.SelectMany(r => r.Health).ToList();
        VaaniLog.Info("diag.health", new
        {
            probes = results.Count, items = items.Count,
            red = items.Count(i => i.Status == HealthStatus.Red), amber = items.Count(i => i.Status == HealthStatus.Amber),
        });
        return items;
    }

    private async Task<IReadOnlyList<ProbeResult>> RunProbesAsync(ProbeContext context, CancellationToken ct)
    {
        var probes = _registry.Probes;
        var tasks = probes.Select(async p =>
        {
            try { return await p.RunAsync(context, ct).ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var msg = e.GetType().Name + ": " + LogRedaction.Apply(e.Message);
                return new ProbeResult(p.Name + ".json", new JsonObject { ["probe"] = p.Name, ["error"] = msg }, new[]
                {
                    new HealthItem("probe_error", HealthStatus.Amber, "health.probe_error.title", "probe '" + p.Name + "': " + msg, "health.probe_error.fix"),
                }, 0, msg);
            }
        }).ToArray();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ export

    public async Task<ExportResult> ExportAsync(ExportOptions options, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        string? partial = null;
        try
        {
            if (options is null || string.IsNullOrWhiteSpace(options.OutputZipPath)) return Fail("no output path was given");
            var target = Path.GetFullPath(options.OutputZipPath);
            if (!target.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return Fail("the output file must end with .zip");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            partial = target + ".partial";
            if (File.Exists(partial)) File.Delete(partial);

            if (_o.Writer is not null) await _o.Writer.FlushAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            var probeResults = await RunProbesAsync(new ProbeContext(options.ProbeTimeout, ForExport: true), ct).ConfigureAwait(false);
            var entries = BuildEntries(options, probeResults, ct);

            using (var fs = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                var manifest = new JsonArray();
                foreach (var e in entries)
                {
                    manifest.Add(new JsonObject { ["name"] = e.Name, ["size"] = e.Bytes.Length, ["sha256"] = Sha256(e.Bytes) });
                }
                var meta = new JsonObject
                {
                    ["created_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                    ["vaani_version"] = _o.AppVersion,
                    ["include_voice_takes"] = options.IncludeVoiceTakes,
                    ["include_support_text"] = options.IncludeSupportText,
                    ["support_mode_on"] = SupportMode.IsOn,
                    ["entries"] = manifest,
                };
                var manifestBytes = Utf8(LogRedaction.Apply(meta.ToJsonString(Pretty)));
                entries.Add(new ZipItem("manifest.json", manifestBytes));
                foreach (var e in entries)
                {
                    var z = zip.CreateEntry(e.Name, CompressionLevel.Optimal);
                    using var s = z.Open();
                    s.Write(e.Bytes, 0, e.Bytes.Length);
                }
            }

            var findings = ZipRedactionCheck.Check(partial);
            if (findings.Count > 0)
            {
                try { File.Delete(partial); } catch (Exception) { }
                VaaniLog.Error("diag.export", new { outcome = "blocked", findings = findings.Count, rules = findings.Select(f => f.Rule).Distinct().ToArray() });
                return new ExportResult(false, null, Array.Empty<string>(), findings, "the redaction self-check found secret-like text; the zip was deleted", 0);
            }
            if (File.Exists(target)) File.Delete(target);
            File.Move(partial, target);
            partial = null;
            var size = new FileInfo(target).Length;
            var names = entries.Select(e => e.Name).ToList();
            VaaniLog.Info("diag.export", new { outcome = "ok", entries = names.Count, bytes = size, ms = sw.ElapsedMilliseconds });
            return new ExportResult(true, target, names, Array.Empty<RedactionFinding>(), null, size);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDelete(partial);
            return Fail("the export was cancelled");
        }
        catch (Exception e)
        {
            TryDelete(partial);
            VaaniLog.Error("diag.export", new { outcome = "error" }, e);
            return Fail(e.GetType().Name + ": " + LogRedaction.Apply(e.Message));
        }

        static ExportResult Fail(string why) => new(false, null, Array.Empty<string>(), Array.Empty<RedactionFinding>(), why, 0);
        static void TryDelete(string? p) { try { if (p is not null && File.Exists(p)) File.Delete(p); } catch (Exception) { } }
    }

    private sealed record ZipItem(string Name, byte[] Bytes);

    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private List<ZipItem> BuildEntries(ExportOptions options, IReadOnlyList<ProbeResult> probeResults, CancellationToken ct)
    {
        var list = new List<ZipItem>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "README.txt", "manifest.json", "health.json" };

        // probes
        foreach (var r in probeResults)
        {
            var name = SafeEntryName(r.EntryName);
            if (!used.Add(name)) continue;
            list.Add(new ZipItem(name, Utf8(RedactJson(r.Data))));
        }

        // health
        var health = new JsonArray(probeResults.SelectMany(r => r.Health).Select(h => (JsonNode?)new JsonObject
        {
            ["id"] = h.Id, ["status"] = h.Status.ToString(), ["title_key"] = h.TitleKey, ["detail"] = h.Detail, ["fix_key"] = h.FixKey,
        }).ToArray());
        list.Add(new ZipItem("health.json", Utf8(RedactJson(health))));

        // logs (re-redacted line by line; support lines only when the person asked for them)
        var supportLines = new List<string>();
        foreach (var f in LogFiles())
        {
            ct.ThrowIfCancellationRequested();
            var sb = new StringBuilder();
            try
            {
                using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var rd = new StreamReader(fs, Encoding.UTF8);
                string? line;
                while ((line = rd.ReadLine()) is not null)
                {
                    if (line.Length == 0) continue;
                    var support = IsSupportLine(line);
                    if (support && !options.IncludeSupportText) continue;
                    var clean = LogRedaction.Apply(line);
                    sb.Append(clean).Append('\n');
                    if (support) supportLines.Add(clean);
                }
            }
            catch (Exception e) { sb.Append("{\"ev\":\"export.log_unreadable\",\"f\":{\"file\":\"").Append(f.Name).Append("\",\"error\":\"").Append(e.GetType().Name).Append("\"}}\n"); }
            list.Add(new ZipItem("logs/" + f.Name, Utf8(sb.ToString())));
        }
        if (options.IncludeSupportText && supportLines.Count > 0)
            list.Add(new ZipItem(SupportTextEntry, Utf8(string.Join("\n", supportLines) + "\n")));

        // voice takes: only while support mode is ON and only when asked
        var tookTakes = 0;
        if (options.IncludeVoiceTakes && SupportMode.IsOn)
        {
            foreach (var t in Takes())
            {
                try { list.Add(new ZipItem("support/voice-takes/" + t.Name, File.ReadAllBytes(t.FullName))); tookTakes++; }
                catch (Exception) { /* a take that cannot be read is skipped; the README says how many were included */ }
            }
        }

        list.Add(new ZipItem("README.txt", Utf8(Readme(options, list, tookTakes))));
        return list;
    }

    private static string SafeEntryName(string name)
    {
        var n = (name ?? "probe.json").Replace('\\', '/').TrimStart('/');
        while (n.Contains("../", StringComparison.Ordinal)) n = n.Replace("../", "", StringComparison.Ordinal);
        return string.IsNullOrWhiteSpace(n) ? "probe.json" : n;
    }

    private static string RedactJson(JsonNode node)
    {
        var text = node.ToJsonString(Pretty);
        var clean = LogRedaction.Apply(text);
        try { using var _ = JsonDocument.Parse(clean); return clean; }
        catch (JsonException) { return new JsonObject { ["redacted_text"] = clean }.ToJsonString(Pretty); }
    }

    private static byte[] Utf8(string s) => new UTF8Encoding(false).GetBytes(s);

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string Readme(ExportOptions o, IReadOnlyList<ZipItem> items, int takes)
    {
        var logCount = items.Count(i => i.Name.StartsWith("logs/", StringComparison.Ordinal));
        var sb = new StringBuilder();
        sb.AppendLine("VAANI diagnostics - what is inside / andar kya hai");
        sb.AppendLine("====================================================");
        sb.AppendLine("Created (UTC): " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"));
        sb.AppendLine();
        sb.AppendLine("ENGLISH");
        sb.AppendLine("This zip lets the Vaani team find out why something failed on your PC (for example wrong speech-to-text or slow answers).");
        sb.AppendLine("Inside:");
        sb.AppendLine("  logs/*.jsonl     what Vaani did, when, and how long each step took (" + logCount + " file(s))");
        sb.AppendLine("  system.json      Windows, CPU, memory, graphics card, power plan, screen scale, remote-desktop flag");
        sb.AppendLine("  audio.json       microphone and speaker devices, a 2-second input level (a number only, no sound is kept)");
        sb.AppendLine("  speech.json      which speech model file is used (name, size, short fingerprint) and thread count");
        sb.AppendLine("  voices.json      installed Windows voices");
        sb.AppendLine("  network.json     reachability of the brain provider hosts (DNS, connection, certificate), proxy");
        sb.AppendLine("  settings.json    setting names and values; anything secret shows only as <set> or <empty>");
        sb.AppendLine("  audit.json       only whether the safety audit chain is intact");
        sb.AppendLine("  health.json      the health check result");
        sb.AppendLine("  manifest.json    name, size and SHA-256 of every file in this zip");
        sb.AppendLine();
        sb.AppendLine("What is NOT inside, always:");
        sb.AppendLine("  - what you said or typed, replies, prompts, files, screen content");
        sb.AppendLine("  - passwords, API keys, sign-in tokens, cookies (they are removed before writing, and checked again after the zip is built)");
        sb.AppendLine("  - e-mail addresses in full (only like a***@k***.co.in) and your Windows user name (paths show %USERPROFILE%)");
        sb.AppendLine("  - request or response bodies; only the host name, status code and timings of network calls");
        sb.AppendLine("If the final check had found anything secret-like, no zip would have been created.");
        sb.AppendLine();
        sb.AppendLine("Optional parts you chose:");
        sb.AppendLine("  recognised text (support mode): " + (o.IncludeSupportText ? "INCLUDED in logs/ and support/support-text.jsonl" : "not included"));
        sb.AppendLine("  voice recordings (support mode): " + (o.IncludeVoiceTakes ? takes + " take(s) included in support/voice-takes/" : "not included"));
        sb.AppendLine();
        sb.AppendLine("HINGLISH");
        sb.AppendLine("Yeh zip Vaani team ko batata hai ki aapke PC par kuch kyun fail hua (jaise galat speech-to-text ya slow jawab).");
        sb.AppendLine("Andar: logs (Vaani ne kya kiya aur kitna time laga), system/audio/speech/voices/network ki jaankari, settings (secret sirf <set> ya <empty>),");
        sb.AppendLine("health.json aur manifest.json (har file ka naam, size, SHA-256).");
        sb.AppendLine();
        sb.AppendLine("Andar KABHI nahi hota:");
        sb.AppendLine("  - aapne jo bola ya likha, Vaani ke jawab, files, screen ki cheezein");
        sb.AppendLine("  - password, API key, sign-in token, cookie (likhne se pehle hata diye jaate hain aur zip banne ke baad dobara check hote hain)");
        sb.AppendLine("  - poora email (sirf a***@k***.co.in jaisa) aur aapka Windows user name");
        sb.AppendLine("  - network request/response ka content; sirf host naam, status code aur timing");
        sb.AppendLine("Agar aakhri check mein kuch secret jaisa milta to zip banta hi nahi.");
        sb.AppendLine();
        sb.AppendLine("Kaise bhejein / How to send: attach this single .zip file to your message.");
        return sb.ToString();
    }
}
