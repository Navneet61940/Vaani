// Composition root: builds the whole native service graph with plain constructor wiring.
// Wiring notes (wave-2 flags): PermissionManager Level 3 comes from the
// persisted setting "permissions.level3" (default OFF); ExtensionService and PluginAndSkillRegistryService share
// one extensions root; SandboxService allowed source roots come from the setting "sandbox.allowedSourceRoots"
// (';' separated; empty = only the default Documents root); KnowledgeService/ResearchService get the db + reports dir;
// VoiceService takes the engines from the options (null engine = honest VoiceEngineUnavailableException).
using VAANI.Agents;
using VAANI.Agents.Build;
using VAANI.AI;
using VAANI.App.Core;
using VAANI.App.Interact;
using VAANI.App.Work;
using VAANI.Automation;
using VAANI.Connectors;
using VAANI.Core.Language;
using VAANI.Core.Voe;
using VAANI.Memory;
using VAANI.Research;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Vision;
using VAANI.Voice;
using VAANI.Windows;

namespace VAANI.App.Composition;

public static class VaaniHost
{
    public const string SandboxRootsSettingKey = "sandbox.allowedSourceRoots";

    public static async Task<ServiceGraph> BuildAsync(VaaniHostOptions? options = null, CancellationToken ct = default)
    {
        options ??= new VaaniHostOptions();
        var paths = options.Paths ?? VaaniPaths.Default();
        if (!string.IsNullOrWhiteSpace(options.DatabasePathOverride))
            paths = paths with { DatabasePath = Path.GetFullPath(options.DatabasePathOverride) };

        Directory.CreateDirectory(paths.Root);
        var db = new VaaniDatabase(paths.DatabasePath);
        await db.InitializeAsync(ct).ConfigureAwait(false);

        // Security spine
        var audit = new AuditLogService(db.ConnectionString);
        var guard = new NonDestructiveGuard();
        var secondary = new SecondaryAuthService();
        var permissions = new PermissionManager(guard, secondary);
        var voe = options.Voe ?? new VoeVerifier();

        // Settings + persisted Level 3 grant (default OFF)
        var settingsRepo = new SettingsRepository(db);
        var settings = new SettingsService(settingsRepo);
        var level3 = new Level3PermissionSettings(settings, permissions);
        var l3 = await level3.ApplyAsync(ct).ConfigureAwait(false);

        // Providers: the local model server first
        var http = options.Http ?? HardenedHttp.CreateClient();
        IRuntimeProvider primary = options.PrimaryProviderOverride
            ?? new OpenAiCompatibleRuntimeProvider(http, "Local model server", "local", options.LocalModelEndpoint, defaultModel: options.LocalModelId);
        var providers = new List<IRuntimeProvider> { primary };
        providers.AddRange(options.ExtraProviders);
        var registry = new ModelRegistry();
        var router = new ModelRouterService(providers);

        // Core
        var memoryService = new MemoryService(db) { Sanitizer = VAANI.Security.SecretRedactor.Redact };
        var memory = new MemoryFacade(memoryService, audit, paths.BackupsDirectory);
        var focus = new FocusService(new FocusTaskRepository(db));
        var providersService = new ProvidersService(providers, registry);
        var snapshotSource = options.SystemSnapshotSource
            ?? new SystemWatchSnapshotSource(new SystemWatchService(new HardwareProfileDetector()));
        var systemSnapshot = new SystemSnapshotService(snapshotSource);
        var securityAudit = new SecurityAuditService(audit, voe);
        var window = new WindowService(options.WindowController ?? new UnavailableWindowController(), permissions);
        var session = new SessionService(new ConversationRepository(db), db, settings, systemSnapshot, securityAudit, window);

        // Knowledge / research
        var knowledgeLib = new KnowledgeLibraryService(db);
        await knowledgeLib.EnsureSchemaAsync(ct).ConfigureAwait(false);
        var knowledge = new KnowledgeService(knowledgeLib);
        var researchEngine = new DeepResearchEngine(voe);
        var research = new ResearchService(researchEngine, knowledge, paths.ReportsDirectory);

        // Work
        var windowsExecutor = new WindowsActionExecutor(permissions, voe, audit);
        var stepActions = new WorkflowStepActions(snapshotSource, audit, memoryService, knowledgeLib, researchEngine,
            windowsExecutor, paths.ReportsDirectory, paths.BackupsDirectory);
        var workflows = new WorkflowService(new WorkflowEngine(permissions, audit), stepActions, guard, permissions);

        var queue = new PersistentTaskQueueService(db, permissions, audit);
        await queue.EnsureSchemaAsync(ct).ConfigureAwait(false);
        var tasks = new TaskQueueService(queue, guard, permissions);

        var screenEngine = options.ScreenEngine ?? new ScreenAwarenessEngine(permissions, guard);
        var awareness = new AwarenessService(new ContinuousAwarenessService(screenEngine, permissions), permissions);

        Directory.CreateDirectory(paths.DocumentsRoot);
        var documents = new DocumentService(new ProfessionalDocumentStudioService(permissions, voe, audit), permissions, guard, paths.DocumentsRoot);

        // SEC-07: the user's dev-tool allowlist (setting devtools.allowed, read once at start) governs the sandbox runner AND the dev engine
        var toolSetting = await settings.GetAllAsync(ct).ConfigureAwait(false);
        var toolPolicy = DevToolPolicy.FromSetting(toolSetting.Ok && toolSetting.Value!.TryGetValue(DevToolPolicy.SettingKey, out var allowedTools) ? allowedTools : null);
        var devEngine = new AutonomousDevEngine(new CodingAssistantService(permissions, voe, audit), permissions, audit, null, toolPolicy);

        var sandboxRoots = await ReadSandboxRootsAsync(settings, paths, ct).ConfigureAwait(false);
        var sandbox = new SandboxService(
            new EphemeralSandboxBackend(new EphemeralSandboxTestService(permissions, guard, audit, paths.SandboxRoot,
                t => { var d = toolPolicy.Check(t); return (d.Allowed, d.Reason); })),
            permissions, guard, sandboxRoots);

        var extensionRegistry = new PluginAndSkillRegistryService(db, audit, paths.ExtensionsRoot);
        await extensionRegistry.EnsureSchemaAsync(ct).ConfigureAwait(false);
        var extensions = new ExtensionService(extensionRegistry, paths.ExtensionsRoot, permissions, guard, audit);

        // Interact
        var agentModel = options.AgentRouterModel ?? ProviderModelAdapters.ForAgentRouting(primary);
        var orchestrator = new AgentOrchestrator(new AgentRegistry(), permissions, audit, agentModel);
        var agents = new AgentsService(orchestrator, router);

        var learningEngine = new LearningEngine(db);
        await learningEngine.EnsureSchemaAsync(ct).ConfigureAwait(false);
        var learning = new LearningService(learningEngine);

        var vision = new VisionService(screenEngine, primary);

        var languageModel = options.LanguageModel ?? ProviderModelAdapters.ForLanguage(primary);
        var speaker = new SpeakerVerificationService();
        var loop = new VoiceLoopController(speaker, new LanguageUnderstandingService(languageModel));
        var identity = new VoiceIdentityStore(settingsRepo, new WindowsDpapiSecretStore(), speaker, secondary, loop);
        var identityReport = await identity.InitializeAsync(ct).ConfigureAwait(false);
        var voice = new VoiceService(loop, identity, options.VoiceOutput, options.Microphone, audit);

        return new ServiceGraph
        {
            Paths = paths, Database = db, Audit = audit, Guard = guard, SecondaryAuth = secondary,
            Permissions = permissions, Level3 = level3, Voe = voe,
            Settings = settings, Memory = memory, Focus = focus, Providers = providers, ProvidersService = providersService,
            SystemSnapshot = systemSnapshot, SecurityAudit = securityAudit, Window = window, Session = session,
            WorkflowActions = stepActions, Workflows = workflows, Tasks = tasks, Awareness = awareness,
            Documents = documents, Sandbox = sandbox, Extensions = extensions,
            Knowledge = knowledge, Research = research, Agents = agents, Learning = learning,
            Vision = vision, Voice = voice, VoiceIdentityLoad = identityReport, ToolPolicy = toolPolicy, DevEngine = devEngine,
            InitialLevel3 = l3.Ok ? l3.Value! : Level3Grant.Off
        };
    }

    private static async Task<IReadOnlyList<string>> ReadSandboxRootsAsync(SettingsService settings, VaaniPaths paths, CancellationToken ct)
    {
        var roots = new List<string> { paths.DocumentsRoot };
        var all = await settings.GetAllAsync(ct).ConfigureAwait(false);
        if (all.Ok && all.Value!.TryGetValue(SandboxRootsSettingKey, out var raw) && !string.IsNullOrWhiteSpace(raw))
        {
            foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (Path.IsPathRooted(part)) roots.Add(Path.GetFullPath(part));
        }
        return roots;
    }
}
