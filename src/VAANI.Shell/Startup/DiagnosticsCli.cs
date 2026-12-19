using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Diagnostics;

namespace VAANI.Shell.Startup;

/// <summary>Result of a headless diagnostics command: the process exit code and the text for the console / message box.</summary>
public sealed record DiagnosticsCliResult(int ExitCode, string Text, bool IsError);

/// <summary>The logic of `Vaani.exe --diagnostics [out.zip]` and `--health-check` (UI-free, tested with a fake service).
/// Exit codes: export 0 ok, 3 blocked by the redaction self-check, 1 error; health 0 all green, 2 amber, 3 red.</summary>
public static class DiagnosticsCli
{
    public const int ExitOk = 0, ExitError = 1, ExitAmber = 2, ExitBlockedOrRed = 3;

    /// <summary>Vaani-diagnostics-yyyyMMdd-HHmmss.zip in <paramref name="folder"/>.</summary>
    public static string DefaultZipPath(string folder, DateTime now) =>
        Path.Combine(folder, "Vaani-diagnostics-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip");

    /// <summary>The Desktop, or when the machine has none the data-root exports folder.</summary>
    public static string DefaultFolder()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        return !string.IsNullOrWhiteSpace(desktop) && Directory.Exists(desktop) ? desktop : Path.Combine(DiagnosticsPaths.Root, "exports");
    }

    public static async Task<DiagnosticsCliResult> ExportAsync(IDiagnosticsService service, string outputPath, bool includeVoiceTakes, bool includeSupportText, CancellationToken ct = default)
    {
        ExportResult r;
        try { r = await service.ExportAsync(new ExportOptions(outputPath, includeVoiceTakes, includeSupportText), ct).ConfigureAwait(false); }
        catch (Exception ex) { return new(ExitError, "Diagnostics export failed: " + ex.GetType().Name + ": " + LogRedaction.Apply(ex.Message), true); }

        if (r.Ok)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Diagnostics zip written: " + r.ZipPath);
            sb.AppendLine("Entries: " + r.Entries.Count + ", size: " + FormatBytes(r.ZipBytes));
            sb.AppendLine("Please send this one file / Yeh ek file bhej dijiye.");
            return new(ExitOk, sb.ToString().TrimEnd(), false);
        }
        if (r.Blocked.Count > 0)
        {
            var sb = new StringBuilder();
            sb.AppendLine("BLOCKED: the redaction self-check found secret-like text, so NO zip was created.");
            foreach (var f in r.Blocked.Take(30)) sb.AppendLine("  entry " + f.Entry + ", rule " + f.Rule + ", line " + f.Line);
            if (r.Blocked.Count > 30) sb.AppendLine("  ... and " + (r.Blocked.Count - 30) + " more");
            return new(ExitBlockedOrRed, sb.ToString().TrimEnd(), true);
        }
        return new(ExitError, "Diagnostics export failed: " + (r.Error ?? "unknown error"), true);
    }

    public static async Task<DiagnosticsCliResult> HealthAsync(IDiagnosticsService service, CancellationToken ct = default)
    {
        IReadOnlyList<HealthItem> items;
        try { items = await service.RunHealthCheckAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) { return new(ExitError, "Health check failed: " + ex.GetType().Name + ": " + LogRedaction.Apply(ex.Message), true); }
        var code = HealthExitCode(items);
        var sb = new StringBuilder();
        foreach (var i in items) sb.AppendLine("[" + i.Status.ToString().ToUpperInvariant() + "] " + i.Id + " - " + i.Detail);
        sb.AppendLine(code == ExitOk ? "All green." : code == ExitAmber ? "Some items need attention (amber)." : "Some items are red.");
        return new(code, sb.ToString().TrimEnd(), code == ExitBlockedOrRed);
    }

    public static int HealthExitCode(IReadOnlyList<HealthItem> items) =>
        items.Any(i => i.Status == HealthStatus.Red) ? ExitBlockedOrRed : items.Any(i => i.Status == HealthStatus.Amber) ? ExitAmber : ExitOk;

    private static string FormatBytes(long b) => b >= 1048576 ? (b / 1048576.0).ToString("F1", CultureInfo.InvariantCulture) + " MB" : (b / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " KB";
}
