using VAANI.AI;
using VAANI.App.Composition;
using VAANI.App.Core;
using VAANI.App.Interact;
using VAANI.App.Work;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Vision;
using Xunit;

namespace VAANI.Tests.Composition.Host;

public sealed class VaaniHostTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-host-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class FakeProvider(string name) : IRuntimeProvider
    {
        public string Name => name;
        public string ProviderKind => "fake";
        public string Endpoint => "memory://" + name;
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
            => Task.FromResult(new ProviderHealthStatus(name, "fake", Endpoint, true, 1, "ok", "m"));
        public Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest request, CancellationToken ct = default)
            => Task.FromResult(new ChatCompletionResponse(false, name, "m", "", "fake provider has no model", "NO_MODEL"));
        public Task<ChatCompletionResponse> GenerateStreamAsync(ChatCompletionRequest request, Func<string, Task> onToken, CancellationToken ct = default)
            => GenerateAsync(request, ct);
    }

    private sealed class FakeSnapshot : ISystemSnapshotSource
    {
        public Task<SystemTelemetrySnapshot> CaptureAsync(CancellationToken ct) => Task.FromResult(new SystemTelemetrySnapshot(
            DateTimeOffset.UtcNow, 12.5, 8, 32, 25, false, null, 0, 0, 0,
            Array.Empty<DriveTelemetry>(), Array.Empty<ProcessTelemetry>(),
            new HardwareProfile("TEST", "Test", 8, 32, null, 0, 1, false)));
    }

    private sealed class FakeScreen : IScreenAwarenessEngine
    {
        public Task<ScreenCaptureResult> CapturePermittedAsync(ScreenCaptureScope scope, CancellationToken ct = default)
            => Task.FromResult(new ScreenCaptureResult(true, scope, "Fake", "text", DateTimeOffset.UtcNow));
    }

    private sealed class FakeWindow : INativeWindowController
    {
        public WindowStateDto GetWindowState() => new(false, false, false);
        public WindowStateDto ApplyWindowAction(string action) => new(action == "fullscreen", false, false);
    }

    private VaaniHostOptions Options(IRuntimeProvider? primary = null)
    {
        var o = new VaaniHostOptions
        {
            Paths = VaaniPaths.Under(_dir),
            PrimaryProviderOverride = primary ?? new FakeProvider("local-fake"),
            SystemSnapshotSource = new FakeSnapshot(),
            ScreenEngine = new FakeScreen(),
            WindowController = new FakeWindow(),
            Http = new HttpClient(new HttpClientHandler()) // never used: no call is made at build time
        };
        o.ExtraProviders.Add(new FakeProvider("second"));
        return o;
    }

    [Fact]
    public async Task Graph_BuildsOnTempDir_AllServicesWired_LocalFirst()
    {
        var g = await VaaniHost.BuildAsync(Options());
        Assert.StartsWith(_dir, g.Paths.DatabasePath);
        Assert.True(File.Exists(g.Paths.DatabasePath));
        Assert.Equal("local-fake", g.Providers[0].Name);
        Assert.Equal("second", g.Providers[1].Name);
        Assert.NotNull(g.Workflows); Assert.NotNull(g.Tasks); Assert.NotNull(g.Awareness); Assert.NotNull(g.Documents);
        Assert.NotNull(g.Sandbox); Assert.NotNull(g.Extensions); Assert.NotNull(g.Knowledge); Assert.NotNull(g.Research);
        Assert.NotNull(g.Agents); Assert.NotNull(g.Learning); Assert.NotNull(g.Vision); Assert.NotNull(g.Voice);
        Assert.Equal(7, WorkflowStepActions.SupportedActions.Count);

        // services actually work against the temp db / fakes
        var health = await g.ProvidersService.HealthAsync();
        Assert.True(health.IsOk); Assert.Equal("local-fake", health.Value![0].Name);
        var added = await g.Focus.AddAsync("test focus");
        Assert.True(added.IsOk);
        var win = g.Window.Apply("fullscreen");
        Assert.True(win.Ok); Assert.True(win.Value!.IsFullscreen);
        var snap = await g.SystemSnapshot.RefreshAsync();
        Assert.True(snap.Ok);
        var init = await g.Session.InitAsync();
        Assert.True(init.Ok);
        var audit = await g.SecurityAudit.GetAuditAsync();
        Assert.True(audit.Ok); Assert.False(audit.Value!.TamperDetected);
    }

    [Fact]
    public async Task Defaults_HonestWhenNothingAttached()
    {
        var o = Options(); o.WindowController = null;
        var g = await VaaniHost.BuildAsync(o);
        var w = g.Window.GetState();
        Assert.False(w.Ok); Assert.Equal(A1aErrorCode.WindowControllerFailed, w.Error!.Code);
        Assert.False(g.Voice.HasOutputEngine); Assert.False(g.Voice.HasMicrophoneEngine);
        await Assert.ThrowsAsync<VoiceEngineUnavailableException>(() => g.Voice.SpeakAsync("namaste"));
        await Assert.ThrowsAsync<VoiceEngineUnavailableException>(() => g.Voice.ListenAsync());
    }

    [Fact]
    public async Task Level3_DefaultOff_Denied()
    {
        var g = await VaaniHost.BuildAsync(Options());
        Assert.True(g.InitialLevel3.IsOff);
        var d = g.Permissions.Authorize("coding-agent", "run unit tests", PermissionTier.Level3Execute);
        Assert.False(d.Allowed); Assert.True(d.RequiresExplicitConfirmation);
        // explicit confirmation still works (nothing granted by default, but the user can confirm per action)
        Assert.True(g.Permissions.Authorize("coding-agent", "run unit tests", PermissionTier.Level3Execute, explicitUserConfirmed: true).Allowed);
    }

    [Theory]
    [InlineData("on")] [InlineData("true")] [InlineData("*")] [InlineData("ALL")]
    public async Task Level3_SettingOn_Allowed_AndPersistsAcrossRestart(string value)
    {
        var g = await VaaniHost.BuildAsync(Options());
        var set = await g.Level3.SetAsync(value);
        Assert.True(set.Ok);
        Assert.True(g.Permissions.Authorize("coding-agent", "run unit tests", PermissionTier.Level3Execute).Allowed);

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var g2 = await VaaniHost.BuildAsync(Options()); // fresh process state, same db
        Assert.True(g2.InitialLevel3.AllActors);
        Assert.True(g2.Permissions.Authorize("windows-agent", "write report", PermissionTier.Level3Execute).Allowed);
    }

    [Fact]
    public async Task Level3_PerActor_OnlyThoseActors_AndRevokeWorks()
    {
        var g = await VaaniHost.BuildAsync(Options());
        await g.Level3.SetAsync("coding-agent, windows-agent");
        Assert.True(g.Permissions.Authorize("coding-agent", "build", PermissionTier.Level3Execute).Allowed);
        Assert.True(g.Permissions.Authorize("windows-agent", "write", PermissionTier.Level3Execute).Allowed);
        Assert.False(g.Permissions.Authorize("research-agent", "build", PermissionTier.Level3Execute).Allowed);

        await g.Level3.SetAsync("off");
        Assert.False(g.Permissions.Authorize("coding-agent", "build", PermissionTier.Level3Execute).Allowed);
        Assert.False(g.Permissions.Authorize("windows-agent", "write", PermissionTier.Level3Execute).Allowed);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("off")] [InlineData("false")] [InlineData("no")]
    public void Level3_Parse_OffValues(string? v) => Assert.True(Level3PermissionSettings.Parse(v).IsOff);

    [Fact]
    public async Task Level3_KillSwitchStillWins_EvenWhenGranted_AndEvenWithConfirmation()
    {
        var g = await VaaniHost.BuildAsync(Options());
        await g.Level3.SetAsync("on");
        g.Permissions.SetKillSwitch(true);
        var d = g.Permissions.Authorize("coding-agent", "run unit tests", PermissionTier.Level3Execute, explicitUserConfirmed: true);
        Assert.False(d.Allowed); Assert.Contains("Kill-Switch", d.Reason);
        Assert.False(g.Permissions.Authorize("coding-agent", "run unit tests", PermissionTier.Level3Execute).Allowed);
        // re-applying the setting does not lift the kill switch
        await g.Level3.ApplyAsync();
        Assert.False(g.Permissions.Authorize("coding-agent", "x", PermissionTier.Level3Execute).Allowed);
        g.Permissions.SetKillSwitch(false);
        Assert.True(g.Permissions.Authorize("coding-agent", "x", PermissionTier.Level3Execute).Allowed);
    }

    [Fact]
    public async Task Level3_GrantDoesNotBypassGuard()
    {
        var g = await VaaniHost.BuildAsync(Options());
        await g.Level3.SetAsync("on");
        var d = g.Permissions.Authorize("coding-agent", "rm -rf /", PermissionTier.Level3Execute);
        Assert.False(d.Allowed);
    }

    [Fact]
    public async Task Workflow_MemoryBackup_Level3Off_Denied_NoFileWritten()
    {
        var g = await VaaniHost.BuildAsync(Options());
        var r = await g.Workflows.RunAsync(new WorkflowRunRequest("wf-memory-backup-voe"));
        Assert.False(r.Succeeded); Assert.Equal(WorkflowRunStatus.Denied, r.Status);
        Assert.False(Directory.Exists(g.Paths.BackupsDirectory) && Directory.GetFiles(g.Paths.BackupsDirectory).Length > 0);
    }

    [Fact]
    public async Task Workflow_MemoryBackup_Level3On_WritesVoeVerifiedBackup()
    {
        var g = await VaaniHost.BuildAsync(Options());
        await g.Memory.AddAsync("lang", "Hinglish me baat karo");
        await g.Level3.SetAsync("on");
        var r = await g.Workflows.RunAsync(new WorkflowRunRequest("wf-memory-backup-voe"));
        Assert.True(r.Succeeded, r.Summary); Assert.True(r.VerifiedByVoe);
        var files = Directory.GetFiles(g.Paths.BackupsDirectory, "vaani-memory-*.json");
        Assert.Single(files);
        Assert.Contains("Hinglish me baat karo", File.ReadAllText(files[0]));
    }

    [Fact]
    public async Task Workflow_HealthReport_UsesTelemetryAndAudit_AndWritesFile()
    {
        var g = await VaaniHost.BuildAsync(Options());
        await g.Level3.SetAsync("on");
        var r = await g.Workflows.RunAsync(new WorkflowRunRequest("wf-system-health-report"));
        Assert.True(r.Succeeded, r.Summary);
        var file = Directory.GetFiles(g.Paths.ReportsDirectory, "system-health-*.md").Single();
        var text = File.ReadAllText(file);
        Assert.Contains("TEST (Test)", text); Assert.Contains("Audit Chain Intact:** True", text);
    }

    [Fact]
    public async Task Workflow_KnowledgeResearch_ExportsReport_WithAndWithoutSources()
    {
        var g = await VaaniHost.BuildAsync(Options());
        await g.Level3.SetAsync("on");
        var r = await g.Workflows.RunAsync(new WorkflowRunRequest("wf-knowledge-research-brief", "kuch bhi topic"));
        Assert.True(r.Succeeded, r.Summary);
        Assert.Single(Directory.GetFiles(g.Paths.ReportsDirectory, "*.md"));
    }

    [Fact]
    public async Task Workflow_ExecuteUnknownAction_FailsHonestly()
    {
        var g = await VaaniHost.BuildAsync(Options());
        Assert.False(g.WorkflowActions.Supports("shell.run"));
        var o = await g.WorkflowActions.ExecuteAsync("shell.run", new WorkflowRunContext("r", "w", "t"), default);
        Assert.False(o.Succeeded); Assert.False(o.VerifiedByVoe);
    }

    [Fact]
    public async Task Extensions_ShareRootWithRegistry_AndSandboxRootsFromSetting()
    {
        var g = await VaaniHost.BuildAsync(Options());
        Assert.True(Directory.Exists(g.Paths.ExtensionsRoot));
        var ctx = new ConnectorCallContext("user");
        var list = await g.Extensions.ListAsync(ctx);
        Assert.Equal(WorkResultCode.Ok, list.Code);

        await g.Settings.UpdateAsync(VaaniHost.SandboxRootsSettingKey, Path.Combine(_dir, "ok-root"));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var g2 = await VaaniHost.BuildAsync(Options());
        var outside = await g2.Sandbox.RunAsync(new SandboxRunRequest(Path.Combine(Path.GetTempPath(), "elsewhere-" + Guid.NewGuid().ToString("N")), "node", "--version", true));
        Assert.False(outside.Succeeded); Assert.Equal(GuardedRefusalKind.PathTraversal, outside.Refusal);
    }

    [Fact]
    public async Task ProviderAdapters_FailedProvider_ReportsUnavailable()
    {
        var g = await VaaniHost.BuildAsync(Options());
        Assert.NotNull(g.Agents);
        var adapter = ProviderModelAdapters.ForAgentRouting(g.Providers[0]);
        Assert.Null(await adapter("route this", default)); // provider failed -> null = unavailable
        var lang = ProviderModelAdapters.ForLanguage(g.Providers[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => lang(new VAANI.Core.Language.LanguageModelRequest("s", "p", 60), default));
    }
}
