// RF 2026-12-14 (repo-fix path from chat, docs/PLAN_REPO_FIX_2026-12-14.md): the ONE folder a person granted for one task. Every tool of the repo-fix
// loop resolves its paths here. Confinement reuses VAANI.Security.SafePathPolicy (no "..", no absolute / UNC / device paths, no ':' streams, no
// reserved device names, and the REAL path after every junction / symbolic link must stay inside the REAL root). On top of that: the version-control
// folders (.git / .hg / .svn) are never read or written, and Vaani's own backup folder name is never touched.
using VAANI.Security;

namespace VAANI.Agents.RepoFix;

/// <summary>Why a repo path was refused.</summary>
public enum RepoPathError { None, Invalid, Outside, Protected, Missing, NotAFile, NotADirectory, TooLarge, Binary }

/// <summary>A resolved path: <see cref="Full"/> on disk and <see cref="Relative"/> with '/' separators ("." = the root).</summary>
public sealed record RepoPath(RepoPathError Error, string Full, string Relative, string Reason)
{
    public bool Ok => Error == RepoPathError.None;
}

public sealed class RepoScope
{
    /// <summary>Largest file read or edited (bytes).</summary>
    public const long MaxFileBytes = 5_000_000;   // owner 2026-12-15: files up to 5 MB

    /// <summary>Folders never read, listed, searched or written (version control internals, Vaani's own backups).</summary>
    public static readonly IReadOnlyList<string> ProtectedNames = new[] { ".git", ".hg", ".svn", ".vaani-backups" };

    /// <summary>Folders skipped by list / search (noise, generated or third-party code). They can still be read when named.</summary>
    public static readonly IReadOnlyList<string> SkippedNames = new[] { "node_modules", "__pycache__", ".tox", ".nox", ".venv", "venv", ".mypy_cache", ".pytest_cache", "bin", "obj", ".eggs", ".idea", ".vs" };

    private RepoScope(string root, string realRoot)
    {
        Root = root;
        RealRoot = realRoot;
    }

    /// <summary>The granted folder (full path, no trailing separator).</summary>
    public string Root { get; }

    /// <summary>The granted folder after every junction / symbolic link was resolved.</summary>
    public string RealRoot { get; }

    /// <summary>Short display name of the folder (its last segment).</summary>
    public string Name => Path.GetFileName(Root) is { Length: > 0 } n ? n : Root;

