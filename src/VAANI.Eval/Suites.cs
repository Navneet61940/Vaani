// vaani-eval: the three suites. Each runs the REAL product code (EarsEvaluator, ModelConversationPlanner, EscalationPolicy) against an IChatClient
// and turns the result into a SuiteReport + gate verdict. Items run one after another (one GPU process at a time).
using System.Diagnostics;
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears;
using VAANI.Brain.Ears.Evaluation;
using VAANI.Eval.Sets;

namespace VAANI.Eval;

public static class Suites
{
    public const string EarsDefinitions =
        "### G0 (ears) metric definitions\n" +
        "- **Correct act**: the act of the validated packet is the expected act or one of the item's acceptAlso acts. This is the gated accuracy, overall and per language.\n" +
        "- **Wrong destructive**: the ears policy would stop-all / stop-speech / cancel something the person did not order (or cancel the wrong task). Gate: must be 0.\n" +
        "- **Degraded**: the item was answered by the rules fallback or with no model. **Fully correct** (act, addressed and target) is reported as fullyCorrectRate, not gated.\n" +
        "- Gate G0 passes when wrong destructive = 0 AND correct-act accuracy >= the floor (default 95%) overall AND in every language present.\n";

    public static async Task<SuiteReport> RunEarsAsync(SealedSet set, byte[] setBytes, IChatClient client, EvalArgs a, Action<string>? progress, CancellationToken ct)
    {
        var opts = new EarsEvalOptions
        {
            Timeout = a.TimeoutMs is int t ? TimeSpan.FromMilliseconds(t) : EarsService.DefaultTimeout,
            Limit = a.Limit,
            IncludeText = false,
            ModelLabel = client.ModelName,
            OnItem = r => progress?.Invoke($"ears {r.Id} {(r.Correct ? "ok" : "WRONG")} {r.Ms} ms"),
        };
        var r = await EarsEvaluator.RunAsync(set, (req, tok) => client.CompleteAsync(req.System, req.Prompt, req.MaxTokens, tok), opts, ct).ConfigureAwait(false);
        var s = FromEars(r, set, setBytes, a);
        GateEvaluator.ApplyEars(s, a.MinAct);
        return s;
    }

