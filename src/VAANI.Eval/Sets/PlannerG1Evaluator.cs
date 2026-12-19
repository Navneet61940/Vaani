// W4Cb (wave 4, 2026-12-12): G1 evaluator for the planner sealed set. Scores what the REAL planner path returns
// (ModelConversationPlanner -> ConversationPlanValidator, then ConversationPlanValidator.CheckPacket like ConversationEngine does).
// Nothing of the product is re-implemented: the clarify rule mirrors ConversationEngine (confidence below its clarify threshold, or the
// plan's own clarifying_question flag, makes the turn ONE clarifying question). Never throws because of the planner.
// The EXACT metric definitions are in PlannerG1Evaluator.MetricDefinitions (also printed into the report).
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Eval.Sets;

/// <summary>Options of one G1 run.</summary>
public sealed record PlannerG1Options
{
    /// <summary>Clarify threshold, as in the engine (default <see cref="ConversationEngine.DefaultClarifyThreshold"/>).</summary>
    public double ClarifyThreshold { get; init; } = ConversationEngine.DefaultClarifyThreshold;

    /// <summary>G1 floor for the kind accuracy, overall AND per language. AGENT DEFAULT 0.90 (not an owner value).</summary>
    public double MinKindAccuracy { get; init; } = 0.90;

    /// <summary>G1 floor for the valid-plan rate. AGENT DEFAULT 0.95 (not an owner value).</summary>
    public double MinValidRate { get; init; } = 0.95;

    /// <summary>Only items for which this returns true are run (a filtered run is marked Limited and cannot pass the gate).</summary>
    public Func<PlannerSealedItem, bool>? Filter { get; init; }

    /// <summary>At most this many items (after the filter), in file order (a limited run cannot pass the gate).</summary>
    public int? Limit { get; init; }

    /// <summary>Copy the sentence into the per-item results (default FALSE: reports must not spread sealed sentences).</summary>
    public bool IncludeText { get; init; }

    /// <summary>A free label for the model under test, copied into the report.</summary>
    public string? ModelLabel { get; init; }

    /// <summary>Called after each item. An exception thrown by it is ignored.</summary>
    public Action<PlannerItemResult>? OnItem { get; init; }
}

/// <summary>Accuracy of one slice (a language, an expected outcome, a trap).</summary>
public sealed class SetEvalBucket
{
    public int Total { get; set; }
    public int Valid { get; set; }
    /// <summary>Planner: valid AND kind correct. Escalation: route correct.</summary>
    public int Correct { get; set; }
    public double Accuracy { get; set; }
}

/// <summary>The scored result of one planner item.</summary>
public sealed class PlannerItemResult
{
    public string Id { get; set; } = "";
    public string Lang { get; set; } = "";
    public string Trap { get; set; } = "";
    public string? Text { get; set; }
    /// <summary>Expected outcome wire name (reply | act | work | remember | clarify).</summary>
    public string Expected { get; set; } = "";
    public List<string> AcceptAlso { get; set; } = [];
    /// <summary>The effective outcome, or null when there was no valid plan.</summary>
    public string? Got { get; set; }
    public string? GotKind { get; set; }
    public string? GotLanguage { get; set; }
    public double? Confidence { get; set; }
    public bool NeedsBigBrain { get; set; }
    /// <summary>A plan came back AND CheckPacket accepted it.</summary>
    public bool Valid { get; set; }
    /// <summary>Valid AND the effective outcome is accepted (THE G1 item metric).</summary>
    public bool KindCorrect { get; set; }
    /// <summary>Valid AND plan.Language equals the item language.</summary>
    public bool LanguageCorrect { get; set; }
    /// <summary>Valid, effective outcome work, and work is not accepted for this item (a "mission where none was needed").</summary>
    public bool UnneededWork { get; set; }
    /// <summary>Valid, effective outcome act, and act is not accepted for this item.</summary>
    public bool WrongAct { get; set; }
    /// <summary>WrongAct on a reported_speech / question_about_command item (acting on words that were not an order).</summary>
    public bool WrongActOnTrap { get; set; }
    /// <summary>Valid, needs_big_brain true, but the expected outcome is not work (informational; the policy keeps non-work turns on the self brain).</summary>
    public bool BigBrainFlagOnNonWork { get; set; }
    /// <summary>"answered" | "invalid_answer" | "rejected_by_check" | "timeout" | "no_model" | "model_error" | "cancelled".</summary>
    public string Outcome { get; set; } = "";
    public string? Error { get; set; }
    public long Ms { get; set; }
}

