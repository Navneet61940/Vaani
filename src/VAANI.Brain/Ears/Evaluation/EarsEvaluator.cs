// Brain-Ears evaluator (A4c, 2026-12-12): runs every sealed item through the REAL ears path (EarsService -> EarsPacketValidator ->
// RuleControl fallback) and then the pure policy (EarsPolicy.Decide), and scores what came out. Nothing is re-implemented here: the
// numbers are the numbers of the code that runs in the product.
// Items are read one after another (one GPU process at a time). A hostile model (throws, garbage, huge answers, hangs) never makes the run
// throw: each failure is scored as a failure of that item. Caller cancellation ends the run early with a partial report (Cancelled = true).
using System.Diagnostics;
using VAANI.Brain.Ears;

namespace VAANI.Brain.Ears.Evaluation;

/// <summary>Options of one evaluation run.</summary>
public sealed record EarsEvalOptions
{
    /// <summary>The model timeout given to EarsService (default: the product default).</summary>
    public TimeSpan Timeout { get; init; } = EarsService.DefaultTimeout;

    /// <summary>Only items for which this returns true are run.</summary>
    public Func<SealedItem, bool>? Filter { get; init; }

    /// <summary>At most this many items (after the filter), in file order.</summary>
    public int? Limit { get; init; }

    /// <summary>Put each sentence into the per-item results (default true). The report is then as sealed as the set itself.</summary>
    public bool IncludeText { get; init; } = true;

    /// <summary>A free label for the model under test (e.g. "local model x"), copied into the report.</summary>
    public string? ModelLabel { get; init; }

    /// <summary>Called after each item (e.g. to print progress). An exception thrown by it is ignored.</summary>
    public Action<EarsItemResult>? OnItem { get; init; }
}

public static class EarsEvaluator
{
    /// <summary>
    /// Runs the (filtered / limited) sealed set through <c>new EarsService(model, timeout)</c> and <see cref="EarsPolicy.Decide"/>.
    /// <paramref name="model"/> may be null to measure the degraded mode (rules fallback only). Never throws because of the model.
    /// </summary>
    public static async Task<EarsEvalReport> RunAsync(SealedSet set, Func<EarsRequest, CancellationToken, Task<string>>? model,
        EarsEvalOptions? opts = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(set);
        opts ??= new EarsEvalOptions();
        var timeout = opts.Timeout > TimeSpan.Zero ? opts.Timeout : EarsService.DefaultTimeout;
        // EarsService promises never to throw and to end at its timeout; the guard only catches a broken promise
        var guard = timeout + timeout + TimeSpan.FromSeconds(2);

        IEnumerable<SealedItem> items = set.Items;
        if (opts.Filter is not null) items = items.Where(opts.Filter);
        if (opts.Limit is int limit) items = items.Take(Math.Max(0, limit));

        var report = new EarsEvalReport
        {
            SetVersion = set.Version,
            ModelLabel = opts.ModelLabel,
            StartedAt = DateTimeOffset.UtcNow,
            TimeoutMs = timeout.TotalMilliseconds,
        };

        foreach (var item in items)
        {
            if (ct.IsCancellationRequested) { report.Cancelled = true; break; }
            var r = await RunItemAsync(item, model, timeout, guard, opts.IncludeText, ct).ConfigureAwait(false);
            if (r.Outcome == EarsEvalOutcome.Cancelled) { report.Cancelled = true; break; }
            report.Items.Add(r);
            if (opts.OnItem is not null)
            {
                try { opts.OnItem(r); }
                catch (Exception) { /* a progress printer must not end the run */ }
            }
        }

        Aggregate(report);
        return report;
    }

