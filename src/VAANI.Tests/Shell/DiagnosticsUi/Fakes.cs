using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Diagnostics;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;

namespace VAANI.Tests.Shell.DiagnosticsUi;

/// <summary>A fake JWT-shaped value. It is fed into every service text; no view-model string may ever contain it.</summary>
internal static class Sentinel
{
    public const string Jwt = "eyJhbGciOiJSUzI1NiJ9.eyJzZW50aW5lbCI6InNlY3JldCJ9.c2VudGluZWxzaWduYXR1cmU";
}

internal sealed class FakeDiagnostics : IDiagnosticsService
{
    public string LogFolder { get; set; } = @"C:\sample\logs";
    public KLogLevel MinLevel { get; set; } = KLogLevel.Info;
    public ExportPlan Plan { get; set; } = new(new[] { "system.json", "logs/*.jsonl" }, 2, 2048, 0, false, false);
    public ExportResult Result { get; set; } = new(true, @"C:\out\d.zip", new[] { "a", "b", "c" }, Array.Empty<RedactionFinding>(), null, 4096);
    public IReadOnlyList<HealthItem> Health { get; set; } = Array.Empty<HealthItem>();
    public List<ExportOptions> Exports { get; } = new();
    public int PlanCalls;
    public ExportPlan PlanExport() { PlanCalls++; return Plan; }
    public Task<ExportResult> ExportAsync(ExportOptions options, CancellationToken ct = default) { Exports.Add(options); return Task.FromResult(Result); }
    public Task<IReadOnlyList<HealthItem>> RunHealthCheckAsync(CancellationToken ct = default) => Task.FromResult(Health);
}

internal sealed class FakeSupport : ISupportModeControl
{
    public DateTimeOffset? ExpiresUtc { get; private set; }
    public DateTimeOffset? Set(DateTimeOffset? untilUtc) { ExpiresUtc = untilUtc; return untilUtc; }
}

internal sealed class MemorySettings : ISettingsPort
{
    public IReadOnlyList<string> ProviderNames { get; } = Array.Empty<string>();
    public Dictionary<string, string> Plain { get; } = new();
    public bool FailSave { get; set; }
    public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(PortResult<ShellSettings>.Unavailable("test"));
    public Task<PortResult> SaveAsync(ShellSettings settings, CancellationToken ct) => Task.FromResult(PortResult.Ok());
    public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct)
    {
        if (FailSave) return Task.FromResult(new PortResult(false, "disk full"));
        Plain[key] = value; return Task.FromResult(PortResult.Ok());
    }
    public Task<PortResult<string>> ReadSettingAsync(string key, CancellationToken ct) =>
        Task.FromResult(PortResult<string>.Ok(Plain.TryGetValue(key, out var v) ? v : ""));
}
