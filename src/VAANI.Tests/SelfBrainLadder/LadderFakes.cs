// Fakes for the 2026-12-14 Jarvis-contract tests (self brain, failure ladder, self settings, Windows page, internet rung). NOTHING here starts a
// real llama-server, touches the network, changes a real setting or opens a real Windows page (the one real-process test uses cmd.exe / ping
// through the job-object launcher and stops ONLY that process).
using System.Runtime.CompilerServices;
using VAANI.Brain.Actions;
using VAANI.Brain.Gateway;
using VAANI.Brain.SelfBrain;
using VAANI.Native.Stt.VoiceMic;
using VAANI.Wiring.Actions;

namespace VAANI.Tests.SelfBrainLadder;

internal sealed class FakeProcess : IVoiceMicProcess
{
    private static int _next = 41000;
    public int Id { get; } = Interlocked.Increment(ref _next);
    public bool HasExited { get; private set; }
    public int? ExitCode { get; private set; }
    public bool Killed;
    public bool Disposed;
    public event Action<string>? StdoutLine;
    public event Action<string>? StderrLine;
    public event Action? Exited;
    public long? WorkingSetBytes => HasExited ? null : 2_264L * 1024 * 1024;
    public long? PeakWorkingSetBytes => 2_300L * 1024 * 1024;
    public void Exit(int code = 1)
    {
        if (HasExited) return;
        HasExited = true; ExitCode = code;
        StderrLine?.Invoke("fake exit");
        StdoutLine?.Invoke("");
        Exited?.Invoke();
    }
    public void Kill() { Killed = true; Exit(-1); }
    public void Dispose() => Disposed = true;
}

internal sealed class FakeLauncher : IVoiceMicProcessLauncher
{
    public readonly List<(string File, IReadOnlyList<string> Args)> Starts = new();
    public readonly List<FakeProcess> Processes = new();
    public bool Throw;
    public bool ExitImmediately;
    public IVoiceMicProcess Start(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment)
    {
        if (Throw) throw new System.ComponentModel.Win32Exception("cannot start");
        var p = new FakeProcess();
        lock (Starts) { Starts.Add((fileName, arguments)); Processes.Add(p); }
        if (ExitImmediately) p.Exit(3);
        return p;
    }
}

/// <summary>Healthy after <see cref="UnhealthyFor"/> checks (503 while "loading"); <see cref="Never"/> = never healthy.</summary>
internal sealed class FakeHealth : VAANI.Native.SelfBrain.ISelfBrainHealthCheck
{
    public int UnhealthyFor;
    public bool Never;
    public int Checks;
    public readonly List<Uri> Urls = new();
    public Task<bool> IsHealthyAsync(Uri baseUrl, CancellationToken ct)
    {
        lock (Urls) { Urls.Add(baseUrl); Checks++; }
        return Task.FromResult(!Never && Checks > UnhealthyFor);
    }
}

internal sealed class FakeEndpoint : ISelfBrainEndpoint
{
    public SelfBrainFault? Fault;
    public int Port = 49321;
    public int Ensures;
    public Task<SelfBrainEndpointInfo> EnsureReadyAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref Ensures);
        if (Fault is { } f) throw new SelfBrainUnavailableException(f.Kind, f.Reason);
        return Task.FromResult(new SelfBrainEndpointInfo(new Uri($"http://127.0.0.1:{Port}/"), 777, 1234));
    }
    public SelfBrainFault? Preflight() => Fault;
}

/// <summary>An llama-server stand-in at the transport edge: streams SSE chunks of the scripted answer. Records every request body.</summary>
internal sealed class SseTransport : IHttpTransport
{
    public readonly List<HttpTransportRequest> Requests = new();
    public Func<HttpTransportRequest, string> Answer = _ => "{\"kind\":\"reply\",\"language\":\"hinglish\",\"reply\":\"Theek hai.\",\"action\":\"none\",\"target\":\"\",\"args\":{}}";
    public int Status = 200;
    public Exception? Throw;
    public bool ErrorChunk;
    public TimeSpan Delay = TimeSpan.Zero;

