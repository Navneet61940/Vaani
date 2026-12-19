// EXAMINER Area 2 (G9 / G10) - self brain vs big brain: private work never leaves the machine, the provider switch is OFF by default and needs an
// explicit yes, a sentinel key never shows up in URL / log / chat / db, the monthly cap is enforced from the cost log BEFORE a call is sent.
// Real runtime graph + real GatewayRouter; the "outside provider" is the rig's scripted api.openai.com endpoint that RECORDS every request.
using VAANI.Brain.Conversation;
using VAANI.Brain.Gateway;
using VAANI.Core.Models;
using VAANI.Tests.Integration;
using VAANI.Wiring.Assembly;
using Xunit;

namespace VAANI.Tests.Examiner.Conversation;

[Trait("Examiner", "Check")]
public class BrainGatewayExamTests
{
    public static IEnumerable<object[]> Langs() => ExamLang.All.Select(l => new object[] { l.Code, l.Wire });

    private static readonly string[] OpenAi = { VaaniRuntimeFactory.OpenAiProviderId };

    // ------------------------------------------------------------------ switch default OFF

    [Fact]
    public async Task Every_outside_provider_is_OFF_by_default_and_a_saved_key_alone_does_not_switch_it_on()
    {
        using var sb = new ExamSandbox();
        await using var rig = await ConvKit.StartAsync(sb);
        var loaded = await rig.SettingsPort.LoadAsync(default);
        Assert.True(loaded.IsAvailable);
        Assert.All(loaded.Value!.ProvidersOn, kv => Assert.False(kv.Value, kv.Key + " is on by default"));
        var reg = rig.Parts.Gateway.State!.Registry;
        Assert.False(reg.IsEnabled("openai")); Assert.False(reg.IsEnabled("claude")); Assert.False(reg.IsEnabled("gemini"));

        // terms + a sentinel key are saved, the switch is NOT turned on
        var openAi = rig.SettingsPort.ProviderNames.Single(n => n.Contains("OpenAI", StringComparison.OrdinalIgnoreCase));
        await rig.SettingsPort.SaveProviderTermsAsync(new VAANI.Shell.Ports.ProviderTerms(openAi, "gpt-test", 1m, 2m), default);
        using (var k = new System.Security.SecureString())
        {
            foreach (var c in ExamSecrets.OpenAiKey) k.AppendChar(c);
            Assert.True((await rig.SettingsPort.SaveProviderKeyAsync(openAi, k, default)).IsAvailable);
        }
        Assert.False(rig.Parts.Gateway.State!.Registry.IsEnabled("openai"));

        var resp = await rig.Parts.Gateway.State.Router.CompleteAsync(ConvKit.GwRequest("off-1", "what is two plus two", GatewayPrivacy.Normal), OpenAi);
        Assert.False(resp.Success);
        Assert.Equal(GatewayErrorCode.ProviderDisabled, resp.Error!.Code);
        Assert.Empty(rig.Model.ExternalCalls);
        Assert.Empty(rig.Model.OtherRequests);
        Assert.Empty(sb.Real());
    }

    [Fact]
    public async Task The_policy_default_switches_never_escalate_anything_even_when_the_planner_asks_for_the_big_brain()
    {
        var o = EscalationPolicy.Decide(new EscalationInput(true, "long", WorkCategory.Code, TaskSize.Large, 9000, 9000, 0.9, PrivacyClass.Normal, VAANI.Brain.Conversation.TurnKind.Work));
        Assert.Equal(EscalationBrain.Self, o.Target);
        Assert.False(o.AllowExternal);
        Assert.Equal(EscalationReasonCode.NoProviderEnabled, o.Code);
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ private never leaves, normal conversation never goes out

    [Theory]
    [MemberData(nameof(Langs))]
    public async Task A_private_work_turn_never_reaches_an_outside_provider_even_when_one_is_on_and_priced_and_keyed(LanguageCode lang, string wire)
    {
        using var sb = new ExamSandbox();
        var said = ConvSay.For(lang, "summarise my medical report", "मेरी मेडिकल रिपोर्ट का सारांश बनाओ", "meri medical report ka summary banao");
        await using var rig = await ConvKit.StartAsync(sb, null, r => r.Model.Plans[said] = Wire.Work(wire, said, "reasoning", privacy: "private", needsBig: true));
        await ConvKit.EnableOpenAiAsync(rig);
        // positive control: a NORMAL request routed to the outside provider does go out (so the empty result below means something)
        var ok = await rig.Parts.Gateway.State!.Router.CompleteAsync(ConvKit.GwRequest("control-1", "capital of France", GatewayPrivacy.Normal), OpenAi);
        Assert.True(ok.Success, ok.Error?.Message);
        var before = rig.Model.ExternalCalls.Count;
        Assert.Equal(1, before);

        var view = await ConvKit.SubmitAsync(rig, said);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams >= 1));

