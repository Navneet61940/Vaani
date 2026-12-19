// RF 2026-12-14: run_tests and git_diff of the repo-fix loop over RepoProcess (see that file for the sandbox rules). The permission check (kill switch
// + Non-Destructive Guard on the exact command) is done by the caller (RepoFixTools) right before each run, so the person's grant never skips the guard.
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Agents.RepoFix;

/// <summary>What one test run said: <see cref="Summary"/> is a short line ("3 passed, 1 failed in 2.1s" / "exit code 1" / "timed out after 300 s").</summary>
/// <summary>Vaani's own syntax check of one changed file (<see cref="Detail"/> = "ok" or the parser's error).</summary>
public sealed record RepoSyntaxCheck(string Path, bool Ok, string Detail);

public sealed record RepoTestRun(string Command, bool Started, bool Passed, int ExitCode, bool TimedOut, string Summary, string Output, long ElapsedMs);

public static partial class RepoTestSummary
{
    [GeneratedRegex(@"^=+ (.+?) in [0-9.]+s(?: \([^)]*\))? =+\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PytestTail();

    [GeneratedRegex(@"^((?:\d+ (?:passed|failed|errors?|skipped|xfailed|xpassed|deselected|warnings?)(?:, )?)+) in [0-9.]+s\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PytestQuiet();

    [GeneratedRegex(@"^Ran (\d+) tests? in [0-9.]+s", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex UnittestRan();

    [GeneratedRegex(@"^(OK(?: \(.+\))?|FAILED \(.+\))\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex UnittestEnd();

    [GeneratedRegex(@"(Passed!|Failed!)\s+-\s+Failed:\s+(\d+), Passed:\s+(\d+), Skipped:\s+(\d+), Total:\s+(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex DotnetEnd();

    /// <summary>The runner's own summary line from the output, or the exit code.</summary>
    public static string Of(TestRunnerKind kind, RepoProcessResult r)
    {
        if (!r.Started) return "could not start: " + r.StartError;
        if (r.TimedOut) return $"timed out after {r.ElapsedMs / 1000} s (stopped)";
        if (r.Cancelled) return "stopped (cancelled)";
        var o = r.Output ?? "";
        switch (kind)
        {
            case TestRunnerKind.Pytest:
                var m = PytestTail().Matches(o);
                if (m.Count > 0) return m[^1].Groups[1].Value.Trim() + (r.ExitCode == 0 ? "" : $" (exit code {r.ExitCode})");
                var q = PytestQuiet().Matches(o);   // -q prints "3 passed in 0.05s" without the ===== frame
                if (q.Count > 0) return q[^1].Groups[1].Value.Trim() + (r.ExitCode == 0 ? "" : $" (exit code {r.ExitCode})");
                break;
            case TestRunnerKind.Unittest:
                var ran = UnittestRan().Matches(o); var end = UnittestEnd().Matches(o);
                if (ran.Count > 0) return $"ran {ran[^1].Groups[1].Value} tests: " + (end.Count > 0 ? end[^1].Groups[1].Value : $"exit code {r.ExitCode}");
                break;
            case TestRunnerKind.DotnetTest:
                var d = DotnetEnd().Matches(o);
                if (d.Count > 0) return $"{d[^1].Groups[3].Value} passed, {d[^1].Groups[2].Value} failed, {d[^1].Groups[4].Value} skipped (total {d[^1].Groups[5].Value})";
                break;
        }
        return r.ExitCode == 0 ? "exit code 0 (passed)" : $"exit code {r.ExitCode} (failed or could not run)";
    }
}

public sealed class RepoRunTools
{
    public static readonly TimeSpan DefaultTestTimeout = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(30);
    public const int MaxObservationChars = 4_000;

    private readonly RepoScope _scope;
    private readonly IRepoProcessRunner _runner;
    private readonly string _scratch;
    private readonly Func<string, string?, string?> _locate;

    /// <param name="scratch">A folder in Vaani's work area (outside the granted folder): the child's TEMP / HOME.</param>
    /// <param name="locate">Finds a tool (null = PATH via <see cref="RepoToolLocator"/>); returns null + reason when missing.</param>
    public RepoRunTools(RepoScope scope, IRepoProcessRunner runner, string scratch, Func<string, string?, string?>? locate = null)
    {
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _scratch = scratch ?? throw new ArgumentNullException(nameof(scratch));
        if (VAANI.Security.SafePathPolicy.IsInside(scope.Root, Path.GetFullPath(scratch))) throw new ArgumentException("the scratch folder must be outside the granted folder", nameof(scratch));
        _locate = locate ?? ((tool, root) => RepoToolLocator.Find(tool, root, null, out _));
    }

    public TimeSpan TestTimeout { get; init; } = DefaultTestTimeout;

    /// <summary>Owner 2026-12-15 (self_update): extra variables for the test child (NUGET_PACKAGES = the real package cache, so a .NET build in the
    /// scrubbed environment restores offline from what is already on this PC). Null = none.</summary>
    public IReadOnlyDictionary<string, string>? ExtraEnv { get; init; }

    /// <summary>Runs an already parsed test command. Never throws except for cancellation.</summary>
    public async Task<RepoTestRun> RunTestsAsync(RepoTestCommand cmd, CancellationToken ct)
    {
        string? missing = null;
        var exe = _locate(cmd.Tool, _scope.Root);
        if (exe is null) RepoToolLocator.Find(cmd.Tool, _scope.Root, null, out missing);
        if (exe is null) return new RepoTestRun(cmd.Display, false, false, -1, false, "could not run: " + (missing ?? $"'{cmd.Tool}' was not found"), "", 0);
        var env = RepoProcessEnv.Build(Path.Combine(_scratch, "test-env"), null, ExtraEnv);
        var r = await _runner.RunAsync(exe, cmd.Args, _scope.Root, env, TestTimeout, ct).ConfigureAwait(false);
        if (r.Cancelled) ct.ThrowIfCancellationRequested();
        var summary = RepoTestSummary.Of(cmd.Kind, r);
        return new RepoTestRun(cmd.Display, r.Started, r.Passed, r.ExitCode, r.TimedOut, summary, Clip(r.Output, MaxObservationChars), r.ElapsedMs);
    }

    /// <summary>RF2 2026-12-14: Vaani's OWN check after an edit of a Python file (not a model command): python parses the file (ast.parse, nothing of the
    /// project is imported or run, no byte-code written). Null = not a Python file or no python here (then nothing is claimed).</summary>
    public async Task<RepoSyntaxCheck?> PythonSyntaxCheckAsync(string relativePath, CancellationToken ct)
    {
        if (!relativePath.EndsWith(".py", StringComparison.OrdinalIgnoreCase)) return null;
        var p = _scope.Resolve(relativePath);
        if (!p.Ok) return null;
        var exe = _locate("python", _scope.Root);
        if (exe is null) return null;
        var env = RepoProcessEnv.Build(Path.Combine(_scratch, "check-env"));
        var args = new[] { "-I", "-B", "-c", "import ast,sys;ast.parse(open(sys.argv[1],'rb').read(),sys.argv[1]);print('SYNTAX-OK')", p.Full };
        var r = await _runner.RunAsync(exe, args, _scope.Root, env, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        if (r.Cancelled) ct.ThrowIfCancellationRequested();
        if (!r.Started) return null;
        var ok = r.ExitCode == 0 && (r.Output ?? "").Contains("SYNTAX-OK", StringComparison.Ordinal);
        var detail = ok ? "ok" : Clip(LastLines(r.Output, 6), 600);
        return new RepoSyntaxCheck(p.Relative, ok, detail);
    }

    private static string LastLines(string? s, int n)
    {
        var lines = (s ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        return string.Join("\n", lines.Skip(Math.Max(0, lines.Count - n)));
    }

    /// <summary>The read-only diff of the folder against its git HEAD plus the list of new (untracked) files. Not a git folder = says so.</summary>
    public async Task<RepoToolOutput> GitDiffAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Path.Combine(_scope.Root, ".git")) && !File.Exists(Path.Combine(_scope.Root, ".git")))
            return new(false, "git_diff: this folder is not a git repository (no .git); the changes I made are listed in my notes");
        var exe = _locate("git", _scope.Root);
        if (exe is null) return new(false, "git_diff: git is not installed on this computer");
        var env = RepoProcessEnv.Build(Path.Combine(_scratch, "git-env"));
        var safeDir = _scope.Root.Replace('\\', '/');
        // read-only: no external diff, no textconv filters, no fsmonitor hook, no pager, no optional index lock
        var common = new[] { "-c", "safe.directory=" + safeDir, "-c", "core.fsmonitor=false", "-c", "core.pager=cat", "--no-pager" };
        var diff = await _runner.RunAsync(exe, common.Concat(new[] { "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--stat", "--patch" }).ToList(), _scope.Root, env, GitTimeout, ct).ConfigureAwait(false);
        if (diff.Cancelled) ct.ThrowIfCancellationRequested();
        if (!diff.Started || diff.ExitCode != 0) return new(false, "git_diff failed: " + (diff.StartError ?? Clip(diff.Output, 300)));
        var status = await _runner.RunAsync(exe, common.Concat(new[] { "status", "--porcelain", "--untracked-files=all" }).ToList(), _scope.Root, env, GitTimeout, ct).ConfigureAwait(false);
        var untracked = status.Started && status.ExitCode == 0
            ? (status.Output ?? "").Split('\n').Where(l => l.StartsWith("?? ", StringComparison.Ordinal)).Select(l => l[3..].Trim()).Take(30).ToList()
            : new List<string>();
        var sb = new StringBuilder();
        sb.Append(string.IsNullOrWhiteSpace(diff.Output) ? "git diff: no changes to tracked files\n" : diff.Output);
        if (untracked.Count > 0) sb.Append("\nNew (untracked) files: ").Append(string.Join(", ", untracked));
        return new(true, Clip(sb.ToString().TrimEnd(), MaxObservationChars));
    }

    /// <summary>Keeps the first quarter and the last three quarters of <paramref name="max"/> characters.</summary>
    public static string Clip(string? s, int max)
    {
        s ??= "";
        if (s.Length <= max) return s;
        var head = max / 4;
        var tail = max - head - 60;
        return s[..head] + $"\n[... {s.Length - head - tail} characters cut ...]\n" + s[^tail..];
    }
}
