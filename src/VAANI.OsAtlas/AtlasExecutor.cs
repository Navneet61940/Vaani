// The hardened atlas executor. Order of checks (each refusal is typed and says what was NOT done):
//   1. the id exists in the merged catalogue (shipped + ACTIVE learned)          -> unknown_action
//   2. the host can execute at all (Windows host) and the variant is for THIS OS -> explain_only (iOS / Android / macOS / Linux on a Windows host)
//   3. the variant is a command (cli); uri / api / shortcut / gui steps are explained, not run here -> not_a_command
//   4. no silent elevation: an admin / root variant is NEVER run by Vaani        -> needs_elevation (she shows the command and says the person
//      has to run it in an administrator terminal, which is the OS consent); see docs/OS_ATLAS.md "Decisions"
//   5. CommandBuilder: typed, escaped values, no shell string from a value       -> bad_arg / missing_arg / unknown_arg / unsafe_template
//   6. run: no window, stdin closed, working folder = temp, timeout (variant, max 300 s; the tree is killed), output capped (64 KB per stream),
//      every output line redacted (secrets, keys, Wi-Fi passwords, tokens) BEFORE it leaves this class.
// The permission tier, the confirmation and the audit are NOT here: VAANI.Wiring's os_do handler maps the variant's risk to the existing
// PermissionTier and the TurnExecutor asks / audits. This class only runs what it is handed after that.
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.OsAtlas;

public sealed record ProcessOutcome(int ExitCode, string StdOut, string StdErr, bool TimedOut, bool NotFound, bool Truncated, long ElapsedMs, string? Error = null);

/// <summary>Starts one planned process. The real one is <see cref="SystemProcessRunner"/>; tests use fakes. Must never elevate.</summary>
public interface IAtlasProcessRunner
{
    Task<ProcessOutcome> RunAsync(CommandPlan plan, CancellationToken ct);
}

public sealed class SystemProcessRunner : IAtlasProcessRunner
{
    public const int OutputCap = 64 * 1024;
    private readonly string _workDir;

    public SystemProcessRunner(string? workingDirectory = null) => _workDir = workingDirectory ?? Path.GetTempPath();

