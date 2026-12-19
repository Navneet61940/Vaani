using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;

namespace VAANI.Agents;

public sealed record InstalledExtensionRecord(
    string Id,
    string Kind, // plugin | skill
    string Name,
    string Version,
    string Description,
    string TriggersCsv,
    string InstallPath,
    int FileCount,
    bool IsEnabled,
    DateTimeOffset InstalledAtUtc);

public sealed record ZipUploadItem(string FileName, string Base64Zip);

public sealed record ZipBatchImportResult(
    string Kind,
    IReadOnlyList<InstalledExtensionRecord> Imported,
    IReadOnlyList<string> Errors);

public sealed record ExtensionSelectionMatch(
    InstalledExtensionRecord Extension,
    int MatchScore,
    string MatchedReason);

/// <summary>
/// Manages VAANI Plugins &amp; Skills with multi-ZIP import, Zip-Slip protection,
/// manifest/SKILL.md metadata extraction, SQLite persistence, and automatic intent-based
/// selection so VAANI picks the right plugin(s) &amp; skill(s) for each user task.
/// </summary>
public sealed class PluginAndSkillRegistryService
{
    private readonly string _cs;
    private readonly string _extensionsRoot;
    private readonly AuditLogService _audit;

    public PluginAndSkillRegistryService(VaaniDatabase db, AuditLogService audit, string? extensionsRoot = null)
    {
        _cs = db.ConnectionString;
        _audit = audit;
        _extensionsRoot = string.IsNullOrWhiteSpace(extensionsRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani", "Extensions")
            : Path.GetFullPath(extensionsRoot);
        Directory.CreateDirectory(_extensionsRoot);
    }

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS installed_extensions (
                id TEXT PRIMARY KEY,
                kind TEXT NOT NULL,
                name TEXT NOT NULL,
                version TEXT NOT NULL,
                description TEXT NOT NULL,
                triggers_csv TEXT NOT NULL,
                install_path TEXT NOT NULL,
                file_count INTEGER NOT NULL DEFAULT 0,
                is_enabled INTEGER NOT NULL DEFAULT 1,
                installed_at_utc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<InstalledExtensionRecord>> ImportMultipleZipsAsync(
        string kind,
        IReadOnlyList<ZipUploadItem> zips,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var normKind = string.Equals(kind, "plugin", StringComparison.OrdinalIgnoreCase) ? "plugin" : "skill";
        var imported = new List<InstalledExtensionRecord>();

        foreach (var item in zips)
        {
            if (string.IsNullOrWhiteSpace(item.Base64Zip)) continue;
            var rawBytes = Convert.FromBase64String(item.Base64Zip);
            var rec = await ImportSingleZipBytesAsync(normKind, item.FileName, rawBytes, ct).ConfigureAwait(false);
            if (rec is not null) imported.Add(rec);
        }
        return imported;
    }

    public async Task<InstalledExtensionRecord?> ImportZipFileAsync(string kind, string zipFilePath, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        if (!File.Exists(zipFilePath)) return null;
        var normKind = string.Equals(kind, "plugin", StringComparison.OrdinalIgnoreCase) ? "plugin" : "skill";
        var bytes = await File.ReadAllBytesAsync(zipFilePath, ct).ConfigureAwait(false);
        return await ImportSingleZipBytesAsync(normKind, Path.GetFileName(zipFilePath), bytes, ct).ConfigureAwait(false);
    }

    public async Task<ZipBatchImportResult> ImportZipFilesBatchAsync(
        string kind,
        IReadOnlyList<string> zipFilePaths,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var normKind = string.Equals(kind, "plugin", StringComparison.OrdinalIgnoreCase) ? "plugin" : "skill";
        var imported = new List<InstalledExtensionRecord>();
        var errors = new List<string>();

        foreach (var path in zipFilePaths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            var fileName = Path.GetFileName(path);
            try
            {
                if (!File.Exists(path))
                {
                    errors.Add($"{fileName}: file not found");
                    continue;
                }

                var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
                var rec = await ImportSingleZipBytesAsync(normKind, fileName, bytes, ct).ConfigureAwait(false);
                if (rec is not null) imported.Add(rec);
                else errors.Add($"{fileName}: empty or invalid archive");
            }
            catch (Exception ex)
            {
                errors.Add($"{fileName}: {ex.Message}");
            }
        }

        return new ZipBatchImportResult(normKind, imported, errors);
    }

    private async Task<InstalledExtensionRecord?> ImportSingleZipBytesAsync(
        string kind, string fileName, byte[] zipBytes, CancellationToken ct)
    {
        var baseName = Path.GetFileNameWithoutExtension(string.IsNullOrWhiteSpace(fileName) ? $"{kind}-pkg" : fileName);
        var safeSlug = Regex.Replace(baseName.ToLowerInvariant(), @"[^a-z0-9\-_]+", "-").Trim('-');
        if (string.IsNullOrWhiteSpace(safeSlug)) safeSlug = $"{kind}-{Guid.NewGuid():N}"[..14];

        var id = Guid.NewGuid().ToString("D");
        var targetDir = Path.GetFullPath(Path.Combine(_extensionsRoot, kind + "s", $"{safeSlug}-{id[..6]}"));
        Directory.CreateDirectory(targetDir);
        var targetRootWithSep = targetDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        int extractedCount = 0;
        string name = baseName;
        string version = "1.0.0";
        string description = $"Imported {kind} package '{fileName}'.";
        var triggers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { baseName.Replace('-', ' ').Replace('_', ' ') };

        using (var ms = new MemoryStream(zipBytes))
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Read))
        {
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
                var destPath = Path.GetFullPath(Path.Combine(targetRootWithSep, entry.FullName));

                // Strict Zip-Slip guard
                if (!destPath.StartsWith(targetRootWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    await _audit.RecordAsync("extensions", $"{kind}.import", PermissionTier.Level3Execute, "Blocked",
                        $"Blocked Zip-Slip entry '{entry.FullName}' in '{fileName}'.", ct).ConfigureAwait(false);
                    throw new InvalidOperationException($"Blocked unsafe Zip-Slip entry '{entry.FullName}'.");
                }

                var parent = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                entry.ExtractToFile(destPath, overwrite: true);
                extractedCount++;

                // Auto-discover manifest.json or SKILL.md metadata
                if (string.Equals(entry.Name, "manifest.json", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(destPath, ct).ConfigureAwait(false));
                        var r = doc.RootElement;
                        if (r.TryGetProperty("name", out var nEl) && !string.IsNullOrWhiteSpace(nEl.GetString())) name = nEl.GetString()!;
                        if (r.TryGetProperty("version", out var vEl) && !string.IsNullOrWhiteSpace(vEl.GetString())) version = vEl.GetString()!;
                        if (r.TryGetProperty("description", out var dEl) && !string.IsNullOrWhiteSpace(dEl.GetString())) description = dEl.GetString()!;
                        if (r.TryGetProperty("triggers", out var tEl) && tEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var t in tEl.EnumerateArray())
                                if (!string.IsNullOrWhiteSpace(t.GetString())) triggers.Add(t.GetString()!.Trim());
                        }
                    }
                    catch { }
                }
                else if (string.Equals(entry.Name, "SKILL.md", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(entry.Name, "README.md", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var md = await File.ReadAllTextAsync(destPath, ct).ConfigureAwait(false);
                        var dm = Regex.Match(md, @"description:\s*(.+)", RegexOptions.IgnoreCase);
                        if (dm.Success) description = dm.Groups[1].Value.Trim().Trim('"', '\'');
                        var nm = Regex.Match(md, @"name:\s*(.+)", RegexOptions.IgnoreCase);
                        if (nm.Success) name = nm.Groups[1].Value.Trim().Trim('"', '\'');
                        foreach (Match w in Regex.Matches(description, @"\b[A-Za-z][A-Za-z0-9\-]{3,}\b"))
                            if (triggers.Count < 16) triggers.Add(w.Value.ToLowerInvariant());
                    }
                    catch { }
                }
            }
        }

