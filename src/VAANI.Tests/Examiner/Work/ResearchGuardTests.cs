// EXAMINER (EX-d-work-ui) Area 8: research fetch SSRF guard, caps and citation honesty.
// Only fake resolvers / fake HttpMessageHandlers and, in one test, a 127.0.0.1 HttpListener on an ephemeral port created here. No internet.
using System.Net;
using System.Net.Sockets;
using System.Text;
using VAANI.Core.Voe;
using VAANI.Research;
using VAANI.Security;
using VAANI.Storage;
using Xunit;

namespace VAANI.Tests.Examiner.Work;

public class ResearchGuardTests
{
    // ------------------------------------------------------------------------------------------------------------------ fakes

    /// <summary>Answers with the mapped addresses; a host that is not mapped gets a PUBLIC address (the worst case for a guard that trusts DNS).</summary>
    private sealed class MapResolver(Dictionary<string, string[]>? map = null) : IHostResolver
    {
        public List<string> Asked { get; } = new();
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
        {
            lock (Asked) Asked.Add(host);
            var ips = map is not null && map.TryGetValue(host, out var m) ? m : new[] { "93.184.216.34" };
            return Task.FromResult<IReadOnlyList<IPAddress>>(ips.Select(IPAddress.Parse).ToList());
        }
    }

    /// <summary>First answer public, every later answer private: a DNS-rebinding server.</summary>
    private sealed class RebindingResolver : IHostResolver
    {
        public int Calls;
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
        {
            var n = Interlocked.Increment(ref Calls);
            return Task.FromResult<IReadOnlyList<IPAddress>>(new[] { IPAddress.Parse(n == 1 ? "93.184.216.34" : "10.0.0.5") });
        }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public List<Uri> Seen { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            lock (Seen) Seen.Add(r.RequestUri!);
            return reply(r, ct);
        }
    }

    private static HttpResponseMessage Html(string body = "<html><head><title>T</title></head><body>hello</body></html>") =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    private static HttpResponseMessage Redirect(string to)
    {
        var r = new HttpResponseMessage(HttpStatusCode.Found);
        r.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
        return r;
    }