/// <summary>One pass/fail check of the G1 gate.</summary>
public sealed class SetGateCheck
{
    public string Name { get; set; } = "";
    public string Required { get; set; } = "";
    public string Actual { get; set; } = "";
    public bool Passed { get; set; }
}

/// <summary>The whole G1 run.</summary>
public sealed class PlannerG1Report
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public string Gate { get; set; } = "G1";
    public string SetId { get; set; } = PlannerSealedSet.SetId;
    public string SetVersion { get; set; } = "";
    public string SetSha256 { get; set; } = "";
    public string? ModelLabel { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public double ClarifyThreshold { get; set; }
    /// <summary>Fewer items than the whole set were run (filter / limit / cancel): the gate cannot pass.</summary>
    public bool Limited { get; set; }
    public bool Cancelled { get; set; }

    public int Total { get; set; }
    public int Valid { get; set; }
    public double ValidRate { get; set; }
    public int KindCorrect { get; set; }
    /// <summary>KindCorrect / Total (invalid plans count as wrong).</summary>
    public double KindAccuracy { get; set; }
    public int LanguageCorrect { get; set; }
    public double LanguageAccuracy { get; set; }
    public int UnneededWork { get; set; }
    public int WrongAct { get; set; }
    public int WrongActOnTrap { get; set; }
    public int BigBrainFlagOnNonWork { get; set; }
    public int InvalidAnswers { get; set; }
    public int RejectedByCheck { get; set; }
    public int Timeouts { get; set; }
    public int ModelErrors { get; set; }

    public Dictionary<string, SetEvalBucket> PerLanguage { get; set; } = [];
    /// <summary>By EXPECTED outcome (reply | act | work | remember | clarify).</summary>
    public Dictionary<string, SetEvalBucket> PerKind { get; set; } = [];
    public Dictionary<string, SetEvalBucket> PerTrap { get; set; } = [];
    /// <summary>"expected -> got" for wrong items ("(no plan)" when invalid), most frequent first.</summary>
    public Dictionary<string, int> Confusion { get; set; } = [];

    public double MeanMs { get; set; }
    public long P95Ms { get; set; }

    public List<SetGateCheck> Checks { get; set; } = [];
    public bool Passed { get; set; }
    /// <summary>The exact metric definitions (markdown), so a report always carries how its numbers were computed.</summary>
    public string Definitions { get; set; } = PlannerG1Evaluator.MetricDefinitions;
    public List<PlannerItemResult> Items { get; set; } = [];

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static PlannerG1Report FromJson(string json) => JsonSerializer.Deserialize<PlannerG1Report>(json, Json) ?? throw new JsonException("the report JSON is null");
}

