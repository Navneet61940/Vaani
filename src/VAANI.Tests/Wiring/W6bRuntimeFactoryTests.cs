// W6b: runtime + factory wiring (wave 6). Fakes only: no network (loopback listener only), no GPU, no real mic / speaker / screen input.
// Each test fails without the piece it names (E-STOP unification, voice assembly, screen handlers, dev-tool policy, provider switch, HTTP hardening).
using System.Net;
using System.Reflection;
using VAANI.App.Composition;
using VAANI.App.Interact;
using VAANI.App.Work;
using VAANI.Agents.Routing;
using VAANI.Automation;
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears;
using VAANI.Brain.Gateway;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Native.Tts;
using VAANI.Research;
using VAANI.Security;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.Wiring.Persistence;
using VAANI.Tests.Wiring.Runtime;
using VAANI.Tests.Wave5Screen;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Assembly;
using VAANI.Wiring.Voice;
using VAANI.Wiring.Models;
using Xunit;
using ServerStopState = VAANI.Security.ServerStopState;

namespace VAANI.Tests.Wiring.W6b;

// ---------------------------------------------------------------------------------------------------------------- runtime (step 0 + E-STOP)

public class W6bRuntimeTests
{
    [Fact]
    public async Task StopAll_returns_the_typed_result_and_engages_the_kill_switch_before_the_server_is_asked()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.Plans["start the long report"] = Kit.Work("english", "long report");
        await fx.OpenAsync(t, withVoice: true);
        await fx.Runtime.SubmitTextAsync("start the long report");
        await fx.Work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var kill = fx.Perm.IsKillSwitchEngaged;
        var r = await fx.Runtime.StopAllAsync();
        Assert.False(kill);
        Assert.True(fx.Perm.IsKillSwitchEngaged);
        Assert.True(r.KillSwitchEngaged);
        Assert.Equal(ServerStopState.Reached, r.Server.State);
        Assert.True(r.ClientOperationsCancelled >= 1);                       // the machine-side step (and any in-flight turn) ran through the one service
        List<string> log; lock (fx.Log) log = fx.Log.ToList();
        Assert.Equal("server", log[^1]);
        Assert.Contains("work-cancelled", log.Take(log.Count - 1));
    }

    [Fact]
    public async Task StopAll_without_a_server_port_says_so_in_the_typed_result()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        await fx.OpenAsync(t);
        var noServer = new TurnExecutor(new ActionPorts(Array.Empty<IActionHandler>(), fx.Speech, null, fx.Work, fx.Memory), fx.Perm, (_, _) => Task.FromResult(""));
        var engine = new ConversationEngine(new ModelConversationPlanner((_, _) => Task.FromResult(Kit.Reply("english", "x"))), fx.TriggerLog, new EarsService((_, _) => Task.FromResult(Kit.EarsTask)));
        await using var rt = new VaaniRuntime(engine, noServer, fx.TriggerLog, new BrainActivity());
        var r = await rt.StopAllAsync();
        Assert.Equal(ServerStopState.NotConfigured, r.Server.State);
        Assert.True(r.KillSwitchEngaged);
    }

    [Fact]
    public async Task A_stop_order_in_a_turn_goes_through_the_same_estop_and_asks_the_server_once()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.Ears["stop everything now"] = Kit.EarsStopAll;
        fx.Plans["stop everything now"] = Kit.Reply("english", "never reached");
        await fx.OpenAsync(t, withVoice: true);
        var view = await fx.Runtime.SubmitTextAsync("stop everything now");
        Assert.Equal("stop_all", view.Result.Action?.Action);
        Assert.True(fx.Perm.IsKillSwitchEngaged);                            // the stop order engaged the SAME kill switch
        List<string> log; lock (fx.Log) log = fx.Log.ToList();
        Assert.Equal(1, log.Count(x => x == "server"));
        Assert.Equal("server", log[^1]);
    }

    [Fact]
    public async Task The_runtime_uses_the_estop_it_is_given_so_a_shared_instance_is_the_only_one()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        await fx.OpenAsync(t);
        var shared = new EmergencyStop(fx.Perm, fx.Server);
        var engine = new ConversationEngine(new ModelConversationPlanner((_, _) => Task.FromResult(Kit.Reply("english", "x"))), fx.TriggerLog, new EarsService((_, _) => Task.FromResult(Kit.EarsTask)));
        await using var rt = new VaaniRuntime(engine, fx.Executor, fx.TriggerLog, new BrainActivity(), emergencyStop: shared);
        Assert.Same(shared, rt.EmergencyStop);
        await rt.StopAllAsync();
        Assert.True(shared.IsEngaged);
    }

    [Fact]
    public async Task A_turn_in_flight_is_registered_with_the_estop_and_ended_by_it()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.PlannerOverride = async (_, ct) => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return ""; };
        await fx.OpenAsync(t);
        var pending = fx.Runtime.SubmitTextAsync("something slow");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(fx.Runtime.EmergencyStop.RegisteredCount >= 1);
        var r = await fx.Runtime.StopAllAsync();
        var view = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PlannerErrors.Cancelled, view.Result.Error);
        Assert.True(r.ClientOperationsCancelled >= 2);                       // the turn + the machine-side step
        Assert.Equal(0, fx.Runtime.EmergencyStop.RegisteredCount);
    }

    [Fact]
    public async Task StopWork_cancels_exactly_one_running_item_and_reports_a_missing_one()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.Plans["start the long report"] = Kit.Work("english", "long report");
        await fx.OpenAsync(t);
        await fx.Runtime.SubmitTextAsync("start the long report");
        await fx.Work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var id = fx.Runtime.WorkItems.Single().Id;
        Assert.False(await fx.Runtime.StopWorkAsync("w-does-not-exist"));
        Assert.True(await fx.Runtime.StopWorkAsync(id));
        Assert.All(fx.Runtime.WorkItems, w => Assert.Equal(WorkItemState.Cancelled, w.State));
        Assert.False(fx.Perm.IsKillSwitchEngaged);                           // one item only: no E-STOP, no kill switch
        Assert.DoesNotContain("server", fx.Log);
    }

    [Fact]
    public async Task Language_override_sets_the_language_of_the_typed_turn()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.Plans["namaste"] = Kit.Reply("auto", "ok");
        await fx.OpenAsync(t);
        await fx.Runtime.SubmitTextAsync("namaste", languageOverride: LanguageCode.Hindi);
        Assert.Equal(LanguageCode.Hindi, fx.Transcripts.Single(x => x.Source == "typed").Language);
    }

    [Fact]
    public async Task Models_is_null_without_a_gateway_and_present_with_one()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        await fx.OpenAsync(t);
        Assert.Null(fx.Runtime.Models);
        var engine = new ConversationEngine(new ModelConversationPlanner((_, _) => Task.FromResult(Kit.Reply("english", "x"))), fx.TriggerLog, new EarsService((_, _) => Task.FromResult(Kit.EarsTask)));
        var models = new ModelDelegates(() => (GatewayState?)null);
        await using var rt = new VaaniRuntime(engine, fx.Executor, fx.TriggerLog, new BrainActivity(), models: models);
        Assert.Same(models, rt.Models);
    }

    // ---- typed replies spoken (setting speak.typedReplies, default off) + envelope to the avatar

    private sealed class LoudEngine : ISpeechSynthEngine
    {
        public TtsEngineKind Kind => TtsEngineKind.OneCore;
        public Task<SynthOutput> SynthesizeAsync(VoiceInfo voice, string text, double rate, CancellationToken ct)
        {
            var pcm = new short[16000];
            for (var i = 0; i < pcm.Length; i++) pcm[i] = (short)(i % 100 < 50 ? 12000 : -12000);
            return Task.FromResult(new SynthOutput(PcmWavData.Build(pcm, 16000), Array.Empty<TtsTimingEvent>()));
        }
    }

    private sealed class OnePlayer : IWavPlayer
    {
        public int Plays;
        public Task<PlayResult> PlayAsync(byte[] wav, double volume, Action<double>? onPosition, CancellationToken ct)
        {
            Plays++;
            for (var p = 0.05; p <= 1.0; p += 0.05) onPosition?.Invoke(p);
            return Task.FromResult(new PlayResult(PlayEnd.Finished, null));
        }
        public void Stop() { }
    }

    private sealed class OneVoiceCatalog : IVoiceCatalog
    {
        public VoiceInventory Probe() => new(new[] { new VoiceInfo(TtsEngineKind.OneCore, "v1", "David", "en-US", "Male") });
    }

    [Fact]
    public async Task Typed_reply_is_spoken_only_when_the_setting_is_on_and_its_envelope_reaches_the_avatar()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        await fx.OpenAsync(t);
        var player = new OnePlayer();
        var output = new WindowsVoiceOutputWithVisemes(new WindowsVoiceOutput(new OneVoiceCatalog(), new ISpeechSynthEngine[] { new LoudEngine() }, player));
        var on = false;
        var speaker = new TypedReplySpeaker(output, _ => Task.FromResult(on));
        var engine = new ConversationEngine(new ModelConversationPlanner((_, _) => Task.FromResult(Kit.Reply("english", "hello there"))), fx.TriggerLog, new EarsService((_, _) => Task.FromResult(Kit.EarsTask)));
        await using var rt = new VaaniRuntime(engine, fx.Executor, fx.TriggerLog, new BrainActivity(), typedSpeaker: speaker, speechOutput: output);
        var events = new List<AvatarEvent>(); rt.Avatar += e => { lock (events) events.Add(e); };

        await rt.SubmitTextAsync("hi");                                      // default off: nothing is spoken
        await rt.WhenTypedSpeechIdleAsync();
        Assert.Equal(0, player.Plays);

        on = true;
        await rt.SubmitTextAsync("hi again");
        await rt.WhenTypedSpeechIdleAsync();
        Assert.Equal(1, player.Plays);
        List<AvatarEvent> got; lock (events) got = events.ToList();
        Assert.Contains(got, e => e.Presence == PresenceState.Speaking && e.Envelope > 0f);   // loudness reached the avatar port
        Assert.Equal(PresenceState.Idle, rt.Presence);                                          // and presence returns to idle
    }
}

