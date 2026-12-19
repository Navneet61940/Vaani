// RF 2026-12-14: the child process of the repo-fix loop (the project's tests, a read-only git diff). Rules:
//   - argv, never a shell line (UseShellExecute = false; the command was parsed by RepoTestCommands);
//   - the executable is the one found on PATH and NEVER one inside the granted folder (a planted python.exe / git.exe is refused);
//   - cwd = the granted folder;
//   - a NEW environment built from a short allow-list (PATH, SystemRoot, ...): Vaani's own variables (hosting key, data dir) and every other
//     variable of her process are NOT passed; TEMP / HOME / APPDATA point to a scratch folder in Vaani's work area; HTTP(S)_PROXY point to a dead
//     local address (best effort against network use, NOT a firewall);
//   - a time limit; on time-out or cancel the whole process TREE is killed;
//   - output kept up to a byte cap (head + tail), the rest dropped and counted.
using System.Diagnostics;
using System.Text;

namespace VAANI.Agents.RepoFix;

public sealed record RepoProcessResult(bool Started, int ExitCode, bool TimedOut, bool Cancelled, string Output, long DroppedChars, long ElapsedMs, string? StartError)
{
    public bool Passed => Started && !TimedOut && !Cancelled && ExitCode == 0;
}

/// <summary>Runs one child process (tests: a fake).</summary>
public interface IRepoProcessRunner
{
    Task<RepoProcessResult> RunAsync(string exePath, IReadOnlyList<string> args, string workingDir, IReadOnlyDictionary<string, string> env, TimeSpan timeout, CancellationToken ct);
}

public static class RepoProcessEnv
{
    /// <summary>The only variables copied from Vaani's environment (values that tell Windows where things are; no keys, tokens or profile data).</summary>
    public static readonly IReadOnlyList<string> Copied = new[] { "PATH", "PATHEXT", "SystemRoot", "SystemDrive", "windir", "ComSpec", "NUMBER_OF_PROCESSORS",
        "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER", "OS", "ProgramFiles", "ProgramFiles(x86)", "CommonProgramFiles", "ProgramData" };

    /// <summary>The environment of a child: the copied names + a scratch HOME / TEMP / APPDATA under <paramref name="scratch"/> + no-network proxies
    /// + quiet tool settings. <paramref name="source"/> null = this process's environment.</summary>
    public static Dictionary<string, string> Build(string scratch, IReadOnlyDictionary<string, string?>? source = null, IReadOnlyDictionary<string, string>? extra = null)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Copied)
        {
            var v = source is not null ? (source.TryGetValue(name, out var s) ? s : null) : Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(v)) env[name] = v;
        }
        Directory.CreateDirectory(scratch);
        var tmp = Path.Combine(scratch, "tmp");
        var home = Path.Combine(scratch, "home");
        Directory.CreateDirectory(tmp);
        Directory.CreateDirectory(home);
        env["TEMP"] = tmp; env["TMP"] = tmp;
        env["USERPROFILE"] = home; env["HOME"] = home;
        env["APPDATA"] = Path.Combine(home, "AppData", "Roaming");
        env["LOCALAPPDATA"] = Path.Combine(home, "AppData", "Local");
        // best effort against network use by the tests (NOT a firewall): every proxy-aware client goes to a closed local port
        env["HTTP_PROXY"] = "http://127.0.0.1:9"; env["HTTPS_PROXY"] = "http://127.0.0.1:9"; env["ALL_PROXY"] = "http://127.0.0.1:9";
        env["NO_PROXY"] = ""; env["PIP_NO_INDEX"] = "1";
        // no byte-code / cache files written into the person's folder; plain output
        env["PYTHONDONTWRITEBYTECODE"] = "1"; env["PYTHONIOENCODING"] = "utf-8"; env["PYTHONUTF8"] = "1"; env["NO_COLOR"] = "1"; env["PY_COLORS"] = "0";
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"; env["DOTNET_NOLOGO"] = "1"; env["DOTNET_CLI_HOME"] = home;
        env["GIT_TERMINAL_PROMPT"] = "0"; env["GIT_OPTIONAL_LOCKS"] = "0"; env["GIT_CONFIG_NOSYSTEM"] = "1";
        env["npm_config_offline"] = "true"; env["CI"] = "1";
        if (extra is not null) foreach (var (k, v) in extra) env[k] = v;
        return env;
    }
}

