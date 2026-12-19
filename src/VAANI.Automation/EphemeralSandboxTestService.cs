using System.Diagnostics;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Automation;

public sealed record SandboxCommandSpec(
    string ToolName,
    string Arguments,
    int TimeoutSeconds = 90);

public sealed record SandboxStepOutcome(
    string Phase, // setup | test
    string Command,
    bool Succeeded,
    int ExitCode,
    string StdOut,
    string StdErr,
    long ElapsedMs);

public sealed record SandboxRunReport(
    string SandboxId,
    bool AllTestsPassed,
    bool EnvironmentCleaned,
    int FilesCopiedIntoSandbox,
    int FilesRemovedOnCleanup,
    IReadOnlyList<SandboxStepOutcome> Steps,
    long TotalElapsedMs,
    string Summary);

/// <summary>
/// Ephemeral Sandbox Environment &amp; Clean-Teardown Test Runner for VAANI.
/// Creates an isolated temporary workspace (stripping secrets &amp; build artifacts),
/// sets isolated environment variables, runs allowlisted setup &amp; test commands under
/// PermissionManager + process-tree timeout guards, and GUARANTEES post-test cleanup
/// of all unnecessary/temporary sandbox files with verification and SHA-256 audit logging.
/// </summary>
public sealed class EphemeralSandboxTestService
{
    /// <summary>Fallback used ONLY when no policy is supplied (stand-alone use / unit tests). The host always supplies the user's DevToolPolicy (setting devtools.allowed).</summary>
    private static readonly HashSet<string> LegacyAllowedTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "dotnet", "node", "npm", "npx", "python", "pytest", "cmake", "flutter", "dart"
    };

    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "bin", "obj", "node_modules", ".venv", "__pycache__", "dist", ".vaani-backups", ".vs"
    };

    private static readonly HashSet<string> ExcludedSecretFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".env", "vaaniadmin.txt", "appsettings.local.json"
    };

    private readonly PermissionManager _permissions;
    private readonly NonDestructiveGuard _guard;
    private readonly AuditLogService _audit;
    private readonly string _sandboxBaseRoot;
    private readonly Func<string, (bool Allowed, string Reason)> _toolCheck;

    /// <param name="toolPolicy">The tool allowlist: the host passes DevToolPolicy.FromSetting(devtools.allowed).Check (bare names only, user controlled).
    /// Null = the legacy built-in list (stand-alone use).</param>
    public EphemeralSandboxTestService(
        PermissionManager permissions,
        NonDestructiveGuard guard,
        AuditLogService audit,
        string? sandboxBaseRoot = null,
        Func<string, (bool Allowed, string Reason)>? toolPolicy = null)
    {
        _toolCheck = toolPolicy ?? (t => LegacyAllowedTools.Contains(t) ? (true, "Allowed.") : (false, $"Tool '{t}' is not in the sandbox allowlist."));
        _permissions = permissions;
        _guard = guard;
        _audit = audit;
        _sandboxBaseRoot = string.IsNullOrWhiteSpace(sandboxBaseRoot)
            ? Path.Combine(Path.GetTempPath(), "VaaniSandboxes")
            : Path.GetFullPath(sandboxBaseRoot);
    }

    public async Task<SandboxRunReport> RunInCleanSandboxAsync(
        string? sourceWorkspaceDir,
        IReadOnlyDictionary<string, string>? seedFiles,
        IReadOnlyList<SandboxCommandSpec>? setupCommands,
        IReadOnlyList<SandboxCommandSpec> testCommands,
        IReadOnlyDictionary<string, string>? extraEnvVars = null,
        CancellationToken ct = default)
    {
        var totalSw = Stopwatch.StartNew();
        var sandboxId = $"sbx-{Guid.NewGuid():N}"[..16];
        var sandboxDir = Path.Combine(_sandboxBaseRoot, sandboxId);
        var sandboxTempDir = Path.Combine(sandboxDir, ".tmp");
        var steps = new List<SandboxStepOutcome>();
        int copiedFiles = 0;
        int removedFiles = 0;
        bool cleaned = false;

        Directory.CreateDirectory(sandboxDir);
        Directory.CreateDirectory(sandboxTempDir);

        try
        {
            // 1. Carefully copy clean source workspace (excluding secrets, .git, bin/obj, node_modules)
            if (!string.IsNullOrWhiteSpace(sourceWorkspaceDir) && Directory.Exists(sourceWorkspaceDir))
            {
                copiedFiles += CopyCleanWorkspace(sourceWorkspaceDir, sandboxDir);
            }

            // 2. Write any explicit sandbox seed files (sibling-safe path check)
            if (seedFiles is not null)
            {
                var rootWithSep = Path.GetFullPath(sandboxDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                foreach (var kv in seedFiles)
                {
                    var dest = Path.GetFullPath(Path.Combine(rootWithSep, kv.Key));
                    if (!dest.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                    {
                        steps.Add(new SandboxStepOutcome("setup", $"seed:{kv.Key}", false, -1, "", "Blocked path traversal in sandbox seed file.", 0));
                        continue;
                    }
                    var parent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                    await File.WriteAllTextAsync(dest, kv.Value, ct).ConfigureAwait(false);
                    copiedFiles++;
                }
            }

            // 3. Build isolated environment variable map
            var envVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["VAANI_SANDBOX"] = "1",
                ["VAANI_SANDBOX_ID"] = sandboxId,
                ["VAANI_SANDBOX_ROOT"] = sandboxDir,
                ["TEMP"] = sandboxTempDir,
                ["TMP"] = sandboxTempDir,
                ["PYTHONDONTWRITEBYTECODE"] = "1",
                ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
            };
            if (extraEnvVars is not null)
            {
                foreach (var kv in extraEnvVars) envVars[kv.Key] = kv.Value;
            }

            // 4. Execute setup commands carefully
            bool setupFailed = false;
            if (setupCommands is not null)
            {
                foreach (var cmd in setupCommands)
                {
                    var outcome = await ExecuteGuardedCommandAsync("setup", sandboxDir, cmd, envVars, ct).ConfigureAwait(false);
                    steps.Add(outcome);
                    if (!outcome.Succeeded)
                    {
                        setupFailed = true;
                        break;
                    }
                }
            }

            // 5. Execute test commands if setup succeeded
            if (!setupFailed)
            {
                foreach (var cmd in testCommands)
                {
                    var outcome = await ExecuteGuardedCommandAsync("test", sandboxDir, cmd, envVars, ct).ConfigureAwait(false);
                    steps.Add(outcome);
                }
            }
        }
        finally
        {
            // 6. GUARANTEED CLEANUP: count & remove ALL temporary/unnecessary sandbox files
            try
            {
                if (Directory.Exists(sandboxDir))
                {
                    removedFiles = Directory.EnumerateFiles(sandboxDir, "*", SearchOption.AllDirectories).Count();
                    Directory.Delete(sandboxDir, recursive: true);
                }
                cleaned = !Directory.Exists(sandboxDir);
            }
            catch
            {
                cleaned = !Directory.Exists(sandboxDir);
            }
        }

        totalSw.Stop();
        var testSteps = steps.Where(s => s.Phase == "test").ToList();
        var allPassed = testSteps.Count > 0 && steps.All(s => s.Succeeded);
        var summary = $"Sandbox '{sandboxId}': {(allPassed ? "ALL TESTS PASSED" : "FAILED")} ({testSteps.Count(s => s.Succeeded)}/{testSteps.Count} test cmds passed, {copiedFiles} files staged, {removedFiles} files cleaned, clean={cleaned}) in {totalSw.ElapsedMilliseconds}ms.";

        await _audit.RecordAsync("sandbox-runner", "sandbox.runAndClean", PermissionTier.Level3Execute,
            allPassed && cleaned ? "Completed" : "Failed", summary, ct).ConfigureAwait(false);

        return new SandboxRunReport(sandboxId, allPassed, cleaned, copiedFiles, removedFiles, steps, totalSw.ElapsedMilliseconds, summary);
    }

    /// <summary>Wave 7 (EXB-27): the tool allowlist decision for <paramref name="tool"/> (the same check every command passes),
    /// so a caller can report a refused tool as a policy refusal before starting a run.</summary>
    public (bool Allowed, string Reason) CheckTool(string? tool) => _toolCheck((tool ?? string.Empty).Trim());

    private async Task<SandboxStepOutcome> ExecuteGuardedCommandAsync(
        string phase,
        string workingDir,
        SandboxCommandSpec spec,
        IReadOnlyDictionary<string, string> envVars,
        CancellationToken ct)
    {
        var tool = (spec.ToolName ?? "").Trim();
        var args = spec.Arguments ?? "";
        var cmdText = $"{tool} {args}".Trim();

        var toolDecision = _toolCheck(tool);
        if (!toolDecision.Allowed)
        {
            return new SandboxStepOutcome(phase, cmdText, false, -1, "", toolDecision.Reason, 0);
        }

        var ndg = _guard.EvaluateInput(cmdText);
        if (ndg.IsBlocked)
        {
            return new SandboxStepOutcome(phase, cmdText, false, -1, "", $"Blocked by Non-Destructive Guard: {ndg.Reason}", 0);
        }

        var decision = _permissions.Authorize("sandbox-runner", $"Sandbox {phase}: {cmdText}", PermissionTier.Level3Execute);
        if (!decision.Allowed)
        {
            return new SandboxStepOutcome(phase, cmdText, false, -1, "", decision.Reason, 0);
        }

        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo
        {
            FileName = tool,
            Arguments = args,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var kv in envVars) psi.Environment[kv.Key] = kv.Value;

        using var proc = Process.Start(psi);
        if (proc is null)
            return new SandboxStepOutcome(phase, cmdText, false, -1, "", "Failed to start sandbox process.", 0);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(spec.TimeoutSeconds, 5, 300)));

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            sw.Stop();
            return new SandboxStepOutcome(phase, cmdText, false, -1, "", "Sandbox command timed out or was cancelled (process tree terminated).", sw.ElapsedMilliseconds);
        }

        sw.Stop();
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new SandboxStepOutcome(phase, cmdText, proc.ExitCode == 0, proc.ExitCode, stdout, stderr, sw.ElapsedMilliseconds);
    }

    private static int CopyCleanWorkspace(string sourceDir, string destDir)
    {
        int count = 0;
        var srcFull = Path.GetFullPath(sourceDir);
        foreach (var file in Directory.EnumerateFiles(srcFull, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(srcFull, file);
            var segments = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (segments.Any(s => ExcludedDirectories.Contains(s))) continue;
            var name = Path.GetFileName(file);
            if (ExcludedSecretFiles.Contains(name) || name.StartsWith("apikey-", StringComparison.OrdinalIgnoreCase)) continue;

            var destPath = Path.Combine(destDir, rel);
            var parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            File.Copy(file, destPath, overwrite: true);
            count++;
        }
        return count;
    }
}
