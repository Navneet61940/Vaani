// Ported from the earlier prototype's IpcDispatcher.cs
//   memory.list / add / delete / edit / import  lines 227-292
//   memory.export (backup JSON file)            lines 358-385
// Legacy behaviour kept: default layer "user_preference", provenance (source) preserved on import and never
// promoted, dedupe on key+content, audit entries for add/delete/edit/import, default Backups folder
// %LOCALAPPDATA%\Vaani\Backups with file name vaani-memory-yyyyMMddHHmmss.json.
// Improvements: typed errors (empty text, missing id, unknown id, corrupted backup); a corrupted backup
// is rejected as a whole and nothing is imported; export is read back and re-parsed to verify it.
// The backup JSON is only a FILE FORMAT here; there is no message layer to a web page.
using System.Text.Json;
using VAANI.Core.Models;
using VAANI.Memory;
using VAANI.Security;

namespace VAANI.App.Core;

public sealed record MemoryImportReport(int Imported, int InBackup);

public sealed record MemoryExportReport(string FilePath, int ItemCount, bool Verified);

public sealed class MemoryFacade
{
    private readonly MemoryService _memory;
    private readonly AuditLogService? _audit;
    private readonly string _backupsDir;

    public MemoryFacade(MemoryService memory, AuditLogService? audit = null, string? backupsDirectory = null)
    {
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _audit = audit;
        _backupsDir = string.IsNullOrWhiteSpace(backupsDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani", "Backups")
            : backupsDirectory;
    }

    public Task<IReadOnlyList<MemoryItem>> ListAsync(string? query = null, CancellationToken ct = default)
        => _memory.ListAsync(query, ct);

    public async Task<A1bOutcome<MemoryItem>> AddAsync(string? key, string? content, string? layer = null,
        MemorySource source = MemorySource.UserExplicit, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(content))
            return A1bOutcome<MemoryItem>.Fail(A1bError.EmptyText, "Memory key and content must both be non-empty.");
        var item = await _memory.AddAsync(key, content, layer ?? "user_preference", source, ct).ConfigureAwait(false);
        await AuditAsync("memory.add", PermissionTier.Level2Assist, $"Saved memory '{item.Key}' ({MemorySourceNames.ToWire(source)}).", ct).ConfigureAwait(false);
        return A1bOutcome<MemoryItem>.Ok(item);
    }

    public async Task<A1bOutcome<MemoryItem>> EditAsync(string? id, string? key, string? content, string? layer = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return A1bOutcome<MemoryItem>.Fail(A1bError.MissingId, "Memory id is missing.");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(content))
            return A1bOutcome<MemoryItem>.Fail(A1bError.EmptyText, "Memory key and content must both be non-empty.");
        var updated = await _memory.UpdateAsync(id, key, content, layer ?? "user_preference", ct).ConfigureAwait(false);
        if (updated is null)
            return A1bOutcome<MemoryItem>.Fail(A1bError.NotFound, $"No memory item with id '{id}'.");
        await AuditAsync("memory.edit", PermissionTier.Level2Assist, $"Edited memory '{updated.Key}'.", ct).ConfigureAwait(false);
        return A1bOutcome<MemoryItem>.Ok(updated);
    }

    public async Task<A1bOutcome<string>> DeleteAsync(string? id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return A1bOutcome<string>.Fail(A1bError.MissingId, "Memory id is missing.");
        var all = await _memory.ListAsync(null, ct).ConfigureAwait(false);
        if (!all.Any(m => m.Id == id))
            return A1bOutcome<string>.Fail(A1bError.NotFound, $"No memory item with id '{id}'.");
        await _memory.DeleteAsync(id, ct).ConfigureAwait(false);
        await AuditAsync("memory.delete", PermissionTier.Level3Execute, $"Deleted memory item {id}.", ct).ConfigureAwait(false);
        return A1bOutcome<string>.Ok(id);
    }

    /// <summary>Restores a backup JSON text. Provenance tags are preserved, duplicates skipped.</summary>
    public async Task<A1bOutcome<MemoryImportReport>> ImportAsync(string? backupJson, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(backupJson))
            return A1bOutcome<MemoryImportReport>.Fail(A1bError.EmptyText, "Backup text is empty.");

        int inBackup;
        try
        {
            var parsed = JsonSerializer.Deserialize<List<MemoryItem>>(backupJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (parsed is null || parsed.Any(p => p is null))
                return A1bOutcome<MemoryImportReport>.Fail(A1bError.CorruptedImport, "Backup is not a list of memory items.");
            inBackup = parsed.Count;
        }
        catch (JsonException ex)
        {
            return A1bOutcome<MemoryImportReport>.Fail(A1bError.CorruptedImport, "Backup is corrupted: " + ex.Message);
        }

        var count = await _memory.ImportJsonAsync(backupJson, ct).ConfigureAwait(false);
        await AuditAsync("memory.import", PermissionTier.Level2Assist, $"Imported {count} memory item(s) preserving provenance.", ct).ConfigureAwait(false);
        return A1bOutcome<MemoryImportReport>.Ok(new MemoryImportReport(count, inBackup));
    }

    public async Task<A1bOutcome<MemoryImportReport>> ImportFromFileAsync(string? path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            return A1bOutcome<MemoryImportReport>.Fail(A1bError.MissingId, "Backup file path is missing.");
        if (!File.Exists(path))
            return A1bOutcome<MemoryImportReport>.Fail(A1bError.NotFound, $"Backup file not found: {path}");
        var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        return await ImportAsync(text, ct).ConfigureAwait(false);
    }

    /// <summary>Writes a backup JSON file into the backups folder and verifies it by reading it back.</summary>
    public async Task<A1bOutcome<MemoryExportReport>> ExportAsync(CancellationToken ct = default)
    {
        var json = await _memory.ExportJsonAsync(ct).ConfigureAwait(false);
        var fileName = $"vaani-memory-{DateTime.UtcNow:yyyyMMddHHmmssfff}.json";
        var fullPath = Path.Combine(_backupsDir, fileName);
        try
        {
            Directory.CreateDirectory(_backupsDir);
            await File.WriteAllTextAsync(fullPath, json, ct).ConfigureAwait(false);
            var back = JsonSerializer.Deserialize<List<MemoryItem>>(await File.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            var expected = (await _memory.ListAsync(null, ct).ConfigureAwait(false)).Count;
            if (back is null || back.Count != expected)
                return A1bOutcome<MemoryExportReport>.Fail(A1bError.ExportFailed, "Backup file did not verify after writing.");
            return A1bOutcome<MemoryExportReport>.Ok(new MemoryExportReport(fullPath, back.Count, true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return A1bOutcome<MemoryExportReport>.Fail(A1bError.ExportFailed, "Backup export failed: " + ex.Message);
        }
    }

    private Task AuditAsync(string action, PermissionTier tier, string detail, CancellationToken ct)
        => _audit is null ? Task.CompletedTask : _audit.RecordAsync("user", action, tier, "Allowed", detail, ct);
}
