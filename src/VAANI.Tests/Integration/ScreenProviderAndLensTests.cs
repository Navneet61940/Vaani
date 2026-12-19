// W6c scenarios 6, 7 and 8: screen click through the guard (real SendInput backend logic over a fake probe + injector), the provider switch
// that needs an explicit yes and persists, private text that never reaches an external provider, and the Screen Lens toggle over the REAL
// model gateway. Only the OS edge (probe / injector / overlay window), the model server script and the clock are fakes.
using VAANI.App.Core;
using VAANI.Brain.Conversation;
using VAANI.Brain.Gateway;
using VAANI.Brain.Screen;
using VAANI.Native.Screen;
using VAANI.Shell.Overlay;
using VAANI.Shell.Startup;
using VAANI.Wiring.Assembly;
using Xunit;

namespace VAANI.Tests.Integration;

public class ScreenProviderAndLensTests
{
    // ------------------------------------------------------------------ scenario 6: screen click

    private static async Task<(IntegrationRig rig, IntProbe probe, IntInjector inj)> ScreenRigAsync(IntTemp temp, Action<IntegrationRig>? more = null)
    {
        var probe = new IntProbe(); var inj = new IntInjector();
        var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Options.ScreenBackend = new SendInputScreenBackend(probe, inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
            r.Model.Plans["click the Save button"] = Wire.Act("english", "screen_click_named", "Save", new Dictionary<string, string> { ["control_type"] = "Button" });
            r.Model.Plans["type my password"] = Wire.Act("english", "screen_type", "hunter2", new Dictionary<string, string> { ["text"] = "hunter2" });
            r.Model.Confirms["yes go ahead"] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
            more?.Invoke(r);
        });
        return (rig, probe, inj);
    }

    [Fact]
    public async Task S6_click_the_save_button_asks_first_then_reaches_the_backend_only_through_the_guard()
    {
        using var temp = new IntTemp();
        var (rig, probe, inj) = await ScreenRigAsync(temp);
        await using var _ = rig;
        Assert.DoesNotContain(rig.Runtime.Unavailable, u => u.Id == "screen_control");

        await rig.TypeAsync("click the Save button");

        var ask = rig.Vm.Conversation.Turns.Last().Text;
        Assert.Contains("click the 'Save' control on the screen", ask);
        Assert.Empty(inj.Snapshot());                       // nothing reached the screen before the person said yes
        Assert.Empty(probe.NamedLookups);

        await rig.TypeAsync("yes go ahead");

        Assert.Equal("Done.", rig.Vm.Conversation.Turns.Last().Text);
        Assert.Equal(new[] { "Save" }, probe.NamedLookups);
        Assert.True(ScreenGeometry.TryToAbsolute(240, 315, new VirtualScreenRect(0, 0, 1920, 1080), out var ax, out var ay));
        Assert.Equal(new[] { $"move {ax},{ay}", "click" }, inj.Snapshot());   // the centre of the control, once
    }

    [Fact]
    public async Task S6_a_password_field_is_refused_and_nothing_is_typed()
    {
        using var temp = new IntTemp();
        var (rig, probe, inj) = await ScreenRigAsync(temp);
        await using var _ = rig;
        probe.Focus = new ScreenElementInfo(100, "Password", "Edit", true, true);

        await rig.TypeAsync("type my password");
        await rig.TypeAsync("yes go ahead");

        var text = rig.Vm.Conversation.Turns.Last().Text;
        Assert.Contains("password field", text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(inj.Snapshot());
    }

    [Fact]
    public async Task S6_with_the_kill_switch_engaged_the_click_never_reaches_the_backend()
    {
        using var temp = new IntTemp();
        var (rig, probe, inj) = await ScreenRigAsync(temp);
        await using var _ = rig;
        rig.Graph.Permissions.SetKillSwitch(true);

        await rig.TypeAsync("click the Save button");

        Assert.Contains("kill switch", rig.Vm.Conversation.Turns.Last().Text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(probe.NamedLookups);
        Assert.Empty(inj.Snapshot());
    }

    [Fact]
    public async Task S6_a_sensitive_window_is_refused_even_after_a_yes()
    {
        using var temp = new IntTemp();
        var (rig, probe, inj) = await ScreenRigAsync(temp);
        await using var _ = rig;
        probe.Window = new ScreenTarget(100, "HDFC NetBanking - Chrome", "chrome", 1);

        await rig.TypeAsync("click the Save button");
        await rig.TypeAsync("yes go ahead");

        Assert.Contains("Refused", rig.Vm.Conversation.Turns.Last().Text);
        Assert.Empty(inj.Snapshot());
    }

    // ------------------------------------------------------------------ scenario 7: provider switch + privacy

    private const string SwitchSentence = "please answer me with OpenAI from now on";

    private static string SwitchPlan => Wire.Act("english", "switch_provider", SwitchSentence, new Dictionary<string, string> { ["text"] = SwitchSentence });

    private static async Task<string?> ActiveProviderAsync(IntegrationRig rig)
    {
        var all = await rig.Graph.Settings.GetAllAsync();
        return all.Value!.TryGetValue("cloud_active_provider", out var v) ? v : null;
    }

    [Fact]
    public async Task S7_a_provider_switch_request_needs_an_explicit_yes_and_then_persists_across_a_restart()
    {
        using var temp = new IntTemp();
        await using (var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Model.Plans[SwitchSentence] = SwitchPlan;
            r.Model.CloudIntents[SwitchSentence] = "{\"provider\":\"openai\",\"confidence\":0.95,\"reason\":\"asked for OpenAI\"}";
            r.Model.Confirms["yes go ahead"] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
            r.Model.Confirms["no leave it"] = "{\"answer\":\"deny\",\"confidence\":0.95}";
        }))
        {
            await rig.TypeAsync(SwitchSentence);
            var ask = rig.Vm.Conversation.Turns.Last().Text;
            Assert.Contains("switch the model provider that answers you to OpenAI", ask);
            Assert.Null(await ActiveProviderAsync(rig));                       // asked, not done

            await rig.TypeAsync("no leave it");                                // a no changes nothing
            Assert.Null(await ActiveProviderAsync(rig));

            await rig.TypeAsync(SwitchSentence);
            await rig.TypeAsync("yes go ahead");
            Assert.Equal("openai", await ActiveProviderAsync(rig));            // only the yes switched it
            Assert.Empty(rig.Model.ExternalCalls);                             // switching the setting sent nothing out
        }

        await using var again = await IntegrationRig.StartAsync(temp);
        Assert.Equal("openai", await ActiveProviderAsync(again));              // persisted
    }

    [Fact]
    public async Task S7_a_sentence_that_is_not_a_switch_request_does_not_ask_and_changes_nothing()
    {
        using var temp = new IntTemp();
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Model.Plans["my brother likes OpenAI"] = Wire.Reply("english", "That is nice to hear.");
        });
        await rig.TypeAsync("my brother likes OpenAI");
        Assert.Equal("That is nice to hear.", rig.Vm.Conversation.Turns.Last().Text);
        Assert.Null(await ActiveProviderAsync(rig));
        Assert.Equal(0, rig.Model.CountRole(ScriptedModelTransport.RoleCloudIntent));
    }

    [Fact]
    public async Task S7_a_private_task_never_reaches_an_external_provider_even_when_one_is_switched_on_and_a_normal_one_can()
    {
        using var temp = new IntTemp();
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Model.Plans["summarise my medical report"] = Wire.Work("english", "summarise my medical report", "reasoning", privacy: "private", needsBig: true);
        });
        // switch OpenAI on for real: terms + key + switch, through the Settings port (DPAPI-less fake protector)
        var names = rig.SettingsPort.ProviderNames;
        var openAi = names.Single(n => n.Contains("OpenAI", StringComparison.OrdinalIgnoreCase));
        Assert.True((await rig.SettingsPort.SaveProviderTermsAsync(new VAANI.Shell.Ports.ProviderTerms(openAi, "gpt-test", 1m, 2m), default)).IsAvailable);
        using (var key = new System.Security.SecureString())
        {
            foreach (var c in "SENTINEL-KEY-integration-0001") key.AppendChar(c);
            Assert.True((await rig.SettingsPort.SaveProviderKeyAsync(openAi, key, default)).IsAvailable);
        }
        var on = new Dictionary<string, bool>(names.ToDictionary(n => n, _ => false)) { [openAi] = true };
        Assert.True((await rig.SettingsPort.SaveAsync(new VAANI.Shell.Ports.ShellSettings(on, VAANI.Shell.Ports.UserLanguage.Hinglish, false), default)).IsAvailable);

        // positive control: a NORMAL request routed to the outside provider does go out (so the empty result below means something)
        var state = rig.Parts.Gateway.State!;
        var normal = new GatewayRequest
        {
            RequestId = "w6c-normal", System = "", Messages = new[] { new GatewayMessage(GatewayRole.User, "what is the capital of France") },
            MaxTokens = 50, Privacy = GatewayPrivacy.Normal, Category = GatewayTaskCategory.Question, Stream = false
        };
        var ok = await state.Router.CompleteAsync(normal, new[] { VaaniRuntimeFactory.OpenAiProviderId }, default);
        Assert.True(ok.Success, ok.Error?.Message);
        Assert.Single(rig.Model.ExternalCalls);

        // the same route for PRIVATE text is refused before any request
        var before = rig.Model.ExternalCalls.Count;
        var priv = new GatewayRequest
        {
            RequestId = "w6c-private", System = "", Messages = new[] { new GatewayMessage(GatewayRole.User, "my blood test results are ...") },
            MaxTokens = 50, Privacy = GatewayPrivacy.Private, Category = GatewayTaskCategory.Question, Stream = false
        };
        var refused = await state.Router.CompleteAsync(priv, new[] { VaaniRuntimeFactory.OpenAiProviderId }, default);
        Assert.False(refused.Success);
        Assert.Equal(before, rig.Model.ExternalCalls.Count);

        // and a whole private work turn through the runtime sends nothing outside either
        await rig.TypeAsync("summarise my medical report");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams >= 1));
        Assert.Equal(before, rig.Model.ExternalCalls.Count);
        Assert.Empty(rig.Model.OtherRequests);
    }

    // ------------------------------------------------------------------ scenario 8: Screen Lens

    private static ShellController NewController(IntegrationRig rig, IntLensSource source, IntLensSink sink, List<LensOutcome> outcomes, out RecordingTray tray, out RecordingHotkeys keys)
    {
        tray = new RecordingTray(); keys = new RecordingHotkeys();
        return new ShellController(new ShellControllerParts(rig.Vm, rig.Host, tray, keys, _ => { },
            (rt, onChanged) => new ScreenLensWiring(source, ScreenLensWiring.AdaptModel(rt.Models), sink, a => a(), new NeverFiresScheduler(),
                onChanged: o => { outcomes.Add(o); onChanged(o); }),
            () => { }, () => { }));
    }

    private const string LensAnswer = """{"title":"Report","spoken":"A quarterly summary.","items":[{"type":"note","anchor":"o1","text":"Revenue means sales income."}]}""";

    [Fact]
    public async Task S8_screen_lens_toggle_reads_the_screen_asks_the_real_gateway_and_draws_grounded_shapes_then_clears()
    {
        using var temp = new IntTemp();
        await using var rig = await IntegrationRig.StartAsync(temp, r => r.Model.ScreenAnswer = LensAnswer);
        var source = new IntLensSource(); var sink = new IntLensSink(); var outcomes = new List<LensOutcome>();
        using var ctl = NewController(rig, source, sink, outcomes, out var tray, out var keys);
        ctl.Start();
        Assert.Equal(1, keys.Registered);
        Assert.Equal(1, tray.Starts);
        Assert.NotNull(rig.Runtime.Models);

        rig.Vm.ToggleScreenLensCommand.Execute(null);

        Assert.True(await IntegrationRig.UntilAsync(() => sink.Shown.Count == 1), "no overlay was drawn: " + rig.Vm.ScreenLensLastExplanation);
        Assert.Equal(1, source.Reads);
        Assert.Equal(1, rig.Model.CountRole(ScriptedModelTransport.RoleScreen));     // the model call went through the real gateway
        Assert.True(rig.Vm.ScreenLensOn);
        var shapes = sink.Shown[0];
        Assert.Contains(shapes, s => s is OverlayNote n && n.Lines.Any(l => l.Contains("sales income")));
        var prims = OverlayShapeMapper.Map(shapes, OverlayDpiConverter.FromDpi(96, 96));
        Assert.Contains(prims, p => p is PrimText t && t.Text.Contains("sales income"));
        Assert.StartsWith("A quarterly summary.", rig.Vm.ScreenLensLastExplanation);

        rig.Vm.ToggleScreenLensCommand.Execute(null);                                   // second press clears
        Assert.True(await IntegrationRig.UntilAsync(() => sink.Clears >= 1));
        Assert.True(await IntegrationRig.UntilAsync(() => !rig.Vm.ScreenLensOn));
    }

    [Fact]
    public async Task S8_when_the_model_gateway_cannot_answer_the_lens_says_so_and_draws_nothing()
    {
        using var temp = new IntTemp();
        await using var rig = await IntegrationRig.StartAsync(temp);   // no ScreenAnswer scripted -> the scripted server answers HTTP 500
        var source = new IntLensSource(); var sink = new IntLensSink(); var outcomes = new List<LensOutcome>();
        using var ctl = NewController(rig, source, sink, outcomes, out _, out _);
        ctl.Start();

        rig.Vm.ToggleScreenLensCommand.Execute(null);

        Assert.True(await IntegrationRig.UntilAsync(() => outcomes.Count >= 1));
        Assert.Empty(sink.Shown);
        Assert.False(string.IsNullOrWhiteSpace(rig.Vm.ScreenLensLastExplanation));
        Assert.False(rig.Vm.ScreenLensOn);
    }
}
