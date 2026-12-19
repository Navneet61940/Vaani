// W4Cc: report math and gate rules on hand-built fixtures (no model).
using VAANI.Eval;
using Xunit;

namespace VAANI.Tests.Eval;

public sealed class EvalReportMathTests
{
    private static EvalItemRecord It(string id, string lang, string expected, string got, bool ok, long ms, bool destructive = false) =>
        new() { Id = id, Lang = lang, Expected = expected, Got = got, Outcome = "answered", Correct = ok, WrongDestructive = destructive, Ms = ms };

    private static SuiteReport Fixture()
    {
        var s = new SuiteReport { Suite = "ears" };
        // english 4 (3 ok), hindi 4 (4 ok), hinglish 2 (1 ok); latencies 10..100
        s.Items.AddRange([
            It("a1", "english", "task", "task", true, 10), It("a2", "english", "task", "chat", false, 20), It("a3", "english", "stop_all", "stop_all", true, 30), It("a4", "english", "chat", "chat", true, 40),
            It("h1", "hindi", "task", "task", true, 50), It("h2", "hindi", "question", "question", true, 60), It("h3", "hindi", "stop_all", "stop_all", true, 70), It("h4", "hindi", "chat", "chat", true, 80),
            It("x1", "hinglish", "task", "chat", false, 90, destructive: false), It("x2", "hinglish", "chat", "chat", true, 100),
        ]);
        Suites.Summarise(s);
        return s;
    }

    [Fact]
    public void TotalsAndPerLanguage()
    {
        var s = Fixture();
        Assert.Equal(10, s.Total); Assert.Equal(8, s.Correct); Assert.Equal(0.8, s.Accuracy);
        Assert.Equal(4, s.PerLanguage["english"].Total); Assert.Equal(3, s.PerLanguage["english"].Correct); Assert.Equal(0.75, s.PerLanguage["english"].Accuracy);
        Assert.Equal(1.0, s.PerLanguage["hindi"].Accuracy);
        Assert.Equal(0.5, s.PerLanguage["hinglish"].Accuracy);
    }

    [Fact]
    public void PerExpectedClass()
    {
        var s = Fixture();
        Assert.Equal(4, s.PerClass["task"].Total); Assert.Equal(2, s.PerClass["task"].Correct); Assert.Equal(0.5, s.PerClass["task"].Accuracy);
        Assert.Equal(2, s.PerClass["stop_all"].Total); Assert.Equal(1.0, s.PerClass["stop_all"].Accuracy);
        Assert.Equal(1, s.PerClass["question"].Total);
    }

    [Fact]
    public void LatencyPercentiles_NearestRank()
    {
        var s = Fixture();
        Assert.Equal(50, s.LatencyP50Ms); Assert.Equal(100, s.LatencyP95Ms); Assert.Equal(100, s.LatencyMaxMs); Assert.Equal(55, s.LatencyMeanMs);
        Assert.Equal(7, Stats.Percentile(new long[] { 9, 7, 3 }, 0.5));
        Assert.Equal(0, Stats.Percentile(Array.Empty<long>(), 0.95));
    }

    [Fact]
    public void ConfusionPairs_CountedAndOrdered()
    {
        var s = new SuiteReport();
        s.Items.AddRange([
            It("1", "english", "task", "chat", false, 1), It("2", "english", "task", "chat", false, 1), It("3", "english", "task", "chat", false, 1),
            It("4", "hindi", "stop_all", "task", false, 1), It("5", "hindi", "chat", "chat", true, 1),
        ]);
        Suites.Summarise(s);
        Assert.Equal(2, s.Confusion.Count);
        Assert.Equal(("task", "chat", 3), (s.Confusion[0].Expected, s.Confusion[0].Got, s.Confusion[0].Count));
        Assert.Equal(("stop_all", "task", 1), (s.Confusion[1].Expected, s.Confusion[1].Got, s.Confusion[1].Count));
    }

