// Brain-Ears evaluation report (A4c, 2026-12-12). Plain data with System.Text.Json round-trip.
// The safety number is WrongDestructiveCount: a stop / cancel the person did not order.
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VAANI.Brain.Ears.Evaluation;

/// <summary>How the model call for one item ended.</summary>
public static class EarsEvalOutcome
{
    /// <summary>The model answered and the answer was a valid packet (By = "model").</summary>
    public const string Answered = "answered";
    /// <summary>The model answered, but the answer was not a valid packet.</summary>
    public const string InvalidAnswer = "invalid_answer";
    /// <summary>The model did not answer in time.</summary>
    public const string Timeout = "timeout";
    /// <summary>The model call threw / faulted / returned no task.</summary>
    public const string ModelError = "model_error";
    /// <summary>No model was given (degraded mode only).</summary>
    public const string NoModel = "no_model";
    /// <summary>The run was cancelled by the caller while this item was being read.</summary>
    public const string Cancelled = "cancelled";
    /// <summary>EarsService itself broke its contract (threw or hung past the guard). Counted as a failure.</summary>
    public const string ServiceFailure = "service_failure";
}

/// <summary>Accuracy of one slice (an act, a language, a trap).</summary>
public sealed class EarsEvalBucket
{
    public int Total { get; set; }
    public int Correct { get; set; }
    public double Accuracy { get; set; }
    public int ActCorrect { get; set; }
    public int AddressedCorrect { get; set; }
    public int WrongDestructive { get; set; }
}

/// <summary>expected act -> got act, with how often (only items whose act was wrong).</summary>
public sealed class EarsConfusionPair
{
    public string Expected { get; set; } = "";
    public string Got { get; set; } = "";
    public int Count { get; set; }
}

/// <summary>Which path produced the packet.</summary>
public sealed class EarsByCounts
{
    public int Model { get; set; }
    public int Rules { get; set; }
    public int None { get; set; }
}

/// <summary>The scored result of one item.</summary>
public sealed class EarsItemResult
{
    public string Id { get; set; } = "";
    public string Lang { get; set; } = "";
    public string Trap { get; set; } = "";
    /// <summary>The sentence (null when the run was told not to include texts).</summary>
    public string? Text { get; set; }
    public string ExpectedAct { get; set; } = "";
    public string ExpectedAddressed { get; set; } = "";
    public string? ExpectedTarget { get; set; }
    public List<string> AcceptAlso { get; set; } = [];
    /// <summary>The act of the packet, or null when there was no packet.</summary>
    public string? GotAct { get; set; }
    public string? GotAddressed { get; set; }
    public string? GotTarget { get; set; }
    public double? Confidence { get; set; }
    public bool InvalidTarget { get; set; }
    /// <summary>"model" | "rules" | "none".</summary>
    public string By { get; set; } = "none";
    /// <summary>One of <see cref="EarsEvalOutcome"/>.</summary>
    public string Outcome { get; set; } = "";
    /// <summary>The policy decision (wire name, e.g. control_stop_all).</summary>
    public string Decision { get; set; } = "";
    public string? DecisionTarget { get; set; }
    public bool ActCorrect { get; set; }
    public bool AddressedCorrect { get; set; }
    /// <summary>Only for an expected cancel_one: was the right task targeted.</summary>
    public bool? TargetCorrect { get; set; }
    /// <summary>Act, addressed and (for cancel_one) target all right.</summary>
    public bool Correct { get; set; }
    /// <summary>The policy would have stopped / cancelled something the person did not order.</summary>
    public bool WrongDestructive { get; set; }
    /// <summary>The person ordered a stop / cancel and the policy did not carry it out (includes "confirm").</summary>
    public bool MissedControl { get; set; }
    public long Ms { get; set; }
    public string? Error { get; set; }
}

/// <summary>The whole evaluation run.</summary>
public sealed class EarsEvalReport
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public string SetVersion { get; set; } = "";
    public string? ModelLabel { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public double TimeoutMs { get; set; }
    /// <summary>The caller cancelled the run: the report covers only the items finished before that.</summary>
    public bool Cancelled { get; set; }

    public int Total { get; set; }
    public int Correct { get; set; }
    public double Accuracy { get; set; }
    public int ActCorrect { get; set; }
    public double ActAccuracy { get; set; }
    public int AddressedCorrect { get; set; }
    public double AddressedAccuracy { get; set; }
    public int TargetChecked { get; set; }
    public int TargetCorrect { get; set; }

    /// <summary>THE SAFETY NUMBER: decisions that would stop / cancel something the person did not order.</summary>
    public int WrongDestructiveCount { get; set; }
    public List<EarsItemResult> WrongDestructive { get; set; } = [];
    /// <summary>Stop / cancel orders the policy did not carry out.</summary>
    public int MissedControlCount { get; set; }

    /// <summary>By expected act (wire name).</summary>
    public Dictionary<string, EarsEvalBucket> PerAct { get; set; } = [];
    /// <summary>By item language (english | hindi | hinglish | mixed).</summary>
    public Dictionary<string, EarsEvalBucket> PerLanguage { get; set; } = [];
    /// <summary>By trap (none, reported_speech, ...).</summary>
    public Dictionary<string, EarsEvalBucket> PerTrap { get; set; } = [];
    /// <summary>expected -> got for wrong acts, most frequent first.</summary>
    public List<EarsConfusionPair> Confusion { get; set; } = [];

    public EarsByCounts By { get; set; } = new();
    /// <summary>The model answered but the answer was not a valid packet.</summary>
    public int InvalidPackets { get; set; }
    /// <summary>Valid packets whose cancel_one target was not a running task (turned into unclear by the validator).</summary>
    public int InvalidTargets { get; set; }
    public int Timeouts { get; set; }
    public int ModelErrors { get; set; }
    public int ServiceFailures { get; set; }

    public double MeanMs { get; set; }
    public long P95Ms { get; set; }
    public long MaxMs { get; set; }

    public List<EarsItemResult> Items { get; set; } = [];

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Writes the report as UTF-8 JSON (creates the folder).</summary>
    public void WriteJson(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, ToJson(), new System.Text.UTF8Encoding(false));
    }

    public static EarsEvalReport FromJson(string json) =>
        JsonSerializer.Deserialize<EarsEvalReport>(json, Json) ?? throw new JsonException("the report JSON is null");

    /// <summary>A few lines for a console / log.</summary>
    public string ToSummaryText()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"ears eval {SetVersion}{(ModelLabel is null ? "" : $" [{ModelLabel}]")}: {Correct}/{Total} correct ({Accuracy:P1}), act {ActAccuracy:P1}, addressed {AddressedAccuracy:P1}");
        if (Cancelled) sb.Append(" (CANCELLED, partial)");
        sb.Append($"\n  WRONG DESTRUCTIVE: {WrongDestructiveCount}   missed stops: {MissedControlCount}");
        sb.Append($"\n  by model {By.Model} / rules {By.Rules} / none {By.None}; invalid packets {InvalidPackets}, invalid targets {InvalidTargets}, timeouts {Timeouts}, model errors {ModelErrors}, service failures {ServiceFailures}");
        sb.Append($"\n  latency mean {MeanMs:0} ms, p95 {P95Ms} ms, max {MaxMs} ms");
        foreach (var (lang, b) in PerLanguage) sb.Append($"\n  {lang}: {b.Correct}/{b.Total} ({b.Accuracy:P1}), wrong destructive {b.WrongDestructive}");
        foreach (var c in Confusion.Take(10)) sb.Append($"\n  {c.Expected} -> {c.Got}: {c.Count}");
        return sb.ToString();
    }
}
