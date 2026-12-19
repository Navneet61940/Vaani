using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Security;

namespace VAANI.Agents;

public sealed record CodingEditOutcome(
    bool Succeeded,
    bool VerifiedByVoe,
    string TargetPath,
    string? BackupPath,
    string Evidence);

/// <summary>
/// Repository-aware Coding Assistant with mandatory pre-edit backup,
/// Level 4 explicit-approval gate via PermissionManager, path-traversal guard,
/// VOE read-back verification, and SHA-256 audit logging.
/// </summary>
public sealed class CodingAssistantService
{
    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".xaml", ".js", ".mjs", ".ts", ".tsx", ".py", ".cpp", ".c", ".h", ".hpp",
        ".dart", ".kt", ".swift", ".yaml", ".yml", ".html", ".css", ".json", ".md", ".csproj", ".sln"
    };

    private readonly PermissionManager _permissions;
    private readonly IVoeVerifier _voe;
    private readonly AuditLogService _audit;

    public CodingAssistantService(PermissionManager permissions, IVoeVerifier voe, AuditLogService audit)
    {
        _permissions = permissions;
        _voe = voe;
        _audit = audit;
    }

    public IReadOnlyList<string> ListRepositoryFiles(string repoRoot, int maxFiles = 200)
    {
        if (!Directory.Exists(repoRoot)) return Array.Empty<string>();
        var fullRoot = Path.GetFullPath(repoRoot);
        return Directory.EnumerateFiles(fullRoot, "*.*", SearchOption.AllDirectories)
            .Where(f => CodeExtensions.Contains(Path.GetExtension(f)))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}"))
            .Take(maxFiles)
            .Select(f => Path.GetRelativePath(fullRoot, f))
            .ToList();
    }

    public async Task<CodingEditOutcome> ApplyApprovedEditWithBackupAsync(
        string repoRoot,
        string relativePath,
        string newContent,
        bool explicitUserApproved,
        CancellationToken ct = default,
        string? secondaryPin = null)
    {
        var fullRootTrimmed = Path.GetFullPath(repoRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullRoot = fullRootTrimmed + Path.DirectorySeparatorChar;
        var targetPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath));

        if (!targetPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            await _audit.RecordAsync("coding-agent", "code.edit", PermissionTier.Level4Sensitive, "Blocked",
                $"Blocked path traversal edit: '{relativePath}'.", ct).ConfigureAwait(false);
            return new CodingEditOutcome(false, false, targetPath, null, "Blocked path traversal outside repository root.");
        }

        var decision = _permissions.Authorize(
            "coding-agent",
            $"Modify repository file '{relativePath}' with pre-edit backup",
            PermissionTier.Level4Sensitive,
            explicitUserConfirmed: explicitUserApproved,
            isVoiceInput: false,
            asrConfidence: null,
            secondaryPin: secondaryPin);

        if (!decision.Allowed)
        {
            await _audit.RecordAsync("coding-agent", "code.edit", PermissionTier.Level4Sensitive, "Blocked",
                decision.Reason, ct).ConfigureAwait(false);
            return new CodingEditOutcome(false, false, targetPath, null, decision.Reason);
        }

        string? backupPath = null;
        if (File.Exists(targetPath))
        {
            var backupDir = Path.Combine(fullRootTrimmed, ".vaani-backups");
            Directory.CreateDirectory(backupDir);
            backupPath = Path.Combine(backupDir, $"{Path.GetFileName(targetPath)}.{DateTime.UtcNow:yyyyMMddHHmmssfff}.bak");
            File.Copy(targetPath, backupPath, overwrite: true);
        }

        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(targetPath, newContent, ct).ConfigureAwait(false);

        var probe = newContent.Length > 40 ? newContent[..40] : newContent;
        var voe = await _voe.VerifyFileReadBackAsync(targetPath, probe, ct).ConfigureAwait(false);
        await _audit.RecordAsync("coding-agent", "code.edit", PermissionTier.Level4Sensitive,
            voe.Verified ? "Verified" : "VerificationFailed",
            $"Edited '{relativePath}' (backup: {backupPath ?? "new file"}). {voe.Evidence}", ct).ConfigureAwait(false);

        return new CodingEditOutcome(voe.Verified, voe.Verified, targetPath, backupPath, voe.Evidence);
    }

    // ------------------------------------------------------------------ RF 2026-12-14: exact search-replace for the repo-fix loop

    /// <summary>Replaces <paramref name="oldText"/> (which must occur EXACTLY once) by <paramref name="newText"/> in a file inside
    /// <paramref name="repoRoot"/>, or creates a NEW file when <paramref name="oldText"/> is empty and the file does not exist. Safety, in order:
    /// confinement through <see cref="SafePathPolicy"/> (traversal, absolute paths, ADS, device names, junctions / symlinks out), version-control
    /// folders refused, Level-3 authorisation (<paramref name="explicitUserApproved"/> = the person's yes to the folder grant; the kill switch and the
    /// guard still apply), size / binary / UTF-8 checks, a backup of the original under <paramref name="backupRoot"/> (which must be OUTSIDE the
    /// folder), a byte-for-byte read-back plus the VOE read-back; a mismatch restores the backup. Every outcome is audited. Never deletes a file.</summary>
    public async Task<ExactEditOutcome> ApplyExactReplaceAsync(string repoRoot, string relativePath, string oldText, string newText, string backupRoot,
        bool explicitUserApproved, CancellationToken ct = default)
    {
        oldText ??= "";
        newText ??= "";
        var rel = (relativePath ?? "").Replace('/', Path.DirectorySeparatorChar);
        var safe = SafePathPolicy.Resolve(repoRoot, rel);
        if (!safe.Allowed)
            return await RefuseAsync(safe.Refusal == PathRefusal.PathTraversal ? ExactEditCode.Outside : ExactEditCode.Invalid, rel, "refused: " + safe.Reason, ct, blocked: true).ConfigureAwait(false);
        string realRoot;
        try { realRoot = SafePathPolicy.RealPath(Path.GetFullPath(repoRoot).TrimEnd('\\', '/')); }
        catch (Exception) { return await RefuseAsync(ExactEditCode.Outside, rel, "refused: the folder could not be resolved", ct).ConfigureAwait(false); }
        if (!SafePathPolicy.IsInside(realRoot, SafePathPolicy.RealPath(safe.FullPath)))
            return await RefuseAsync(ExactEditCode.Outside, rel, "refused: a link inside the folder points outside it", ct).ConfigureAwait(false);
        if (VAANI.Agents.RepoFix.RepoScope.IsProtected(rel))
            return await RefuseAsync(ExactEditCode.Protected, rel, "refused: version-control internals and backups are never changed", ct).ConfigureAwait(false);
        var fullBackupRoot = Path.GetFullPath(backupRoot ?? "").TrimEnd('\\', '/');
        var fullRoot = Path.GetFullPath(repoRoot).TrimEnd('\\', '/');
        if (string.IsNullOrWhiteSpace(backupRoot) || SafePathPolicy.IsInside(fullRoot, fullBackupRoot) || string.Equals(fullRoot, fullBackupRoot, StringComparison.OrdinalIgnoreCase))
            return await RefuseAsync(ExactEditCode.Invalid, rel, "refused: the backup folder must be outside the granted folder", ct).ConfigureAwait(false);

        var display = rel.Replace('\\', '/');
        var decision = _permissions.Authorize("coding-agent", $"Edit the file '{display}' inside the folder the person granted (exact text replace, backup kept)",
            PermissionTier.Level3Execute, explicitUserConfirmed: explicitUserApproved, isVoiceInput: false, asrConfidence: null);
        if (!decision.Allowed)
            return await RefuseAsync(ExactEditCode.NotAllowed, rel, "refused: " + decision.Reason, ct).ConfigureAwait(false);

        var target = safe.FullPath;
        var exists = File.Exists(target);
        if (Directory.Exists(target)) return await RefuseAsync(ExactEditCode.Invalid, rel, "that is a folder, not a file", ct).ConfigureAwait(false);
        byte[] before = Array.Empty<byte>();
        string expectedText;
        int line;
        var bom = false;
        var created = false;
        if (!exists)
        {
            if (oldText.Length != 0) return await RefuseAsync(ExactEditCode.Missing, rel, "the file does not exist (to create a new file, give an empty old text)", ct).ConfigureAwait(false);
            expectedText = newText;
            line = 1;
            created = true;
        }
        else
        {
            if (oldText.Length == 0) return await RefuseAsync(ExactEditCode.Invalid, rel, "the old text is empty; it must be the exact current text to replace (a new file needs a path that does not exist yet)", ct).ConfigureAwait(false);
            var info = new FileInfo(target);
            if (info.Length > MaxEditBytes) return await RefuseAsync(ExactEditCode.Invalid, rel, $"the file is too large to edit ({info.Length:N0} bytes)", ct).ConfigureAwait(false);
            before = await File.ReadAllBytesAsync(target, ct).ConfigureAwait(false);
            if (Array.IndexOf(before, (byte)0, 0, Math.Min(before.Length, 8000)) >= 0) return await RefuseAsync(ExactEditCode.Invalid, rel, "a binary file cannot be edited", ct).ConfigureAwait(false);
            bom = before.Length >= 3 && before[0] == 0xEF && before[1] == 0xBB && before[2] == 0xBF;
            string current;
            try { current = StrictUtf8.GetString(before, bom ? 3 : 0, before.Length - (bom ? 3 : 0)); }
            catch (System.Text.DecoderFallbackException) { return await RefuseAsync(ExactEditCode.Invalid, rel, "the file is not UTF-8 text, so it is not changed", ct).ConfigureAwait(false); }
            // the file's own line endings are kept: the model's "\n" text is matched and written in the file's style
            var nl = current.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var oldN = ToNewlines(oldText, nl);
            var newN = ToNewlines(newText, nl);
            var count = CountOccurrences(current, oldN);
            if (count == 0)
                return await RefuseAsync(ExactEditCode.NotFound, rel, "the old text was not found exactly" + NearHint(current, oldN), ct).ConfigureAwait(false);
            if (count > 1)
                return await RefuseAsync(ExactEditCode.Ambiguous, rel, $"the old text occurs {count} times (at lines {string.Join(", ", LinesOf(current, oldN).Take(6))}); include more surrounding lines so it is unique", ct).ConfigureAwait(false);
            var at = current.IndexOf(oldN, StringComparison.Ordinal);
            line = 1 + CountOccurrences(current[..at], "\n");
            expectedText = string.Concat(current.AsSpan(0, at), newN, current.AsSpan(at + oldN.Length));
            if (expectedText == current) return await RefuseAsync(ExactEditCode.NoChange, rel, "the new text is the same as the old text: nothing to change", ct).ConfigureAwait(false);
        }

        var expected = bom ? [0xEF, 0xBB, 0xBF, .. StrictUtf8.GetBytes(expectedText)] : StrictUtf8.GetBytes(expectedText);
        if (expected.Length > MaxEditBytes) return await RefuseAsync(ExactEditCode.Invalid, rel, "the result would be too large", ct).ConfigureAwait(false);

        // backup FIRST, outside the folder: the original of each file is kept once (<backup>\<rel>.orig); later edits keep numbered copies
        string? backupPath = null;
        try
        {
            if (exists)
            {
                var b = Path.GetFullPath(Path.Combine(fullBackupRoot, rel + ".orig"));
                if (!SafePathPolicy.IsInside(fullBackupRoot, b)) return await RefuseAsync(ExactEditCode.Invalid, rel, "refused: backup path", ct).ConfigureAwait(false);
                if (File.Exists(b))
                {
                    var n = 1;
                    while (File.Exists(Path.Combine(fullBackupRoot, rel + "." + n + ".bak"))) n++;
                    b = Path.Combine(fullBackupRoot, rel + "." + n + ".bak");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(b)!);
                await File.WriteAllBytesAsync(b, before, ct).ConfigureAwait(false);
                if (!(await File.ReadAllBytesAsync(b, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(before))
                    return await RefuseAsync(ExactEditCode.WriteFailed, rel, "the backup could not be verified, so the file was not changed", ct).ConfigureAwait(false);
                backupPath = b;
            }
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(target, expected, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return await RefuseAsync(ExactEditCode.WriteFailed, rel, "the file could not be written (" + ex.GetType().Name + ")", ct).ConfigureAwait(false);
        }

        // read-back: the whole file must be exactly what was meant (plus the VOE read-back of the existing engine)
        var after = await File.ReadAllBytesAsync(target, CancellationToken.None).ConfigureAwait(false);
        var probe = newText.Trim().Split('\n')[0].TrimEnd('\r');
        var voe = await _voe.VerifyFileReadBackAsync(target, probe.Length > 0 ? ToNewlines(probe, "\n") : null, CancellationToken.None).ConfigureAwait(false);
        var same = after.AsSpan().SequenceEqual(expected);
        if (!same || !voe.Verified)
        {
            try
            {
                if (backupPath is not null) File.Copy(backupPath, target, overwrite: true);
                else if (created) { /* a file we created but could not verify is left for the person to see; never deleted (no-deletes rule) */ }
            }
            catch (Exception) { }
            await _audit.RecordAsync("coding-agent", "code.edit", PermissionTier.Level3Execute, "VerificationFailed",
                $"Edit of '{display}' did not read back ({voe.Evidence}); original restored from {backupPath ?? "(new file)"}.", ct).ConfigureAwait(false);
            return new ExactEditOutcome(false, ExactEditCode.ReadBackFailed, "the file did not read back as written; the original was put back", backupPath, line, created);
        }
        await _audit.RecordAsync("coding-agent", "code.edit", PermissionTier.Level3Execute, "Verified",
            $"{(created ? "Created" : "Edited")} '{display}' at line {line} (backup: {backupPath ?? "new file"}). Read back byte-for-byte. {voe.Evidence}", ct).ConfigureAwait(false);
        return new ExactEditOutcome(true, ExactEditCode.Ok, created ? $"created {display} and read it back" : $"replaced the text at line {line} and read the file back", backupPath, line, created);
    }

    /// <summary>Largest file the exact-replace edit touches.</summary>
    public const int MaxEditBytes = 5_000_000;

    private static readonly System.Text.UTF8Encoding StrictUtf8 = new(false, true);

    private async Task<ExactEditOutcome> RefuseAsync(ExactEditCode code, string rel, string detail, CancellationToken ct, bool blocked = false)
    {
        try
        {
            await _audit.RecordAsync("coding-agent", "code.edit", PermissionTier.Level3Execute, blocked || code is ExactEditCode.Outside or ExactEditCode.Protected or ExactEditCode.NotAllowed ? "Blocked" : "NotApplied",
                $"'{rel.Replace('\\', '/')}': {detail}", ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        return new ExactEditOutcome(false, code, detail, null, 0, false);
    }

    public static string ToNewlines(string s, string nl) => s.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", nl);

    public static int CountOccurrences(string text, string part)
    {
        if (part.Length == 0) return 0;
        var n = 0;
        var i = 0;
        while ((i = text.IndexOf(part, i, StringComparison.Ordinal)) >= 0) { n++; i += part.Length; }
        return n;
    }

    private static IEnumerable<int> LinesOf(string text, string part)
    {
        var i = 0;
        while ((i = text.IndexOf(part, i, StringComparison.Ordinal)) >= 0)
        {
            yield return 1 + CountOccurrences(text[..i], "\n");
            i += part.Length;
        }
    }

    /// <summary>A hint for a near miss (never applied): the same text ignoring trailing spaces / indentation, or the line of its first line.</summary>
    private static string NearHint(string current, string oldN)
    {
        static string Norm(string s) => string.Join("\n", s.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()));
        var lines = current.Replace("\r\n", "\n").Split('\n');
        var oldLines = oldN.Replace("\r\n", "\n").Split('\n');
        var first = oldLines.FirstOrDefault(l => l.Trim().Length > 0)?.Trim();
        if (first is null) return "";
        var normOld = Norm(oldN);
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim() != first) continue;
            var window = string.Join("\n", lines.Skip(i).Take(oldLines.Length));
            if (Norm(window) == normOld) return $"; the same text with DIFFERENT spaces / indentation is at line {i + 1}: read_file it again and copy it exactly";
            return $"; its first line appears at line {i + 1} but the following lines differ: read_file that part again and copy it exactly";
        }
        return "; read_file the part you want to change and copy the lines exactly (without the 'N| ' prefixes)";
    }
}

/// <summary>Typed result of <see cref="CodingAssistantService.ApplyExactReplaceAsync"/>.</summary>
public enum ExactEditCode { Ok, Outside, Protected, Invalid, NotAllowed, Missing, NotFound, Ambiguous, NoChange, WriteFailed, ReadBackFailed }

/// <summary><see cref="Line"/> = first changed line (1-based); <see cref="BackupPath"/> = where the original is kept (null for a new file).</summary>
public sealed record ExactEditOutcome(bool Succeeded, ExactEditCode Code, string Detail, string? BackupPath, int Line, bool Created);
