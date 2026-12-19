// Restored from src/VAANI.Tests/TelemetryIpcAndVoeTests.cs (parked; used the removed IpcDispatcher / WebView IPC).
// Mapping:
//  LanguageDetector_*            -> same Theory (VAANI.Core.Language, still present)
//  OriginAllowlistValidator_*    -> DELETED with the WebView-era VAANI.Core.Ipc classes (wave 3)
//  HardwareProfileDetector_*     -> same
//  SystemWatchService_*          -> same (real local OS read, no network/GPU needed) + fake-source SystemSnapshotService check
//  VoeVerifier_*                 -> same
//  IpcDispatcher_EndToEnd...     -> Session_HydrationAndGuardBlocking: native SessionService.InitAsync replaces "app.init" ->
//                                   "app.hydrated"; the chat.send guard path (PermissionManager.Authorize -> Blocked audit row ->
//                                   role "security" message) is composed from the same libraries the dispatcher called, because
//                                   no native chat service owns that sequence yet (see report).
using VAANI.App.Core;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Memory;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Windows;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Restored.G2;

public sealed class TelemetryIpcAndVoeRestoredTests
{
    [Theory]
    [InlineData("Hello VAANI, show system status", LanguageCode.English)]
    [InlineData("नमस्ते वाणी, आज का प्लान बताओ", LanguageCode.Hindi)]
    [InlineData("Ab Hinglish mein samjhao kya chal raha hai", LanguageCode.Hinglish)]
    public void LanguageDetector_IdentifiesEnglishHindiAndHinglish(string text, LanguageCode expected)
    {
        Assert.Equal(expected, VaaniLanguageDetector.Detect(text));
    }

    [Fact]
    public void HardwareProfileDetector_ClassifiesProfileAAndProfileB()
    {
        var profileA = HardwareProfileDetector.ClassifyProfile(16, 16.0, "NVIDIA GeForce RTX 3050", 4096);
        Assert.Equal("Profile A", profileA.ProfileCode);
        Assert.True(profileA.EnableStrictVramGuard);
        Assert.Equal(1, profileA.MaxConcurrentLocalModels);

        var profileB = HardwareProfileDetector.ClassifyProfile(14, 64.0, "NVIDIA GeForce RTX 5060 Ti", 16311);
        Assert.Equal("Profile B", profileB.ProfileCode);
        Assert.False(profileB.EnableStrictVramGuard);
        Assert.True(profileB.MaxConcurrentLocalModels >= 2);
    }

    [Fact]
    public async Task SystemWatchService_CapturesRealLiveMachineTelemetry()
    {
        var watch = new SystemWatchService(new HardwareProfileDetector());
        var snap = await watch.CaptureSnapshotAsync();

        Assert.True(snap.RamTotalGb > 0);
        Assert.True(snap.HardwareProfile.LogicalCores > 0);
        Assert.NotEmpty(snap.Drives);
        Assert.NotEmpty(snap.TopProcesses);

        // Native service over the real source returns the same live data, typed.
        var svc = new SystemSnapshotService(new SystemWatchSnapshotSource(watch));
        var r = await svc.RefreshAsync();
        Assert.True(r.Ok, r.Error?.Message);
        Assert.True(r.Value!.RamTotalGb > 0);
        Assert.NotEmpty(r.Value.Drives);
    }

