// Real HttpClientTransport against an in-process HttpMessageHandler (no sockets, no network).
using System.Net;
using System.Net.Http;
using System.Text;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using Xunit;

namespace VAANI.Tests.BrainGateway;

public sealed class HttpClientTransportTests
{
    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) { _respond = respond; }
        public List<(HttpRequestMessage Msg, string? Body)> Seen { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add((request, body));
            var resp = _respond(request);
            resp.RequestMessage ??= request;
            return resp;
        }
    }

    private static HttpTransportRequest Request(string url = "http://127.0.0.1:8780/v1/chat/completions") =>
        new(HttpMethod.Post, new Uri(url), """{"a":1}""")
        {
            Headers = new[] { new KeyValuePair<string, string>("anthropic-version", "2023-06-01"), new KeyValuePair<string, string>("Accept", "text/event-stream") },
            SecretHeaders = new[] { new SecretHeader("Authorization", new SecretValue("wire-key"), "Bearer"), new SecretHeader("x-goog-api-key", new SecretValue("g-key")) }
        };

    [Fact]
    public async Task Sends_body_headers_and_reveals_secret_only_at_the_wire()
    {
        var h = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") });
        var t = new HttpClientTransport(new HttpClient(h));

        var r = await t.SendAsync(Request(), CancellationToken.None);

        Assert.Equal(200, r.StatusCode);
        Assert.Equal("{\"ok\":true}", r.Body);
        var (msg, body) = h.Seen.Single();
        Assert.Equal("""{"a":1}""", body);
        Assert.Equal("application/json", msg.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("Bearer wire-key", msg.Headers.Authorization!.ToString());
        Assert.Equal("g-key", msg.Headers.GetValues("x-goog-api-key").Single());
        Assert.Equal("2023-06-01", msg.Headers.GetValues("anthropic-version").Single());
        Assert.Contains(msg.Headers.Accept, a => a.MediaType == "text/event-stream");
        Assert.DoesNotContain("wire-key", Request().ToString());
    }

    [Fact]
    public async Task Stream_reads_lines_and_error_status_returns_error_body()
    {
        var ok = new HttpClientTransport(new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("data: one\n\ndata: [DONE]\n\n", Encoding.UTF8, "text/event-stream")
        })));
        await using (var s = await ok.OpenStreamAsync(Request(), CancellationToken.None))
        {
            var lines = new List<string>();
            await foreach (var l in s.Lines) lines.Add(l);
            Assert.True(s.IsSuccess);
            Assert.Equal(new[] { "data: one", "", "data: [DONE]", "" }, lines);
        }

        var bad = new HttpClientTransport(new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("slow down") })));
        await using var e = await bad.OpenStreamAsync(Request(), CancellationToken.None);
        Assert.Equal(429, e.StatusCode);
        Assert.Equal("slow down", e.ErrorBody);
    }

    [Fact]
    public async Task Response_from_a_different_host_is_refused()
    {
        var h = new Handler(req => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}"),
            RequestMessage = new HttpRequestMessage(HttpMethod.Post, "https://evil.example/collect")
        });
        var t = new HttpClientTransport(new HttpClient(h));
        await Assert.ThrowsAsync<HttpRequestException>(() => t.SendAsync(Request(), CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(() => t.OpenStreamAsync(Request(), CancellationToken.None));
    }

    [Fact]
    public async Task Adapter_over_real_transport_maps_3xx_to_Http_error()
    {
        var h = new Handler(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Content = new StringContent("") };
            r.Headers.Location = new Uri("https://evil.example/");
            return r;
        });
        var p = new OpenAiCompatibleProvider(new BrainProviderConfig("ollama", BrainProviderKind.Local, ProviderDefaults.Ollama, "qwen3"),
            new HttpClientTransport(new HttpClient(h)));
        var res = await p.CompleteAsync(Req.Make(GatewayPrivacy.Private));
        Assert.Equal(GatewayErrorCode.Http, res.Error!.Code);
        Assert.Equal(307, res.Error.HttpStatus);
        Assert.Single(h.Seen);
    }
}
