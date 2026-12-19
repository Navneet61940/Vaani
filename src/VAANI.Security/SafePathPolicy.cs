// Wave 7 (EXB-03 / EXB-04 / EXB-05 / EXB-06): one place that decides whether a relative path the assistant was asked to write is
// safe inside an approved root. Used by VAANI.App DocumentService (up-front typed refusal) and again by the
// ProfessionalDocumentStudioService right before it writes (defence in depth).
//  - NUL / control characters, over-long paths and segments -> InvalidInput (never an exception)
//  - absolute, UNC, device ("\\?\", "\\.\", "\??\") paths and ".." segments -> PathTraversal
//  - a ':' in a relative path (NTFS alternate data stream "note.csv:secret", or a drive) -> InvalidInput
//  - reserved DOS device names in any segment (CON, PRN, AUX, NUL, COM0-9, LPT0-9, CONIN$, CONOUT$, CLOCK$; also with an
//    extension or trailing dots / spaces, e.g. "nul.csv", "CON .txt") -> InvalidInput
//  - the final REAL path (every existing reparse point / junction / symlink on the way resolved) must stay inside the real
//    root, so a junction inside the root cannot carry a write outside it -> PathTraversal
namespace VAANI.Security;

/// <summary>Why a path was refused.</summary>
public enum PathRefusal
{
    None = 0,
    InvalidInput,
    PathTraversal,
}

/// <summary>Result of <see cref="SafePathPolicy.Resolve"/>: the full target path when allowed, otherwise a typed refusal with
/// the reason in English, Hindi and Hinglish.</summary>
public sealed record SafePathResult(PathRefusal Refusal, string FullPath, string Reason, string ReasonHindi, string ReasonHinglish)
{
    public bool Allowed => Refusal == PathRefusal.None;
}

/// <summary>Validates a relative path against an approved root (see file header).</summary>
public static class SafePathPolicy
{
    /// <summary>Longest relative path accepted (characters).</summary>
    public const int MaxRelativeLength = 1024;

    /// <summary>Longest single file / folder name accepted (NTFS limit).</summary>
    public const int MaxSegmentLength = 255;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "CLOCK$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>Checks <paramref name="relativePath"/> against <paramref name="root"/>. Never throws for any input string.</summary>
    public static SafePathResult Resolve(string root, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(root)) return Invalid("", "The approved root folder is not set.", "स्वीकृत रूट फ़ोल्डर सेट नहीं है।", "Approved root folder set nahi hai.");
        if (string.IsNullOrWhiteSpace(relativePath)) return Invalid("", "The file name is empty.", "फ़ाइल का नाम खाली है।", "File ka naam khaali hai.");
        var rel = relativePath;

        foreach (var c in rel)
            if (char.IsControl(c))
                return Invalid("", "The file name contains a control character (such as NUL).", "फ़ाइल के नाम में एक नियंत्रण अक्षर (जैसे NUL) है।", "File ke naam mein control character (jaise NUL) hai.");
        if (rel.Length > MaxRelativeLength)
            return Invalid("", $"The path is too long ({rel.Length} characters; the limit is {MaxRelativeLength}).",
                $"पाथ बहुत लंबा है ({rel.Length} अक्षर; सीमा {MaxRelativeLength} है)।", $"Path bahut lamba hai ({rel.Length} characters; limit {MaxRelativeLength} hai).");