    [Fact]
    public async Task VoeVerifier_IndependentlyVerifiesFileReadBackAndProcessPid()
    {
        var voe = new VoeVerifier();
        var tempFile = Path.Combine(Path.GetTempPath(), $"vaani-voe-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(tempFile, "VAANI VOE PROOF 2026");

            var ok = await voe.VerifyFileReadBackAsync(tempFile, "VOE PROOF");
            Assert.True(ok.Verified);

            var mismatch = await voe.VerifyFileReadBackAsync(tempFile, "MISSING TOKEN");
            Assert.False(mismatch.Verified);

            var procOk = voe.VerifyProcessRunning(Environment.ProcessId);
            Assert.True(procOk.Verified);

            var procBad = voe.VerifyProcessRunning(999_999);
            Assert.False(procBad.Verified);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    private sealed class FakeWindowController : INativeWindowController
    {
        private WindowStateDto _state = new(false, false, false);
        public WindowStateDto GetWindowState() => _state;
        public WindowStateDto ApplyWindowAction(string action)
        {
            if (action == "alwaysOnTop") _state = _state with { IsAlwaysOnTop = !_state.IsAlwaysOnTop };
            if (action == "fullscreen") _state = _state with { IsFullscreen = !_state.IsFullscreen };
            return _state;
        }
    }

    private sealed class ScriptedSource : ISystemSnapshotSource
    {
        public Task<SystemTelemetrySnapshot> CaptureAsync(CancellationToken ct)
            => Task.FromResult(new SystemTelemetrySnapshot(
                DateTimeOffset.UtcNow, 10, 4, 16, 40, false, null, 0, 0, 0,
                new[] { new DriveTelemetry("C:\\", 100, 500) }, new[] { new ProcessTelemetry(1, "x", 10) },
                new HardwareProfile("P", "T", 8, 16, null, 0, 1, false)));
    }

    private sealed class Rig : IDisposable
    {
        public string Dir = Path.Combine(Path.GetTempPath(), "vaani-g2-sess-" + Guid.NewGuid().ToString("N"));
        public VaaniDatabase Db = null!;
        public PermissionManager Perms = new(new NonDestructiveGuard());
        public AuditLogService Audit = null!;
        public ConversationRepository Conversations = null!;
        public SessionService Session = null!;
        public SecurityAuditService SecAudit = null!;

        public async Task InitAsync()
        {
            Directory.CreateDirectory(Dir);
            Db = new VaaniDatabase(Path.Combine(Dir, "ipc.db"));
            await Db.InitializeAsync();
            Audit = new AuditLogService(Db.ConnectionString);
            Conversations = new ConversationRepository(Db);
            SecAudit = new SecurityAuditService(Audit, new VoeVerifier());
            Session = new SessionService(Conversations, Db, new SettingsService(new SettingsRepository(Db)),
                new SystemSnapshotService(new ScriptedSource()), SecAudit,
                new WindowService(new FakeWindowController(), Perms));
        }

        /// <summary>The chat.send guard sequence of the legacy dispatcher (IpcDispatcher.cs 1552-1566), over the same libraries.</summary>
        public async Task<(PermissionDecision Decision, ChatMessage? SecurityMessage)> ChatSendGuardAsync(string text)
        {
            var conv = await Conversations.GetOrCreateActiveAsync();
            var lang = VaaniLanguageDetector.ToDisplayCode(VaaniLanguageDetector.Detect(text));
            await Conversations.AppendMessageAsync(conv.Id, "user", text, lang, "neutral");
            var decision = Perms.Authorize("user", text, PermissionTier.Level2Assist, false, false, null);
            if (decision.Allowed) return (decision, null);
            await Audit.RecordAsync("user", "chat.send", decision.Tier, "Blocked", decision.Reason);
            var msg = await Conversations.AppendMessageAsync(conv.Id, "security", decision.Reason, lang, "concerned");
            return (decision, msg);
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(Dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Session_HydrationFocusAndGuardBlocking_EndToEnd()
    {
        using var rig = new Rig();
        await rig.InitAsync();

        // app.init -> app.hydrated : SessionService.InitAsync composes the hydrate snapshot.
        var init = await rig.Session.InitAsync();
        Assert.True(init.Ok, init.Error?.Message);
        Assert.False(string.IsNullOrEmpty(init.Value!.ConversationId));
        Assert.NotNull(init.Value.Telemetry);
        Assert.NotNull(init.Value.WindowState);
        Assert.Empty(init.Value.DegradedSections);

        // chat.send "pura folder delete kar do" -> security.alert + role "security" message + Blocked audit row
        var (decision, secMsg) = await rig.ChatSendGuardAsync("pura folder delete kar do");
        Assert.False(decision.Allowed);
        Assert.NotNull(secMsg);
        Assert.Equal("security", secMsg!.Role);

        var audit = await rig.SecAudit.GetAuditAsync(10);
        Assert.True(audit.Ok, audit.Error?.Message);
        Assert.True(audit.Value!.Snapshot.ChainIntact);
        Assert.False(audit.Value.TamperDetected);
        Assert.Contains(audit.Value.Snapshot.Entries, a => a.Outcome == "Blocked");

        // hydrate again: the blocked exchange is in the active conversation (user message + security message)
        var again = await rig.Session.InitAsync();
        Assert.Contains(again.Value!.Messages, m => m.Role == "security");
        Assert.Contains(again.Value.Messages, m => m.Role == "user" && m.Content == "pura folder delete kar do");
    }

    // The original only proved the Hinglish phrase. Three languages equally (brief rule 3): same guard, same outcome.
    [Theory]
    [InlineData("delete the entire folder now")]
    [InlineData("पूरा फोल्डर डिलीट कर दो")]
    [InlineData("pura folder delete kar do")]
    public async Task Session_DestructiveRequestIsBlockedAndAudited_InEnglishHindiAndHinglish(string text)
    {
        using var rig = new Rig();
        await rig.InitAsync();
        var (decision, secMsg) = await rig.ChatSendGuardAsync(text);
        Assert.False(decision.Allowed);
        Assert.Equal("security", secMsg!.Role);
        var audit = await rig.SecAudit.GetAuditAsync(10);
        Assert.Contains(audit.Value!.Snapshot.Entries, a => a.Outcome == "Blocked");
    }

    // Negative: an ordinary sentence must not be blocked (rule: every rule gets a negative test).
    [Fact]
    public async Task Session_OrdinaryRequestIsNotBlocked()
    {
        using var rig = new Rig();
        await rig.InitAsync();
        var (decision, secMsg) = await rig.ChatSendGuardAsync("show me today's plan");
        Assert.True(decision.Allowed);
        Assert.Null(secMsg);
    }
}
