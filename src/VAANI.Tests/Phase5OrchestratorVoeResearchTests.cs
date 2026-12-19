using VAANI.Agents;
using VAANI.Automation;
using VAANI.Core.Voe;
using VAANI.Research;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Windows;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests;

public sealed class Phase5OrchestratorVoeResearchTests : IDisposable
{
    private readonly string _tempDir;
    private readonly VaaniDatabase _db;

    public Phase5OrchestratorVoeResearchTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "vaani-p5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new VaaniDatabase(Path.Combine(_tempDir, "p5.db"));
    }

    [Fact]
    public async Task AgentOrchestrator_EnforcesGuardAcrossAllAgentsAndLogsAudit()
    {
        await _db.InitializeAsync();
        var guard = new NonDestructiveGuard();
        var pm = TestGrants.L3(new PermissionManager(guard));
        var audit = new AuditLogService(_db.ConnectionString);
        var orchestrator = new AgentOrchestrator(new AgentRegistry(), pm, audit);

        // Safe dispatch succeeds
        var ok = await orchestrator.DispatchAsync("research", "Summarize fusion materials",
            (agent, _) => Task.FromResult($"{agent.Name} completed summary."));
        Assert.Equal("Completed", ok.Status);

        // Destructive dispatch is hard-blocked even for Windows Agent
        var blocked = await orchestrator.DispatchAsync("windows", "format C: /fs:ntfs",
            (_, _) => Task.FromResult("SHOULD NEVER RUN"));
        Assert.Equal("Blocked", blocked.Status);

        var snap = await audit.GetSnapshotAsync(10);
        Assert.True(snap.ChainIntact);
        Assert.Contains(snap.Entries, e => e.Outcome == "Blocked");
    }

    [Fact]
    public async Task WindowsActionExecutor_VerifiesFileWriteWithVoeAndBlocksPathTraversalAndUntrustedApps()
    {
        await _db.InitializeAsync();
        var guard = new NonDestructiveGuard();
        var pm = TestGrants.L3(new PermissionManager(guard));
        var audit = new AuditLogService(_db.ConnectionString);
        var exec = new WindowsActionExecutor(pm, new VoeVerifier(), audit);

        var approvedDir = Path.Combine(_tempDir, "approved");
        Directory.CreateDirectory(approvedDir);

        var writeOk = await exec.WriteApprovedFileWithVoeAsync(approvedDir, "notes.md", "# VAANI Verified Note");
        Assert.True(writeOk.Succeeded);
        Assert.True(writeOk.VerifiedByVoe);

        var traversal = await exec.WriteApprovedFileWithVoeAsync(approvedDir, "..\\escaped.txt", "bad");
        Assert.False(traversal.Succeeded);

        var untrustedApp = await exec.LaunchSafeAppWithVoeAsync("cmd.exe");
        Assert.False(untrustedApp.Succeeded);
    }

    [Fact]
    public async Task WorkflowEngine_RunsApprovedStepsAndStopsOnUnconfirmedSensitiveStep()
    {
        await _db.InitializeAsync();
        var pm = TestGrants.L3(new PermissionManager(new NonDestructiveGuard()));
        var audit = new AuditLogService(_db.ConnectionString);
        var wf = new WorkflowEngine(pm, audit);

        var safeRun = await wf.ExecuteAsync("wf-safe",
        [
            new WorkflowStep("1", "Collect system metrics", "telemetry.read", false),
            new WorkflowStep("2", "Write daily summary", "file.write", false)
        ]);
        Assert.True(safeRun.Succeeded);
        Assert.True(safeRun.VerifiedByVoe);

        var sensitiveRun = await wf.ExecuteAsync("wf-sensitive",
        [
            new WorkflowStep("1", "Change network proxy", "system.network", RequiresConfirmation: true)
        ]);
        Assert.False(sensitiveRun.Succeeded);
    }

    [Fact]
    public async Task DeepResearchEngine_SeparatesFactsFromHypothesesAndVerifiesMarkdownExport()
    {
        var engine = new DeepResearchEngine(new VoeVerifier());
        var sources = new[]
        {
            new ResearchCitation("Acme Fusion Brief", "file:///local/fusion.md", "2026-12-10", "Tungsten-copper composites reduce thermal fatigue.")
        };

        var report = await engine.BuildGroundedReportAsync("Compact Fusion Materials", sources);
        Assert.Single(report.VerifiedFacts);
        Assert.NotEmpty(report.OpenHypotheses);

        var outPath = Path.Combine(_tempDir, "fusion-report.md");
        var (verified, _, _) = await engine.ExportMarkdownReportAsync(report, outPath);
        Assert.True(verified);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