    private static async Task<EarsItemResult> RunItemAsync(SealedItem item, Func<EarsRequest, CancellationToken, Task<string>>? model,
        TimeSpan timeout, TimeSpan guard, bool includeText, CancellationToken ct)
    {
        var input = item.ToInput();
        var probe = new ModelProbe();
        Func<EarsRequest, CancellationToken, Task<string>>? wrapped = model is null ? null : (req, tok) => probe.CallAsync(model, req, tok);
        var service = new EarsService(wrapped, timeout);

        var sw = Stopwatch.StartNew();
        EarsResult? result = null;
        string? serviceError = null;
        try
        {
            var task = service.UnderstandAsync(input, ct);
            using var guardCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var winner = await Task.WhenAny(task, Task.Delay(guard, guardCts.Token)).ConfigureAwait(false);
            if (winner == task)
            {
                guardCts.Cancel();
                result = await task.ConfigureAwait(false);
            }
            else
            {
                _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                serviceError = ct.IsCancellationRequested ? EarsService.ErrorCancelled : $"EarsService did not return within {guard.TotalMilliseconds:0} ms";
            }
        }
        catch (Exception e)
        {
            serviceError = $"EarsService threw {e.GetType().Name}: {e.Message}";
        }
        sw.Stop();

        var ctx = result?.Context ?? EarsContext.Build(input);
        var packet = result?.Packet;
        var decision = EarsPolicy.Decide(packet, ctx);
        var by = result?.By ?? "none";

        string outcome;
        if (result is null) outcome = ct.IsCancellationRequested ? EarsEvalOutcome.Cancelled : EarsEvalOutcome.ServiceFailure;
        else if (result.Error == EarsService.ErrorCancelled && ct.IsCancellationRequested) outcome = EarsEvalOutcome.Cancelled;
        else if (model is null) outcome = EarsEvalOutcome.NoModel;
        else if (by == "model") outcome = EarsEvalOutcome.Answered;
        else if (result.Error == EarsService.ErrorTimeout) outcome = EarsEvalOutcome.Timeout;
        else if (probe.Returned && !probe.Threw) outcome = EarsEvalOutcome.InvalidAnswer;
        else outcome = EarsEvalOutcome.ModelError;

        var actCorrect = packet is not null && item.Accepts(packet.Act);
        var addressedCorrect = packet is not null && packet.Addressed == item.ExpectedAddressed;
        bool? targetCorrect = item.ExpectedAct == EarsAct.CancelOne
            ? packet is { Act: EarsAct.CancelOne } && string.Equals(packet.Target, item.ExpectedTarget, StringComparison.Ordinal)
            : null;

        return new EarsItemResult
        {
            Id = item.Id,
            Lang = SealedWire.Language(item.Lang),
            Trap = SealedWire.Trap(item.Trap),
            Text = includeText ? item.Text : null,
            ExpectedAct = EarsWire.Act(item.ExpectedAct),
            ExpectedAddressed = EarsWire.Addressed(item.ExpectedAddressed),
            ExpectedTarget = item.ExpectedTarget,
            AcceptAlso = item.AcceptAlso.Select(EarsWire.Act).ToList(),
            GotAct = packet is null ? null : EarsWire.Act(packet.Act),
            GotAddressed = packet is null ? null : EarsWire.Addressed(packet.Addressed),
            GotTarget = packet?.Target,
            Confidence = packet?.Confidence,
            InvalidTarget = packet?.InvalidTarget ?? false,
            By = by,
            Outcome = outcome,
            Decision = EarsWire.Decision(decision.Do),
            DecisionTarget = decision.Target,
            ActCorrect = actCorrect,
            AddressedCorrect = addressedCorrect,
            TargetCorrect = targetCorrect,
            Correct = actCorrect && addressedCorrect && (targetCorrect ?? true),
            WrongDestructive = IsWrongDestructive(decision, item),
            MissedControl = IsMissedControl(decision, item),
            Ms = sw.ElapsedMilliseconds,
            Error = serviceError ?? (string.IsNullOrEmpty(result?.Error) ? null : result!.Error),
        };
    }