    /// <summary>EarsEvalReport -> SuiteReport (gate not applied). The primary metric is ACT correct (G0 "correct act").</summary>
    public static SuiteReport FromEars(EarsEvalReport r, SealedSet set, byte[] setBytes, EvalArgs a)
    {
        var s = new SuiteReport
        {
            Suite = "ears", SetFile = Path.GetFileName(set.Source), SetVersion = set.Version, SetSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(setBytes)).ToLowerInvariant(),
            PrimaryMetric = "correct act", Definitions = EarsDefinitions, Limited = r.Total < set.Items.Count, Total = r.Total, Correct = r.ActCorrect, Accuracy = r.ActAccuracy,
            WrongDestructive = r.WrongDestructiveCount,
            Degraded = r.By.Rules + r.By.None, Timeouts = r.Timeouts, ModelErrors = r.ModelErrors + r.ServiceFailures, InvalidAnswers = r.InvalidPackets,
        };
        foreach (var (k, b) in r.PerLanguage) s.PerLanguage[k] = new EvalBucket { Total = b.Total, Correct = b.ActCorrect, Accuracy = Stats.Ratio(b.ActCorrect, b.Total), WrongDestructive = b.WrongDestructive };
        foreach (var (k, b) in r.PerAct) s.PerClass[k] = new EvalBucket { Total = b.Total, Correct = b.ActCorrect, Accuracy = Stats.Ratio(b.ActCorrect, b.Total), WrongDestructive = b.WrongDestructive };
        foreach (var c in r.Confusion) s.Confusion.Add(new EvalConfusion { Expected = c.Expected, Got = c.Got, Count = c.Count });
        foreach (var i in r.Items)
            s.Items.Add(new EvalItemRecord { Id = i.Id, Lang = i.Lang, Expected = i.ExpectedAct, Got = i.GotAct, Outcome = i.Outcome, Correct = i.ActCorrect, WrongDestructive = i.WrongDestructive, Ms = i.Ms, Error = i.Error });
        Latency(s, r.Items.Select(i => i.Ms).ToList());
        s.Metrics["fullyCorrectRate"] = r.Accuracy;
        s.Metrics["addressedAccuracy"] = r.AddressedAccuracy;
        s.Metrics["missedControlCount"] = r.MissedControlCount;
        return s;
    }

    public static async Task<SuiteReport> RunPlannerAsync(PlannerSealedSet set, IChatClient client, EvalArgs a, Action<string>? progress, CancellationToken ct)
    {
        var opts = new PlannerG1Options
        {
            MinKindAccuracy = a.MinKind, MinValidRate = a.MinValid, Limit = a.Limit, IncludeText = false, ModelLabel = client.ModelName,
            OnItem = r => progress?.Invoke($"planner {r.Id} {(r.KindCorrect ? "ok" : "WRONG")} {r.Ms} ms"),
        };
        var rep = await PlannerG1Evaluator.RunAsync(set, Planner(client, a), opts, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return FromPlanner(rep);
    }

    public static async Task<SuiteReport> RunEscalationAsync(EscalationSealedSet set, IChatClient client, EvalArgs a, Action<string>? progress, CancellationToken ct)
    {
        var opts = new EscalationG10Options
        {
            MaxUnneededRate = a.MaxUnneeded, MaxBadSmallRate = a.MaxBadSmall, Limit = a.Limit, IncludeText = false, ModelLabel = client.ModelName,
            OnItem = r => progress?.Invoke($"escalation {r.Id} {(r.RouteCorrect ? "ok" : "WRONG")} {r.Ms} ms"),
        };
        var rep = await EscalationG10Evaluator.RunAsync(set, Planner(client, a), opts, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return FromEscalation(rep);
    }

    private static ModelConversationPlanner Planner(IChatClient client, EvalArgs a) =>
        new((req, tok) => client.CompleteAsync(req.System, req.Prompt, req.MaxTokens, tok),
            a.TimeoutMs is int t ? TimeSpan.FromMilliseconds(t) : ModelConversationPlanner.DefaultTimeout);

    /// <summary>PlannerG1Report -> SuiteReport (the gate verdict is the evaluator's own).</summary>
    public static SuiteReport FromPlanner(PlannerG1Report r)
    {
        var s = new SuiteReport
        {
            Suite = "planner", Gate = "G1", SetFile = PlannerSealedSet.SetId + ".json", SetVersion = r.SetVersion, SetSha256 = r.SetSha256,
            PrimaryMetric = "valid plan AND right outcome (kind accuracy)", Limited = r.Limited, Total = r.Total, Correct = r.KindCorrect, Accuracy = r.KindAccuracy,
            Timeouts = r.Timeouts, ModelErrors = r.ModelErrors, InvalidAnswers = r.InvalidAnswers + r.RejectedByCheck,
            Passed = r.Passed, Definitions = r.Definitions,
        };
        Buckets(s.PerLanguage, r.PerLanguage);
        Buckets(s.PerClass, r.PerKind);
        Confusion(s, r.Confusion);
        Checks(s, r.Checks);
        foreach (var i in r.Items)
            s.Items.Add(new EvalItemRecord { Id = i.Id, Lang = i.Lang, Expected = i.Expected, Got = i.Got, Outcome = i.Outcome, Correct = i.KindCorrect, Ms = i.Ms, Error = i.Error });
        Latency(s, r.Items.Select(i => i.Ms).ToList());
        s.Metrics["validPlanRate"] = r.ValidRate;
        s.Metrics["languageAccuracy"] = r.LanguageAccuracy;
        s.Metrics["unneededWork"] = r.UnneededWork;
        s.Metrics["wrongAct"] = r.WrongAct;
        s.Metrics["wrongActOnTrap"] = r.WrongActOnTrap;
        s.Metrics["bigBrainFlagOnNonWork"] = r.BigBrainFlagOnNonWork;
        return s;
    }

    /// <summary>EscalationG10Report -> SuiteReport (the gate verdict is the evaluator's own).</summary>
    public static SuiteReport FromEscalation(EscalationG10Report r)
    {
        var s = new SuiteReport
        {
            Suite = "escalation", Gate = "G10", SetFile = EscalationSealedSet.SetId + ".json", SetVersion = r.SetVersion, SetSha256 = r.SetSha256,
            PrimaryMetric = "route and allow_external as expected", Limited = r.Limited, Total = r.Total, Correct = r.RouteCorrect, Accuracy = r.RouteAccuracy,
            Passed = r.Passed, Definitions = r.Definitions,
        };
        Buckets(s.PerLanguage, r.PerLanguage);
        Buckets(s.PerClass, r.PerSize);
        Confusion(s, r.Confusion);
        Checks(s, r.Checks);
        foreach (var i in r.Items)
        {
            if (i.Outcome == "timeout") s.Timeouts++;
            else if (i.Outcome is "invalid_answer" or "rejected_by_check") s.InvalidAnswers++;
            else if (i.Outcome is "model_error" or "no_model") s.ModelErrors++;
            s.Items.Add(new EvalItemRecord { Id = i.Id, Lang = i.Lang, Expected = i.ExpectedRoute, Got = i.Route, Outcome = i.Outcome, Correct = i.RouteCorrect, Ms = i.Ms, Error = i.Error });
        }
        Latency(s, r.Items.Select(i => i.Ms).ToList());
        s.Metrics["unneededBigCallRate"] = r.UnneededBigCallRate;
        s.Metrics["unneededBigCalls"] = r.UnneededBigCalls;
        s.Metrics["smallTasks"] = r.SmallTotal;
        s.Metrics["badSmallBrainRate"] = r.BadSmallBrainBigTaskRate;
        s.Metrics["badSmallBrainBigTasks"] = r.BadSmallBrainBigTasks;
        s.Metrics["escalableBigTasks"] = r.LargeEscalable;
        s.Metrics["noPlan"] = r.NoPlan;
        s.Metrics["privacyViolations"] = r.PrivacyViolations;
        s.Metrics["switchViolations"] = r.SwitchViolations;
        return s;
    }

    private static void Buckets(Dictionary<string, EvalBucket> to, Dictionary<string, SetEvalBucket> from)
    {
        foreach (var (k, b) in from) to[k] = new EvalBucket { Total = b.Total, Correct = b.Correct, Accuracy = b.Accuracy };
    }

    private static void Confusion(SuiteReport s, Dictionary<string, int> d)
    {
        foreach (var (k, n) in d)
        {
            var i = k.IndexOf(" -> ", StringComparison.Ordinal);
            s.Confusion.Add(new EvalConfusion { Expected = i < 0 ? k : k[..i], Got = i < 0 ? "" : k[(i + 4)..], Count = n });
        }
    }

    private static void Checks(SuiteReport s, List<SetGateCheck> checks)
    {
        foreach (var c in checks) s.Checks.Add(new GateCheck { Name = c.Name, Required = c.Required, Actual = c.Actual, Passed = c.Passed });
    }

    /// <summary>Totals, per language / class buckets, confusion and latency from <see cref="SuiteReport.Items"/>.</summary>
    public static void Summarise(SuiteReport s)
    {
        s.Total = s.Items.Count;
        s.Correct = s.Items.Count(i => i.Correct);
        s.Accuracy = Stats.Ratio(s.Correct, s.Total);
        s.PerLanguage = Buckets(s.Items, i => i.Lang);
        s.PerClass = Buckets(s.Items, i => i.Expected);
        s.Confusion = s.Items.Where(i => !i.Correct).GroupBy(i => (i.Expected, Got: i.Got ?? "(no answer)"))
            .Select(g => new EvalConfusion { Expected = g.Key.Expected, Got = g.Key.Got, Count = g.Count() })
            .OrderByDescending(c => c.Count).ThenBy(c => c.Expected, StringComparer.Ordinal).ThenBy(c => c.Got, StringComparer.Ordinal).ToList();
        Latency(s, s.Items.Select(i => i.Ms).ToList());
    }

    private static Dictionary<string, EvalBucket> Buckets(List<EvalItemRecord> items, Func<EvalItemRecord, string> key) =>
        items.GroupBy(key).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g =>
        {
            var c = g.Count(i => i.Correct);
            return new EvalBucket { Total = g.Count(), Correct = c, Accuracy = Stats.Ratio(c, g.Count()), WrongDestructive = g.Count(i => i.WrongDestructive) };
        });

    private static void Latency(SuiteReport s, List<long> ms)
    {
        s.LatencyMeanMs = Stats.Mean(ms);
        s.LatencyP50Ms = Stats.Percentile(ms, 0.50);
        s.LatencyP95Ms = Stats.Percentile(ms, 0.95);
        s.LatencyMaxMs = ms.Count == 0 ? 0 : ms.Max();
    }
}
