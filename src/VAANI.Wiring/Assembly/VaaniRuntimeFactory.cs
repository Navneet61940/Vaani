// Builds the real graph (VaaniHost / ServiceGraph) into a VaaniRuntime. Whatever cannot be connected is NOT faked: it appears in
// IVaaniRuntime.Unavailable in plain words (no brain key, no model reachable, no voice engine, no screen-control backend, no server-side stop).
using VAANI.App.Composition;
using VAANI.App.Core;
using VAANI.App.Interact;
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using VAANI.Security;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Models;
using VAANI.Wiring.Persistence;
using VAANI.Wiring.Secrets;

namespace VAANI.Wiring.Assembly;

public sealed class VaaniRuntimeOptions
{
    /// <summary>Host options (paths, engines). Null = defaults (the person's real profile folder).</summary>
    public VaaniHostOptions? Host { get; set; }

    /// <summary>Builds the voice channel from the graph and the turn handler of the runtime. Null = the default (W4Ac's loop over Host.Microphone / Host.VoiceOutput,
    /// created only when at least one of them is present); a null result = typed-only runtime.</summary>
    public Func<ServiceGraph, VAANI.Wiring.Voice.TurnHandler, IVoiceChannel?>? VoiceChannelFactory { get; set; }

    /// <summary>Replaces the HTTP transport of the gateway (tests: no network).</summary>
    public IHttpTransport? Transport { get; set; }

    /// <summary>Replaces the DPAPI protector (tests).</summary>
    public ISecretProtector? SecretProtector { get; set; }

    /// <summary>True: the Windows voice is wrapped so the optional Piper voice (setting voice.engine = piper, only when installed) can speak instead. Default false.</summary>
    public bool PiperVoice { get; set; }

    /// <summary>Extra gateway providers registered next to the four cloud ones (for example an OpenAI-compatible server you run yourself, or a fake one in tests). Null = none.</summary>
    public IReadOnlyList<ProviderDefinition>? ExtraDefinitions { get; set; }

    /// <summary>Server-side E-STOP (cancel a running generation on a model server). None is connected by default: E-STOP then stops this side only.</summary>
    public IServerStop? ServerStop { get; set; }

    /// <summary>Screen backend for click / type / click-by-name / hotkey. Null = the real SendInput backend (guarded: opt-in approval, sensitive windows, password fields).
    /// Tests pass a backend over fake probe + injector so no real input is sent.</summary>
    public VAANI.App.Work.IScreenControlBackend? ScreenBackend { get; set; }

    public TimeProvider? Time { get; set; }

    /// <summary>OS ports of the device actions of the action catalogue (battery, volume, folders, installed apps, browser). Null = NO device access
    /// (the handlers answer honestly "not connected"): tests never change the real volume or open a real app / folder / page. The app
    /// (RuntimeLauncher) passes the real Windows ports (VAANI.Native.Device.WindowsDevices.Create()).</summary>
    public VAANI.Brain.Actions.DevicePorts? Devices { get; set; }

    /// <summary>2026-12-14 Jarvis contract: the failure ladder (cloud brain -> Vaani's own small brain -> internet -> one concrete question) and the
    /// self-brain fallback of the yes/no confirmation. Default OFF here so existing tests keep their exact behaviour and never start a real
    /// llama-server; the app (RuntimeLauncher) turns it on.</summary>
    public bool SelfBrainLadder { get; set; }

    /// <summary>The self brain (tests: a fake). Null + <see cref="SelfBrainLadder"/> = the bundled llama-server + Qwen3.5-2B at the installer's
    /// locations (VAANI.Native.SelfBrain.SelfBrainPaths), started lazily.</summary>
    public VAANI.Brain.SelfBrain.ISelfBrainEndpoint? SelfBrain { get; set; }

    /// <summary>The internet rung (tests: a fake). Null + <see cref="SelfBrainLadder"/> = VAANI.Research web search + page read (SSRF-guarded).
    /// Null without the ladder = web_search answers honestly "not connected".</summary>
    public VAANI.Brain.Actions.IWebLookup? WebLookup { get; set; }

    /// <summary>Opens a Windows Settings page (ms-settings:). Null = open_settings_page says "not connected". The app passes the real opener.</summary>
    public VAANI.Brain.Actions.ISettingsPageOpener? SettingsPages { get; set; }

    /// <summary>Re-checks whether the microphone is usable after the privacy page was opened. Null = no re-check.</summary>
    public VAANI.Brain.Actions.IMicrophoneAccessProbe? MicrophoneAccess { get; set; }

    /// <summary>FW screen class (2026-12-14): what screen_explain reads (tests: a fake). Null = the real window reader (UI Automation + OCR) behind the
    /// secret filter; it reads only when the action runs.</summary>
    public VAANI.Brain.Screen.IScreenContextSource? ScreenContext { get; set; }

    /// <summary>Owner 2026-12-15 (voice document mode): the window in front as a document view for screen_scroll / read_aloud "screen" (tests: a fake).
    /// Null = the real one (UI Automation; OCR through <see cref="ScreenContext"/>'s reader); it acts only when the action runs.</summary>
    public VAANI.Brain.Screen.IWindowView? WindowView { get; set; }

    /// <summary>Owner 2026-12-15 (Window Desk): the OS side of window placement (tests: a fake). Null = the real Windows one; it acts only when an action runs.</summary>
    public VAANI.Native.Screen.IWindowDesk? WindowDesk { get; set; }

    /// <summary>Owner 2026-12-16: ask the self brain's SCREEN MODE first (window work on the small local model; see ScreenFirstPlanner). Off by default; the
    /// environment variable VAANI_SCREEN_FIRST=1 switches it on, =0 off; unset = on when the v5 screen brain is installed. Needs <see cref="SelfBrainLadder"/> (the self brain). Measured: it needs a model of 14B class
    /// (the generic 2B: 40 % on the sealed sets); the fine-tuned v5 screen brain reaches 98.4 % on sealed holdout3.</summary>
    public bool ScreenFirst { get; set; } = ScreenFirstDefault(Environment.GetEnvironmentVariable("VAANI_SCREEN_FIRST"), () => VAANI.Native.SelfBrain.SelfBrainPaths.HasScreenBrain());

    /// <summary>Owner 2026-12-16: VAANI_SCREEN_FIRST=1 on, =0 off; unset = ON exactly when the fine-tuned screen brain (v5) is installed (the generic 2B was 40 %, v5 is 98.4 % on a sealed set).</summary>
    public static bool ScreenFirstDefault(string? env, Func<bool> hasScreenBrain) => env switch { "1" => true, "0" => false, _ => SafeHas(hasScreenBrain) };
    private static bool SafeHas(Func<bool> f) { try { return f(); } catch (Exception) { return false; } }
    /// <summary>Owner 2026-12-16 (Skydive S5), OFF by default (VAANI_STREAM_START=1; needs <see cref="ScreenFirst"/>): the small model reads the words heard so far once they
    /// stop changing for a moment, so the plan is ready when the sentence ends. It only PLANS ahead; nothing acts before the final sentence (the voice-confidence rule stays).</summary>
    public bool StreamStart { get; set; } = Environment.GetEnvironmentVariable("VAANI_STREAM_START") == "1";

    /// <summary>Owner 2026-12-15: opens a document file with its default app (open_file). Null = the real shell only when <see cref="Devices"/> is set
    /// (the app), else "not connected" (tests never open a real file).</summary>
    public Func<string, bool>? FileOpener { get; set; }

    /// <summary>FX 2026-12-14: the transport of the keyless public data (Open-Meteo, RSS) and of the OpenRouter model list (tests: a fake). Null = the gateway transport.
    /// The weather / news rung is connected only with <see cref="SelfBrainLadder"/> or when this is set (tests never reach the network by default).</summary>
    public IHttpTransport? PublicDataTransport { get; set; }

    /// <summary>WT 2026-12-14: the web form task (web_form_task). Null / no driver = the action answers honestly "not connected" (tests never drive a
    /// real browser by default); the app (RuntimeLauncher) passes the real UI Automation driver over the person's browser.</summary>
    public VAANI.Wiring.WebTasks.WebTaskOptions? WebTasks { get; set; }
}

/// <summary>Everything the settings UI and the shell need next to the runtime.</summary>
public sealed record VaaniRuntimeParts(VaaniRuntime Runtime, ServiceGraph Graph, DpapiSecretProvider Secrets, GatewayHub Gateway,
    PersistentTriggerLog TriggerLog, BrainActivity Activity)
{
    /// <summary>SK 2026-12-14: the skill / plugin library (&lt;profile&gt;\skills): import zips or packs, enable / disable, remove. The Settings page binds to it.</summary>
    public VAANI.Skills.SkillLibrary? Skills { get; init; }

    /// <summary>FX 2026-12-14 (D): the OpenRouter model list (Settings model picker, settings_set validation).</summary>
    public OpenRouterModels? OpenRouter { get; init; }

    /// <summary>FX 2026-12-14 (E2): the shell attaches its Settings hub here so open_settings_page can show Vaani's own pages.</summary>
    public VaaniSettingsBridge? VaaniSettings { get; init; }

    /// <summary>The ONE E-STOP service (the runtime's StopAllAsync and the stop order use it; the shell button / hotkey / tray call runtime.StopAllAsync).</summary>
    public EmergencyStop EmergencyStop => Runtime.EmergencyStop;
}

public static class VaaniRuntimeFactory
{
    public const string OpenAiProviderId = "openai";
    public const string ClaudeProviderId = "claude";
    public const string GeminiProviderId = "gemini";
    public const string OpenRouterProviderId = "openrouter";
    public const string CustomProviderId = "custom";

