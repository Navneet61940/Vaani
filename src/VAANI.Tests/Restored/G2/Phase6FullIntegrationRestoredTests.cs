// Restored from src/VAANI.Tests/Phase6FullIntegrationTests.cs (parked: IpcDispatcher / INativeWindowController / WindowStateDto removed).
// Re-expressed against VAANI.App.Core.{SettingsService,MemoryFacade}, VAANI.App.Work.WorkflowService,
// VAANI.App.Interact.{KnowledgeService,AgentsService} and the libraries (MemoryService, WindowsActionExecutor,
// CodingAssistantService, WorkflowEngine, ModelRouterService). No JSON event stream.
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using VAANI.Agents;
using VAANI.AI;
using VAANI.App.Core;
using VAANI.App.Interact;
using VAANI.App.Work;
using VAANI.Automation;
using VAANI.Connectors;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Memory;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Windows;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Restored.G2;

public sealed class Phase6FullIntegrationRestoredTests
{
    // ---- test host adapter: the production IWorkflowStepActions does not exist yet (WAVE2_FLAGS, A2).
    // This is the legacy ExecuteTemplateWorkflowAsync step switch (IpcDispatcher.cs 1873-1976), real services only. ----
    private sealed class NativeStepActions : IWorkflowStepActions
    {
        private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
        {
            "system.snapshot", "audit.verify", "windows.writeHealthReport", "memory.export"
        };

        private readonly SystemWatchService _watch;
        private readonly AuditLogService _audit;
        private readonly MemoryService _memory;
        private readonly WindowsActionExecutor _win;
        private readonly string _reportsDir;
        private readonly string _backupsDir;

        public NativeStepActions(SystemWatchService watch, AuditLogService audit, MemoryService memory,
            WindowsActionExecutor win, string reportsDir, string backupsDir)
        {
            _watch = watch; _audit = audit; _memory = memory; _win = win;
            _reportsDir = reportsDir; _backupsDir = backupsDir;
        }

        public bool Supports(string actionType) => Known.Contains(actionType);

        public async Task<WorkflowStepOutcome> ExecuteAsync(string actionType, WorkflowRunContext context, CancellationToken ct)
        {
            switch (actionType)
            {
                case "system.snapshot":
                    {
                        var snap = await _watch.CaptureSnapshotAsync(ct);
                        context.State["telemetry"] = snap;
                        return new WorkflowStepOutcome(true, true, $"CPU {snap.CpuUsagePercent:F1}%, RAM {snap.RamUsedGb:F1}/{snap.RamTotalGb:F1} GB");
                    }
                case "audit.verify":
                    {
                        var a = await _audit.GetSnapshotAsync(25, ct);
                        context.State["chainIntact"] = a.ChainIntact;
                        return new WorkflowStepOutcome(a.ChainIntact, a.ChainIntact,
                            a.ChainIntact ? $"SHA-256 chain intact ({a.Entries.Count} recent entries)." : "Audit hash chain mismatch!");
                    }
                case "windows.writeHealthReport":
                    {
                        var snap = context.State.TryGetValue("telemetry", out var t) && t is SystemTelemetrySnapshot s
                            ? s : await _watch.CaptureSnapshotAsync(ct);
                        var md = $"# VAANI System Health Report (VOE)\n- **Generated UTC:** {DateTime.UtcNow:O}\n" +
                                 $"- **Hardware Profile:** {snap.HardwareProfile.ProfileCode} ({snap.HardwareProfile.TierLabel})\n" +
                                 $"- **CPU Usage:** {snap.CpuUsagePercent:F1}%\n- **RAM:** {snap.RamUsedGb:F1} / {snap.RamTotalGb:F1} GB\n";
                        var res = await _win.WriteApprovedFileWithVoeAsync(_reportsDir, $"system-health-{DateTime.UtcNow:yyyyMMddHHmmssfff}.md", md, ct);
                        return new WorkflowStepOutcome(res.Succeeded, res.VerifiedByVoe, res.Evidence);
                    }
                case "memory.export":
                    {
                        var json = await _memory.ExportJsonAsync(ct);
                        var res = await _win.WriteApprovedFileWithVoeAsync(_backupsDir, $"vaani-memory-{DateTime.UtcNow:yyyyMMddHHmmssfff}.json", json, ct);
                        return new WorkflowStepOutcome(res.Succeeded, res.VerifiedByVoe, res.Evidence);
                    }
                default:
                    return new WorkflowStepOutcome(false, false, $"Unsupported action '{actionType}'.");
            }
        }
    }

