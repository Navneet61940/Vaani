// vaani-eval: LIVE evaluation CLI (owner-run, GPU window). Not part of the product. New code, W4Ca 2026-12-12.
// Exit codes: 0 every gate passed | 1 a gate failed | 2 bad command line | 3 set file unusable | 4 endpoint refused | 5 run aborted (cancelled / crashed).
// The key is read from the environment variable whose NAME is given by --key-env, held in memory, sent only as a Bearer header, never printed or written.
using VAANI.Brain.Ears.Evaluation;
using VAANI.Eval.Sets;

namespace VAANI.Eval;

public static class Program
{
    public const int ExitPass = 0, ExitGateFailed = 1, ExitUsage = 2, ExitBadSet = 3, ExitEndpointRefused = 4, ExitAborted = 5;

    public static async Task<int> Main(string[] args)
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        return await RunAsync(args, Console.Out, Console.Error, ct: cts.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// In-process entry for tests. <paramref name="clientOverride"/> replaces the HTTP client (the endpoint rules and key checks still apply unless --dry-run).
    /// <paramref name="env"/> replaces Environment.GetEnvironmentVariable (so tests need not touch the real environment).
    /// <paramref name="clock"/> replaces the report date. Never throws except OperationCanceledException is turned into exit 5.
    /// </summary>
    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, IChatClient? clientOverride = null,
        Func<string, string?>? env = null, Func<DateTimeOffset>? clock = null, CancellationToken ct = default)
    {
        EvalArgs a;
        try { a = EvalArgs.Parse(args); }
        catch (EvalArgsException e) { stderr.WriteLine("error: " + e.Message); stderr.WriteLine(EvalArgs.Usage); return ExitUsage; }
        env ??= Environment.GetEnvironmentVariable;
        clock ??= () => DateTimeOffset.UtcNow;
        string? keyValue = null;
        if (!a.DryRun && !string.IsNullOrWhiteSpace(a.KeyEnv)) keyValue = env(a.KeyEnv!);
        if (!string.IsNullOrEmpty(keyValue)) { stdout = new RedactingWriter(stdout, keyValue); stderr = new RedactingWriter(stderr, keyValue); }

        EndpointDecision? ep = null;
        string? key = null;
        if (!a.DryRun)
        {
            ep = EndpointGuard.Check(a.Endpoint, a.AllowExternal);
            if (!ep.Allowed) { stderr.WriteLine("error: endpoint refused: " + ep.Refusal); return ExitEndpointRefused; }
            if (!string.IsNullOrWhiteSpace(a.KeyEnv))
            {
                key = env(a.KeyEnv!);
                if (string.IsNullOrEmpty(key)) { stderr.WriteLine($"error: the environment variable {a.KeyEnv} is not set or empty"); return ExitUsage; }
            }
        }

        // load every set first: a bad set fails the run before the first model call
        SealedSet? ears = null; byte[]? earsBytes = null; PlannerSealedSet? planner = null; EscalationSealedSet? esc = null;
        try
        {
            foreach (var s in a.Suites)
            {
                var path = a.SetFor(s)!;
                switch (s)
                {
                    case EvalCommand.Ears: earsBytes = File.ReadAllBytes(path); ears = SealedSet.Load(path); break;
                    case EvalCommand.Planner: planner = PlannerSealedSet.Load(path); break;
                    case EvalCommand.Escalation: esc = EscalationSealedSet.Load(path); break;
                }
            }
        }
        catch (Exception e) when (e is SealedSetException or IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine("error: " + e.Message);
            return ExitBadSet;
        }

        var report = new EvalReport
        {
            Command = EvalArgs.SuiteName(a.Command), DryRun = a.DryRun, Label = a.DryRun ? EvalReport.DryRunLabel : null,
            AllowExternal = a.AllowExternal, DateUtc = clock(), TimeoutMsOverride = a.TimeoutMs,
            EndpointHost = ep?.Host ?? "", ExternalEndpoint = ep?.External ?? false,
        };
        if (ep?.External == true)
        {
            report.ExternalWarning = $"The sealed sentences were SENT to the external host '{ep.Host}' because --allow-external was passed. This is not a local, private measurement.";
            stderr.WriteLine("WARNING: " + report.ExternalWarning);
        }
        if (a.DryRun) stdout.WriteLine(EvalReport.DryRunLabel);

        var realClient = clientOverride is null && !a.DryRun ? new OpenAiChatClient(ep!.ChatUrl!, a.Model!, key, a.MaxTokens) : null;
        try
        {
            Action<string> progress = m => stdout.WriteLine(m);
            foreach (var s in a.Suites)
            {
                var client = clientOverride ?? realClient ?? s switch
                {
                    EvalCommand.Ears => DryRunClients.ForEars(ears!, a.DryRunMode),
                    EvalCommand.Planner => DryRunClients.ForPlanner(planner!, a.DryRunMode),
                    _ => DryRunClients.ForEscalation(esc!, a.DryRunMode),
                };
                if (report.ModelName.Length == 0) report.ModelName = a.DryRun ? DryRunClients.ModelName : client.ModelName;
                var suite = s switch
                {
                    EvalCommand.Ears => await Suites.RunEarsAsync(ears!, earsBytes!, client, a, progress, ct).ConfigureAwait(false),
                    EvalCommand.Planner => await Suites.RunPlannerAsync(planner!, client, a, progress, ct).ConfigureAwait(false),
                    _ => await Suites.RunEscalationAsync(esc!, client, a, progress, ct).ConfigureAwait(false),
                };
                report.Suites.Add(suite);
            }
        }
        catch (OperationCanceledException)
        {
            stderr.WriteLine("error: the run was cancelled; no report written");
            return ExitAborted;
        }
        catch (Exception e)
        {
            stderr.WriteLine($"error: the run aborted: {e.GetType().Name}: {Redact(e.Message, key)}");
            return ExitAborted;
        }
        finally { realClient?.Dispose(); }

        report.Passed = GateEvaluator.AllPassed(report);
        var dir = a.OutDir ?? Path.Combine("vaani-eval-out", report.DateUtc.ToString("yyyyMMdd-HHmmss"));
        try
        {
            var (j, m) = ReportWriter.Write(report, dir, key);
            stdout.WriteLine($"report: {j}");
            stdout.WriteLine($"report: {m}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine("error: cannot write the report: " + e.Message);
            return ExitAborted;
        }
        foreach (var s in report.Suites)
        {
            stdout.WriteLine($"{s.Suite} {s.Gate}: {(s.Passed ? "PASS" : "FAIL")}  {s.Correct}/{s.Total} ({s.Accuracy:P1})  p50 {s.LatencyP50Ms} ms, p95 {s.LatencyP95Ms} ms");
            foreach (var c in s.Checks.Where(c => !c.Passed)) stdout.WriteLine($"  FAILED: {c.Name}: required {c.Required}, actual {c.Actual}");
        }
        stdout.WriteLine(report.Passed ? "RESULT: PASS" : "RESULT: FAIL");
        return report.Passed ? ExitPass : ExitGateFailed;
    }

    private static string Redact(string s, string? key) => string.IsNullOrEmpty(key) ? s : s.Replace(key, "***", StringComparison.Ordinal);
}

/// <summary>Wraps a writer and replaces the secret by *** in every line written (lines are buffered until the newline, so a key is never split).</summary>
internal sealed class RedactingWriter(TextWriter inner, string secret) : TextWriter
{
    private readonly System.Text.StringBuilder _buf = new();
    public override System.Text.Encoding Encoding => inner.Encoding;
    public override void Write(char value)
    {
        _buf.Append(value);
        if (value == '\n') Flush();
    }
    public override void Write(string? value) { if (value is null) return; foreach (var c in value) Write(c); }
    public override void Flush()
    {
        if (_buf.Length > 0) { inner.Write(ReportWriter.Redact(_buf.ToString(), secret)); _buf.Clear(); }
        inner.Flush();
    }
}