        var now = DateTimeOffset.UtcNow;
        var rec = new InstalledExtensionRecord(
            id, kind, name, version, description,
            string.Join(", ", triggers.Take(16)),
            targetDir, extractedCount, true, now);

        await using (var conn = new SqliteConnection(_cs))
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO installed_extensions (id, kind, name, version, description, triggers_csv, install_path, file_count, is_enabled, installed_at_utc)
                VALUES ($id, $kind, $name, $ver, $desc, $trig, $path, $cnt, 1, $now);
                """;
            cmd.Parameters.AddWithValue("$id", rec.Id);
            cmd.Parameters.AddWithValue("$kind", rec.Kind);
            cmd.Parameters.AddWithValue("$name", rec.Name);
            cmd.Parameters.AddWithValue("$ver", rec.Version);
            cmd.Parameters.AddWithValue("$desc", rec.Description);
            cmd.Parameters.AddWithValue("$trig", rec.TriggersCsv);
            cmd.Parameters.AddWithValue("$path", rec.InstallPath);
            cmd.Parameters.AddWithValue("$cnt", rec.FileCount);
            cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await _audit.RecordAsync("extensions", $"{kind}.import", PermissionTier.Level3Execute, "Completed",
            $"Imported {kind} '{rec.Name}' v{rec.Version} ({rec.FileCount} files).", ct).ConfigureAwait(false);
        return rec;
    }

    public sealed record BundledExtensionSeedItem(
        string Kind,
        string Name,
        string Version,
        string Description,
        string TriggersCsv,
        string RelativePath,
        int FileCount,
        bool IsEnabled);

    /// <summary>
    /// On a fresh machine (when no plugins/skills are in SQLite yet), automatically seeds
    /// all pre-bundled Plugins &amp; Skills shipped inside &lt;AppBase&gt;/SeedExtensions/seed-manifest.json.
    /// </summary>
    public async Task<int> SeedBundledExtensionsIfEmptyAsync(string? seedRoot = null, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var existing = await ListAsync(null, ct).ConfigureAwait(false);
        if (existing.Count > 0) return 0;

        var root = string.IsNullOrWhiteSpace(seedRoot)
            ? Path.Combine(AppContext.BaseDirectory, "SeedExtensions")
            : Path.GetFullPath(seedRoot);
        var manifestPath = Path.Combine(root, "seed-manifest.json");
        if (!File.Exists(manifestPath)) return 0;

        var json = await File.ReadAllTextAsync(manifestPath, ct).ConfigureAwait(false);
        var items = JsonSerializer.Deserialize<List<BundledExtensionSeedItem>>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (items is null || items.Count == 0) return 0;

        var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var now = DateTimeOffset.UtcNow;
        int seeded = 0;

        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction();

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.RelativePath)) continue;
            var fullInstallPath = Path.GetFullPath(Path.Combine(root, item.RelativePath));
            if (!fullInstallPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Directory.Exists(fullInstallPath)) continue;

            var normKind = string.Equals(item.Kind, "plugin", StringComparison.OrdinalIgnoreCase) ? "plugin" : "skill";
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO installed_extensions (id, kind, name, version, description, triggers_csv, install_path, file_count, is_enabled, installed_at_utc)
                VALUES ($id, $kind, $name, $ver, $desc, $trig, $path, $cnt, $en, $now);
                """;
            cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("$kind", normKind);
            cmd.Parameters.AddWithValue("$name", item.Name);
            cmd.Parameters.AddWithValue("$ver", string.IsNullOrWhiteSpace(item.Version) ? "1.0.0" : item.Version);
            cmd.Parameters.AddWithValue("$desc", item.Description ?? string.Empty);
            cmd.Parameters.AddWithValue("$trig", item.TriggersCsv ?? string.Empty);
            cmd.Parameters.AddWithValue("$path", fullInstallPath);
            cmd.Parameters.AddWithValue("$cnt", item.FileCount);
            cmd.Parameters.AddWithValue("$en", item.IsEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            seeded++;
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        if (seeded > 0)
        {
            await _audit.RecordAsync("extensions", "seed.bundled", PermissionTier.Level1Read, "Completed",
                $"Auto-seeded {seeded} pre-bundled plugin(s) & skill(s) from installer.", ct).ConfigureAwait(false);
        }
        return seeded;
    }

