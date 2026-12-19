// W4Cc: command line parsing and refusals of vaani-eval.
using VAANI.Eval;
using Xunit;

namespace VAANI.Tests.Eval;

public sealed class EvalArgsTests
{
    private static EvalArgs P(params string[] a) => EvalArgs.Parse(a);

    [Fact]
    public void ValidEarsLine_ParsesEveryOption()
    {
        var a = P("ears", "--set", "s.json", "--endpoint", "http://127.0.0.1:8080", "--model", "m", "--key-env", "MY_KEY", "--out", "o",
            "--timeout-ms", "900", "--max-tokens", "64", "--limit", "5", "--min-act", "0.9");
        Assert.Equal(EvalCommand.Ears, a.Command);
        Assert.Equal("s.json", a.SetPath);
        Assert.Equal("MY_KEY", a.KeyEnv);
        Assert.Equal(900, a.TimeoutMs); Assert.Equal(64, a.MaxTokens); Assert.Equal(5, a.Limit);
        Assert.Equal(0.9, a.MinAct);
        Assert.False(a.AllowExternal); Assert.False(a.DryRun);
    }

    [Fact]
    public void DefaultsMatchPlan() { var a = P("planner", "--set", "s", "--dry-run"); Assert.Equal(0.95, a.MinAct); Assert.Equal(0.05, a.MaxUnneeded); Assert.Equal(0.05, a.MaxBadSmall); }

    [Fact]
    public void DryRun_NeedsNoEndpointOrModel_AndTakesMode()
    {
        Assert.Equal(DryRunMode.Oracle, P("ears", "--set", "s", "--dry-run").DryRunMode);
        Assert.Equal(DryRunMode.Wrong, P("ears", "--set", "s", "--dry-run", "wrong").DryRunMode);
        Assert.Equal(DryRunMode.Blank, P("ears", "--dry-run", "blank", "--set", "s").DryRunMode);
    }

    [Fact]
    public void AllCommand_TakesThreeSets_AndRunsThreeSuites()
    {
        var a = P("all", "--ears-set", "e", "--planner-set", "p", "--escalation-set", "x", "--dry-run");
        Assert.Equal(3, a.Suites.Count);
    }

    public static IEnumerable<object[]> Refusals() =>
    [
        [new string[] { }],                                                                             // no command
        [new[] { "frobnicate", "--set", "s", "--dry-run" }],                                           // unknown command
        [new[] { "ears", "--dry-run" }],                                                                // missing --set
        [new[] { "ears", "--set", "s", "--model", "m" }],                                               // missing endpoint
        [new[] { "ears", "--set", "s", "--endpoint", "http://127.0.0.1:1" }],                           // missing model
        [new[] { "ears", "--set", "s", "--dry-run", "--bogus" }],                                       // unknown option
        [new[] { "ears", "--set" }],                                                                    // option without value
        [new[] { "ears", "--set", "--dry-run" }],                                                       // value is an option
        [new[] { "ears", "--set", "s", "--dry-run", "sloppy" }],                                        // unknown dry-run mode
        [new[] { "ears", "--set", "s", "--dry-run", "--limit", "0" }],                                  // not positive
        [new[] { "ears", "--set", "s", "--dry-run", "--limit", "-3" }],
        [new[] { "ears", "--set", "s", "--dry-run", "--timeout-ms", "abc" }],
        [new[] { "ears", "--set", "s", "--dry-run", "--min-act", "1.5" }],                              // fraction out of range
        [new[] { "all", "--ears-set", "e", "--planner-set", "p", "--dry-run" }],                        // all missing a set
        [new[] { "all", "--set", "s", "--ears-set", "e", "--planner-set", "p", "--escalation-set", "x", "--dry-run" }],
    ];

    [Theory, MemberData(nameof(Refusals))]
    public void BadCommandLines_Throw(string[] args) => Assert.Throws<EvalArgsException>(() => EvalArgs.Parse(args));

    [Fact]
    public async Task Cli_BadLine_Exit2_PrintsUsage_WritesNoReport()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["frobnicate"]);
        Assert.Equal(2, r.Code);
        Assert.Contains("usage:", r.Stderr);
        Assert.False(Directory.Exists(r.OutDir));
    }

    [Fact]
    public async Task Cli_KeyEnvNotSet_Exit2_NamesTheVariable_NotAValue()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", "http://127.0.0.1:9", "--model", "m", "--key-env", "VAANI_NO_SUCH_KEY"]);
        Assert.Equal(2, r.Code);
        Assert.Contains("VAANI_NO_SUCH_KEY", r.Stderr);
    }
}
