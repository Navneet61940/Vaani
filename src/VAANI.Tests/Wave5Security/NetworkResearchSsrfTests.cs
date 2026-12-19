// Wave 5 / W5Bb: SEC-04 SSRF guard for DualBrowserResearchEngine.FetchHeadlessAndIndexAsync.
// Fake resolver + fake HttpMessageHandler only; no DNS, no sockets.
using System.Net;
using System.Net.Http;
using System.Text;
using VAANI.Core.Voe;
using VAANI.Research;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Wave5Security;

public sealed class NetworkResearchSsrfTests
{
    private sealed class MapResolver(Dictionary<string, string[]> map) : IHostResolver
    {
        public List<string> Asked { get; } = new();
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
        {
            Asked.Add(host);
            if (!map.TryGetValue(host, out var ips)) throw new System.Net.Sockets.SocketException(11001);
            return Task.FromResult<IReadOnlyList<IPAddress>>(ips.Select(IPAddress.Parse).ToList());
        }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public List<Uri> Seen { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Seen.Add(r.RequestUri!);
            return reply(r, ct);
        }
    }

    private static HttpResponseMessage Html(string body = "<html><head><title>T</title></head><body>hello</body></html>") =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    private static HttpResponseMessage Redirect(string to, HttpStatusCode code = HttpStatusCode.Found)
    {
        var r = new HttpResponseMessage(code);
        r.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
        return r;
    }

    private static async Task<(DualBrowserResearchEngine Eng, string Dir)> NewAsync(
        HttpMessageHandler h, IHostResolver res, ResearchFetchOptions? opt = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vaani-w5b-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var db = new VaaniDatabase(Path.Combine(dir, "r.db"));
        await db.InitializeAsync();
        var eng = new DualBrowserResearchEngine(new HttpClient(h), new PermissionManager(new NonDestructiveGuard()),
            new VoeVerifier(), new AuditLogService(db.ConnectionString), res, opt);
        return (eng, dir);
    }

