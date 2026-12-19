// W6c rig: the REAL graph (VaaniRuntimeFactory -> VaaniHost graph on a temp dir + VaaniRuntime + TurnExecutor + gateway) with fake engines at
// its edges (scripted model transport, fake microphone / speaker, manual voice clock, loopback model server), and the REAL shell adapters
// (RuntimeHost + RuntimeShellComposition + SettingsPortAdapter) on top. Nothing under test is replaced by a fake of itself.
using VAANI.AI;
using VAANI.App.Composition;
using VAANI.App.Core;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Shell;
using VAANI.Shell.Composition;
using VAANI.Shell.ViewModels;
using VAANI.Storage;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.Wiring.Persistence;
using VAANI.Tests.Wiring.Voice;
using VAANI.Wiring;
using VAANI.Wiring.Assembly;
using VAANI.Wiring.Persistence;
using VAANI.Wiring.Voice;

namespace VAANI.Tests.Integration;

/// <summary>An IRuntimeProvider (the agents / work path, NOT the conversation gateway) that never answers until cancelled: a long job that can only end by being stopped.</summary>
internal sealed class HangingProvider : IRuntimeProvider
{
    public string Name => "hanging-fake";
    public string ProviderKind => "fake";
    public string Endpoint => "fake://hanging";
    public int StartedStreams;
    public int Cancelled;
    public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default) =>
        Task.FromResult(new ProviderHealthStatus(Name, ProviderKind, Endpoint, true, 0, "fake"));

    // the agent router asks first (short call): refuse, so the orchestrator uses its labelled rules router
    public Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest request, CancellationToken ct = default) =>
        Task.FromResult(new ChatCompletionResponse(false, Name, "none", "", "no routing model in this test", "unavailable"));

    public async Task<ChatCompletionResponse> GenerateStreamAsync(ChatCompletionRequest request, Func<string, Task> onToken, CancellationToken ct = default)
    {
        Interlocked.Increment(ref StartedStreams);
        Started.TrySetResult();
        try { await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { Interlocked.Increment(ref Cancelled); throw; }
        return new ChatCompletionResponse(true, Name, "none", "never", null);
    }
}

internal sealed class IntegrationRig : IAsyncDisposable
{

    public IntTemp Temp { get; private set; } = null!;
    public bool OwnsTemp { get; private set; }
    public ScriptedModelTransport Model { get; } = new();
    public FakeMic Mic { get; } = new();
    public ManualTimeProvider VoiceClock { get; } = new();
    public FakeVoice Voice { get; }
    public HangingProvider Provider { get; } = new();
    public RecordingWindowController Window { get; } = new();
    public LoopbackModelServer? Server { get; private set; }
    public VaaniRuntimeParts Parts { get; private set; } = null!;
    public VaaniRuntime Runtime => Parts.Runtime;
    public ServiceGraph Graph => Parts.Graph;
    public RuntimeHost Host { get; } = new();
    public RuntimeShell Shell { get; private set; } = null!;
    public MainViewModel Vm => Shell.ViewModel;
    public PermissionKillSwitch KillSwitch { get; private set; } = null!;
    public SettingsPortAdapter SettingsPort { get; private set; } = null!;
    public VoiceConversationLoop? Loop { get; private set; }
    public VaaniRuntimeOptions Options { get; } = new();

    /// <summary>Treat the rig's local-test as the cloud brain (4,000-character system cut, one request at a time). Default false: a fast local brain.</summary>
    public IUiDispatcher Ui { get; private set; } = null!;

    private IntegrationRig() => Voice = new FakeVoice(VoiceClock) { SentenceDuration = TimeSpan.FromHours(1) };

    /// <summary>Seeds settings into the db BEFORE the graph is built (as if they had been saved in an earlier session).</summary>
    public static async Task SeedSettingsAsync(IntTemp temp, params (string Key, string Value)[] settings)
    {
        var paths = VaaniPaths.Under(temp.Sub("data"));
        Directory.CreateDirectory(paths.Root);
        var db = new VaaniDatabase(paths.DatabasePath);
        await db.InitializeAsync();
        var svc = new SettingsService(new SettingsRepository(db));
        foreach (var (k, v) in settings) { var r = await svc.UpdateAsync(k, v); if (!r.Ok) throw new InvalidOperationException("seed failed: " + r.Error!.Message); }
    }