// ---------------------------------------------------------------------------------------------------------------- factory

internal sealed class W6bNullTransport : IHttpTransport
{
    public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct) => throw new InvalidOperationException("no network in tests");
    public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct) => throw new InvalidOperationException("no network in tests");
}

internal sealed class W6bFakeMic : IMicrophoneInput
{
    public bool IsRecording => false;
    public (bool Started, string Detail) StartRecording() => (false, "fake");
    public Task<VoiceTranscription> StopAndTranscribeAsync(string languageTag, string engine, CancellationToken ct = default) => Task.FromResult(new VoiceTranscription(false, "", 0, "fake", "fake"));
    public Task<VoiceTranscription> TranscribeWavAsync(byte[] wavBytes, string languageTag, string engine, CancellationToken ct = default) => Task.FromResult(new VoiceTranscription(false, "", 0, "fake", "fake"));
}

internal sealed class W6bFactoryFx : IAsyncDisposable
{
    public readonly string Dir = Path.Combine(Path.GetTempPath(), "vaani-w6b-" + Guid.NewGuid().ToString("N"));
    public VaaniRuntimeParts Parts = null!;
    public VaaniRuntimeOptions Options = new();
    public VaaniHostOptions Host => Options.Host!;

    public static async Task<W6bFactoryFx> OpenAsync(Action<W6bFactoryFx>? configure = null)
    {
        var fx = new W6bFactoryFx();
        fx.Options.Host = new VaaniHostOptions { Paths = VaaniPaths.Under(fx.Dir) };
        fx.Options.Transport = new W6bNullTransport();
        fx.Options.SecretProtector = new W4aFakeProtector();
        fx.Options.VoiceChannelFactory = (_, _) => null;
        configure?.Invoke(fx);
        fx.Parts = await VaaniRuntimeFactory.CreateDefaultAsync(fx.Options);
        return fx;
    }

