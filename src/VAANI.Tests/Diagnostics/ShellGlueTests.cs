// Shell glue: command-line flags, the CLI export/health logic over a fake service, and the VAANI_DATA_DIR override.
using VAANI.App.Composition;
using VAANI.Diagnostics;
using VAANI.Shell.Startup;
using Xunit;

namespace VAANI.Tests.Diagnostics;

[Collection(DiagnosticsGlobalCollection.Name)]
public class ShellGlueTests
{
    // ------------------------------------------------------------------ command line

    [Fact]
    public void Diagnostics_without_a_path_is_a_headless_export_to_the_default_place()
    {
        var c = ShellCommandLine.Parse(new[] { "--diagnostics" });
        Assert.True(c.Ok, c.Error); Assert.True(c.IsDiagnostics); Assert.Null(c.DiagnosticsPath); Assert.True(c.IsHeadlessDiagnostics);
        Assert.False(c.IncludeVoiceTakes); Assert.False(c.IncludeSupportText); Assert.False(c.IsSelfTest);
    }

    [Theory]
    [InlineData("--diagnostics", @"D:\x\out.zip")]
    public void Diagnostics_takes_an_optional_path_in_both_spellings(string flag, string path)
    {
        Assert.Equal(path, ShellCommandLine.Parse(new[] { flag, path }).DiagnosticsPath);
        Assert.Equal(path, ShellCommandLine.Parse(new[] { flag + "=" + path }).DiagnosticsPath);
    }

    [Fact]
    public void The_include_flags_work_only_with_diagnostics()
    {
        var c = ShellCommandLine.Parse(new[] { "--diagnostics", "--include-voice-takes", "--include-support-text" });
        Assert.True(c.Ok, c.Error); Assert.True(c.IncludeVoiceTakes); Assert.True(c.IncludeSupportText);
        Assert.False(ShellCommandLine.Parse(new[] { "--include-voice-takes" }).Ok);
        Assert.False(ShellCommandLine.Parse(new[] { "--include-support-text" }).Ok);
        Assert.False(ShellCommandLine.Parse(new[] { "--health-check", "--include-support-text" }).Ok);
    }

    [Fact]
    public void Health_check_is_headless_and_cannot_be_combined_with_diagnostics_or_selftest()
    {
        var h = ShellCommandLine.Parse(new[] { "--health-check" });
        Assert.True(h.Ok, h.Error); Assert.True(h.IsHealthCheck); Assert.True(h.IsHeadlessDiagnostics); Assert.False(h.IsDiagnostics);
        Assert.False(ShellCommandLine.Parse(new[] { "--health-check", "--diagnostics" }).Ok);
        Assert.False(ShellCommandLine.Parse(new[] { "--diagnostics", "--selftest", "x.png" }).Ok);
        Assert.False(ShellCommandLine.Parse(new[] { "--health-check", "--selftest", "x.png" }).Ok);
    }

    [Fact]
    public void A_normal_start_and_the_old_flags_are_unchanged()
    {
        var n = ShellCommandLine.Parse(Array.Empty<string>());
        Assert.True(n.Ok); Assert.False(n.IsHeadlessDiagnostics); Assert.False(n.IsDiagnostics); Assert.False(n.IsHealthCheck);
        var s = ShellCommandLine.Parse(new[] { "--selftest", "x.png", "--fake-runtime" });
        Assert.True(s.Ok, s.Error); Assert.True(s.IsSelfTest); Assert.False(s.IsHeadlessDiagnostics);
        Assert.False(ShellCommandLine.Parse(new[] { "--unknown-flag" }).Ok);
    }

    // ------------------------------------------------------------------ CLI logic

    private sealed class FakeService : IDiagnosticsService
    {
        public ExportResult Result = new(true, @"D:\o.zip", new[] { "README.txt", "manifest.json" }, Array.Empty<RedactionFinding>(), null, 2048);
        public IReadOnlyList<HealthItem> Health = new[] { new HealthItem("mic", HealthStatus.Green, "health.mic.title", "ok") };
        public Exception? Throw; public ExportOptions? Seen;
        public string LogFolder => "";
        public KLogLevel MinLevel { get; set; }
        public ExportPlan PlanExport() => new(Array.Empty<string>(), 0, 0, 0, false, false);
        public Task<ExportResult> ExportAsync(ExportOptions o, CancellationToken ct = default) { Seen = o; return Throw is null ? Task.FromResult(Result) : Task.FromException<ExportResult>(Throw); }
        public Task<IReadOnlyList<HealthItem>> RunHealthCheckAsync(CancellationToken ct = default) => Throw is null ? Task.FromResult(Health) : Task.FromException<IReadOnlyList<HealthItem>>(Throw);
    }

    [Fact]
    public async Task A_good_export_exits_0_names_the_zip_and_passes_the_options_on()
    {
        var f = new FakeService();
        var r = await DiagnosticsCli.ExportAsync(f, @"D:\o.zip", true, true);
        Assert.Equal(0, r.ExitCode); Assert.False(r.IsError); Assert.Contains(@"D:\o.zip", r.Text);
        Assert.Equal((@"D:\o.zip", true, true), (f.Seen!.OutputZipPath, f.Seen.IncludeVoiceTakes, f.Seen.IncludeSupportText));
    }

