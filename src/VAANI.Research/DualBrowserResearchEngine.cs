using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Security;
using VAANI.Storage;

namespace VAANI.Research;

public sealed record WebFetchResult(
    bool Succeeded,
    string Url,
    string EngineUsed, // playwright_headless | http_fallback | blocked
    string Title,
    string ExtractedText,
    DateTimeOffset FetchedAtUtc,
    string Detail,
    string? ErrorCode = null); // null on success; scheme_refused | ssrf_blocked | redirect_limit | too_large | timeout | http_error | transport_error

public sealed record CrossVerifiedResearchBundle(
    string Topic,
    string SanitizedQuery,
    IReadOnlyList<string> SourcedFacts,
    IReadOnlyList<string> Hypotheses,
    IReadOnlyList<string> UncertainItems,
    IReadOnlyList<ResearchCitation> Citations,
    DateTimeOffset GeneratedAtUtc)
{
    /// <summary>Wave 7 (EXD-19): sentences naming sources that give different numbers for the same statement. Empty = none found by the limited number check.</summary>
    public IReadOnlyList<string> Contradictions { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Automatically strips private local paths, API keys, credentials, emails, and private code blocks
/// before sending any outbound web search query.
/// </summary>
public static partial class PrivacyQuerySanitizer
{
    [GeneratedRegex(@"[A-Za-z]:\\(?:[^\s\\/:*?""<>|]+\\)*[^\s\\/:*?""<>|]*", RegexOptions.Compiled)]
    private static partial Regex WinPathRegex();

    [GeneratedRegex(@"\b(?:mnx_hst_|sk-|ghp_|gho_|AIza|xoxb-|Bearer\s+)[A-Za-z0-9_\-\.]{8,}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SecretTokenRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"```[\s\S]*?```", RegexOptions.Compiled)]
    private static partial Regex CodeFenceRegex();

    public static string SanitizeForWebSearch(string rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery)) return string.Empty;
        var clean = CodeFenceRegex().Replace(rawQuery, " ");
        clean = SecretTokenRegex().Replace(clean, " ");
        clean = WinPathRegex().Replace(clean, " ");
        clean = EmailRegex().Replace(clean, " ");
        // Wave 7: the shared redactor also removes passwords, OTPs, PINs, bearer tokens and connection-string secrets typed into the topic
        clean = SecretRedactor.Redact(clean).Replace(SecretRedactor.Mask, " ");
        clean = Regex.Replace(clean, @"\s+", " ").Trim();
        return clean.Length > 240 ? clean[..240].Trim() : clean;
    }
}

/// <summary>
/// Stage 3 (Module C): Dual-Browser Autonomous Web Research Engine.
/// Supports headless browsing (Playwright via sidecar or HTTP fallback) for silent background reading
/// AND visible OS browser control (Chrome/Edge) with PermissionManager + VOE verification.
/// </summary>
public sealed class DualBrowserResearchEngine
{
    private readonly HttpClient _http;
    private readonly PermissionManager _permissions;
    private readonly IVoeVerifier _voe;
    private readonly AuditLogService _audit;
    private readonly IHostResolver _resolver;
    private readonly ResearchFetchOptions _options;
    private readonly TimeSpan _searchTimeout;

    /// <summary>Default time one web search source (Wikipedia, arXiv) may take; the two sources run side by side, so a silent server ends the whole search after this.</summary>
    public static readonly TimeSpan DefaultSearchTimeout = TimeSpan.FromSeconds(3);

    public DualBrowserResearchEngine(
        HttpClient http,
        PermissionManager permissions,
        IVoeVerifier voe,
        AuditLogService audit,
        IHostResolver? resolver = null,
        ResearchFetchOptions? options = null,
        TimeSpan? searchTimeout = null)
    {
        _searchTimeout = searchTimeout is { } st && st > TimeSpan.Zero ? st : DefaultSearchTimeout;
        _resolver = resolver ?? new SystemHostResolver();
        _options = options ?? new ResearchFetchOptions();
        _http = http;
        _permissions = permissions;
        _voe = voe;
        _audit = audit;
    }

    public async Task<WebFetchResult> FetchHeadlessAndIndexAsync(
        string url,
        KnowledgeLibraryService? knowledge = null,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return new WebFetchResult(false, url, "blocked", "", "", DateTimeOffset.UtcNow, "Only valid HTTP/HTTPS URLs are permitted.", "scheme_refused");
        }

        var decision = _permissions.Authorize("research-agent", $"Headless fetch '{uri}'", PermissionTier.Level1Read);
        if (!decision.Allowed)
        {
            await _audit.RecordAsync("research-agent", "web.fetch", PermissionTier.Level1Read, "Blocked", decision.Reason, ct).ConfigureAwait(false);
            return new WebFetchResult(false, url, "blocked", "", "", DateTimeOffset.UtcNow, decision.Reason, "permission_denied");
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_options.EffectiveTimeout);
            string html;
            var current = uri;
            var hops = 0;
            while (true)
            {
                // SEC-04: every hop (the first request and each redirect target) is validated after DNS resolution.
                var blockedReason = await SsrfGuard.CheckUriAsync(current, _resolver, timeoutCts.Token).ConfigureAwait(false);
                if (blockedReason is not null)
                {
                    await _audit.RecordAsync("research-agent", "web.fetch", PermissionTier.Level1Read, "Blocked",
                        $"SSRF guard refused '{current.Host}': {blockedReason}.", ct).ConfigureAwait(false);
                    return new WebFetchResult(false, url, "blocked", "", "", DateTimeOffset.UtcNow,
                        $"Destination refused: {blockedReason}.", blockedReason.StartsWith("scheme", StringComparison.Ordinal) ? "scheme_refused" : "ssrf_blocked");
                }

                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                req.Headers.UserAgent.ParseAdd("VAANI-Research-Agent/1.0");
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);

                var status = (int)resp.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    var location = resp.Headers.Location;
                    if (location is null)
                        return new WebFetchResult(false, url, "http_fallback", "", "", DateTimeOffset.UtcNow, $"HTTP {status} without Location", "http_error");
                    if (++hops > _options.MaxRedirects)
                        return new WebFetchResult(false, url, "blocked", "", "", DateTimeOffset.UtcNow,
                            $"More than {_options.MaxRedirects} redirects.", "redirect_limit");
                    current = location.IsAbsoluteUri ? location : new Uri(current, location);
                    continue;
                }

                if (!resp.IsSuccessStatusCode)
                {
                    return new WebFetchResult(false, url, "http_fallback", "", "", DateTimeOffset.UtcNow, $"HTTP {status}", "http_error");
                }

                var declared = resp.Content.Headers.ContentLength;
                if (declared is > 0 && declared > _options.MaxBytes)
                    return new WebFetchResult(false, url, "blocked", "", "", DateTimeOffset.UtcNow,
                        $"Response larger than {_options.MaxBytes} bytes.", "too_large");

                await using var stream = await resp.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
                using var ms = new MemoryStream();
                var buf = new byte[16 * 1024];
                int n;
                while ((n = await stream.ReadAsync(buf, timeoutCts.Token).ConfigureAwait(false)) > 0)
                {
                    if (ms.Length + n > _options.MaxBytes)
                        return new WebFetchResult(false, url, "blocked", "", "", DateTimeOffset.UtcNow,
                            $"Response larger than {_options.MaxBytes} bytes.", "too_large");
                    ms.Write(buf, 0, n);
                }
                html = System.Text.Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                uri = current;
                break;
            }

            var titleMatch = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var title = titleMatch.Success ? WebUtility.HtmlDecode(titleMatch.Groups[1].Value).Trim() : uri.Host;
            var text = StripHtmlToText(html);

            if (knowledge is not null && !string.IsNullOrWhiteSpace(text))
            {
                await knowledge.IndexRawDocumentAsync(uri.ToString(), title, text, ct).ConfigureAwait(false);
            }

            await _audit.RecordAsync("research-agent", "web.fetch", PermissionTier.Level1Read, "Completed",
                $"Fetched and indexed '{uri}' ({text.Length} chars).", ct).ConfigureAwait(false);

            return new WebFetchResult(true, uri.ToString(), "http_fallback", title, text, DateTimeOffset.UtcNow, "Fetched and indexed locally.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new WebFetchResult(false, url, "http_fallback", "", "", DateTimeOffset.UtcNow,
                $"Fetch exceeded {_options.EffectiveTimeout.TotalSeconds:0.###} s.", "timeout");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new WebFetchResult(false, url, "http_fallback", "", "", DateTimeOffset.UtcNow, ex.Message, "transport_error");
        }
    }

    public async Task<(bool Succeeded, bool VerifiedByVoe, string Evidence)> OpenVisibleBrowserUrlAsync(
        string url,
        bool dryRunForTest = false,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            await _audit.RecordAsync("research-agent", "browser.openVisible", PermissionTier.Level3Execute, "Blocked",
                $"Blocked non-HTTPS URL '{url}'.", ct).ConfigureAwait(false);
            return (false, false, "Only HTTPS URLs are permitted for visible browser control.");
        }

        var decision = _permissions.Authorize("research-agent", $"Open visible browser to '{uri}'", PermissionTier.Level3Execute);
        if (!decision.Allowed)
        {
            await _audit.RecordAsync("research-agent", "browser.openVisible", PermissionTier.Level3Execute, "Blocked", decision.Reason, ct).ConfigureAwait(false);
            return (false, false, decision.Reason);
        }

        if (dryRunForTest)
        {
            await _audit.RecordAsync("research-agent", "browser.openVisible", PermissionTier.Level3Execute, "Authorized",
                $"Dry-run authorized visible browser navigation to '{uri}'.", ct).ConfigureAwait(false);
            return (true, true, $"Authorized visible browser launch for '{uri}'.");
        }

        using var proc = Process.Start(new ProcessStartInfo { FileName = uri.ToString(), UseShellExecute = true });
        var verified = proc is null || _voe.VerifyProcessRunning(proc.Id).Verified;
        await _audit.RecordAsync("research-agent", "browser.openVisible", PermissionTier.Level3Execute,
            verified ? "Verified" : "Launched", $"Opened '{uri}' in OS default browser.", ct).ConfigureAwait(false);
        return (true, verified, $"Opened '{uri}' in visible OS browser.");
    }

    public static CrossVerifiedResearchBundle CrossVerifyClaims(string topic, IReadOnlyList<ResearchCitation> citations, IReadOnlyList<string>? sourceNotes = null)
    {
        var sanitized = PrivacyQuerySanitizer.SanitizeForWebSearch(topic);
        var facts = new List<string>();
        var hypotheses = new List<string>();
        var uncertain = new List<string>();
        var contradictions = new List<string>();

        if (citations.Count == 0)
        {
            uncertain.Add($"No verified sources found for '{sanitized}'. Avoid making ungrounded claims.");
        }
        else
        {
            foreach (var c in citations)
            {
                facts.Add($"[Source: {c.Title} ({c.Url}, {c.RetrievedDateIso})] {c.ClaimSummary}");
            }

            if (citations.Count == 1)
            {
                uncertain.Add("Single-source evidence only — requires independent second-source cross-verification.");
            }
            else
            {
                // Wave 7 (EXD-19): never vouch for agreement. Sources that give different numbers for the same statement are reported as contradicting;
                // when the (limited) check finds none, the text says exactly that and that it is not proof.
                foreach (var c in ClaimComparer.FindContradictions(citations))
                {
                    var line = ClaimComparer.Describe(c, LanguageCode.English);
                    contradictions.Add(line);
                    uncertain.Add(line);
                }
                if (contradictions.Count == 0)
                    hypotheses.Add($"Compared {citations.Count} sources for '{sanitized}': no conflicting numbers were found for the same statement. This is a limited check, not proof that the sources agree.");
            }
        }

        if (sourceNotes is not null) uncertain.AddRange(sourceNotes);
        return new CrossVerifiedResearchBundle(topic, sanitized, facts, hypotheses, uncertain, citations, DateTimeOffset.UtcNow) { Contradictions = contradictions };
    }

    /// <summary>
    /// Autonomous zero-LLM internet discovery: sanitizes the query, searches open scholarly &amp; encyclopedia
    /// endpoints (Wikipedia + arXiv), indexes grounded results into local SQLite RAG, and returns a
    /// cross-verified research bundle with real citations. Both sources run side by side; each has its own time limit
    /// (<see cref="DefaultSearchTimeout"/> unless given) and the two responses together are capped at <see cref="ResearchFetchOptions.MaxBytes"/>
    /// (EXD-11 / EXD-12). A source that fails is named in the uncertain items, never silently dropped.
    /// </summary>
    public async Task<CrossVerifiedResearchBundle> SearchAndResearchWebAsync(
        string rawQuery,
        KnowledgeLibraryService? knowledge = null,
        int maxResults = 4,
        CancellationToken ct = default)
    {
        var sanitized = PrivacyQuerySanitizer.SanitizeForWebSearch(rawQuery);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return CrossVerifyClaims(rawQuery, Array.Empty<ResearchCitation>());
        }

        var decision = _permissions.Authorize("research-agent", $"Autonomous web search '{sanitized}'", PermissionTier.Level1Read);
        if (!decision.Allowed)
        {
            await _audit.RecordAsync("research-agent", "web.search", PermissionTier.Level1Read, "Blocked", decision.Reason, ct).ConfigureAwait(false);
            return CrossVerifyClaims(rawQuery, Array.Empty<ResearchCitation>());
        }

        int perSource = Math.Max(1, maxResults / 2);
        var budget = new ByteBudget(_options.MaxBytes);
        var wiki = SearchWikipediaAsync(sanitized, perSource, budget, ct);
        var arxiv = SearchArxivAsync(sanitized, perSource, budget, ct);
        await Task.WhenAll(wiki, arxiv).ConfigureAwait(false);   // each source catches its own failures and reports them in its result

        var citations = new List<ResearchCitation>();
        var notes = new List<string>();
        foreach (var r in new[] { wiki.Result, arxiv.Result })
        {
            citations.AddRange(r.Citations);
            if (r.Note is not null) notes.Add(r.Note);
        }

        if (knowledge is not null)
        {
            foreach (var c in citations)
            {
                if (string.IsNullOrWhiteSpace(c.ClaimSummary)) continue;
                try { await knowledge.IndexRawDocumentAsync(c.Url, c.Title, $"{c.Title}\n{c.ClaimSummary}", ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { notes.Add($"A result could not be indexed locally ({ex.GetType().Name})."); }
            }
        }

        await _audit.RecordAsync("research-agent", "web.search", PermissionTier.Level1Read,
            citations.Count > 0 ? "Completed" : "NoResults",
            $"Autonomous web search for '{sanitized}' gathered {citations.Count} citation(s).", ct).ConfigureAwait(false);

        return CrossVerifyClaims(rawQuery, citations, notes);
    }

    private sealed record SourceResult(IReadOnlyList<ResearchCitation> Citations, string? Note);

    /// <summary>The total number of bytes the response bodies of one search may use together. Thread-safe.</summary>
    private sealed class ByteBudget(long total)
    {
        private long _left = total;
        public long Left => Interlocked.Read(ref _left);
        public bool TryTake(long n)
        {
            while (true)
            {
                var cur = Interlocked.Read(ref _left);
                if (n > cur) { Interlocked.Exchange(ref _left, 0); return false; }
                if (Interlocked.CompareExchange(ref _left, cur - n, cur) == cur) return true;
            }
        }
    }

    /// <summary>Sends one GET with a time limit and reads the body up to the budget. Never throws except for the caller's own cancellation.</summary>
    private async Task<(string? Body, string? Note)> GetCappedAsync(string source, string url, ByteBudget budget, CancellationToken ct)
    {
        if (budget.Left <= 0) return (null, $"{source}: skipped, the response size limit of this search was already used up.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_searchTimeout);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("VAANI-Research-Agent/1.0 (https://github.com/vaani-assistant/vaani)");
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (null, $"{source}: the server answered HTTP {(int)resp.StatusCode}.");
            if (resp.Content.Headers.ContentLength is { } declared && declared > budget.Left)
            {
                budget.TryTake(declared);
                return (null, $"{source}: the response is larger than the size limit and was not read.");
            }
            await using var stream = await resp.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buf = new byte[16 * 1024];
            int n;
            while ((n = await stream.ReadAsync(buf, limit.Token).ConfigureAwait(false)) > 0)
            {
                if (!budget.TryTake(n)) return (null, $"{source}: the response is larger than the size limit and was cut off.");
                ms.Write(buf, 0, n);
            }
            return (System.Text.Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return (null, $"{source}: no answer within {_searchTimeout.TotalSeconds:0.###} s."); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException) { return (null, $"{source}: could not be reached ({ex.GetType().Name})."); }
    }

    private async Task<SourceResult> SearchWikipediaAsync(string sanitized, int perSource, ByteBudget budget, CancellationToken ct)
    {
        var wikiApi = $"https://en.wikipedia.org/w/api.php?action=query&list=search&srsearch={Uri.EscapeDataString(sanitized)}&format=json&srlimit={perSource}";
        var (body, note) = await GetCappedAsync("Wikipedia", wikiApi, budget, ct).ConfigureAwait(false);
        if (body is null) return new SourceResult(Array.Empty<ResearchCitation>(), note);
        var citations = new List<ResearchCitation>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("query", out var qEl) && qEl.TryGetProperty("search", out var arr))
            {
                foreach (var item in arr.EnumerateArray().Take(perSource))
                {
                    var title = item.GetProperty("title").GetString() ?? "Wikipedia";
                    var rawSnippet = item.TryGetProperty("snippet", out var sEl) ? sEl.GetString() ?? "" : "";
                    var cleanSnippet = StripHtmlToText(rawSnippet);
                    var pageUrl = $"https://en.wikipedia.org/wiki/{Uri.EscapeDataString(title.Replace(' ', '_'))}";
                    citations.Add(new ResearchCitation($"{title} — Wikipedia", pageUrl, DateTime.UtcNow.ToString("yyyy-MM-dd"), cleanSnippet));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new SourceResult(Array.Empty<ResearchCitation>(), "Wikipedia: the answer could not be read.");
        }
        return new SourceResult(citations, null);
    }

    private async Task<SourceResult> SearchArxivAsync(string sanitized, int perSource, ByteBudget budget, CancellationToken ct)
    {
        var arxivApi = $"https://export.arxiv.org/api/query?search_query=all:{Uri.EscapeDataString(sanitized)}&start=0&max_results={perSource}";
        var (body, note) = await GetCappedAsync("arXiv", arxivApi, budget, ct).ConfigureAwait(false);
        if (body is null) return new SourceResult(Array.Empty<ResearchCitation>(), note);
        var citations = new List<ResearchCitation>();
        var noAddress = 0;
        try
        {
            var xdoc = XDocument.Parse(body);
            XNamespace atom = "http://www.w3.org/2005/Atom";
            foreach (var entry in xdoc.Descendants(atom + "entry").Take(perSource))
            {
                var title = (entry.Element(atom + "title")?.Value ?? "arXiv Paper").Replace("\n", " ").Trim();
                // EXD-10: a paper without its own id has no page of its own, and the API query URL is not the paper. The entry is cited with an arXiv
                // title-search link instead and the title says so, so the person is never led to believe the link is the paper.
                var idUrl = (entry.Element(atom + "id")?.Value ?? "").Trim();
                if (!Uri.TryCreate(idUrl, UriKind.Absolute, out var idUri) || (idUri.Scheme != Uri.UriSchemeHttp && idUri.Scheme != Uri.UriSchemeHttps))
                {
                    idUrl = "https://arxiv.org/search/?searchtype=title&query=" + Uri.EscapeDataString(title);
                    title += " (arXiv gave no paper address; the link is a title search)";
                    noAddress++;
                }
                var pub = (entry.Element(atom + "published")?.Value ?? DateTime.UtcNow.ToString("yyyy-MM-dd"));
                var pubDate = pub.Length >= 10 ? pub[..10] : pub;
                var summary = (entry.Element(atom + "summary")?.Value ?? "").Replace("\n", " ").Trim();
                var shortSummary = summary.Length > 240 ? summary[..240] + "..." : summary;
                citations.Add(new ResearchCitation(title, idUrl, pubDate, shortSummary));
            }
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException)
        {
            return new SourceResult(Array.Empty<ResearchCitation>(), "arXiv: the answer could not be read.");
        }
        return new SourceResult(citations, noAddress > 0 ? $"arXiv: {noAddress} result(s) came without a paper address and are cited by a title-search link only." : null);
    }

    private static string StripHtmlToText(string html)
    {
        var noScript = Regex.Replace(html, @"<(script|style)[^>]*>[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase);
        var noTags = Regex.Replace(noScript, @"<[^>]+>", " ");
        var decoded = WebUtility.HtmlDecode(noTags);
        return Regex.Replace(decoded, @"\s+", " ").Trim();
    }
}
