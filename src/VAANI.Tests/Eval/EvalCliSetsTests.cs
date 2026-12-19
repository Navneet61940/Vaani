// W4Cc: the CLI against the SHIPPED planner / escalation sealed sets (dry run, scripted model).
using VAANI.Eval;
using Xunit;

namespace VAANI.Tests.Eval;

public sealed class EvalCliSetsTests
{
    [Fact]
    public async Task Planner_DryRunOracle_OnShippedSet_Passes_AndIsLabelled()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["planner", "--set", SealedSetLoaderTests.PlannerPath, "--dry-run"]);
        Assert.True(r.Code == 0, r.Stderr + r.Stdout);
        var rep = ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath));
        Assert.Equal(90, rep.Suites[0].Total); Assert.Equal("G1", rep.Suites[0].Gate);
        Assert.Contains("DRY-RUN: scripted model, not a measurement", File.ReadAllText(r.ReportMdPath));
    }

    [Fact]
    public async Task Escalation_DryRunOracle_OnShippedSet_Passes()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["escalation", "--set", SealedSetLoaderTests.EscalationPath, "--dry-run"]);
        Assert.True(r.Code == 0, r.Stderr + r.Stdout);
        var rep = ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath));
        Assert.Equal(100, rep.Suites[0].Total); Assert.Equal("G10", rep.Suites[0].Gate);
    }

    [Fact]
    public async Task Planner_DryRunWrong_FailsGate()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["planner", "--set", SealedSetLoaderTests.PlannerPath, "--dry-run", "wrong"]);
        Assert.Equal(1, r.Code);
    }

    [Fact]
    public async Task All_DryRun_RunsThreeSuites_AndPasses()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["all", "--ears-set", EvalKit.EarsSetPath(), "--planner-set", SealedSetLoaderTests.PlannerPath, "--escalation-set", SealedSetLoaderTests.EscalationPath, "--dry-run"]);
        Assert.True(r.Code == 0, r.Stderr + r.Stdout);
        Assert.Equal(["ears", "planner", "escalation"], ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath)).Suites.Select(s => s.Suite).ToArray());
    }

    [Fact]
    public async Task Planner_BrokenSet_Exit3()
    {
        using var t = new TempDir();
        File.WriteAllText(t.Combine("p.json"), "{\"set_id\":\"planner_sealed_v1\",\"items\":[]}");
        Assert.Equal(3, (await EvalKit.RunAsync(t, ["planner", "--set", t.Combine("p.json"), "--dry-run"])).Code);
    }

    [Fact]
    public async Task Planner_OverHttp_Timeout_And_Non200()
    {
        using var t = new TempDir();
        using var slow = new FakeChatServer(async (_, _, ct) => { try { await Task.Delay(8000, ct); } catch (OperationCanceledException) { } return (200, EvalKit.Chat("{}")); });
        var r = await EvalKit.RunAsync(t, ["planner", "--set", SealedSetLoaderTests.PlannerPath, "--endpoint", slow.Url, "--model", "fake", "--limit", "2", "--timeout-ms", "300"]);
        Assert.Equal(1, r.Code);
        Assert.Equal(2, ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath)).Suites[0].Timeouts);

        using var t2 = new TempDir();
        using var bad = new FakeChatServer((_, _, _) => Task.FromResult((500, "{\"error\":\"x\"}")));
        var r2 = await EvalKit.RunAsync(t2, ["planner", "--set", SealedSetLoaderTests.PlannerPath, "--endpoint", bad.Url, "--model", "fake", "--limit", "3"]);
        Assert.Equal(1, r2.Code);
        Assert.Equal(3, bad.Requests);
    }
}
