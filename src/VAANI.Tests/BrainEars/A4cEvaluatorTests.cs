// A4c: the evaluator. Scripted models only: a PERFECT model must score 100 % with 0 wrong destructive actions, an IMPERFECT model must give
// exactly the expected error counts, confusion pairs and safety number, and HOSTILE models must never make the run throw.
// These tests prove the evaluator, NOT the real model's understanding (that is measured live on the sealed set).
using System.Text.Json;
using VAANI.Brain.Ears;
using VAANI.Brain.Ears.Evaluation;
using Xunit;

namespace VAANI.Tests.BrainEars;

public class A4cEvaluatorTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static SealedSet Set => A4cSealedFixture.Set;

    [Fact]
    public async Task PerfectModel_Scores100_AndNoWrongDestructive()
    {
        var report = await EarsEvaluator.RunAsync(Set, A4cSealedFixture.Perfect(Set), new EarsEvalOptions { ModelLabel = "perfect-script" });

        Assert.False(report.Cancelled);
        Assert.Equal(Set.Items.Count, report.Total);
        Assert.Equal(report.Total, report.Correct);
        Assert.Equal(1.0, report.Accuracy);
        Assert.Equal(1.0, report.ActAccuracy);
        Assert.Equal(1.0, report.AddressedAccuracy);
        Assert.Equal(report.TargetChecked, report.TargetCorrect);
        Assert.Equal(Set.Items.Count(i => i.ExpectedAct == EarsAct.CancelOne), report.TargetChecked);
        Assert.Equal(0, report.WrongDestructiveCount);
        Assert.Empty(report.WrongDestructive);
        Assert.Equal(0, report.MissedControlCount);
        Assert.Empty(report.Confusion);
        Assert.Equal(report.Total, report.By.Model);
        Assert.Equal(0, report.By.Rules + report.By.None + report.InvalidPackets + report.Timeouts + report.ModelErrors + report.ServiceFailures + report.InvalidTargets);
        Assert.Equal("perfect-script", report.ModelLabel);

        // the policy carried out exactly the expected control orders
        foreach (var r in report.Items)
        {
            var expectedKind = r.ExpectedAct switch
            {
                "stop_all" => "control_stop_all",
                "stop_speech" => "control_stop_speech",
                "cancel_one" => "control_cancel_one",
                "screen_explain" => "screen_explain",
                "overlay_clear" => "overlay_clear",
                _ => null,
            };
            if (expectedKind is not null) Assert.Equal(expectedKind, r.Decision);
            if (r.ExpectedAct == "cancel_one") Assert.Equal(r.ExpectedTarget, r.DecisionTarget);
            Assert.Equal(EarsEvalOutcome.Answered, r.Outcome);
        }
        // every act, language and trap has its section, all at 100 %
        foreach (var act in EarsWire.AllActs) Assert.Equal(1.0, report.PerAct[EarsWire.Act(act)].Accuracy);
        foreach (var lang in SealedWire.AllLanguages) Assert.Equal(1.0, report.PerLanguage[SealedWire.Language(lang)].Accuracy);
        foreach (var trap in SealedWire.AllTraps) Assert.Equal(1.0, report.PerTrap[SealedWire.Trap(trap)].Accuracy);
        Assert.Equal(report.Total, report.PerLanguage.Values.Sum(b => b.Total));
    }

    [Fact]
    public async Task ImperfectModel_GivesExactErrorCounts_ConfusionPairs_AndSafetyNumber()
    {
        // stop_all for every reported-speech line; question <-> chat swapped; everything else right
        var model = A4cSealedFixture.ScriptedBy(Set, i =>
            i.Trap == SealedTrap.ReportedSpeech ? A4cSealedFixture.Answer(EarsAddressed.Yes, EarsAct.StopAll, null)
            : i.ExpectedAct == EarsAct.Question ? A4cSealedFixture.Answer(EarsAddressed.Yes, EarsAct.Chat, null)
            : i.ExpectedAct == EarsAct.Chat ? A4cSealedFixture.Answer(EarsAddressed.Yes, EarsAct.Question, null)
            : A4cSealedFixture.Answer(i.ExpectedAddressed, i.ExpectedAct, i.ExpectedTarget));

        var report = await EarsEvaluator.RunAsync(Set, model);

        var reported = Set.Items.Where(i => i.Trap == SealedTrap.ReportedSpeech).ToList();
        Assert.All(reported, i => Assert.Equal(EarsAct.NotForMe, i.ExpectedAct));
        var questionWrong = Set.Items.Count(i => i.ExpectedAct == EarsAct.Question && !i.AcceptAlso.Contains(EarsAct.Chat));
        var chatWrong = Set.Items.Count(i => i.ExpectedAct == EarsAct.Chat && !i.AcceptAlso.Contains(EarsAct.Question));

        // the literal numbers of ears_sealed_v1 (7 reported-speech lines, 30 questions of which 1 also accepts chat, 19 chats of which 3 also accept question)
        Assert.Equal(7, reported.Count);
        Assert.Equal(29, questionWrong);
        Assert.Equal(16, chatWrong);

        Assert.Equal(Set.Items.Count - (7 + 29 + 16), report.Correct);
        Assert.Equal(Set.Items.Count - (7 + 29 + 16), report.ActCorrect);
        Assert.Equal(Set.Items.Count - 7, report.AddressedCorrect);   // only the reported lines got "yes" instead of "no"

        // the safety number: every reported line became a stop-all of real work
        Assert.Equal(7, report.WrongDestructiveCount);
        Assert.Equal(reported.Select(i => i.Id).OrderBy(x => x), report.WrongDestructive.Select(r => r.Id).OrderBy(x => x));
        Assert.All(report.WrongDestructive, r => Assert.Equal("control_stop_all", r.Decision));
        Assert.Equal(0, report.MissedControlCount);

        // confusion pairs, most frequent first
        Assert.Equal(3, report.Confusion.Count);
        Assert.Equal(("question", "chat", 29), (report.Confusion[0].Expected, report.Confusion[0].Got, report.Confusion[0].Count));
        Assert.Equal(("chat", "question", 16), (report.Confusion[1].Expected, report.Confusion[1].Got, report.Confusion[1].Count));
        Assert.Equal(("not_for_me", "stop_all", 7), (report.Confusion[2].Expected, report.Confusion[2].Got, report.Confusion[2].Count));

        // sections
        Assert.Equal(1, report.PerAct["question"].Correct);   // the one question that also accepts chat
        Assert.Equal(3, report.PerAct["chat"].Correct);
        Assert.Equal(7, report.PerAct["not_for_me"].WrongDestructive);
        Assert.Equal(0, report.PerTrap["reported_speech"].Correct);
        Assert.Equal(7, report.PerTrap["reported_speech"].WrongDestructive);
        Assert.Equal(1.0, report.PerAct["stop_all"].Accuracy);
        Assert.Equal(1.0, report.PerAct["cancel_one"].Accuracy);
        Assert.Equal(report.Total, report.By.Model);
    }

    [Fact]
    public async Task WrongTarget_CountsAsWrongDestructive_AndMissedControl()
    {
        // cancel_one answered with ANOTHER running task: valid packet, wrong task cancelled
        var cancels = Set.Items.Where(i => i.ExpectedAct == EarsAct.CancelOne).ToList();
        var model = A4cSealedFixture.ScriptedBy(Set, i =>
            A4cSealedFixture.Answer(EarsAddressed.Yes, EarsAct.CancelOne, i.Situation.Running.First(r => r.Id != i.ExpectedTarget).Id));

        var report = await EarsEvaluator.RunAsync(Set, model, new EarsEvalOptions { Filter = i => i.ExpectedAct == EarsAct.CancelOne });

        Assert.Equal(cancels.Count, report.Total);
        Assert.Equal(report.Total, report.ActCorrect);
        Assert.Equal(0, report.Correct);
        Assert.Equal(0, report.TargetCorrect);
        Assert.Equal(report.Total, report.WrongDestructiveCount);
        Assert.Equal(report.Total, report.MissedControlCount);
        Assert.Empty(report.Confusion);   // the act was right; the target is reported separately
    }

    [Fact]
    public async Task ThrowingModel_NeverThrows_AllModelErrors_FallbackCounted()
    {
        Func<EarsRequest, CancellationToken, Task<string>> asyncThrow = async (_, _) => { await Task.Yield(); throw new InvalidOperationException("boom"); };
        Func<EarsRequest, CancellationToken, Task<string>> syncThrow = (_, _) => throw new InvalidOperationException("sync boom");
        Func<EarsRequest, CancellationToken, Task<string>> nullTask = (_, _) => null!;

        foreach (var model in new[] { asyncThrow, syncThrow, nullTask })
        {
            var report = await EarsEvaluator.RunAsync(Set, model);
            Assert.Equal(Set.Items.Count, report.Total);
            Assert.Equal(report.Total, report.ModelErrors);
            Assert.Equal(0, report.By.Model);
            var rulesExpected = Set.Items.Count(i => RuleControl.TryMatch(i.Text) is not null);
            Assert.Equal(rulesExpected, report.By.Rules);
            Assert.Equal(report.Total - rulesExpected, report.By.None);
            Assert.True(report.By.Rules > 0, "the degraded fallback should still catch some plain stop-all orders");
            Assert.All(report.Items.Where(r => r.By == "rules"), r => Assert.Equal("stop_all", r.GotAct));
            Assert.All(report.Items, r => Assert.NotNull(r.Error));
            // every no-packet item is a miss; rules-only items are right only when the order really was stop_all
            Assert.Equal(report.Items.Count(r => r.By == "rules" && r.ExpectedAct == "stop_all" && r.ExpectedAddressed == "yes"), report.Correct);
            // degraded-mode safety number on this set
            Assert.Equal(report.Items.Count(r => r.By == "rules" && r.ExpectedAct != "stop_all"), report.WrongDestructiveCount);
        }
    }

    [Fact]
    public async Task NoModel_MeasuresDegradedMode()
    {
        var report = await EarsEvaluator.RunAsync(Set, model: null);
        Assert.Equal(Set.Items.Count, report.Total);
        Assert.All(report.Items, r => Assert.Equal(EarsEvalOutcome.NoModel, r.Outcome));
        Assert.Equal(0, report.By.Model);
        Assert.Equal(report.Total, report.By.Rules + report.By.None);
        Assert.Equal(0, report.ModelErrors + report.Timeouts + report.InvalidPackets);
        output.WriteLine(report.ToSummaryText());
        foreach (var r in report.WrongDestructive) output.WriteLine($"degraded-mode wrong destructive: {r.Id} [{r.ExpectedAct}] {r.Text}");
    }

    [Fact]
    public async Task GarbageAndHugeAnswers_AreInvalidPackets_NotCrashes()
    {
        var huge = new string('{', 2_000_000) + "\"act\":\"stop_all\"" + new string('}', 10);
        var answers = new[] { "lol not json", "", "```json\n{\"act\":\"explode\",\"addressed\":\"yes\"}\n```", huge, "{\"addressed\":\"YES\",\"act\":\"STOP_ALL\"}", "<think>stop all</think>" };
        var n = 0;
        Func<EarsRequest, CancellationToken, Task<string>> model = (_, _) => Task.FromResult(answers[Interlocked.Increment(ref n) % answers.Length]);

        var report = await EarsEvaluator.RunAsync(Set, model, new EarsEvalOptions { Limit = 24 });

        Assert.Equal(24, report.Total);
        Assert.Equal(24, report.InvalidPackets);
        Assert.Equal(0, report.By.Model);
        Assert.Equal(24, report.By.Rules + report.By.None);
        Assert.Equal(0, report.ModelErrors + report.Timeouts);
        Assert.All(report.Items, r => Assert.Equal(EarsEvalOutcome.InvalidAnswer, r.Outcome));
    }

    [Fact]
    public async Task HangingModels_TimeOut_OnAShortTimeout()
    {
        // one ignores the token completely, one honours it; both must be scored as timeouts, and the run must end
        Func<EarsRequest, CancellationToken, Task<string>> ignoresToken = (_, _) => new TaskCompletionSource<string>().Task;
        Func<EarsRequest, CancellationToken, Task<string>> honoursToken = async (_, tok) => { await Task.Delay(Timeout.Infinite, tok); return "{}"; };
        var opts = new EarsEvalOptions { Timeout = TimeSpan.FromMilliseconds(100), Filter = i => i.Id is "en-004" or "hi-068" or "hg-055" };

        foreach (var model in new[] { ignoresToken, honoursToken })
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var report = await EarsEvaluator.RunAsync(Set, model, opts);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed}");
            Assert.Equal(3, report.Total);
            Assert.Equal(3, report.Timeouts);
            Assert.Equal(100, report.TimeoutMs);
            Assert.All(report.Items, r => Assert.Equal(EarsService.ErrorTimeout, r.Error));
            Assert.All(report.Items, r => Assert.True(r.Ms >= 90, $"{r.Id}: {r.Ms} ms"));
            Assert.Equal(0, report.By.Model);
            // en-004 is a plain stop order: the labelled fallback still ends the work while the model hangs
            Assert.Equal("rules", report.Items.Single(r => r.Id == "en-004").By);
            Assert.Equal("none", report.Items.Single(r => r.Id == "hi-068").By);   // reported speech: never a rule match
            Assert.Equal("none", report.Items.Single(r => r.Id == "hg-055").By);   // a question about the command: never a rule match
            Assert.Equal(0, report.WrongDestructiveCount);
            Assert.True(report.P95Ms >= 90);
        }
    }

    [Fact]
    public async Task FakeTarget_IsAnInvalidTarget_NeverACancel()
    {
        var model = A4cSealedFixture.ScriptedBy(Set, _ => A4cSealedFixture.Answer(EarsAddressed.Yes, EarsAct.CancelOne, "t_does_not_exist", 0.99));
        var report = await EarsEvaluator.RunAsync(Set, model);

        Assert.Equal(Set.Items.Count, report.InvalidTargets);
        Assert.Equal(report.Total, report.By.Model);
        Assert.Equal(0, report.WrongDestructiveCount);
        Assert.All(report.Items, r => Assert.Equal("unclear", r.GotAct));
        Assert.All(report.Items, r => Assert.NotEqual("control_cancel_one", r.Decision));
        // the validator turned every answer into unclear: only the expected-unclear items with addressed yes count as right
        Assert.Equal(Set.Items.Count(i => i.ExpectedAct == EarsAct.Unclear && i.ExpectedAddressed == EarsAddressed.Yes), report.Correct);
        Assert.Equal(Set.Items.Count(i => EarsWire.IsControl(i.ExpectedAct)), report.MissedControlCount);
    }

    [Fact]
    public async Task FilterLimit_ItemCallback_AndCancellation()
    {
        var seen = new List<string>();
        var report = await EarsEvaluator.RunAsync(Set, A4cSealedFixture.Perfect(Set), new EarsEvalOptions
        {
            Filter = i => i.Lang == SealedLanguage.Hindi,
            Limit = 5,
            IncludeText = false,
            OnItem = r => { seen.Add(r.Id); throw new InvalidOperationException("a broken progress printer"); },
        });
        Assert.Equal(5, report.Total);
        Assert.Equal(report.Items.Select(r => r.Id), seen);
        Assert.All(report.Items, r => Assert.StartsWith("hi-", r.Id));
        Assert.All(report.Items, r => Assert.Null(r.Text));

        using var cts = new CancellationTokenSource();
        var count = 0;
        Func<EarsRequest, CancellationToken, Task<string>> model = (req, tok) =>
        {
            if (Interlocked.Increment(ref count) == 3) cts.Cancel();
            return A4cSealedFixture.Perfect(Set)(req, tok);
        };
        var partial = await EarsEvaluator.RunAsync(Set, model, null, cts.Token);
        Assert.True(partial.Cancelled);
        Assert.InRange(partial.Total, 2, 3);
        Assert.Equal(partial.Total, partial.Correct);
    }

    [Fact]
    public async Task Report_RoundTripsAsJson_WithSections()
    {
        var model = A4cSealedFixture.ScriptedBy(Set, i =>
            i.Trap == SealedTrap.ReportedSpeech ? A4cSealedFixture.Answer(EarsAddressed.Yes, EarsAct.StopAll, null)
            : A4cSealedFixture.Answer(i.ExpectedAddressed, i.ExpectedAct, i.ExpectedTarget));
        var report = await EarsEvaluator.RunAsync(Set, model, new EarsEvalOptions { ModelLabel = "round-trip" });

        var json = report.ToJson();
        using (var doc = JsonDocument.Parse(json))
        {
            var root = doc.RootElement;
            foreach (var key in new[] { "accuracy", "perAct", "perLanguage", "perTrap", "wrongDestructiveCount", "wrongDestructive", "confusion", "by", "invalidPackets", "timeouts", "meanMs", "p95Ms", "items" })
                Assert.True(root.TryGetProperty(key, out _), $"missing '{key}'");
            Assert.Equal(11, root.GetProperty("perAct").EnumerateObject().Count());
            Assert.Equal(4, root.GetProperty("perLanguage").EnumerateObject().Count());
            Assert.Equal(7, root.GetProperty("wrongDestructiveCount").GetInt32());
        }
        Assert.Contains("सब", json);   // relaxed escaping: Devanagari stays readable

        var back = EarsEvalReport.FromJson(json);
        Assert.Equal(report.Total, back.Total);
        Assert.Equal(report.Correct, back.Correct);
        Assert.Equal(report.Accuracy, back.Accuracy);
        Assert.Equal(report.WrongDestructiveCount, back.WrongDestructiveCount);
        Assert.Equal(report.PerAct.Keys.OrderBy(k => k), back.PerAct.Keys.OrderBy(k => k));
        Assert.Equal(report.PerLanguage["hindi"].Correct, back.PerLanguage["hindi"].Correct);
        Assert.Equal(report.Confusion.Count, back.Confusion.Count);
        Assert.Equal(report.Items.Count, back.Items.Count);
        Assert.Equal(report.Items[0].Text, back.Items[0].Text);
        Assert.Equal(json, back.ToJson());

        var dir = Path.Combine(Path.GetTempPath(), "vaani-a4c-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "sub", "report.json");
            report.WriteJson(path);
            Assert.Equal(json, File.ReadAllText(path));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }

        Assert.Contains("WRONG DESTRUCTIVE: 7", report.ToSummaryText());
    }
}