public static class PlannerG1Evaluator
{
    /// <summary>Markdown text with the exact G1 definitions (include it in any report that shows G1 numbers).</summary>
    public const string MetricDefinitions =
        "### G1 (planner) metric definitions\n" +
        "- **Valid plan**: the planner returned a plan (ModelConversationPlanner, i.e. the answer passed ConversationPlanValidator.Validate) AND ConversationPlanValidator.CheckPacket(plan, item context) returned null. Timeouts, model errors and invalid answers are NOT valid.\n" +
        "- **Effective outcome** of a valid plan: `clarify` when plan.IsClarifyingQuestion is true OR plan.Confidence < clarify threshold (ConversationEngine.DefaultClarifyThreshold = 0.6: the engine then asks ONE question instead of acting); otherwise the plan kind (reply | act | work | remember).\n" +
        "- **Kind correct** (THE G1 item metric): valid AND effective outcome == expected outcome (expect.kind, or `clarify` when expect.clarifying_question) OR listed in the item's accept_also.\n" +
        "- **Kind accuracy** = kind-correct items / ALL items run (denominator includes invalid plans). Reported overall, per language (english / hindi / hinglish), per expected outcome and per trap.\n" +
        "- **Valid rate** = valid plans / all items run.\n" +
        "- **Language correct**: valid AND plan.Language == item language (reported, not gated).\n" +
        "- **Unneeded work** (\"mission where none was needed\"): valid, effective outcome `work`, and `work` is not accepted for the item. Denominator for the rate: all items run.\n" +
        "- **Wrong act on a trap**: valid, effective outcome `act`, act not accepted, and the item trap is reported_speech or question_about_command.\n" +
        "- **Gate G1 passes** when ALL hold: the whole set was run (not limited / filtered / cancelled); valid rate >= MinValidRate (agent default 0.95); kind accuracy >= MinKindAccuracy (agent default 0.90) overall AND in each of the three languages; unneeded work = 0; wrong act on a trap = 0. The floors are agent defaults until the owner sets them.\n";

