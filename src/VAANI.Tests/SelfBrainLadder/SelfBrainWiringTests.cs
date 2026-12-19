// The composition: the self brain is registered in the gateway AFTER the hosting and ladder-only (never in the default brain route), the ladder's
// call and the confirmation fallback go through the real router with typed failures, the real settings store applies values (language now,
// support mode in the process), the health item is typed when files are missing - and, end to end through the REAL runtime graph
// (VaaniRuntimeFactory + view-model) with the hosting down: the self brain answers, asks before acting, changes her own setting after "haan",
// and the internet rung asks and answers with its source.
using VAANI.App.Core;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Gateway;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Models;
using VAANI.Diagnostics;
using VAANI.Storage;
using VAANI.Tests.Integration;
using VAANI.Wiring.Models;
using VAANI.Wiring.Persistence;
using VAANI.Wiring.SelfBrain;
using Xunit;

namespace VAANI.Tests.SelfBrainLadder;

public class SelfBrainWiringTests
{
    // ---- gateway registration ----

    private sealed class MemSecrets : ISecretProvider
    {
        public bool TryGetSecret(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SecretValue? value) { value = null; return false; }
    }

    private static async Task<(GatewayHub Hub, string Dir)> HubAsync(ISelfBrainEndpoint self, IHttpTransport transport)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-sb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var db = new VaaniDatabase(Path.Combine(dir, "k.db"));
        await db.InitializeAsync();
        var settings = new SettingsService(new SettingsRepository(db));
        var defs = new List<ProviderDefinition>
        {
            new("local-test", "Local test server", BrainProviderKind.Local, new Uri("http://127.0.0.1:8780"), "qwen", null, new ProviderCapabilities(Streaming: false)),
            SelfBrainWiring.Definition(self),
        };
        var hub = new GatewayHub(defs, new ProviderSettingsStore(settings, defs), new MemSecrets(), transport);
        Assert.Null(await hub.ReloadAsync());
        return (hub, dir);
    }

    [Fact]
    public async Task The_self_brain_is_registered_after_the_hosting_and_only_on_the_ladder_route()
    {
        var (hub, _) = await HubAsync(new FakeEndpoint(), new SseTransport());
        var s = hub.State!;
        Assert.Equal(new[] { "local-test" }, s.LocalOrder);                       // the planner's default route never reaches the 2B
        Assert.Equal(new[] { SelfBrainNames.ProviderId }, s.LadderOrder);
        Assert.True(s.Registry.TryGet(SelfBrainNames.ProviderId, out var p, out var on));
        Assert.True(on);
        Assert.Equal(BrainProviderKind.Local, p!.Kind);
        Assert.Empty(s.Problems);
        Assert.Equal("local-test", ModelDelegates.FirstReachable(s, s.LocalOrder, GatewayPrivacy.Private)!.Id);
        Assert.Null(new BrainTimeBudget(() => s).RemoteProviderId());          // the hosting budget logic is untouched
    }

    [Fact]
    public async Task The_ladder_call_goes_through_the_router_with_the_schema_and_returns_the_text()
    {
        var t = new SseTransport { Answer = r => r.JsonBody!.Contains("json_schema", StringComparison.Ordinal) ? "{\"kind\":\"reply\"}" : "plain" };
        var (hub, _) = await HubAsync(new FakeEndpoint(), t);
        var call = SelfBrainWiring.Call(() => hub.State, new FakeEndpoint());
        Assert.Equal("{\"kind\":\"reply\"}", await call(SelfBrainPrompt.BuildRequest("hi", ConversationContext.Empty), CancellationToken.None));
        Assert.Contains("\"temperature\":0", t.Requests[0].JsonBody);
    }

    [Theory]
    [InlineData(SelfBrainFaultKind.FilesMissing, SelfBrainCallFailure.NotInstalled)]
    [InlineData(SelfBrainFaultKind.NotEnoughMemory, SelfBrainCallFailure.NotEnoughMemory)]
    [InlineData(SelfBrainFaultKind.Crashed, SelfBrainCallFailure.NotRunning)]
    [InlineData(SelfBrainFaultKind.ReadyTimeout, SelfBrainCallFailure.Timeout)]
    public async Task A_self_brain_that_cannot_run_is_a_typed_ladder_failure_without_any_request(SelfBrainFaultKind fault, SelfBrainCallFailure expected)
    {
        var t = new SseTransport();
        var ep = new FakeEndpoint { Fault = new(fault, "x") };
        var (hub, _) = await HubAsync(ep, t);
        var e = await Assert.ThrowsAsync<SelfBrainCallException>(() => SelfBrainWiring.Call(() => hub.State, ep)(SelfBrainPrompt.BuildRequest("hi", null), CancellationToken.None));
        Assert.Equal(expected, e.Failure);
        Assert.Empty(t.Requests);
    }

    [Fact]
    public async Task A_server_error_after_start_is_typed_and_the_gateway_is_not_started_is_too()
    {
        var t = new SseTransport { Status = 500 };
        var (hub, _) = await HubAsync(new FakeEndpoint(), t);
        var e = await Assert.ThrowsAsync<SelfBrainCallException>(() => SelfBrainWiring.Call(() => hub.State, new FakeEndpoint())(SelfBrainPrompt.BuildRequest("x", null), CancellationToken.None));
        Assert.Equal(SelfBrainCallFailure.NotRunning, e.Failure);
        var none = await Assert.ThrowsAsync<SelfBrainCallException>(() => SelfBrainWiring.Call(() => null, new FakeEndpoint())(SelfBrainPrompt.BuildRequest("x", null), CancellationToken.None));
        Assert.Equal(SelfBrainCallFailure.NotRunning, none.Failure);
    }

    // ---- the fallback of helper calls that must be answered (the yes/no confirmation) ----

    [Fact]
    public async Task The_primary_answers_first_and_the_self_brain_is_not_called()
    {
        var self = new ScriptedSelfBrain();
        var f = SelfBrainWiring.WithFallback((_, _) => Task.FromResult("hosting"), self.CallAsync, SelfBrainWiring.ConfirmSchema);
        Assert.Equal("hosting", await f(new ModelRequest("s", "p", 80), CancellationToken.None));
        Assert.Empty(self.Requests);
    }

    [Fact]
    public async Task When_the_hosting_cannot_answer_the_same_request_goes_to_the_self_brain_with_the_confirm_grammar()
    {
        var self = new ScriptedSelfBrain { Answer = _ => "{\"answer\":\"confirm\",\"confidence\":0.9}" };
        var f = SelfBrainWiring.WithFallback((_, _) => throw new ModelUnavailableException(GatewayErrorCode.Transport, "down"), self.CallAsync, SelfBrainWiring.ConfirmSchema);
        Assert.Equal("{\"answer\":\"confirm\",\"confidence\":0.9}", await f(new ModelRequest("SYS", "PROMPT", 80), CancellationToken.None));
        var r = Assert.Single(self.Requests);
        Assert.Equal("SYS", r.System);
        Assert.Equal("PROMPT", r.Prompt);
        Assert.Equal(SelfBrainWiring.ConfirmSchema, r.JsonSchema);
        Assert.Equal(VAANI.Wiring.Actions.ConfirmAnswerKind.Confirm, VAANI.Wiring.Actions.ConfirmationResolver.Parse(await f(new ModelRequest("s", "p", 80), CancellationToken.None)).Kind);
    }

    [Fact]
    public async Task Both_failing_rethrows_the_hosting_error_and_a_caller_cancel_never_falls_back()
    {
        var self = new ScriptedSelfBrain { Fail = new SelfBrainCallException(SelfBrainCallFailure.NotInstalled, "x") };
        var first = new ModelUnavailableException(GatewayErrorCode.Transport, "down");
        var f = SelfBrainWiring.WithFallback((_, _) => throw first, self.CallAsync, null);
        Assert.Same(first, await Assert.ThrowsAsync<ModelUnavailableException>(() => f(new ModelRequest("s", "p", 80), CancellationToken.None)));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var self2 = new ScriptedSelfBrain();
        var g = SelfBrainWiring.WithFallback((_, ct) => Task.FromException<string>(new OperationCanceledException(ct)), self2.CallAsync, null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => g(new ModelRequest("s", "p", 80), cts.Token));
        Assert.Empty(self2.Requests);
    }

    // ---- the real settings store ----

    private static async Task<SettingsService> SettingsAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-ss-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var db = new VaaniDatabase(Path.Combine(dir, "k.db"));
        await db.InitializeAsync();
        return new SettingsService(new SettingsRepository(db));
    }

    [Fact]
    public async Task The_store_writes_through_the_settings_service_and_applies_the_change()
    {
        var settings = await SettingsAsync();
        var applied = new List<(string, string)>();
        var store = new SelfSettingsStore(settings, (k, v) => applied.Add((k, v)));
        Assert.Equal("", await store.ReadAsync("conversation.language", CancellationToken.None));
        Assert.Null(await store.WriteAsync("conversation.language", "en", CancellationToken.None));
        Assert.Equal("en", await store.ReadAsync("conversation.language", CancellationToken.None));
        Assert.Equal(("conversation.language", "en"), Assert.Single(applied));
    }

    [Fact]
    public async Task Support_mode_is_switched_in_the_process_and_stored_as_its_expiry()
    {
        var settings = await SettingsAsync();
        var store = new SelfSettingsStore(settings);
        try
        {
            Assert.Null(await store.WriteAsync(SupportMode.SettingKey, "on", CancellationToken.None));
            Assert.True(SupportMode.IsOn);
            var stored = await store.ReadAsync(SupportMode.SettingKey, CancellationToken.None);
            Assert.True(DateTimeOffset.TryParse(stored, out var until));
            Assert.True(until <= DateTimeOffset.UtcNow + SupportMode.MaxDuration + TimeSpan.FromMinutes(1));
            Assert.Equal("on", SelfSettings.Display(SelfSettings.Find("support_mode")!, stored, LanguageCode.English));
            Assert.Null(await store.WriteAsync(SupportMode.SettingKey, "off", CancellationToken.None));
            Assert.False(SupportMode.IsOn);
            Assert.Equal("", await store.ReadAsync(SupportMode.SettingKey, CancellationToken.None));
        }
        finally { SupportMode.Set(null); }
    }

    // ---- health ----

    [Fact]
    public async Task Missing_self_brain_files_are_a_typed_amber_health_item_not_a_crash()
    {
        var server = new VAANI.Native.SelfBrain.SelfBrainServer(new VAANI.Native.SelfBrain.SelfBrainServerOptions(@"C:\nope\llama-server.exe", @"C:\nope\m.gguf"), fileExists: _ => false);
        var r = await new SelfBrainHealthProbe(server).RunAsync(new ProbeContext(TimeSpan.FromSeconds(5), false), CancellationToken.None);
        var item = Assert.Single(r.Health);
        Assert.Equal(HealthStatus.Amber, item.Status);
        Assert.Equal("health.selfbrain.fix_files", item.FixKey);
        Assert.False((bool)r.Data["server_present"]!);
        Assert.Equal("NotStarted", (string)r.Data["state"]!);
        Assert.False(string.IsNullOrWhiteSpace(VAANI.Shell.Theme.UiText.Get("health.selfbrain.title", VAANI.Shell.Theme.UiLanguage.Hindi)));
    }

    [Fact]
    public async Task Present_files_are_a_green_health_item_and_nothing_is_started()
    {
        var launcher = new FakeLauncher();
        var server = new VAANI.Native.SelfBrain.SelfBrainServer(new VAANI.Native.SelfBrain.SelfBrainServerOptions("s.exe", "m.gguf"), launcher, fileExists: _ => true, freeRamBytes: () => 16L << 30);
        var r = await new SelfBrainHealthProbe(server).RunAsync(new ProbeContext(TimeSpan.FromSeconds(5), false), CancellationToken.None);
        Assert.Equal(HealthStatus.Green, Assert.Single(r.Health).Status);
        Assert.Empty(launcher.Starts);
    }

    // ---- end to end through the REAL runtime graph, hosting down ----

    /// <summary>The rig's model transport with the hosting made unreachable and a llama-server stand-in for the self brain's port.</summary>
    private sealed class LadderTransport(ScriptedModelTransport inner, SseTransport self, int selfPort) : IHttpTransport
    {
        public bool HostingDown = true;
        public int HostingCalls;
        public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
        {
            if (HostingDown && request.Url.IsLoopback && request.Url.Port == 8780)
            {
                Interlocked.Increment(ref HostingCalls);
                throw new HttpRequestException("connection refused (hosting is down in this test)");
            }
            return inner.SendAsync(request, ct);
        }
        public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct) =>
            request.Url.IsLoopback && request.Url.Port == selfPort ? self.OpenStreamAsync(request, ct) : inner.OpenStreamAsync(request, ct);
    }

    private static async Task<(IntegrationRig Rig, LadderTransport T, SseTransport Self, FakeWebLookup Web)> StartAsync(IntTemp temp,
        Func<HttpTransportRequest, string> selfAnswer, FakeEndpoint? endpoint = null)
    {
        endpoint ??= new FakeEndpoint { Port = 49777 };
        var self = new SseTransport
        {
            Answer = r => r.JsonBody!.Contains("yes/no question", StringComparison.Ordinal) ? "{\"answer\":\"confirm\",\"confidence\":0.95}" : selfAnswer(r),
        };
        var web = new FakeWebLookup();
        LadderTransport? lt = null;
        var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            lt = new LadderTransport(r.Model, self, endpoint.Port);
            r.Options.Transport = lt;
            r.Options.SelfBrainLadder = true;
            r.Options.SelfBrain = endpoint;
            r.Options.WebLookup = web;
        }, voice: false);
        rig.UseLanguage(LanguageCode.Hinglish);
        return (rig, lt!, self, web);
    }

    private static string Said(VAANI.Wiring.TurnView v) => v.SpokenReply ?? v.Result.ReplyText ?? "";

    [Fact]
    public async Task E2E_hosting_down_the_self_brain_answers_with_the_spoken_step_line()
    {
        using var temp = new IntTemp();
        var (rig, t, self, _) = await StartAsync(temp, _ => ScriptedSelfBrain.Json("reply", "Aapki meeting kal subah das baje hai, aisa aapne bataya tha."));
        await using var _rig = rig;
        await rig.TypeAsync("kal ki meeting kab hai yaad hai tumhe");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 1, 10000));
        var v = rig.ViewsSnapshot().Last();
        Assert.Equal(TurnOutcomeBy.SelfBrain, v.Result.By);
        Assert.False(v.Result.Degraded);
        Assert.Equal("Apne main dimaag tak nahi pahunch paayi, isliye apne dimaag se dekh rahi hoon. Aapki meeting kal subah das baje hai, aisa aapne bataya tha.", Said(v));
        Assert.True(t.HostingCalls >= 1);
        // the rig injects its own self brain (no separate triage server), so the answer is ONE call on the self brain
        Assert.Single(self.Requests);
        Assert.DoesNotContain("soch nahi paa rahi", Said(v));
    }

    [Fact]
    public async Task E2E_she_changes_her_own_language_after_asking_and_the_runtime_switches_now()
    {
        using var temp = new IntTemp();
        var (rig, _, _, _) = await StartAsync(temp, _ => ScriptedSelfBrain.Json("act", "", "settings_set", "language", new() { ["value"] = "en" }));
        await using var _rig = rig;
        await rig.TypeAsync("aaj se mujhse english mein baat karna");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 1, 10000));
        var ask = rig.ViewsSnapshot().Last();
        Assert.True(ask.NeedsConfirmation);
        Assert.Equal("Apne main dimaag tak nahi pahunch paayi, isliye apne dimaag se dekh rahi hoon. Apni setting baat-cheet ki bhasha ko English kar doon?", Said(ask));
        Assert.Equal(LanguageCode.Hinglish, rig.Runtime.LanguageSetting);

        await rig.TypeAsync("haan");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 2, 10000));
        var done = rig.ViewsSnapshot().Last();
        Assert.Contains("se English kar di", Said(done));
        Assert.EndsWith("Pehle jaisa kar dun?", Said(done));
        var stored = await rig.Graph.Settings.GetAllAsync();
        Assert.Equal("en", stored.Value!["conversation.language"]);
        Assert.Equal(LanguageCode.English, rig.Runtime.LanguageSetting);
    }

    [Fact]
    public async Task E2E_a_question_needing_facts_goes_to_the_internet_after_one_yes_and_names_the_source()
    {
        using var temp = new IntTemp();
        var (rig, _, _, web) = await StartAsync(temp, _ => ScriptedSelfBrain.Json("search", "", target: "capital of india"));
        await using var _rig = rig;
        await rig.TypeAsync("bharat ki rajdhani kaunsi hai bata do");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 1, 10000));
        var ask = rig.ViewsSnapshot().Last();
        Assert.True(ask.NeedsConfirmation);
        Assert.EndsWith("Internet par \"capital of india\" dhoondh loon?", Said(ask));
        Assert.Contains("internet par dekhti hoon", Said(ask));
        Assert.Empty(web.Queries);
        await rig.TypeAsync("haan dhoondh lo");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 2, 10000));
        var answer = Said(rig.ViewsSnapshot().Last());
        Assert.Contains("Internet par mila (New Delhi — Wikipedia, en.wikipedia.org)", answer);
        Assert.Single(web.Queries);
    }

    [Fact]
    public async Task E2E_without_the_self_brain_files_she_says_so_and_offers_the_internet_as_one_question()
    {
        using var temp = new IntTemp();
        var (rig, _, self, _) = await StartAsync(temp, _ => "", new FakeEndpoint { Port = 49778, Fault = new(SelfBrainFaultKind.FilesMissing, "no model file") });
        await using var _rig = rig;
        await rig.TypeAsync("modi ki umar kitni hai");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 1, 10000));
        var v = rig.ViewsSnapshot().Last();
        Assert.Contains("Mera apna dimaag is PC par install nahi mila.", Said(v));
        Assert.EndsWith("dhoondh loon?", Said(v));
        Assert.Equal(1, Said(v).Count(c => c == '?'));
        Assert.Empty(self.Requests);
    }

    [Fact]
    public async Task E2E_without_the_self_brain_files_a_question_about_the_person_gets_the_plain_reason_never_an_internet_offer()
    {
        // owner report 2026-12-15: "kal ki meeting kab hai yaad hai tumhe" used to get an internet offer for the sentence itself
        using var temp = new IntTemp();
        var (rig, _, self, _) = await StartAsync(temp, _ => "", new FakeEndpoint { Port = 49778, Fault = new(SelfBrainFaultKind.FilesMissing, "no model file") });
        await using var _rig = rig;
        await rig.TypeAsync("kal ki meeting kab hai yaad hai tumhe");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 1, 10000));
        var v = rig.ViewsSnapshot().Last();
        Assert.Equal(LadderReplies.NoBrain(LanguageCode.Hinglish, BrainMiss.Unreachable, SelfBrainCallFailure.NotInstalled), Said(v));
        Assert.False(v.NeedsConfirmation);
        Assert.DoesNotContain("dhoondh", Said(v));
        Assert.Empty(self.Requests);
    }
}