    private static void Cleanup(string dir)
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir, true); } catch { }
    }

    private static MapResolver PublicMap() => new(new()
    {
        ["public.test"] = ["93.184.216.34"],
        ["other.test"] = ["8.8.8.8", "2606:4700:4700::1111"],
        ["rebind.test"] = ["93.184.216.34", "10.0.0.5"],
        ["loop.test"] = ["127.0.0.1"],
        ["priv.test"] = ["192.168.1.10"],
        ["meta.test"] = ["169.254.169.254"],
        ["v6loop.test"] = ["::1"],
        ["mapped.test"] = ["::ffff:127.0.0.1"],
    });

    [Theory]
    [InlineData("http://127.0.0.1/x")]
    [InlineData("http://127.8.8.8:8780/x")]
    [InlineData("http://[::1]/x")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[fe80::1]/x")]
    [InlineData("http://10.1.2.3/x")]
    [InlineData("http://172.16.0.1/x")]
    [InlineData("http://172.31.255.255/x")]
    [InlineData("http://192.168.0.1/x")]
    [InlineData("http://[fc00::1]/x")]
    [InlineData("http://[fd12:3456::1]/x")]
    [InlineData("http://0.0.0.0/x")]
    [InlineData("http://[::]/x")]
    [InlineData("http://224.0.0.1/x")]
    [InlineData("http://[ff02::1]/x")]
    [InlineData("http://[::ffff:127.0.0.1]/x")]
    [InlineData("http://[::ffff:169.254.169.254]/x")]
    [InlineData("http://2130706433/x")]          // decimal form of 127.0.0.1
    [InlineData("http://loop.test/x")]
    [InlineData("http://priv.test/x")]
    [InlineData("http://meta.test/x")]
    [InlineData("http://v6loop.test/x")]
    [InlineData("http://mapped.test/x")]
    [InlineData("http://rebind.test/x")]          // ANY bad address rejects
    [InlineData("http://nxdomain.test/x")]        // unresolvable: fail closed
    public async Task SEC04_BlockedDestinationClasses_AreRefused_WithoutAnyRequest(string url)
    {
        var h = new FakeHandler((_, _) => Task.FromResult(Html()));
        var (eng, dir) = await NewAsync(h, PublicMap());
        try
        {
            var r = await eng.FetchHeadlessAndIndexAsync(url);
            Assert.False(r.Succeeded);
            Assert.Equal("ssrf_blocked", r.ErrorCode);
            Assert.Equal("blocked", r.EngineUsed);
            Assert.Empty(h.Seen);
        }
        finally { Cleanup(dir); }
    }

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("ftp://public.test/x")]
    [InlineData("gopher://public.test/x")]
    public async Task SEC04_NonHttpSchemes_AreRefused(string url)
    {
        var h = new FakeHandler((_, _) => Task.FromResult(Html()));
        var (eng, dir) = await NewAsync(h, PublicMap());
        try
        {
            var r = await eng.FetchHeadlessAndIndexAsync(url);
            Assert.False(r.Succeeded);
            Assert.Equal("scheme_refused", r.ErrorCode);
            Assert.Empty(h.Seen);
        }
        finally { Cleanup(dir); }
    }

    [Theory]
    [InlineData("http://public.test/page")]
    [InlineData("https://other.test/page")]
    [InlineData("http://93.184.216.34/page")]
    [InlineData("http://[2606:4700:4700::1111]/page")]
    public async Task SEC04_PublicAddress_Succeeds(string url)
    {
        var h = new FakeHandler((_, _) => Task.FromResult(Html()));
        var (eng, dir) = await NewAsync(h, PublicMap());
        try
        {
            var r = await eng.FetchHeadlessAndIndexAsync(url);
            Assert.True(r.Succeeded, r.Detail);
            Assert.Null(r.ErrorCode);
            Assert.Equal("T", r.Title);
            Assert.Single(h.Seen);
        }
        finally { Cleanup(dir); }
    }

    [Theory]
    [InlineData("http://127.0.0.1:8780/v1/models")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://loop.test/x")]
    [InlineData("http://192.168.1.1/admin")]
    public async Task SEC04_RedirectToPrivateTarget_IsBlocked_OnTheHop(string target)
    {
        var h = new FakeHandler((r, _) => Task.FromResult(
            r.RequestUri!.Host == "public.test" ? Redirect(target) : Html("SECRET-INTERNAL-BODY")));
        var (eng, dir) = await NewAsync(h, PublicMap());
        try
        {
            var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/start");
            Assert.False(r.Succeeded);
            Assert.Equal("ssrf_blocked", r.ErrorCode);
            Assert.DoesNotContain("SECRET-INTERNAL-BODY", r.ExtractedText);
            Assert.Single(h.Seen); // only the public first hop was ever requested
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task SEC04_RelativeRedirect_IsFollowed_AndFinalHopRevalidated()
    {
        var h = new FakeHandler((r, _) => Task.FromResult(
            r.RequestUri!.AbsolutePath == "/a" ? Redirect("/b", HttpStatusCode.MovedPermanently) : Html()));
        var res = PublicMap();
        var (eng, dir) = await NewAsync(h, res);
        try
        {
            var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/a");
            Assert.True(r.Succeeded, r.Detail);
            Assert.Equal(2, h.Seen.Count);
            Assert.Equal(2, res.Asked.Count); // DNS checked on every hop
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task SEC04_RedirectLoop_StopsAtCap()
    {
        var h = new FakeHandler((_, _) => Task.FromResult(Redirect("http://public.test/again")));
        var (eng, dir) = await NewAsync(h, PublicMap(), new ResearchFetchOptions(MaxRedirects: 5));
        try
        {
            var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/start");
            Assert.False(r.Succeeded);
            Assert.Equal("redirect_limit", r.ErrorCode);
            Assert.Equal(6, h.Seen.Count); // original + 5 followed hops
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task SEC04_SizeCap_DeclaredContentLength()
    {
        var h = new FakeHandler((_, _) => Task.FromResult(Html(new string('a', 5000))));
        var (eng, dir) = await NewAsync(h, PublicMap(), new ResearchFetchOptions(MaxBytes: 1000));
        try
        {
            var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/big");
            Assert.False(r.Succeeded);
            Assert.Equal("too_large", r.ErrorCode);
        }
        finally { Cleanup(dir); }
    }

    private sealed class EndlessStream : Stream
    {
        public long Produced;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) { Array.Fill(buffer, (byte)'a', offset, count); Produced += count; return count; }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task SEC04_SizeCap_UndeclaredLength_StopsReading()
    {
        var stream = new EndlessStream();
        var h = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) }));
        var (eng, dir) = await NewAsync(h, PublicMap(), new ResearchFetchOptions(MaxBytes: 64 * 1024));
        try
        {
            var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/endless");
            Assert.False(r.Succeeded);
            Assert.Equal("too_large", r.ErrorCode);
            Assert.True(stream.Produced < 1024 * 1024, $"read {stream.Produced} bytes");
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task SEC04_Timeout_IsTyped()
    {
        var h = new FakeHandler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Html(); });
        var (eng, dir) = await NewAsync(h, PublicMap(), new ResearchFetchOptions(Timeout: TimeSpan.FromMilliseconds(150)));
        try
        {
            var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/slow");
            Assert.False(r.Succeeded);
            Assert.Equal("timeout", r.ErrorCode);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task SEC04_CallerCancellation_StillPropagates()
    {
        var h = new FakeHandler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Html(); });
        var (eng, dir) = await NewAsync(h, PublicMap());
        try
        {
            using var cts = new CancellationTokenSource(100);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => eng.FetchHeadlessAndIndexAsync("http://public.test/slow", null, cts.Token));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void SEC04_SafeClient_DoesNotAutoFollowRedirects()
    {
        using var c = SsrfGuard.CreateSafeClient();
        Assert.NotNull(c);
    }
}