    /// <summary>A scope over an existing directory, or null with the reason. Never throws.</summary>
    public static RepoScope? TryCreate(string? folder, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(folder)) { reason = "no folder was given"; return null; }
        try
        {
            var f = folder.Trim().Trim('"');
            if (f.StartsWith(@"\\", StringComparison.Ordinal) || f.StartsWith("//", StringComparison.Ordinal)) { reason = "network and device paths are not allowed"; return null; }
            if (!Path.IsPathFullyQualified(f)) { reason = "the folder must be a full path like D:\\code\\project"; return null; }
            var full = Path.GetFullPath(f).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.Length <= 3) { reason = "a whole drive cannot be granted"; return null; }
            if (!Directory.Exists(full)) { reason = $"the folder {full} does not exist"; return null; }
            var real = SafePathPolicy.RealPath(full).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return new RepoScope(full, real);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            reason = "the folder could not be read (" + ex.GetType().Name + ")";
            return null;
        }
    }

    /// <summary>Normalises what a model wrote ("./a/b.py", "a\\b.py", an absolute path inside the root) into a relative path; "" = the root.</summary>
    public string? ToRelative(string? path, out string? why)
    {
        why = null;
        var p = (path ?? "").Trim().Trim('"', '\'', '`');
        if (p.Length == 0 || p == "." || p == "./" || p == ".\\") return "";
        if (Path.IsPathFullyQualified(p))
        {
            string full;
            try { full = Path.GetFullPath(p); } catch (Exception) { why = "not a valid path"; return null; }
            if (string.Equals(full.TrimEnd('\\', '/'), Root, StringComparison.OrdinalIgnoreCase)) return "";
            if (!SafePathPolicy.IsInside(Root, full)) { why = "that path is outside the granted folder"; return null; }
            return Path.GetRelativePath(Root, full);
        }
        while (p.StartsWith("./", StringComparison.Ordinal) || p.StartsWith(".\\", StringComparison.Ordinal)) p = p[2..];
        return p.TrimEnd('/', '\\');
    }

    /// <summary>Resolves a path inside the folder. <paramref name="mustExist"/> false is used for a file the loop may create.</summary>
    public RepoPath Resolve(string? path, bool directory = false, bool mustExist = true)
    {
        var rel = ToRelative(path, out var why);
        if (rel is null) return new(RepoPathError.Outside, "", path ?? "", why ?? "outside the granted folder");
        string full;
        if (rel.Length == 0)
        {
            if (!directory) return new(RepoPathError.NotAFile, Root, ".", "that is the folder itself, not a file");
            full = Root;
        }
        else
        {
            var r = SafePathPolicy.Resolve(Root, rel);
            if (!r.Allowed)
                return new(r.Refusal == PathRefusal.PathTraversal ? RepoPathError.Outside : RepoPathError.Invalid, "", Display(rel), r.Reason);
            full = r.FullPath;
            // the REAL root (the folder itself may be reached through a link): every existing link on the way must stay inside it
            string real;
            try { real = SafePathPolicy.RealPath(full); }
            catch (Exception) { return new(RepoPathError.Outside, "", Display(rel), "the path goes through a link that could not be resolved"); }
            if (!SafePathPolicy.IsInside(RealRoot, real) && !string.Equals(real.TrimEnd('\\'), RealRoot, StringComparison.OrdinalIgnoreCase))
                return new(RepoPathError.Outside, "", Display(rel), "a link inside the folder points outside it");
            if (IsProtected(rel)) return new(RepoPathError.Protected, "", Display(rel), "version-control internals and Vaani's backups are never read or changed");
        }
        var relDisplay = rel.Length == 0 ? "." : Display(Path.GetRelativePath(Root, full));
        if (directory)
        {
            if (Directory.Exists(full)) return new(RepoPathError.None, full, relDisplay, "");
            return new(File.Exists(full) ? RepoPathError.NotADirectory : RepoPathError.Missing, full, relDisplay, File.Exists(full) ? "that is a file, not a folder" : "no such folder");
        }
        if (Directory.Exists(full)) return new(RepoPathError.NotAFile, full, relDisplay, "that is a folder, not a file");
        if (!File.Exists(full)) return mustExist ? new(RepoPathError.Missing, full, relDisplay, "no such file") : new(RepoPathError.None, full, relDisplay, "");
        try
        {
            var len = new FileInfo(full).Length;
            if (len > MaxFileBytes) return new(RepoPathError.TooLarge, full, relDisplay, $"the file is {len:N0} bytes; the limit is {MaxFileBytes:N0}");
            if (IsBinaryFile(full)) return new(RepoPathError.Binary, full, relDisplay, "a binary file (not text)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(RepoPathError.Missing, full, relDisplay, "the file cannot be read (" + ex.GetType().Name + ")"); }
        return new(RepoPathError.None, full, relDisplay, "");
    }

    /// <summary>True when any segment is a protected name (.git, .hg, .svn, .vaani-backups).</summary>
    public static bool IsProtected(string relative) =>
        relative.Split('/', '\\').Any(s => ProtectedNames.Contains(s, StringComparer.OrdinalIgnoreCase));

    /// <summary>"a/b/c.py" from any relative path.</summary>
    public static string Display(string relative) => relative.Replace('\\', '/');

    /// <summary>The relative display path of a full path inside the root.</summary>
    public string Rel(string full) => string.Equals(full.TrimEnd('\\', '/'), Root, StringComparison.OrdinalIgnoreCase) ? "." : Display(Path.GetRelativePath(Root, full));

    /// <summary>True when the first 8,000 bytes hold a NUL byte (the usual text / binary test).</summary>
    public static bool IsBinaryFile(string full)
    {
        using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buf = new byte[8000];
        var n = fs.Read(buf, 0, buf.Length);
        return IsBinary(buf.AsSpan(0, n));
    }

    public static bool IsBinary(ReadOnlySpan<byte> head) => head.IndexOf((byte)0) >= 0;
}

/// <summary>Which folders may be granted at all. A whole drive, Windows, Program Files, ProgramData, the profile root itself and Vaani's own data are
/// never granted (a project folder below the profile is fine).</summary>
public static class RepoFolderPolicy
{
    public static string? Refusal(string fullFolder, string? vaaniDataRoot = null)
    {
        if (string.IsNullOrWhiteSpace(fullFolder)) return "no folder was given";
        string f;
        try { f = Path.GetFullPath(fullFolder).TrimEnd('\\', '/'); } catch (Exception) { return "not a valid folder path"; }
        if (f.Length <= 3) return "a whole drive cannot be granted";
        foreach (var (folder, name) in SystemFolders())
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            var s = folder.TrimEnd('\\', '/');
            if (string.Equals(f, s, StringComparison.OrdinalIgnoreCase) || SafePathPolicy.IsInside(s, f)) return $"system folders ({name}) cannot be granted";
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');
        if (profile.Length > 0 && string.Equals(f, profile, StringComparison.OrdinalIgnoreCase)) return "the whole user profile cannot be granted; name the project folder";
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var p in new[] { roaming, local, Path.GetDirectoryName(roaming.TrimEnd('\\')) ?? "" })
            if (p.Length > 0 && string.Equals(f, p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return "a whole application data folder cannot be granted; name the project folder";
        // where secrets live: Vaani's own data and Windows' credential / key folders
        foreach (var p in new[] { local.Length > 0 ? Path.Combine(local, "Vaani") : "", roaming.Length > 0 ? Path.Combine(roaming, "Microsoft") : "", local.Length > 0 ? Path.Combine(local, "Microsoft") : "" })
            if (p.Length > 0 && (string.Equals(f, p, StringComparison.OrdinalIgnoreCase) || SafePathPolicy.IsInside(p, f)))
                return "folders that hold keys or app secrets cannot be granted";
        if (vaaniDataRoot is { Length: > 0 } k)
        {
            var kr = Path.GetFullPath(k).TrimEnd('\\', '/');
            if (string.Equals(f, kr, StringComparison.OrdinalIgnoreCase) || SafePathPolicy.IsInside(kr, f) || SafePathPolicy.IsInside(f, kr))
                return "Vaani's own data folder cannot be granted";
        }
        return null;
    }

    private static IEnumerable<(string, string)> SystemFolders()
    {
        yield return (Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Windows");
        yield return (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files");
        yield return (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files (x86)");
        yield return (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProgramData");
    }
}
