// Restored from src/VAANI.Tests/Stages2To6PersonalIntelligenceTests.cs (parked; WebView-era IPC removed).
// Same assertions, re-expressed against the native services in VAANI.App.{Core,Work,Interact} where one exists
// (AwarenessService, KnowledgeService, TaskQueueService, ScreenActionService) and the libraries otherwise.
// Changes vs the original (all honest, none weakens an assertion):
//  - Stage 3 loopback TCP listener replaced by an in-memory HttpMessageHandler (no sockets in tests).
//  - Stage 3 sidecar "/browse/headless" section is OBSOLETE: it needed the Python sidecar child process, which
//    does not exist in the native app. The same intent (headless fetch of a page + index) is asserted via
//    DualBrowserResearchEngine.FetchHeadlessAndIndexAsync above it. See the live-skipped test at the bottom.
//  - The big Stage 4/5 test is split into independent facts (same assertions) so one failure does not hide the rest.
using System.Net;
using System.Net.Http;
using System.Text;
using VAANI.Agents;
using VAANI.App.Interact;
using VAANI.App.Work;
using VAANI.Automation;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Memory;
using VAANI.Research;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Vision;
using VAANI.Windows;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Restored.G2;

public sealed class Stages2To6PersonalIntelligenceRestoredTests
{
    private sealed class StubScreenEngine : IScreenAwarenessEngine
    {
        public Task<ScreenCaptureResult> CapturePermittedAsync(ScreenCaptureScope scope, CancellationToken ct = default)
            => Task.FromResult(new ScreenCaptureResult(
                Permitted: true,
                Scope: scope,
                ActiveWindowTitle: "Vaani - Visual Studio Code",
                ExtractedText: "Process: Code.exe | Bounds: 1920x1080\nerror CS0103: name 'foo' does not exist in D:\\Projects\\Vaani",
                CapturedAtUtc: DateTimeOffset.UtcNow));
    }

