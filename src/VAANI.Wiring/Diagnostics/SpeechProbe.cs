// speech.json: which Whisper model the app would use (same discovery as the app: setting stt.model.path, else the largest ggml-*.bin of the
// models folder), its size and a short SHA-256 prefix, whether the native whisper runtime is found, the thread setting and the CPU features
// that decide the speed. Read only: the model is NOT loaded and nothing is downloaded. Health ids: stt_model, stt_runtime.
// voices.json: installed Windows voices (OneCore + SAPI) and whether a Hindi voice exists. Health ids: voices, voices_hindi.
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VAANI.Diagnostics;
using VAANI.Diagnostics.Probes;
using VAANI.Native.Stt;
using VAANI.Native.Tts;

namespace VAANI.Wiring.Diagnostics;

public sealed class SpeechProbe : ProbeBase
{
    public override string Name => "speech";
    public const string ThreadsSettingKey = "stt.threads";

    private readonly Func<string, string?> _setting;
    private readonly Func<string?> _modelsDir;
    private readonly Func<WhisperRuntimeProbe> _runtime;
    private readonly long _maxHashBytes;
    private static readonly object CacheGate = new();
    private static (string Path, long Length, long Ticks, string Hash)? _hashCache;

    public SpeechProbe(Func<string, string?> settingReader, Func<string?>? modelsDirectory = null, Func<WhisperRuntimeProbe>? runtimeProbe = null, long maxHashBytes = 4L * 1024 * 1024 * 1024)
    {
        _setting = settingReader ?? throw new ArgumentNullException(nameof(settingReader));
        _modelsDir = modelsDirectory ?? (() => WhisperNetTranscriber.StandardModelDir);
        _runtime = runtimeProbe ?? WhisperNetTranscriber.ProbeRuntime;
        _maxHashBytes = maxHashBytes;
    }

    protected override Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var health = new List<HealthItem>();
        var root = new JsonObject();
        var dirs = _modelsDir() is { Length: > 0 } d ? new[] { d } : Array.Empty<string>();
        using var t = new WhisperNetTranscriber(_setting, _runtime, dirs);
        var configured = t.ConfiguredModelPath;
        var fromSetting = !string.IsNullOrWhiteSpace(_setting(WhisperNetTranscriber.SettingModelPath)?.Trim().Trim('"'));

        var model = new JsonObject { ["configured_from"] = configured is null ? "none" : fromSetting ? "setting stt.model.path" : "models folder" };
        var probe = t.Probe();
        model["preflight"] = probe.Kind.ToString();
        if (probe.Reason is not null) model["preflight_reason"] = LogRedaction.Apply(probe.Reason);
        if (configured is not null)
        {
            model["file_name"] = Path.GetFileName(configured);
            try
            {
                var fi = new FileInfo(configured);
                if (fi.Exists)
                {
                    model["size_mb"] = Math.Round(fi.Length / 1048576.0, 1);
                    model["last_write_utc"] = fi.LastWriteTimeUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
                    var hint = ModelHint(fi.Name, fi.Length);
                    model["size_class"] = hint;
                    if (context.ForExport) model["sha256_prefix16"] = ShortHash(fi, ct);
                }
            }
            catch (Exception e) { model["file_error"] = e.GetType().Name; }
        }
        root["model"] = model;
        root["language_tags"] = new JsonArray("hinglish (default, decoded as hi, best effort)", "hi", "en");
        // the person's language setting (owner decision 2026-12-13: no auto-detect; missing / auto / unknown = hinglish)
        root["language_setting"] = VAANI.Core.Language.VaaniLanguage.ToStored(VAANI.Core.Language.VaaniLanguage.Parse(_setting(VAANI.Core.Language.VaaniLanguage.SettingKey)));

        var rt = SafeRuntime();
        var runtime = new JsonObject { ["found"] = rt.Found, ["detail"] = LogRedaction.Apply(rt.Detail ?? "") };
        if (rt.Found && rt.Detail is not null && Path.GetDirectoryName(rt.Detail) is { Length: > 0 } rtDir) runtime["variant_folder"] = new DirectoryInfo(rtDir).Name;
        root["runtime"] = runtime;

        var setThreads = _setting(ThreadsSettingKey);
        root["threads"] = new JsonObject
        {
            ["default"] = WhisperNetTranscriber.DefaultThreads, ["processor_count"] = Environment.ProcessorCount,
            ["setting_" + ThreadsSettingKey] = string.IsNullOrWhiteSpace(setThreads) ? null : LogRedaction.Apply(setThreads),
        };
        root["cpu_features"] = new JsonObject
        {
            ["avx2"] = System.Runtime.Intrinsics.X86.Avx2.IsSupported, ["avx512f"] = System.Runtime.Intrinsics.X86.Avx512F.IsSupported,
            ["fma"] = System.Runtime.Intrinsics.X86.Fma.IsSupported,
        };

