// QA 2026-12-18 HARD-04: sorting the loose files of a folder into sub-folders by type. The rules are the safety contract (tests prove each one):
//   - ONLY loose files directly inside the folder; nothing inside existing sub-folders is touched;
//   - ONLY moves: nothing is deleted, nothing is overwritten (a name that is taken becomes "name (2).ext"), file contents are never read or changed;
//   - hidden / system files, programs, scripts (exe msi dll bat cmd ps1 vbs js sh ...) and shortcuts stay where they are and are COUNTED;
//   - every move is written to a journal (one JSON file per run, outside the sorted folder) BEFORE the next move, so Undo can put each file back exactly;
//   - a file that cannot be moved (open in another program, access denied) stays where it is and is reported, the rest continues;
//   - a folder with more than MaxFiles loose files is refused (a plan the person cannot read before saying yes is not a plan).
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VAANI.Wiring.Actions;

public sealed record OrganizeMove(string From, string To, string Category);

public sealed record OrganizePlan(string Folder, IReadOnlyList<OrganizeMove> Moves, int LeftPrograms, int LeftHidden, int LeftFolders)
{
    public IReadOnlyList<(string Category, int Count)> Summary => Moves.GroupBy(m => m.Category).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ToList();
}

public sealed record OrganizeOutcome(int Moved, IReadOnlyList<string> Failed, string? JournalPath);
public sealed record UndoOutcome(int Restored, int Missing, int Blocked, bool NoJournal, string? Journal);

public static class FolderOrganizer
{
    public const int MaxFiles = 5000;

    private static readonly (string Category, string[] Ext)[] Categories =
    {
        ("Images", new[] { "jpg", "jpeg", "png", "gif", "bmp", "webp", "tif", "tiff", "heic", "svg", "ico", "raw" }),
        ("PDFs", new[] { "pdf" }),
        ("Documents", new[] { "doc", "docx", "odt", "rtf", "txt", "md", "pages" }),
        ("Spreadsheets", new[] { "xls", "xlsx", "xlsm", "csv", "tsv", "ods" }),
        ("Presentations", new[] { "ppt", "pptx", "odp", "key" }),
        ("Archives", new[] { "zip", "rar", "7z", "tar", "gz", "tgz", "bz2" }),
        ("Audio", new[] { "mp3", "wav", "flac", "aac", "ogg", "m4a", "wma" }),
        ("Video", new[] { "mp4", "mkv", "avi", "mov", "wmv", "webm", "flv" }),
        ("Code", new[] { "py", "ts", "tsx", "jsx", "cs", "java", "c", "cpp", "h", "go", "rs", "rb", "php", "html", "css", "json", "xml", "yaml", "yml", "sql" }),
    };

    // never moved: a program or a shortcut that something else may point at, and scripts that run
    private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
        { "exe", "msi", "dll", "sys", "bat", "cmd", "ps1", "vbs", "scr", "com", "lnk", "url", "js", "sh", "jar", "reg", "inf" };