    public async Task<ProcessOutcome> RunAsync(CommandPlan plan, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = plan.FileName,
            UseShellExecute = false,          // never ShellExecute, never a "runas" verb: no elevation, no file association surprises
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = _workDir,
        };
        foreach (var a in plan.Arguments) psi.ArgumentList.Add(a);
        foreach (var (k, v) in plan.Environment) psi.Environment[k] = v;
        var sw = Stopwatch.StartNew();
        Process p;
        try { p = Process.Start(psi) ?? throw new InvalidOperationException("the process did not start"); }
        catch (Win32Exception ex) { return new ProcessOutcome(-1, "", "", false, ex.NativeErrorCode is 2 or 3, false, sw.ElapsedMilliseconds, ex.Message); }
        using (p)
        {
            try { p.StandardInput.Close(); } catch (IOException) { }
            var outTask = ReadCapped(p.StandardOutput);
            var errTask = ReadCapped(p.StandardError);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(plan.TimeoutSeconds, 1, 300)));
            var timedOut = false;
            try { await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                timedOut = !ct.IsCancellationRequested;
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (Win32Exception) { }
                if (ct.IsCancellationRequested) throw;
            }
            var (o, ot) = await outTask.ConfigureAwait(false);
            var (e, et) = await errTask.ConfigureAwait(false);
            var exit = timedOut ? -1 : p.ExitCode;
            return new ProcessOutcome(exit, o, e, timedOut, false, ot || et, sw.ElapsedMilliseconds);
        }
    }

    private static async Task<(string, bool)> ReadCapped(StreamReader r)
    {
        var sb = new StringBuilder();
        var buf = new char[4096];
        var truncated = false;
        int n;
        while ((n = await r.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
        {
            if (sb.Length < OutputCap) sb.Append(buf, 0, Math.Min(n, OutputCap - sb.Length));
            if (sb.Length >= OutputCap) truncated = true;   // keep draining so the child never blocks on a full pipe
        }
        return (sb.ToString(), truncated);
    }
}

/// <summary>Secret redaction for command output and learned entries. Built-in patterns + an optional host redactor (VAANI.Security.SecretRedactor).</summary>
public static class AtlasRedactor
{
    private static readonly Regex[] Patterns =
    {
        new(@"(?im)^(\s*(key content|password|passphrase|pre-shared key|psk|secret|token|api[_ -]?key|client[_ -]?secret)\s*[:=]\s*)(.+)$", RegexOptions.Compiled),
        new(@"(?i)\b(password|passwd|pwd|token|secret|api[_-]?key|access[_-]?key)=([^\s&;]+)", RegexOptions.Compiled),
        new(@"(?i)\bbearer\s+[a-z0-9._~+/-]{8,}=*", RegexOptions.Compiled),
        new(@"\b(ghp|gho|ghs|github_pat|sk|xox[abp]|AKIA)[A-Za-z0-9_\-]{12,}\b", RegexOptions.Compiled),
        new(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----", RegexOptions.Compiled),
    };

    public static string Redact(string? text, Func<string, string>? host = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var t = text;
        t = Patterns[0].Replace(t, m => m.Groups[1].Value + "[redacted]");
        t = Patterns[1].Replace(t, m => m.Groups[1].Value + "=[redacted]");
        t = Patterns[2].Replace(t, "Bearer [redacted]");
        t = Patterns[3].Replace(t, "[redacted]");
        t = Patterns[4].Replace(t, "[redacted private key]");
        if (host is not null) { try { t = host(t); } catch (Exception) { /* the built-in redaction already ran */ } }
        return t;
    }

    /// <summary>For learned entries: the person's own folder and name become placeholders (no personal paths are stored).</summary>
    public static string Depersonalize(string? text, string? userProfile = null, string? userName = null, Func<string, string>? host = null)
    {
        var t = Redact(text, host);
        userProfile ??= SafeEnv(() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        userName ??= SafeEnv(() => Environment.UserName);
        if (!string.IsNullOrEmpty(userProfile) && userProfile.Length > 3) t = t.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        t = Regex.Replace(t, @"(?i)\b[a-z]:\\users\\[^\\\s""']+", "%USERPROFILE%");
        t = Regex.Replace(t, @"/(home|Users)/[^/\s""']+", "~");
        t = Regex.Replace(t, @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", "[email]");
        if (!string.IsNullOrEmpty(userName) && userName.Length >= 3) t = Regex.Replace(t, @"\b" + Regex.Escape(userName) + @"\b", "[user]", RegexOptions.IgnoreCase);
        return t;
    }

    private static string? SafeEnv(Func<string> f) { try { return f(); } catch (Exception) { return null; } }
}

public enum ExecStatus { Ran, Failed, Refused }

/// <summary>The outcome of one os_do. <see cref="Output"/> is already capped and redacted. <see cref="Code"/> is a typed refusal / failure code.</summary>
public sealed record AtlasExecResult(ExecStatus Status, string? Code, string Detail, string Output, int ExitCode, CommandPlan? Plan, bool CommandMissing = false,
    string? UsedOs = null)
{
    public bool Ran => Status == ExecStatus.Ran;
}

public sealed class AtlasExecutor
{
    public const int SpokenOutputMax = 4000;
    private readonly IAtlasProcessRunner _runner;
    private readonly IElevatedRunner? _elevated;
    private readonly Func<string, string>? _hostRedactor;

    public AtlasExecutor(IAtlasProcessRunner runner, Func<string, string>? hostRedactor = null, IElevatedRunner? elevated = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _hostRedactor = hostRedactor;
        _elevated = elevated;
    }

    /// <summary>OA decision B: an admin variant can be started through the Windows consent prompt (an elevated runner is connected).</summary>
    public bool CanElevate => _elevated is not null;

    /// <summary>True when the elevated runner reports that Vaani already runs as administrator.</summary>
    public bool AlreadyElevated => _elevated?.AlreadyElevated == true;

    /// <summary>Like <see cref="Prepare"/> for an ADMIN variant on a Windows host: the elevated plan (UAC prompt) or a typed refusal. Nothing runs.
    /// <paramref name="outputFile"/> = the temp file the script will write to (a placeholder is fine when only the description is needed).</summary>
    public static (AtlasAction? Action, AtlasVariant? Variant, BuildResult? Build, string? Code, string? Reason) PrepareElevated(AtlasCatalog catalog, OsHost host, string? id,
        IReadOnlyDictionary<string, string>? args, string outputFile = @"C:\Windows\Temp\vaani-admin-output.txt")
    {
        var action = catalog.Get(id);
        if (action is null) return (null, null, null, "unknown_action", $"'{Clip(id, 60)}' is not in the OS atlas");
        var variant = action.For(host.Os);
        if (variant is null || !variant.Available) return (action, variant, null, "not_available", variant?.Reason ?? $"{action.Id} has no way on {host.Os}");
        if (!host.CanExecute) return (action, variant, null, "explain_only", host.Reason);
        if (!variant.IsCommand) return (action, variant, null, "not_a_command", $"{action.Id} on {host.Os} is done by {variant.Method}, not a command");
        if (!variant.NeedsElevation) return (action, variant, null, "not_admin", $"{action.Id} does not need an administrator");
        if (!AtlasVocabulary.IsWindows(host.Os) || variant.Privilege != "admin") return (action, variant, null, "needs_elevation", $"{action.Id} needs {variant.Privilege}; only Windows administrator commands can be started through the consent prompt");
        var build = CommandBuilder.BuildElevated(action, variant, args, outputFile);
        return build.Ok ? (action, variant, build, null, null) : (action, variant, build, build.Code, build.Reason);
    }

    /// <summary>OA decision B: runs an admin variant through the Windows consent prompt. The caller has ALREADY asked the person (the exact command and
    /// "Windows will show a permission window") and got the yes. Output is read from the temp file the script wrote (then deleted), capped and redacted.</summary>
    public async Task<AtlasExecResult> RunElevatedAsync(AtlasCatalog catalog, OsHost host, string? id, IReadOnlyDictionary<string, string>? args, CancellationToken ct)
    {
        if (_elevated is null) return new(ExecStatus.Refused, "needs_elevation", "no consent-prompt runner is connected", "", -1, null);
        var outFile = Path.Combine(Path.GetTempPath(), "vaani-admin-" + Guid.NewGuid().ToString("N") + ".txt");
        var (_, _, build, code, reason) = PrepareElevated(catalog, host, id, args, outFile);
        if (code is not null || build?.Plan is null) return new(ExecStatus.Refused, code ?? "unsafe_template", reason ?? "", "", -1, null);
        ProcessOutcome o;
        try { o = await _elevated.RunElevatedAsync(build.Plan, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { TryDelete(outFile); throw; }
        catch (Exception ex) { TryDelete(outFile); return new(ExecStatus.Failed, "start_failed", ex.GetType().Name, "", -1, build.Plan, false, host.Os); }
        var text = ReadOutput(outFile);
        TryDelete(outFile);
        if (o.Error == "declined") return new(ExecStatus.Refused, "declined", "the person chose No in the Windows permission window", "", -1, build.Plan, false, host.Os);
        var outText = AtlasRedactor.Redact(text.Text, _hostRedactor) + (text.Truncated ? "\n[output cut at 64 KB]" : "");
        if (outText.Length > SpokenOutputMax) outText = outText[..SpokenOutputMax] + "\n[more output not shown]";
        if (o.TimedOut) return new(ExecStatus.Failed, "timeout", $"stopped after {build.Plan.TimeoutSeconds} s", outText, -1, build.Plan, false, host.Os);
        if (o.Error is { Length: > 0 } err) return new(ExecStatus.Failed, "start_failed", err, outText, -1, build.Plan, o.NotFound, host.Os);
        if (IsCommandMissing(o.ExitCode, outText)) return new(ExecStatus.Failed, "command_missing", "the command is not present on this computer", outText, o.ExitCode, build.Plan, true, host.Os);
        if (o.ExitCode != 0) return new(ExecStatus.Failed, "exit_code", "exit code " + o.ExitCode, outText, o.ExitCode, build.Plan, false, host.Os);
        return new(ExecStatus.Ran, null, "ok", outText, 0, build.Plan, false, host.Os);
    }

    private static (string Text, bool Truncated) ReadOutput(string file)
    {
        try
        {
            if (!File.Exists(file)) return ("", false);
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[SystemProcessRunner.OutputCap];
            var n = fs.Read(buf, 0, buf.Length);
            return (Encoding.UTF8.GetString(buf, 0, n).TrimStart('\uFEFF'), fs.Length > n);
        }
        catch (Exception) { return ("", false); }
    }

    private static void TryDelete(string file) { try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { /* the temp folder is cleaned by Windows */ } }

    /// <summary>Everything that decides whether an action CAN run here, without running it (the os_do handler uses it for the risk and the confirmation).</summary>
    public static (AtlasAction? Action, AtlasVariant? Variant, BuildResult? Build, string? Code, string? Reason) Prepare(AtlasCatalog catalog, OsHost host, string? id,
        IReadOnlyDictionary<string, string>? args)
    {
        var action = catalog.Get(id);
        if (action is null) return (null, null, null, "unknown_action", $"'{Clip(id, 60)}' is not in the OS atlas");
        var variant = action.For(host.Os);
        if (variant is null || !variant.Available)
            return (action, variant, null, "not_available", variant?.Reason ?? $"{action.Id} has no way on {host.Os}");
        if (!host.CanExecute) return (action, variant, null, "explain_only", host.Reason);
        if (!variant.IsCommand) return (action, variant, null, "not_a_command", $"{action.Id} on {host.Os} is done by {variant.Method}, not a command");
        if (variant.NeedsElevation) return (action, variant, null, "needs_elevation", $"{action.Id} needs an administrator ({variant.Privilege}); Vaani never elevates by herself");
        var build = CommandBuilder.Build(action, variant, args);
        return build.Ok ? (action, variant, build, null, null) : (action, variant, build, build.Code, build.Reason);
    }

    /// <summary>Runs the prepared command. The caller has ALREADY applied the permission tier / confirmation. Never throws (except caller cancellation).</summary>
    public async Task<AtlasExecResult> RunAsync(AtlasCatalog catalog, OsHost host, string? id, IReadOnlyDictionary<string, string>? args, CancellationToken ct)
    {
        var (action, variant, build, code, reason) = Prepare(catalog, host, id, args);
        if (code is not null || build?.Plan is null) return new(ExecStatus.Refused, code ?? "unsafe_template", reason ?? "", "", -1, null);
        ProcessOutcome o;
        try { o = await _runner.RunAsync(build.Plan, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new(ExecStatus.Failed, "start_failed", ex.GetType().Name, "", -1, build.Plan, false, host.Os); }
        var outText = AtlasRedactor.Redact(o.StdOut, _hostRedactor);
        var errText = AtlasRedactor.Redact(o.StdErr, _hostRedactor);
        var missing = o.NotFound || IsCommandMissing(o.ExitCode, errText);
        var combined = outText + (errText.Length > 0 ? (outText.Length > 0 ? "\n" : "") + errText : "") + (o.Truncated ? "\n[output cut at 64 KB]" : "");
        if (combined.Length > SpokenOutputMax) combined = combined[..SpokenOutputMax] + "\n[more output not shown]";
        if (o.TimedOut) return new(ExecStatus.Failed, "timeout", $"stopped after {build.Plan.TimeoutSeconds} s", combined, -1, build.Plan, false, host.Os);
        if (missing) return new(ExecStatus.Failed, "command_missing", "the command is not present on this computer", combined, o.ExitCode, build.Plan, true, host.Os);
        if (o.ExitCode != 0) return new(ExecStatus.Failed, "exit_code", "exit code " + o.ExitCode, combined, o.ExitCode, build.Plan, false, host.Os);
        return new(ExecStatus.Ran, null, "ok", combined, 0, build.Plan, false, host.Os);
    }

    /// <summary>"not recognized as the name of a cmdlet", exit 9009 (cmd), 127 (sh): the command itself is missing (the variant is degraded).</summary>
    public static bool IsCommandMissing(int exit, string? stderr) => exit is 9009 or 127
        || (stderr ?? "").Contains("is not recognized as the name of a cmdlet", StringComparison.OrdinalIgnoreCase)
        || (stderr ?? "").Contains("command not found", StringComparison.OrdinalIgnoreCase)
        || (stderr ?? "").Contains("CommandNotFoundException", StringComparison.Ordinal);

    private static string Clip(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max];
}