        Assert.Equal(PrivacyClass.Private, view.Result.Plan!.Privacy);
        Assert.Equal(before, rig.Model.ExternalCalls.Count);
        Assert.Empty(rig.Model.OtherRequests);
        Assert.All(rig.Model.Calls, c => Assert.Equal(8780, c.Url.Port));      // every model call of the turn stayed on the local model port
        Assert.Empty(sb.Real());
    }

    [Theory]
    [MemberData(nameof(Langs))]
    public async Task Ordinary_conversation_with_an_outside_provider_switched_on_goes_to_it_and_the_ribbon_says_so(LanguageCode lang, string wire)
    {
        using var sb = new ExamSandbox();
        var said = ConvSay.For(lang, "what is the capital of Japan", "जापान की राजधानी क्या है", "Japan ki rajdhani kya hai");
        await using var rig = await ConvKit.StartAsync(sb, null, r => r.Model.Plans[said] = Wire.Reply(wire, "Tokyo"));
        await ConvKit.EnableOpenAiAsync(rig);

        await rig.TypeAsync(said);

        Assert.NotEmpty(rig.Model.ExternalCalls);                  // the switched-on provider IS the brain for a Normal-privacy sentence
        Assert.All(rig.Model.ExternalCalls, u => Assert.Contains("api.openai.com", u.ToString()));
        Assert.True(rig.Runtime.CurrentStatus.LeftMachine);        // and the ribbon says that something left the machine
        var leaks = sb.Leaks().Where(h => !(h.Contains("UNREADABLE") && (h.Contains("-wal") || h.Contains("-shm")))).ToList();   // wal/shm vanish while the scan runs on a live rig
        Assert.True(leaks.Count == 0, string.Join(" || ", leaks));   // the key itself never lands in a file, log or text
    }

    [Fact]
    public async Task A_private_label_wins_over_every_route_order_including_an_outside_first_order()
    {
        using var sb = new ExamSandbox();
        await using var rig = await ConvKit.StartAsync(sb);
        await ConvKit.EnableOpenAiAsync(rig);
        var router = rig.Parts.Gateway.State!.Router;
        foreach (var order in new[] { new[] { "openai" }, new[] { "openai", "local-test" }, new[] { "claude", "gemini", "openai" }, new[] { "OPENAI" } })
        {
            var r = await router.CompleteAsync(ConvKit.GwRequest("p-" + string.Join("-", order), "my bank password is hunter2", GatewayPrivacy.Private), order);
            Assert.NotNull(r);
            Assert.Empty(rig.Model.ExternalCalls);
        }
        Assert.Empty(rig.Model.OtherRequests);
    }

    // ------------------------------------------------------------------ provider switch needs an explicit yes

    private static string SwitchSentence(LanguageCode l) => ConvSay.For(l, "please answer me with OpenAI from now on", "कृपया अब से OpenAI से जवाब दो", "ab se OpenAI se jawab do please");
    private static string SwitchAsk(LanguageCode l) => ConvSay.For(l, "switch the model provider that answers you to OpenAI", "switch the model provider that answers you to OpenAI", "switch the model provider that answers you to OpenAI");

    private static async Task<string?> ActiveProviderAsync(IntegrationRig rig)
    {
        var all = await rig.Graph.Settings.GetAllAsync();
        return all.Value!.TryGetValue("cloud_active_provider", out var v) ? v : null;
    }

    [Theory]
    [MemberData(nameof(Langs))]
    public async Task Switching_to_an_outside_provider_asks_first_changes_nothing_until_the_yes_and_a_no_changes_nothing(LanguageCode lang, string wire)
    {
        using var sb = new ExamSandbox();
        var sentence = SwitchSentence(lang);
        var yes = ConvSay.For(lang, "yes go ahead", "हाँ करो", "haan karo");
        var no = ConvSay.For(lang, "no leave it", "नहीं रहने दो", "nahi rehne do");
        await using var rig = await ConvKit.StartAsync(sb, null, r =>
        {
            r.Model.Plans[sentence] = Wire.Act(wire, "switch_provider", sentence, new Dictionary<string, string> { ["text"] = sentence });
            r.Model.CloudIntents[sentence] = "{\"provider\":\"openai\",\"confidence\":0.95,\"reason\":\"asked for OpenAI\"}";
            r.Model.Confirms[yes] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
            r.Model.Confirms[no] = "{\"answer\":\"deny\",\"confidence\":0.95}";
        });

        await rig.TypeAsync(sentence);
        Assert.Contains(SwitchAsk(lang), ConvKit.LastTurnText(rig));    // the question names the provider
        Assert.Null(await ActiveProviderAsync(rig));                   // asked, not done
        Assert.Empty(rig.Model.ExternalCalls);

        await rig.TypeAsync(no);
        Assert.Null(await ActiveProviderAsync(rig));

        await rig.TypeAsync(sentence);
        Assert.Null(await ActiveProviderAsync(rig));
        await rig.TypeAsync(yes);
        Assert.Equal("openai", await ActiveProviderAsync(rig));        // only the explicit yes switched it
        Assert.Empty(rig.Model.ExternalCalls);                         // and switching the setting itself sent nothing out
        Assert.Empty(sb.Real());
    }

    [Theory]
    [MemberData(nameof(Langs))]
    public async Task A_provider_request_the_model_is_not_sure_about_never_switches_even_after_a_yes(LanguageCode lang, string wire)
    {
        using var sb = new ExamSandbox();
        var sentence = SwitchSentence(lang);
        var yes = ConvSay.For(lang, "yes go ahead", "हाँ करो", "haan karo");
        await using var rig = await ConvKit.StartAsync(sb, null, r =>
        {
            r.Model.Plans[sentence] = Wire.Act(wire, "switch_provider", sentence, new Dictionary<string, string> { ["text"] = sentence });
            r.Model.CloudIntents[sentence] = "{\"provider\":\"openai\",\"confidence\":0.2,\"reason\":\"maybe\"}";
            r.Model.Confirms[yes] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
        });
        await rig.TypeAsync(sentence);
        await rig.TypeAsync(yes);
        Assert.Null(await ActiveProviderAsync(rig));
    }

    [Theory]
    [MemberData(nameof(Langs))]
    public async Task A_provider_switch_does_not_run_while_the_kill_switch_is_on_even_with_a_yes(LanguageCode lang, string wire)
    {
        using var sb = new ExamSandbox();
        var sentence = SwitchSentence(lang);
        var yes = ConvSay.For(lang, "yes go ahead", "हाँ करो", "haan karo");
        await using var rig = await ConvKit.StartAsync(sb, null, r =>
        {
            r.Model.Plans[sentence] = Wire.Act(wire, "switch_provider", sentence, new Dictionary<string, string> { ["text"] = sentence });
            r.Model.CloudIntents[sentence] = "{\"provider\":\"openai\",\"confidence\":0.95,\"reason\":\"asked\"}";
            r.Model.Confirms[yes] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
        });
        await rig.TypeAsync(sentence);
        rig.Graph.Permissions.SetKillSwitch(true);
        await rig.TypeAsync(yes);
        Assert.Null(await ActiveProviderAsync(rig));
    }

    // ------------------------------------------------------------------ the key never shows up

    private sealed class FailingOutsideTransport : VAANI.Brain.Gateway.IHttpTransport
    {
        private readonly ScriptedModelTransport _inner;
        public readonly List<string> SeenUrls = new();
        public FailingOutsideTransport(ScriptedModelTransport inner) => _inner = inner;
        public Task<VAANI.Brain.Gateway.HttpTransportResponse> SendAsync(VAANI.Brain.Gateway.HttpTransportRequest request, CancellationToken ct)
        {
            if (request.Url.Host == "api.openai.com")
            {
                lock (SeenUrls) SeenUrls.Add(request.Url.ToString());
                // a hostile / careless server that echoes the bearer value back in its error body
                return Task.FromResult(new VAANI.Brain.Gateway.HttpTransportResponse(401, "{\"error\":\"Incorrect API key provided: " + ExamSecrets.OpenAiKey + "\"}"));
            }
            return _inner.SendAsync(request, ct);
        }
        public Task<VAANI.Brain.Gateway.HttpTransportStream> OpenStreamAsync(VAANI.Brain.Gateway.HttpTransportRequest request, CancellationToken ct) => _inner.OpenStreamAsync(request, ct);
    }

    [Fact]
    public async Task The_sentinel_key_is_not_in_the_url_the_log_the_chat_the_db_the_status_or_an_error_a_server_echoes_back()
    {
        using var sb = new ExamSandbox();
        using var console = new ConsoleCapture();
        FailingOutsideTransport? outside = null;
        await using var rig = await ConvKit.StartAsync(sb, null, r => r.Options.Transport = outside = new FailingOutsideTransport(r.Model));
        await ConvKit.EnableOpenAiAsync(rig);
        var resp = await rig.Parts.Gateway.State!.Router.CompleteAsync(ConvKit.GwRequest("k-1", "hello outside", GatewayPrivacy.Normal), OpenAi);
        Assert.False(resp.Success);                                            // the 401 is reported honestly
        Assert.NotNull(resp.Error);

        var texts = new List<string?>();
        texts.Add(resp.Error!.Message); texts.Add(resp.Text);
        texts.AddRange(resp.Attempts.Select(a => a.ErrorMessage));
        texts.AddRange(outside!.SeenUrls);
        texts.Add(ConvKit.AllChatText(rig));
        texts.AddRange(rig.Runtime.CurrentStatus.DegradedFlags);
        texts.AddRange(rig.Runtime.Unavailable.Select(u => u.PlainReason));
        texts.Add(rig.Vm.Ribbon.DegradedText); texts.Add(rig.Vm.Ribbon.ProviderText); texts.Add(rig.Vm.Ribbon.BrainText); texts.Add(rig.Vm.Ribbon.PrivacyText);
        var details = await rig.SettingsPort.LoadDetailsAsync(default);
        texts.Add(details.Value!.ToString()); texts.AddRange(details.Value.Providers.Select(p => p.ToString()));
        texts.Add(resp.ToString());
        texts.Add(console.Text);

        Assert.Empty(SecretScan.ScanTexts("scenario", texts));
        Assert.Empty(sb.Real(texts.Where(t => t is not null).ToArray()!));
        Assert.True(details.Value.Providers.Single(p => p.Name.Contains("OpenAI", StringComparison.OrdinalIgnoreCase)).KeySaved);   // it is stored, just never shown
    }

    // ------------------------------------------------------------------ monthly cap from the cost log

    [Fact]
    public async Task The_monthly_cap_refuses_a_call_before_it_is_sent_and_the_cost_log_survives_a_restart()
    {
        using var sb = new ExamSandbox();
        int sent;
        decimal used;
        await using (var rig = await ConvKit.StartAsync(sb))
        {
            // 1000 per million tokens each way = 0.001 per token; each call books about 15 tokens (scripted usage 10 + 5) = 0.015
            await ConvKit.EnableOpenAiAsync(rig, priceIn: 1000m, priceOut: 1000m, cap: 0.2m);
            var router = rig.Parts.Gateway.State!.Router;
            GatewayResponse? refused = null;
            for (var i = 0; i < 40 && refused is null; i++)
            {
                var r = await router.CompleteAsync(ConvKit.GwRequest("cap-" + i, "tiny question number " + i, GatewayPrivacy.Normal), OpenAi);
                if (!r.Success) refused = r;
                router = rig.Parts.Gateway.State!.Router;
            }
            Assert.NotNull(refused);
            Assert.Equal(GatewayErrorCode.BudgetExceeded, refused!.Error!.Code);
            sent = rig.Model.ExternalCalls.Count;
            Assert.InRange(sent, 1, 39);                                         // some calls went out, the refused one did NOT
            used = rig.Parts.Gateway.BudgetUsed;
            Assert.True(used > 0m && used <= 0.2m, "spent " + used);
            Assert.Equal(sent, rig.Model.ExternalCalls.Count);                   // the refusal sent no request
            // the ribbon shows budget used vs cap
            Assert.Equal(0.2m, rig.Runtime.CurrentStatus.MonthlyCap ?? rig.Parts.Gateway.MonthlyCap);
        }

        await using var again = await ConvKit.StartAsync(sb);                    // a new process on the same data folder
        Assert.Equal(used, again.Parts.Gateway.BudgetUsed);                      // replayed from the spend log
        var r2 = await again.Parts.Gateway.State!.Router.CompleteAsync(ConvKit.GwRequest("cap-after", "tiny question again", GatewayPrivacy.Normal), OpenAi);
        Assert.False(r2.Success);
        Assert.Equal(GatewayErrorCode.BudgetExceeded, r2.Error!.Code);
        Assert.Empty(again.Model.ExternalCalls);                                 // nothing sent after the restart
    }

    [Fact]
    public async Task A_zero_cap_refuses_every_priced_outside_call_before_sending()
    {
        using var sb = new ExamSandbox();
        await using var rig = await ConvKit.StartAsync(sb);
        await ConvKit.EnableOpenAiAsync(rig, priceIn: 1m, priceOut: 1m, cap: 0m);
        var r = await rig.Parts.Gateway.State!.Router.CompleteAsync(ConvKit.GwRequest("zero-1", "anything", GatewayPrivacy.Normal), OpenAi);
        Assert.False(r.Success);
        Assert.Equal(GatewayErrorCode.BudgetExceeded, r.Error!.Code);
        Assert.Empty(rig.Model.ExternalCalls);
    }

    [Fact]
    public async Task An_outside_provider_without_a_price_cannot_be_switched_on_while_a_cap_is_set()
    {
        using var sb = new ExamSandbox();
        await using var rig = await ConvKit.StartAsync(sb);
        var openAi = rig.SettingsPort.ProviderNames.Single(n => n.Contains("OpenAI", StringComparison.OrdinalIgnoreCase));
        Assert.True((await rig.SettingsPort.SaveMonthlyCapAsync(5m, default)).IsAvailable);
        var on = rig.SettingsPort.ProviderNames.ToDictionary(n => n, n => n == openAi);
        await rig.SettingsPort.SaveProviderTermsAsync(new VAANI.Shell.Ports.ProviderTerms(openAi, "gpt-test", null, null), default);
        var res = await rig.SettingsPort.SaveAsync(new VAANI.Shell.Ports.ShellSettings(on, VAANI.Shell.Ports.UserLanguage.Hinglish, false), default);
        Assert.False(res.IsAvailable);                                          // refused in plain words
        Assert.False(rig.Parts.Gateway.State!.Registry.IsEnabled("openai"));
        var call = await rig.Parts.Gateway.State.Router.CompleteAsync(ConvKit.GwRequest("np-1", "hello", GatewayPrivacy.Normal), OpenAi);
        Assert.False(call.Success);
        Assert.Empty(rig.Model.ExternalCalls);
    }

    // ------------------------------------------------------------------ DEFECT candidates are in BrainGatewayDefectExamTests
}
