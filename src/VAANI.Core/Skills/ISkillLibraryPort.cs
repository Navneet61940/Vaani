// Contract between the Settings UI (VAANI.Shell, owner SU) and the skills/plugins engine (VAANI.Skills + VAANI.Wiring, owner SK).
// Owner 2026-12-14: people add skills and plugins from several zip files, or copy the packs skill pack already has; Vaani uses them
// when a request needs them. Both engineers build against this file; change it only together (additive changes only).
namespace VAANI.Core.Skills;

public enum SkillTrust { Unknown, Imported, Reviewed, Blocked }

/// <summary>What a pack contains. Counts only; scripts / hooks / mcp are listed but never run without the person's permission.</summary>
public sealed record SkillPackInfo(
    string Id,
    string Name,
    string Version,
    string Description,
    string Source,
    int Skills,
    int Commands,
    int Agents,
    int Hooks,
    int McpServers,
    int Scripts,
    long SizeBytes,
    bool Enabled,
    SkillTrust Trust,
    DateTimeOffset ImportedAt)
{
    // SK 2026-12-14, additive: the licence file the pack ships (third-party content), and a plain problem when the pack disabled itself (corrupt)
    public string? LicenceFile { get; init; }
    public string? Health { get; init; }
}

public sealed record SkillInfo(string Id, string PackId, string Name, string Description, bool Enabled, bool NeedsPermissionToRunScripts)
{
    // SK 2026-12-14, additive: "skill" | "command" | "agent", and the light learning counters (how often it was used, helped, failed)
    public string Kind { get; init; } = "skill";
    public int Uses { get; init; }
    public int Helped { get; init; }
    public int Failed { get; init; }
}

public sealed record ImportItemResult(string Source, string? PackId, bool Ok, string Message, int SkillsAdded);

public sealed record ImportReport(IReadOnlyList<ImportItemResult> Items)
{
    public int Imported => Items.Count(i => i.Ok);
    public int Failed => Items.Count(i => !i.Ok);
}

public sealed record ImportProgress(int Done, int Total, string Current);

public interface ISkillLibraryPort
{
    IReadOnlyList<SkillPackInfo> Packs();

    IReadOnlyList<SkillInfo> Skills(string packId);

    /// <summary>Several zips in one go (each zip may hold one pack, or several packs). Failures are reported per zip; nothing half-imported stays.</summary>
    Task<ImportReport> ImportZipsAsync(IReadOnlyList<string> zipPaths, IProgress<ImportProgress>? progress, CancellationToken ct);

    /// <summary>Copies packs from a skill pack skills folder (the one with index.json and packs\). packIds null = all.</summary>
    Task<ImportReport> ImportFromSkillPackAsync(string skillpackSkillsFolder, IReadOnlyList<string>? packIds, IProgress<ImportProgress>? progress, CancellationToken ct);

    /// <summary>The skill-packs folder found on this PC, or null.</summary>
    string? FindSkillPackSkillsFolder();

    void SetPackEnabled(string packId, bool enabled);

    void SetSkillEnabled(string skillId, bool enabled);

    void RemovePack(string packId);

    /// <summary>Raised after any change (import, enable, remove) so the UI can refresh.</summary>
    event EventHandler? Changed;

    // SU 2026-12-14, additive (default body, so an implementation that does not override it keeps compiling): the packs a skill pack skills
    // folder offers, for the "Copy from skill pack" pack picker (search, select, sizes, already-imported marks). The default reads the folder's
    // index.json ("packs": [{ "pack", "skills", "commands", "agents", "hooks", "mcp", "scripts" }]) and sums the file sizes under packs\<pack>;
    // read-only, nothing is copied. SK may override it with the engine's own reader. Null = the folder could not be read.
    Task<IReadOnlyList<SkillPackInfo>?> ListSkillPackPacksAsync(string skillpackSkillsFolder, CancellationToken ct) =>
        SkillPackIndexReader.ReadAsync(skillpackSkillsFolder, ct);
}

/// <summary>SU 2026-12-14: the default reader behind <see cref="ISkillLibraryPort.ListSkillPackPacksAsync"/> (read-only, off the calling thread).</summary>
public static class SkillPackIndexReader
{
    public static Task<IReadOnlyList<SkillPackInfo>?> ReadAsync(string folder, CancellationToken ct) => Task.Run<IReadOnlyList<SkillPackInfo>?>(() =>
    {
        try
        {
            var index = Path.Combine(folder, "index.json");
            if (!File.Exists(index)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(index));
            if (!doc.RootElement.TryGetProperty("packs", out var packs) || packs.ValueKind != System.Text.Json.JsonValueKind.Array) return null;
            var list = new List<SkillPackInfo>();
            foreach (var p in packs.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                var id = p.TryGetProperty("pack", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;
                int I(string k) => p.TryGetProperty(k, out var v) && v.TryGetInt32(out var i) ? i : 0;
                long size = 0;
                var dir = Path.Combine(folder, "packs", id);
                if (Directory.Exists(dir))
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) { try { size += new FileInfo(f).Length; } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                list.Add(new SkillPackInfo(id, id, "", "", "skill pack", I("skills"), I("commands"), I("agents"), I("hooks"), I("mcp"), I("scripts"), size, false, SkillTrust.Unknown, default));
            }
            return list;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }, ct);
}
