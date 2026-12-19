// Safe unzip and safe folder copy for third-party skill packs. Every limit is checked WHILE reading (a header that lies about sizes is caught by
// counting the real bytes). One unsafe entry fails the WHOLE zip: nothing of it is kept (the caller extracts into its own staging folder and
// deletes it). Refused: absolute / drive / UNC paths, "..", alternate data streams (':'), device names (CON, NUL, COM1 ...), invalid characters,
// symlink entries (unix mode 0xA000 or the Windows reparse attribute), duplicate names, encrypted entries, too many entries, too large entries,
// a compression ratio that only a zip bomb has, too deep zip-in-zip nesting. A copied folder never follows a link (reparse points are skipped).
using System.IO.Compression;

namespace VAANI.Skills;

/// <summary>Size / count caps for one import source.</summary>
public sealed record ExtractLimits
{
    public long MaxZipBytes { get; init; } = 256L * 1024 * 1024;
    public int MaxEntries { get; init; } = 20_000;
    public long MaxTotalBytes { get; init; } = 1024L * 1024 * 1024;
    public long MaxEntryBytes { get; init; } = 128L * 1024 * 1024;
    /// <summary>Uncompressed / compressed for one entry larger than <see cref="RatioFloorBytes"/>.</summary>
    public double MaxRatio { get; init; } = 200;
    public long RatioFloorBytes { get; init; } = 1024 * 1024;
    /// <summary>Zip inside zip: 1 = a zip may hold pack zips, they may not hold zips again.</summary>
    public int MaxNesting { get; init; } = 1;
    public int MaxPathLength { get; init; } = 240;

    public static ExtractLimits Default { get; } = new();
}

/// <summary>Why an import source was refused (a closed code; the message for the person comes from <see cref="SkillText"/>).</summary>
public enum ImportFailure { None, NotAZip, Unsafe, TooLarge, TooManyFiles, ZipBomb, TooDeep, NoSkills, OverCap, Cancelled, NotFound, Io, OlderVersion }

public sealed class SkillImportException(ImportFailure code, string detail) : Exception(detail)
{
    public ImportFailure Code { get; } = code;
}