    public async Task<IReadOnlyList<InstalledExtensionRecord>> ListAsync(string? kind = null, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var list = new List<InstalledExtensionRecord>();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = string.IsNullOrWhiteSpace(kind)
            ? "SELECT id, kind, name, version, description, triggers_csv, install_path, file_count, is_enabled, installed_at_utc FROM installed_extensions ORDER BY installed_at_utc DESC;"
            : "SELECT id, kind, name, version, description, triggers_csv, install_path, file_count, is_enabled, installed_at_utc FROM installed_extensions WHERE lower(kind) = lower($kind) ORDER BY installed_at_utc DESC;";
        if (!string.IsNullOrWhiteSpace(kind)) cmd.Parameters.AddWithValue("$kind", kind.Trim());

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new InstalledExtensionRecord(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), r.GetString(6), r.GetInt32(7), r.GetInt32(8) == 1,
                DateTimeOffset.Parse(r.GetString(9))));
        }
        return list;
    }

    public async Task SetEnabledAsync(string id, bool enabled, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE installed_extensions SET is_enabled = $en WHERE id = $id;";
        cmd.Parameters.AddWithValue("$en", enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var existing = (await ListAsync(null, ct).ConfigureAwait(false)).FirstOrDefault(x => x.Id == id);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM installed_extensions WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (existing is not null && Directory.Exists(existing.InstallPath))
        {
            try { Directory.Delete(existing.InstallPath, recursive: true); } catch { }
        }
    }

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "imported", "plugin", "plugins", "skill", "skills", "package", "packages", "this", "that",
        "with", "from", "when", "user", "users", "asks", "want", "wants", "need", "needs", "help",
        "make", "create", "build", "write", "your", "their", "about", "into", "using", "used",
        "should", "could", "would", "have", "will", "been", "more", "some", "also", "only", "very",
        "code", "file", "files", "work", "project", "projects", "task", "tasks", "tool", "tools",
        "run", "use", "for", "and", "the", "are", "you", "can", "how", "what", "please"
    };

    /// <summary>
    /// Automatically selects the best enabled Plugins &amp; Skills matching a user prompt/need.
    /// Uses stopword-filtered scoring across Name, TriggersCsv, and Description.
    /// </summary>
    public async Task<IReadOnlyList<ExtensionSelectionMatch>> SelectBestForPromptAsync(string prompt, int maxMatches = 3, CancellationToken ct = default)
    {
        var lower = (prompt ?? string.Empty).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(lower)) return Array.Empty<ExtensionSelectionMatch>();

        var promptTokens = Regex.Matches(lower, @"\b[a-z0-9][a-z0-9\-]{2,}\b")
            .Select(m => m.Value)
            .Where(t => !StopWords.Contains(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var enabled = (await ListAsync(null, ct).ConfigureAwait(false)).Where(x => x.IsEnabled).ToList();
        var matches = new List<ExtensionSelectionMatch>();

        foreach (var ext in enabled)
        {
            int score = 0;
            var reasons = new List<string>();
            var nameLower = ext.Name.ToLowerInvariant();

            if (nameLower.Length >= 3 && lower.Contains(nameLower))
            {
                score += 8;
                reasons.Add($"name '{ext.Name}'");
            }
            else
            {
                var nameParts = Regex.Matches(nameLower, @"[a-z0-9]{3,}")
                    .Select(m => m.Value)
                    .Where(t => !StopWords.Contains(t))
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (var np in nameParts)
                {
                    if (promptTokens.Contains(np))
                    {
                        score += 4;
                        reasons.Add($"name-token '{np}'");
                    }
                }
            }

            foreach (var trig in ext.TriggersCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var tl = trig.ToLowerInvariant();
                if (tl.Length < 3 || StopWords.Contains(tl)) continue;
                if (promptTokens.Contains(tl) || (tl.Contains(' ') && lower.Contains(tl)))
                {
                    score += 3;
                    reasons.Add($"trigger '{trig}'");
                }
            }

            var descLower = (ext.Description ?? string.Empty).ToLowerInvariant();
            int descHits = 0;
            foreach (var pt in promptTokens)
            {
                if (pt.Length >= 3 && Regex.IsMatch(descLower, $@"\b{Regex.Escape(pt)}\b"))
                {
                    score += 2;
                    descHits++;
                    if (descHits <= 2) reasons.Add($"desc '{pt}'");
                }
            }

            if (score >= 3)
            {
                matches.Add(new ExtensionSelectionMatch(ext, score, $"Matched {string.Join(", ", reasons.Distinct().Take(3))}"));
            }
        }

        return matches
            .OrderByDescending(m => m.MatchScore)
            .ThenBy(m => m.Extension.Name, StringComparer.OrdinalIgnoreCase)
            .Take(maxMatches)
            .ToList();
    }

    /// <summary>
    /// Loads a concise excerpt from the auto-picked extension's SKILL.md, README.md, or manifest.json
    /// so VAANI can actually apply its instructions during work.
    /// </summary>
    public static async Task<string> LoadInstructionExcerptAsync(InstalledExtensionRecord ext, int maxChars = 900, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ext.InstallPath) || !Directory.Exists(ext.InstallPath))
            return ext.Description;

        try
        {
            var candidates = Directory.EnumerateFiles(ext.InstallPath, "*", SearchOption.AllDirectories)
                .Where(f =>
                {
                    var fn = Path.GetFileName(f);
                    return fn.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase) ||
                           fn.Equals("README.md", StringComparison.OrdinalIgnoreCase) ||
                           fn.Equals("manifest.json", StringComparison.OrdinalIgnoreCase);
                })
                .OrderBy(f => Path.GetFileName(f).Equals("SKILL.md", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f.Length)
                .Take(1)
                .ToList();

            if (candidates.Count == 0) return ext.Description;
            var raw = await File.ReadAllTextAsync(candidates[0], ct).ConfigureAwait(false);
            var trimmed = raw.Trim();
            return trimmed.Length <= maxChars ? trimmed : trimmed[..maxChars] + "…";
        }
        catch
        {
            return ext.Description;
        }
    }
}
