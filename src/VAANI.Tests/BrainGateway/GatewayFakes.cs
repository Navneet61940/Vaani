// Test doubles for VAANI.Brain.Gateway. No network: every HTTP exchange goes through ScriptedTransport.
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using VAANI.Brain.Gateway;
using Microsoft.Extensions.Logging;

namespace VAANI.Tests.BrainGateway;

internal sealed class MutableTime : TimeProvider
{
    public MutableTime(DateTimeOffset now) { Now = now; }
    public DateTimeOffset Now { get; set; }
    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
}

internal sealed class FakeSecrets : ISecretProvider
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    public FakeSecrets Add(string name, string value) { _values[name] = value; return this; }

    public bool TryGetSecret(string name, [NotNullWhen(true)] out SecretValue? value)
    {
        if (_values.TryGetValue(name, out var v)) { value = new SecretValue(v); return true; }
        value = null;
        return false;
    }
}

internal sealed class ListSink : IGatewayAttemptSink
{
    public List<GatewayAttempt> Attempts { get; } = new();
    public void Record(GatewayAttempt attempt) => Attempts.Add(attempt);
}

internal sealed class ThrowingSink : IGatewayAttemptSink
{
    public void Record(GatewayAttempt attempt) => throw new InvalidOperationException("sink down");
}

internal sealed class CapturingLogger : ILogger
{
    public List<string> Lines { get; } = new();
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Lines.Add(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
}

/// <summary>Records every request; behaviour is scripted per call.</summary>
internal sealed class ScriptedTransport : IHttpTransport
{
    private readonly object _gate = new();
    public List<HttpTransportRequest> Requests { get; } = new();
    public Func<HttpTransportRequest, CancellationToken, Task<HttpTransportResponse>> OnSend { get; set; } =
        (_, _) => throw new InvalidOperationException("no send script");
    public Func<HttpTransportRequest, CancellationToken, Task<HttpTransportStream>> OnStream { get; set; } =
        (_, _) => throw new InvalidOperationException("no stream script");

    public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
    {
        lock (_gate) Requests.Add(request);
        return OnSend(request, ct);
    }

    public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct)
    {
        lock (_gate) Requests.Add(request);
        return OnStream(request, ct);
    }

    public static ScriptedTransport Respond(int status, string body) =>
        new() { OnSend = (_, _) => Task.FromResult(new HttpTransportResponse(status, body)) };

    public static ScriptedTransport StreamLines(params string[] lines) =>
        new() { OnStream = (_, _) => Task.FromResult(new HttpTransportStream(200, null, AsAsync(lines))) };

    public static async IAsyncEnumerable<string> AsAsync(IEnumerable<string> lines, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var l in lines)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return l;
        }
    }
}

/// <summary>Scripted IBrainProvider for router tests.</summary>
internal sealed class FakeProvider : IBrainProvider
{
    public FakeProvider(string id, BrainProviderKind kind, string url = "http://127.0.0.1:9000", Func<GatewayRequest, GatewayResponse>? behave = null)
    {
        Id = id;
        Kind = kind;
        BaseUrl = new Uri(url);
        Behave = behave ?? (r => Ok(id, "ok"));
    }

    public string Id { get; }
    public BrainProviderKind Kind { get; }
    public ProviderCapabilities Supports { get; } = new();
    public Uri BaseUrl { get; }
    public Func<GatewayRequest, GatewayResponse> Behave { get; set; }
    public int Calls { get; private set; }

    public Task<GatewayResponse> CompleteAsync(GatewayRequest request, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult(Behave(request));
    }

    public static GatewayResponse Ok(string id, string text, int tin = 10, int tout = 20) =>
        new() { Success = true, ProviderId = id, Model = "m-" + id, Text = text, TokensIn = tin, TokensOut = tout };

    public static GatewayResponse Err(string id, GatewayErrorCode code, bool partial = false) =>
        new() { Success = false, ProviderId = id, Model = "m-" + id, Error = new GatewayError(code, code + " from " + id, id), PartialOutputEmitted = partial };
}

internal static class Req
{
    public static GatewayRequest Make(GatewayPrivacy privacy = GatewayPrivacy.Normal, bool stream = false, Func<string, Task>? onToken = null,
        string text = "Write the quarterly report outline.", int maxTokens = 256, string system = "You are Vaani.", string? model = null) =>
        new()
        {
            RequestId = "req-" + Guid.NewGuid().ToString("N")[..8],
            System = system,
            Messages = new[] { new GatewayMessage(GatewayRole.User, text) },
            MaxTokens = maxTokens,
            Temperature = 0.3,
            Privacy = privacy,
            Category = GatewayTaskCategory.Document,
            Stream = stream,
            OnToken = onToken,
            Model = model
        };
}