    private static readonly HashSet<string> NeverMove = new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "thumbs.db", ".ds_store" };

    public static string CategoryOf(string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        foreach (var (c, list) in Categories) if (list.Contains(ext)) return c;
        return "Other";
    }

    /// <summary>What WOULD be moved. Never changes anything. Null + reason when it cannot be planned (too many files, unreadable).</summary>
    public static OrganizePlan? Plan(string folder, out string reason)
    {
        reason = "";
        try
        {
            var di = new DirectoryInfo(folder);
            if (!di.Exists) { reason = "the folder does not exist"; return null; }
            var files = new List<FileInfo>();
            int programs = 0, hidden = 0, folders = 0;
            foreach (var e in di.EnumerateFileSystemInfos())
            {
                if ((e.Attributes & FileAttributes.Directory) != 0) { folders++; continue; }
                if ((e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || NeverMove.Contains(e.Name)) { hidden++; continue; }
                if (Programs.Contains(Path.GetExtension(e.Name).TrimStart('.'))) { programs++; continue; }
                files.Add((FileInfo)e);
                if (files.Count > MaxFiles) { reason = $"there are more than {MaxFiles} loose files; sort a smaller folder"; return null; }
            }
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // destination names claimed inside this plan
            var moves = new List<OrganizeMove>();
            foreach (var f in files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                var cat = CategoryOf(f.Name);
                var catDir = CategoryFolder(folder, cat);
                var to = Unique(catDir, f.Name, taken);
                moves.Add(new OrganizeMove(f.FullName, to, cat));
            }
            return new OrganizePlan(Path.GetFullPath(folder), moves, programs, hidden, folders);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            reason = "the folder could not be read (" + ex.GetType().Name + ")";
            return null;
        }
    }

    // a FILE already called "Images" in the folder must not be replaced by a folder of that name
    private static string CategoryFolder(string folder, string cat)
    {
        var p = Path.Combine(folder, cat);
        return File.Exists(p) ? Path.Combine(folder, cat + " (sorted)") : p;
    }

    private static string Unique(string dir, string name, HashSet<string> taken)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var candidate = Path.Combine(dir, name);
        for (int n = 2; File.Exists(candidate) || Directory.Exists(candidate) || taken.Contains(candidate); n++)
            candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
        taken.Add(candidate);
        return candidate;
    }

    /// <summary>Does the moves, journalling each BEFORE the next. A move that fails leaves its file in place and is listed in Failed.</summary>
    public static OrganizeOutcome Apply(OrganizePlan plan, string journalRoot, DateTimeOffset now)
    {
        Directory.CreateDirectory(journalRoot);
        var journal = Path.Combine(journalRoot, JournalPrefix(plan.Folder) + now.UtcDateTime.ToString("yyyyMMddHHmmssfff") + ".json");
        var done = new List<OrganizeMove>();
        var failed = new List<string>();
        void Save() => File.WriteAllText(journal, JsonSerializer.Serialize(new Journal(plan.Folder, now, done.Select(m => new JournalMove(m.From, m.To)).ToList(), false)), Encoding.UTF8);
        Save();   // an (empty) journal exists before the first move
        foreach (var m in plan.Moves)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(m.To)!);
                if (File.Exists(m.To)) { failed.Add(Path.GetFileName(m.From) + " (the name was taken meanwhile)"); continue; }   // never overwrite
                File.Move(m.From, m.To, overwrite: false);
                done.Add(m);
                Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add(Path.GetFileName(m.From) + " (" + (ex is UnauthorizedAccessException ? "access denied" : "in use or locked") + ")");
            }
        }
        return new OrganizeOutcome(done.Count, failed, journal);
    }

    /// <summary>Puts back, newest move first, every file of the most recent sort of this folder that was not undone yet. Never overwrites: a file that is
    /// back already or whose old place is taken is counted, not touched.</summary>
    public static UndoOutcome Undo(string folder, string journalRoot)
    {
        var jf = LatestJournal(folder, journalRoot);
        if (jf is null) return new UndoOutcome(0, 0, 0, true, null);
        var j = JsonSerializer.Deserialize<Journal>(File.ReadAllText(jf, Encoding.UTF8));
        if (j is null) return new UndoOutcome(0, 0, 0, true, null);
        int restored = 0, missing = 0, blocked = 0;
        foreach (var m in Enumerable.Reverse(j.Moves))
        {
            try
            {
                if (!File.Exists(m.To)) { missing++; continue; }
                if (File.Exists(m.From)) { blocked++; continue; }
                File.Move(m.To, m.From, overwrite: false);
                restored++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { blocked++; }
        }
        // the sort's own category folders go only when they are empty now
        foreach (var d in j.Moves.Select(m => Path.GetDirectoryName(m.To)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch (Exception) { }
        }
        File.WriteAllText(jf, JsonSerializer.Serialize(j with { Undone = true }), Encoding.UTF8);
        return new UndoOutcome(restored, missing, blocked, false, jf);
    }

    /// <summary>The folder of the newest sort that can still be undone (null = none). "undo the sort" without a folder name means this one.</summary>
    public static string? LastSortedFolder(string journalRoot)
    {
        if (!Directory.Exists(journalRoot)) return null;
        foreach (var f in Directory.EnumerateFiles(journalRoot, "*.json").OrderByDescending(x => File.GetLastWriteTimeUtc(x)))
        {
            try { if (JsonSerializer.Deserialize<Journal>(File.ReadAllText(f, Encoding.UTF8)) is { Undone: false, Moves.Count: > 0 } j) return j.Folder; }
            catch (Exception) { /* an unreadable journal is skipped */ }
        }
        return null;
    }

    public static bool HasUndo(string folder, string journalRoot) => LatestJournal(folder, journalRoot) is not null;

    private static string? LatestJournal(string folder, string journalRoot)
    {
        if (!Directory.Exists(journalRoot)) return null;
        foreach (var f in Directory.EnumerateFiles(journalRoot, JournalPrefix(folder) + "*.json").OrderByDescending(x => x, StringComparer.Ordinal))
        {
            try { if (JsonSerializer.Deserialize<Journal>(File.ReadAllText(f, Encoding.UTF8)) is { Undone: false, Moves.Count: > 0 }) return f; }
            catch (Exception) { /* an unreadable journal is skipped */ }
        }
        return null;
    }

    private static string JournalPrefix(string folder)
    {
        var norm = Path.GetFullPath(folder).TrimEnd('\\', '/').ToLowerInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)))[..16].ToLowerInvariant() + "-";
    }

    private sealed record JournalMove(string From, string To);
    private sealed record Journal(string Folder, DateTimeOffset When, List<JournalMove> Moves, bool Undone);
}