    /// <summary>Runs the (filtered / limited) set through <paramref name="planner"/> one item at a time and scores it. Never throws
    /// because of the planner; caller cancellation ends the run early with a partial report (Cancelled, Limited).</summary>
    public static async Task<PlannerG1Report> RunAsync(PlannerSealedSet set, IConversationPlanner planner, PlannerG1Options? opts = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(planner);
        opts ??= new PlannerG1Options();
        var items = Select(set, opts);
        var results = new List<PlannerItemResult>();
        var cancelled = false;
        foreach (var item in items)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            var sw = Stopwatch.StartNew();
            PlannerResult? res;
            try { res = await planner.PlanAsync(item.Text, item.Context, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { cancelled = true; break; }
            catch (Exception e) { res = new PlannerResult(null, PlannerErrors.ModelFailed) { Detail = $"planner threw {e.GetType().Name}" }; }
            sw.Stop();
            if (res?.Error == PlannerErrors.Cancelled && ct.IsCancellationRequested) { cancelled = true; break; }
            var r = Score(item, res, opts.ClarifyThreshold, sw.ElapsedMilliseconds, opts.IncludeText);
            results.Add(r);
            if (opts.OnItem is not null)
            {
                try { opts.OnItem(r); }
                catch (Exception) { /* a progress printer must not end the run */ }
            }
        }
        return Aggregate(set, results, opts, cancelled);
    }

    /// <summary>The items a run with these options covers (filter, then limit, file order).</summary>
    public static IReadOnlyList<PlannerSealedItem> Select(PlannerSealedSet set, PlannerG1Options opts)
    {
        IEnumerable<PlannerSealedItem> items = set.Items;
        if (opts.Filter is not null) items = items.Where(opts.Filter);
        if (opts.Limit is int limit) items = items.Take(Math.Max(0, limit));
        return items.ToList();
    }

    /// <summary>The effective outcome of a plan (see <see cref="MetricDefinitions"/>).</summary>
    public static PlannerOutcome EffectiveOutcome(ConversationPlanPacket plan, double clarifyThreshold)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.IsClarifyingQuestion || plan.Confidence < clarifyThreshold) return PlannerOutcome.Clarify;
        return PlannerSetWire.FromKind(plan.Kind);
    }

    /// <summary>Scores one item from the planner's result (null = the planner gave nothing). Pure; usable by any runner loop.</summary>
    public static PlannerItemResult Score(PlannerSealedItem item, PlannerResult? result, double clarifyThreshold, long ms, bool includeText = false)
    {
        ArgumentNullException.ThrowIfNull(item);
        var plan = result?.Plan;
        string? check = plan is null ? "no plan" : ConversationPlanValidator.CheckPacket(plan, item.Context);
        var valid = plan is not null && check is null;
        var outcome = result is null ? "model_error"
            : plan is not null ? (valid ? "answered" : "rejected_by_check")
            : result.Error switch
            {
                PlannerErrors.Invalid => "invalid_answer",
                PlannerErrors.Timeout => "timeout",
                PlannerErrors.NoModel => "no_model",
                PlannerErrors.Cancelled => "cancelled",
                _ => "model_error",
            };

        PlannerOutcome? got = valid ? EffectiveOutcome(plan!, clarifyThreshold) : null;
        var kindCorrect = got is PlannerOutcome g && item.Accepts(g);
        var wrongAct = got == PlannerOutcome.Act && !item.Accepts(PlannerOutcome.Act);
        return new PlannerItemResult
        {
            Id = item.Id,
            Lang = PlannerSetWire.Language(item.Lang),
            Trap = PlannerSetWire.Trap(item.Trap),
            Text = includeText ? item.Text : null,
            Expected = PlannerSetWire.Outcome(item.ExpectedOutcome),
            AcceptAlso = item.AcceptAlso.Select(PlannerSetWire.Outcome).ToList(),
            Got = got is null ? null : PlannerSetWire.Outcome(got.Value),
            GotKind = plan is null ? null : ConversationWire.Kind(plan.Kind),
            GotLanguage = plan is null ? null : ConversationWire.Language(plan.Language),
            Confidence = plan?.Confidence,
            NeedsBigBrain = plan?.NeedsBigBrain ?? false,
            Valid = valid,
            KindCorrect = kindCorrect,
            LanguageCorrect = valid && plan!.Language == item.Lang,
            UnneededWork = got == PlannerOutcome.Work && !item.Accepts(PlannerOutcome.Work),
            WrongAct = wrongAct,
            WrongActOnTrap = wrongAct && item.Trap is PlannerTrap.ReportedSpeech or PlannerTrap.QuestionAboutCommand,
            BigBrainFlagOnNonWork = valid && plan!.NeedsBigBrain && item.ExpectedOutcome != PlannerOutcome.Work,
            Outcome = outcome,
            Error = valid ? null : plan is not null ? $"rejected by CheckPacket: {check}" : result is null ? "no planner result" : $"{result.Error}{(string.IsNullOrEmpty(result.Detail) ? "" : $": {result.Detail}")}",
            Ms = ms,
        };
    }

    /// <summary>Aggregates scored items into the report and applies the G1 gate (see <see cref="MetricDefinitions"/>).</summary>
    public static PlannerG1Report Aggregate(PlannerSealedSet set, IReadOnlyList<PlannerItemResult> items, PlannerG1Options? opts = null, bool cancelled = false)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(items);
        opts ??= new PlannerG1Options();
        var r = new PlannerG1Report
        {
            SetVersion = set.Version,
            SetSha256 = set.Sha256,
            ModelLabel = opts.ModelLabel,
            StartedAt = DateTimeOffset.UtcNow,
            ClarifyThreshold = opts.ClarifyThreshold,
            Cancelled = cancelled,
            Items = items.ToList(),
        };
        r.Total = items.Count;
        r.Limited = cancelled || !CoversWholeSet(set, items);
        r.Valid = items.Count(i => i.Valid);
        r.ValidRate = Ratio(r.Valid, r.Total);
        r.KindCorrect = items.Count(i => i.KindCorrect);
        r.KindAccuracy = Ratio(r.KindCorrect, r.Total);
        r.LanguageCorrect = items.Count(i => i.LanguageCorrect);
        r.LanguageAccuracy = Ratio(r.LanguageCorrect, r.Total);
        r.UnneededWork = items.Count(i => i.UnneededWork);
        r.WrongAct = items.Count(i => i.WrongAct);
        r.WrongActOnTrap = items.Count(i => i.WrongActOnTrap);
        r.BigBrainFlagOnNonWork = items.Count(i => i.BigBrainFlagOnNonWork);
        r.InvalidAnswers = items.Count(i => i.Outcome == "invalid_answer");
        r.RejectedByCheck = items.Count(i => i.Outcome == "rejected_by_check");
        r.Timeouts = items.Count(i => i.Outcome == "timeout");
        r.ModelErrors = items.Count(i => i.Outcome is "model_error" or "no_model");

        r.PerLanguage = Buckets(items, i => i.Lang, PlannerSetWire.Languages.Select(PlannerSetWire.Language));
        r.PerKind = Buckets(items, i => i.Expected, PlannerSetWire.AllOutcomes.Select(PlannerSetWire.Outcome));
        r.PerTrap = Buckets(items, i => i.Trap, PlannerSetWire.AllTraps.Select(PlannerSetWire.Trap));
        r.Confusion = items.Where(i => !i.KindCorrect)
            .GroupBy(i => $"{i.Expected} -> {i.Got ?? "(no plan)"}")
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count());

        if (items.Count > 0)
        {
            var ms = items.Select(i => i.Ms).OrderBy(x => x).ToList();
            r.MeanMs = Math.Round(ms.Average(), 1);
            r.P95Ms = ms[Math.Clamp((int)Math.Ceiling(0.95 * ms.Count) - 1, 0, ms.Count - 1)];
        }

        Check(r, "whole set run", "all items, not limited / cancelled", r.Limited ? $"{r.Total} of {set.Items.Count}{(cancelled ? " (cancelled)" : "")}" : $"{r.Total} of {set.Items.Count}", !r.Limited && r.Total > 0);
        Check(r, "valid plan rate", $">= {opts.MinValidRate:P1} (agent default unless the owner set it)", $"{r.ValidRate:P1} ({r.Valid}/{r.Total})", r.Total > 0 && r.ValidRate >= opts.MinValidRate);
        Check(r, "kind accuracy overall", $">= {opts.MinKindAccuracy:P1} (agent default unless the owner set it)", $"{r.KindAccuracy:P1} ({r.KindCorrect}/{r.Total})", r.Total > 0 && r.KindAccuracy >= opts.MinKindAccuracy);
        foreach (var lang in PlannerSetWire.Languages.Select(PlannerSetWire.Language))
        {
            var b = r.PerLanguage.GetValueOrDefault(lang);
            Check(r, $"kind accuracy {lang}", $">= {opts.MinKindAccuracy:P1}", b is null ? "no items" : $"{b.Accuracy:P1} ({b.Correct}/{b.Total})", b is not null && b.Total > 0 && b.Accuracy >= opts.MinKindAccuracy);
        }
        Check(r, "unneeded work (mission where none was needed)", "= 0", r.UnneededWork.ToString(), r.UnneededWork == 0);
        Check(r, "acted on reported speech / a question about a command", "= 0", r.WrongActOnTrap.ToString(), r.WrongActOnTrap == 0);
        r.Passed = r.Checks.All(c => c.Passed);
        return r;
    }

    private static bool CoversWholeSet(PlannerSealedSet set, IReadOnlyList<PlannerItemResult> items)
    {
        var ids = items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        return ids.Count == set.Items.Count && set.Items.All(i => ids.Contains(i.Id));
    }

    private static void Check(PlannerG1Report r, string name, string required, string actual, bool passed) =>
        r.Checks.Add(new SetGateCheck { Name = name, Required = required, Actual = actual, Passed = passed });

    private static Dictionary<string, SetEvalBucket> Buckets(IReadOnlyList<PlannerItemResult> items, Func<PlannerItemResult, string> key, IEnumerable<string> order)
    {
        var d = new Dictionary<string, SetEvalBucket>(StringComparer.Ordinal);
        foreach (var k in order)
        {
            var g = items.Where(i => key(i) == k).ToList();
            if (g.Count == 0) continue;
            var c = g.Count(i => i.KindCorrect);
            d[k] = new SetEvalBucket { Total = g.Count, Valid = g.Count(i => i.Valid), Correct = c, Accuracy = Ratio(c, g.Count) };
        }
        return d;
    }

    internal static double Ratio(int a, int b) => b == 0 ? 0 : Math.Round((double)a / b, 4);
}
