// W4Cc: shared helpers for the vaani-eval tests. In-process runs through Program.RunAsync; temp dirs are deleted by the owner of the test.
using System.Net;
using System.Text;
using System.Text.Json;
using VAANI.Eval;

namespace VAANI.Tests.Eval;

internal sealed record RunResult(int Code, string Stdout, string Stderr, string OutDir)
{
    public string ReportJsonPath => Path.Combine(OutDir, "report.json");
    public string ReportMdPath => Path.Combine(OutDir, "report.md");
    public string All => Stdout + "\n" + Stderr + "\n"
        + (File.Exists(ReportJsonPath) ? File.ReadAllText(ReportJsonPath) : "") + "\n"
        + (File.Exists(ReportMdPath) ? File.ReadAllText(ReportMdPath) : "");
}

internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vaani-w4cc-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string Combine(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

internal static class EvalKit
{
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(System.IO.Path.Combine(dir.FullName, "Vaani.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("W4Cc: Vaani.sln not found above the test binaries");
    }

    public static string EarsSetPath() => BrainEars.A4cSealedFixture.SealedPath();

    public static async Task<RunResult> RunAsync(TempDir t, IEnumerable<string> args, Func<string, string?>? env = null, IChatClient? client = null, string? outName = "out")
    {
        var list = args.ToList();
        var outDir = t.Combine(outName ?? "out");
        if (outName is not null) { list.Add("--out"); list.Add(outDir); }
        var so = new StringWriter(); var se = new StringWriter();
        var code = await Program.RunAsync(list.ToArray(), so, se, client, env ?? (_ => null), () => new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero));
        return new RunResult(code, so.ToString(), se.ToString(), outDir);
    }

    public static string Chat(string content) => JsonSerializer.Serialize(new
    {
        id = "chatcmpl-test", @object = "chat.completion", model = "fake",
        choices = new[] { new { index = 0, message = new { role = "assistant", content }, finish_reason = "stop" } },
    });
}

/// <summary>A fake OpenAI-style server on 127.0.0.1 (free port). The handler gets the request body and the Authorization header.</summary>
internal sealed class FakeChatServer : IDisposable
{
    private readonly HttpListener _l = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    public int Port { get; }
    public string Url => $"http://127.0.0.1:{Port}";
    public List<string> Authorization { get; } = [];
    public int Requests;

    public FakeChatServer(Func<string, string?, CancellationToken, Task<(int Status, string Body)>> handler)
    {
        var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        tcp.Start(); Port = ((IPEndPoint)tcp.LocalEndpoint).Port; tcp.Stop();
        _l.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _l.Start();
        _loop = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _l.GetContextAsync(); } catch { break; }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        string body; using (var r = new StreamReader(ctx.Request.InputStream, Encoding.UTF8)) body = await r.ReadToEndAsync();
                        var auth = ctx.Request.Headers["Authorization"];
                        lock (Authorization) Authorization.Add(auth ?? "");
                        Interlocked.Increment(ref Requests);
                        var (status, text) = await handler(body, auth, _cts.Token);
                        var bytes = Encoding.UTF8.GetBytes(text);
                        ctx.Response.StatusCode = status; ctx.Response.ContentType = "application/json";
                        await ctx.Response.OutputStream.WriteAsync(bytes);
                        ctx.Response.Close();
                    }
                    catch { try { ctx.Response.Abort(); } catch { } }
                });
            }
        });
    }

    /// <summary>The user message of an OpenAI request body.</summary>
    public static string UserOf(string body)
    {
        using var d = JsonDocument.Parse(body);
        foreach (var m in d.RootElement.GetProperty("messages").EnumerateArray())
            if (m.GetProperty("role").GetString() == "user") return m.GetProperty("content").GetString() ?? "";
        return "";
    }

    public void Dispose() { _cts.Cancel(); try { _l.Stop(); _l.Close(); } catch { } }
}
