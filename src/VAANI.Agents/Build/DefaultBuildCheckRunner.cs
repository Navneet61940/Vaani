using System.ComponentModel;

namespace VAANI.Agents.Build;

/// <summary>
/// Default runner. Generated JS/HTML/CSS always get the native structural check (labelled as such). If the user's
/// machine has Node, JS files are additionally parsed by the project's own toolchain (`node --check`) and the
/// result is marked FullParse. Node is never required and never bundled. Tools that are asked for explicitly
/// (RunToolCheckAsync) but are not installed produce ToolMissing - never a silent pass.
/// </summary>
public sealed class DefaultBuildCheckRunner : IBuildCheckRunner
{
    private static readonly string[] Probed = { "dotnet", "node", "python", "npm" };
    private readonly IToolLocator _locator;
    private readonly IToolProcessRunner _proc;

    private readonly DevToolPolicy _policy;

    public DefaultBuildCheckRunner(IToolLocator? locator = null, IToolProcessRunner? processRunner = null, DevToolPolicy? policy = null)
    {
        _policy = policy ?? DevToolPolicy.Default;
        _locator = locator ?? new PathToolLocator();
        _proc = processRunner ?? new SystemToolProcessRunner();
    }

    public ToolAvailability DetectTools() =>
        new(Probed.ToDictionary(t => t, t => _locator.Find(t), StringComparer.OrdinalIgnoreCase));

    public async Task<BuildCheckResult> CheckFilesAsync(string workingDir, IReadOnlyList<string> relativeFiles, CancellationToken ct = default)
    {
        var issues = new List<string>();
        var checkedAny = false;
        var jsFiles = new List<string>();
        foreach (var rel in relativeFiles)
        {
            if (!StructuralSyntaxChecker.Supports(rel)) continue;
            var full = Path.Combine(workingDir, rel);
            if (!File.Exists(full)) { issues.Add($"{rel}: file not found."); continue; }
            checkedAny = true;
            foreach (var issue in StructuralSyntaxChecker.CheckByExtension(rel, await File.ReadAllTextAsync(full, ct).ConfigureAwait(false)))
                issues.Add($"{rel}: {issue}");
            if (Path.GetExtension(rel).ToLowerInvariant() is ".js" or ".mjs" or ".cjs") jsFiles.Add(rel);
        }
        if (!checkedAny && issues.Count == 0)
            return new BuildCheckResult(BuildCheckStatus.Failed, "none", false, new[] { "No checkable files (JS/HTML/CSS) were given; nothing was verified." }, "Nothing verified.");

        var method = $"structural ({StructuralSyntaxChecker.Label})";
        var full2 = false;
        string note = "";
        if (jsFiles.Count > 0 && issues.Count == 0)
        {
            var nodeDecision = _policy.Check("node");
            var node = nodeDecision.Allowed ? _locator.Find("node") : null;
            if (!nodeDecision.Allowed)
                note = " No full JS parse was done: node is not in the user's dev-tool allowlist (setting 'devtools.allowed'); structural check only (ToolMissing: node not allowed).";
            else if (node is null)
                note = " Node is not installed on this machine, so no full JS parse was done (ToolMissing: node).";
            else
            {
                full2 = true; method += " + node --check";
                foreach (var js in jsFiles)
                {
                    try
                    {
                        var r = await _proc.RunAsync(node, $"--check \"{js}\"", workingDir, ct).ConfigureAwait(false);
                        if (r.ExitCode != 0) issues.Add($"{js}: node --check failed: {FirstLine(r.StdErr)}");
                    }
                    catch (Win32Exception) { full2 = false; note = " node could not be started (ToolMissing: node)."; break; }
                }
            }
        }
        var status = issues.Count == 0 ? BuildCheckStatus.Passed : BuildCheckStatus.Failed;
        return new BuildCheckResult(status, method, full2 && status == BuildCheckStatus.Passed, issues,
            status == BuildCheckStatus.Passed ? $"No problems found.{note}" : $"{issues.Count} problem(s) found.");
    }

    public async Task<BuildCheckResult> RunToolCheckAsync(string workingDir, string tool, string arguments, CancellationToken ct = default)
    {
        var decision = _policy.Check(tool);
        if (!decision.Allowed)
            return new BuildCheckResult(BuildCheckStatus.NotAllowed, tool ?? string.Empty, false, new[] { decision.Reason }, $"NotAllowed: {tool}");
        tool = decision.Canonical;
        var path = _locator.Find(tool);
        if (path is null)
            return new BuildCheckResult(BuildCheckStatus.ToolMissing, tool, false, new[] { $"'{tool}' is not installed on this machine (not on PATH)." }, $"ToolMissing: {tool}");
        try
        {
            var r = await _proc.RunAsync(path, arguments, workingDir, ct).ConfigureAwait(false);
            return r.ExitCode == 0
                ? new BuildCheckResult(BuildCheckStatus.Passed, $"{tool} {arguments}", true, Array.Empty<string>(), "Exit code 0.")
                : new BuildCheckResult(BuildCheckStatus.Failed, $"{tool} {arguments}", true, new[] { FirstLine(r.StdErr.Length > 0 ? r.StdErr : r.StdOut) }, $"Exit code {r.ExitCode}.");
        }
        catch (Win32Exception)
        {
            return new BuildCheckResult(BuildCheckStatus.ToolMissing, tool, false, new[] { $"'{tool}' could not be started." }, $"ToolMissing: {tool}");
        }
    }

    private static string FirstLine(string s) => (s ?? "").Split('\n', 2)[0].Trim();
}
