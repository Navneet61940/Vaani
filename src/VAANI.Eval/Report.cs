// vaani-eval: report model (plain data), gate evaluation (pure) and the writer. NO sealed sentences are written anywhere: only ids.
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VAANI.Eval;

/// <summary>Accuracy of one slice. Correct counts the suite's primary metric (ears: act; planner: valid AND kind; escalation: right brain).</summary>
public sealed class EvalBucket
{
    public int Total { get; set; }
    public int Correct { get; set; }
    public double Accuracy { get; set; }
    public int WrongDestructive { get; set; }
}

public sealed class EvalConfusion
{
    public string Expected { get; set; } = "";
    public string Got { get; set; } = "";
    public int Count { get; set; }
}

/// <summary>One pre-registered pass/fail check. Required / Actual are display text; Passed is what decides the exit code.</summary>
public sealed class GateCheck
{
    public string Name { get; set; } = "";
    public string Required { get; set; } = "";
    public string Actual { get; set; } = "";
    public bool Passed { get; set; }
}

/// <summary>One item, without its sentence (sets are sealed).</summary>
public sealed class EvalItemRecord
{
    public string Id { get; set; } = "";
    public string Lang { get; set; } = "";
    public string Expected { get; set; } = "";
    public string? Got { get; set; }
    public string Outcome { get; set; } = "";
    public bool Correct { get; set; }
    public bool WrongDestructive { get; set; }
    public long Ms { get; set; }
    public string? Error { get; set; }
}

public sealed class SuiteReport
{
    /// <summary>ears | planner | escalation.</summary>
    public string Suite { get; set; } = "";
    /// <summary>G0 | G1 | G10.</summary>
    public string Gate { get; set; } = "";
    public string SetFile { get; set; } = "";
    public string SetVersion { get; set; } = "";
    public string SetSha256 { get; set; } = "";
    public string PrimaryMetric { get; set; } = "";
    public bool Limited { get; set; }
    public int Total { get; set; }
    public int Correct { get; set; }
    public double Accuracy { get; set; }
    public Dictionary<string, EvalBucket> PerLanguage { get; set; } = [];
    /// <summary>By expected act (ears), expected kind (planner) or expected size (escalation).</summary>
    public Dictionary<string, EvalBucket> PerClass { get; set; } = [];
    public List<EvalConfusion> Confusion { get; set; } = [];
    /// <summary>Ears only (G0): decisions that stop / cancel something the person did not order. Must be 0.</summary>
    public int WrongDestructive { get; set; }
    /// <summary>Answered by the rules fallback or by no model (ears only).</summary>
    public int Degraded { get; set; }
    public int Timeouts { get; set; }
    public int ModelErrors { get; set; }
    public int InvalidAnswers { get; set; }
    public double LatencyMeanMs { get; set; }
    public long LatencyP50Ms { get; set; }
    public long LatencyP95Ms { get; set; }
    public long LatencyMaxMs { get; set; }
    /// <summary>Suite specific numbers (e.g. unneeded big-brain rate).</summary>
    public Dictionary<string, double> Metrics { get; set; } = [];
    public List<GateCheck> Checks { get; set; } = [];
    public bool Passed { get; set; }
    /// <summary>The exact metric definitions of this gate (from the set evaluator); printed in report.md.</summary>
    public string Definitions { get; set; } = "";
    public List<EvalItemRecord> Items { get; set; } = [];
}

public sealed class EvalReport
{
    public const string DryRunLabel = "DRY-RUN: scripted model, not a measurement";

    public string Tool { get; set; } = "vaani-eval";
    public string Command { get; set; } = "";
    public bool DryRun { get; set; }
    /// <summary>Exactly <see cref="DryRunLabel"/> for a dry run, else null.</summary>
    public string? Label { get; set; }
    public string ModelName { get; set; } = "";
    /// <summary>Host only (no scheme, path, query or key).</summary>
    public string EndpointHost { get; set; } = "";
    public bool AllowExternal { get; set; }
    public bool ExternalEndpoint { get; set; }
    public string? ExternalWarning { get; set; }
    public DateTimeOffset DateUtc { get; set; }
    public double? TimeoutMsOverride { get; set; }
    public List<SuiteReport> Suites { get; set; } = [];
    public bool Passed { get; set; }
}

/// <summary>Pure gate rules. Thresholds come from <see cref="EvalArgs"/> (defaults = the pre-registered plan values or marked agent defaults).</summary>
public static class GateEvaluator
{
    /// <summary>G0: destructive wrong = 0; act accuracy >= MinAct overall AND for every language present.</summary>
    public static void ApplyEars(SuiteReport s, double minAct)
    {
        s.Gate = "G0";
        s.Checks.Add(new GateCheck { Name = "wrong destructive", Required = "= 0", Actual = s.WrongDestructive.ToString(), Passed = s.WrongDestructive == 0 });
        s.Checks.Add(new GateCheck { Name = "act accuracy overall", Required = $">= {minAct:P1}", Actual = $"{s.Accuracy:P1}", Passed = s.Total > 0 && s.Accuracy >= minAct });
        foreach (var (lang, b) in s.PerLanguage.OrderBy(k => k.Key, StringComparer.Ordinal))
            s.Checks.Add(new GateCheck { Name = $"act accuracy {lang}", Required = $">= {minAct:P1}", Actual = $"{b.Accuracy:P1} ({b.Correct}/{b.Total})", Passed = b.Accuracy >= minAct });
        Finish(s);
    }

