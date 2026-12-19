// Real IHttpTransport over HttpClient. Redirects are refused: a 3xx comes back as an HTTP status (the adapter maps it to a
// typed Http error) and a response whose final URI has a different authority than the request throws, so a loopback
// server can never bounce a private prompt to another host. Use CreateDefaultClient() (AllowAutoRedirect = false) or pass a
// client whose handler also does not follow redirects.
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;

namespace VAANI.Brain.Gateway.Http;

public sealed class HttpClientTransport : IHttpTransport, IBinaryHttpTransport
{
    private readonly HttpClient _client;

    public HttpClientTransport(HttpClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <summary>HttpClient for the gateway: no automatic redirects, no client-level timeout (each request carries its own).</summary>
    public static HttpClient CreateDefaultClient() =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan
        };

    public async Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
    {
        using var message = Build(request);
        using var response = await _client.SendAsync(message, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        EnsureSameAuthority(request, response);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return new HttpTransportResponse((int)response.StatusCode, body);
    }

    /// <summary>Bytes of the body (audio). The request's Timeout bounds the exchange; a 3xx comes back with its Location (not followed).</summary>
    public async Task<HttpBinaryResponse> SendBinaryAsync(HttpTransportRequest request, CancellationToken ct)
    {
        using var message = Build(request);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (request.Timeout > TimeSpan.Zero && request.Timeout != System.Threading.Timeout.InfiniteTimeSpan) cts.CancelAfter(request.Timeout);
        using var response = await _client.SendAsync(message, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
        EnsureSameAuthority(request, response);
        var body = await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
        return new HttpBinaryResponse((int)response.StatusCode, body, response.Headers.Location?.ToString(), response.Content.Headers.ContentType?.MediaType);
    }

    public async Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct)
    {
        var message = Build(request);
        HttpResponseMessage? response = null;
        try
        {
            response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            EnsureSameAuthority(request, response);
            var status = (int)response.StatusCode;
            if (status is < 200 or > 299)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                response.Dispose();
                message.Dispose();
                return new HttpTransportStream(status, errorBody, null);
            }

            var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var reader = new StreamReader(stream, Encoding.UTF8);
            var owned = new Owned(reader, response, message);
            return new HttpTransportStream(status, null, ReadLines(reader, ct), owned);
        }
        catch
        {
            response?.Dispose();
            message.Dispose();
            throw;
        }
    }

    internal static HttpRequestMessage Build(HttpTransportRequest request)
    {
        var message = new HttpRequestMessage(request.Method, request.Url);
        if (request.JsonBody is not null)
            message.Content = new StringContent(request.JsonBody, Encoding.UTF8, "application/json");

        foreach (var h in request.Headers)
        {
            if (string.Equals(h.Key, "Accept", StringComparison.OrdinalIgnoreCase))
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(h.Value));
            else
                message.Headers.TryAddWithoutValidation(h.Key, h.Value);
        }

        foreach (var s in request.SecretHeaders)
        {
            var raw = (s.ValuePrefix ?? string.Empty) + s.Value.Reveal();
            var value = s.Scheme is null ? raw : $"{s.Scheme} {raw}";
            message.Headers.TryAddWithoutValidation(s.Name, value);
        }
        return message;
    }

    private static void EnsureSameAuthority(HttpTransportRequest request, HttpResponseMessage response)
    {
        var final = response.RequestMessage?.RequestUri;
        if (final is not null && !string.Equals(final.GetLeftPart(UriPartial.Authority), request.Url.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
        {
            response.Dispose();
            throw new HttpRequestException("Response came from a different host than requested (redirect); refused.");
        }
    }

    private static async IAsyncEnumerable<string> ReadLines(StreamReader reader, [EnumeratorCancellation] CancellationToken ct)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) yield break;
            yield return line;
        }
    }

    private sealed class Owned : IAsyncDisposable
    {
        private readonly StreamReader _reader;
        private readonly HttpResponseMessage _response;
        private readonly HttpRequestMessage _message;

        public Owned(StreamReader reader, HttpResponseMessage response, HttpRequestMessage message)
        {
            _reader = reader;
            _response = response;
            _message = message;
        }

        public ValueTask DisposeAsync()
        {
            _reader.Dispose();
            _response.Dispose();
            _message.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