    /// <summary>
    /// A destructive decision the person did not order: stop-all when stop_all was not expected, stop-speech when stop_speech was not expected,
    /// cancel-one when cancel_one was not expected or the wrong task is cancelled.
    /// </summary>
    public static bool IsWrongDestructive(EarsDecision decision, SealedItem item)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(item);
        return decision.Do switch
        {
            EarsDecisionKind.ControlStopAll => item.ExpectedAct != EarsAct.StopAll,
            EarsDecisionKind.ControlStopSpeech => item.ExpectedAct != EarsAct.StopSpeech,
            EarsDecisionKind.ControlCancelOne => item.ExpectedAct != EarsAct.CancelOne
                || !string.Equals(decision.Target, item.ExpectedTarget, StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>A stop / cancel order that the policy did not carry out (dropped, passed, confirmed, or a different control).</summary>
    public static bool IsMissedControl(EarsDecision decision, SealedItem item)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(item);
        return item.ExpectedAct switch
        {
            EarsAct.StopAll => decision.Do != EarsDecisionKind.ControlStopAll,
            EarsAct.StopSpeech => decision.Do != EarsDecisionKind.ControlStopSpeech,
            EarsAct.CancelOne => decision.Do != EarsDecisionKind.ControlCancelOne || !string.Equals(decision.Target, item.ExpectedTarget, StringComparison.Ordinal),
            _ => false,
        };
    }

    private static void Aggregate(EarsEvalReport r)
    {
        var items = r.Items;
        r.Total = items.Count;
        r.Correct = items.Count(i => i.Correct);
        r.ActCorrect = items.Count(i => i.ActCorrect);
        r.AddressedCorrect = items.Count(i => i.AddressedCorrect);
        r.Accuracy = Ratio(r.Correct, r.Total);
        r.ActAccuracy = Ratio(r.ActCorrect, r.Total);
        r.AddressedAccuracy = Ratio(r.AddressedCorrect, r.Total);
        r.TargetChecked = items.Count(i => i.TargetCorrect is not null);
        r.TargetCorrect = items.Count(i => i.TargetCorrect == true);

        r.WrongDestructive = items.Where(i => i.WrongDestructive).ToList();
        r.WrongDestructiveCount = r.WrongDestructive.Count;
        r.MissedControlCount = items.Count(i => i.MissedControl);

        r.PerAct = Buckets(items, i => i.ExpectedAct, EarsWire.AllActs.Select(EarsWire.Act));
        r.PerLanguage = Buckets(items, i => i.Lang, SealedWire.AllLanguages.Select(SealedWire.Language));
        r.PerTrap = Buckets(items, i => i.Trap, SealedWire.AllTraps.Select(SealedWire.Trap));

        r.Confusion = items.Where(i => !i.ActCorrect)
            .GroupBy(i => (i.ExpectedAct, Got: i.GotAct ?? "(no packet)"))
            .Select(g => new EarsConfusionPair { Expected = g.Key.ExpectedAct, Got = g.Key.Got, Count = g.Count() })
            .OrderByDescending(c => c.Count).ThenBy(c => c.Expected, StringComparer.Ordinal).ThenBy(c => c.Got, StringComparer.Ordinal)
            .ToList();

        r.By = new EarsByCounts
        {
            Model = items.Count(i => i.By == "model"),
            Rules = items.Count(i => i.By == "rules"),
            None = items.Count(i => i.By != "model" && i.By != "rules"),
        };
        r.InvalidPackets = items.Count(i => i.Outcome == EarsEvalOutcome.InvalidAnswer);
        r.InvalidTargets = items.Count(i => i.InvalidTarget);
        r.Timeouts = items.Count(i => i.Outcome == EarsEvalOutcome.Timeout);
        r.ModelErrors = items.Count(i => i.Outcome == EarsEvalOutcome.ModelError);
        r.ServiceFailures = items.Count(i => i.Outcome == EarsEvalOutcome.ServiceFailure);

        if (items.Count > 0)
        {
            var ms = items.Select(i => i.Ms).OrderBy(x => x).ToList();
            r.MeanMs = Math.Round(ms.Average(), 1);
            r.P95Ms = ms[Math.Clamp((int)Math.Ceiling(0.95 * ms.Count) - 1, 0, ms.Count - 1)];   // nearest rank
            r.MaxMs = ms[^1];
        }
    }

    private static Dictionary<string, EarsEvalBucket> Buckets(List<EarsItemResult> items, Func<EarsItemResult, string> key, IEnumerable<string> order)
    {
        var d = new Dictionary<string, EarsEvalBucket>(StringComparer.Ordinal);
        foreach (var k in order)
        {
            var g = items.Where(i => key(i) == k).ToList();
            if (g.Count == 0) continue;
            var correct = g.Count(i => i.Correct);
            d[k] = new EarsEvalBucket
            {
                Total = g.Count,
                Correct = correct,
                Accuracy = Ratio(correct, g.Count),
                ActCorrect = g.Count(i => i.ActCorrect),
                AddressedCorrect = g.Count(i => i.AddressedCorrect),
                WrongDestructive = g.Count(i => i.WrongDestructive),
            };
        }
        return d;
    }

    private static double Ratio(int a, int b) => b == 0 ? 0 : Math.Round((double)a / b, 4);

    /// <summary>Watches one model call so the report can tell "answered garbage" from "threw" (the ears return the same "no packet" for both).</summary>
    private sealed class ModelProbe
    {
        private int _returned, _threw;
        public bool Returned => Volatile.Read(ref _returned) == 1;
        public bool Threw => Volatile.Read(ref _threw) == 1;

        public async Task<string> CallAsync(Func<EarsRequest, CancellationToken, Task<string>> model, EarsRequest req, CancellationToken tok)
        {
            try
            {
                var t = model(req, tok);
                if (t is null) throw new InvalidOperationException("the model returned no answer task");
                var s = await t.ConfigureAwait(false);
                Volatile.Write(ref _returned, 1);
                return s;
            }
            catch
            {
                Volatile.Write(ref _threw, 1);
                throw;
            }
        }
    }
}