    [Fact]
    public async Task A_blocked_export_exits_3_lists_entry_rule_and_line_and_never_a_value()
    {
        var f = new FakeService { Result = new(false, null, Array.Empty<string>(), new[] { new RedactionFinding("system.json", "jwt", 12) }, "blocked by the redaction self-check") };
        var r = await DiagnosticsCli.ExportAsync(f, @"D:\o.zip", false, false);
        Assert.Equal(3, r.ExitCode); Assert.True(r.IsError);
        Assert.Contains("system.json", r.Text); Assert.Contains("jwt", r.Text); Assert.Contains("12", r.Text); Assert.Contains("NO zip", r.Text);
    }

    [Fact]
    public async Task Any_other_export_failure_and_a_throwing_service_exit_1_without_leaking_the_message_secrets()
    {
        var plain = await DiagnosticsCli.ExportAsync(new FakeService { Result = new(false, null, Array.Empty<string>(), Array.Empty<RedactionFinding>(), "disk full") }, "x.zip", false, false);
        Assert.Equal(1, plain.ExitCode); Assert.Contains("disk full", plain.Text);
        var thrown = await DiagnosticsCli.ExportAsync(new FakeService { Throw = new IOException("cannot write " + Sentinels.BearerKey) }, "x.zip", false, false);
        Assert.Equal(1, thrown.ExitCode); Assert.DoesNotContain("SENTINEL", thrown.Text);
    }

    [Theory]
    [InlineData(new[] { HealthStatus.Green, HealthStatus.Green }, 0)]
    [InlineData(new[] { HealthStatus.Green, HealthStatus.Amber }, 2)]
    [InlineData(new[] { HealthStatus.Amber, HealthStatus.Red, HealthStatus.Green }, 3)]
    [InlineData(new HealthStatus[0], 0)]
    public async Task The_health_exit_code_is_0_green_2_amber_3_red(HealthStatus[] statuses, int code)
    {
        var items = statuses.Select((s, i) => new HealthItem("i" + i, s, "t", "d")).ToList();
        Assert.Equal(code, DiagnosticsCli.HealthExitCode(items));
        var r = await DiagnosticsCli.HealthAsync(new FakeService { Health = items });
        Assert.Equal(code, r.ExitCode);
        foreach (var i in items) Assert.Contains("[" + i.Status.ToString().ToUpperInvariant() + "] " + i.Id, r.Text);
    }

    [Fact]
    public async Task A_health_check_that_throws_exits_1()
    {
        var r = await DiagnosticsCli.HealthAsync(new FakeService { Throw = new InvalidOperationException("boom") });
        Assert.Equal(1, r.ExitCode); Assert.True(r.IsError);
    }

    [Fact]
    public void The_default_zip_name_has_a_timestamp_and_sits_in_the_given_folder() =>
        Assert.Equal(Path.Combine(@"D:\out", "Vaani-diagnostics-20261213-101530.zip"), DiagnosticsCli.DefaultZipPath(@"D:\out", new DateTime(2026, 12, 13, 10, 15, 30)));

    // ------------------------------------------------------------------ VAANI_DATA_DIR

    private static void WithDataDir(string? value, Action body)
    {
        var old = Environment.GetEnvironmentVariable("VAANI_DATA_DIR");
        try { Environment.SetEnvironmentVariable("VAANI_DATA_DIR", value); body(); }
        finally { Environment.SetEnvironmentVariable("VAANI_DATA_DIR", old); }
    }

    [Fact]
    public void The_data_dir_override_moves_the_app_data_and_the_diagnostics_folders_together()
    {
        using var t = new TempDir();
        WithDataDir(t.Path, () =>
        {
            Assert.Equal(Path.GetFullPath(t.Path), VaaniPaths.Default().Root);
            Assert.Equal(Path.Combine(Path.GetFullPath(t.Path), "vaani.db"), VaaniPaths.Default().DatabasePath);
            Assert.Equal(Path.GetFullPath(t.Path), DiagnosticsPaths.Root);
            Assert.Equal(Path.Combine(Path.GetFullPath(t.Path), "logs"), DiagnosticsPaths.Logs);
            Assert.Equal(Path.Combine(DiagnosticsPaths.Logs, "voice-takes"), DiagnosticsPaths.VoiceTakes);
            Assert.StartsWith(DiagnosticsPaths.Logs, DiagnosticsPaths.CrashMarker);
        });
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("   ")]
    public void Without_a_usable_override_the_real_profile_folder_is_used(string? value)
    {
        WithDataDir(value, () =>
        {
            var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani");
            Assert.Equal(Path.GetFullPath(expected), VaaniPaths.Default().Root);
            Assert.Equal(expected, DiagnosticsPaths.Root);
        });
    }
}