        if (Path.IsPathRooted(rel) || rel.StartsWith(@"\\", StringComparison.Ordinal) || rel.StartsWith("//", StringComparison.Ordinal)
            || rel.StartsWith(@"\??\", StringComparison.Ordinal) || rel.StartsWith("/??/", StringComparison.Ordinal))
            return Traversal("", "Absolute, network and device paths are not allowed; give a name inside the approved folder.");

        var segments = rel.Split('/', '\\');
        foreach (var seg in segments)
        {
            if (seg == "..") return Traversal("", "Blocked path traversal outside approved document root.");
            if (seg.Length > MaxSegmentLength)
                return Invalid("", $"A file or folder name is too long ({seg.Length} characters; the limit is {MaxSegmentLength}).",
                    $"फ़ाइल या फ़ोल्डर का नाम बहुत लंबा है ({seg.Length} अक्षर; सीमा {MaxSegmentLength} है)।",
                    $"File ya folder ka naam bahut lamba hai ({seg.Length} characters; limit {MaxSegmentLength} hai).");
            if (IsReservedDeviceName(seg))
                return Invalid("", $"'{seg}' is a reserved Windows device name and cannot be used as a file or folder name.",
                    $"'{seg}' Windows का आरक्षित डिवाइस नाम है, इसे फ़ाइल या फ़ोल्डर के नाम के रूप में इस्तेमाल नहीं किया जा सकता।",
                    $"'{seg}' Windows ka reserved device naam hai, ise file ya folder ke naam ki tarah use nahi kar sakte.");
        }

        if (rel.Contains(':'))
            return Invalid("", "A ':' is not allowed in a file name (it would write a hidden NTFS data stream).",
                "फ़ाइल के नाम में ':' की अनुमति नहीं है (इससे एक छिपी NTFS डेटा स्ट्रीम लिखी जाती)।",
                "File ke naam mein ':' allowed nahi hai (isse ek chhupi NTFS data stream likhi jaati).");

        string rootFull, target;
        try
        {
            rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            target = Path.GetFullPath(Path.Combine(rootFull + Path.DirectorySeparatorChar, rel));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return Invalid("", "The path is not a valid file name.", "यह पाथ एक मान्य फ़ाइल नाम नहीं है।", "Yeh path ek valid file naam nahi hai.");
        }

        if (!IsInside(rootFull, target)) return Traversal(target, "Blocked path traversal outside approved document root.");

        // Final real path: a junction / symlink anywhere on the way must not lead outside the (real) root.
        string realRoot, realTarget;
        try
        {
            realRoot = RealPath(rootFull);
            realTarget = RealPath(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Traversal(target, "The path goes through a link that could not be resolved; refused.");
        }
        if (!IsInside(realRoot, realTarget))
            return Traversal(target, "Blocked: a link (junction or symbolic link) inside the approved folder points outside it.");

        return new SafePathResult(PathRefusal.None, target, "", "", "");
    }

    /// <summary>True when a single path segment is a reserved DOS device name, with or without an extension or trailing dots /
    /// spaces ("CON", "nul.csv", "COM1 .txt", "CONOUT$.csv").</summary>
    public static bool IsReservedDeviceName(string segment)
    {
        if (string.IsNullOrEmpty(segment)) return false;
        var name = segment.TrimEnd('.', ' ');
        var dot = name.IndexOf('.');
        if (dot >= 0) name = name[..dot];
        name = name.TrimEnd(' ');
        return ReservedNames.Contains(name);
    }

    /// <summary>True when <paramref name="candidate"/> is strictly inside <paramref name="root"/> (both already full paths).</summary>
    public static bool IsInside(string root, string candidate)
    {
        var r = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return candidate.StartsWith(r, StringComparison.OrdinalIgnoreCase) && candidate.Length > r.Length;
    }

    /// <summary>Resolves every existing reparse point (junction / symlink) on <paramref name="fullPath"/> to its final target;
    /// the part of the path that does not exist yet is appended unchanged.</summary>
    public static string RealPath(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        var current = root;
        var rest = fullPath[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < rest.Length; i++)
        {
            var next = Path.Combine(current, rest[i]);
            FileSystemInfo? info = Directory.Exists(next) ? new DirectoryInfo(next) : File.Exists(next) ? new FileInfo(next) : null;
            if (info is null)
            {
                // nothing more exists on disk: the remaining segments are plain names
                return Path.Combine([current, .. rest[i..]]);
            }
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                var final = info.ResolveLinkTarget(returnFinalTarget: true);
                if (final is not null) next = Path.GetFullPath(final.FullName);
            }
            current = next;
        }
        return current;
    }

    private static SafePathResult Invalid(string path, string en, string hi, string hing) => new(PathRefusal.InvalidInput, path, en, hi, hing);

    private static SafePathResult Traversal(string path, string en) => new(PathRefusal.PathTraversal, path, en,
        "स्वीकृत फ़ोल्डर के बाहर लिखना रोका गया।", "Approved folder ke bahar likhna roka gaya.");
}