    public static async Task<IntegrationRig> StartAsync(IntTemp temp, Action<IntegrationRig>? configure = null, LoopbackModelServer? server = null,
        bool voice = true, bool ownTemp = false, IUiDispatcher? ui = null, bool initializeShell = true)
    {
        var rig = new IntegrationRig { Temp = temp, OwnsTemp = ownTemp, Server = server };
        if (server is not null) { rig.Model.LoopbackPort = server.Port; rig.Options.ServerStop ??= new LoopbackServerStop(server.Endpoint); }
        configure?.Invoke(rig);

        var host = rig.Options.Host ??= new VaaniHostOptions();
        host.Paths = VaaniPaths.Under(temp.Sub("data"));
        // the rig's model server stands in for a FAST LOCAL brain that answers in parallel (ears next to the planner, the 12 s local budget)
        host.PrimaryProviderOverride ??= rig.Provider;
        host.WindowController ??= rig.Window;
        host.Microphone ??= rig.Mic;
        host.VoiceOutput ??= rig.Voice;
        rig.Options.Transport ??= rig.Model;
        rig.Options.SecretProtector ??= new W4aFakeProtector();
        if (voice && rig.Options.VoiceChannelFactory is null)
        {
            rig.Options.VoiceChannelFactory = (graph, handler) =>
            {
                var language = new LanguageUnderstandingService((_, _) => Task.FromResult(rig.Model.LanguagePacket));
                var loop = new VoiceConversationLoop(rig.Mic, rig.Mic, null, language, rig.Voice, null, handler, new VoiceLoopOptions { WorkingAcks = false }, rig.VoiceClock);   // these rigs step the fake clock by 30 s: no spoken "one moment" lines (their own tests: WorkingAckTests)
                rig.Loop = loop;
                return new VoiceLoopChannel(loop);
            };
        }
        else if (!voice) rig.Options.VoiceChannelFactory ??= (_, _) => null;

        rig.Options.ExtraDefinitions ??= new[] { new VAANI.Wiring.Persistence.ProviderDefinition("local-test", "Local test server", VAANI.Brain.Gateway.BrainProviderKind.Local, new Uri("http://127.0.0.1:8780"), "test-model", null, new VAANI.Brain.Gateway.ProviderCapabilities(false, 8192)) };
        rig.Parts = await VaaniRuntimeFactory.CreateDefaultAsync(rig.Options);
        rig.Runtime.TurnCompleted += v => { lock (rig.Views) rig.Views.Add(v); Interlocked.Increment(ref rig._completed); };
        rig.KillSwitch = new PermissionKillSwitch(rig.Graph.Permissions);
        rig.SettingsPort = new SettingsPortAdapter(rig.Parts.Gateway.Settings, rig.Parts.Gateway, rig.Parts.Secrets, rig.Graph.Settings, rig.Graph.Level3,
            rig.Runtime, () => new[] { "fake voice" });
        rig.Host.Attach(rig.Runtime, rig.KillSwitch, rig.SettingsPort);
        rig.Ui = ui ?? new InlineUiDispatcher();
        rig.Shell = RuntimeShellComposition.Create(rig.Host, rig.Ui);
        if (initializeShell) await rig.Vm.InitializeAsync();
        return rig;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Types the text into the real view-model and presses Send; completes when the turn ran.</summary>
    /// <summary>The person's language setting (owner decision 2026-12-13: no auto-detect; Hinglish is the default). Sets it the way the person
    /// does - the chip / Settings selector, which saves conversation.language and applies it to the runtime and the voice loop.</summary>
    public void UseLanguage(LanguageCode language)
    {
        Vm.Language.SetOverride(VAANI.Shell.Ports.UserLanguages.FromCode(language));
        Runtime.SetLanguageSetting(language);   // also applied directly: the settings save above runs in the background
    }

    public async Task TypeAsync(string text)
    {
        Vm.Conversation.InputText = text;
        await Vm.Conversation.SendAsync();
    }

    public IReadOnlyList<string> TurnTexts => Vm.Conversation.Turns.Select(t => t.Text).ToList();

    /// <summary>Feeds one hands-free utterance through the REAL voice loop (fake mic frames + manual clock), the scripted STT text and waits for the turn.</summary>
    public async Task SpeakAsync(string transcript, int speechMs = 200)
    {
        if (Loop is null) throw new InvalidOperationException("this rig was started without a voice loop");
        var before = CompletedTurns;
        Mic.Say(transcript);
        VoiceKit.Feed(Mic, VoiceClock, true, speechMs);
        VoiceKit.Feed(Mic, VoiceClock, false, 760);
        if (!await UntilAsync(() => CompletedTurns > before)) throw new TimeoutException("the spoken turn did not complete");
    }

    public readonly List<TurnView> Views = new();
    public TurnView[] ViewsSnapshot() { lock (Views) return Views.ToArray(); }
    private int _completed;
    /// <summary>Number of turns the runtime has finished (typed or spoken).</summary>
    public int CompletedTurns => Volatile.Read(ref _completed);

    public static async Task<bool> UntilAsync(Func<bool> cond, int ms = 5000)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end) { if (cond()) return true; await Task.Delay(10); }
        return cond();
    }

    public async ValueTask DisposeAsync()
    {
        try { Shell?.Dispose(); } catch (Exception) { }
        try { await Host.DisposeAsync(); } catch (Exception) { }
        try { Server?.Dispose(); } catch (Exception) { }
        if (OwnsTemp) Temp.Dispose();
    }
}
