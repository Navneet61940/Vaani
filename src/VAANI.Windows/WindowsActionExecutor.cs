using System.Diagnostics;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Security;

namespace VAANI.Windows;

public sealed record WindowsActionOutcome(
    bool Succeeded,
    bool VerifiedByVoe,
    string Action,
    string Evidence);

/// <summary>
/// Safe Windows Action Executor. Every action is authorized by PermissionManager,
/// verified independently via IVoeVerifier (file read-back or live PID), and recorded in AuditLogService.
/// </summary>
public sealed class WindowsActionExecutor
{
    private static readonly HashSet<string> SafeInteractiveApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "notepad", "notepad.exe", "calc", "calc.exe", "mspaint", "mspaint.exe", "explorer", "explorer.exe"
    };

    private readonly PermissionManager _permissions;
    private readonly IVoeVerifier _voe;
    private readonly AuditLogService _audit;

    public WindowsActionExecutor(PermissionManager permissions, IVoeVerifier voe, AuditLogService audit)
    {
        _permissions = permissions;
        _voe = voe;
        _audit = audit;
    }

    public async Task<WindowsActionOutcome> WriteApprovedFileWithVoeAsync(
        string approvedRootDir,
        string relativeFileName,
        string content,
        CancellationToken ct = default)
    {
        var fullRoot = Path.GetFullPath(approvedRootDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var targetPath = Path.GetFullPath(Path.Combine(fullRoot, relativeFileName));

        // Path-traversal guard (enforces trailing separator so sibling prefixes like RepoEvil are blocked)
        if (!targetPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            await _audit.RecordAsync("windows-agent", "file.write", PermissionTier.Level3Execute, "Blocked",
                $"Path traversal blocked: '{relativeFileName}'.", ct).ConfigureAwait(false);
            return new WindowsActionOutcome(false, false, "file.write", "Blocked path traversal outside approved directory.");
        }

        var decision = _permissions.Authorize("windows-agent", $"Write file '{targetPath}'", PermissionTier.Level3Execute);
        if (!decision.Allowed)
        {
            await _audit.RecordAsync("windows-agent", "file.write", PermissionTier.Level3Execute, "Blocked", decision.Reason, ct).ConfigureAwait(false);
            return new WindowsActionOutcome(false, false, "file.write", decision.Reason);
        }

        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(targetPath, content, ct).ConfigureAwait(false);

        // Mandatory VOE read-back verification before claiming success
        var probe = content.Length > 40 ? content[..40] : content;
        var voe = await _voe.VerifyFileReadBackAsync(targetPath, probe, ct).ConfigureAwait(false);
        await _audit.RecordAsync("windows-agent", "file.write", PermissionTier.Level3Execute,
            voe.Verified ? "Verified" : "VerificationFailed", voe.Evidence, ct).ConfigureAwait(false);

        return new WindowsActionOutcome(voe.Verified, voe.Verified, "file.write", voe.Evidence);
    }

    public async Task<WindowsActionOutcome> LaunchSafeAppWithVoeAsync(string executableName, CancellationToken ct = default)
    {
        if (!SafeInteractiveApps.Contains(executableName.Trim()))
        {
            var msg = $"Executable '{executableName}' is not in the safe interactive app allowlist.";
            await _audit.RecordAsync("windows-agent", "app.launch", PermissionTier.Level3Execute, "Blocked", msg, ct).ConfigureAwait(false);
            return new WindowsActionOutcome(false, false, "app.launch", msg);
        }

        var decision = _permissions.Authorize("windows-agent", $"Launch application '{executableName}'", PermissionTier.Level3Execute);
        if (!decision.Allowed)
        {
            await _audit.RecordAsync("windows-agent", "app.launch", PermissionTier.Level3Execute, "Blocked", decision.Reason, ct).ConfigureAwait(false);
            return new WindowsActionOutcome(false, false, "app.launch", decision.Reason);
        }

        using var proc = Process.Start(new ProcessStartInfo { FileName = executableName, UseShellExecute = true });
        if (proc is null)
        {
            return new WindowsActionOutcome(false, false, "app.launch", $"OS failed to start '{executableName}'.");
        }

        var voe = _voe.VerifyProcessRunning(proc.Id);
        await _audit.RecordAsync("windows-agent", "app.launch", PermissionTier.Level3Execute,
            voe.Verified ? "Verified" : "VerificationFailed", voe.Evidence, ct).ConfigureAwait(false);

        return new WindowsActionOutcome(voe.Verified, voe.Verified, "app.launch", voe.Evidence);
    }
}