    private sealed class ScriptedProvider : IRuntimeProvider
    {
        private readonly bool _reachable;
        private readonly string _reply;
        public ScriptedProvider(string name, bool reachable, string reply) { Name = name; _reachable = reachable; _reply = reply; }
        public string Name { get; }
        public string ProviderKind => "scripted";
        public string Endpoint => "scripted://" + Name;
        public int GenerateCalls;
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
            => Task.FromResult(new ProviderHealthStatus(Name, ProviderKind, Endpoint, _reachable, 1, _reachable ? "ok" : "down"));
        public Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest request, CancellationToken ct = default)
        {
            Interlocked.Increment(ref GenerateCalls);
            return Task.FromResult(new ChatCompletionResponse(true, Name, "scripted-model", _reply, null));
        }
        public async Task<ChatCompletionResponse> GenerateStreamAsync(ChatCompletionRequest request, Func<string, Task> onToken, CancellationToken ct = default)
        {
            var r = await GenerateAsync(request, ct);
            await onToken(r.Content);
            return r;
        }
    }

    // ---- 1. MemoryService export / import ----

    [Fact]
    public async Task MemoryService_ExportAndImport_PreservesProvenanceAndDeduplicates()
    {
        var db1Path = Path.Combine(Path.GetTempPath(), $"vaani-mem1-{Guid.NewGuid():N}.db");
        var db2Path = Path.Combine(Path.GetTempPath(), $"vaani-mem2-{Guid.NewGuid():N}.db");
        try
        {
            var db1 = new VaaniDatabase(db1Path);
            await db1.InitializeAsync();
            var mem1 = new MemoryService(db1);
            await mem1.AddAsync("language", "Hinglish", "user_preference", MemorySource.UserExplicit);
            await mem1.AddAsync("hobby", "Robotics", "learned_fact", MemorySource.AiInferred);

            var json = await mem1.ExportJsonAsync();

            var db2 = new VaaniDatabase(db2Path);
            await db2.InitializeAsync();
            var mem2 = new MemoryService(db2);

            var firstImport = await mem2.ImportJsonAsync(json);
            var secondImport = await mem2.ImportJsonAsync(json);

            Assert.Equal(2, firstImport);
            Assert.Equal(0, secondImport);

            var items = await mem2.ListAsync();
            Assert.Contains(items, i => i.Key == "language" && i.Source == "user_explicit");
            Assert.Contains(items, i => i.Key == "hobby" && i.Source == "ai_inferred");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(db1Path)) File.Delete(db1Path); } catch { }
            try { if (File.Exists(db2Path)) File.Delete(db2Path); } catch { }
        }
    }

    [Fact]
    public async Task MemoryFacade_ImportAsync_PreservesProvenanceAndDeduplicates_Native()
    {
        // Same intent through the native A1b facade (typed outcome instead of memory.imported event).
        var db1Path = Path.Combine(Path.GetTempPath(), $"vaani-memf1-{Guid.NewGuid():N}.db");
        var db2Path = Path.Combine(Path.GetTempPath(), $"vaani-memf2-{Guid.NewGuid():N}.db");
        try
        {
            var db1 = new VaaniDatabase(db1Path);
            await db1.InitializeAsync();
            var mem1 = new MemoryService(db1);
            await mem1.AddAsync("language", "Hinglish", "user_preference", MemorySource.UserExplicit);
            await mem1.AddAsync("hobby", "Robotics", "learned_fact", MemorySource.AiInferred);
            var json = await mem1.ExportJsonAsync();

            var db2 = new VaaniDatabase(db2Path);
            await db2.InitializeAsync();
            var facade = new MemoryFacade(new MemoryService(db2));

            var first = await facade.ImportAsync(json);
            var second = await facade.ImportAsync(json);
            Assert.True(first.IsOk);
            Assert.Equal(2, first.Value!.Imported);
            Assert.True(second.IsOk);
            Assert.Equal(0, second.Value!.Imported);

            var items = await facade.ListAsync();
            Assert.Contains(items, i => i.Key == "language" && i.Source == "user_explicit");
            Assert.Contains(items, i => i.Key == "hobby" && i.Source == "ai_inferred");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(db1Path)) File.Delete(db1Path); } catch { }
            try { if (File.Exists(db2Path)) File.Delete(db2Path); } catch { }
        }
    }

    // ---- 2. IpcDispatcher test -> native services (settings, workflows, memory export, unsafe app, kill switch, audit chain) ----

    [Fact]
    public async Task NativeServices_ExecuteWorkflowsExportMemorySyncSettingsAndBlockUnsafeApp()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vaani-p6-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "p6.db");
        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();

            var settings = new SettingsService(new SettingsRepository(db));
            var mem = new MemoryService(db);
            var memFacade = new MemoryFacade(mem, backupsDirectory: Path.Combine(dir, "backups-facade"));
            var guard = new NonDestructiveGuard();
            var perms = new PermissionManager(guard);
            perms.ConfigureLevel3Permission("*"); // user-configured Level 3 permission (precondition; legacy tests ran before this gate existed)
            var audit = new AuditLogService(db.ConnectionString);
            var voe = new VoeVerifier();
            var watch = new SystemWatchService(new HardwareProfileDetector());
            var engine = new WorkflowEngine(perms, audit);
            var winActions = new WindowsActionExecutor(perms, voe, audit);
            var actions = new NativeStepActions(watch, audit, mem, winActions, Path.Combine(dir, "reports"), Path.Combine(dir, "backups-wf"));
            var workflows = new WorkflowService(engine, actions, guard, perms);

            // 1. Settings update returns the saved settings (legacy: settings.updated)
            var upd = await settings.UpdateAsync("preferred_language", "hinglish");
            Assert.True(upd.Ok);
            Assert.Equal("hinglish", upd.Value!["preferred_language"]);

            // 2. Workflow list returns built-in templates
            Assert.True(workflows.ListTemplates().Templates.Count >= 4);

            // 3. Workflow run executes System Health Report with VOE
            var wf = await workflows.RunAsync(new WorkflowRunRequest("wf-system-health-report"));
            Assert.True(wf.Succeeded, wf.Summary);
            Assert.True(wf.VerifiedByVoe);

            // 4. Memory export verifies backup file
            await mem.AddAsync("style", "Concise", "user_preference", MemorySource.UserExplicit);
            var exp = await memFacade.ExportAsync();
            Assert.True(exp.IsOk, exp.Message);
            Assert.True(exp.Value!.Verified);
            Assert.False(string.IsNullOrWhiteSpace(exp.Value.FilePath));
            Assert.True(File.Exists(exp.Value.FilePath));

            // 5. Unsafe app launch is blocked by allowlist
            var win = await winActions.LaunchSafeAppWithVoeAsync("cmd.exe");
            Assert.False(win.Succeeded);

            // 6. Kill-switch blocks workflow execution
            perms.SetKillSwitch(true);
            var blocked = await workflows.RunAsync(new WorkflowRunRequest("wf-memory-backup-voe"));
            Assert.False(blocked.Succeeded);
            Assert.Equal(WorkflowRunStatus.Denied, blocked.Status);

            // 7. SHA-256 audit chain remains intact after all operations
            var auditSnap = await audit.GetSnapshotAsync(50);
            Assert.True(auditSnap.ChainIntact);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task Workflow_MemoryBackup_RunsAndVerifiesWhenKillSwitchIsOff()
    {
        // Positive twin of step 6 so the kill-switch denial above is proven to be caused by the switch.
        var dir = Path.Combine(Path.GetTempPath(), $"vaani-p6b-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var db = new VaaniDatabase(Path.Combine(dir, "p6b.db"));
            await db.InitializeAsync();
            var mem = new MemoryService(db);
            await mem.AddAsync("style", "Concise", "user_preference", MemorySource.UserExplicit);
            var guard = new NonDestructiveGuard();
            var perms = new PermissionManager(guard);
            perms.ConfigureLevel3Permission("*"); // user-configured Level 3 permission (precondition; legacy tests ran before this gate existed)
            var audit = new AuditLogService(db.ConnectionString);
            var win = new WindowsActionExecutor(perms, new VoeVerifier(), audit);
            var actions = new NativeStepActions(new SystemWatchService(new HardwareProfileDetector()), audit, mem, win,
                Path.Combine(dir, "reports"), Path.Combine(dir, "backups"));
            var workflows = new WorkflowService(new WorkflowEngine(perms, audit), actions, guard, perms);

            var r = await workflows.RunAsync(new WorkflowRunRequest("wf-memory-backup-voe"));
            Assert.True(r.Succeeded, r.Summary);
            Assert.True(r.VerifiedByVoe);
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(dir, "backups"), "*.json"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    // ---- 3. memory edit, PDF RAG, coding assistant backup, multi-agent plan, workflow retry ----

    [Fact]
    public async Task MemoryEdit_PdfRag_CodingAssistantBackup_MultiAgentPlan_AndWorkflowRetry_AllPass()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"vaani-p9-{Guid.NewGuid():N}.db");
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaani-p9-dir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();

            // 1. Memory Edit preserves provenance (native facade)
            var memory = new MemoryFacade(new MemoryService(db), backupsDirectory: Path.Combine(tempDir, "bk"));
            var added = await memory.AddAsync("editor", "VS Code", "user_preference", MemorySource.UserExplicit);
            Assert.True(added.IsOk);
            var edited = await memory.EditAsync(added.Value!.Id, "editor", "Visual Studio 2022", "user_preference");
            Assert.True(edited.IsOk);
            Assert.NotNull(edited.Value);
            Assert.Equal("Visual Studio 2022", edited.Value!.Content);
            Assert.Equal("user_explicit", edited.Value.Source);

            // 2. PDF Local RAG extraction & cited search (native KnowledgeService)
            var ragDir = Path.Combine(tempDir, "rag");
            Directory.CreateDirectory(ragDir);
            var pdfPath = Path.Combine(ragDir, "sample.pdf");
            var minimalPdf = "%PDF-1.4\n1 0 obj <<>> endobj\nstream\nBT (VAANI Holographic Companion Architecture) Tj ET\nendstream\n%%EOF";
            await File.WriteAllTextAsync(pdfPath, minimalPdf);
            var rag = new KnowledgeService(new KnowledgeLibraryService(db));
            var idx = await rag.IndexAsync(new KnowledgeIndexRequest(ragDir));
            Assert.True(idx.Succeeded, idx.ErrorMessage);
            Assert.Equal(1, idx.FilesIndexed);
            var search = await rag.SearchAsync(new KnowledgeSearchRequest("Holographic Companion"));
            Assert.True(search.Succeeded);
            Assert.NotEmpty(search.Hits);
            Assert.Contains("sample.pdf", search.Hits[0].FilePath);

            // 3. CodingAssistantService requires Level 4 approval, creates backup, and verifies via VOE
            var guard = new NonDestructiveGuard();
            var perms = new PermissionManager(guard);
            perms.ConfigureLevel3Permission("*"); // user-configured Level 3 permission (precondition; legacy tests ran before this gate existed)
            var audit = new AuditLogService(db.ConnectionString);
            var coding = new CodingAssistantService(perms, new VoeVerifier(), audit);

            var targetFile = Path.Combine(tempDir, "Demo.cs");
            await File.WriteAllTextAsync(targetFile, "// original content");

            var unapproved = await coding.ApplyApprovedEditWithBackupAsync(tempDir, "Demo.cs", "// new content", explicitUserApproved: false);
            Assert.False(unapproved.Succeeded);

            var approved = await coding.ApplyApprovedEditWithBackupAsync(tempDir, "Demo.cs", "// updated content verified", explicitUserApproved: true);
            Assert.True(approved.Succeeded);
            Assert.True(approved.VerifiedByVoe);
            Assert.False(string.IsNullOrWhiteSpace(approved.BackupPath));
            Assert.True(File.Exists(approved.BackupPath));

            // 4. Multi-Agent decomposition across specialists + Security (native AgentsService over a scripted provider)
            var router = new ModelRouterService([new ScriptedProvider("scripted-local", true, "specialist completed the sub-task")]);
            var agents = new AgentsService(new AgentOrchestrator(new AgentRegistry(), perms, audit), router);
            var plan = await agents.OrchestrateAsync(new AgentOrchestrateRequest("Review code and research local RAG"));
            Assert.True(plan.Succeeded, plan.Error);
            Assert.True(plan.Plan!.Succeeded);
            Assert.True(plan.Plan.Steps.Count >= 3);

            // 5. Workflow retry recovers from transient failure and records execution logs
            var wf = new WorkflowEngine(perms, audit);
            int attempts = 0;
            var wfRes = await wf.ExecuteAsync(
                "wf-retry-test",
                [new WorkflowStep("1", "Transient Step", "test.retry", false)],
                (_, _) =>
                {
                    attempts++;
                    return Task.FromResult(attempts == 1
                        ? (false, false, "Transient glitch")
                        : (true, true, "Recovered on retry"));
                });
            Assert.True(wfRes.Succeeded);
            Assert.Equal(2, attempts);
            Assert.Contains(wf.GetExecutionLogs(), l => l.Outcome == "Retrying");
            Assert.Contains(wf.GetExecutionLogs(), l => l.Outcome == "Succeeded");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }

    // ---- 4. model router failover ----

    [Fact]
    public async Task ModelRouterService_FailsOverToSecondaryProvider_WhenPrimaryIsDown_Scripted()
    {
        var primary = new ScriptedProvider("Primary (down)", false, "must never be used");
        var secondary = new ScriptedProvider("LM Studio", true, "Secondary local provider failover succeeded.");
        var router = new ModelRouterService([primary, secondary]);

        var health = await router.CheckAllHealthAsync();
        Assert.False(health[0].IsReachable);
        Assert.True(health[1].IsReachable);

        var streamed = new List<string>();
        var result = await router.RouteChatStreamAsync(
            new ChatCompletionRequest("Hello failover test", "Be concise", "en"),
            tok => { streamed.Add(tok); return Task.CompletedTask; });

        Assert.True(result.Succeeded);
        Assert.Equal("LM Studio", result.ProviderName);
        Assert.Contains("Secondary local provider failover succeeded.", result.Content);
        Assert.Equal(0, primary.GenerateCalls);
    }

    [Fact]
    public async Task ModelRouterService_WhenNoProviderIsReachable_FailsHonestly()
    {
        var router = new ModelRouterService([new ScriptedProvider("a", false, "x"), new ScriptedProvider("b", false, "y")]);
        var r = await router.RouteChatStreamAsync(new ChatCompletionRequest("hi", "s", "en"), _ => Task.CompletedTask);
        Assert.False(r.Succeeded);
        Assert.Equal("None", r.ProviderName);
        Assert.False(string.IsNullOrWhiteSpace(r.ErrorMessage));
    }

    /// <summary>
    /// Original test kept as is: real HTTP providers (HostingConnector + OpenAiCompatibleRuntimeProvider) against an
    /// in-process loopback listener (127.0.0.1 only; nothing leaves the machine).
    /// </summary>
    [Fact]
    public async Task ModelRouterService_AutomaticallyFailsOverToSecondaryOpenAiCompatibleProviderWhenPrimaryIsDown()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var client = await tcp.AcceptTcpClientAsync(cts.Token);
                    using var stream = client.GetStream();
                    var buf = new byte[4096];
                    var read = await stream.ReadAsync(buf, cts.Token);
                    var reqText = Encoding.UTF8.GetString(buf, 0, read);
                    var isModels = reqText.Contains("/v1/models", StringComparison.OrdinalIgnoreCase);
                    var body = isModels
                        ? """{"data":[{"id":"secondary-local-model"}]}"""
                        : """{"choices":[{"message":{"content":"Secondary local provider failover succeeded."}}]}""";
                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
                    var headerBytes = Encoding.ASCII.GetBytes(header);
                    await stream.WriteAsync(headerBytes, cts.Token);
                    await stream.WriteAsync(bodyBytes, cts.Token);
                }
                catch
                {
                    break;
                }
            }
        }, cts.Token);

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            // Primary points to closed port 18799; Secondary points to live loopback OpenAI-compatible server
            var primaryOffline = new OpenAiCompatibleRuntimeProvider(http, "Offline local server", "Local OpenAI-Compat", "http://127.0.0.1:18799", "/v1/models", "offline-model");
            var secondaryLive = new OpenAiCompatibleRuntimeProvider(http, "LM Studio", "Local OpenAI-Compat", $"http://127.0.0.1:{port}", "/v1/models", "secondary-local-model");
            var router = new ModelRouterService([primaryOffline, secondaryLive]);

            var health = await router.CheckAllHealthAsync(cts.Token);
            Assert.False(health[0].IsReachable);
            Assert.True(health[1].IsReachable);

            var streamed = new List<string>();
            var result = await router.RouteChatStreamAsync(
                new ChatCompletionRequest("Hello failover test", "Be concise", "en"),
                tok => { streamed.Add(tok); return Task.CompletedTask; },
                cts.Token);

            Assert.True(result.Succeeded);
            Assert.Equal("LM Studio", result.ProviderName);
            Assert.Contains("Secondary local provider failover succeeded.", result.Content);
        }
        finally
        {
            cts.Cancel();
            tcp.Stop();
            try { await serverTask; } catch { }
        }
    }
}
