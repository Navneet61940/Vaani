using VAANI.Core.Models;
using VAANI.Memory;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests;

public sealed class PersistenceAndAuditTests : IDisposable
{
    private readonly string _tempDir;
    private readonly VaaniDatabase _db;

    public PersistenceAndAuditTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "vaani-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new VaaniDatabase(Path.Combine(_tempDir, "test-vaani.db"));
    }

    [Fact]
    public async Task SqlitePersistence_RoundTripsConversationsFocusMemoryAndSettings()
    {
        await _db.InitializeAsync();

        var convRepo = new ConversationRepository(_db);
        var focusRepo = new FocusTaskRepository(_db);
        var settingsRepo = new SettingsRepository(_db);
        var memoryService = new MemoryService(_db);

        var conv = await convRepo.GetOrCreateActiveAsync();
        await convRepo.AppendMessageAsync(conv.Id, "user", "Mera status batao", "hinglish", "neutral");
        var messages = await convRepo.GetMessagesAsync(conv.Id);
        Assert.Single(messages);
        Assert.Equal("hinglish", messages[0].DetectedLanguage);

        var task = await focusRepo.AddAsync("Verify Phase 1 Exit Gates");
        await focusRepo.ToggleAsync(task.Id);
        var tasks = await focusRepo.ListAsync();
        Assert.Single(tasks);
        Assert.True(tasks[0].IsDone);

        await settingsRepo.SetAsync("preferred_language", "hinglish");
        var allSettings = await settingsRepo.GetAllAsync();
        Assert.Equal("hinglish", allSettings["preferred_language"]);

        var mem = await memoryService.AddAsync("Language Preference", "User likes Hinglish briefs", "user_preference", MemorySource.UserExplicit);
        Assert.Equal("user_explicit", mem.Source);
        var searched = await memoryService.ListAsync("Hinglish");
        Assert.Single(searched);

        var backupJson = await memoryService.ExportJsonAsync();
        Assert.Contains("Language Preference", backupJson);
    }

    [Fact]
    public async Task AuditLogService_VerifiesSha256HashChainAndDetectsTampering()
    {
        await _db.InitializeAsync();
        var audit = new AuditLogService(_db.ConnectionString);

        await audit.RecordAsync("system", "startup", PermissionTier.Level1Read, "Allowed", "Booted VAANI");
        await audit.RecordAsync("user", "chat.send", PermissionTier.Level2Assist, "Blocked", "Blocked format command");

        var clean = await audit.GetSnapshotAsync(10);
        Assert.True(clean.ChainIntact);
        Assert.Equal(2, clean.TotalEntries);

        // Tamper directly with row 1 in SQLite and confirm tamper detection triggers
        await using (var conn = new SqliteConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE audit_logs SET detail = 'TAMPERED' WHERE id = 1;";
            await cmd.ExecuteNonQueryAsync();
        }

        var tampered = await audit.GetSnapshotAsync(10);
        Assert.False(tampered.ChainIntact);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
