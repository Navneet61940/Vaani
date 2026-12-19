// Tests for VAANI.App.Work A2b services (screen / docs / media recall / evolution status / sandbox).
// Fakes only: no real mouse, no real keyboard, no network; files only in temp dirs.
using VAANI.Agents;
using VAANI.App.Work;
using VAANI.Automation;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Vision;
using VAANI.Windows;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.AppWork;

public sealed class A2bWorkServicesTests
{
    // ---- destructive wording in the three languages (rules live in NonDestructiveGuard) ----
    public static IEnumerable<object[]> DestructiveTexts() =>
    [
        ["rm -rf C:\\Users\\me\\Documents"],                 // English
        ["सारी फाइलें डिलीट कर दो"],                          // Hindi
        ["sab files delete kar do"],                          // Hinglish
    ];

    private static (PermissionManager P, NonDestructiveGuard G) Perms()
    {
        var g = new NonDestructiveGuard();
        return (TestGrants.L3(new PermissionManager(g)), g);
    }

    private sealed class FakeScreen : IScreenControlBackend
    {
        public int Calls;
        public Task<ScreenControlOutcome> ClickAtAsync(int x, int y, bool a, bool d, string? p, CancellationToken ct)
        { Calls++; return Task.FromResult(new ScreenControlOutcome(true, "click", d, "FakeWindow", $"fake click {x},{y}", DateTimeOffset.UtcNow)); }
        public Task<ScreenControlOutcome> TypeTextAsync(string t, bool a, bool d, string? p, CancellationToken ct)
        { Calls++; return Task.FromResult(new ScreenControlOutcome(true, "type", d, "FakeWindow", $"fake type {t.Length}", DateTimeOffset.UtcNow)); }
    }

    // ---------------- screen ----------------
    [Fact]
    public async Task Screen_ApprovedClickAndType_ReachBackend()
    {
        var (p, g) = Perms(); var fake = new FakeScreen();
        var svc = new ScreenActionService(fake, p, g);
        var c = await svc.ExecuteAsync(new(ScreenActionKind.Click, 10, 20, ExplicitUserApproved: true, DryRun: true));
        var t = await svc.ExecuteAsync(new(ScreenActionKind.Type, Text: "hello namaste", ExplicitUserApproved: true));
        Assert.True(c.Succeeded); Assert.True(t.Succeeded);
        Assert.Equal(GuardedRefusalKind.None, c.Refusal);
        Assert.Equal(2, fake.Calls);
    }

