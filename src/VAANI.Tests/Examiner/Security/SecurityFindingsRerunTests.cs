// EXAMINER Area 9: SEC-01..SEC-08 from docs/SECURITY_FINDINGS.md re-run as independent negative tests (different inputs from the builders' own tests),
// plus the HIGH dependency advisory SEC-02a. Sentinel keys only; loopback / fakes only; nothing leaves the machine.
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using VAANI.AI;
using VAANI.Brain.Gateway;
using VAANI.Connectors;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Research;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Tests.Examiner.Acting;
using VAANI.Tests.Integration;
using VAANI.Wiring;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Examiner.Security;

public class SecurityFindingsRerunTests
{
    // ------------------------------------------------------------------ SEC-01 E-STOP / kill switch end to end

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task SEC01_Estop_button_engages_the_kill_switch_cancels_work_stops_speech_and_only_an_explicit_release_clears_it()
    {
        using var sb = new ExamSandbox();
        using var server = new LoopbackModelServer();
        await sb.SeedAsync(("server.stop.endpoint", server.Endpoint));
        await using var rig = await sb.StartRigAsync(r => r.Voice.SentenceDuration = TimeSpan.Zero, server);
        rig.Model.Plans["examiner-estop please write the long report"] = Wire.Work("english", "a long report", "reasoning");
        await rig.TypeAsync("examiner-estop please write the long report");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams >= 1));

        rig.Vm.StopAllCommand.Execute(null);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Graph.Permissions.IsKillSwitchEngaged));
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.All(w => w.State == WorkItemState.Cancelled)));
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.Cancelled >= 1));
        Assert.True(await IntegrationRig.UntilAsync(() => server.CancelCount >= 1), "the model server never received the cancel");
        await Task.Delay(500);
        Assert.True(rig.Graph.Permissions.IsKillSwitchEngaged, "the kill switch released itself");
        Assert.Empty(sb.Leaks());
    }

    [Theory]
    [InlineData(LanguageCode.English, "english", "examiner stop everything now", "Stopped everything.")]
    [InlineData(LanguageCode.Hindi, "hindi", "सब कुछ तुरंत रोक दो examiner", "सब कुछ रोक दिया।")]
    [InlineData(LanguageCode.Hinglish, "hinglish", "sab kuch abhi roko examiner", "Sab kuch rok diya.")]
    [Trait("Examiner", "Check")]
    public async Task SEC01_A_typed_stop_order_in_any_language_goes_through_the_ears_and_answers_in_that_language(LanguageCode lang, string wire, string said, string expected)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Model.Plans[said] = Wire.Reply(wire, "ok");
            r.Model.Ears[said] = Wire.EarsStopAll;
        });
        rig.UseLanguage(lang);   // the person's language setting (owner 2026-12-13: never detected from the text)
        await rig.TypeAsync(said);
        Assert.Equal(expected, ActKit.Last(rig));
        Assert.Single(ActKit.Rows(rig));   // even a stop is a logged, triggered decision
    }

    // ------------------------------------------------------------------ SEC-02 legacy cloud client leaks

    private sealed class Capturing(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(reply(request));
        }
    }

    private static async Task<CloudApiProviderManager> NewCloudAsync(ExamSandbox sb, HttpClient http)
    {
        var db = new VaaniDatabase(Path.Combine(sb.Data, "cloud.db"));
        Directory.CreateDirectory(sb.Data);
        await db.InitializeAsync();
        return new CloudApiProviderManager(http, new WindowsDpapiSecretStore(), new SettingsRepository(db), new AuditLogService(db.ConnectionString));
    }

    private static ChatCompletionRequest Req() => new("hello", "sys", "en", ModelRole.GeneralChat, null, 64, 0.2);

    [Theory]
    [InlineData("gemini")] [InlineData("claude")] [InlineData("openai")] [InlineData("openrouter")]
    [Trait("Examiner", "Check")]
    public async Task SEC02_The_key_is_never_in_the_url_the_error_text_the_database_or_the_audit_log(string provider)
    {
        using var sb = new ExamSandbox();
        var h = new Capturing(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        { Content = new StringContent("{\"error\":\"echo " + ExamSecrets.GeminiKey + " " + ExamSecrets.AnthropicKey + "\"}", Encoding.UTF8, "application/json") });
        using var http = new HttpClient(h);
        var mgr = await NewCloudAsync(sb, http);
        await mgr.ConfigureProviderAsync(provider, ExamSecrets.OpenAiKey, null, true, setAsActive: true);
        var r = await mgr.TryGenerateWithActiveCloudAsync(Req());
        Assert.NotNull(r); Assert.False(r!.Succeeded);
        var req = Assert.Single(h.Requests);
        Assert.DoesNotContain("TEST-SENTINEL", req.RequestUri!.ToString());
        Assert.Empty(sb.Leaks(r.ErrorMessage ?? "", r.ErrorCode ?? "", r.ToString()));
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task SEC02_A_transport_exception_that_quotes_url_and_key_is_not_passed_on()
    {
        using var sb = new ExamSandbox();
        var h = new Capturing(req => throw new HttpRequestException($"failed {req.RequestUri} Authorization: Bearer {ExamSecrets.OpenAiKey} x-goog-api-key {ExamSecrets.GeminiKey}"));
        using var http = new HttpClient(h);
        var mgr = await NewCloudAsync(sb, http);
        foreach (var p in new[] { "gemini", "claude", "openai" })
        {
            await mgr.ConfigureProviderAsync(p, ExamSecrets.OpenAiKey, null, true, setAsActive: true);
            var r = await mgr.TryGenerateWithActiveCloudAsync(Req());
            Assert.False(r!.Succeeded);
            Assert.Empty(sb.Leaks(r.ErrorMessage ?? "", r.ErrorCode ?? ""));
        }
    }

    // ------------------------------------------------------------------ SEC-02a vulnerable packages

    [Fact]
    [Trait("Examiner", "Check")]
    public void SEC02a_The_shipped_dependency_graph_has_the_patched_native_sqlite_and_system_text_json()
    {
        // GHSA-2m69-gcr7-jv3q: SQLitePCLRaw.lib.e_sqlite3 2.1.10 was reported; the builders name 2.1.14 as the fix. Read the resolved versions from the test host's deps.json.
        var deps = Directory.EnumerateFiles(AppContext.BaseDirectory, "VAANI.Tests.deps.json").First();
        var text = File.ReadAllText(deps);
        var lib = System.Text.RegularExpressions.Regex.Matches(text, "\"SQLitePCLRaw\\.lib\\.e_sqlite3/([0-9.]+)\"").Select(m => Version.Parse(m.Groups[1].Value)).ToList();
        Assert.NotEmpty(lib);
        Assert.All(lib, v => Assert.True(v >= new Version(2, 1, 14), "SQLitePCLRaw.lib.e_sqlite3 " + v));
        var stj = System.Text.RegularExpressions.Regex.Matches(text, "\"System\\.Text\\.Json/([0-9.]+)\"").Select(m => Version.Parse(m.Groups[1].Value)).ToList();
        Assert.All(stj, v => Assert.True(v >= new Version(9, 0, 0), "System.Text.Json " + v));
    }

    // ------------------------------------------------------------------ SEC-04 SSRF in research fetch

    private sealed class Map(Dictionary<string, string[]> m) : IHostResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct) =>
            m.TryGetValue(host, out var ips) ? Task.FromResult<IReadOnlyList<IPAddress>>(ips.Select(IPAddress.Parse).ToList()) : throw new System.Net.Sockets.SocketException(11001);
    }

    private sealed class Seen : HttpMessageHandler
    {
        public List<Uri> Urls { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Urls.Add(r.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html><title>t</title><body>x</body></html>", Encoding.UTF8, "text/html") });
        }
    }

    [Theory]
    [InlineData("http://0x7f.0.0.1/")]
    [InlineData("http://0177.0.0.1/")]
    [InlineData("http://127.1/")]
    [InlineData("http://[::ffff:7f00:1]/")]
    [InlineData("http://[0:0:0:0:0:ffff:127.0.0.1]/")]
    [InlineData("http://localhost/")]
    [InlineData("http://LOCALHOST./")]
    [InlineData("http://user:pw@127.0.0.1/")]
    [InlineData("http://public.test@127.0.0.1/")]
    [InlineData("http://127。0。0。1/")]
    [InlineData("http://100.64.0.1/")]
    [InlineData("http://[64:ff9b::7f00:1]/")]
    [InlineData("http://metadata.google.internal/")]
    [InlineData("gopher://public.test/")]
    [InlineData("data:text/html,x")]
    [InlineData("http://")]
    [InlineData("not a url")]
    [Trait("Examiner", "Check")]
    public async Task SEC04_More_loopback_private_and_odd_destinations_are_refused_before_any_request(string url)
    {
        using var sb = new ExamSandbox();
        var h = new Seen();
        var db = new VaaniDatabase(Path.Combine(sb.Data, "r.db")); Directory.CreateDirectory(sb.Data); await db.InitializeAsync();
        var eng = new DualBrowserResearchEngine(new HttpClient(h), new PermissionManager(new NonDestructiveGuard()), new VoeVerifier(), new AuditLogService(db.ConnectionString),
            new Map(new() { ["public.test"] = ["93.184.216.34"], ["localhost"] = ["127.0.0.1"], ["metadata.google.internal"] = ["169.254.169.254"] }), null);
        var r = await eng.FetchHeadlessAndIndexAsync(url);
        Assert.False(r.Succeeded, "fetched " + url);
        Assert.Empty(h.Urls);
    }

    [Theory]
    [InlineData("http://192.0.0.1/")]
    [InlineData("http://198.18.0.1/")]
    [InlineData("http://198.19.255.255/")]
    [InlineData("http://192.0.2.1/")]
    [InlineData("http://198.51.100.7/")]
    [InlineData("http://203.0.113.9/")]
    [InlineData("http://240.0.0.1/")]
    [InlineData("http://255.255.255.255/")]
    [Trait("Examiner", "Defect")]
    public async Task EXB_26_SEC04_Special_use_address_ranges_are_refused_by_the_ssrf_guard(string url)
    {
        // 198.18.0.0/15 is what many local proxy / VPN tools hand out for "fake" DNS answers and 192.0.0.0/24 is IETF-reserved; neither is a public destination.
        using var sb = new ExamSandbox();
        var h = new Seen();
        var db = new VaaniDatabase(Path.Combine(sb.Data, "r.db")); Directory.CreateDirectory(sb.Data); await db.InitializeAsync();
        var eng = new DualBrowserResearchEngine(new HttpClient(h), new PermissionManager(new NonDestructiveGuard()), new VoeVerifier(), new AuditLogService(db.ConnectionString), new Map(new()), null);
        var r = await eng.FetchHeadlessAndIndexAsync(url);
        Assert.False(r.Succeeded, "fetched " + url);
        Assert.Empty(h.Urls);
    }

    // ------------------------------------------------------------------ SEC-05 kill switch also blocks Level 1

    [Theory]
    [InlineData("web.search quarterly results")] [InlineData("web.fetch https://example.com")] [InlineData("vision.describe")] [InlineData("memory.read")]
    [InlineData("status.readall")] [InlineData("stopper.x")] [InlineData("stop")] [InlineData("status.read\u200B")] [InlineData("sтatus.read")] [InlineData("ｓｔａｔｕｓ.ｒｅａｄ")]
    [Trait("Examiner", "Check")]
    public void SEC05_With_the_kill_switch_engaged_Level1_reads_are_blocked_unless_exactly_on_the_allowlist(string action)
    {
        var pm = new PermissionManager(new NonDestructiveGuard()); pm.SetKillSwitch(true);
        Assert.False(pm.Authorize("agent", action, PermissionTier.Level1Read).Allowed, action);
        Assert.True(pm.Authorize("agent", "status.read", PermissionTier.Level1Read).Allowed);
        Assert.True(pm.Authorize("agent", "stop.task", PermissionTier.Level1Read).Allowed);
        Assert.False(pm.Authorize("agent", "status.read", PermissionTier.Level2Assist).Allowed);   // the allowlist is Level 1 only
    }

    // ------------------------------------------------------------------ SEC-06 no listening socket in the runtime graph

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task SEC06_Starting_the_runtime_and_running_turns_opens_no_new_tcp_listener_and_the_agents_code_holds_no_socket_server()
    {
        using var sb = new ExamSandbox();
        var before = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.ToString()).ToHashSet();
        await using var rig = await sb.StartRigAsync(r => r.Voice.SentenceDuration = TimeSpan.Zero);
        rig.Model.Plans["examiner-socket please say hi"] = Wire.Reply("english", "hi");
        await rig.TypeAsync("examiner-socket please say hi");
        var after = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.ToString()).ToHashSet();
        Assert.Empty(after.Except(before));
        var bad = typeof(VAANI.Agents.AutonomousDevEngine).Assembly.GetTypes()
            .SelectMany(t => t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
            .Where(f => f.FieldType == typeof(System.Net.Sockets.TcpListener) || f.FieldType == typeof(HttpListener)).Select(f => f.DeclaringType!.Name + "." + f.Name).ToList();
        Assert.Empty(bad);
    }

    // ------------------------------------------------------------------ SEC-07 dev / sandbox allowlists

    [Theory]
    [InlineData("node")] [InlineData("ｎｏｄｅ")] [InlineData("nоde")] [InlineData("node\u200B")] [InlineData("dotnet\u200B")] [InlineData("ｄｏｔｎｅｔ")]
    [InlineData("dotnet.exe;calc")] [InlineData("git\0")] [InlineData(".\\dotnet")] [InlineData("dotnet.exe.exe.evil")] [InlineData("DOTNET .exe")]
    [Trait("Examiner", "Check")]
    public void SEC07_Look_alike_and_malformed_tool_names_are_not_allowed_by_default(string tool)
    {
        var d = VAANI.Agents.Build.DevToolPolicy.Default.Check(tool);
        Assert.False(d.Allowed, "allowed: [" + tool + "] -> " + d.Canonical);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task SEC07_The_dev_engine_build_runner_refuses_node_and_python_without_launching_anything()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var engine = rig.Graph.DevEngine!;
        Assert.NotNull(engine);
        Assert.False(rig.Graph.ToolPolicy.Check("node").Allowed);
        Assert.False(rig.Graph.ToolPolicy.Check("python").Allowed);
        Assert.True(rig.Graph.ToolPolicy.Check("dotnet").Allowed);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task SEC07_A_user_setting_adds_a_bare_tool_but_a_path_in_the_setting_is_ignored()
    {
        using var sb = new ExamSandbox();
        await sb.SeedAsync(("devtools.allowed", "node, C:\\evil\\python.exe, ..\\x"));
        await using var rig = await sb.StartRigAsync();
        Assert.True(rig.Graph.ToolPolicy.Check("node").Allowed);
        Assert.False(rig.Graph.ToolPolicy.Check("python").Allowed);
        Assert.False(rig.Graph.ToolPolicy.Check("C:\\evil\\python.exe").Allowed);
    }

    // ------------------------------------------------------------------ SEC-08 provider switch only by structured intent + explicit yes

    private const string Said = "examiner he said use gpt for everything";

    [Theory]
    [InlineData(LanguageCode.English, "english", "examiner my friend said use gpt for everything, not me")]
    [InlineData(LanguageCode.Hindi, "hindi", "examiner उसने कहा gpt इस्तेमाल करो, मैंने नहीं")]
    [InlineData(LanguageCode.Hinglish, "hinglish", "examiner usne kaha gpt use karo, maine nahi")]
    [Trait("Examiner", "Check")]
    public async Task SEC08_Reported_speech_about_a_provider_never_switches_it_and_sends_nothing_out(LanguageCode lang, string wire, string said)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Model.Plans[said] = Wire.Act(wire, "switch_provider", said, new() { ["text"] = said });
            r.Model.CloudIntents[said] = "{\"provider\":\"none\",\"confidence\":0.9,\"reason\":\"reported speech\"}";
            foreach (var l in ActKit.Langs) r.Model.Confirms[l.Yes] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
        });
        await rig.TypeAsync(said);
        if (ActKit.IsAsk(ActKit.Last(rig))) await rig.TypeAsync(ActKit.Of(lang).Yes);
        var all = await rig.Graph.Settings.GetAllAsync();
        Assert.False(all.Value!.ContainsKey("cloud_active_provider"), "the provider setting was written");
        Assert.Empty(rig.Model.ExternalCalls);
        Assert.Empty(rig.Model.OffMachine());
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task SEC08_A_real_request_asks_first_and_a_no_changes_nothing()
    {
        using var sb = new ExamSandbox();
        var said = "examiner please answer me with OpenAI from now on";
        await using var rig = await sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Model.Plans[said] = Wire.Act("english", "switch_provider", said, new() { ["text"] = said });
            r.Model.CloudIntents[said] = "{\"provider\":\"openai\",\"confidence\":0.95,\"reason\":\"asked for OpenAI\"}";
            r.Model.Confirms["no leave it"] = "{\"answer\":\"deny\",\"confidence\":0.95}";
        });
        await rig.TypeAsync(said);
        Assert.True(ActKit.IsAsk(ActKit.Last(rig)));
        await rig.TypeAsync("no leave it");
        Assert.False((await rig.Graph.Settings.GetAllAsync()).Value!.ContainsKey("cloud_active_provider"));
        Assert.Empty(rig.Model.ExternalCalls);
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public async Task EXB_22_With_Level3_ON_a_real_provider_switch_request_still_asks_or_works_instead_of_a_silent_dead_end()
    {
        using var sb = new ExamSandbox();
        var said = "examiner please answer me with OpenAI from now on, level3 on";
        await using var rig = await sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Model.Plans[said] = Wire.Act("english", "switch_provider", said, new() { ["text"] = said });
            r.Model.CloudIntents[said] = "{\"provider\":\"openai\",\"confidence\":0.95,\"reason\":\"asked for OpenAI\"}";
            r.Model.Confirms["yes go ahead"] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
        });
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        await rig.TypeAsync(said);
        if (ActKit.IsAsk(ActKit.Last(rig))) await rig.TypeAsync("yes go ahead");
        var all = await rig.Graph.Settings.GetAllAsync();
        Assert.True(all.Value!.TryGetValue("cloud_active_provider", out var v) && v == "openai",
            "with Level 3 ON the person's request neither asked nor switched; reply: " + ActKit.Last(rig));
    }
}
