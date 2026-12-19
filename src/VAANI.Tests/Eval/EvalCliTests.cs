// W4Cc: end-to-end CLI runs in process (dry run, exit codes, external endpoint warning, key never in output).
using VAANI.Eval;
using Xunit;

namespace VAANI.Tests.Eval;

public sealed class EvalCliTests
{
    private const string KeyVar = "VAANI_EVAL_TEST_KEY";
    private const string Sentinel = "sk-SENTINEL-9f3a7c1e-DO-NOT-LEAK";
    private static Func<string, string?> Env => n => n == KeyVar ? Sentinel : null;

    [Fact]
    public async Task DryRun_Oracle_Ears_PassesAndWritesLabelledFiles()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--dry-run"]);
        Assert.Equal(0, r.Code);
        Assert.True(File.Exists(r.ReportJsonPath)); Assert.True(File.Exists(r.ReportMdPath));
        Assert.Contains("DRY-RUN: scripted model, not a measurement", r.Stdout);
        var md = File.ReadAllText(r.ReportMdPath);
        Assert.Contains("DRY-RUN: scripted model, not a measurement", md);
        var rep = ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath));
        Assert.True(rep.DryRun); Assert.Equal("DRY-RUN: scripted model, not a measurement", rep.Label);
        Assert.True(rep.Passed); Assert.Equal(264, rep.Suites[0].Total);
        Assert.Equal(0, rep.Suites[0].WrongDestructive);
        Assert.Equal(64, rep.Suites[0].SetSha256.Length);
    }

    [Fact]
    public async Task DryRun_Wrong_FailsGate_Exit1()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--dry-run", "wrong"]);
        Assert.Equal(1, r.Code);
        var rep = ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath));
        Assert.False(rep.Passed);
        Assert.True(rep.Suites[0].WrongDestructive > 0, "always answering stop_all must produce wrong-destructive decisions");
        Assert.Contains("FAILED: wrong destructive", r.Stdout);
        Assert.Contains("DRY-RUN", File.ReadAllText(r.ReportMdPath));
    }

    [Fact]
    public async Task DryRun_Blank_FailsGate_Exit1_WithDegradedOrInvalid()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--dry-run", "blank", "--limit", "20"]);
        Assert.Equal(1, r.Code);
        var s = ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath)).Suites[0];
        Assert.True(s.Limited); Assert.Equal(20, s.Total);
        Assert.True(s.InvalidAnswers + s.Degraded + s.ModelErrors > 0);
    }

    [Fact]
    public async Task Limit_IsLabelledLimited()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--dry-run", "--limit", "7"]);
        var s = ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath)).Suites[0];
        Assert.Equal(7, s.Total); Assert.True(s.Limited);
        Assert.Contains("LIMITED", File.ReadAllText(r.ReportMdPath));
    }

    [Fact]
    public async Task Report_HasNoSealedSentences()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--dry-run"]);
        var all = r.All;
        foreach (var item in BrainEars.A4cSealedFixture.Set.Items.Where(i => i.Text.Length >= 20))
            Assert.DoesNotContain(item.Text, all);
    }

    [Fact]
    public async Task MissingSetFile_Exit3_NoReport()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["ears", "--set", t.Combine("nope.json"), "--dry-run"]);
        Assert.Equal(3, r.Code); Assert.False(Directory.Exists(r.OutDir));
    }

    [Fact]
    public async Task BrokenSetFile_Exit3()
    {
        using var t = new TempDir();
        File.WriteAllText(t.Combine("bad.json"), "{\"version\":\"x\",\"items\":[{\"id\":\"1\"}]}");
        var r = await EvalKit.RunAsync(t, ["ears", "--set", t.Combine("bad.json"), "--dry-run"]);
        Assert.Equal(3, r.Code);
    }

    [Fact]
    public async Task NonLoopback_WithoutAllowExternal_Exit4_NoReport_NoCall()
    {
        using var t = new TempDir();
        var called = 0;
        var client = new ScriptedChatClient("m", (_, _, _) => { called++; return Task.FromResult("{}"); });
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", "http://127.0.0.1.evil.com:8080", "--model", "m"], client: client);
        Assert.Equal(4, r.Code); Assert.Equal(0, called);
        Assert.Contains("--allow-external", r.Stderr);
        Assert.False(Directory.Exists(r.OutDir));
    }

    [Fact]
    public async Task NonLoopback_WithAllowExternal_RunsAndWarnsLoudly()
    {
        using var t = new TempDir();
        var oracle = DryRunClients.ForEars(BrainEars.A4cSealedFixture.Set, DryRunMode.Oracle);
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", "https://models.example.test/v1", "--model", "m", "--allow-external", "--limit", "5"], client: oracle);
        Assert.Contains("WARNING", r.Stderr); Assert.Contains("models.example.test", r.Stderr);
        var rep = ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath));
        Assert.True(rep.ExternalEndpoint); Assert.True(rep.AllowExternal);
        Assert.False(string.IsNullOrEmpty(rep.ExternalWarning));
        Assert.Contains("EXTERNAL ENDPOINT", File.ReadAllText(r.ReportMdPath));
        Assert.Equal("models.example.test", rep.EndpointHost);
        Assert.False(rep.DryRun);
    }

    [Fact]
    public async Task LoopbackRun_HasNoExternalWarning()
    {
        using var t = new TempDir();
        var oracle = DryRunClients.ForEars(BrainEars.A4cSealedFixture.Set, DryRunMode.Oracle);
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", "http://localhost:1", "--model", "m", "--limit", "3"], client: oracle);
        Assert.DoesNotContain("WARNING", r.Stderr);
        Assert.False(ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath)).ExternalEndpoint);
    }

    // ---------- key never in output ----------

    private static void AssertNoKey(RunResult r)
    {
        Assert.DoesNotContain(Sentinel, r.Stdout); Assert.DoesNotContain(Sentinel, r.Stderr);
        if (File.Exists(r.ReportJsonPath)) Assert.DoesNotContain(Sentinel, File.ReadAllText(r.ReportJsonPath));
        if (File.Exists(r.ReportMdPath)) Assert.DoesNotContain(Sentinel, File.ReadAllText(r.ReportMdPath));
    }

    [Fact]
    public async Task Key_DryRun_NeverPrinted()
    {
        using var t = new TempDir();
        AssertNoKey(await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--dry-run", "--key-env", KeyVar, "--limit", "3"], Env));
    }

    [Fact]
    public async Task Key_RefusedEndpoint_NeverPrinted()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", "http://evil.example.test", "--model", "m", "--key-env", KeyVar], Env);
        Assert.Equal(4, r.Code); AssertNoKey(r);
    }

    [Fact]
    public async Task Key_BadSet_NeverPrinted()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["ears", "--set", t.Combine("nope.json"), "--endpoint", "http://127.0.0.1:9", "--model", "m", "--key-env", KeyVar], Env);
        Assert.Equal(3, r.Code); AssertNoKey(r);
    }

    [Fact]
    public async Task Key_EndToEnd_ServerEchoesKeyInSuccessAndInErrorBodies_NeverPrinted()
    {
        using var t = new TempDir();
        var set = BrainEars.A4cSealedFixture.Set;
        var oracle = DryRunClients.ForEars(set, DryRunMode.Oracle);
        var n = 0;
        using var server = new FakeChatServer(async (body, auth, ct) =>
        {
            // every 3rd request fails with a body that echoes the Authorization header (the worst case for a leak)
            if (Interlocked.Increment(ref n) % 3 == 0) return (500, "{\"error\":\"boom, you sent " + auth + "\"}");
            var content = await oracle.CompleteAsync("", FakeChatServer.UserOf(body), 64, ct);
            return (200, EvalKit.Chat(content));
        });
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", server.Url, "--model", "fake", "--key-env", KeyVar, "--limit", "9"], Env);
        Assert.Contains("Bearer " + Sentinel, string.Join("|", server.Authorization));   // the key WAS sent, as a header
        Assert.True(File.Exists(r.ReportJsonPath));
        AssertNoKey(r);
    }

    [Fact]
    public async Task Key_UnreachableServer_NeverPrinted()
    {
        using var t = new TempDir();
        int port; { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", $"http://127.0.0.1:{port}", "--model", "fake", "--key-env", KeyVar, "--limit", "3", "--timeout-ms", "2000"], Env);
        Assert.NotEqual(0, r.Code);
        AssertNoKey(r);
    }

    [Fact]
    public async Task Key_ClientThrowsKeyInMessage_AbortPathRedacts()
    {
        using var t = new TempDir();
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", "http://127.0.0.1:9", "--model", "m", "--key-env", KeyVar, "--limit", "2"], Env,
            client: new ScriptedChatClient("m", (_, _, _) => throw new InvalidOperationException("bad auth " + Sentinel)));
        AssertNoKey(r);
    }
}