public static class SafeExtract
{
    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    /// <summary>The relative path of a zip entry when it is safe ("skills/x/SKILL.md"), else null with the reason.</summary>
    public static string? SafeRelative(string entryName, int maxLength, out string reason)
    {
        reason = "";
        var n = (entryName ?? "").Replace('\\', '/');
        if (n.Length == 0) { reason = "an empty name"; return null; }
        if (n.StartsWith('/') || n.StartsWith("//", StringComparison.Ordinal)) { reason = "an absolute path"; return null; }
        if (n.Length >= 2 && n[1] == ':') { reason = "a drive letter"; return null; }
        if (n.Contains(':')) { reason = "a ':' (alternate data stream)"; return null; }
        var parts = n.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) { reason = "an empty name"; return null; }
        foreach (var p in parts)
        {
            if (p is "." or "..") { reason = "a '..' step out of the folder"; return null; }
            if (p.IndexOfAny(Invalid) >= 0 || p.Any(char.IsControl)) { reason = "a character Windows does not allow"; return null; }
            if (p.EndsWith('.') || p.EndsWith(' ')) { reason = "a name ending in a dot or space"; return null; }
            var stem = p.Split('.')[0];
            if (DeviceNames.Contains(stem)) { reason = "a device name (" + stem + ")"; return null; }
        }
        var rel = string.Join('/', parts);
        if (rel.Length > maxLength) { reason = "a path longer than " + maxLength + " characters"; return null; }
        return rel;
    }

    /// <summary>True when the entry is a symbolic link (unix mode S_IFLNK) or carries the Windows reparse-point attribute.</summary>
    public static bool IsLink(ZipArchiveEntry e)
    {
        var unix = (e.ExternalAttributes >> 16) & 0xF000;
        if (unix == 0xA000) return true;
        return (e.ExternalAttributes & 0x400) != 0;   // FILE_ATTRIBUTE_REPARSE_POINT
    }

    /// <summary>Extracts <paramref name="zipPath"/> into the EMPTY folder <paramref name="dest"/>. Throws <see cref="SkillImportException"/> on any
    /// unsafe or over-limit content (the caller deletes <paramref name="dest"/>). Returns the bytes written.</summary>
    public static long ExtractZip(string zipPath, string dest, ExtractLimits limits, CancellationToken ct)
    {
        FileInfo fi;
        try { fi = new FileInfo(zipPath); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { throw new SkillImportException(ImportFailure.NotFound, e.Message); }
        if (!fi.Exists) throw new SkillImportException(ImportFailure.NotFound, "the file does not exist");
        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) throw new SkillImportException(ImportFailure.Unsafe, "the zip file is a link");
        if (fi.Length > limits.MaxZipBytes) throw new SkillImportException(ImportFailure.TooLarge, $"the zip is {fi.Length} bytes (limit {limits.MaxZipBytes})");
        Directory.CreateDirectory(dest);
        var root = Path.GetFullPath(dest).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        ZipArchive zip;
        FileStream fs;
        try
        {
            fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            try { zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false); }
            catch { fs.Dispose(); throw; }
        }
        catch (InvalidDataException e) { throw new SkillImportException(ImportFailure.NotAZip, e.Message); }
        catch (IOException e) { throw new SkillImportException(ImportFailure.Io, e.Message); }
        catch (UnauthorizedAccessException e) { throw new SkillImportException(ImportFailure.Io, e.Message); }
        using (zip)
        {
            IReadOnlyCollection<ZipArchiveEntry> entries;
            try { entries = zip.Entries; }
            catch (InvalidDataException e) { throw new SkillImportException(ImportFailure.NotAZip, e.Message); }
            if (entries.Count > limits.MaxEntries) throw new SkillImportException(ImportFailure.TooManyFiles, $"{entries.Count} entries (limit {limits.MaxEntries})");
            // the whole name list is checked BEFORE anything is written
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plan = new List<(ZipArchiveEntry Entry, string Rel, bool Dir)>();
            foreach (var e in entries)
            {
                ct.ThrowIfCancellationRequested();
                var isDir = e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');
                var rel = SafeRelative(e.FullName, limits.MaxPathLength, out var why) ?? throw new SkillImportException(ImportFailure.Unsafe, $"'{Short(e.FullName)}' has {why}");
                if (IsLink(e)) throw new SkillImportException(ImportFailure.Unsafe, $"'{Short(e.FullName)}' is a link");
                if (!isDir && !seen.Add(rel)) throw new SkillImportException(ImportFailure.Unsafe, $"'{Short(e.FullName)}' is in the zip twice");
                if (!isDir && e.Length > limits.MaxEntryBytes) throw new SkillImportException(ImportFailure.TooLarge, $"'{Short(e.FullName)}' is {e.Length} bytes");
                if (!isDir && e.Length > limits.RatioFloorBytes && (e.CompressedLength <= 0 || (double)e.Length / e.CompressedLength > limits.MaxRatio))
                    throw new SkillImportException(ImportFailure.ZipBomb, $"'{Short(e.FullName)}' expands {e.Length}/{Math.Max(1, e.CompressedLength)} times");
                var full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new SkillImportException(ImportFailure.Unsafe, $"'{Short(e.FullName)}' points out of the folder");
                plan.Add((e, full, isDir));
            }
            long total = 0;
            var buffer = new byte[81920];
            foreach (var (e, full, isDir) in plan)
            {
                ct.ThrowIfCancellationRequested();
                if (isDir) { Directory.CreateDirectory(full); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                long written = 0;
                try
                {
                    using var src = e.Open();
                    using var dst = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    int n;
                    while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        written += n; total += n;
                        if (written > e.Length || written > limits.MaxEntryBytes) throw new SkillImportException(ImportFailure.ZipBomb, $"'{Short(e.FullName)}' is larger than its header says");
                        if (total > limits.MaxTotalBytes) throw new SkillImportException(ImportFailure.TooLarge, $"the zip expands to more than {limits.MaxTotalBytes} bytes");
                        if (written > limits.RatioFloorBytes && e.CompressedLength > 0 && (double)written / e.CompressedLength > limits.MaxRatio)
                            throw new SkillImportException(ImportFailure.ZipBomb, $"'{Short(e.FullName)}' expands too much");
                        dst.Write(buffer, 0, n);
                    }
                }
                catch (InvalidDataException ex) { throw new SkillImportException(ImportFailure.NotAZip, ex.Message); }
                catch (NotSupportedException ex) { throw new SkillImportException(ImportFailure.NotAZip, ex.Message); }   // encrypted / unknown method
                catch (IOException ex) when (ex is not PathTooLongException) { throw new SkillImportException(ImportFailure.Io, ex.Message); }
            }
            return total;
        }
    }

    /// <summary>Copies a folder tree (a skill pack pack) into <paramref name="dest"/>: links / junctions are never followed (skipped), the caps of
    /// <paramref name="limits"/> apply to the file count, each file and the total. Returns (bytes, files, links skipped).</summary>
    public static (long Bytes, int Files, int LinksSkipped) CopyTree(string source, string dest, ExtractLimits limits, CancellationToken ct)
    {
        var src = new DirectoryInfo(source);
        if (!src.Exists) throw new SkillImportException(ImportFailure.NotFound, "the folder does not exist");
        if ((src.Attributes & FileAttributes.ReparsePoint) != 0) throw new SkillImportException(ImportFailure.Unsafe, "the pack folder is a link");
        long bytes = 0; int files = 0, links = 0;
        var stack = new Stack<(DirectoryInfo Dir, string Rel)>();
        stack.Push((src, ""));
        Directory.CreateDirectory(dest);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, rel) = stack.Pop();
            foreach (var fsi in dir.EnumerateFileSystemInfos())
            {
                if ((fsi.Attributes & FileAttributes.ReparsePoint) != 0) { links++; continue; }
                var childRel = rel.Length == 0 ? fsi.Name : rel + "/" + fsi.Name;
                if (SafeRelative(childRel, limits.MaxPathLength, out _) is null) { links++; continue; }   // an odd name is left out, never copied
                var target = Path.Combine(dest, childRel.Replace('/', Path.DirectorySeparatorChar));
                if (fsi is DirectoryInfo d) { Directory.CreateDirectory(target); stack.Push((d, childRel)); continue; }
                var f = (FileInfo)fsi;
                if (++files > limits.MaxEntries) throw new SkillImportException(ImportFailure.TooManyFiles, $"more than {limits.MaxEntries} files");
                if (f.Length > limits.MaxEntryBytes) throw new SkillImportException(ImportFailure.TooLarge, $"'{Short(childRel)}' is {f.Length} bytes");
                bytes += f.Length;
                if (bytes > limits.MaxTotalBytes) throw new SkillImportException(ImportFailure.TooLarge, $"the pack is larger than {limits.MaxTotalBytes} bytes");
                f.CopyTo(target, overwrite: false);
            }
        }
        return (bytes, files, links);
    }

    private static string Short(string s) => s.Length <= 80 ? s : s[..77] + "...";
}