/// <summary>Finds a tool on PATH (".exe" / ".cmd" / ".bat"), never inside <paramref name="forbiddenRoot"/>.</summary>
public static class RepoToolLocator
{
    public static string? Find(string tool, string? forbiddenRoot, string? pathValue, out string? why)
    {
        why = null;
        var path = pathValue ?? Environment.GetEnvironmentVariable("PATH") ?? "";
        var names = Path.HasExtension(tool) ? new[] { tool } : new[] { tool + ".exe", tool + ".cmd", tool + ".bat" };
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string d;
            try { d = Path.GetFullPath(dir.Trim('"')); } catch (Exception) { continue; }
            if (!Path.IsPathFullyQualified(d)) continue;   // a relative PATH entry (".") would search the person's folder
            foreach (var n in names)
            {
                var full = Path.Combine(d, n);
                if (!File.Exists(full)) continue;
                if (forbiddenRoot is { Length: > 0 } fr)
                {
                    var real = VAANI.Security.SafePathPolicy.RealPath(full);
                    if (VAANI.Security.SafePathPolicy.IsInside(fr, full) || VAANI.Security.SafePathPolicy.IsInside(fr, real))
                    {
                        why = $"'{tool}' on PATH lies inside the granted folder; a program from that folder is never started as the test runner";
                        continue;
                    }
                }
                return full;
            }
        }
        why ??= $"'{tool}' is not installed on this computer (not found on PATH)";
        return null;
    }
}

public sealed class SystemRepoProcessRunner : IRepoProcessRunner
{
    /// <summary>Characters of output kept (head 1/3 + tail 2/3).</summary>
    public int MaxOutputChars { get; init; } = 60_000;

    public async Task<RepoProcessResult> RunAsync(string exePath, IReadOnlyList<string> args, string workingDir, IReadOnlyDictionary<string, string> env, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment.Clear();
        foreach (var (k, v) in env) psi.Environment[k] = v;

        var buffer = new BoundedText(MaxOutputChars);
        var sw = Stopwatch.StartNew();
        Process? p;
        try { p = Process.Start(psi); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new RepoProcessResult(false, -1, false, false, "", 0, 0, ex.GetType().Name + ": " + ex.Message);
        }
        if (p is null) return new RepoProcessResult(false, -1, false, false, "", 0, 0, "the process did not start");
        using (p)
        {
            try { p.StandardInput.Close(); } catch (Exception) { }   // no input: a test that waits for a key ends at once
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) buffer.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) buffer.AppendLine(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            var timedOut = false; var cancelled = false;
            try { await p.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) cancelled = true; else timedOut = true;
                try { p.Kill(entireProcessTree: true); } catch (Exception) { }
                try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); } catch (Exception) { }
            }
            if (!timedOut && !cancelled)
            {
                try { p.WaitForExit(2000); } catch (Exception) { }   // drains the async readers
            }
            sw.Stop();
            int code;
            try { code = p.HasExited ? p.ExitCode : -1; } catch (Exception) { code = -1; }
            return new RepoProcessResult(true, code, timedOut, cancelled, buffer.Text, buffer.Dropped, sw.ElapsedMilliseconds, null);
        }
    }
}

/// <summary>Keeps the first third and the last two thirds of at most <c>max</c> characters (tests print the summary at the end).</summary>
public sealed class BoundedText(int max)
{
    private readonly object _sync = new();
    private readonly StringBuilder _head = new();
    private readonly LinkedList<string> _tail = new();
    private int _tailChars;
    private long _dropped;

    public void AppendLine(string line)
    {
        lock (_sync)
        {
            var headMax = max / 3;
            if (_head.Length + line.Length + 1 <= headMax && _tail.Count == 0) { _head.Append(line).Append('\n'); return; }
            _tail.AddLast(line);
            _tailChars += line.Length + 1;
            while (_tailChars > max - headMax && _tail.First is { } first)
            {
                _tailChars -= first.Value.Length + 1;
                _dropped += first.Value.Length + 1;
                _tail.RemoveFirst();
            }
        }
    }

    public long Dropped { get { lock (_sync) return _dropped; } }

    public string Text
    {
        get
        {
            lock (_sync)
            {
                var sb = new StringBuilder(_head.ToString());
                if (_dropped > 0) sb.Append($"[... {_dropped} characters of output not kept ...]\n");
                foreach (var l in _tail) sb.Append(l).Append('\n');
                return sb.ToString();
            }
        }
    }
}