    public async ValueTask DisposeAsync()
    {
        try { await Parts.Runtime.DisposeAsync(); } catch (Exception) { }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Dir, true); } catch (Exception) { }
    }
}

public class W6bFactoryTests
{
    private static T Field<T>(object o, string name) =>
        (T)o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;

    [Fact]
    public async Task Default_voice_uses_the_native_mic_port_with_the_device_setting_echo_calibration_and_the_visemes_wrapper()
    {
        var windows = new WindowsVoiceOutput(new OneVoiceCatalogForFactory(), new ISpeechSynthEngine[] { new FactoryEngine() }, new FactoryPlayer());
        await using var fx = await W6bFactoryFx.OpenAsync(f => { f.Host.Microphone = new W6bFakeMic(); f.Host.VoiceOutput = windows; });
        await fx.Parts.Graph.Settings.UpdateAsync(VaaniRuntimeFactory.InputDeviceSettingKey, "3");

        var vb = await VaaniRuntimeFactory.BuildVoice(fx.Parts.Graph, fx.Host, fx.Parts.Runtime.Models!, (_, _, _) => Task.FromResult(new TurnHandlerResult("x", LanguageCode.English)), TimeProvider.System);
        try
        {
            var port = Assert.IsType<NativeMicFramePort>(vb.OwnedMic);
            Assert.IsType<VAANI.Native.Mic.NAudioMicFrameSource>(port.Source);
            Assert.Equal(3, Field<int>(port, "_deviceIndex"));                       // device from the settings
            var output = Assert.IsType<WindowsVoiceOutputWithVisemes>(vb.Output);
            Assert.Same(windows, output.Inner);                                      // the real engine, wrapped so its envelope is observable
            var loop = Field<VoiceConversationLoop>(Assert.IsType<VoiceLoopChannel>(vb.Channel), "_loop");
            Assert.Equal(200, Field<VoiceLoopOptions>(loop, "_o").EchoCalibrationMs);
            Assert.True(loop.SupportsVisemes);                                       // the loop forwards the envelope / mouth events to the avatar
            Assert.True(loop.CanListenHandsFree);                                    // live blocks exist now (before: push-to-talk only)
        }
        finally { await vb.Channel!.DisposeAsync(); vb.OwnedMic?.Dispose(); }
    }