    public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct) => throw new InvalidOperationException("the self brain streams");

    public async Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct)
    {
        lock (Requests) Requests.Add(request);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        if (Throw is { } e) throw e;
        if (Status != 200) return new HttpTransportStream(Status, "{\"error\":{\"message\":\"server busy\"}}", null);
        var text = Answer(request);
        return new HttpTransportStream(200, null, Lines(text, ErrorChunk));
    }

    private static async IAsyncEnumerable<string> Lines(string text, bool error, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.Yield();
        if (error) { yield return "data: {\"error\":{\"message\":\"grammar failed\"}}"; yield break; }
        var half = Math.Max(1, text.Length / 2);
        foreach (var piece in new[] { text[..half], text[half..] })
        {
            var chunk = System.Text.Json.JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = piece }, finish_reason = (string?)null } } });
            yield return "data: " + chunk;
            yield return "";
        }
        yield return "data: " + System.Text.Json.JsonSerializer.Serialize(new { choices = new[] { new { delta = new { }, finish_reason = "stop" } }, usage = new { prompt_tokens = 812, completion_tokens = 41 }, timings = new { cache_n = 790 } });
        yield return "data: [DONE]";
    }
}

internal sealed class FakeSettingsStore : ISelfSettingsStore
{
    public readonly Dictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<(string Key, string Value)> Writes = new();
    public bool Unreadable;
    public string? WriteError;
    public Task<string?> ReadAsync(string key, CancellationToken ct) =>
        Task.FromResult(Unreadable ? null : Values.TryGetValue(key, out var v) ? v : "");
    public Task<string?> WriteAsync(string key, string value, CancellationToken ct)
    {
        if (WriteError is not null) return Task.FromResult<string?>(WriteError);
        Writes.Add((key, value));
        Values[key] = value;
        return Task.FromResult<string?>(null);
    }
}

internal sealed class FakePageOpener : ISettingsPageOpener
{
    public readonly List<string> Opened = new();
    public LaunchOutcome Outcome = LaunchOutcome.Started;
    public LaunchOutcome Open(string msSettingsUri) { Opened.Add(msSettingsUri); return Outcome; }
}

internal sealed class FakeMicProbe : IMicrophoneAccessProbe
{
    public bool? Value;
    public int Checks;
    /// <summary>Becomes available after this many checks (null = never changes).</summary>
    public int? OnAfter;
    public bool? IsAvailable()
    {
        Checks++;
        if (OnAfter is { } n && Checks > n) Value = true;
        return Value;
    }
}

internal sealed class FakeWebLookup : IWebLookup
{
    public WebLookupResult Result = new(WebLookupStatus.Found, new[] { new WebSource("New Delhi — Wikipedia", "https://en.wikipedia.org/wiki/New_Delhi", "New Delhi is the capital of India.") });
    public readonly List<string> Queries = new();
    public Task<WebLookupResult> LookupAsync(string query, CancellationToken ct) { Queries.Add(query); return Task.FromResult(Result); }
}

/// <summary>A scripted self brain for the ladder: answers / throws per call and records the requests it got.</summary>
internal sealed class ScriptedSelfBrain
{
    public readonly List<SelfBrainRequest> Requests = new();
    public Func<SelfBrainRequest, string> Answer = _ => Json("reply", "Theek hai, main yahin hoon.");
    public SelfBrainCallException? Fail;
    public TimeSpan Delay = TimeSpan.Zero;

    public async Task<string> CallAsync(SelfBrainRequest r, CancellationToken ct)
    {
        lock (Requests) Requests.Add(r);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        if (Fail is { } f) throw f;
        return Answer(r);
    }

    public static string Json(string kind, string reply, string action = "none", string target = "", Dictionary<string, string>? args = null, string lang = "hinglish") =>
        System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["kind"] = kind, ["language"] = lang, ["reply"] = reply, ["action"] = action, ["target"] = target, ["args"] = args ?? new Dictionary<string, string>(),
        }, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