    public static async Task<VaaniRuntimeParts> CreateDefaultAsync(VaaniRuntimeOptions? options = null, CancellationToken ct = default)
    {
        options ??= new VaaniRuntimeOptions();
        var host = options.Host ?? new VaaniHostOptions();
        var time = options.Time ?? TimeProvider.System;

        // QA 2026-12-18 (HARD-01/03): the agent team's model path (ModelRouterService) falls back to the SAME gateway the
        // chat uses (bound after the hub exists), so work does not fail "no runtime reachable" while the chat answers
        GatewayHub? lateHub = null;
        if (!host.ExtraProviders.Any(p => p is GatewayRuntimeProvider)) host.ExtraProviders.Add(new GatewayRuntimeProvider(() => lateHub?.State));

        var graph = await VaaniHost.BuildAsync(host, ct).ConfigureAwait(false);
        // owner 2026-12-15: scanned / image-based PDF pages are read with Windows' own offline OCR (no network, no extra download)
        VAANI.Storage.KnowledgeLibraryService.ImageOcr ??= VAANI.Native.Screen.WindowsOcr.RecognizeEncodedImageAsync;
        // Wave 7 (W7c, EXD-19/20): the web research source (OFF by default behind research.web.enabled, SSRF-guarded client)
        VAANI.Wiring.ResearchWebWiring.Attach(graph);
        // the installed default configuration (vaani-config.json next to Vaani.exe): absent settings are seeded once, the voice tunables are read from it
        try { var seeded = await VaaniConfigFile.ApplyAsync(graph.Settings, null, ct).ConfigureAwait(false); if (seeded.Count > 0) VAANI.Diagnostics.VaaniLog.Info("config.seeded", new { keys = seeded.ToArray() }); } catch (Exception e) when (e is not OperationCanceledException) { VAANI.Diagnostics.VaaniLog.Info("config.seed_failed", new { error = e.Message }); }
        var protector = options.SecretProtector ?? new DpapiSecretProtector();
        var secrets = new DpapiSecretProvider(Path.Combine(graph.Paths.Root, "secrets"), protector);

        // FX 2026-12-14 (D): the OpenRouter per-model options (reasoning models learned from an empty answer are kept in <data>\cache)
        var openRouterOptions = new VAANI.Brain.Gateway.Http.OpenRouterModelOptions(Path.Combine(graph.Paths.Root, "cache", "openrouter-reasoning-models.json"));
        var definitions = DefaultDefinitions().Select(d => d.Id == OpenRouterProviderId ? d with { ModelOptions = openRouterOptions } : d).ToList();
        if (options.ExtraDefinitions is { Count: > 0 } extra) definitions.AddRange(extra);
        // Vaani's own small brain (bundled llama-server + Qwen3.5-2B): registered AFTER the cloud providers, ladder-only (never in the default brain route)
        var selfBrain = options.SelfBrain;
        // the triage model is asked on EVERY turn: on a small card it claims the GPU memory first (the screen brain is the one that falls back to the CPU)
        var triageOptionsFirst = options.SelfBrain is null && options.SelfBrainLadder && Environment.GetEnvironmentVariable("VAANI_TRIAGE") != "0" ? VAANI.Native.SelfBrain.SelfBrainPaths.TriageOptions() : null;
        VAANI.Native.SelfBrain.SelfBrainServer? ownedSelfBrain = null;
        if (selfBrain is null && options.SelfBrainLadder)
        {
            ownedSelfBrain = new VAANI.Native.SelfBrain.SelfBrainServer(VAANI.Native.SelfBrain.SelfBrainPaths.DefaultOptions(), time: time);
            selfBrain = ownedSelfBrain;
            VAANI.Diagnostics.DiagnosticsRegistry.Default.Add(new VAANI.Wiring.SelfBrain.SelfBrainHealthProbe(ownedSelfBrain));
            var pre = ownedSelfBrain.Preflight();
            VAANI.Diagnostics.VaaniLog.Info("selfbrain.state", new { state = "registered", fault = pre?.Kind.ToString(), threads = ownedSelfBrain.Options.Threads });
        }
        // owner 2026-12-17 TRIAGE: the generic small model on its OWN server (the screen brain cannot chat: measured, it answers everything with one canned line)
        VAANI.Native.SelfBrain.SelfBrainServer? ownedTriage = null;
        if (options.SelfBrain is null && options.SelfBrainLadder && Environment.GetEnvironmentVariable("VAANI_TRIAGE") != "0" && triageOptionsFirst is { } triageOptions
            && !string.Equals(triageOptions.ModelPath, VAANI.Native.SelfBrain.SelfBrainPaths.DefaultOptions().ModelPath, StringComparison.OrdinalIgnoreCase))
        {
            ownedTriage = new VAANI.Native.SelfBrain.SelfBrainServer(triageOptions, time: time);
            VAANI.Diagnostics.VaaniLog.Info("triage.state", new { state = "registered", gpuLayers = triageOptions.GpuLayers });
        }
        if (selfBrain is not null) definitions.Add(VAANI.Wiring.SelfBrain.SelfBrainWiring.Definition(selfBrain));
        var store = new ProviderSettingsStore(graph.Settings, definitions);
        var spend = new PersistentSpendLog(graph.Database);
        var activity = new BrainActivity();
        var transport = new LoggingHttpTransport(options.Transport ?? new HttpClientTransport(HttpClientTransport.CreateDefaultClient()));   // diagnostics: gateway.http (host, status, timings only)
        var hub = new GatewayHub(definitions, store, secrets, transport, new FanOutAttemptSink(activity, new VAANI.Wiring.Diagnostics.GatewayAttemptLogSink()), spend, time);
        lateHub = hub;
        var hubError = await hub.ReloadAsync(ct).ConfigureAwait(false);
        // why no brain answered a turn: this turn's gateway failure (shown in the chat, logged, and in the "brain" health item)
        var brainOutcomes = new BrainCallOutcomes(time);
        var brainReasons = new BrainReasonDiagnoser(brainOutcomes, activity, time);
        VAANI.Diagnostics.DiagnosticsRegistry.Default.Add(new BrainReasonHealthProbe(brainReasons));

        var triggerLog = new PersistentTriggerLog(graph.Database);
        // a cloud brain gets the planner call (and screen / scaffold work) only: the short-budget helpers (ears 6.5 s, voice language understanding 4 s) never
        // leave this computer; they use Vaani's own small brain or their rules fallback
        var delegates = new ModelDelegates(hub) { Outcomes = brainOutcomes };
        // the planner budget follows the brain that will answer: 12 s for local brains, brain.remote.timeoutSeconds (default 90 s) when the route reaches
        // a cloud brain; while it waits on a remote brain for more than 2 s the status says so (the avatar already shows Thinking)
        var budgetSettings = new VAANI.Wiring.Voice.SettingsSnapshot(async token =>
        {
            var all = await graph.Settings.GetAllAsync(token).ConfigureAwait(false);
            return all.Ok ? all.Value : null;
        });
        await budgetSettings.RefreshAsync(ct).ConfigureAwait(false);
        var brainBudget = new BrainTimeBudget(() => hub.State, () => budgetSettings.Get(BrainTimeBudget.RemoteTimeoutSettingKey));
        VaaniRuntime? runtimeRef = null;
        // the planner route: the cloud providers the person switched on, in preference order, for Normal-privacy turns only (CloudBrainRoute)
        var planner = new ModelConversationPlanner(CloudBrainRoute.Planner(delegates, () => hub.State, OpenRouterProviderId,
            () => CloudBrainRoute.IsOn(budgetSettings.Get(CloudBrainRoute.FreeConsentKey))), brainBudget.PlannerTimeout)
        {
            SlowNotice = () => runtimeRef?.NoteBrainWaiting(brainBudget.RemoteProviderId())
        };
        // the fast path answers a plain catalogue request (time, battery, "volume 50 karo", "downloads kholo") without a model; anything else goes to
        // the planner, which sees the action catalogue and REAL facts (clock, battery, volume) in its situation
        var devices = options.Devices ?? VAANI.Brain.Actions.DevicePorts.None;
        // owner 2026-12-18: the installed apps join the speech-repair vocabulary (read once in the background; never blocks start-up, a failure only means the base list is used)
        if (devices.Apps is { } appIndex) _ = Task.Run(() => { try { VAANI.Brain.Reflex.TranscriptCorrector.SetInstalledApps(appIndex.List().Select(x => x.DisplayName).Concat(VAANI.Wiring.LiveMode.LiveSites.SiteNames()).ToList()); } catch (Exception) { } });
        // 2026-12-14 Jarvis contract: the failure ladder. When the cloud brain is unreachable, too slow or its answer is unusable, the SAME turn goes on
        // with Vaani's own small brain (short prompt, grammar-constrained JSON), then the internet, then ONE concrete question
        var selfCall = selfBrain is null ? null : VAANI.Wiring.SelfBrain.SelfBrainWiring.Call(() => hub.State, selfBrain);
        var webLookup = options.WebLookup ?? (options.SelfBrainLadder
            ? new VAANI.Wiring.SelfBrain.ResearchWebLookup(new VAANI.Research.DualBrowserResearchEngine(VAANI.Research.SsrfGuard.CreateSafeClient(), graph.Permissions, graph.Voe,
                graph.Audit, null, null, VAANI.Wiring.ResearchWebWiring.SourceTimeout))
            : null);
        IConversationPlanner turnPlanner = options.SelfBrainLadder
            ? new VAANI.Brain.SelfBrain.BrainLadder(planner, selfCall, () => webLookup is not null, time: time) { OnStep = step => runtimeRef?.NoteLadderStep(step) }
            : planner;
        // owner 2026-12-16 SCREEN FIRST (VAANI.Brain.SelfBrain.ScreenFirstPlanner; OFF by default, VAANI_SCREEN_FIRST=1): the self brain's screen mode reads window
        // work first, so the big model is only needed for big programming / research. Its acts are ASKED first (self-brain plan); anything else goes on to turnPlanner
        Func<VAANI.Brain.SelfBrain.ScreenSituation>? screenSituation = null;
        VAANI.Brain.SelfBrain.ScreenFirstPlanner? screenFirst = null;
        if (options.ScreenFirst && selfCall is not null)
            turnPlanner = screenFirst = new VAANI.Brain.SelfBrain.ScreenFirstPlanner(turnPlanner, selfCall,
                () => screenSituation?.Invoke() ?? new VAANI.Brain.SelfBrain.ScreenSituation(Array.Empty<VAANI.Brain.SelfBrain.ScreenWindowFact>(), 0, false, false), () => true)
            { OnStep = step => VAANI.Diagnostics.VaaniLog.Info("screenfirst.step", new { step }) };
        // owner 2026-12-17 TRIAGE (VAANI.Brain.SelfBrain.TriagePlanner): the small model answers small questions at once; window / screen work goes to the screen chain; search / big work to the cloud brain
        if (ownedTriage is not null)
        {
            IConversationPlanner ladderOnly = options.SelfBrainLadder ? new VAANI.Brain.SelfBrain.BrainLadder(planner, selfCall, () => webLookup is not null, time: time) { OnStep = step => runtimeRef?.NoteLadderStep(step) } : planner;
            turnPlanner = new VAANI.Brain.SelfBrain.TriagePlanner(VAANI.Wiring.SelfBrain.SelfBrainWiring.TriageCall(ownedTriage, transport), turnPlanner, ladderOnly, time: time, bigPrimary: planner,
                searchChain: selfCall is null ? null : new VAANI.Brain.SelfBrain.SelfFirstPlanner(new VAANI.Brain.SelfBrain.BrainLadder(new VAANI.Brain.SelfBrain.SkippedPlanner(), selfCall, () => webLookup is not null, time: time), ladderOnly))
            { OnStep = step => VAANI.Diagnostics.VaaniLog.Info("triage.step", new { step }) };
        }
        var engine = new ConversationEngine(turnPlanner, triggerLog, new EarsService(delegates.ForEars()), new VAANI.Brain.Reflex.ReflexLane(time, devices), time: time,
            facts: new VAANI.Brain.Actions.SituationFactsReader(time, devices));
        // OA 2026-12-14 OS ATLAS (docs/OS_ATLAS.md): the shipped OS-action list + the learned overlay in <data>\osatlas\learned. The planner gets only a
        // per-sentence shortlist (<= 600 chars) in the turn's user message; with no brain the offline rung runs a SURE read-only match; learning rows are
        // audited; the switch osatlas.learn.enabled turns learning off; the "osatlas" health probe shows counts, degraded commands and overlay problems
        var atlas = VAANI.Wiring.Atlas.OsAtlasWiring.Create(graph.Paths.Root, new VAANI.Wiring.Atlas.AuditLogAtlasAudit(graph.Audit),
            () => budgetSettings.Get(VAANI.OsAtlas.LearningPolicy.SettingKey), time);
        engine.AtlasShortlist = text => VAANI.Wiring.Atlas.OsAtlasWiring.Shortlist(atlas, text);
        engine.AtlasReflex = text => VAANI.Wiring.Atlas.OsAtlasWiring.Reflex(atlas, text);
        VAANI.Diagnostics.DiagnosticsRegistry.Default.Add(new VAANI.Wiring.Atlas.OsAtlasHealthProbe(atlas));

        VAANI.Wiring.Voice.TurnHandler handler = (text, lang, token) => runtimeRef is null
            ? throw new InvalidOperationException("The runtime is not started yet.")
            : runtimeRef.HandleVoiceTurnAsync(text, lang, token);
        // the optional Piper voice (voice.engine = piper) next to the Windows voices: wraps the Windows voice, used only when chosen AND installed
        if (options.PiperVoice && host.VoiceOutput is VAANI.Native.Tts.WindowsVoiceOutput windowsVoice)
            host.VoiceOutput = new VAANI.Native.Tts.PiperVoiceOutput(windowsVoice, new VAANI.Native.Tts.NAudioWavPlayer(),
                () => VAANI.Native.Tts.PiperVoiceOutput.ParseChoice(budgetSettings.Get(VAANI.Native.Tts.PiperVoiceOutput.SettingKey)));
        IVoiceChannel? voice;
        IVoiceOutput? speechOutput = null;
        IDisposable? ownedMic = null, ownedStt = null;
        VAANI.Wiring.Voice.SttEngineSelector? sttEngines = null;
        if (options.VoiceChannelFactory is { } vf) voice = vf(graph, handler);
        else
        {
            var vb = await BuildVoice(graph, host, delegates, handler, time, ct).ConfigureAwait(false);
            voice = vb.Channel; speechOutput = vb.Output; ownedMic = vb.OwnedMic; ownedStt = vb.OwnedStt; sttEngines = vb.SttEngines;
        }
        // typed replies are spoken only when the setting speak.typedReplies is on (default off); read asynchronously at each reply
        var typedSpeaker = new TypedReplySpeaker(speechOutput ?? host.VoiceOutput, async token =>
        {
            var cur = await graph.Settings.GetAllAsync(token).ConfigureAwait(false);
            return cur.Ok && cur.Value!.TryGetValue(TypedReplySpeaker.SettingKey, out var v) && TypedReplySpeaker.IsOn(v);
        });
        IServerStop? serverStop = options.ServerStop;
        var screenBackend = options.ScreenBackend ?? CreateScreenBackend();
        // SEC-08: a turn that asks for a provider switch is understood by CloudProviderIntentResolver (local model packet, closed enum) and the
        // switch itself stays the explicit, confirmed CloudApiProviderManager.SetActiveProviderAsync (Level 3, held for the person's yes)
        var cloudManager = new VAANI.Connectors.CloudApiProviderManager(HardenedHttp.CreateClient(), new WindowsDpapiSecretStore(),
            new VAANI.Storage.SettingsRepository(graph.Database), graph.Audit);
        var switchHandler = new SwitchProviderHandler(
            new VAANI.Agents.Routing.CloudProviderIntentResolver(CloudProviderIntentModels.FromDelegate(delegates.For(ModelRole.Planner))),
            (id, token) => cloudManager.SetActiveProviderAsync(id, token));
        // Vaani's own settings (settings_get / settings_set over the whitelist), the Windows page for the person's one click, the internet rung
        var selfSettings = new VAANI.Wiring.SelfBrain.SelfSettingsStore(graph.Settings, (key, value) =>
        {
            budgetSettings.RefreshInBackground();
            if (key == VAANI.Core.Language.VaaniLanguage.SettingKey) runtimeRef?.SetLanguageSetting(VAANI.Core.Language.VaaniLanguage.Parse(value));
            // the provider model / switch take effect live (the gateway is rebuilt from the stored settings)
            if (key.StartsWith("gateway.provider.", StringComparison.Ordinal) || key == CloudBrainRoute.FreeConsentKey)
                _ = Task.Run(async () => { try { await hub.ReloadAsync().ConfigureAwait(false); } catch (Exception) { } });
        }, time)
        {
            // FX 2026-12-14 (E1): "kar di" only when the language is really the runtime's language now
            LiveCheck = (key, value) => key == VAANI.Core.Language.VaaniLanguage.SettingKey
                && runtimeRef is { } rt && rt.LanguageSetting != VAANI.Core.Language.VaaniLanguage.OrDefault(VAANI.Core.Language.VaaniLanguage.Parse(value))
                ? "the running conversation still uses " + rt.LanguageSetting : null,
        };
        var settingsSet = new SettingsSetHandler(selfSettings, time: time);
        var vaaniSettings = new VaaniSettingsBridge();
        var pageHandler = new OpenSettingsPageHandler(options.SettingsPages, options.MicrophoneAccess, time, vaaniSettings) { Notify = (text, lang) => runtimeRef?.Announce(text, lang) };
        // FX 2026-12-14 (E6): weather (Open-Meteo) and news (RSS, https feeds on real host names only) from keyless public data, through the logged gateway transport
        var publicData = new VAANI.Wiring.Research.PublicDataLookup(options.PublicDataTransport ?? transport,
            () => budgetSettings.Get(VAANI.Wiring.Research.PublicDataLookup.CitySettingKey),
            () => VAANI.Wiring.Research.PublicDataLookup.ParseFeeds(budgetSettings.Get(VAANI.Wiring.Research.PublicDataLookup.FeedsSettingKey)), time);
        // FX 2026-12-14 (D): the OpenRouter model list (24 h cache in the profile) for Settings and for settings_set validation
        var openRouter = new OpenRouterModels(options.PublicDataTransport ?? transport, Path.Combine(graph.Paths.Root, "cache"), time);
        // FX 2026-12-14: per-turn notes for the planner (never the system text): Vaani's last own settings change and the hidden settings / pages that fit
        engine.TurnHints = text => TurnHintText(settingsSet.LastChange is { } c && time.GetUtcNow() - c.At < TimeSpan.FromMinutes(15) ? c : null, text);
        // WT 2026-12-14: the web form task (facts in <profile>\facts, DPAPI; step rows in the hash-chained audit; its note goes IN FRONT of the other notes)
        IActionAudit? webAudit = null;
        var webForms = VAANI.Wiring.WebTasks.WebTaskWiring.Create(graph.Paths.Root, protector, options.WebTasks, () => webAudit, time);
        engine.TurnHints = VAANI.Wiring.WebTasks.WebTaskWiring.WithHint(engine.TurnHints, () => webForms.Engine);
        // RF 2026-12-14 (docs/PLAN_REPO_FIX_2026-12-14.md): repo_fix = read / edit / test code IN a folder the person names, after ONE grant card. Its note goes IN
        // FRONT (only when the sentence names a folder and asks for a change); the loop thinks through the normal brain route (the cloud brain first, then the self brain)
        var repoSentences = new VAANI.Wiring.RepoFix.RepoFixSentences(time);
        // owner 2026-12-15 LIVE PREVIEW: the hub every code task reports to (repo_fix / work-folder code); the shell's preview window renders it
        var preview = new VAANI.Wiring.Preview.LivePreviewHub(Path.Combine(graph.Paths.Root, "preview")) { Offer = (text, lang) => runtimeRef?.Announce(text, lang) };
        engine.TurnHints = VAANI.Wiring.RepoFix.RepoFixWiring.WithHint(engine.TurnHints, repoSentences);
        // RF2 2026-12-14: when the planner's answer cannot be used for such a sentence (an unknown action, or code work that never opens the folder), the
        // offered repo_fix is used instead (the grant card still asks): examiner run 2 lost 2 of 20 to "kaam mere bas mein nahi" without a card
        engine.RejectedActRescue = VAANI.Wiring.RepoFix.RepoFixWiring.Rescue(repoSentences);
        // Owner 2026-12-15 (option 2): read_document = read a named / attached file or folder of ANY kind here and answer from it (Level 2, read only). Its
        // note goes IN FRONT when the sentence names an existing path and is not a code change; its rescue comes after repo_fix's
        var docSentences = new VAANI.Wiring.Documents.DocumentSentences(time);
        engine.TurnHints = VAANI.Wiring.Documents.DocumentWiring.WithHint(engine.TurnHints, docSentences);
        engine.RejectedActRescue = VAANI.Wiring.Documents.DocumentWiring.Rescue(engine.RejectedActRescue, docSentences);
        var repoModel = selfCall is null ? delegates.For(ModelRole.Scaffold) : VAANI.Wiring.SelfBrain.SelfBrainWiring.WithFallback(delegates.For(ModelRole.Scaffold), selfCall, null);
        var repoFix = VAANI.Wiring.RepoFix.RepoFixWiring.Create(graph, repoModel, () => webAudit, repoSentences, time, notify: (text, lang) => runtimeRef?.Announce(text, lang), preview: preview);
        var readDocument = VAANI.Wiring.Documents.DocumentWiring.Create(graph.Paths.Root, repoModel, docSentences, time, notify: (text, lang) => runtimeRef?.Announce(text, lang));
        // owner 2026-12-15 (self-written readers): readers Vaani wrote and tested for new file types (<data>\extensions\readers, pinned by SHA-256)
        var readerExtensions = new VAANI.Wiring.Documents.ReaderExtensions(graph.Paths.Root);
        VAANI.Storage.DocumentText.ExtensionReader ??= readerExtensions.Read;
        VAANI.Wiring.Documents.DocumentWiring.HasOwnReader ??= ext => readerExtensions.Approved(ext) is not null;
        // owner 2026-12-15 VOICE DOCUMENT MODE (VAANI.Wiring.VoiceDoc): read_aloud (a file or the screen, part by part, the place kept), screen_scroll (the window's
        // own scroll pattern; keys only after a yes), open_file. Offered per turn; the reading-session line goes IN FRONT so short follow-ups always see it
        var screenSource = options.ScreenContext ?? new VAANI.Native.Screen.RedactingScreenContextSource(new VAANI.Native.Screen.WindowsScreenContextSource());
        var windowView = options.WindowView ?? new VAANI.Native.Screen.WindowsWindowView(screenSource);
        var readSessions = new VAANI.Wiring.VoiceDoc.ReadAloudSessions(graph.Paths.Root, time);
        var voiceDocState = new VAANI.Wiring.VoiceDoc.VoiceDocState(time);
        // owner 2026-12-15 WINDOW DESK + WORK TRAIL (VAANI.Wiring.WindowDesk): window_list / window_arrange / work_back / work_forward / work_trail; the trail is kept in <data>\work-trail.json
        var windowDesk = options.WindowDesk ?? new VAANI.Native.Screen.Win32WindowDesk();
        var windowDeskService = new VAANI.Wiring.WindowDesk.WindowDeskService(windowDesk, new VAANI.Wiring.WindowDesk.WorkTrail(Path.Combine(graph.Paths.Root, "work-trail.json"), windowDesk, time));
        engine.TurnHints = VAANI.Wiring.WindowDesk.WindowDeskWiring.WithHint(engine.TurnHints, windowDeskService.Trail);
        var taskSession = new VAANI.Wiring.Actions.TaskSession(time);
        taskSession.Changed += (info, reason) => VAANI.Diagnostics.VaaniLog.Info("session.changed", new { active = info is not null, id = info?.Id, reason });
        engine.TurnHints = VAANI.Wiring.TaskSessions.TaskSessionWiring.WithHint(engine.TurnHints, taskSession);
        // owner 2026-12-17 LIVE MODE (VAANI.Wiring.LiveMode): live_start / live_stop; the loop reads the screen, asks the Planner model for ONE step, acts, reads again
        var liveSession = new VAANI.Wiring.LiveMode.LiveSession(time);
        engine.TurnHints = VAANI.Wiring.LiveMode.LiveWiring.WithHint(engine.TurnHints, liveSession);
        VAANI.Wiring.LiveMode.LiveController? liveController = null;
        var liveHandlers = new List<IActionHandler>();
        IReadOnlyList<IActionHandler>? liveAllHandlers = null;
        if (screenBackend is not null)
        {
            Func<string, CancellationToken, Task<VAANI.Wiring.LiveMode.LiveActResult>> liveOpenApp = async (name, ct) =>
            {
                var h = liveAllHandlers?.OfType<ILocalizedActionHandler>().FirstOrDefault(x => x.Name == "open_app");
                if (h is null) return new VAANI.Wiring.LiveMode.LiveActResult(false, "I cannot open apps here");
                var req = new ActionRequest("open_app", name, new Dictionary<string, string>());
                if (h is IRequestRiskHandler rh && rh.RiskOf(req, VAANI.Core.Models.LanguageCode.Hinglish).AsksEachTime) return new VAANI.Wiring.LiveMode.LiveActResult(false, "that app name is not an installed app");
                var res = await h.RunAsync(req, true, VAANI.Core.Models.LanguageCode.Hinglish, ct).ConfigureAwait(false);
                return new VAANI.Wiring.LiveMode.LiveActResult(res.Succeeded, res.Detail);
            };
            // owner QA 2026-12-18 ("browser par jao"): bring an ALREADY OPEN window to the front by a word of its title or its program; never Vaani's own window
            var ownPid = Environment.ProcessId;
            IEnumerable<VAANI.Native.Screen.DeskWindow> OtherWindows() => windowDesk.Windows().Where(w => w.Pid != ownPid && !w.Popup && w.Owner == 0);
            Func<string, CancellationToken, Task<VAANI.Wiring.LiveMode.LiveActResult>> liveFocus = (name, ct) =>
            {
                var n = (name ?? "").Trim();
                if (n.Length == 0) return Task.FromResult(new VAANI.Wiring.LiveMode.LiveActResult(false, "no window was named"));
                var all = OtherWindows().ToList();
                var hit = all.FirstOrDefault(w => w.Title.Contains(n, StringComparison.OrdinalIgnoreCase))
                    ?? all.FirstOrDefault(w => w.Process.Contains(n, StringComparison.OrdinalIgnoreCase));
                if (hit is null) return Task.FromResult(new VAANI.Wiring.LiveMode.LiveActResult(false, $"no open window matches '{n}'"));
                if (hit.State.Show == VAANI.Native.Screen.DeskShow.Minimized) windowDesk.SetShow(hit.Hwnd, VAANI.Native.Screen.DeskShow.Normal);
                return Task.FromResult(windowDesk.Focus(hit.Hwnd)
                    ? new VAANI.Wiring.LiveMode.LiveActResult(true, "front: " + hit.Title)
                    : new VAANI.Wiring.LiveMode.LiveActResult(false, "Windows did not let me bring that window to the front"));
            };
            var liveActor = new VAANI.Wiring.LiveMode.LiveScreenActor(new VAANI.App.Work.ScreenActionService(screenBackend, graph.Permissions, graph.Guard), graph.Permissions, liveOpenApp, liveFocus);
            liveController = new VAANI.Wiring.LiveMode.LiveController(liveSession, screenSource, delegates.For(ModelRole.Planner), liveActor,
                new VAANI.Wiring.LiveMode.LiveVoiceSpeaker(() => runtimeRef?.SpeechOutput, (text, lang) => runtimeRef?.Announce(text, lang), n => runtimeRef?.LiveNotesSurface?.Invoke(n)),new VAANI.Wiring.LiveMode.LiveCursor(new VAANI.Native.Screen.Win32CursorReader()),
                (evt, data) => VAANI.Diagnostics.VaaniLog.Info(evt, data),
                new VAANI.Wiring.LiveMode.LiveDocumentReader(repoModel, graph.Paths.Root) { KeepMemory = () => VAANI.Wiring.ResearchWebWiring.IsOn(budgetSettings.Get(VAANI.Wiring.LiveMode.LiveDocMemory.SettingKey)) },
                () => OtherWindows().Select(w => w.Title).Where(t => !string.IsNullOrWhiteSpace(t)).ToList());   // owner QA 2026-12-18: live mode reads + explains the whole document in front
            liveHandlers.Add(new VAANI.Wiring.LiveMode.LiveStartHandler(liveSession, graph.Permissions, liveController));
            liveHandlers.Add(new VAANI.Wiring.LiveMode.LiveStopHandler(liveSession, liveController));
        }

        screenSituation = () =>
        {
            var v = windowDeskService.Trail.View(1);
            var facts = windowDeskService.Visible().Select(w => new VAANI.Brain.SelfBrain.ScreenWindowFact(w.Title, w.Process, w.MonitorIndex, w.State.Show.ToString().ToLowerInvariant(), w.Popup)).ToList();
            return new VAANI.Brain.SelfBrain.ScreenSituation(facts, v.Total, v.CanBack, v.CanForward);
        };
        engine.TurnHints = VAANI.Wiring.VoiceDoc.VoiceDocWiring.WithHint(engine.TurnHints, readSessions, voiceDocState);
        var voiceDocHandlers = new IActionHandler[]
        {
            new VAANI.Wiring.VoiceDoc.ReadAloudHandler(new VAANI.Wiring.VoiceDoc.ReadAloudServices
            {
                Sessions = readSessions, Model = repoModel, Window = windowView, DataRoot = graph.Paths.Root, FileUsed = voiceDocState.NoteDocument,
            }),
            new VAANI.Wiring.VoiceDoc.ScreenScrollHandler(windowView, screenBackend is null ? null : new VAANI.App.Work.ScreenActionService(screenBackend, graph.Permissions, graph.Guard), voiceDocState),
            new VAANI.Wiring.VoiceDoc.OpenFileHandler(options.FileOpener ?? (options.Devices is null ? null : VAANI.Wiring.VoiceDoc.OpenFileHandler.ShellOpen), graph.Paths.Root, state: voiceDocState),
        };
        var addReader = new VAANI.Wiring.Documents.AddReaderHandler(new VAANI.Wiring.Documents.AddReaderServices
        {
            Permissions = graph.Permissions,
            Coding = new VAANI.Agents.CodingAssistantService(graph.Permissions, graph.Voe, graph.Audit),
            Model = repoModel,
            Extensions = readerExtensions,
            DataRoot = graph.Paths.Root,
            Audit = () => webAudit,
            Time = time,
            Notify = (text, lang) => runtimeRef?.Announce(text, lang),
        });
        // owner 2026-12-15 (camera + CCTV, VAANI.Wiring.Cctv): camera_capture (this PC's webcam) and the Hikvision CCTV actions; cameras + DPAPI passwords +
        // events + snapshots in <data>\cctv. A person seen by the watch is told at once: a chat line with the photo path, ALWAYS spoken (runtime.Alert)
        VAANI.Wiring.Cctv.CctvServices? cctv = null;
        try
        {
            cctv = VAANI.Wiring.Cctv.CctvWiring.Create(graph.Paths.Root, protector, e =>
            {
                if (runtimeRef is not { } rt) return;
                var lang = VAANI.Core.Language.VaaniLanguage.OrDefault(rt.LanguageSetting);
                if (VAANI.Wiring.Cctv.CctvWiring.AlertText(e, lang) is { } t) rt.Alert(t.Screen, t.Spoken, lang);
            }, time);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { VAANI.Diagnostics.VaaniLog.Warn("cctv.unavailable", new { error = ex.GetType().Name }); }
        var cameraSentences = new VAANI.Wiring.Cctv.CameraSentences(time);
        engine.TurnHints = VAANI.Wiring.Cctv.CctvWiring.WithHint(engine.TurnHints, cctv, cameraSentences);
        var cameraCapture = new VAANI.Wiring.Cctv.CameraCaptureHandler(new VAANI.Wiring.Cctv.CameraCaptureServices
        {
            Camera = new VAANI.Native.Camera.WindowsLocalCamera(),
            WorkRoot = Path.Combine(graph.Paths.Root, "work"),
            Model = repoModel,
            Time = time,
            LastSentence = cameraSentences.Last,
            OnPhoto = path => { if (cctv is not null) cctv.LastPhoto = path; },
            Notify = (text, lang) => runtimeRef?.Announce(text, lang),
        });
        // RF4: an unfinished code task can be continued from its notes ("aage badho" -> repo_fix on the same folder, after the card)
        engine.TurnHints = VAANI.Wiring.RepoFix.RepoFixWiring.WithResumeHint(engine.TurnHints, repoFix.ResumeHint);
        // owner 2026-12-15 (mail): screenshot_save (Level 2, PNG in <data>\work\screenshots) + compose_email (Level 3 draft) + send_email (Level 4, exact
        // mail on the card) through the installed Outlook; offered only for screenshot / mail sentences, IN FRONT of the other offers (VAANI.Wiring.Mail)
        var mail = VAANI.Wiring.Mail.MailWiring.Create(graph.Paths.Root, time: time);
        engine.TurnHints = VAANI.Wiring.Mail.MailWiring.WithHint(engine.TurnHints);
        engine.TurnHints = VAANI.Wiring.Actions.ListFolderHint.With(engine.TurnHints);
        engine.TurnHints = VAANI.Wiring.Actions.WorkHistoryHint.With(engine.TurnHints);
        engine.TurnHints = VAANI.Wiring.Actions.SystemAndFolderHint.With(engine.TurnHints);   // QA 2026-12-18: system_status (HARD-06) + organize_folder (HARD-04)
        // owner 2026-12-15 LIVE PREVIEW: preview_show / preview_hide offered when the sentence is about the preview (in front of the other notes)
        engine.TurnHints = VAANI.Wiring.Preview.PreviewWiring.WithHint(engine.TurnHints, preview);
        // QA 2026-12-17 TC-SCR-01: explaining a whole window is not a tiny task, and the local 2B measured poorly on long screen text (repeated, invented lines, GUI 2026-12-17), so the normal
        // (stronger) model explains first; when it cannot (offline, cancelled, slow) the local small model explains, and only an answer that does not repeat itself is shown.
        Func<ModelRequest, CancellationToken, Task<string>> screenExplainModel = delegates.For(ModelRole.Screen);
        if (ownedTriage is not null)
        {
            var mainScreen = screenExplainModel; var localScreen = VAANI.Wiring.SelfBrain.SelfBrainWiring.TriageCall(ownedTriage, transport);
            screenExplainModel = async (req, ct) =>
            {
                try { return await mainScreen(req, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception) { /* falls to the local small model */ }
                var prompt = req.Prompt.Length > 4200 ? req.Prompt[..4200] : req.Prompt;   // the small model's window is 4,096 tokens
                var a = await localScreen(new VAANI.Brain.SelfBrain.SelfBrainRequest(req.System, prompt, 300, null), ct).ConfigureAwait(false);
                var paras = (a ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (paras.Length != paras.Distinct(StringComparer.OrdinalIgnoreCase).Count()) throw new InvalidOperationException("the small model repeated itself");
                return a ?? "";
            };
        }
        var helperModel = options.SelfBrainLadder ? VAANI.Wiring.SelfBrain.SelfBrainWiring.WithFallback(delegates.For(ModelRole.Language), selfCall, null) : delegates.For(ModelRole.Language);
        // SK 2026-12-14: imported skills / plugins (<profile>\skills); use_skill loads one for a turn, read only (the pack's scripts / hooks / MCP never run)
        VAANI.Skills.SkillLibrary? skills = null;
        try { skills = VAANI.Wiring.Skills.SkillsWiring.Create(graph.Paths.Root, graph.Audit, () => runtimeRef?.LanguageSetting ?? VAANI.Core.Language.VaaniLanguage.Default, time); }
        catch (Exception ex) when (ex is not OperationCanceledException) { VAANI.Diagnostics.VaaniLog.Warn("skills.unavailable", new { error = ex.GetType().Name }); }
        var selfService = new IActionHandler[]
        {
            new VAANI.Wiring.Skills.UseSkillHandler(skills),
            new SettingsGetHandler(selfSettings),
            settingsSet,
            pageHandler,
            new WebSearchHandler(webLookup, () => VAANI.Wiring.ResearchWebWiring.IsOn(budgetSettings.Get(VAANI.Wiring.ResearchWebWiring.SettingKey)),
                webLookup is null ? null : VAANI.Wiring.SelfBrain.SelfBrainWiring.Answerer(helperModel)) { PublicData = options.SelfBrainLadder || options.PublicDataTransport is not null ? publicData : null },
            // QA 2026-12-17 TC-SCR-01: the screen text (already read and secret-filtered) is explained by the LOCAL small model first (a small task, 0.5 s, nothing leaves the PC);
            // the cloud vision call (18 s, cancelled, empty model name) only when the local one cannot
            // read-only screen explanation (FW screen class): the window in front, secrets filtered, explained by the Screen-role model
            new ScreenExplainHandler(options.ScreenContext ?? new VAANI.Native.Screen.RedactingScreenContextSource(new VAANI.Native.Screen.WindowsScreenContextSource()),
                screenExplainModel),
            // OA 2026-12-14: the OS atlas actions (os_find / os_do / os_troubleshoot; tiers from the atlas entry, see OsAtlasHandlers.cs)
            new OsFindHandler(atlas), new OsDoHandler(atlas), new OsTroubleshootHandler(atlas),
            // WT 2026-12-14: web_form_task (every gate is a Level-3 question with the exact data; see VAANI.Wiring.WebTasks.WebFormTaskHandler)
            webForms,
            // RF 2026-12-14: repo_fix (Level 3 grant card for one folder, then a bounded tool loop as a work item; see VAANI.Wiring.RepoFix.RepoFixHandler)
            repoFix,
            // owner 2026-12-15: read_document (read any file / folder here and answer; work item; see VAANI.Wiring.Documents.DocumentReadHandler)
            readDocument,
            // owner 2026-12-15: add_file_reader (write + test + pin a reader for a new file type; Level 3, asks every time)
            addReader,
            // owner 2026-12-15: screenshot_save / compose_email / send_email (VAANI.Wiring.Mail)
            mail.Shot, mail.Compose, mail.Send,
            // owner 2026-12-15: camera_capture + the CCTV actions (VAANI.Wiring.Cctv; contextual, offered by CctvWiring.Hint)
            cameraCapture,
            new VAANI.Wiring.Cctv.CctvAddHandler(cctv), new VAANI.Wiring.Cctv.CctvRemoveHandler(cctv), new VAANI.Wiring.Cctv.CctvListHandler(cctv), new VAANI.Wiring.Cctv.CctvTestHandler(cctv),
            new VAANI.Wiring.Cctv.CctvSnapshotHandler(cctv), new VAANI.Wiring.Cctv.CctvWatchHandler(cctv), new VAANI.Wiring.Cctv.CctvStatusHandler(cctv),
            new VAANI.Wiring.Cctv.CctvEnrollHandler(cctv), new VAANI.Wiring.Cctv.CctvForgetHandler(cctv), new VAANI.Wiring.Cctv.CctvPeopleHandler(cctv),
            // owner 2026-12-15: voice document mode (read_aloud / screen_scroll / open_file; see VAANI.Wiring.VoiceDoc)
            voiceDocHandlers[0], voiceDocHandlers[1], voiceDocHandlers[2],
            // owner 2026-12-15: window desk + work trail (see VAANI.Wiring.WindowDesk)
            new VAANI.Wiring.WindowDesk.WindowListHandler(windowDeskService), new VAANI.Wiring.WindowDesk.WindowArrangeHandler(windowDeskService),
            new VAANI.Wiring.WindowDesk.WorkBackHandler(windowDeskService), new VAANI.Wiring.WindowDesk.WorkForwardHandler(windowDeskService), new VAANI.Wiring.WindowDesk.WorkTrailHandler(windowDeskService),
            new VAANI.Wiring.TaskSessions.SessionStartHandler(taskSession), new VAANI.Wiring.TaskSessions.SessionStopHandler(taskSession),
            // owner 2026-12-15: preview_show / preview_hide (Level 2; Vaani's own Live Preview window, no focus change; VAANI.Wiring.Preview)
            new VAANI.Wiring.Preview.PreviewShowHandler(preview, graph.Paths.Root), new VAANI.Wiring.Preview.PreviewHideHandler(preview),
        };
        selfService = selfService.Concat(liveHandlers).ToArray();
        // owner 2026-12-18: 10-day work history (work records + the action log), read only
        selfService = selfService.Append(new VAANI.Wiring.Actions.WorkHistoryHandler(new VAANI.Storage.WorkRecordStore(graph.Database), graph.Audit, time)).ToArray();
        var ports = BuildPorts(graph, voice, serverStop, screenBackend, switchHandler, () => hub.State, devices, time, selfService, preview,
            appOpened: name => windowDeskService.Trail.Record(VAANI.Wiring.WindowDesk.WindowDeskWiring.AppOpenedStep(windowDeskService.Trail, name)));
        liveAllHandlers = ports.Handlers;
        { var byName = ports.Handlers.ToDictionary(h => h.Name, StringComparer.OrdinalIgnoreCase); foreach (var od in ports.Handlers.OfType<VAANI.Wiring.Actions.OsDoHandler>()) od.Native = n => byName.TryGetValue(n, out var h) ? h : null; }   // atlas entries that are a Vaani action run through it
        // voice document mode: stop_speech / stop_all end the reading aloud and keep its place
        ports = ports with { Speech = VAANI.Wiring.VoiceDoc.VoiceDocWiring.HookSpeech(ports.Speech, readSessions) };
        // the yes/no confirmation is understood by a model: with the ladder on, the self brain answers it when the cloud brain cannot (never a dead end)
        var confirmModel = options.SelfBrainLadder
            ? VAANI.Wiring.SelfBrain.SelfBrainWiring.WithFallback(delegates.For(ModelRole.Language), selfCall, VAANI.Wiring.SelfBrain.SelfBrainWiring.ConfirmSchema)
            : delegates.For(ModelRole.Language);
        // a yes / no / new-order answer is a SMALL task: the local small model reads it first (measured 16/16 on yes / no / "nahi, tum padhke batao"), the cloud brain only
        // when it cannot. This took a 2-3 s round trip out of every turn that follows a question.
        if (ownedTriage is not null)
        {
            var slowConfirm = confirmModel; var localConfirm = VAANI.Wiring.SelfBrain.SelfBrainWiring.TriageCall(ownedTriage, transport);
            confirmModel = async (req, ct) =>
            {
                try { return await localConfirm(new VAANI.Brain.SelfBrain.SelfBrainRequest(req.System, req.Prompt, req.MaxTokens > 0 ? req.MaxTokens : 80, VAANI.Wiring.SelfBrain.SelfBrainWiring.ConfirmSchema), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception) { return await slowConfirm(req, ct).ConfigureAwait(false); }
            };
        }
        var executor = new TurnExecutor(ports, graph.Permissions, confirmModel, time, session: taskSession);
        // 2026-12-15 (owner report): "tum kya kar sakte ho?" is answered with no brain, from the handlers that really exist in THIS runtime / edition
        engine.CapabilityAnswer = lang => VAANI.Brain.Actions.CapabilityAnswer.Build(executor.HandlerNames, lang);

        // Wave 7: every act turn / stop / release is written to the hash-chained audit log (EXC-08, EXC-09); the spoken-act confidence floor
        // is the setting voice.minConfidence (EXC-07); the kill switch is persisted and restored BEFORE anything can act (EXC-01)
        var actionAudit = new HashChainActionAudit(graph.Audit);
        executor.Audit = actionAudit;
        webAudit = actionAudit;
        executor.VoiceMinConfidenceSource = async token =>
        {
            var cur = await graph.Settings.GetAllAsync(token).ConfigureAwait(false);
            return cur.Ok && cur.Value!.TryGetValue(VoiceMinConfidenceSettingKey, out var v)
                && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
        };
        // EXD-05: work records survive a restart; anything an earlier run left Queued / Running is closed as Interrupted (never resumed)
        var workRecords = new VAANI.Storage.WorkRecordStore(graph.Database) { Sanitizer = VAANI.Security.SecretRedactor.Redact };
        executor.WorkRecords = workRecords;
        string? workHistoryProblem = null;
        try
        {
            await workRecords.MarkInterruptedAsync(executor.RunId, ExecutorText.Interrupted, ct).ConfigureAwait(false);
            var earlier = await workRecords.ListRecentAsync(20, ct).ConfigureAwait(false);
            executor.LoadHistory(earlier.Where(r => r.RunId != executor.RunId).Select(TurnExecutor.HistoryView));
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { workHistoryProblem = "earlier work could not be read (" + ex.GetType().Name + ")"; }

        var killPersistence = new KillSwitchPersistence(graph.Permissions, async (key, value, token) =>
        {
            var r = await graph.Settings.UpdateAsync(key, value, token).ConfigureAwait(false);
            return r.Ok;
        }, actionAudit);
        var stored = await graph.Settings.GetAllAsync(ct).ConfigureAwait(false);
        await killPersistence.RestoreAsync(stored.Ok && stored.Value!.TryGetValue(KillSwitchPersistence.SettingKey, out var ks) ? ks : null, ct).ConfigureAwait(false);

        var baseUnavailable = new List<UnavailableCapability>();
        if (screenBackend is null)
            baseUnavailable.Add(new("screen_control", "clicking and typing on the screen is not available (the screen-input layer could not be created on this machine)"));
        if (hubError is not null)
            baseUnavailable.Add(new("provider_settings", hubError));
        if (workHistoryProblem is not null)
            baseUnavailable.Add(new("work_history", workHistoryProblem));

        var runtime = new VaaniRuntime(engine, executor, triggerLog, activity, voice, hub, baseUnavailable,
            liveUnavailable: () => LiveProblems(hub),
            extraFlags: () =>
            {
                var flags = new List<string>();
                if (hub.State is { } gw && gw.CloudOrder.Count == 0) flags.Add(VaaniRuntime.NoCloudBrainFlag);   // honest: nothing outside is set up (Brains page)
                if (hub.SpendLogProblem is { } p) flags.Add(p);
                if (killPersistence.LastWriteProblem is not null) flags.Add("kill_switch_not_saved");
                if (executor.WorkRecordProblem is not null) flags.Add("work_records_not_saved");
                return flags;
            },
            onDispose: async () =>
            {
                try { ownedMic?.Dispose(); } catch (Exception) { }
                try { ownedStt?.Dispose(); } catch (Exception) { }
                try { ownedSelfBrain?.Dispose(); } catch (Exception) { }
                try { ownedTriage?.Dispose(); } catch (Exception) { }   // stops ONLY the llama-server this runtime started
                await killPersistence.DisposeAsync().ConfigureAwait(false);
            }, time: time, models: delegates,
            typedSpeaker: typedSpeaker, speechOutput: speechOutput ?? host.VoiceOutput,
            emergencyStop: new EmergencyStop(graph.Permissions, serverStop, graph.Audit));   // EXC-08: the E-STOP writes its audit row
        // EXD-06: the Memory view reads the stored notes (redacted at write time)
        runtime.StoredNotes = new VAANI.App.Interact.MemoryNotesSource(new VAANI.Memory.MemoryService(graph.Database) { Sanitizer = VAANI.Security.SecretRedactor.Redact });
        runtime.BrainReasons = brainReasons;
        runtime.BrainBudget = brainBudget;
        runtime.SttEngines = sttEngines;
        runtime.Skills = skills;
        runtime.VaaniSettings = vaaniSettings;
        runtime.Preview = preview;
        if (skills is not null) VAANI.Diagnostics.DiagnosticsRegistry.Default.Add(new VAANI.Wiring.Skills.SkillsHealthProbe(skills, skills));
        // the person's language (conversation.language; missing / auto / unknown = Hinglish, owner decision 2026-12-13: no auto-detect)
        runtime.SetLanguageSetting(VAANI.Core.Language.VaaniLanguage.Parse(stored.Ok && stored.Value!.TryGetValue(VAANI.Core.Language.VaaniLanguage.SettingKey, out var storedLang) ? storedLang : null));
        runtimeRef = runtime;
        if (liveController is not null)
        {
            var lc = liveController; var ls = liveSession;
            if (voice is VoiceLoopChannel vlc) vlc.SetLiveActive(() => ls.IsActive);
            runtime.LiveInterceptor = (text, lang, conf) => { if (!ls.IsActive) return false; lc.OnUtterance(text, lang, conf); return true; };
        }
        // Skydive S5 (OFF by default): read the words heard so far ahead, plan only; the final sentence still runs every gate
        if (options.StreamStart && screenFirst is not null)
        {
            var stability = new VAANI.Brain.SelfBrain.PartialStability(text => { var c = runtime.PrefetchContext(); if (c is not null) screenFirst.Prefetch(text, c); }, time);
            runtime.PartialObserver = (text, _) => stability.Offer(text);
            runtime.FinalObserver = () => stability.Reset();
        }
        runtime.AlertVoice = speechOutput ?? host.VoiceOutput;   // owner 2026-12-15 (CCTV): an alert is spoken even when typed replies are not
        // owner 2026-12-15 (CCTV "when app open automatically"): the watch starts by itself when it was on at the last close (no card: his decision; the
        // kill switch still refuses it). A watch stopped by the person stays off; one ended by the app closing stays on (executor.ShuttingDown)
        if (cctv is not null)
        {
            cctv.ShuttingDown = () => executor.ShuttingDown;
            if (VAANI.Wiring.Cctv.CctvWiring.AutoStartTurn(cctv, VAANI.Core.Language.VaaniLanguage.OrDefault(runtime.LanguageSetting)) is { } autoTurn)
                _ = Task.Run(async () =>
                {
                    var lang = VAANI.Core.Language.VaaniLanguage.OrDefault(runtime.LanguageSetting);
                    try
                    {
                        if (graph.Permissions.IsKillSwitchEngaged) { await runtime.AnnounceWhenListenedAsync(VAANI.Wiring.Cctv.CctvText.AutoStartBlocked(lang), lang).ConfigureAwait(false); return; }
                        var o = await executor.ExecuteAsync(autoTurn, "cctv-autostart", CancellationToken.None).ConfigureAwait(false);
                        if (o.SpokenReply is { Length: > 0 } said) await runtime.AnnounceWhenListenedAsync(said, lang).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { VAANI.Diagnostics.VaaniLog.Warn("cctv.autostart_failed", new { error = ex.GetType().Name }); }
                });
        }
        var created = new VaaniRuntimeParts(runtime, graph, secrets, hub, triggerLog, activity) { Skills = skills, OpenRouter = openRouter, VaaniSettings = vaaniSettings };
        try { VAANI.Wiring.Diagnostics.DiagnosticsWiring.RegisterRuntimeProbes(VAANI.Diagnostics.DiagnosticsRegistry.Default, created); }   // diagnostics: audio / speech / voices / settings / audit probes
        catch (Exception) { /* a probe that cannot be registered only shortens the diagnostics zip */ }
        return created;
    }

    private static readonly System.Text.RegularExpressions.Regex ModelWords = new(@"\b(model|openrouter|open\s*router|cloud|brain|dimaag|dimag)\b|मॉडल|दिमाग",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex SettingsWords = new(@"\b(settings?|setting|page|khol\w*|open)\b|सेटिंग",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>FX 2026-12-14: the per-turn notes for the planner (ConversationContext.TurnHints, never the system text). Facts only, never an order:
    /// Vaani's last own settings change (so "pehle jaisa kar do" / a yes to "Pehle jaisa kar dun?" is the undo), and - when the sentence is about it - the
    /// settings and pages that are not in the system text (the OpenRouter model / brain switch, Vaani's own Settings pages). Null = none.</summary>
    public static string? TurnHintText(SelfSettingChange? last, string? sentence)
    {
        var lines = new List<string>();
        if (last is { } c && VAANI.Brain.Actions.SelfSettings.Find(c.Key) is { } spec)
            lines.Add($"Your last own settings change: {spec.Name} from \"{VAANI.Brain.Actions.SelfSettings.Display(spec, c.Before, VAANI.Core.Models.LanguageCode.English)}\" to \"{VAANI.Brain.Actions.SelfSettings.Display(spec, c.After, VAANI.Core.Models.LanguageCode.English)}\"; "
                + $"undoing it (\"pehle jaisa\", or yes to \"Pehle jaisa kar dun?\") = act settings_set target \"{spec.Name}\" args {{\"value\":\"previous\"}}.");
        var s = sentence ?? "";
        if (ModelWords.IsMatch(s))
            lines.Add("settings_set also takes: cloud_model (an OpenRouter model id like qwen/qwen4-35b-a3b).");
        if (SettingsWords.IsMatch(s))
            lines.Add("open_settings_page also takes Vaani's own Settings pages: " + VAANI.Brain.Actions.VaaniSettingsPages.NameList + " (microphone opens the Windows page and vaani_listen).");
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>The outside providers, in preference order: OpenRouter, Gemini, Claude, OpenAI, Custom endpoint (the person can reorder them in Brains). Each is OFF until the person adds a key and switches it on; the
    /// switched-on ones are the brain route of a Normal-privacy turn (<see cref="GatewayState.CloudOrder"/>), tried in this order with fallback to the next.</summary>
    public static IReadOnlyList<ProviderDefinition> DefaultDefinitions() => new[]
    {
        // OpenAI-compatible, https://openrouter.ai/api, key "openrouter_key" (DPAPI), model gateway.provider.openrouter.model (the person can pick and test any model)
        new ProviderDefinition(OpenRouterProviderId, "OpenRouter", BrainProviderKind.OpenAiCompatible, ProviderDefaults.OpenRouter, OpenRouterModels.DefaultModel,
            SecretNames.OpenRouterKey, new ProviderCapabilities(Streaming: false)) { OpenRouterWire = true },
        new ProviderDefinition(GeminiProviderId, "Gemini", BrainProviderKind.Gemini, ProviderDefaults.Gemini, BrainCatalog.Find(GeminiProviderId)!.DefaultModel, SecretNames.GeminiKey,
            new ProviderCapabilities(Streaming: false)),
        new ProviderDefinition(ClaudeProviderId, "Claude", BrainProviderKind.Anthropic, ProviderDefaults.Anthropic, BrainCatalog.Find(ClaudeProviderId)!.DefaultModel, SecretNames.ClaudeKey,
            new ProviderCapabilities(Streaming: false)),
        new ProviderDefinition(OpenAiProviderId, "OpenAI", BrainProviderKind.OpenAiCompatible, ProviderDefaults.OpenAi, BrainCatalog.Find(OpenAiProviderId)!.DefaultModel, SecretNames.OpenAiKey,
            new ProviderCapabilities(Streaming: false)) { MaxTokensField = "max_completion_tokens" },
        // any OpenAI-compatible server: on this PC (LM Studio / Ollama / vLLM / llama.cpp: loopback = local brain, no key) or a host (Groq, Together, Mistral, DeepSeek ...)
        new ProviderDefinition(CustomProviderId, "Custom endpoint", BrainProviderKind.OpenAiCompatible, ProviderDefaults.OpenAi, null, SecretNames.CustomKey,
            new ProviderCapabilities(Streaming: false)) { CustomBaseUrl = true },
    };

    /// <summary>Setting: minimum speech-to-text confidence for a spoken act / work / memory write (0.30..0.95, default 0.60). EXC-07.</summary>
    public const string VoiceMinConfidenceSettingKey = "voice.minConfidence";

    /// <summary>Setting: index of the capture device (a number from the microphone list); unset / unreadable = the system default.</summary>
    public const string InputDeviceSettingKey = "voice.input.device";
    /// <summary>Setting: hands-free always needs the name "Vaani" (true). Default OFF: while the app window is active the name is not needed; a window that is not active / in the tray always needs it.</summary>
    public const string WakeWordRequiredSettingKey = "voice.wakeWord.required";

    /// <summary>Setting (AV-b): lip-sync latency compensation in ms, -125..+45, default 0 (positive = mouth later). Applied to the viseme speaker.</summary>
    public const string LipSyncLatencySettingKey = "avatar.lipsync.latencyMs";

    /// <summary>What <see cref="BuildVoice"/> assembled: the channel (null = typed-only), the speech output (for typed replies), and what the runtime must dispose.</summary>
    public sealed record VoiceBuild(IVoiceChannel? Channel, IVoiceOutput? Output, IDisposable? OwnedMic, IDisposable? OwnedStt = null)
    {
        /// <summary>The speech-to-text engines behind the microphone (stt.engine: Whisper / voicemic), or null for a host-supplied engine.</summary>
        public VAANI.Wiring.Voice.SttEngineSelector? SttEngines { get; init; }
    }

    private static int EnvInt(string name, int def, int min, int max) => int.TryParse(VaaniConfigFile.Tune(name), out var v) ? Math.Clamp(v, min, max) : def;

    /// <summary>Default voice assembly. Live audio blocks come from NAudioMicFrameSource through NativeMicFramePort (device from the settings,
    /// echo calibration 120 ms); the speech output is wrapped by WindowsVoiceOutputWithVisemes so the loudness envelope reaches the avatar.
    /// Nothing is opened here: the microphone starts only on StartListening.</summary>
    public static async Task<VoiceBuild> BuildVoice(ServiceGraph graph, VaaniHostOptions host, ModelDelegates delegates,
        VAANI.Wiring.Voice.TurnHandler handler, TimeProvider time, CancellationToken ct = default)
    {
        if (host.Microphone is null && host.VoiceOutput is null) return new(null, null, null); // nothing to wrap: typed-only, reasons are listed by the runtime
        var language = new VAANI.Core.Language.LanguageUnderstandingService((req, token) =>
            delegates.For(ModelRole.Language)(new ModelRequest(req.System, req.Prompt, req.MaxTokens), token));

        // a non-blocking copy of the settings: the speech-to-text probe and the wake-word setting read it synchronously, nobody waits for the store
        var snapshot = new VAANI.Wiring.Voice.SettingsSnapshot(async token =>
        {
            var all = await graph.Settings.GetAllAsync(token).ConfigureAwait(false);
            return all.Ok ? all.Value : null;
        });
        await snapshot.RefreshAsync(ct).ConfigureAwait(false);
        string? ReadSetting(string key) => snapshot.Get(key);
        bool? WakeSetting() => VAANI.Wiring.Voice.SettingsSnapshot.ParseBool(ReadSetting(WakeWordRequiredSettingKey));

        // speech-to-text: the app's own microphone gets the Whisper engine attached (the model path is the setting stt.model.path, never downloaded)
        // stt.engine picks Whisper (default) or the voicemic sidecar per call; the selector owns both engines
        VAANI.Native.Stt.WhisperNetTranscriber? whisper = null;
        VAANI.Wiring.Voice.SttEngineSelector? selector = null;
        VAANI.Wiring.Voice.ISttAvailability? sttAvail = host.Microphone as VAANI.Wiring.Voice.ISttAvailability;
        var sttChecked = sttAvail is not null;
        if (host.Microphone is VAANI.Native.Mic.NAudioMicrophoneInput nm && !nm.HasTranscriber)
        {
            whisper = new VAANI.Native.Stt.WhisperNetTranscriber(ReadSetting, null, new[] { VAANI.Native.Stt.WhisperNetTranscriber.StandardModelDir });
            // plan 2026-12-19: the model is loaded and the GPU shaders compiled in the background now, so the first sentence is not the slow one (measured 11.7 s on a cold GPU)
            var warm = whisper; _ = Task.Run(async () => { try { await warm.WarmUpAsync().ConfigureAwait(false); VAANI.Diagnostics.VaaniLog.Info("stt.warm", new { device = VAANI.Native.Stt.WhisperNetTranscriber.Device }); } catch (Exception) { } });
            var voicemic = new VAANI.Native.Stt.VoiceMic.VoiceMicTranscriber(ReadSetting);   // nothing starts until stt.engine = voicemic is used
            selector = new VAANI.Wiring.Voice.SttEngineSelector(ReadSetting, whisper, voicemic);
            if (nm.AttachTranscriber(selector))
            {
                sttAvail = new VAANI.Wiring.Voice.SelectableSttAvailability(selector, new VAANI.Wiring.Voice.WhisperSttAvailability(whisper));
                sttChecked = true;
            }
            else { selector.Dispose(); selector = null; whisper = null; }
        }
        // owner 2026-12-15 (every document): the spoken words of audio / video FILES through the same offline Whisper model (auto language, no wake prompt)
        VAANI.Storage.DocumentText.MediaTranscriber ??= VAANI.Wiring.Documents.MediaTranscription.For(
            whisper ?? new VAANI.Native.Stt.WhisperNetTranscriber(ReadSetting, null, new[] { VAANI.Native.Stt.WhisperNetTranscriber.StandardModelDir }));

        VAANI.Wiring.Voice.NativeMicFramePort? port = null;
        string? deviceName = null;
        VAANI.Wiring.Voice.IMicFrameSource? frames = host.Microphone as VAANI.Wiring.Voice.IMicFrameSource;
        if (frames is null && host.Microphone is not null)
        {
            var device = -1;
            var all = await graph.Settings.GetAllAsync(ct).ConfigureAwait(false);
            if (all.Ok && all.Value!.TryGetValue(InputDeviceSettingKey, out var d) && int.TryParse(d, out var di) && di >= 0) device = di;
            try
            {
                var devs = new VAANI.Native.Mic.NAudioMicDeviceCatalog().List();
                deviceName = (device >= 0 ? devs.FirstOrDefault(x => x.Index == device) : devs.FirstOrDefault())?.Name;
            }
            catch (Exception) { deviceName = null; }
            VAANI.Diagnostics.VaaniLog.Info("voice.device", new { device_name = deviceName, index = device, default_flag = device < 0, remote_audio = VAANI.Wiring.Diagnostics.AudioProbe.IsRemoteAudio(deviceName) });
            try
            {
                // TEST ONLY: VAANI_TEST_MIC_DIR = a folder of wav files played into the microphone path (synthetic speech); never set in normal use
                var testMic = Environment.GetEnvironmentVariable("VAANI_TEST_MIC_DIR");
                VAANI.Native.Mic.NAudioMicFrameSource src;
                if (!string.IsNullOrWhiteSpace(testMic))
                {
                    VAANI.Diagnostics.VaaniLog.Info("voice.test_mic", new { dir_set = true });
                    src = new VAANI.Native.Mic.NAudioMicFrameSource(new VAANI.Native.Mic.FileTestMicCatalog(), _ => new VAANI.Native.Mic.FileTestCapture(testMic!));
                    device = 0;
                }
                else src = new VAANI.Native.Mic.NAudioMicFrameSource();
                port = new VAANI.Wiring.Voice.NativeMicFramePort(src, device); frames = port;
            }
            catch (Exception) { port = null; /* no live blocks: the loop says hands-free is unavailable, push-to-talk still works */ }
        }

        if ((host.VoiceOutput as VAANI.Native.Tts.WindowsVoiceOutput ?? (host.VoiceOutput as VAANI.Native.Tts.PiperVoiceOutput)?.Windows) is { } lipOut)
        {
            var allLip = await graph.Settings.GetAllAsync(ct).ConfigureAwait(false);
            if (allLip.Ok && allLip.Value!.TryGetValue(LipSyncLatencySettingKey, out var lat)
                && double.TryParse(lat, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var latMs))
                lipOut.LatencyCompensationMs = latMs;   // clamped to -125..+45
        }
        IVoiceOutput? output = host.VoiceOutput switch
        {
            VAANI.Native.Tts.WindowsVoiceOutput w => new WindowsVoiceOutputWithVisemes(w),
            VAANI.Native.Tts.PiperVoiceOutput p => new PiperVoiceOutputWithVisemes(p),
            var other => other
        };
        var silero = Environment.GetEnvironmentVariable("VAANI_VAD") == "energy" ? null : VAANI.Wiring.Voice.SileroVoiceActivity.TryCreate(VAANI.Wiring.Voice.SileroVoiceActivity.FindModel());   // plan 2026-12-19: a real speech detector; VAANI_VAD=energy keeps the loudness one
        VAANI.Diagnostics.VaaniLog.Info("voice.vad_engine", new { engine = silero is null ? "energy" : "silero" });
        var loop = new VAANI.Wiring.Voice.VoiceConversationLoop(host.Microphone, frames, silero, language, output, null, handler,
            new VAANI.Wiring.Voice.VoiceLoopOptions { WorkingAcks = VaaniConfigFile.Tune("VAANI_WORKING_ACKS") != "0", EndSilenceMs = int.TryParse(VaaniConfigFile.Tune("VAANI_END_SILENCE_MS"), out var endMs) && endMs is >= 300 and <= 5000 ? endMs : 2000, /* owner 2026-12-19: 900 ms still cut a sentence while he paused to think (env VAANI_END_SILENCE_MS 300-5000 overrides) */ /* owner 2026-12-18: 700 ms cut one sentence into 1.5 s pieces the engine could not understand */ EchoMargin = EnvInt("VAANI_ECHO_MARGIN_PCT", 130, 100, 400) / 100.0, EchoCalibrationMs = EnvInt("VAANI_ECHO_CALIBRATION_MS", 200, 0, 1500), EchoTailMs = 1200, EchoFloor = EnvInt("VAANI_ECHO_FLOOR_PCT", 4, 1, 60) / 100.0, /* owner 2026-12-19: "when the user interrupts, Vaani must stop": measured live, a spoken "pause" during her speech never even started the recorder (600 ms blind window, floor 0.20; ordinary speech frames measure 0.05-0.3 RMS so the floor must sit below that, the level learned from her own echo still raises the gate). Her own echo is still caught after the speech-to-text by the own-words guard. */ RequireWakeWord = WakeSetting() ?? false }, time);
        VAANI.Wiring.Voice.SpeechEcho.Loop = loop;
        // diagnostics: the model file name and thread count are written next to each stt.call line (the call itself is timed around the transcriber, in the loop)
        if (whisper is not null && selector is not null)
        {
            loop.SttInfo = () => selector.Info(() => (whisper.ConfiguredModelPath is { } mp ? Path.GetFileName(mp) : null, whisper.Threads));
            loop.Streaming = selector;   // live partial text + final text from voicemic while stt.engine = voicemic; inactive for Whisper
        }
        // the person's language (conversation.language; missing / auto / unknown = Hinglish): speech-to-text and replies use it from the start
        VAANI.Core.Models.LanguageCode? LanguageSetting() => VAANI.Core.Language.VaaniLanguage.Parse(ReadSetting(VAANI.Core.Language.VaaniLanguage.SettingKey));
        loop.SetLanguagePreference(LanguageSetting()!.Value);
        var channel = sttChecked
            ? new VoiceLoopChannel(loop, sttAvail, WakeSetting, deviceName, time, snapshot.RefreshInBackground, t => snapshot.RefreshAsync(t))
            : new VoiceLoopChannel(loop);
        channel.LanguageSettingReader = LanguageSetting;
        return new(channel, output, port, selector) { SttEngines = selector };
    }

    private static IReadOnlyList<UnavailableCapability> LiveProblems(GatewayHub hub)
    {
        var s = hub.State;
        var list = new List<UnavailableCapability>();
        if (s is null) list.Add(new("no_model", "no model is reachable: the model gateway is not started"));
        else if (s.LocalOrder.Count == 0) list.Add(new("no_model", "no model is reachable: no local model is set up"));
        return list;
    }

    private static VAANI.App.Work.IScreenControlBackend? CreateScreenBackend()
    {
        try { return new VAANI.Native.Screen.SendInputScreenBackend(); }
        catch (Exception) { return null; }
    }

    /// <summary>The action handlers of the runtime (public so the wiring is testable: which screen / provider handlers exist).</summary>
    public static ActionPorts BuildPorts(ServiceGraph g, IVoiceChannel? voice, IServerStop? server, VAANI.App.Work.IScreenControlBackend? screen, IActionHandler? extra = null,
        Func<GatewayState?>? gatewayState = null, VAANI.Brain.Actions.DevicePorts? devices = null, TimeProvider? time = null, IEnumerable<IActionHandler>? more = null,
        VAANI.Wiring.Preview.ICodeTaskObserver? preview = null, Action<string>? appOpened = null)
    {
        var handlers = new List<IActionHandler>
        {
            new WindowActionHandler(g.Window),
            new DocumentHandler(g.Documents),
            new SandboxHandler(g.Sandbox)
        };
        if (screen is not null)
        {
            // every screen action passes PermissionManager + NonDestructiveGuard in ScreenActionService, then the backend's own guards (password field, sensitive window, approval)
            var svc = new VAANI.App.Work.ScreenActionService(screen, g.Permissions, g.Guard);
            handlers.Add(new ScreenClickHandler(svc));
            handlers.Add(new ScreenTypeHandler(svc));
            handlers.Add(new ScreenClickNamedHandler(svc));
            handlers.Add(new ScreenHotkeyHandler(svc));
        }
        if (extra is not null) handlers.Add(extra);
        // the device entries of the action catalogue (get_time ... open_website, see DeviceActionHandlers.cs); null ports = honest "not connected"
        handlers.AddRange(DeviceActionHandlers.Create(devices, time, appOpened, g.Paths.Root));
        // the Jarvis-contract entries (settings_get / settings_set / open_settings_page / web_search), built by the factory with their stores
        if (more is not null) handlers.AddRange(more.Where(h => h is not null));
        var runners = new IWorkRunner[] { new ResearchWorkRunner(g.Research), new AgentsWorkRunner(g.Agents) { WorkRoot = Path.Combine(g.Paths.Root, "work"), Time = time, Preview = preview } };
        ISpeechControl? speech = voice is null ? null : voice as ISpeechControl ?? new VoiceSpeechControl(voice);
        IWorkRunner work = new CompositeWorkRunner(runners);
        if (gatewayState is not null) work = new EscalatingWorkRunner(work, gatewayState);   // EXA-02: needs_big_brain is honoured through the gateway
        return new ActionPorts(handlers, speech, server, work, new MemoryFacadePort(g.Memory));
    }
}

/// <summary>The speech side of the E-STOP over the voice channel.</summary>
public sealed class VoiceSpeechControl : ISpeechControl
{
    private readonly IVoiceChannel _voice;
    public VoiceSpeechControl(IVoiceChannel voice) => _voice = voice ?? throw new ArgumentNullException(nameof(voice));
    public void StopSpeech() => _voice.StopSpeech();
    public void StopLipSync() => _voice.StopSpeech(); // the channel halts the avatar mouth with the speech
    public void StopListening() => _voice.StopListening();
}