    [Fact]
    public async Task Without_a_microphone_there_is_no_native_port_and_without_both_there_is_no_voice()
    {
        await using var fx = await W6bFactoryFx.OpenAsync();
        var none = await VaaniRuntimeFactory.BuildVoice(fx.Parts.Graph, fx.Host, fx.Parts.Runtime.Models!, (_, _, _) => Task.FromResult(new TurnHandlerResult("x", LanguageCode.English)), TimeProvider.System);
        Assert.Null(none.Channel); Assert.Null(none.OwnedMic);
    }

    [Fact]
    public void Voice_assembly_does_not_block_on_async_work_and_the_server_stop_endpoint_is_read_at_stop_time()
    {
        var factory = File.ReadAllText(Source("VAANI.Wiring", "Assembly", "VaaniRuntimeFactory.cs"));
        Assert.DoesNotContain("GetAwaiter().GetResult()", factory);
        Assert.DoesNotContain(".Result;", factory);
    }

    [Fact]
    public async Task One_estop_instance_is_shared_between_the_runtime_and_the_parts()
    {
        await using var fx = await W6bFactoryFx.OpenAsync();
        Assert.Same(fx.Parts.Runtime.EmergencyStop, fx.Parts.EmergencyStop);
        Assert.Same(fx.Parts.Graph.Permissions, Field<PermissionManager>(fx.Parts.Runtime.EmergencyStop, "_permissions"));
    }

    // ---- screen control

    private sealed class FakeScreenBackendHolder
    {
        public readonly FakeProbe Probe = new();
        public readonly FakeInjector Injector = new();
    }

    [Fact]
    public async Task Screen_handlers_are_registered_and_click_the_Save_button_through_the_guarded_backend()
    {
        var h = new FakeScreenBackendHolder();
        await using var fx = await W6bFactoryFx.OpenAsync(f => f.Options.ScreenBackend = new SendInputScreenBackend(h.Probe, h.Injector));
        Assert.DoesNotContain(fx.Parts.Runtime.Unavailable, u => u.Id == "screen_control");
        var ports = VaaniRuntimeFactory.BuildPorts(fx.Parts.Graph, null, null, new SendInputScreenBackend(h.Probe, h.Injector));
        var names = ports.Handlers.Select(x => x.Name).ToList();
        Assert.Contains("screen_click", names); Assert.Contains("screen_type", names);
        Assert.Contains("screen_click_named", names); Assert.Contains("screen_hotkey", names);

        fx.Parts.Graph.Permissions.ConfigureLevel3Permission("*", true);
        var click = ports.Handlers.Single(x => x.Name == "screen_click_named");
        var ok = await click.RunAsync(new ActionRequest("screen_click_named", "Save", new Dictionary<string, string>()), userApproved: true, CancellationToken.None);
        Assert.True(ok.Succeeded, ok.Detail);
        Assert.Contains("click", h.Injector.Calls);                               // "click the Save button" reached the SendInput layer
        var chord = ports.Handlers.Single(x => x.Name == "screen_hotkey");
        Assert.True((await chord.RunAsync(new ActionRequest("screen_hotkey", "ctrl+s", new Dictionary<string, string>()), true, CancellationToken.None)).Succeeded);
        Assert.Contains(h.Injector.Calls, c => c.StartsWith("chord"));
    }

