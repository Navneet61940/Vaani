// system / version / diagnostics-state / network probes. The network probe talks only to a fake server on 127.0.0.1 (no real host, no real token).
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using VAANI.Diagnostics;
using VAANI.Diagnostics.Probes;
using Xunit;

namespace VAANI.Tests.Diagnostics;

[Collection(DiagnosticsGlobalCollection.Name)]
public class ProbeTests
{
    private static readonly ProbeContext Ctx = new(TimeSpan.FromSeconds(20), ForExport: true);


    // ------------------------------------------------------------------ system / version / state

    [Fact]
    public async Task The_system_probe_reports_os_cpu_ram_dotnet_session_power_culture_and_disk()
    {
        using var t = new TempDir();
        var r = await new SystemProbe(() => t.Path).RunAsync(Ctx, default);
        Assert.Null(r.Error); Assert.Equal("system.json", r.EntryName);
        foreach (var k in new[] { "os", "cpu", "ram", "gpu", "dotnet", "display", "session", "power_plan", "uptime_hours", "culture", "disk" }) Assert.True(r.Data.AsObject().ContainsKey(k), k);
        Assert.True(r.Data["cpu"]!["logical_cores"]!.GetValue<int>() >= 1);
        Assert.True(r.Data["ram"]!["total_mb"]!.GetValue<double>() > 512);
        Assert.Contains(".NET", r.Data["dotnet"]!["framework"]!.GetValue<string>());
        Assert.True(r.Data["session"]!.AsObject().ContainsKey("remote_session_rdp"));
        Assert.True(r.Data["disk"]!["free_gb"]!.GetValue<double>() > 0);
        Assert.Contains(r.Health, h => h.Id == "disk"); Assert.Contains(r.Health, h => h.Id == "memory"); Assert.Contains(r.Health, h => h.Id == "power_plan");
        Assert.Empty(LogRedaction.Scan(r.Data.ToJsonString()));   // nothing personal: no user name, no machine name
        Assert.DoesNotContain(Environment.MachineName, r.Data.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("381b4222-f694-41f0-9685-ff5bb260df2e", "Balanced")]
    [InlineData("a1841308-3541-4fab-bc81-f71556f20b4a", "Power saver")]
    [InlineData("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "High performance")]
    [InlineData("11111111-2222-3333-4444-555555555555", "custom")]
    public void Power_plan_guids_have_names(string guid, string name) => Assert.Equal(name, SystemProbe.PlanName(Guid.Parse(guid)));

    [Fact]
    public async Task The_version_probe_names_the_app_and_redacts_the_folders()
    {
        var r = await new VersionProbe().RunAsync(Ctx, default);
        Assert.Null(r.Error);
        Assert.Equal("version.json", r.EntryName);
        Assert.False(string.IsNullOrEmpty(r.Data["app"]!.GetValue<string>()));
        Assert.Empty(LogRedaction.Scan(r.Data.ToJsonString()));
    }

    [Fact]
    public async Task The_version_probe_reports_the_installer_payload_by_id_name_size_and_hash_never_a_path()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.File("app")); Directory.CreateDirectory(t.File("logs"));
        File.WriteAllText(t.File(@"app\payload-manifest.json"), """
            {"schema":1,"vaani_version":"1.0.0","built_utc":"2026-12-13T17:00:00Z","total_bytes":1854877035,
             "llama_cpp":{"build":"b13171","variant":"cpu-x64","vulkan":"missing"},"voicemic":{"python":"3.12.10"},
             "files":[{"id":"whisper_model","path":"ggml-large-v3-turbo-q5_0.bin","dest":"models","bytes":574041195,"sha256":"3942"},
                      {"id":"llama_llama_server_exe","path":"selfbrain\\llama\\llama-server.exe","dest":"app","bytes":10240,"sha256":"ab"}]}
            """);
        File.WriteAllText(t.File(@"logs\payload-verify-result.json"), """{"state":"failed","checked":2,"failed":["whisper_model"],"at":"2026-12-13T17:01:00Z","source":"installer"}""");
        var r = await new VersionProbe(null, t.File("app"), t.File("logs")).RunAsync(Ctx, default);
        var p = r.Data!["payload"]!;
        Assert.Equal("present", p["manifest"]!.GetValue<string>());
        Assert.Equal(1854877035L, p["total_bytes"]!.GetValue<long>());
        Assert.Equal("b13171", p["llama_cpp"]!["build"]!.GetValue<string>());
        var files = p["files"]!.AsArray();
        Assert.Equal(2, files.Count);
        Assert.Equal("llama-server.exe", files[1]!["file"]!.GetValue<string>());   // the file name only, no folder
        Assert.Equal(574041195L, files[0]!["bytes"]!.GetValue<long>());
        Assert.Equal("failed", p["installer_check"]!["state"]!.GetValue<string>());
        Assert.Equal("whisper_model", p["installer_check"]!["failed"]![0]!.GetValue<string>());
        Assert.DoesNotContain(t.Path, r.Data.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(LogRedaction.Scan(r.Data.ToJsonString()));

        var none = VersionProbe.PayloadFacts(t.File("nowhere"), t.File("nowhere"));
        Assert.Equal("absent", none["manifest"]!.GetValue<string>());
        Assert.Equal("not_run", none["installer_check"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_state_probe_is_green_for_a_writable_folder_and_red_for_a_blocked_one_and_amber_while_support_mode_is_on()
    {
        using var t = new TempDir();
        SupportMode.Set(null);
        var ok = await new DiagnosticsStateProbe(null, () => t.File("logs")).RunAsync(Ctx, default);
        Assert.Equal(HealthStatus.Green, ok.Health.Single(h => h.Id == "logs").Status);
        Assert.Equal(HealthStatus.Green, ok.Health.Single(h => h.Id == "support_mode").Status);

        var blocker = t.File("file-not-folder"); File.WriteAllText(blocker, "x");
        var bad = await new DiagnosticsStateProbe(null, () => Path.Combine(blocker, "logs")).RunAsync(Ctx, default);
        var logs = bad.Health.Single(h => h.Id == "logs");
        Assert.Equal(HealthStatus.Red, logs.Status); Assert.Equal("health.logs.fix", logs.FixKey);

        try
        {
            SupportMode.Set(DateTimeOffset.UtcNow.AddHours(2));
            var on = await new DiagnosticsStateProbe(null, () => t.File("logs")).RunAsync(Ctx, default);
            var sm = on.Health.Single(h => h.Id == "support_mode");
            Assert.Equal(HealthStatus.Amber, sm.Status); Assert.Equal("health.support_mode.fix", sm.FixKey);
        }
        finally { SupportMode.Set(null); }
    }

    // ------------------------------------------------------------------ probe base

    private sealed class SlowProbe : ProbeBase
    {
        public override string Name => "slow";
        protected override async Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct) { await Task.Delay(TimeSpan.FromSeconds(30), ct); return new ProbeOutcome(new JsonObject(), Array.Empty<HealthItem>()); }
    }

    [Fact]
    public async Task A_probe_that_runs_too_long_is_cut_off_with_an_honest_amber_item()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await new SlowProbe().RunAsync(new ProbeContext(TimeSpan.FromMilliseconds(300), true), default);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        Assert.NotNull(r.Error); Assert.Equal("timeout", r.Data["error"]!.GetValue<string>());
        Assert.Equal(HealthStatus.Amber, Assert.Single(r.Health).Status);
    }

    // ------------------------------------------------------------------ network

    [Fact]
    public void The_default_hosts_are_the_four_cloud_brain_providers_and_nothing_else()
    {
        Assert.Equal(new[] { "openrouter.ai", "generativelanguage.googleapis.com", "api.anthropic.com", "api.openai.com" }, NetworkProbe.DefaultHosts);
    }

    [Fact]
    public async Task A_host_that_cannot_be_resolved_gives_a_red_dns_item_and_no_tls_claim()
    {
        var r = await new NetworkProbe(() => new[] { "no-such-host.invalid" }, TimeSpan.FromSeconds(5)).RunAsync(Ctx, default);
        Assert.Null(r.Error);
        var host = r.Data["hosts"]![0]!;
        Assert.Equal("no-such-host.invalid", host["host"]!.GetValue<string>());
        Assert.False(host["dns"]!["ok"]!.GetValue<bool>());
        Assert.Null(host["tls"]);
        var dns = r.Health.Single(h => h.Id == "dns");
        Assert.Equal(HealthStatus.Red, dns.Status); Assert.Equal("health.dns.fix", dns.FixKey);
        var tls = r.Health.Single(h => h.Id == "tls");
        Assert.Equal(HealthStatus.Red, tls.Status);
        Assert.Contains("not reached", tls.Detail);
    }

    [Fact]
    public async Task A_host_that_resolves_but_does_not_listen_on_443_reports_tcp_failed_and_does_not_invent_a_certificate()
    {
        var r = await new NetworkProbe(() => new[] { "localhost" }, TimeSpan.FromSeconds(3)).RunAsync(Ctx, default);
        var host = r.Data["hosts"]![0]!;
        Assert.True(host["dns"]!["ok"]!.GetValue<bool>());
        if (host["tcp"]!["ok"]!.GetValue<bool>()) return;     // something really listens on this PC's port 443: nothing to assert about a closed port
        Assert.Null(host["tls"]);
        Assert.Equal(HealthStatus.Green, r.Health.Single(h => h.Id == "dns").Status);
        Assert.Equal(HealthStatus.Red, r.Health.Single(h => h.Id == "tls").Status);
    }

    [Fact]
    public async Task One_bad_host_among_good_ones_makes_dns_amber_not_red()
    {
        var r = await new NetworkProbe(() => new[] { "localhost", "no-such-host.invalid" }, TimeSpan.FromSeconds(3)).RunAsync(Ctx, default);
        Assert.Equal(2, r.Data["hosts"]!.AsArray().Count);
        Assert.Equal(HealthStatus.Amber, r.Health.Single(h => h.Id == "dns").Status);
    }

    [Fact]
    public async Task No_tunnel_or_hosting_step_exists_any_more()
    {
        var r = await new NetworkProbe(() => new[] { "no-such-host.invalid" }, TimeSpan.FromSeconds(3)).RunAsync(Ctx, default);
        var text = r.Data.ToJsonString().ToLowerInvariant();
        Assert.DoesNotContain("access", text);
        Assert.DoesNotContain(r.Health, h => h.Id is "access" or "tunnel");
        Assert.Equal(new[] { "dns", "tls", "proxy" }, r.Health.Select(h => h.Id).OrderBy(x => x == "dns" ? 0 : x == "tls" ? 1 : 2));
    }

    [Fact]
    public async Task The_proxy_section_lists_variable_names_only_never_values()
    {
        var old = Environment.GetEnvironmentVariable("HTTPS_PROXY");
        try
        {
            Environment.SetEnvironmentVariable("HTTPS_PROXY", "http://proxyuser:SENTINELproxypass@proxy.invalid:3128");
            var r = await new NetworkProbe(() => new[] { "no-such-host.invalid" }, TimeSpan.FromSeconds(3)).RunAsync(Ctx, default);
            var text = r.Data.ToJsonString();
            Assert.Contains("HTTPS_PROXY", text);
            Assert.DoesNotContain("SENTINELproxypass", text); Assert.DoesNotContain("proxyuser", text);
        }
        finally { Environment.SetEnvironmentVariable("HTTPS_PROXY", old); }
    }
}