    private sealed class FixedResolver(string ip) : IHostResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse(ip)]);
    }

    private sealed class PageHandler : HttpMessageHandler
    {
        public const string Html = "<html><head><title>Gyroid Thermal Conductivity</title></head><body><h1>TPMS Gyroid</h1><p>Triply periodic minimal surface gyroid lattices show high surface-to-volume ratio.</p></body></html>";
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Html, Encoding.UTF8, "text/html")
            });
        }
    }

    /// <summary>Temp dir + SQLite db + seeded multi-language repo; cleaned up on Dispose.</summary>
    private sealed class Env : IDisposable
    {
        public string DbPath { get; } = Path.Combine(Path.GetTempPath(), $"vaani-g2-{Guid.NewGuid():N}.db");
        public string Repo { get; } = Path.Combine(Path.GetTempPath(), $"vaani-g2-repo-{Guid.NewGuid():N}");
        public VaaniDatabase Db { get; }
        public PermissionManager Perms { get; } = new(new NonDestructiveGuard());
        public VoeVerifier Voe { get; } = new();
        public AuditLogService Audit { get; private set; } = null!;

        public Env()
        {
            Directory.CreateDirectory(Repo);
            Db = new VaaniDatabase(DbPath);
            // PermissionManager now requires the user's configured Level-3 grant (or explicit confirmation) per actor;
            // the legacy tests ran before that rule existed. These are the standing grants the owner would have set.
            foreach (var actor in new[] { "coding-agent", "research-agent" }) Perms.ConfigureLevel3Permission(actor);
        }

        public async Task InitAsync(bool seedRepo = false)
        {
            await Db.InitializeAsync();
            Audit = new AuditLogService(Db.ConnectionString);
            if (!seedRepo) return;
            await File.WriteAllTextAsync(Path.Combine(Repo, "Reactor.cs"), "using System;\npublic sealed class ArcReactorModel { }\n");
            await File.WriteAllTextAsync(Path.Combine(Repo, "gyroid.py"), "import math\ndef compute_gyroid(x, y, z):\n    return math.sin(x)\n");
            await File.WriteAllTextAsync(Path.Combine(Repo, "hud.ts"), "import { bridge } from './bridge';\nexport function renderHud() {}\n");
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(DbPath)) File.Delete(DbPath); } catch { }
            try { if (Directory.Exists(Repo)) Directory.Delete(Repo, true); } catch { }
        }
    }

    // ---------------------------------------------------------------- Stage 2 (Module B)

    [Fact]
    public void Stage2_ModuleB_ContinuousAwareness_EnforcesOptInExclusionsDiffGateAndErrorExtraction()
    {
        var perms = new PermissionManager(new NonDestructiveGuard());
        var lib = new ContinuousAwarenessService(new StubScreenEngine(), perms);
        var svc = new AwarenessService(lib, perms); // native service: opt-in / pause go through it

        // Default opted-out
        var off = lib.EvaluateSnapshot("Code.exe", "Vaani", "error CS0103: missing");
        Assert.False(off.Captured);
        Assert.False(svc.GetStatus().IsOptedIn);

        var on = svc.SetEnabled(true);
        Assert.True(on.Succeeded);

        // Excluded banking / password manager blocked
        var bank = lib.EvaluateSnapshot("chrome.exe", "HDFC NetBanking - Login", "Account balance");
        Assert.False(bank.Captured);
        Assert.True(bank.ExcludedAppBlocked);

        // Meaningful screen triggers Vision LLM + extracts IDE error & workspace
        var first = lib.EvaluateSnapshot("Code.exe", "D:\\Projects\\Vaani - VS Code", "error CS0246: type not found");
        Assert.True(first.Captured);
        Assert.True(first.MeaningfulChangeDetected);
        Assert.True(first.ShouldInvokeVisionLlm);
        Assert.Contains(first.DetectedErrors, e => e.Contains("CS0246"));
        Assert.Equal("D:\\Projects\\Vaani", first.DetectedWorkspace);

        // Identical screen with no errors skipped by diff gate (prevents Vision spam)
        var clean1 = lib.EvaluateSnapshot("Code.exe", "D:\\Projects\\Vaani - VS Code", "Build succeeded. 0 Warnings.");
        var clean2 = lib.EvaluateSnapshot("Code.exe", "D:\\Projects\\Vaani - VS Code", "Build succeeded. 0 Warnings.");
        Assert.True(clean1.ShouldInvokeVisionLlm);
        Assert.False(clean2.ShouldInvokeVisionLlm);
        Assert.Equal(1, svc.GetStatus().FramesSkippedByDiffGate);

        // Pause stops capture immediately
        var paused = svc.SetPaused(true);
        Assert.True(paused.Succeeded);
        Assert.False(svc.GetStatus().IsActivelyCapturing);
        Assert.False(lib.EvaluateSnapshot("Code.exe", "Test", "Changed text").Captured);
    }

    // ---------------------------------------------------------------- Stage 3 (Modules C, D)

    [Fact]
    public async Task Stage3_ModuleCD_PrivacySanitizer_DualBrowserResearch_AndAutoMemoryExtractor()
    {
        using var env = new Env();
        await env.InitAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        const string pageUrl = "http://research.test/gyroid";

        // 1. Privacy sanitizer strips local paths, API keys, emails & code blocks
        var raw = "Fix error in D:\\Projects\\Vaani\\vaaniadmin.txt with key test_key_secret12345678 email me@example.com ```var secret = 1;``` gyroid lattice benchmark";
        var clean = PrivacyQuerySanitizer.SanitizeForWebSearch(raw);
        Assert.DoesNotContain("D:\\Projects", clean);
        Assert.DoesNotContain("test_key_", clean);
        Assert.DoesNotContain("me@example.com", clean);
        Assert.DoesNotContain("var secret", clean);
        Assert.Contains("gyroid lattice benchmark", clean);

        // 2. Headless fetch + local SQLite indexing + cross-verification + visible browser dry-run
        var library = new KnowledgeLibraryService(env.Db);
        var knowledgeSvc = new KnowledgeService(library); // native search service over the same library
        var handler = new PageHandler();
        using var http = new HttpClient(handler);
        var dual = new DualBrowserResearchEngine(http, env.Perms, new VoeVerifier(), env.Audit, new FixedResolver("93.184.216.34")); // SEC-04: fetch resolves DNS; inject a public address (no network in tests)

        var fetched = await dual.FetchHeadlessAndIndexAsync(pageUrl, library, cts.Token);
        Assert.True(fetched.Succeeded, fetched.Detail);
        Assert.Equal("Gyroid Thermal Conductivity", fetched.Title);
        Assert.Equal(1, handler.Calls);

        var ragHits = await library.SearchAsync("Triply periodic minimal surface gyroid");
        Assert.NotEmpty(ragHits);
        var svcHits = await knowledgeSvc.SearchAsync(new KnowledgeSearchRequest("Triply periodic minimal surface gyroid"), cts.Token);
        Assert.True(svcHits.Succeeded, svcHits.ToString());
        Assert.NotEmpty(svcHits.Hits);

        var (visOk, visVoe, _) = await dual.OpenVisibleBrowserUrlAsync("https://github.com/vaani-assistant/vaani", dryRunForTest: true);
        Assert.True(visOk && visVoe);

        var bundle = DualBrowserResearchEngine.CrossVerifyClaims("Gyroid", [
            new ResearchCitation(fetched.Title, fetched.Url, "2026-12-11", "High surface-to-volume ratio."),
            new ResearchCitation("Paper B", "https://example.org/paper", "2026-12-11", "Thermal transfer performance.")
        ]);
        Assert.Equal(2, bundle.SourcedFacts.Count);
        Assert.NotEmpty(bundle.Hypotheses);

        // 3. Automatic Personal Memory Extractor persists across restart
        var mem1 = new MemoryService(env.Db);
        var extractor = new PersonalMemoryExtractor(mem1);
        var saved = await extractor.ExtractAndPersistAsync("I prefer Hinglish replies. We decided architecture using WPF and SQLite. Fixed by adding Hann windowing.");
        Assert.True(saved.Count >= 3);

        var mem2 = new MemoryService(new VaaniDatabase(env.DbPath));
        var persisted = await mem2.ListAsync();
        Assert.Contains(persisted, m => m.Key == "personal_preference" && m.Content.Contains("importance="));
        Assert.Contains(persisted, m => m.Key == "architecture_decision");
        Assert.Contains(persisted, m => m.Key == "troubleshooting_fix");
    }

    // ---------------------------------------------------------------- Stage 4 / 5 (Modules E, F)

    [Fact]
    public async Task Stage4_ModuleE_ZeroModelDevEngine_ScanClassifyDiffBuildGitAndTemplate()
    {
        using var env = new Env();
        await env.InitAsync(seedRepo: true);
        var coding = new CodingAssistantService(env.Perms, env.Voe, env.Audit);
        var dev = new AutonomousDevEngine(coding, env.Perms, env.Audit);

        // 1. Zero-model symbol/AST & dependency indexing
        var scan = dev.ScanAndIndexRepository(env.Repo);
        Assert.Equal(3, scan.FilesScanned);
        Assert.Contains(scan.Symbols, s => s.Name == "ArcReactorModel" && s.Language == "csharp");
        Assert.Contains(scan.Symbols, s => s.Name == "compute_gyroid" && s.Language == "python");
        Assert.Contains(scan.Symbols, s => s.Name == "renderHud" && s.Language == "typescript");
        Assert.NotEmpty(scan.Dependencies);

        // 2. Deterministic error classification & line diff
        var err = AutonomousDevEngine.ClassifyError("error CS0246: The type or namespace name 'Foo' could not be found");
        Assert.Equal("CSharpCompiler", err.Category);
        Assert.Equal("CS0246", err.ErrorCode);
        var diff = AutonomousDevEngine.ComputeLineDiff("line1\nold", "line1\nnew");
        Assert.Contains("- L2: old", diff);
        Assert.Contains("+ L2: new", diff);

        // 3. Real deterministic tool execution (dotnet --version) + safe Git force-push block
        var buildVer = await dev.RunBuildOrTestAsync(env.Repo, "dotnet", "--version");
        Assert.True(buildVer.Succeeded);
        var forcePush = await dev.RunSafeGitAsync(env.Repo, "push --force origin main");
        Assert.False(forcePush.Succeeded);

        // 4. Template file generation with VOE + honest zero-model disclosure
        var gen = await dev.GenerateTemplateDocumentAsync(env.Repo, "NOTES.md", "# Generated Deterministically", explicitUserApproved: true);
        Assert.True(gen.Succeeded && gen.VerifiedByVoe);
        Assert.Contains("Zero-Model Deterministic Mode", AutonomousDevEngine.GetHonestModelDisclosure(isLlmConnected: false));
    }

    [Fact]
    public async Task Stage5_ModuleF_TenStepProjectResearchWorkspace_DomainResolution()
    {
        using var env = new Env();
        await env.InitAsync(seedRepo: true);

        var knowledge = new KnowledgeLibraryService(env.Db);
        await knowledge.IndexApprovedFolderAsync(env.Repo);
        var deep = new DeepResearchEngine(env.Voe);
        var workspace = new ProjectResearchWorkspace(knowledge, deep, env.Voe);
        Assert.Equal(7, workspace.PriorityDomains.Count);

        var loopRes = await workspace.RunTenStepResearchLoopAsync(
            "arc-reactor",
            "toroidal magnetic confinement thermal load",
            env.Repo,
            [new ResearchCitation("Fusion Reference", "https://example.org/fusion", "2026-12-11", "Toroidal field scaling study.")],
            localSimulationRunner: _ => Task.FromResult((true, "Baseline magnetic field sweep completed (0 errors).")));

        Assert.Equal(10, loopRes.Steps.Count);
        Assert.True(loopRes.NotebookExportedAndVerified);
        Assert.True(File.Exists(loopRes.NotebookPath));
        var notebookText = await File.ReadAllTextAsync(loopRes.NotebookPath);
        Assert.Contains("THEORETICAL_HYPOTHESIS", notebookText);

        // (a) Partial/keyword domain resolution ("gyroid" -> "gyroid-sim", not fallback "local-inference")
        Assert.Equal("gyroid-sim", workspace.ResolveDomain("gyroid").DomainId);
        Assert.Equal("gyroid-sim", workspace.ResolveDomain("", "TPMS lattice thermal stress").DomainId);
    }

    [Fact]
    public async Task Stage5_ModuleF_ZeroLlmWebAppScaffolder_RequiresApprovalAndVerifiesFiles()
    {
        using var env = new Env();
        await env.InitAsync(seedRepo: true);
        var dev = new AutonomousDevEngine(new CodingAssistantService(env.Perms, env.Voe, env.Audit), env.Perms, env.Audit);

        // (b) Deterministic zero-LLM web app scaffolder with Level 4 approval + VOE + node --check
        var scaffoldDir = Path.Combine(env.Repo, "scaffold-shop");
        var deniedScaffold = await dev.ScaffoldWebAppAsync(scaffoldDir, "ecommerce", "Unapproved Shop", explicitUserApproved: false);
        Assert.False(deniedScaffold.Succeeded);

        var okScaffold = await dev.ScaffoldWebAppAsync(scaffoldDir, "ecommerce", "Acme Zero-LLM Shop", explicitUserApproved: true);
        Assert.True(okScaffold.Succeeded, okScaffold.Detail);
        Assert.Equal(4, okScaffold.VerifiedFiles.Count);
        Assert.True(okScaffold.JsSymbolsIndexed >= 3);
        Assert.True(okScaffold.JsSyntaxValid);
        Assert.True(File.Exists(Path.Combine(scaffoldDir, "index.html")));
    }

    [Fact]
    public async Task Stage5_ModuleF_FullStackWebSkillEngine_FrameworksDesignSystemRagAndBrowserTest()
    {
        using var env = new Env();
        await env.InitAsync(seedRepo: true);
        var dev = new AutonomousDevEngine(new CodingAssistantService(env.Perms, env.Voe, env.Audit), env.Perms, env.Audit);
        var knowledge = new KnowledgeLibraryService(env.Db);

        // (c) FullStackWebSkillEngine: Next.js, Angular, Node.js, Flutter, Mobile PWA, Attractive UI Design System + RAG seeding
        var webSkills = new FullStackWebSkillEngine(dev, env.Audit);
        var seeded = await webSkills.SeedWebEngineeringKnowledgeAsync(knowledge);
        Assert.Equal(6, seeded);
        var nextHits = await knowledge.SearchAsync("React Server Components ISR App Router");
        Assert.NotEmpty(nextHits);
        var angHits = await knowledge.SearchAsync("Angular Signals RxJS BehaviorSubject");
        Assert.NotEmpty(angHits);
        var flutterHits = await knowledge.SearchAsync("Flutter Material 3 Riverpod Isolates");
        Assert.NotEmpty(flutterHits);

        var ds = webSkills.GenerateDesignSystem("glass-cyber");
        Assert.Contains("--accent-1", ds.CssVariablesBlock);

        var nextRes = await webSkills.ScaffoldFrameworkProjectAsync(Path.Combine(env.Repo, "next-app"), "nextjs", "VaaniNext", "neo-saas", explicitUserApproved: true);
        var angRes = await webSkills.ScaffoldFrameworkProjectAsync(Path.Combine(env.Repo, "ang-app"), "angular", "VaaniAng", "glass-cyber", explicitUserApproved: true);
        var nodeRes = await webSkills.ScaffoldFrameworkProjectAsync(Path.Combine(env.Repo, "node-api"), "nodejs", "VaaniApi", "glass-cyber", explicitUserApproved: true);
        var flutterDir = Path.Combine(env.Repo, "flutter-app");
        var flutterRes = await webSkills.ScaffoldFrameworkProjectAsync(flutterDir, "flutter", "VaaniMobile", "glass-cyber", explicitUserApproved: true);
        var pwaDir = Path.Combine(env.Repo, "mobile-pwa");
        var pwaRes = await webSkills.ScaffoldFrameworkProjectAsync(pwaDir, "mobile-pwa", "VaaniPwa", "neo-saas", explicitUserApproved: true);

        Assert.True(nextRes.Succeeded && nextRes.SymbolsIndexed >= 2);
        Assert.True(angRes.Succeeded && angRes.SymbolsIndexed >= 3);
        Assert.True(nodeRes.Succeeded && nodeRes.RuntimeSyntaxChecked);
        Assert.True(flutterRes.Succeeded && flutterRes.SymbolsIndexed >= 3);
        Assert.True(pwaRes.Succeeded && pwaRes.RuntimeSyntaxChecked);

        // (d) Headless self-build & HTTP/DOM/Asset/JS test on Flutter preview + Mobile PWA
        var flutterBrowserTest = await webSkills.BuildAndTestInBrowserAsync(flutterDir, openInUserBrowser: false);
        Assert.True(flutterBrowserTest.Succeeded, flutterBrowserTest.Detail);
        Assert.True(flutterBrowserTest.HtmlDomValid && flutterBrowserTest.JsSyntaxValid && flutterBrowserTest.AssetsVerifiedCount >= 3);

        var pwaBrowserTest = await webSkills.BuildAndTestInBrowserAsync(pwaDir, openInUserBrowser: false);
        Assert.True(pwaBrowserTest.Succeeded, pwaBrowserTest.Detail);
        Assert.True(pwaBrowserTest.AssetsVerifiedCount >= 4); // index.html, manifest.json, styles.css, app.js
    }

    [Fact]
    public async Task Stage5_ModuleF_MultiTenantAgentMesh_DesignerHoldBarrierPeerMessagingAndTenantIsolation()
    {
        using var env = new Env();
        await env.InitAsync();

        var mesh = new MultiTenantAgentMesh(env.Perms, env.Audit);
        var tenantA = mesh.CreateOrGetTenant("tenant-alpha");
        var tenantB = mesh.CreateOrGetTenant("tenant-beta");
        DateTimeOffset designerDoneAt = default;
        DateTimeOffset frontendStartedAt = default;

        mesh.SpawnAgent(tenantA, "designer", "UI Designer", "Design tokens for Alpha", async (ctx, _) =>
        {
            await Task.Delay(60);
            ctx.PublishArtifact("design-tokens", "alpha-tokens-v1");
            ctx.SendMessage("frontend", "handoff", "Alpha tokens published");
            designerDoneAt = DateTimeOffset.UtcNow;
            return "Alpha design ready";
        });
        mesh.SpawnAgent(tenantA, "frontend", "Frontend Dev", "Build Alpha UI", async (ctx, token) =>
        {
            frontendStartedAt = DateTimeOffset.UtcNow;
            var art = await ctx.WaitForArtifactAsync("design-tokens", token);
            Assert.Equal("alpha-tokens-v1", art.Content);
            ctx.PublishArtifact("ui-build", "alpha-ui");
            return "Alpha UI built";
        }, dependsOnAgentIds: ["designer"], requiredArtifacts: ["design-tokens"]);

        mesh.SpawnAgent(tenantB, "designer", "UI Designer", "Design tokens for Beta", (ctx, _) =>
        {
            ctx.PublishArtifact("design-tokens", "beta-secret-tokens");
            return Task.FromResult("Beta design ready");
        });

        var repA = await mesh.RunTenantTeamAsync(tenantA, "Build Alpha");
        var repB = await mesh.RunTenantTeamAsync(tenantB, "Build Beta");
        Assert.True(repA.Succeeded && repB.Succeeded);
        Assert.True(frontendStartedAt >= designerDoneAt);
        Assert.True(repA.Agents.First(a => a.AgentId == "frontend").HeldForDependencies);
        Assert.DoesNotContain(repA.Transcript, m => m.TenantId == tenantB);
        Assert.Equal("alpha-tokens-v1", repA.Artifacts["design-tokens"].Content);
        Assert.Equal("beta-secret-tokens", repB.Artifacts["design-tokens"].Content);
    }

    [Fact]
    public async Task Stage5_ModuleF_GuardedScreenControl_OnScreenReviewerAndVisualNotes()
    {
        using var env = new Env();
        await env.InitAsync();

        // (f) Guarded Screen Control + On-Screen Work Reviewer (Right vs Wrong) + Visual Notes & SVG/Mermaid Diagram
        var screenCtrl = new GuardedScreenController(env.Perms, new NonDestructiveGuard(), env.Audit);
        var blockedOff = await screenCtrl.ClickAtAsync(100, 100, explicitUserApproved: true, dryRun: true, simulatedActiveWindowTitle: "VS Code");
        Assert.False(blockedOff.Succeeded);

        screenCtrl.SetScreenControlEnabled(true);
        var blockedBank = await screenCtrl.ClickAtAsync(100, 100, explicitUserApproved: true, dryRun: true, simulatedActiveWindowTitle: "HDFC NetBanking");
        Assert.False(blockedBank.Succeeded);
        var blockedDestructiveType = await screenCtrl.TypeTextAsync("format C: /fs:ntfs", explicitUserApproved: true, dryRun: true, simulatedActiveWindowTitle: "Terminal");
        Assert.False(blockedDestructiveType.Succeeded);
        var okClick = await screenCtrl.ClickAtAsync(240, 320, explicitUserApproved: true, dryRun: true, simulatedActiveWindowTitle: "VS Code");
        var okType = await screenCtrl.TypeTextAsync("Hello VAANI", explicitUserApproved: true, dryRun: true, simulatedActiveWindowTitle: "VS Code");
        Assert.True(okClick.Succeeded && okType.Succeeded);

        var tutor = new OnScreenTutorAndDiagramService(env.Voe, env.Audit);
        var review = tutor.ReviewOnScreenWork("OrderService.cs", "error CS0103: missing var\nvar sql = \"SELECT * FROM u WHERE id=\" + userId;\nasync Task Run() { try {} catch {} }");
        Assert.Equal("NEEDS_FIXES", review.OverallStatus);
        Assert.True(review.WrongCount >= 2 && review.RightCount >= 1);

        var notesRes = await tutor.CreateNotesAndVisualDiagramAsync("Microservices Event Bus", Path.Combine(env.Repo, "tutor-notes"));
        Assert.True(notesRes.Succeeded && notesRes.NotesVerifiedByVoe && notesRes.DiagramVerifiedByVoe);
        Assert.True(File.Exists(notesRes.MarkdownNotesPath) && File.Exists(notesRes.VisualDiagramHtmlPath));
    }

    // Negative test for the Level-3 rule the restored tests now depend on (no standing grant, no confirmation -> refused).
    [Fact]
    public async Task Stage4_Negative_NoLevel3GrantMeansBuildAndVisibleBrowserAreRefused()
    {
        using var env = new Env();
        await env.InitAsync(seedRepo: true);
        var bare = new PermissionManager(new NonDestructiveGuard()); // no grants
        var dev = new AutonomousDevEngine(new CodingAssistantService(bare, env.Voe, env.Audit), bare, env.Audit);
        var r = await dev.RunBuildOrTestAsync(env.Repo, "dotnet", "--version");
        Assert.False(r.Succeeded);
        using var http = new HttpClient(new PageHandler());
        var dual = new DualBrowserResearchEngine(http, bare, env.Voe, env.Audit);
        var (ok, _, _) = await dual.OpenVisibleBrowserUrlAsync("https://github.com/vaani-assistant/vaani", dryRunForTest: true);
        Assert.False(ok);
    }

    // ---------------------------------------------------------------- Stage 6 (Modules G, H)

    [Fact]
    public async Task Stage6_ModuleGH_ProactiveCooldownModes_AndPersistentTaskQueueCheckpointRecovery()
    {
        using var env = new Env();
        await env.InitAsync();

        // 1. Module G: Proactive Intelligence 3 modes + cooldown throttling
        var proactive = new ProactiveIntelligenceService { CooldownSeconds = 120 };
        var t0 = DateTimeOffset.UtcNow;

        proactive.Mode = ProactiveOperatingMode.Silent;
        Assert.Empty(proactive.EvaluateSignals(["error CS0103: x"], nowUtc: t0));

        proactive.Mode = ProactiveOperatingMode.Assistive;
        var assist = proactive.EvaluateSignals(["error CS0103: x"], nowUtc: t0);
        Assert.Single(assist);
        Assert.False(assist[0].ShouldSpeakAlert);

        // Cooldown suppresses duplicate alert within 120s
        Assert.Empty(proactive.EvaluateSignals(["error CS0103: x"], nowUtc: t0.AddSeconds(30)));

        // Proactive mode speaks alert after cooldown expires
        proactive.Mode = ProactiveOperatingMode.Proactive;
        var spoken = proactive.EvaluateSignals(["error CS0103: x"], nowUtc: t0.AddSeconds(125));
        Assert.Single(spoken);
        Assert.True(spoken[0].ShouldSpeakAlert);

        // 2. Module H: SQLite Persistent Task Queue with checkpoint + crash/restart recovery
        var queue1 = new PersistentTaskQueueService(env.Db, env.Perms, env.Audit);
        var task = await queue1.EnqueueAsync("Long Gyroid Mesh Sweep", "simulation", maxRetries: 2);

        // Simulate first attempt saving checkpoint at 50% then crashing
        var failedAttempt = await queue1.ExecuteTaskAsync(task.Id, async (_, saveCheckpoint, _) =>
        {
            await saveCheckpoint(50, """{"completedSlices":5,"totalSlices":10}""");
            throw new InvalidOperationException("Simulated process crash mid-job");
        });
        Assert.Equal("Pending", failedAttempt!.Status); // Retry policy returns to Pending
        Assert.Equal(50, failedAttempt.ProgressPercent);
        Assert.Contains("completedSlices", failedAttempt.CheckpointJson);

        // Simulate app restart with fresh queue instance + recovery + resume from checkpoint
        var queue2 = new PersistentTaskQueueService(new VaaniDatabase(env.DbPath), env.Perms, env.Audit);
        await queue2.RecoverInterruptedTasksAsync();

        int resumedFromProgress = 0;
        var completed = await queue2.ExecuteTaskAsync(task.Id, async (rec, saveCheckpoint, _) =>
        {
            resumedFromProgress = rec.ProgressPercent;
            await saveCheckpoint(100, """{"completedSlices":10,"totalSlices":10}""");
        });
        Assert.Equal(50, resumedFromProgress);
        Assert.Equal("Completed", completed!.Status);
        Assert.Equal(100, completed.ProgressPercent);

        // Native service view of the same queue (restart-surviving state is visible through TaskQueueService.ListAsync)
        var native = new TaskQueueService(queue2, new NonDestructiveGuard(), env.Perms);
        var listed = await native.ListAsync();
        Assert.Contains(listed.Tasks, t => t.Id == task.Id && t.Status == "Completed");
    }

    // ---------------------------------------------------------------- Live intent (needs the real Python sidecar)

    [Fact(Skip = "LIVE: original Stage 3 section 4 started the Python sidecar child process (127.0.0.1:18797, /browse/headless). "
               + "The native app has no sidecar/Python process. Intent (headless fetch of a loopback page) is covered by the fake-handler test "
               + "Stage3_ModuleCD_... above; a real-network fetch needs network access.")]
    [Trait("Category", "Live")]
    public void Stage3_Live_SidecarBrowseHeadless_LoopbackPage() { }
}
