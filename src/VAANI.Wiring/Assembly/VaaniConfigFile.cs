using System.Text.Json;
using VAANI.App.Core;

namespace VAANI.Wiring;

/// <summary>
/// The installed default configuration (<c>vaani-config.json</c> next to Vaani.exe, written by the setup; override the path with VAANI_CONFIG).
/// "settings": seeded into the settings store once per key that is absent (never overwrites what the person set). "tuning": the voice / live tunables that used to be
/// environment variables only; a real environment variable still wins. Missing or broken file = nothing changes (the built-in defaults stay).
/// </summary>
public static class VaaniConfigFile
{
    public const string SeededVersionKey = "config.seeded.version";
    private static IReadOnlyDictionary<string, string> _tuning = new Dictionary<string, string>();

    public static string DefaultPath() => Environment.GetEnvironmentVariable("VAANI_CONFIG") is { Length: > 0 } p ? p : Path.Combine(AppContext.BaseDirectory, "vaani-config.json");

    /// <summary>The tunable: the environment variable first, then the installed config, else null.</summary>
    public static string? Tune(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } e ? e : _tuning.TryGetValue(name, out var v) ? v : null;

    public static (int Version, Dictionary<string, string> Settings, Dictionary<string, string> Tuning)? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;
            var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 1;
            return (version, Section(root, "settings"), Section(root, "tuning"));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static Dictionary<string, string> Section(JsonElement root, string name)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty(name, out var s) && s.ValueKind == JsonValueKind.Object)
            foreach (var p in s.EnumerateObject())
                d[p.Name] = p.Value.ValueKind switch { JsonValueKind.String => p.Value.GetString() ?? "", JsonValueKind.True => "true", JsonValueKind.False => "false", JsonValueKind.Number => p.Value.GetRawText(), _ => "" };
        return d;
    }

    /// <summary>Loads the tuning and seeds the absent settings. Returns the keys written (for the log / tests).</summary>
    public static async Task<IReadOnlyList<string>> ApplyAsync(SettingsService settings, string? path = null, CancellationToken ct = default)
    {
        var cfg = Read(path ?? DefaultPath());
        if (cfg is null) return Array.Empty<string>();
        _tuning = cfg.Value.Tuning;
        var written = new List<string>();
        var all = await settings.GetAllAsync(ct).ConfigureAwait(false);
        if (!all.Ok) return written;
        var have = all.Value!;
        // the same config version already seeded: a key the person removed on purpose is not brought back
        if (have.TryGetValue(SeededVersionKey, out var seeded) && int.TryParse(seeded, out var sv) && sv >= cfg.Value.Version) return written;
        foreach (var (key, value) in cfg.Value.Settings)
        {
            if (string.IsNullOrWhiteSpace(key) || have.ContainsKey(key)) continue;
            var r = await settings.UpdateAsync(key, value, ct).ConfigureAwait(false);
            if (r.Ok) written.Add(key);
        }
        await settings.UpdateAsync(SeededVersionKey, cfg.Value.Version.ToString(), ct).ConfigureAwait(false);
        return written;
    }

    /// <summary>Test hook: forget the loaded tuning.</summary>
    public static void ResetForTests() => _tuning = new Dictionary<string, string>();
}