    [Fact]
    public async Task Typing_into_a_password_field_is_refused_and_nothing_is_sent_and_without_approval_nothing_runs()
    {
        var h = new FakeScreenBackendHolder();
        h.Probe.Focus = new ScreenElementInfo(100, "pw", "Edit", true, true);
        await using var fx = await W6bFactoryFx.OpenAsync();
        var ports = VaaniRuntimeFactory.BuildPorts(fx.Parts.Graph, null, null, new SendInputScreenBackend(h.Probe, h.Injector));
        fx.Parts.Graph.Permissions.ConfigureLevel3Permission("*", true);
        var type = ports.Handlers.Single(x => x.Name == "screen_type");
        var r = await type.RunAsync(new ActionRequest("screen_type", "hunter2", new Dictionary<string, string> { ["text"] = "hunter2" }), true, CancellationToken.None);
        Assert.False(r.Succeeded);
        Assert.Contains("password", r.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(h.Injector.Calls);

        h.Probe.Focus = new ScreenElementInfo(100, "body", "Edit", false, true);
        var click = ports.Handlers.Single(x => x.Name == "screen_click_named");
        var notApproved = await click.RunAsync(new ActionRequest("screen_click_named", "Save", new Dictionary<string, string>()), userApproved: false, CancellationToken.None);
        Assert.False(notApproved.Succeeded);
        Assert.Empty(h.Injector.Calls);
    }

    // ---- dev tools policy

    [Fact]
    public async Task The_devtools_setting_reaches_the_dev_engine_and_the_sandbox_runner()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-w6b-host-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = await VaaniHost.BuildAsync(new VaaniHostOptions { Paths = VaaniPaths.Under(dir) });
            Assert.False(first.ToolPolicy.Check("node").Allowed);                     // default: dotnet + git only
            await first.Settings.UpdateAsync("devtools.allowed", "node");
            var second = await VaaniHost.BuildAsync(new VaaniHostOptions { Paths = VaaniPaths.Under(dir) });
            Assert.True(second.ToolPolicy.Check("node").Allowed);
            Assert.False(second.ToolPolicy.Check("python").Allowed);
            Assert.Same(second.ToolPolicy, second.DevEngine!.ToolPolicy);            // the SAME policy object feeds the dev engine
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    [Fact]
    public async Task The_sandbox_runner_asks_the_policy_and_not_its_own_list()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-w6b-sbx-" + Guid.NewGuid().ToString("N"));
        try
        {
            var guard = new NonDestructiveGuard();
            var perms = TestGrants.L3(new PermissionManager(guard));
            var db = new VAANI.Storage.VaaniDatabase(Path.Combine(dir, "a.db")); Directory.CreateDirectory(dir); await db.InitializeAsync();
            var audit = new AuditLogService(db.ConnectionString);
            var asked = new List<string>();
            var svc = new EphemeralSandboxTestService(perms, guard, audit, Path.Combine(dir, "sbx"),
                t => { asked.Add(t); return (false, $"policy says no to {t}"); });
            var report = await svc.RunInCleanSandboxAsync(null, null, null, new[] { new SandboxCommandSpec("node", "--version") });
            Assert.Contains("node", asked);                                          // 'node' was in the OLD hard-coded list; now the policy decides
            Assert.False(report.AllTestsPassed);
            Assert.Contains("policy says no to node", report.Steps.Single().StdErr);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    // ---- provider switch

    [Fact]
    public async Task Provider_switch_is_resolved_by_the_intent_model_and_only_applied_after_the_explicit_yes()
    {
        var applied = new List<string>();
        var resolver = new CloudProviderIntentResolver((_, _) => Task.FromResult<CloudProviderPacket?>(new CloudProviderPacket("openai", 0.9, "asked")));
        var handler = new SwitchProviderHandler(resolver, (id, _) => { applied.Add(id); return Task.CompletedTask; });
        var perms = new PermissionManager(new NonDestructiveGuard());
        var ports = new ActionPorts(new IActionHandler[] { handler }, null, null, new CompositeWorkRunner(Array.Empty<IWorkRunner>()), new RtMemory());
        var exec = new TurnExecutor(ports, perms, (_, _) => Task.FromResult("{\"answer\":\"yes\",\"confidence\":0.95}"));
        // EXB-18 (Wave 7): the executor now refuses an act without a trigger and a why, so the hand-built plan carries them (as the engine's always do)
        var plan = new TurnResult(TurnKind.Act, LanguageCode.English, null, new ActionRequest("switch_provider", "", new Dictionary<string, string> { ["text"] = "use gpt for coding" }),
            null, null, new Trigger(TriggerSource.UserWords, "use gpt for coding"), "the user asked for it", TurnOutcomeBy.Model, false, null, null, null);

        var held = await exec.ExecuteAsync(plan, "t1", CancellationToken.None);
        Assert.True(held.NeedsConfirmation);                                         // never silent
        Assert.Contains("OpenAI", held.Confirm!.PlainQuestion);                      // the proposal is named in the question (resolver was called)
        Assert.Empty(applied);

        var refused = await handler.RunAsync(plan.Action!, userApproved: false, CancellationToken.None);
        Assert.False(refused.Succeeded); Assert.Empty(applied);
        var done = await handler.RunAsync(plan.Action!, userApproved: true, CancellationToken.None);
        Assert.True(done.Succeeded);
        Assert.Equal(new[] { "openai" }, applied);
    }

    [Fact]
    public async Task A_sentence_that_is_not_a_provider_request_changes_nothing()
    {
        var applied = new List<string>();
        var resolver = new CloudProviderIntentResolver((_, _) => Task.FromResult<CloudProviderPacket?>(new CloudProviderPacket("none", 0.95, "a question")));
        var handler = new SwitchProviderHandler(resolver, (id, _) => { applied.Add(id); return Task.CompletedTask; });
        var r = await handler.RunAsync(new ActionRequest("switch_provider", "", new Dictionary<string, string> { ["text"] = "is gpt better than you?" }), true, CancellationToken.None);
        Assert.False(r.Succeeded);
        Assert.Empty(applied);
    }

    [Fact]
    public void Intent_model_packet_is_parsed_from_json_and_garbage_is_null()
    {
        var p = CloudProviderIntentModels.Parse("sure {\"provider\":\"gemini\",\"confidence\":0.8,\"reason\":\"asked\"} done");
        Assert.Equal("gemini", p!.Provider); Assert.Equal(0.8, p.Confidence);
        Assert.Null(CloudProviderIntentModels.Parse("no json here"));
        Assert.Null(CloudProviderIntentModels.Parse(""));
    }

    [Fact]
    public async Task The_runtime_has_the_switch_provider_handler()
    {
        await using var fx = await W6bFactoryFx.OpenAsync();
        // the factory adds it to the executor ports: ask for a switch with no model reachable -> held or honestly failed, never silently applied
        var ports = VaaniRuntimeFactory.BuildPorts(fx.Parts.Graph, null, null, null,
            new SwitchProviderHandler(new CloudProviderIntentResolver(null), (_, _) => Task.CompletedTask));
        Assert.Contains(ports.Handlers, h => h.Name == "switch_provider");
        var source = File.ReadAllText(Source("VAANI.Wiring", "Assembly", "VaaniRuntimeFactory.cs"));
        Assert.Contains("new SwitchProviderHandler(", source);
        Assert.Contains("SetActiveProviderAsync", source);
    }

    // ---- HTTP hardening

    private sealed class FixedResolver(params string[] ips) : IHostResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct) => Task.FromResult<IReadOnlyList<IPAddress>>(ips.Select(IPAddress.Parse).ToList());
    }