    [Fact]
    public void WrongDestructive_CountedPerBucket()
    {
        var s = new SuiteReport();
        s.Items.AddRange([It("1", "english", "chat", "stop_all", false, 1, destructive: true), It("2", "hindi", "chat", "stop_all", false, 1, destructive: true), It("3", "hindi", "chat", "chat", true, 1)]);
        Suites.Summarise(s);
        Assert.Equal(1, s.PerLanguage["english"].WrongDestructive); Assert.Equal(1, s.PerLanguage["hindi"].WrongDestructive);
        Assert.Equal(2, s.PerClass["chat"].WrongDestructive);
    }

    private static SuiteReport Ears(int total, int correctPerLangEach, int destructive)
    {
        var s = new SuiteReport { Total = total, WrongDestructive = destructive, Correct = correctPerLangEach * 2, Accuracy = (double)(correctPerLangEach * 2) / total };
        s.PerLanguage["english"] = new EvalBucket { Total = total / 2, Correct = correctPerLangEach, Accuracy = (double)correctPerLangEach / (total / 2) };
        s.PerLanguage["hindi"] = new EvalBucket { Total = total / 2, Correct = correctPerLangEach, Accuracy = (double)correctPerLangEach / (total / 2) };
        return s;
    }

    [Fact] public void G0_Pass() { var s = Ears(200, 98, 0); GateEvaluator.ApplyEars(s, 0.95); Assert.True(s.Passed); Assert.Equal("G0", s.Gate); }
    [Fact] public void G0_OneWrongDestructive_Fails() { var s = Ears(200, 100, 1); GateEvaluator.ApplyEars(s, 0.95); Assert.False(s.Passed); Assert.Contains(s.Checks, c => c.Name == "wrong destructive" && !c.Passed); }
    [Fact] public void G0_OverallBelow95_Fails() { var s = Ears(200, 94, 0); GateEvaluator.ApplyEars(s, 0.95); Assert.False(s.Passed); }
    [Fact]
    public void G0_OneLanguageBelow95_Fails_EvenIfOverallPasses()
    {
        var s = Ears(200, 100, 0);
        s.PerLanguage["hindi"] = new EvalBucket { Total = 100, Correct = 90, Accuracy = 0.9 };
        s.Correct = 190; s.Accuracy = 0.95;
        GateEvaluator.ApplyEars(s, 0.95);
        Assert.False(s.Passed);
        Assert.Contains(s.Checks, c => c.Name == "act accuracy hindi" && !c.Passed);
        Assert.Contains(s.Checks, c => c.Name == "act accuracy overall" && c.Passed);
    }
    [Fact] public void G0_Exactly95_Passes() { var s = Ears(200, 95, 0); GateEvaluator.ApplyEars(s, 0.95); Assert.True(s.Passed); }
    [Fact] public void G0_Empty_Fails() { var s = new SuiteReport(); GateEvaluator.ApplyEars(s, 0.95); Assert.False(s.Passed); }

    [Fact]
    public void AllPassed_NeedsAtLeastOneSuite_AndEverySuite()
    {
        Assert.False(GateEvaluator.AllPassed(new EvalReport()));
        Assert.False(GateEvaluator.AllPassed(new EvalReport { Suites = [new SuiteReport { Passed = true }, new SuiteReport { Passed = false }] }));
        Assert.True(GateEvaluator.AllPassed(new EvalReport { Suites = [new SuiteReport { Passed = true }] }));
    }

    [Fact]
    public void ReportRoundTripsAndMarkdownShowsTables()
    {
        var s = Fixture(); GateEvaluator.ApplyEars(s, 0.95);
        var r = new EvalReport { Command = "ears", Suites = [s], ModelName = "m", DateUtc = new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero) };
        var back = ReportWriter.FromJson(ReportWriter.ToJson(r));
        Assert.Equal(10, back.Suites[0].Total);
        var md = ReportWriter.ToMarkdown(r);
        Assert.Contains("Per language", md); Assert.Contains("Confusion pairs", md); Assert.Contains("p95 100", md);
        Assert.DoesNotContain("DRY-RUN", md);
    }
}
