// Injected HTTP transport for the gateway adapters (tests use scripted fakes; no network in tests).
// Secrets travel separately from plain headers (SecretHeader) and are only revealed by the real transport at the wire.
namespace VAANI.Brain.Gateway;

/// <summary>A header whose value is a secret. Sent as "{Scheme} {value}" when <see cref="Scheme"/> is set.</summary>
public sealed record SecretHeader(string Name, SecretValue Value, string? Scheme = null)
{
    /// <summary>Optional text put in front of the secret value (after <see cref="Scheme"/> when both are set), e.g. "CF_Authorization=" for a cookie.</summary>
    public string? ValuePrefix { get; init; }
}

public sealed record HttpTransportRequest(HttpMethod Method, Uri Url, string? JsonBody)
{
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = Array.Empty<KeyValuePair<string, string>>();
    public IReadOnlyList<SecretHeader> SecretHeaders { get; init; } = Array.Empty<SecretHeader>();
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    // No body (may be private prompt text) and no secret values in the printed form.
    public override string ToString() =>
        $"{Method} {Url.GetLeftPart(UriPartial.Path)} (body {JsonBody?.Length ?? 0} chars, headers [{string.Join(", ", Headers.Select(h => h.Key))}], secret headers [{string.Join(", ", SecretHeaders.Select(h => h.Name + ": ***"))}])";
}

public sealed record HttpTransportResponse(int StatusCode, string Body)
{
    public bool IsSuccess => StatusCode is >= 200 and <= 299;
    public override string ToString() => $"HTTP {StatusCode} ({Body.Length} chars)";
}

/// <summary>An open streaming response. On a non-2xx status <see cref="ErrorBody"/> holds the body and there are no lines.</summary>
public sealed class HttpTransportStream : IAsyncDisposable
{
    private readonly IAsyncDisposable? _resource;

    public HttpTransportStream(int statusCode, string? errorBody, IAsyncEnumerable<string>? lines, IAsyncDisposable? resource = null)
    {
        StatusCode = statusCode;
        ErrorBody = errorBody;
        Lines = lines ?? EmptyLines();
        _resource = resource;
    }

    public int StatusCode { get; }
    public string? ErrorBody { get; }
    public IAsyncEnumerable<string> Lines { get; }
    public bool IsSuccess => StatusCode is >= 200 and <= 299;

    public ValueTask DisposeAsync() => _resource?.DisposeAsync() ?? ValueTask.CompletedTask;

    private static async IAsyncEnumerable<string> EmptyLines()
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }
}

/// <summary>A response read as bytes (audio). <see cref="Location"/> is the redirect target of a 3xx (redirects are never followed).</summary>
public sealed record HttpBinaryResponse(int StatusCode, byte[] Body, string? Location = null, string? ContentType = null)
{
    public bool IsSuccess => StatusCode is >= 200 and <= 299;
    public override string ToString() => $"HTTP {StatusCode} ({Body.Length} bytes)";
}

/// <summary>Sends a request and reads the body as bytes (a voice service may answer WAV). Same rules as <see cref="IHttpTransport"/>:
/// secret headers are revealed only at the wire, redirects are not followed. <see cref="HttpTransportRequest.Timeout"/> bounds the whole exchange.</summary>
public interface IBinaryHttpTransport
{
    Task<HttpBinaryResponse> SendBinaryAsync(HttpTransportRequest request, CancellationToken ct);
}

public interface IHttpTransport
{
    /// <summary>Sends a request and reads the whole body. Transport failures throw (adapters map them to typed errors).</summary>
    Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct);

    /// <summary>Sends a request and returns the body as a line stream (SSE).</summary>
    Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct);
}