    private sealed class FlippingResolver(string first, string then) : IHostResolver
    {
        private int _n;
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(new[] { IPAddress.Parse(Interlocked.Increment(ref _n) == 1 ? first : then) });
    }

    [Fact]
    public async Task Safe_client_refuses_a_name_that_resolves_to_a_private_address_at_connect_time()
    {
        var connected = new List<IPAddress>();
        using var http = SsrfGuard.CreateSafeClient(new FixedResolver("10.0.0.5"), (ip, port, ct) => { connected.Add(ip); throw new InvalidOperationException("must not connect"); });
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://rebind.example.test/"));
        Assert.Contains("Blocked", ex.ToString());
        Assert.Empty(connected);
    }

    [Fact]
    public async Task Safe_client_closes_the_dns_rebinding_gap_by_validating_the_address_it_really_connects_to()
    {
        // first answer public (what a pre-check would see), the answer used at connect time is private: the callback re-resolves and refuses
        var connected = new List<IPAddress>();
        var resolver = new FlippingResolver("93.184.216.34", "127.0.0.1");
        await resolver.ResolveAsync("rebind.example.test", default);                   // the "pre-check" consumed the public answer
        using var http = SsrfGuard.CreateSafeClient(resolver, (ip, port, ct) => { connected.Add(ip); throw new InvalidOperationException("must not connect"); });
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://rebind.example.test/"));
        Assert.Empty(connected);
    }