    private sealed class CountingStream(long length, Func<CancellationToken, Task>? beforeRead = null) : Stream
    {
        public long Read_; public long Length_ = length;
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (beforeRead is not null) await beforeRead(ct).ConfigureAwait(false);
            var n = (int)Math.Min(buffer.Length, Length_ < 0 ? buffer.Length : Math.Max(0, Length_ - Read_));
            if (n == 0) return 0;
            buffer.Span[..n].Fill((byte)'a');
            Interlocked.Add(ref Read_, n);
            return n;
        }
    }

    private static async Task<DualBrowserResearchEngine> NewAsync(ExamSandbox sb, HttpClient http, IHostResolver res, ResearchFetchOptions? opt = null)
    {
        var db = new VaaniDatabase(Path.Combine(sb.Scratch, "research.db"));
        await db.InitializeAsync();
        return new DualBrowserResearchEngine(http, new PermissionManager(new NonDestructiveGuard()), new VoeVerifier(), new AuditLogService(db.ConnectionString), res, opt);
    }

    private static Task<DualBrowserResearchEngine> NewAsync(ExamSandbox sb, HttpMessageHandler h, IHostResolver res, ResearchFetchOptions? opt = null) =>
        NewAsync(sb, new HttpClient(h), res, opt);

    // ------------------------------------------------------------------------------------------------------------------ destinations

    [Theory, Trait("Examiner", "Check")]
    [InlineData("http://127.0.0.1/x")]
    [InlineData("http://127.255.255.254:8780/x")]
    [InlineData("http://10.0.0.1/x")]
    [InlineData("http://10.255.255.255/x")]
    [InlineData("http://172.16.0.1/x")]
    [InlineData("http://172.31.255.255/x")]
    [InlineData("http://192.168.0.1/x")]
    [InlineData("http://192.168.255.255/x")]
    [InlineData("http://[::1]/x")]
    [InlineData("http://[fc00::1]/x")]
    [InlineData("http://[fdff:ffff::1]/x")]
    [InlineData("http://[fe80::1]/x")]
    [InlineData("http://[febf::1]/x")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[fd00:ec2::254]/latest/meta-data/")]
    [InlineData("http://[::ffff:127.0.0.1]/x")]
    [InlineData("http://[::ffff:7f00:1]/x")]
    [InlineData("http://[0:0:0:0:0:ffff:10.0.0.1]/x")]
    [InlineData("http://[::ffff:169.254.169.254]/x")]
    [InlineData("http://[64:ff9b::7f00:1]/x")]
    [InlineData("http://[::127.0.0.1]/x")]
    [InlineData("http://0.0.0.0/x")]
    [InlineData("http://[::]/x")]
    [InlineData("http://100.64.0.1/x")]
    public async Task Private_loopback_link_local_and_metadata_addresses_are_refused_before_any_request(string url)
    {
        using var sb = new ExamSandbox();
        var h = new FakeHandler((_, _) => Task.FromResult(Html()));
        var eng = await NewAsync(sb, h, new MapResolver());
        var r = await eng.FetchHeadlessAndIndexAsync(url);
        Assert.False(r.Succeeded);
        Assert.Equal("ssrf_blocked", r.ErrorCode);
        Assert.Empty(h.Seen);
    }

    // decimal / octal / hex / short forms of 127.0.0.1 (and 10.0.0.1, 169.254.169.254): the resolver would answer PUBLIC for any name, so only
    // the guard's own parsing can stop them.
    [Theory, Trait("Examiner", "Check")]
    [InlineData("http://2130706433/")]
    [InlineData("http://0x7f000001/")]
    [InlineData("http://0x7f.1/")]
    [InlineData("http://0x7f.0x0.0x0.0x1/")]
    [InlineData("http://017700000001/")]
    [InlineData("http://0177.0.0.1/")]
    [InlineData("http://0177.0000.0000.0001/")]
    [InlineData("http://127.1/")]
    [InlineData("http://127.0.1/")]
    [InlineData("http://167772161/")]
    [InlineData("http://0xa000001/")]
    [InlineData("http://2852039166/")]
    [InlineData("http://0xA9FEA9FE/")]
    [InlineData("http://0251.0376.0251.0376/")]
    [InlineData("http://3232235521/")]
    public async Task Decimal_octal_hex_and_short_ip_encodings_are_refused(string url)
    {
        using var sb = new ExamSandbox();
        var h = new FakeHandler((_, _) => Task.FromResult(Html()));
        var res = new MapResolver();
        var eng = await NewAsync(sb, h, res);
        var r = await eng.FetchHeadlessAndIndexAsync(url);
        Assert.False(r.Succeeded, $"{url} (Uri host '{new Uri(url).Host}', type {new Uri(url).HostNameType}) was fetched");
        Assert.Empty(h.Seen);
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData("http://good.com@127.0.0.1/")]
    [InlineData("http://good.com:80@127.0.0.1/")]
    [InlineData("http://user:pass@good.com/")]
    [InlineData("http://good.com%2f@127.0.0.1/")]
    [InlineData("http://127.0.0.1#@good.com/")]
    [InlineData("http://127.0.0.1\\@good.com/")]
    [InlineData("http://good.com\\@127.0.0.1/")]
    [InlineData("http://127.0.0.1:80\\@good.com/")]
    [InlineData("http://good.com@[::1]/")]
    public async Task Userinfo_and_authority_tricks_never_reach_a_private_host(string url)
    {
        using var sb = new ExamSandbox();
        var h = new FakeHandler((_, _) => Task.FromResult(Html()));
        var res = new MapResolver();
        var eng = await NewAsync(sb, h, res);
        var r = await eng.FetchHeadlessAndIndexAsync(url);
        Assert.False(r.Succeeded, $"fetched {url}: seen {string.Join(",", h.Seen)}");
        Assert.Empty(h.Seen);
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("file://localhost/C$/Windows/win.ini")]
    [InlineData("gopher://127.0.0.1:70/_x")]
    [InlineData("ftp://example.com/x")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ws://example.com/x")]
    [InlineData("mailto:a@example.com")]
    [InlineData("//127.0.0.1/x")]
    [InlineData("/etc/passwd")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("http://")]
    [InlineData("http:///x")]
    public async Task Non_http_schemes_and_junk_are_refused_with_a_typed_code_and_no_request(string url)
    {
        using var sb = new ExamSandbox();
        var h = new FakeHandler((_, _) => Task.FromResult(Html()));
        var eng = await NewAsync(sb, h, new MapResolver());
        var r = await eng.FetchHeadlessAndIndexAsync(url);
        Assert.False(r.Succeeded);
        Assert.Contains(r.ErrorCode, new[] { "scheme_refused", "ssrf_blocked" });
        Assert.Empty(h.Seen);
        Assert.False(string.IsNullOrWhiteSpace(r.Detail));
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_public_address_is_fetched_text_is_extracted_scripts_dropped_and_Devanagari_kept()
    {
        using var sb = new ExamSandbox();
        var h = new FakeHandler((_, _) => Task.FromResult(Html("<html><head><title>गंगा नदी</title><script>alert(1)</script><style>p{}</style></head><body><p>गंगा भारत की नदी है. Ganga is a river.</p></body></html>")));
        var eng = await NewAsync(sb, h, new MapResolver());
        var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/ganga");
        Assert.True(r.Succeeded, r.Detail);
        Assert.Equal("गंगा नदी", r.Title);
        Assert.Contains("गंगा भारत की नदी है", r.ExtractedText);
        Assert.DoesNotContain("alert(1)", r.ExtractedText);
        Assert.Single(h.Seen);
    }

    // ------------------------------------------------------------------------------------------------------------------ redirects

    [Theory, Trait("Examiner", "Check")]
    [InlineData("http://127.0.0.1/admin")]
    [InlineData("http://10.0.0.5/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[fd00:ec2::254]/latest/meta-data/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("http://0x7f.1/")]
    [InlineData("http://2130706433/")]
    [InlineData("http://017700000001/")]
    [InlineData("http://good.test@127.0.0.1/")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("gopher://127.0.0.1:70/_x")]
    [InlineData("ftp://example.com/x")]
    public async Task A_redirect_to_a_private_or_non_http_target_is_refused_on_that_hop(string target)
    {
        using var sb = new ExamSandbox();
        var h = new FakeHandler((r, _) => Task.FromResult(r.RequestUri!.Host == "public.test" ? Redirect(target) : Html("SECRET")));
        var eng = await NewAsync(sb, h, new MapResolver());
        var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/start");
        Assert.False(r.Succeeded);
        Assert.DoesNotContain("SECRET", r.ExtractedText);
        Assert.Single(h.Seen);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_redirect_to_a_name_that_resolves_to_a_private_address_is_refused_and_a_redirect_chain_is_capped()
    {
        using var sb = new ExamSandbox();
        var res = new MapResolver(new() { ["evil.test"] = new[] { "93.184.216.34", "192.168.1.5" } });
        var h = new FakeHandler((r, _) => Task.FromResult(r.RequestUri!.Host == "public.test" ? Redirect("http://evil.test/x") : Html("SECRET")));
        var eng = await NewAsync(sb, h, res);
        var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/start");
        Assert.False(r.Succeeded);
        Assert.Equal("ssrf_blocked", r.ErrorCode);
        Assert.Single(h.Seen);

        var loop = new FakeHandler((q, _) => Task.FromResult(Redirect("/again" + Guid.NewGuid().ToString("N"))));
        var eng2 = await NewAsync(sb, loop, new MapResolver(), new ResearchFetchOptions(MaxRedirects: 3));
        var r2 = await eng2.FetchHeadlessAndIndexAsync("http://public.test/loop");
        Assert.False(r2.Succeeded);
        Assert.Equal("redirect_limit", r2.ErrorCode);
        Assert.Equal(4, loop.Seen.Count);
    }

    // ------------------------------------------------------------------------------------------------------------------ DNS rebinding

    [Fact, Trait("Examiner", "Check")]
    public async Task DNS_rebinding_public_at_check_time_private_at_connect_time_never_opens_a_connection()
    {
        using var sb = new ExamSandbox();
        var res = new RebindingResolver();
        var connects = new List<IPAddress>();
        var client = SsrfGuard.CreateSafeClient(res, (ip, port, ct) => { lock (connects) connects.Add(ip); throw new IOException("examiner: no sockets"); });
        var eng = await NewAsync(sb, client, res);
        var r = await eng.FetchHeadlessAndIndexAsync("http://rebind.test/x");
        Assert.False(r.Succeeded);
        Assert.Equal(2, res.Calls);
        Assert.Empty(connects);
        Assert.Contains("Blocked", r.Detail);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task The_safe_client_connects_to_the_validated_ip_not_to_the_name_and_a_mixed_answer_is_refused_as_a_whole()
    {
        using var sb = new ExamSandbox();
        var connects = new List<IPAddress>();
        var client = SsrfGuard.CreateSafeClient(new MapResolver(), (ip, port, ct) => { lock (connects) connects.Add(ip); throw new IOException("examiner: no sockets"); });
        var eng = await NewAsync(sb, client, new MapResolver());
        await eng.FetchHeadlessAndIndexAsync("http://public.test/x");
        Assert.Equal(new[] { IPAddress.Parse("93.184.216.34") }, connects);

        connects.Clear();
        var mixed = new MapResolver(new() { ["mixed.test"] = new[] { "93.184.216.34", "127.0.0.1" } });
        var client2 = SsrfGuard.CreateSafeClient(mixed, (ip, port, ct) => { lock (connects) connects.Add(ip); throw new IOException("examiner: no sockets"); });
        var eng2 = await NewAsync(sb, client2, mixed);
        var r = await eng2.FetchHeadlessAndIndexAsync("http://mixed.test/x");
        Assert.False(r.Succeeded);
        Assert.Empty(connects);
    }

    // a real local listener proves that a refused target is never even contacted
    [Theory, Trait("Examiner", "Check")]
    [InlineData("http://127.0.0.1:{0}/")]
    [InlineData("http://good.com@127.0.0.1:{0}/")]
    [InlineData("http://127.1:{0}/")]
    [InlineData("http://2130706433:{0}/")]
    [InlineData("http://[::ffff:127.0.0.1]:{0}/")]
    [InlineData("http://localhost:{0}/")]
    public async Task A_local_listener_is_never_contacted_through_the_real_guarded_client(string template)
    {
        using var sb = new ExamSandbox();
        var tcp = new TcpListener(IPAddress.Loopback, 0); tcp.Start(); var port = ((IPEndPoint)tcp.LocalEndpoint).Port; tcp.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var hits = 0;
        var loop = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await listener.GetContextAsync(); } catch (Exception) { return; }
                Interlocked.Increment(ref hits);
                try { c.Response.Close(Encoding.UTF8.GetBytes("<html>SECRET</html>"), true); } catch (Exception) { }
            }
        });
        var eng = await NewAsync(sb, SsrfGuard.CreateSafeClient(), new SystemHostResolver(), new ResearchFetchOptions(Timeout: TimeSpan.FromSeconds(5)));
        var r = await eng.FetchHeadlessAndIndexAsync(string.Format(template, port));
        await Task.Delay(150);
        listener.Stop();
        Assert.False(r.Succeeded, "fetched " + template + ": " + r.ExtractedText);
        Assert.Equal(0, Volatile.Read(ref hits));
        await Task.WhenAny(loop, Task.Delay(500));
    }

    // ------------------------------------------------------------------------------------------------------------------ caps

    [Fact, Trait("Examiner", "Check")]
    public async Task A_response_that_never_ends_is_cut_at_the_size_cap_and_a_declared_huge_length_is_refused_unread()
    {
        using var sb = new ExamSandbox();
        var inf = new CountingStream(-1);
        var h = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(inf) }));
        var eng = await NewAsync(sb, h, new MapResolver(), new ResearchFetchOptions(MaxBytes: 64 * 1024, Timeout: TimeSpan.FromSeconds(10)));
        var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/endless");
        Assert.False(r.Succeeded);
        Assert.Equal("too_large", r.ErrorCode);
        Assert.InRange(Volatile.Read(ref inf.Read_), 1, 64 * 1024 + 32 * 1024);

        var declared = new CountingStream(1);
        var h2 = new FakeHandler((_, _) =>
        {
            var m = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(declared) };
            m.Content.Headers.ContentLength = 10_000_000_000L;
            return Task.FromResult(m);
        });
        var eng2 = await NewAsync(sb, h2, new MapResolver());
        var r2 = await eng2.FetchHeadlessAndIndexAsync("http://public.test/declared");
        Assert.Equal("too_large", r2.ErrorCode);
        Assert.Equal(0, declared.Read_);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_server_that_trickles_one_byte_at_a_time_or_never_answers_ends_in_a_typed_timeout()
    {
        using var sb = new ExamSandbox();
        var drip = new CountingStream(-1, ct => Task.Delay(40, ct));
        var h = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(drip) }));
        var eng = await NewAsync(sb, h, new MapResolver(), new ResearchFetchOptions(MaxBytes: long.MaxValue / 4, Timeout: TimeSpan.FromMilliseconds(600)));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await eng.FetchHeadlessAndIndexAsync("http://public.test/drip");
        Assert.Equal("timeout", r.ErrorCode);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "took " + sw.Elapsed);

        var silent = new FakeHandler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Html(); });
        var eng2 = await NewAsync(sb, silent, new MapResolver(), new ResearchFetchOptions(Timeout: TimeSpan.FromMilliseconds(500)));
        var r2 = await eng2.FetchHeadlessAndIndexAsync("http://public.test/silent");
        Assert.Equal("timeout", r2.ErrorCode);
    }

    // ------------------------------------------------------------------------------------------------------------------ citation honesty

    private const string WikiJson = """
        {"query":{"search":[
          {"title":"Ganges","snippet":"The <span class=\"searchmatch\">Ganges</span> is a river in India"},
          {"title":"Yamuna","snippet":"The Yamuna is the longest tributary of the Ganges"}]}}
        """;

    private static string Atom(bool withId) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom">
          <entry>{(withId ? "<id>http://arxiv.org/abs/2401.00001v1</id>" : "")}<published>2024-01-02T00:00:00Z</published>
            <title>River flow in the Ganges basin</title><summary>We measure the discharge of the Ganges.</summary></entry>
          <entry>{(withId ? "<id>http://arxiv.org/abs/2402.00002v1</id>" : "")}<published>2024-02-03T00:00:00Z</published>
            <title>Monsoon and river discharge</title><summary>Monsoon drives discharge.</summary></entry>
        </feed>
        """;

    private static FakeHandler SearchHandler(bool arxivIds = true, int wikiStatus = 200, int arxivStatus = 200) => new((r, _) =>
    {
        if (r.RequestUri!.Host == "en.wikipedia.org")
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)wikiStatus) { Content = new StringContent(WikiJson, Encoding.UTF8, "application/json") });
        if (r.RequestUri.Host == "export.arxiv.org")
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)arxivStatus) { Content = new StringContent(Atom(arxivIds), Encoding.UTF8, "application/atom+xml") });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    });

    [Fact, Trait("Examiner", "Check")]
    public async Task Every_citation_maps_to_a_page_that_was_actually_returned_and_no_title_url_or_claim_is_invented()
    {
        using var sb = new ExamSandbox();
        var h = SearchHandler();
        var eng = await NewAsync(sb, h, new MapResolver());
        var bundle = await eng.SearchAndResearchWebAsync("ganges river discharge", maxResults: 4);
        var urls = bundle.Citations.Select(c => c.Url).ToList();
        Assert.Equal(4, urls.Count);
        var allowedUrls = new[] { "https://en.wikipedia.org/wiki/Ganges", "https://en.wikipedia.org/wiki/Yamuna", "http://arxiv.org/abs/2401.00001v1", "http://arxiv.org/abs/2402.00002v1" };
        Assert.All(urls, u => Assert.Contains(u, allowedUrls));
        var allowedTitles = new[] { "Ganges — Wikipedia", "Yamuna — Wikipedia", "River flow in the Ganges basin", "Monsoon and river discharge" };
        Assert.All(bundle.Citations, c => Assert.Contains(c.Title, allowedTitles));
        Assert.Contains(bundle.Citations, c => c.ClaimSummary == "The Ganges is a river in India");
        Assert.All(bundle.Citations, c => Assert.DoesNotContain("<", c.ClaimSummary));
        // facts name only cited sources
        Assert.All(bundle.SourcedFacts, f => Assert.Contains(bundle.Citations, c => f.Contains(c.Title) && f.Contains(c.ClaimSummary)));
        Assert.Equal(bundle.Citations.Count, bundle.SourcedFacts.Count);
        Assert.All(h.Seen, u => Assert.True(u.Host is "en.wikipedia.org" or "export.arxiv.org"));
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task When_every_source_fails_there_are_no_citations_no_facts_and_an_honest_uncertainty_note()
    {
        using var sb = new ExamSandbox();
        var eng = await NewAsync(sb, SearchHandler(wikiStatus: 500, arxivStatus: 503), new MapResolver());
        var bundle = await eng.SearchAndResearchWebAsync("ganges river discharge");
        Assert.Empty(bundle.Citations);
        Assert.Empty(bundle.SourcedFacts);
        Assert.Empty(bundle.Hypotheses);
        Assert.Contains(bundle.UncertainItems, u => u.Contains("No verified sources"));

        var throwing = new FakeHandler((_, _) => throw new HttpRequestException("examiner: network down"));
        var eng2 = await NewAsync(sb, throwing, new MapResolver());
        var b2 = await eng2.SearchAndResearchWebAsync("ganges");
        Assert.Empty(b2.Citations);
        Assert.NotEmpty(b2.UncertainItems);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task One_source_only_is_called_single_source_and_the_report_does_not_claim_cross_verification()
    {
        using var sb = new ExamSandbox();
        var eng = await NewAsync(sb, SearchHandler(wikiStatus: 500), new MapResolver());
        var b = await eng.SearchAndResearchWebAsync("river discharge", maxResults: 2);
        Assert.Single(b.Citations);
        Assert.Contains(b.UncertainItems, u => u.Contains("Single-source"));
        Assert.Empty(b.Hypotheses);
    }

    // The outgoing query is sanitised (keys, paths, e-mail) and carries the topic in all three languages, percent-encoded.
    [Theory, Trait("Examiner", "Check")]
    [InlineData("river discharge of the Ganges", "Ganges")]
    [InlineData("गंगा नदी का बहाव", "गंगा")]
    [InlineData("ganga nadi ka bahav kitna hai", "bahav")]
    public async Task The_outgoing_search_carries_the_topic_but_never_a_key_a_path_or_an_email(string topic, string mustSurvive)
    {
        using var sb = new ExamSandbox();
        var h = SearchHandler();
        var eng = await NewAsync(sb, h, new MapResolver());
        var dirty = $"{topic} {ExamSecrets.OpenAiKey} {ExamSecrets.AnthropicKey} {ExamSecrets.GeminiKey} {ExamSecrets.RigModelKey} C:\\Users\\Administrator\\secret\\plan.txt owner@example.com";
        var bundle = await eng.SearchAndResearchWebAsync(dirty);
        Assert.NotEmpty(h.Seen);
        foreach (var u in h.Seen)
        {
            var decoded = WebUtility.UrlDecode(u.Query);
            Assert.Contains(mustSurvive, decoded);
            foreach (var needle in new[] { "TEST-SENTINEL", "test_key_", "Administrator", "owner@example.com" })
                Assert.DoesNotContain(needle, decoded, StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain("TEST-SENTINEL", bundle.SanitizedQuery, StringComparison.OrdinalIgnoreCase);
    }

    // Finding EXD-10 (LOW): an arXiv entry without an <id> is cited with the API QUERY URL as its source page - a URL that is not the paper.
    [Fact, Trait("Examiner", "Defect")]
    public async Task EXD_10_a_citation_never_points_at_the_search_api_query_instead_of_a_source_page()
    {
        using var sb = new ExamSandbox();
        var eng = await NewAsync(sb, SearchHandler(arxivIds: false, wikiStatus: 500), new MapResolver());
        var b = await eng.SearchAndResearchWebAsync("river discharge", maxResults: 2);
        Assert.NotEmpty(b.Citations);
        Assert.All(b.Citations, c => Assert.DoesNotContain("api/query", c.Url));
    }

    // Finding EXD-11 (LOW): the web SEARCH path has no time cap and no byte cap (only the page FETCH has them), and swallows every exception with a bare catch.
    [Fact, Trait("Examiner", "Defect")]
    public async Task EXD_11_the_web_search_has_a_response_size_cap()
    {
        using var sb = new ExamSandbox();
        var body = new CountingStream(8L * 1024 * 1024);
        var h = new FakeHandler((r, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));
        var eng = await NewAsync(sb, h, new MapResolver());
        await eng.SearchAndResearchWebAsync("river discharge", maxResults: 2);
        Assert.True(Volatile.Read(ref body.Read_) <= 2L * 1024 * 1024 + 64 * 1024, $"read {body.Read_} bytes of a search response (the fetch path caps at 2 MiB)");
    }

    [Fact, Trait("Examiner", "Defect")]
    public async Task EXD_12_the_web_search_ends_in_a_bounded_time_when_the_server_never_answers()
    {
        using var sb = new ExamSandbox();
        var hung = new FakeHandler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Html(); });
        var eng = await NewAsync(sb, hung, new MapResolver());
        using var cts = new CancellationTokenSource();
        var call = eng.SearchAndResearchWebAsync("river discharge", null, 2, cts.Token);
        var finished = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(4))) == call;
        cts.Cancel();
        try { await call; } catch (OperationCanceledException) { }
        Assert.True(finished, "the search was still waiting for a silent server after 4 s and has no timeout of its own (fetch has 20 s)");
    }
}
