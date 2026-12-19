using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Diagnostics;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Startup;

/// <summary>Implemented by the selftest runtimes (FakeSelfTestRuntime): the sample diagnostics service the Settings screenshot is drawn from.</summary>
public interface ISelfTestServices
{
    IDiagnosticsService Diagnostics { get; }
}

/// <summary>
/// SAMPLE DATA, used ONLY by `--selftest <png>` (the window carries the SAMPLE DATA badge): a diagnostics service with a green / amber / red health list and an export plan, and the support-mode chip switched on.
/// Nothing here is reachable from a normal start; none of it talks to a network, a disk folder or a real account.
/// </summary>
public sealed class SampleSelfTestServices : ISelfTestServices
{
    public IDiagnosticsService Diagnostics { get; } = new SampleDiagnosticsService();

    /// <summary>Makes the first screenshot show everything: the support-mode chip on, the health list, the open export panel.</summary>
    public static void Prime(MainViewModel vm)
    {
        SupportMode.Set(DateTimeOffset.UtcNow + TimeSpan.FromHours(23));
        vm.Settings.Diagnostics.RefreshSupportMode();
        _ = vm.Settings.Diagnostics.RunHealthAsync();
        _ = vm.Settings.Diagnostics.BeginExportAsync();
    }
}

/// <summary>SAMPLE DATA diagnostics service (selftest only): nothing is read from or written to the person's folders.</summary>
public sealed class SampleDiagnosticsService : IDiagnosticsService
{
    public string LogFolder => "%LOCALAPPDATA%\\Vaani\\logs";
    public KLogLevel MinLevel { get; set; } = KLogLevel.Info;

    public ExportPlan PlanExport() => new(new[]
    {
        "system.json", "version.json", "audio.json", "speech.json", "voices.json", "network.json", "settings.json", "audit.json", "health.json", "logs/*.jsonl", "README.txt", "manifest.json",
    }, 3, 1_260_000, 7, true, true);

    public Task<ExportResult> ExportAsync(ExportOptions options, CancellationToken ct = default) =>
        Task.FromResult(new ExportResult(false, null, Array.Empty<string>(), Array.Empty<RedactionFinding>(), "this is the sample service: nothing is written"));

    public Task<IReadOnlyList<HealthItem>> RunHealthCheckAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<HealthItem>>(new[]
        {
            new HealthItem("logs", HealthStatus.Green, "health.logs.title", "writable, 3 files, 1.2 MB"),
            new HealthItem("mic", HealthStatus.Green, "health.mic.title", "1 capture device: Microphone (sample)"),
            new HealthItem("mic_remote", HealthStatus.Amber, "health.mic_remote.title", "Remote Desktop session detected, audio redirected", "health.mic_remote.fix"),
            new HealthItem("stt_model", HealthStatus.Red, "health.stt_model.title", "no ggml-*.bin found in the models folder", "health.stt_model.fix"),
            new HealthItem("voices_hindi", HealthStatus.Amber, "health.voices_hindi.title", "2 voices, none is Hindi", "health.voices_hindi.fix"),
            new HealthItem("support_mode", HealthStatus.Amber, "health.support_mode.title", "ON until tomorrow", "health.support_mode.fix"),
        });
}
