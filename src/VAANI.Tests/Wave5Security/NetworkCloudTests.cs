// Wave 5 / W5Bb: SEC-02 (legacy cloud client leaks the key via URL and error bodies). Loopback fakes only, sentinel key values, no network.
using System.Net;
using System.Net.Http;
using System.Text;
using VAANI.AI;
using VAANI.Connectors;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Wave5Security;

public sealed class NetworkCloudTests
{
    private const string Sentinel = "SENTINEL-KEY-W5B-7f3a91c2d4e6";

    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _reply;
        public List<HttpRequestMessage> Requests { get; } = new();
        public CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) => _reply = reply;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(_reply(request));
        }
    }

    private static async Task<(CloudApiProviderManager Mgr, string Dir)> NewManagerAsync(HttpClient http)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vaani-w5b-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var db = new VaaniDatabase(Path.Combine(dir, "c.db"));
        await db.InitializeAsync();
        var mgr = new CloudApiProviderManager(http, new WindowsDpapiSecretStore(), new SettingsRepository(db), new AuditLogService(db.ConnectionString));
        return (mgr, dir);
    }

    private static void Cleanup(string dir)
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir, true); } catch { }
    }

    private static ChatCompletionRequest Req() => new("hello", "sys", "en", ModelRole.GeneralChat, null, 64, 0.2);

    [Fact]
    public async Task SEC02_Gemini_KeyIsInHeaderNotInUrl()
    {
        var h = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"ok\"}]}}]}", Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(h);
        var (mgr, dir) = await NewManagerAsync(http);
        try
        {
            await mgr.ConfigureProviderAsync("gemini", Sentinel, "gemini-2.5-pro", true, setAsActive: true);
            var r = await mgr.TryGenerateWithActiveCloudAsync(Req());
            Assert.NotNull(r);
            Assert.True(r!.Succeeded, r.ErrorMessage);
            var sent = Assert.Single(h.Requests);
            Assert.DoesNotContain(Sentinel, sent.RequestUri!.ToString());
            Assert.DoesNotContain("key=", sent.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
            Assert.True(sent.Headers.TryGetValues("x-goog-api-key", out var v));
            Assert.Equal(Sentinel, Assert.Single(v!));
        }
        finally { Cleanup(dir); }
    }

    [Theory]
    [InlineData("gemini")]
    [InlineData("claude")]
    [InlineData("openai")]
    [InlineData("openrouter")]
    public async Task SEC02_ErrorBody_IsNeverEchoed_OnlyStatusCode(string provider)
    {
        var h = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent($"{{\"error\":\"bad key {Sentinel} PROVIDER-BODY-MARKER\"}}", Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(h);
        var (mgr, dir) = await NewManagerAsync(http);
        try
        {
            await mgr.ConfigureProviderAsync(provider, Sentinel, null, true, setAsActive: true);
            var r = await mgr.TryGenerateWithActiveCloudAsync(Req());
            Assert.NotNull(r);
            Assert.False(r!.Succeeded);
            Assert.Equal("HTTP_401", r.ErrorCode);
            Assert.Contains("401", r.ErrorMessage);
            Assert.DoesNotContain(Sentinel, r.ErrorMessage);
            Assert.DoesNotContain("PROVIDER-BODY-MARKER", r.ErrorMessage);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task SEC02_TransportException_DoesNotLeakKeyOrUrl()
    {
        var h = new CapturingHandler(req => throw new HttpRequestException($"connect failed for {req.RequestUri} key {Sentinel}"));
        using var http = new HttpClient(h);
        var (mgr, dir) = await NewManagerAsync(http);
        try
        {
            await mgr.ConfigureProviderAsync("claude", Sentinel, null, true, setAsActive: true);
            var r = await mgr.TryGenerateWithActiveCloudAsync(Req());
            Assert.NotNull(r);
            Assert.False(r!.Succeeded);
            Assert.Equal("CLOUD_TRANSPORT_ERROR", r.ErrorCode);
            Assert.DoesNotContain(Sentinel, r.ErrorMessage);
        }
        finally { Cleanup(dir); }
    }
}
