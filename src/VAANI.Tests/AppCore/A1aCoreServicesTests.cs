using VAANI.App.Core;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.AppCore;

public sealed class A1aCoreServicesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-a1a-" + Guid.NewGuid().ToString("N"));
    private readonly VaaniDatabase _db;
    private readonly PermissionManager _perm = new(new NonDestructiveGuard());

    public A1aCoreServicesTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new VaaniDatabase(Path.Combine(_dir, "a1a.db"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class FakeWindow : INativeWindowController
    {
        public bool Full, Top; public bool Throw; public List<string> Calls = new();
        public WindowStateDto GetWindowState() => new(Full, Top, false);
        public WindowStateDto ApplyWindowAction(string action)
        {
            if (Throw) throw new InvalidOperationException("dispatcher gone");
            Calls.Add(action);
            if (action == "fullscreen") Full = !Full;
            if (action == "alwaysOnTop") Top = !Top;
            return GetWindowState();
        }
    }

    private sealed class FakeSource : ISystemSnapshotSource
    {
        public SystemTelemetrySnapshot? Snap; public Exception? Fail;
        public Task<SystemTelemetrySnapshot> CaptureAsync(CancellationToken ct)
        {
            if (Fail is not null) throw Fail;
            return Task.FromResult(Snap!);
        }
    }

    private static SystemTelemetrySnapshot Snap(double cpu = 12.5, double ram = 40, double vram = 0) => new(
        DateTimeOffset.UtcNow, cpu, 6, 16, ram, false, null, 0, 0, vram,
        new[] { new DriveTelemetry("C:\\", 100, 500) }, new[] { new ProcessTelemetry(1, "x", 10) },
        new HardwareProfile("P", "T", 8, 16, null, 0, 1, false));

    // ---- Window ----
    [Fact]
    public void Window_AppliesKnownActionAndOverlaysKillSwitch()
    {
        var w = new FakeWindow();
        var svc = new WindowService(w, _perm);
        _perm.SetKillSwitch(true);
        var r = svc.Apply("fullscreen");
        Assert.True(r.Ok);
        Assert.True(r.Value!.IsFullscreen);
        Assert.True(r.Value.KillSwitchEngaged);
        _perm.SetKillSwitch(false);
        Assert.False(svc.GetState().Value!.KillSwitchEngaged);
    }

    [Theory]
    [InlineData(null, A1aErrorCode.InvalidArgument)]
    [InlineData("", A1aErrorCode.InvalidArgument)]
    [InlineData("   ", A1aErrorCode.InvalidArgument)]
    [InlineData("format-disk", A1aErrorCode.UnknownWindowAction)]
    [InlineData("FULLSCREEN", A1aErrorCode.UnknownWindowAction)]
    public void Window_RejectsBadActionsWithoutCallingController(string? action, A1aErrorCode code)
    {
        var w = new FakeWindow();
        var r = new WindowService(w, _perm).Apply(action);
        Assert.False(r.Ok);
        Assert.Equal(code, r.Error!.Code);
        Assert.Empty(w.Calls);
    }

    [Fact]
    public void Window_ControllerExceptionBecomesTypedError()
    {
        var svc = new WindowService(new FakeWindow { Throw = true }, _perm);
        var r = svc.Apply("normal");
        Assert.False(r.Ok);
        Assert.Equal(A1aErrorCode.WindowControllerFailed, r.Error!.Code);
    }

    // ---- Settings ----
    [Fact]
    public async Task Settings_SaveTrimsKeyAndReturnsAll()
    {
        await _db.InitializeAsync();
        var svc = new SettingsService(new SettingsRepository(_db));
        var r = await svc.UpdateAsync("  preferred_language ", "hinglish");
        Assert.True(r.Ok);
        Assert.Equal("hinglish", r.Value!["preferred_language"]);
        var r2 = await svc.UpdateAsync("empty_val", null);
        Assert.Equal("", r2.Value!["empty_val"]);
        var r3 = await svc.UpdateAsync("lang_hi", "हिन्दी");
        Assert.Equal("हिन्दी", r3.Value!["lang_hi"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("bad\nkey")]
    public async Task Settings_RejectsInvalidKeys(string? key)
    {
        await _db.InitializeAsync();
        var r = await new SettingsService(new SettingsRepository(_db)).UpdateAsync(key, "v");
        Assert.False(r.Ok);
        Assert.Equal(A1aErrorCode.InvalidArgument, r.Error!.Code);
    }

    [Fact]
    public async Task Settings_RejectsOversizedKeyAndValue()
    {
        await _db.InitializeAsync();
        var svc = new SettingsService(new SettingsRepository(_db));
        Assert.Equal(A1aErrorCode.InvalidArgument, (await svc.UpdateAsync(new string('k', 201), "v")).Error!.Code);
        Assert.Equal(A1aErrorCode.InvalidArgument, (await svc.UpdateAsync("k", new string('v', 65537))).Error!.Code);
    }

    [Fact]
    public async Task Settings_CorruptedDatabaseGivesStorageFailed()
    {
        await File.WriteAllBytesAsync(_db.DatabasePath, new byte[4096].Select(_ => (byte)0x41).ToArray());
        var svc = new SettingsService(new SettingsRepository(_db));
        var r = await svc.UpdateAsync("a", "b");
        Assert.False(r.Ok);
        Assert.Equal(A1aErrorCode.StorageFailed, r.Error!.Code);
        Assert.Equal(A1aErrorCode.StorageFailed, (await svc.GetAllAsync()).Error!.Code);
    }

    [Fact]
    public async Task Settings_CancelledIsTyped()
    {
        await _db.InitializeAsync();
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var r = await new SettingsService(new SettingsRepository(_db)).UpdateAsync("a", "b", cts.Token);
        Assert.Equal(A1aErrorCode.Cancelled, r.Error!.Code);
    }

    // ---- System snapshot ----
    [Fact]
    public async Task System_ReturnsSnapshotFromSource()
    {
        var r = await new SystemSnapshotService(new FakeSource { Snap = Snap() }).RefreshAsync();
        Assert.True(r.Ok);
        Assert.Equal(12.5, r.Value!.CpuUsagePercent);
    }

    [Fact]
    public async Task System_SourceFailureIsTyped()
    {
        var r = await new SystemSnapshotService(new FakeSource { Fail = new InvalidOperationException("nvidia-smi missing") }).RefreshAsync();
        Assert.Equal(A1aErrorCode.SourceFailed, r.Error!.Code);
    }

    [Theory]
    [InlineData(-1.0, 40.0, 0.0)]
    [InlineData(101.0, 40.0, 0.0)]
    [InlineData(5.0, double.NaN, 0.0)]
    [InlineData(5.0, 40.0, 250.0)]
    public async Task System_RejectsImpossibleReadings(double cpu, double ram, double vram)
    {
        var r = await new SystemSnapshotService(new FakeSource { Snap = Snap(cpu, ram, vram) }).RefreshAsync();
        Assert.Equal(A1aErrorCode.DataInvalid, r.Error!.Code);
    }

    [Fact]
    public async Task System_NullSnapshotIsDataInvalidAndCancelIsTyped()
    {
        Assert.Equal(A1aErrorCode.DataInvalid, (await new SystemSnapshotService(new FakeSource { Snap = null }).RefreshAsync()).Error!.Code);
        var r = await new SystemSnapshotService(new FakeSource { Fail = new OperationCanceledException() }).RefreshAsync();
        Assert.Equal(A1aErrorCode.Cancelled, r.Error!.Code);
    }

    // ---- Security audit ----
    [Fact]
    public async Task Audit_DefaultLimitAndIntactChain()
    {
        await _db.InitializeAsync();
        var log = new AuditLogService(_db.ConnectionString);
        for (var i = 0; i < 30; i++) await log.RecordAsync("user", "a" + i, PermissionTier.Level1Read, "Allowed", "d");
        var svc = new SecurityAuditService(log);
        var r = await svc.GetAuditAsync();
        Assert.True(r.Ok);
        Assert.Equal(25, r.Value!.Snapshot.Entries.Count);
        Assert.Equal(30, r.Value.Snapshot.TotalEntries);
        Assert.False(r.Value.TamperDetected);
        Assert.Equal(3, (await svc.GetAuditAsync(3)).Value!.Snapshot.Entries.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1001)]
    public async Task Audit_RejectsBadLimit(int limit)
    {
        await _db.InitializeAsync();
        var r = await new SecurityAuditService(new AuditLogService(_db.ConnectionString)).GetAuditAsync(limit);
        Assert.Equal(A1aErrorCode.InvalidArgument, r.Error!.Code);
    }

    [Fact]
    public async Task Audit_TamperingIsFlaggedButEntriesStillReturned()
    {
        await _db.InitializeAsync();
        var log = new AuditLogService(_db.ConnectionString);
        await log.RecordAsync("system", "startup", PermissionTier.Level1Read, "Allowed", "boot");
        await using (var conn = new SqliteConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE audit_logs SET detail = 'TAMPERED' WHERE id = 1;";
            await cmd.ExecuteNonQueryAsync();
        }
        var r = await new SecurityAuditService(log).GetAuditAsync();
        Assert.True(r.Ok);
        Assert.True(r.Value!.TamperDetected);
        Assert.Single(r.Value.Snapshot.Entries);
    }

    [Fact]
    public async Task Audit_CorruptedStoreGivesStorageFailed()
    {
        await File.WriteAllBytesAsync(_db.DatabasePath, new byte[4096].Select(_ => (byte)0x42).ToArray());
        var r = await new SecurityAuditService(new AuditLogService(_db.ConnectionString)).GetAuditAsync();
        Assert.Equal(A1aErrorCode.StorageFailed, r.Error!.Code);
    }

    [Fact]
    public async Task Audit_VoeVerifiesStoreFileAndRejectsMissingOrUnconfigured()
    {
        await _db.InitializeAsync();
        var log = new AuditLogService(_db.ConnectionString);
        var withVoe = new SecurityAuditService(log, new VoeVerifier());
        var tmp = Path.Combine(_dir, "store.txt");
        await File.WriteAllTextAsync(tmp, "audit");
        Assert.True((await withVoe.VerifyAuditStoreAsync(tmp)).Ok);
        Assert.Equal(A1aErrorCode.DataInvalid, (await withVoe.VerifyAuditStoreAsync(Path.Combine(_dir, "nope.db"))).Error!.Code);
        Assert.Equal(A1aErrorCode.InvalidArgument, (await withVoe.VerifyAuditStoreAsync("")).Error!.Code);
        Assert.Equal(A1aErrorCode.InvalidArgument, (await new SecurityAuditService(log).VerifyAuditStoreAsync(tmp)).Error!.Code);
    }

    // ---- Session ----
    private SessionService NewSession(ISystemSnapshotSource src, FakeWindow? w = null)
    {
        var log = new AuditLogService(_db.ConnectionString);
        return new SessionService(new ConversationRepository(_db), _db,
            new SettingsService(new SettingsRepository(_db)),
            new SystemSnapshotService(src), new SecurityAuditService(log),
            new WindowService(w ?? new FakeWindow(), _perm));
    }

    [Fact]
    public async Task Session_InitHydratesCoreSectionsAndTracksConversation()
    {
        await _db.InitializeAsync();
        await new SettingsRepository(_db).SetAsync("theme", "dark");
        var s = NewSession(new FakeSource { Snap = Snap() });
        var r = await s.InitAsync();
        Assert.True(r.Ok);
        Assert.Equal(r.Value!.ConversationId, s.ActiveConversationId);
        Assert.Equal(_db.DatabasePath, r.Value.DatabasePath);
        Assert.Equal("dark", r.Value.Settings["theme"]);
        Assert.NotNull(r.Value.Telemetry);
        Assert.NotNull(r.Value.Audit);
        Assert.NotNull(r.Value.WindowState);
        Assert.Empty(r.Value.DegradedSections);

        var fresh = await s.StartFreshConversationAsync();
        Assert.True(fresh.Ok);
        Assert.NotEqual(r.Value.ConversationId, s.ActiveConversationId);
        Assert.Equal(fresh.Value, s.ActiveConversationId);
    }

    [Fact]
    public async Task Session_FailingTelemetryDegradesInsteadOfFailingStartup()
    {
        await _db.InitializeAsync();
        var r = await NewSession(new FakeSource { Fail = new InvalidOperationException("boom") }, new FakeWindow { Throw = false }).InitAsync();
        Assert.True(r.Ok);
        Assert.Null(r.Value!.Telemetry);
        Assert.Single(r.Value.DegradedSections);
        Assert.StartsWith("telemetry:", r.Value.DegradedSections[0]);
        Assert.NotNull(r.Value.Audit);
    }

    [Fact]
    public async Task Session_CorruptedDatabaseIsHardTypedError()
    {
        await File.WriteAllBytesAsync(_db.DatabasePath, new byte[4096].Select(_ => (byte)0x43).ToArray());
        var s = NewSession(new FakeSource { Snap = Snap() });
        var r = await s.InitAsync();
        Assert.False(r.Ok);
        Assert.Equal(A1aErrorCode.StorageFailed, r.Error!.Code);
        Assert.Null(s.ActiveConversationId);
        Assert.Equal(A1aErrorCode.StorageFailed, (await s.StartFreshConversationAsync()).Error!.Code);
    }

    [Fact]
    public async Task Session_CancelledIsTyped()
    {
        await _db.InitializeAsync();
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var r = await NewSession(new FakeSource { Snap = Snap() }).InitAsync(cts.Token);
        Assert.Equal(A1aErrorCode.Cancelled, r.Error!.Code);
    }
}
