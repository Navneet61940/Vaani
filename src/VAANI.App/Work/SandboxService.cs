// Port of legacy sandbox.run
//   the earlier prototype's IpcDispatcher.cs lines 1053-1069
// Legacy: RunInCleanSandboxAsync(sourceDir, null, null, [SandboxCommandSpec(tool ?? "node", args ?? "--version")], null)
// on EphemeralSandboxTestService (VAANI.Automation; it re-checks its tool allow-list, NonDestructiveGuard and
// PermissionManager Level3 per command). Added here: the same gate in front, plus path-traversal refusal on sourceDir
// (legacy accepted any directory) via an optional allowed-roots list.
using VAANI.Automation;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.App.Work;

public interface ISandboxBackend
{
    Task<SandboxRunReport> RunAsync(string? sourceDir, SandboxCommandSpec command, CancellationToken ct);

    /// <summary>Wave 7 (EXB-27): the backend's tool allowlist (setting devtools.allowed), asked BEFORE a run so a refused tool is
    /// reported as a policy refusal instead of a failed test run. Backends without a list allow every tool here and still enforce
    /// their own checks inside <see cref="RunAsync"/>.</summary>
    (bool Allowed, string Reason) CheckTool(string tool) => (true, string.Empty);
}

public sealed class EphemeralSandboxBackend : ISandboxBackend
{
    private readonly EphemeralSandboxTestService _runner;
    public EphemeralSandboxBackend(EphemeralSandboxTestService runner) => _runner = runner;
    public Task<SandboxRunReport> RunAsync(string? sourceDir, SandboxCommandSpec command, CancellationToken ct)
        => _runner.RunInCleanSandboxAsync(sourceDir, null, null, [command], null, ct);
    public (bool Allowed, string Reason) CheckTool(string tool) => _runner.CheckTool(tool);
}

public sealed record SandboxRunRequest(
    string? SourceDir,
    string Tool = "node",
    string Arguments = "--version",
    bool ExplicitUserApproved = false,
    string? Pin = null);

public sealed record SandboxRunOutcome(
    bool Succeeded,
    GuardedRefusalKind Refusal,
    SandboxRunReport? Report,
    string Detail);

public sealed class SandboxService
{
    private readonly ISandboxBackend _backend;
    private readonly PermissionManager _permissions;
    private readonly NonDestructiveGuard _guard;
    private readonly IReadOnlyList<string> _allowedSourceRoots;

    /// <param name="allowedSourceRoots">When non-empty, SourceDir must resolve inside one of these roots.</param>
    public SandboxService(ISandboxBackend backend, PermissionManager permissions, NonDestructiveGuard guard, IEnumerable<string>? allowedSourceRoots = null)
    {
        _backend = backend;
        _permissions = permissions;
        _guard = guard;
        _allowedSourceRoots = (allowedSourceRoots ?? []).ToList();
    }

    public async Task<SandboxRunOutcome> RunAsync(SandboxRunRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tool = string.IsNullOrWhiteSpace(request.Tool) ? "node" : request.Tool.Trim();
        var args = request.Arguments ?? "--version";

        if (!string.IsNullOrWhiteSpace(request.SourceDir))
        {
            var full = Path.GetFullPath(request.SourceDir);
            var outside = _allowedSourceRoots.Count > 0 && !_allowedSourceRoots.Any(r => GuardedWorkGate.IsInside(r, full) || string.Equals(Path.GetFullPath(r).TrimEnd('\\', '/'), full.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
            if (GuardedWorkGate.HasParentSegment(request.SourceDir) || outside)
                return new(false, GuardedRefusalKind.PathTraversal, null, "Blocked sandbox source directory outside the approved roots.");
        }

        // Wave 7 (EXB-27): a tool outside the user's allowlist is a policy refusal, said as such (not "BackendFailed ... 0/1 passed").
        var toolDecision = _backend.CheckTool(tool);
        if (!toolDecision.Allowed)
            return new(false, GuardedRefusalKind.PermissionDenied, null, ToolNotAllowed(tool, toolDecision.Reason));

        var gate = GuardedWorkGate.Check(_permissions, _guard, "sandbox-service", $"Sandbox run: {tool} {args}",
            PermissionTier.Level3Execute, [tool, args], request.ExplicitUserApproved, request.Pin);
        if (gate.Kind != GuardedRefusalKind.None)
            return new(false, gate.Kind, null, gate.Reason);

        try
        {
            var rep = await _backend.RunAsync(request.SourceDir, new SandboxCommandSpec(tool, args), ct).ConfigureAwait(false);
            var ok = rep.AllTestsPassed && rep.EnvironmentCleaned;
            return new(ok, ok ? GuardedRefusalKind.None : GuardedRefusalKind.BackendFailed, rep, rep.Summary);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new(false, GuardedRefusalKind.BackendFailed, null, $"Sandbox backend failed: {ex.Message}");
        }
    }

    // Engine detail (English, like every other Work-service detail); TurnExecutor wraps it in the person's language. The policy
    // reason names the setting so the person knows where to allow the tool.
    private static string ToolNotAllowed(string tool, string reason)
        => string.IsNullOrWhiteSpace(reason)
            ? $"Tool '{tool}' is not allowed in the sandbox. The list is the setting 'devtools.allowed'."
            : reason.Contains("not allowed", StringComparison.OrdinalIgnoreCase) ? reason : $"Tool '{tool}' is not allowed in the sandbox: {reason}";
}