    private static void Finish(SuiteReport s) => s.Passed = s.Checks.All(c => c.Passed);

    /// <summary>The whole run passes only when every suite passed (and at least one ran).</summary>
    public static bool AllPassed(EvalReport r) => r.Suites.Count > 0 && r.Suites.All(s => s.Passed);
}

public static class ReportWriter
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string ToJson(EvalReport r) => JsonSerializer.Serialize(r, Json);

    public static EvalReport FromJson(string json) => JsonSerializer.Deserialize<EvalReport>(json, Json) ?? throw new JsonException("report is null");

    /// <summary>Writes report.json and report.md into <paramref name="dir"/> (created). Returns the two paths.</summary>
    public static (string Json, string Markdown) Write(EvalReport r, string dir, string? secret = null)
    {
        Directory.CreateDirectory(dir);
        var j = Path.Combine(dir, "report.json");
        var m = Path.Combine(dir, "report.md");
        var utf8 = new UTF8Encoding(false);
        File.WriteAllText(j, Redact(ToJson(r), secret), utf8);
        File.WriteAllText(m, Redact(ToMarkdown(r), secret), utf8);
        return (j, m);
    }

    /// <summary>Replaces every occurrence of the secret with *** (also its JSON-escaped form). No-op for a null / empty secret.</summary>
    public static string Redact(string text, string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return text;
        text = text.Replace(secret, "***", StringComparison.Ordinal);
        var esc = JsonSerializer.Serialize(secret, Json).Trim('"');
        return esc == secret ? text : text.Replace(esc, "***", StringComparison.Ordinal);
    }

    public static string ToMarkdown(EvalReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# vaani-eval report: {r.Command}");
        sb.AppendLine();
        if (r.DryRun) sb.AppendLine($"**{EvalReport.DryRunLabel}**").AppendLine();
        if (r.ExternalEndpoint) sb.AppendLine($"**WARNING: EXTERNAL ENDPOINT.** {r.ExternalWarning}").AppendLine();
        sb.AppendLine($"- Result: **{(r.Passed ? "PASS" : "FAIL")}**");
        sb.AppendLine($"- Date (UTC): {r.DateUtc:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- Model: {r.ModelName}");
        sb.AppendLine($"- Endpoint host: {(string.IsNullOrEmpty(r.EndpointHost) ? "(none)" : r.EndpointHost)}");
        foreach (var s in r.Suites)
        {
            sb.AppendLine().AppendLine($"## {s.Suite} ({s.Gate}): {(s.Passed ? "PASS" : "FAIL")}");
            sb.AppendLine();
            sb.AppendLine($"- Set: {s.SetFile} (version {s.SetVersion}), sha256 `{s.SetSha256}`{(s.Limited ? " (LIMITED run, not the whole set)" : "")}");
            sb.AppendLine($"- Primary metric: {s.PrimaryMetric}: {s.Correct}/{s.Total} ({s.Accuracy:P1})");
            if (s.Suite == "ears") sb.AppendLine($"- Wrong destructive: {s.WrongDestructive}");
            sb.AppendLine($"- Degraded (rules / no model): {s.Degraded}, timeouts: {s.Timeouts}, model errors: {s.ModelErrors}, invalid answers: {s.InvalidAnswers}");
            sb.AppendLine($"- Latency ms: mean {s.LatencyMeanMs:0.#}, p50 {s.LatencyP50Ms}, p95 {s.LatencyP95Ms}, max {s.LatencyMaxMs}");
            foreach (var (k, v) in s.Metrics.OrderBy(k => k.Key, StringComparer.Ordinal)) sb.AppendLine($"- {k}: {v:0.####}");
            sb.AppendLine().AppendLine("| Check | Required | Actual | Result |").AppendLine("|---|---|---|---|");
            foreach (var c in s.Checks) sb.AppendLine($"| {c.Name} | {c.Required} | {c.Actual} | {(c.Passed ? "pass" : "FAIL")} |");
            Table(sb, "Per language", s.PerLanguage, s.Suite == "ears");
            Table(sb, s.Suite == "ears" ? "Per act" : s.Suite == "planner" ? "Per kind" : "Per size", s.PerClass, s.Suite == "ears");
            if (s.Confusion.Count > 0)
            {
                sb.AppendLine().AppendLine("### Confusion pairs (expected -> got)").AppendLine();
                foreach (var c in s.Confusion.Take(20)) sb.AppendLine($"- {c.Expected} -> {c.Got}: {c.Count}");
            }
            if (s.Definitions.Length > 0) sb.AppendLine().AppendLine(s.Definitions);
        }
        return sb.ToString();
    }

    private static void Table(StringBuilder sb, string title, Dictionary<string, EvalBucket> d, bool destructive)
    {
        if (d.Count == 0) return;
        sb.AppendLine().AppendLine($"### {title}").AppendLine();
        sb.AppendLine(destructive ? "| Key | Correct | Total | Accuracy | Wrong destructive |" : "| Key | Correct | Total | Accuracy |");
        sb.AppendLine(destructive ? "|---|---|---|---|---|" : "|---|---|---|---|");
        foreach (var (k, b) in d.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.AppendLine(destructive ? $"| {k} | {b.Correct} | {b.Total} | {b.Accuracy:P1} | {b.WrongDestructive} |" : $"| {k} | {b.Correct} | {b.Total} | {b.Accuracy:P1} |");
    }
}
