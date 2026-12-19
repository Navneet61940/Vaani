// The installer's / setup script's last voicemic setup result: <data root>\logs\voicemic-setup-result.json, written by
// tools\voicemic-sidecar\setup\Setup-Voicemic.ps1 and by the installer itself (declined permission prompt, not chosen ...).
// Only the STATE is read and reported (ok / failed / skipped, the step name, the exit code, the time, who ran it): no text, no paths.
// Anything that does not look like that state is reported as "unreadable", never passed through.
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using VAANI.Diagnostics;

namespace VAANI.Wiring.Voice;

public sealed record VoiceMicSetupResult(string State, string Step, int? ExitCode, string? At, string? Source)
{
    public const string FileName = "voicemic-setup-result.json";
    private static readonly Regex Word = new("^[a-z][a-z0-9_]{0,31}$", RegexOptions.CultureInvariant);
    private static readonly string[] States = { "ok", "failed", "skipped" };

    public bool IsOk => State == "ok";

    /// <summary>Default place: <see cref="DiagnosticsPaths.Logs"/> (VAANI_DATA_DIR or %LOCALAPPDATA%\Vaani).</summary>
    public static string DefaultPath => Path.Combine(DiagnosticsPaths.Logs, FileName);

    /// <summary>Null when there is no file (the setup never ran on this profile). A file that cannot be read gives State "unreadable".</summary>
    public static VoiceMicSetupResult? Read(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length > 4096) return Unreadable;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return Unreadable;
            string? S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var state = S("state");
            if (state is null || !States.Contains(state)) return Unreadable;
            var step = S("step");
            step = step is not null && Word.IsMatch(step) ? step : "unknown";
            int? code = r.TryGetProperty("exit_code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var ci) ? ci : null;
            var at = S("at");
            at = at is not null && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out _) && at.Length <= 32 ? at : null;
            var source = S("source");
            source = source is not null && Word.IsMatch(source) ? source : null;
            return new VoiceMicSetupResult(state, step, code, at, source);
        }
        catch (Exception) { return Unreadable; }
    }

    private static VoiceMicSetupResult Unreadable => new("unreadable", "unknown", null, null, null);
}