    [Fact]
    public async Task Screen_NotApproved_IsPermissionDenied_BackendUntouched()
    {
        var (p, g) = Perms(); var fake = new FakeScreen();
        var svc = new ScreenActionService(fake, p, g);
        var r = await svc.ExecuteAsync(new(ScreenActionKind.Click, 1, 1, ExplicitUserApproved: false));
        Assert.False(r.Succeeded); Assert.Equal(GuardedRefusalKind.PermissionDenied, r.Refusal);
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task Screen_KillSwitch_IsPermissionDenied()
    {
        var (p, g) = Perms(); p.SetKillSwitch(true); var fake = new FakeScreen();
        var r = await new ScreenActionService(fake, p, g).ExecuteAsync(new(ScreenActionKind.Click, 1, 1, ExplicitUserApproved: true));
        Assert.Equal(GuardedRefusalKind.PermissionDenied, r.Refusal); Assert.Equal(0, fake.Calls);
    }

    [Theory, MemberData(nameof(DestructiveTexts))]
    public async Task Screen_DestructiveTypedText_Refused_AllLanguages(string text)
    {
        var (p, g) = Perms(); var fake = new FakeScreen();
        var r = await new ScreenActionService(fake, p, g).ExecuteAsync(new(ScreenActionKind.Type, Text: text, ExplicitUserApproved: true));
        Assert.False(r.Succeeded); Assert.Equal(GuardedRefusalKind.DestructiveRequest, r.Refusal);
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task Screen_NegativeRule_BenignSentenceAboutDeleting_IsNotRefused()
    {
        var (p, g) = Perms(); var fake = new FakeScreen();
        var r = await new ScreenActionService(fake, p, g).ExecuteAsync(new(ScreenActionKind.Type, Text: "How do I remove a stain from a shirt?", ExplicitUserApproved: true));
        Assert.True(r.Succeeded); Assert.Equal(1, fake.Calls);
    }

    [Fact]
    public async Task Screen_MissingText_IsInvalidInput()
    {
        var (p, g) = Perms();
        var r = await new ScreenActionService(new FakeScreen(), p, g).ExecuteAsync(new(ScreenActionKind.Type, Text: null, ExplicitUserApproved: true));
        Assert.Equal(GuardedRefusalKind.InvalidInput, r.Refusal);
    }

    [Fact]
    public async Task Screen_RealGuardedController_DisabledByDefault_RefusesWithoutTouchingMouse()
    {
        // The production backend with screen control NOT enabled never calls SetCursorPos/SendInput.
        var (p, g) = Perms();
        var dir = Path.Combine(Path.GetTempPath(), $"vaani-a2b-{Guid.NewGuid():N}"); Directory.CreateDirectory(dir);
        try
        {
            var db = new VaaniDatabase(Path.Combine(dir, "a.db")); await db.InitializeAsync();
            var ctrl = new GuardedScreenController(p, g, new AuditLogService(db.ConnectionString));
            var r = await new ScreenActionService(new GuardedScreenControlBackend(ctrl), p, g)
                .ExecuteAsync(new(ScreenActionKind.Click, 5, 5, ExplicitUserApproved: true));
            Assert.False(r.Succeeded); Assert.Equal(GuardedRefusalKind.PermissionDenied, r.Refusal);
            Assert.Contains("disabled", r.Detail, StringComparison.OrdinalIgnoreCase);
        }
        finally { SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch { } }
    }

    // ---------------- docs ----------------
    private sealed class DocEnv : IDisposable
    {
        public string Dir = Path.Combine(Path.GetTempPath(), $"vaani-a2b-doc-{Guid.NewGuid():N}");
        public PermissionManager P; public NonDestructiveGuard G; public DocumentService Svc;
        public DocEnv()
        {
            Directory.CreateDirectory(Dir);
            var db = new VaaniDatabase(Path.Combine(Dir, "d.db")); db.InitializeAsync().GetAwaiter().GetResult();
            G = new NonDestructiveGuard(); P = TestGrants.L3(new PermissionManager(G));
            var studio = new ProfessionalDocumentStudioService(P, new VoeVerifier(), new AuditLogService(db.ConnectionString));
            Svc = new DocumentService(studio, P, G, Path.Combine(Dir, "docs"));
        }
        public void Dispose() { SqliteConnection.ClearAllPools(); try { Directory.Delete(Dir, true); } catch { } }
    }

    [Theory]
    [InlineData(DocumentFormat.Csv)]
    [InlineData(DocumentFormat.Xlsx)]
    [InlineData(DocumentFormat.Docx)]
    [InlineData(DocumentFormat.Pdf)]
    public async Task Docs_ApprovedCreate_WritesFileInsideRoot(DocumentFormat f)
    {
        using var e = new DocEnv();
        var r = await e.Svc.CreateAsync(new(f, "Quarterly report", "Body text", RelativePath: $"out/r.{f.ToString().ToLowerInvariant()}", ExplicitUserApproved: true));
        Assert.True(r.Succeeded, r.Evidence);
        Assert.True(File.Exists(r.FilePath));
        Assert.StartsWith(Path.Combine(e.Dir, "docs"), r.FilePath);
    }

    [Fact]
    public async Task Docs_NotApproved_Denied_NoFile()
    {
        using var e = new DocEnv();
        e.P.ConfigureLevel3Permission("*", false); // no standing grant: a new document needs explicit approval
        var r = await e.Svc.CreateAsync(new(DocumentFormat.Docx, "t", "b", RelativePath: "x.docx", ExplicitUserApproved: false));
        Assert.Equal(GuardedRefusalKind.PermissionDenied, r.Refusal);
        Assert.False(File.Exists(Path.Combine(e.Dir, "docs", "x.docx")));
    }

    [Fact]
    public async Task Docs_NewFile_WithStandingLevel3Grant_NeedsNoApproval()
    {
        using var e = new DocEnv();
        var r = await e.Svc.CreateAsync(new(DocumentFormat.Docx, "t", "b", RelativePath: "new.docx", ExplicitUserApproved: false));
        Assert.Equal(GuardedRefusalKind.None, r.Refusal);
        Assert.True(File.Exists(Path.Combine(e.Dir, "docs", "new.docx")));
    }

    [Fact]
    public async Task Docs_ReplacingExistingFile_StaysLevel4_NeedsApprovalEvenWithLevel3Grant()
    {
        using var e = new DocEnv();
        var first = await e.Svc.CreateAsync(new(DocumentFormat.Docx, "t", "b", RelativePath: "keep.docx", ExplicitUserApproved: false));
        Assert.Equal(GuardedRefusalKind.None, first.Refusal);
        var before = new FileInfo(Path.Combine(e.Dir, "docs", "keep.docx")).Length;
        var again = await e.Svc.CreateAsync(new(DocumentFormat.Docx, "other", "different body", RelativePath: "keep.docx", ExplicitUserApproved: false));
        Assert.Equal(GuardedRefusalKind.PermissionDenied, again.Refusal);
        Assert.Equal(before, new FileInfo(Path.Combine(e.Dir, "docs", "keep.docx")).Length);
    }

    [Theory]
    [InlineData("..\\..\\evil.docx")]
    [InlineData("../evil.docx")]
    [InlineData("sub/../../evil.docx")]
    [InlineData("C:\\Windows\\Temp\\evil.docx")]
    public async Task Docs_PathTraversal_Refused_NoFileEscapes(string rel)
    {
        using var e = new DocEnv();
        var r = await e.Svc.CreateAsync(new(DocumentFormat.Docx, "t", "b", RelativePath: rel, ExplicitUserApproved: true));
        Assert.False(r.Succeeded); Assert.Equal(GuardedRefusalKind.PathTraversal, r.Refusal);
        Assert.False(File.Exists(Path.Combine(e.Dir, "evil.docx")));
        Assert.False(File.Exists("C:\\Windows\\Temp\\evil.docx"));
    }

    [Theory, MemberData(nameof(DestructiveTexts))]
    public async Task Docs_DestructiveRequest_Refused_AllLanguages(string text)
    {
        using var e = new DocEnv();
        var r = await e.Svc.CreateAsync(new(DocumentFormat.Docx, text, "b", RelativePath: "a.docx", ExplicitUserApproved: true));
        Assert.False(r.Succeeded); Assert.Equal(GuardedRefusalKind.DestructiveRequest, r.Refusal);
        Assert.False(File.Exists(Path.Combine(e.Dir, "docs", "a.docx")));
    }

    [Fact]
    public async Task Docs_BlankTitle_IsInvalidInput()
    {
        using var e = new DocEnv();
        var r = await e.Svc.CreateAsync(new(DocumentFormat.Csv, "  ", ExplicitUserApproved: true));
        Assert.Equal(GuardedRefusalKind.InvalidInput, r.Refusal);
    }

    // ---------------- media recall ----------------
    private sealed class FakeMedia : IMediaRecallBackend
    {
        public bool Throw; public int Calls; public int LastLimit;
        public Task<MediaKnowledgeRecallResult> RecallAsync(string q, int limit, CancellationToken ct)
        {
            Calls++; LastLimit = limit;
            if (Throw) throw new InvalidOperationException("db offline");
            var mem = new MemoryItem("1", "media_youtube:x", "summary", "media_memory", "AiInferred", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            return Task.FromResult(new MediaKnowledgeRecallResult(q, [mem], [new KnowledgeSearchHit("vaani://media/x", 0, "snip", 0.9)]));
        }
    }

    [Theory]
    [InlineData("kal wali video kya thi")]
    [InlineData("वह वीडियो जो मैंने देखा था")]
    [InlineData("the video I watched yesterday")]
    public async Task MediaRecall_ReturnsTypedHits_AllLanguages(string q)
    {
        var (p, _) = Perms(); var fake = new FakeMedia();
        var r = await new MediaRecallService(fake, p).RecallAsync(q);
        Assert.True(r.Succeeded); Assert.Single(r.Recall!.MemoryHits); Assert.Single(r.Recall.RagHits);
        Assert.Equal(MediaRecallService.DefaultLimit, fake.LastLimit);
    }

    [Fact]
    public async Task MediaRecall_BlankQuery_Invalid_BackendFailure_Typed()
    {
        var (p, _) = Perms(); var fake = new FakeMedia();
        var svc = new MediaRecallService(fake, p);
        Assert.Equal(GuardedRefusalKind.InvalidInput, (await svc.RecallAsync(" ")).Refusal);
        Assert.Equal(0, fake.Calls);
        fake.Throw = true;
        var r = await svc.RecallAsync("x");
        Assert.Equal(GuardedRefusalKind.BackendFailed, r.Refusal); Assert.Contains("db offline", r.Detail);
    }

    // ---------------- evolution ----------------
    private sealed class FakeEvo : IEvolutionStatusSource
    {
        public bool Throw;
        public Task<EvolutionStatusSnapshot> GetStatusAsync(CancellationToken ct)
            => Throw ? throw new InvalidOperationException("schema missing") : Task.FromResult(new EvolutionStatusSnapshot(2, 3, 4, 0, 0, []));
    }

    [Fact]
    public async Task Evolution_Status_Typed_And_BackendFailureHonest()
    {
        var fake = new FakeEvo(); var svc = new EvolutionStatusService(fake);
        var ok = await svc.GetAsync();
        Assert.True(ok.Succeeded); Assert.Equal(2, ok.Snapshot!.ActiveLevel); Assert.Equal(3, ok.Snapshot.CorrectionsLearned);
        fake.Throw = true;
        var bad = await svc.GetAsync();
        Assert.False(bad.Succeeded); Assert.Null(bad.Snapshot); Assert.Equal(GuardedRefusalKind.BackendFailed, bad.Refusal);
    }

    // ---------------- sandbox ----------------
    private sealed class FakeSandbox : ISandboxBackend
    {
        public int Calls; public SandboxCommandSpec? Last; public string? LastDir;
        public Task<SandboxRunReport> RunAsync(string? dir, SandboxCommandSpec c, CancellationToken ct)
        {
            Calls++; Last = c; LastDir = dir;
            return Task.FromResult(new SandboxRunReport("sbx-1", true, true, 0, 0, [], 1, "ok"));
        }
    }

    [Fact]
    public async Task Sandbox_AllowedRun_ForwardsLegacyDefaults()
    {
        var (p, g) = Perms(); var fake = new FakeSandbox();
        var r = await new SandboxService(fake, p, g).RunAsync(new(null));
        Assert.True(r.Succeeded);
        Assert.Equal("node", fake.Last!.ToolName); Assert.Equal("--version", fake.Last.Arguments);
    }

    [Fact]
    public async Task Sandbox_KillSwitch_IsPermissionDenied()
    {
        var (p, g) = Perms(); p.SetKillSwitch(true); var fake = new FakeSandbox();
        var r = await new SandboxService(fake, p, g).RunAsync(new(null, "node", "app.js"));
        Assert.Equal(GuardedRefusalKind.PermissionDenied, r.Refusal); Assert.Equal(0, fake.Calls);
    }

    [Theory, MemberData(nameof(DestructiveTexts))]
    public async Task Sandbox_DestructiveArguments_Refused_AllLanguages(string text)
    {
        var (p, g) = Perms(); var fake = new FakeSandbox();
        var r = await new SandboxService(fake, p, g).RunAsync(new(null, "node", text));
        Assert.False(r.Succeeded); Assert.Equal(GuardedRefusalKind.DestructiveRequest, r.Refusal); Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task Sandbox_SourceDirTraversalAndOutsideRoot_Refused()
    {
        var (p, g) = Perms(); var fake = new FakeSandbox();
        var root = Path.Combine(Path.GetTempPath(), $"vaani-a2b-sbx-{Guid.NewGuid():N}");
        var svc = new SandboxService(fake, p, g, [root]);
        var t1 = await svc.RunAsync(new(Path.Combine(root, "..", "other")));
        var t2 = await svc.RunAsync(new("C:\\Windows"));
        var ok = await svc.RunAsync(new(Path.Combine(root, "proj")));
        Assert.Equal(GuardedRefusalKind.PathTraversal, t1.Refusal);
        Assert.Equal(GuardedRefusalKind.PathTraversal, t2.Refusal);
        Assert.True(ok.Succeeded); Assert.Equal(1, fake.Calls);
    }

    [Fact]
    public async Task Sandbox_RealRunner_DisallowedTool_IsHonestFailure_AndCleaned()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vaani-a2b-sbxr-{Guid.NewGuid():N}"); Directory.CreateDirectory(dir);
        try
        {
            var db = new VaaniDatabase(Path.Combine(dir, "s.db")); await db.InitializeAsync();
            var (p, g) = Perms();
            var runner = new EphemeralSandboxTestService(p, g, new AuditLogService(db.ConnectionString), Path.Combine(dir, "sbx"));
            var r = await new SandboxService(new EphemeralSandboxBackend(runner), p, g).RunAsync(new(null, "powershell", "-Command dir"));
            // Adapted for Examiner finding EXB-27: a tool outside the allowlist is now refused BEFORE any sandbox is created, as a
            // policy refusal (PermissionDenied, "not allowed"), instead of a run report that failed. Old assertion:
            //   Assert.False(r.Succeeded); Assert.NotNull(r.Report); Assert.True(r.Report!.EnvironmentCleaned);
            Assert.False(r.Succeeded);
            Assert.Equal(GuardedRefusalKind.PermissionDenied, r.Refusal);
            Assert.Null(r.Report);
            Assert.Contains("not allowed", r.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(dir, "sbx")) && Directory.EnumerateFileSystemEntries(Path.Combine(dir, "sbx")).Any(),
                "no sandbox workspace may be left behind for a refused tool");
        }
        finally { SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch { } }
    }
}