        health.Add(ModelHealth(probe, model["size_class"]?.ToString(), configured));
        health.Add(rt.Found
            ? new HealthItem("stt_runtime", HealthStatus.Green, "health.stt_runtime.title", "whisper runtime found: " + LogRedaction.Apply(rt.Detail ?? ""))
            : new HealthItem("stt_runtime", HealthStatus.Red, "health.stt_runtime.title", LogRedaction.Apply(rt.Detail ?? "the native whisper library was not found"), "health.stt_runtime.fix"));
        return Task.FromResult(new ProbeOutcome(root, health));
    }

    private WhisperRuntimeProbe SafeRuntime()
    {
        try { return _runtime(); } catch (Exception e) { return new WhisperRuntimeProbe(false, "the runtime probe failed: " + e.GetType().Name); }
    }

    /// <summary>Pure rule (tested): model health from the preflight and the size class. tiny / base models are the usual reason for wrong transcripts.</summary>
    public static HealthItem ModelHealth(SttProbe probe, string? sizeClass, string? path)
    {
        const string title = "health.stt_model.title", fix = "health.stt_model.fix";
        var name = path is null ? "" : Path.GetFileName(path);
        return probe.Kind switch
        {
            SttProbeKind.Installed when sizeClass is "tiny" or "base" =>
                new HealthItem("stt_model", HealthStatus.Amber, title, $"model {name} is a {sizeClass} model: fast but often inaccurate (small or larger is recommended)", fix),
            SttProbeKind.Installed => new HealthItem("stt_model", HealthStatus.Green, title, "model " + name + (sizeClass is null ? "" : " (" + sizeClass + ")")),
            SttProbeKind.RuntimeMissing => new HealthItem("stt_model", HealthStatus.Green, title, "model " + name + " is present (the runtime problem is reported separately)"),
            _ => new HealthItem("stt_model", HealthStatus.Red, title, LogRedaction.Apply(probe.Reason ?? probe.Kind.ToString()), fix),
        };
    }

    private static readonly Regex SizeRx = new(@"(?<![a-z])(tiny|base|small|medium|large)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>tiny | base | small | medium | large from the file name (ggml-small.bin), else a guess from the size in MB.</summary>
    public static string ModelHint(string fileName, long bytes)
    {
        var m = SizeRx.Match(fileName ?? "");
        if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
        var mb = bytes / 1048576.0;
        return mb < 100 ? "tiny" : mb < 200 ? "base" : mb < 700 ? "small" : mb < 1800 ? "medium" : "large";
    }

    private string? ShortHash(FileInfo fi, CancellationToken ct)
    {
        if (fi.Length > _maxHashBytes) return null;
        lock (CacheGate) if (_hashCache is { } c && c.Path == fi.FullName && c.Length == fi.Length && c.Ticks == fi.LastWriteTimeUtc.Ticks) return c.Hash;
        using var fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        using var sha = SHA256.Create();
        var buf = new byte[1 << 20]; int n;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); sha.TransformBlock(buf, 0, n, null, 0); }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        var hash = Convert.ToHexString(sha.Hash!).ToLowerInvariant()[..16];
        lock (CacheGate) _hashCache = (fi.FullName, fi.Length, fi.LastWriteTimeUtc.Ticks, hash);
        return hash;
    }
}

public sealed class VoicesProbe : ProbeBase
{
    public override string Name => "voices";
    private readonly Func<IVoiceCatalog> _catalog;
    public VoicesProbe(Func<IVoiceCatalog>? catalog = null) => _catalog = catalog ?? (() => new WindowsVoiceCatalog());

    protected override Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var inv = _catalog().Probe();
        var root = new JsonObject
        {
            ["count"] = inv.Voices.Count,
            ["hindi_present"] = inv.HasPrimary("hi"),
            ["english_present"] = inv.HasPrimary("en"),
            ["voices"] = new JsonArray(inv.Voices.Select(v => (JsonNode?)new JsonObject
            {
                ["engine"] = v.Engine.ToString(), ["name"] = v.DisplayName, ["language"] = v.LanguageTag, ["gender"] = v.Gender,
            }).ToArray()),
            ["probe_notes"] = new JsonArray(inv.ProbeNotes.Select(n => (JsonNode?)JsonValue.Create(LogRedaction.Apply(n))).ToArray()),
        };
        var health = new List<HealthItem>
        {
            inv.Voices.Count > 0
                ? new HealthItem("voices", HealthStatus.Green, "health.voices.title", inv.Voices.Count + " voice(s) installed")
                : new HealthItem("voices", HealthStatus.Red, "health.voices.title", "no Windows voice is installed" + (inv.ProbeNotes.Count > 0 ? " (" + LogRedaction.Apply(inv.ProbeNotes[0]) + ")" : ""), "health.voices.fix"),
            inv.HasPrimary("hi")
                ? new HealthItem("voices_hindi", HealthStatus.Green, "health.voices_hindi.title", "a Hindi voice is installed")
                : new HealthItem("voices_hindi", HealthStatus.Amber, "health.voices_hindi.title", "no Hindi voice is installed: Hindi and Hinglish replies will use another voice or stay silent", "health.voices_hindi.fix"),
        };
        return Task.FromResult(new ProbeOutcome(root, health));
    }
}
