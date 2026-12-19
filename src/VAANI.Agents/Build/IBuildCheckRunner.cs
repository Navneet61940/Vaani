using System.ComponentModel;
using System.Diagnostics;

namespace VAANI.Agents.Build;

/// <summary>Honest, typed outcome of a build/syntax check. ToolMissing is never reported as a pass.</summary>
/// NotAllowed = the tool is not in the user's dev-tool allowlist (setting 'devtools.allowed'); nothing was located or launched.
public enum BuildCheckStatus { Passed, Failed, ToolMissing, NotAllowed }

/// <param name="FullParse">true only when the project's own toolchain parsed/built the files; false for the native structural check.</param>
public sealed record BuildCheckResult(
    BuildCheckStatus Status,
    string Method,
    bool FullParse,
    IReadOnlyList<string> Issues,
    string Detail)
{
    public bool Succeeded => Status == BuildCheckStatus.Passed;
}

/// <summary>Which developer tools exist on the user's machine (PATH lookup only; nothing is bundled or assumed).</summary>
public sealed record ToolAvailability(IReadOnlyDictionary<string, string?> Paths)
{
    public bool Has(string tool) => Paths.TryGetValue(tool, out var p) && p is not null;
}

public interface IToolLocator
{
    /// <summary>Full path of the tool on PATH, or null when not installed.</summary>
    string? Find(string tool);
}

public sealed class PathToolLocator : IToolLocator
{
    public string? Find(string tool)
    {
        if (string.IsNullOrWhiteSpace(tool)) return null;
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var exts = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';', StringSplitOptions.RemoveEmptyEntries)
            : new[] { string.Empty };
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in exts)
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), tool + ext);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
        }
        return null;
    }
}

public sealed record ToolProcessResult(int ExitCode, string StdOut, string StdErr);

/// <summary>Runs an external tool. Injected so tests never start real processes.</summary>
public interface IToolProcessRunner
{
    Task<ToolProcessResult> RunAsync(string exePath, string arguments, string workingDir, CancellationToken ct);
}

public sealed class SystemToolProcessRunner : IToolProcessRunner
{
    public async Task<ToolProcessResult> RunAsync(string exePath, string arguments, string workingDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start " + exePath);
        var o = proc.StandardOutput.ReadToEndAsync(ct);
        var e = proc.StandardError.ReadToEndAsync(ct);
        try { await proc.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        return new ToolProcessResult(proc.ExitCode, await o.ConfigureAwait(false), await e.ConfigureAwait(false));
    }
}

/// <summary>Checks generated project files. Implementations must be honest: missing tools are ToolMissing, never a silent pass.</summary>
public interface IBuildCheckRunner
{
    /// <summary>Detect dotnet, node, python, npm on this machine.</summary>
    ToolAvailability DetectTools();

    /// <summary>Syntax-check generated files (relative to <paramref name="workingDir"/>): JS/MJS/CJS, HTML, CSS.</summary>
    Task<BuildCheckResult> CheckFilesAsync(string workingDir, IReadOnlyList<string> relativeFiles, CancellationToken ct = default);

    /// <summary>Run the project's own toolchain command (e.g. "node", "--check app.js"). ToolMissing when it is not installed.</summary>
    Task<BuildCheckResult> RunToolCheckAsync(string workingDir, string tool, string arguments, CancellationToken ct = default);
}