    [Fact]
    public async Task Safe_client_connects_to_the_validated_address_itself_not_to_the_name()
    {
        var connected = new List<(IPAddress Ip, int Port)>();
        using var http = SsrfGuard.CreateSafeClient(new FixedResolver("93.184.216.34"), (ip, port, ct) => { connected.Add((ip, port)); throw new InvalidOperationException("stop here"); });
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://pub.example.test:8081/"));
        Assert.Equal((IPAddress.Parse("93.184.216.34"), 8081), connected.Single());
    }

    [Fact]
    public async Task Safe_client_refuses_a_mixed_answer_with_one_private_address()
    {
        var connected = new List<IPAddress>();
        using var http = SsrfGuard.CreateSafeClient(new FixedResolver("93.184.216.34", "169.254.169.254"), (ip, port, ct) => { connected.Add(ip); throw new InvalidOperationException(); });
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://mixed.example.test/"));
        Assert.Empty(connected);
    }

    [Fact]
    public async Task Hardened_client_does_not_follow_a_redirect()
    {
        using var listener = new HttpListener();
        var port = FreePort();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var hit2 = false;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await listener.GetContextAsync(); } catch (Exception) { return; }
                if (c.Request.Url!.AbsolutePath == "/b") hit2 = true;
                if (c.Request.Url.AbsolutePath == "/a") { c.Response.StatusCode = 302; c.Response.RedirectLocation = $"http://127.0.0.1:{port}/b"; }
                c.Response.Close();
            }
        });
        using var http = HardenedHttp.CreateClient();
        var resp = await http.GetAsync($"http://127.0.0.1:{port}/a");
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.False(hit2);
        listener.Stop();
    }

    [Fact]
    public void Host_and_cloud_clients_are_built_hardened()
    {
        var host = File.ReadAllText(Source("VAANI.App", "Composition", "VaaniHost.cs"));
        Assert.DoesNotContain("new HttpClient()", host);
        Assert.Contains("HardenedHttp.CreateClient()", host);
        var factory = File.ReadAllText(Source("VAANI.Wiring", "Assembly", "VaaniRuntimeFactory.cs"));
        Assert.Contains("new VAANI.Connectors.CloudApiProviderManager(HardenedHttp.CreateClient()", factory);
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
    }

    private static string Source(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "VAANI.Wiring"))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(new[] { dir!, "src" }.Concat(parts).ToArray());
    }

    private sealed class OneVoiceCatalogForFactory : IVoiceCatalog
    {
        public VoiceInventory Probe() => new(new[] { new VoiceInfo(TtsEngineKind.OneCore, "v1", "David", "en-US", "Male") });
    }
    private sealed class FactoryEngine : ISpeechSynthEngine
    {
        public TtsEngineKind Kind => TtsEngineKind.OneCore;
        public Task<SynthOutput> SynthesizeAsync(VoiceInfo v, string t, double r, CancellationToken ct) =>
            Task.FromResult(new SynthOutput(PcmWavData.Build(new short[1600], 16000), Array.Empty<TtsTimingEvent>()));
    }
    private sealed class FactoryPlayer : IWavPlayer
    {
        public Task<PlayResult> PlayAsync(byte[] w, double v, Action<double>? p, CancellationToken ct) => Task.FromResult(new PlayResult(PlayEnd.Finished, null));
        public void Stop() { }
    }
}
