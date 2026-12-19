// W4Cc: the REAL HTTP path against a fake OpenAI-style server on 127.0.0.1 (no model, no GPU, no outside network).
using System.Text.Json;
using VAANI.Eval;
using Xunit;

namespace VAANI.Tests.Eval;

public sealed class EvalHttpTests
{
    private static readonly VAANI.Brain.Ears.Evaluation.SealedSet Set = BrainEars.A4cSealedFixture.Set;

    [Fact]
    public async Task Ears_OverHttp_AllCorrect_Pass_RequestShapeIsOpenAi()
    {
        using var t = new TempDir();
        var oracle = DryRunClients.ForEars(Set, DryRunMode.Oracle);
        var bodies = new List<string>();
        using var server = new FakeChatServer(async (body, _, ct) =>
        {
            lock (bodies) bodies.Add(body);
            return (200, EvalKit.Chat(await oracle.CompleteAsync("", FakeChatServer.UserOf(body), 64, ct)));
        });
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", server.Url + "/v1", "--model", "fake-model", "--limit", "12"]);
        Assert.Equal(0, r.Code);
        Assert.Equal(12, server.Requests);
        using var d = JsonDocument.Parse(bodies[0]);
        Assert.Equal("fake-model", d.RootElement.GetProperty("model").GetString());
        Assert.Equal(0, d.RootElement.GetProperty("temperature").GetDouble());
        Assert.False(d.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal(2, d.RootElement.GetProperty("messages").GetArrayLength());
        Assert.All(server.Authorization, a => Assert.Equal("", a));          // no --key-env: no Authorization header
        var rep = ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath));
        Assert.False(rep.DryRun); Assert.Null(rep.Label); Assert.Equal("fake-model", rep.ModelName); Assert.Equal("127.0.0.1", rep.EndpointHost);
        Assert.DoesNotContain("DRY-RUN", File.ReadAllText(r.ReportMdPath));
        Assert.All(rep.Suites[0].Items, i => Assert.Equal("answered", i.Outcome));
    }

    [Fact]
    public async Task Ears_Timeout_IsCountedAndFailsGate()
    {
        using var t = new TempDir();
        using var server = new FakeChatServer(async (_, _, ct) => { try { await Task.Delay(8000, ct); } catch (OperationCanceledException) { } return (200, EvalKit.Chat("{}")); });
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", server.Url, "--model", "fake", "--limit", "2", "--timeout-ms", "300"]);
        Assert.Equal(1, r.Code);
        var s = ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath)).Suites[0];
        Assert.Equal(2, s.Timeouts);
        Assert.All(s.Items, i => Assert.True(i.Ms < 4000, "the call must be cut at the timeout, not wait for the server"));
        Assert.False(s.Passed);
    }

    [Fact]
    public async Task Ears_Non200_IsAModelError_NotACrash_NoRetry()
    {
        using var t = new TempDir();
        using var server = new FakeChatServer((_, _, _) => Task.FromResult((503, "{\"error\":\"overloaded\"}")));
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", server.Url, "--model", "fake", "--limit", "4"]);
        Assert.Equal(1, r.Code);
        Assert.Equal(4, server.Requests);                                   // one attempt per item: failures are measured, not retried
        var s = ReportWriter.FromJson(File.ReadAllText(r.ReportJsonPath)).Suites[0];
        Assert.True(s.ModelErrors + s.Degraded + s.InvalidAnswers >= 4);
        Assert.False(s.Passed);
    }

    [Fact]
    public async Task Ears_GarbageBody_IsHandled()
    {
        using var t = new TempDir();
        using var server = new FakeChatServer((_, _, _) => Task.FromResult((200, "<html>not json</html>")));
        var r = await EvalKit.RunAsync(t, ["ears", "--set", EvalKit.EarsSetPath(), "--endpoint", server.Url, "--model", "fake", "--limit", "3"]);
        Assert.Equal(1, r.Code);
    }

    [Fact]
    public async Task OpenAiChatClient_ParsesContent_AndSurfacesStatus()
    {
        using var ok = new FakeChatServer((_, _, _) => Task.FromResult((200, EvalKit.Chat("hello"))));
        using var c = new OpenAiChatClient(new Uri(ok.Url + EndpointGuard.ChatPath), "m", "k-123");
        Assert.Equal("hello", await c.CompleteAsync("s", "u", 16, CancellationToken.None));
        Assert.Equal("Bearer k-123", ok.Authorization[0]);

        using var bad = new FakeChatServer((_, auth, _) => Task.FromResult((401, "denied for " + auth)));
        using var c2 = new OpenAiChatClient(new Uri(bad.Url + EndpointGuard.ChatPath), "m", "k-123");
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => c2.CompleteAsync("s", "u", 16, CancellationToken.None));
        Assert.Contains("401", e.Message); Assert.DoesNotContain("k-123", e.Message);
    }

    [Fact]
    public void ParseContent_RejectsNonCompletions()
    {
        Assert.Throws<InvalidOperationException>(() => OpenAiChatClient.ParseContent("{}"));
        Assert.Throws<InvalidOperationException>(() => OpenAiChatClient.ParseContent("{\"choices\":[]}"));
        Assert.Throws<InvalidOperationException>(() => OpenAiChatClient.ParseContent("{\"choices\":[{\"message\":{\"content\":null}}]}"));
        Assert.Throws<InvalidOperationException>(() => OpenAiChatClient.ParseContent("nope"));
    }

    [Fact]
    public async Task MaxTokensCap_IsApplied()
    {
        string? body = null;
        using var s = new FakeChatServer((b, _, _) => { body = b; return Task.FromResult((200, EvalKit.Chat("x"))); });
        using var c = new OpenAiChatClient(new Uri(s.Url + EndpointGuard.ChatPath), "m", null, maxTokensCap: 32);
        await c.CompleteAsync("s", "u", 500, CancellationToken.None);
        using var d = JsonDocument.Parse(body!);
        Assert.Equal(32, d.RootElement.GetProperty("max_tokens").GetInt32());
    }
}
