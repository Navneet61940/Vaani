// FX 2026-12-14, acceptance run 3 class E6: weather (Open-Meteo, keyless) and news (public RSS) answered FROM THE FETCHED DATA, source named, honest
// when offline; the same web_search permission (ask once / standing choice). Fake HTTP here; the two LIVE calls run only with VAANI_LIVE_PUBLIC=1.
using VAANI.Brain.Gateway;
using VAANI.Core.Models;
using VAANI.Tests.Actions;
using VAANI.Tests.SelfBrainLadder;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Research;
using Xunit;

namespace VAANI.Tests.FxWave;

internal sealed class FakeHttp : IHttpTransport
{
    public readonly List<string> Urls = new();
    public Func<Uri, HttpTransportResponse> Answer { get; set; } = _ => new HttpTransportResponse(404, "");
    public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
    {
        lock (Urls) Urls.Add(request.Url.ToString());
        return Task.FromResult(Answer(request.Url));
    }
    public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct) => throw new NotSupportedException();

    public const string GeoJaipur = "{\"results\":[{\"name\":\"Jaipur\",\"latitude\":26.9196,\"longitude\":75.7878,\"country\":\"India\"}]}";
    public const string Forecast = "{\"current\":{\"time\":\"2026-12-14T10:30\",\"temperature_2m\":18.4,\"apparent_temperature\":17.2,\"relative_humidity_2m\":40,\"weather_code\":0,\"wind_speed_10m\":6.1},"
        + "\"daily\":{\"temperature_2m_max\":[24.6],\"temperature_2m_min\":[9.2],\"precipitation_probability_max\":[0]}}";
    public const string Rss = "<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>The Hindu - National</title>"
        + "<item><title>ISRO launches new weather satellite</title><pubDate>Mon, 14 Dec 2026 04:00:00 +0530</pubDate></item>"
        + "<item><title>Parliament session begins &amp; ends</title><pubDate>Sun, 13 Dec 2026 20:00:00 GMT</pubDate></item>"
        + "<item><title><![CDATA[Cricket: <b>India</b> win series]]></title><pubDate>Mon, 14 Dec 2026 02:00:00 GMT</pubDate></item></channel></rss>";
    public const string Atom = "<?xml version=\"1.0\"?><feed xmlns=\"http://www.w3.org/2005/Atom\"><title>World Desk</title>"
        + "<entry><title>ISRO and NASA sign a new pact</title><updated>2026-12-14T03:00:00Z</updated></entry></feed>";

    public static FakeHttp Working() => new()
    {
        Answer = u => u.Host switch
        {
            "geocoding-api.open-meteo.com" => new HttpTransportResponse(200, u.Query.Contains("Jaipur", StringComparison.OrdinalIgnoreCase) || u.Query.Contains("jaipur") ? GeoJaipur : "{\"results\":[]}"),
            "api.open-meteo.com" => new HttpTransportResponse(200, Forecast),
            "feeds.example.com" => new HttpTransportResponse(200, Rss),
            "atom.example.com" => new HttpTransportResponse(200, Atom),
            _ => new HttpTransportResponse(404, ""),
        },
    };
}

public class FxPublicDataTests
{
    private static readonly FixedClock Now = new(new DateTimeOffset(2026, 12, 14, 6, 0, 0, TimeSpan.Zero));

    private static PublicDataLookup Lookup(FakeHttp http, string? city = null, params string[] feeds) =>
        new(http, () => city, () => feeds.Length == 0 ? new[] { "https://feeds.example.com/rss", "https://atom.example.com/feed" } : feeds, Now);

    [Theory]
    [InlineData("Aaj Jaipur ka mausam kaisa hai?", PublicQueryKind.Weather, "Jaipur")]
    [InlineData("What's the weather in Mumbai right now?", PublicQueryKind.Weather, "Mumbai")]
    [InlineData("Jaipur weather today December 14 2026", PublicQueryKind.Weather, "Jaipur")]
    [InlineData("Delhi mein aaj mausam kaisa hai?", PublicQueryKind.Weather, "Delhi")]
    [InlineData("जयपुर का मौसम कैसा है", PublicQueryKind.Weather, "जयपुर")]
    [InlineData("kal pune mein barish hogi?", PublicQueryKind.Weather, "pune")]
    [InlineData("mausam batao", PublicQueryKind.Weather, "")]
    [InlineData("Latest news about ISRO", PublicQueryKind.News, "ISRO")]
    [InlineData("aaj ki taaza khabar", PublicQueryKind.News, "")]
    [InlineData("cricket news", PublicQueryKind.News, "cricket")]
    [InlineData("इसरो की खबर", PublicQueryKind.News, "इसरो")]
    [InlineData("capital of india", PublicQueryKind.Web, "capital of india")]
    [InlineData("who is the president of france", PublicQueryKind.Web, "who is the president of france")]
    public void Queries_are_classified_with_their_place_or_topic(string q, PublicQueryKind kind, string subject)
    {
        var c = PublicQuery.Classify(q);
        Assert.Equal(kind, c.Kind);
        Assert.Equal(subject, c.Subject);
    }

    [Theory]
    [InlineData("new delhi", new[] { "new delhi", "delhi", "new" })]
    [InlineData("Jaipur", new[] { "Jaipur" })]
    [InlineData("", new string[0])]
    [InlineData("a b", new string[0])]
    public void Place_candidates_try_the_whole_then_each_word(string words, string[] expected) => Assert.Equal(expected, PublicDataLookup.PlaceCandidates(words));

    [Theory]
    [InlineData(LanguageCode.Hinglish, "Jaipur, India: abhi 18°C, saaf aasmaan, nami 40%. Aaj zyada se zyada 25°C, kam se kam 9°C; baarish ki sambhavna 0%.")]
    [InlineData(LanguageCode.English, "Jaipur, India: now 18°C, clear sky, humidity 40%. Today up to 25°C, down to 9°C; chance of rain 0%.")]
    [InlineData(LanguageCode.Hindi, "Jaipur, India: अभी 18°C, साफ़ आसमान, नमी 40%।")]
    public async Task The_weather_is_said_from_the_fetched_data_with_the_source(LanguageCode lang, string expected)
    {
        var http = FakeHttp.Working();
        var r = await Lookup(http).TryAnswerAsync("Aaj Jaipur ka mausam kaisa hai?", lang, CancellationToken.None);
        Assert.Equal(PublicDataStatus.Found, r!.Status);
        Assert.StartsWith(expected, r.Text);
        Assert.Contains("Open-Meteo", r.Text);
        Assert.Contains("10:30", r.Text);
        Assert.Contains(http.Urls, u => u.StartsWith("https://geocoding-api.open-meteo.com/v1/search", StringComparison.Ordinal));
        Assert.Contains(http.Urls, u => u.Contains("latitude=26.9196") && u.Contains("longitude=75.7878"));
        Assert.DoesNotContain(http.Urls, u => u.Contains("key", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Without_a_place_the_profile_city_is_used()
    {
        var http = FakeHttp.Working();
        var r = await Lookup(http, "Jaipur").TryAnswerAsync("mausam batao", LanguageCode.Hinglish, CancellationToken.None);
        Assert.Equal(PublicDataStatus.Found, r!.Status);
    }

    [Fact]
    public async Task Without_any_place_she_asks_which_city()
    {
        var r = await Lookup(FakeHttp.Working()).TryAnswerAsync("mausam batao", LanguageCode.Hinglish, CancellationToken.None);
        Assert.Equal(PublicDataStatus.NeedsPlace, r!.Status);
        Assert.EndsWith("?", r.Text);
    }

    [Fact]
    public async Task An_unknown_place_is_said_honestly()
    {
        var r = await Lookup(FakeHttp.Working()).TryAnswerAsync("weather in Qwzxville", LanguageCode.English, CancellationToken.None);
        Assert.Equal(PublicDataStatus.NotFound, r!.Status);
        Assert.Contains("Qwzxville", r.Text);
    }

    [Theory]
    [InlineData(LanguageCode.Hinglish, "Main abhi internet par Open-Meteo tak nahi pahunch paayi")]
    [InlineData(LanguageCode.English, "I could not reach Open-Meteo")]
    [InlineData(LanguageCode.Hindi, "इंटरनेट पर Open-Meteo तक नहीं पहुँच पाई")]
    public async Task Offline_weather_is_an_honest_line_never_a_guess(LanguageCode lang, string expected)
    {
        var http = new FakeHttp { Answer = _ => throw new HttpRequestException("offline") };
        var r = await Lookup(http).TryAnswerAsync("Jaipur weather", lang, CancellationToken.None);
        Assert.Equal(PublicDataStatus.Offline, r!.Status);
        Assert.Contains(expected, r.Text);
        Assert.DoesNotContain("°", r.Text);
    }

    [Fact]
    public async Task News_headlines_come_from_the_feeds_filtered_by_the_topic_newest_first()
    {
        var r = await Lookup(FakeHttp.Working()).TryAnswerAsync("Latest news about ISRO", LanguageCode.English, CancellationToken.None);
        Assert.Equal(PublicDataStatus.Found, r!.Status);
        var lines = r.Text.Split('\n');
        Assert.Equal("Latest headlines about ISRO:", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("1. ISRO and NASA sign a new pact (World Desk, 3 h ago)", lines[1]);
        Assert.StartsWith("2. ISRO launches new weather satellite (The Hindu, 7 h ago)", lines[2]);
        Assert.Contains("h ago", lines[1]);
    }

    [Fact]
    public async Task News_without_a_topic_lists_the_latest_headlines()
    {
        var r = await Lookup(FakeHttp.Working()).TryAnswerAsync("aaj ki taaza khabar", LanguageCode.Hinglish, CancellationToken.None);
        Assert.Equal(PublicDataStatus.Found, r!.Status);
        Assert.StartsWith("Taaza khabrein:", r.Text);
        Assert.Contains("Cricket: India win series", r.Text);   // HTML inside CDATA is stripped
        Assert.Contains("&", r.Text);                             // entities are decoded
    }

    [Fact]
    public async Task A_topic_no_feed_has_is_said_and_one_question_asked()
    {
        var r = await Lookup(FakeHttp.Working()).TryAnswerAsync("news about volcanoes", LanguageCode.English, CancellationToken.None);
        Assert.Equal(PublicDataStatus.NotFound, r!.Status);
        Assert.EndsWith("?", r.Text);
    }

    [Fact]
    public async Task No_reachable_feed_is_offline()
    {
        var r = await Lookup(new FakeHttp()).TryAnswerAsync("latest news", LanguageCode.English, CancellationToken.None);
        Assert.Equal(PublicDataStatus.Offline, r!.Status);
    }

    [Fact]
    public async Task A_general_question_is_not_public_data()
    {
        Assert.Null(await Lookup(FakeHttp.Working()).TryAnswerAsync("capital of india", LanguageCode.English, CancellationToken.None));
    }

    [Theory]
    [InlineData("https://feeds.bbci.co.uk/news/world/rss.xml", true)]
    [InlineData("http://feeds.bbci.co.uk/news/world/rss.xml", false)]
    [InlineData("https://127.0.0.1/rss", false)]
    [InlineData("https://localhost/rss", false)]
    [InlineData("https://10.0.0.5/rss", false)]
    [InlineData("https://user:pw@example.com/rss", false)]
    [InlineData("file:///C:/x.xml", false)]
    [InlineData("not a url", false)]
    public void Feeds_are_https_on_real_host_names_only(string url, bool ok) => Assert.Equal(ok, PublicDataLookup.IsFeedUrl(url));

    [Fact]
    public void The_feed_setting_is_parsed_and_falls_back_to_the_defaults()
    {
        Assert.Equal(PublicDataLookup.DefaultFeeds, PublicDataLookup.ParseFeeds(null));
        Assert.Equal(PublicDataLookup.DefaultFeeds, PublicDataLookup.ParseFeeds("http://bad\nftp://x"));
        Assert.Equal(new[] { "https://a.example.com/rss", "https://b.example.com/rss" }, PublicDataLookup.ParseFeeds("https://a.example.com/rss\r\nhttps://b.example.com/rss, https://a.example.com/rss"));
        Assert.Equal(PublicDataLookup.MaxFeeds, PublicDataLookup.ParseFeeds(string.Join("\n", Enumerable.Range(1, 20).Select(i => $"https://f{i}.example.com/rss"))).Count);
    }

    [Fact]
    public void A_feed_with_a_doctype_is_refused_safely() =>
        Assert.Empty(PublicDataLookup.ParseFeed("<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e SYSTEM \"file:///C:/Windows/win.ini\">]><rss><channel><item><title>&e;</title></item></channel></rss>", "https://x.example.com"));

    [Theory]
    [InlineData(0, "clear sky")] [InlineData(2, "partly cloudy")] [InlineData(3, "overcast")] [InlineData(45, "fog")] [InlineData(53, "drizzle")]
    [InlineData(63, "rain")] [InlineData(81, "rain")] [InlineData(73, "snow")] [InlineData(95, "thunderstorm")] [InlineData(null, "weather unclear")]
    public void Weather_codes_become_words(int? code, string words) => Assert.Equal(words, PublicDataText.Sky(code, LanguageCode.English));

    [Fact]
    public void A_forecast_without_a_temperature_is_no_reading() => Assert.Null(PublicDataLookup.ParseForecast("{\"current\":{}}", "X", null));

    [Fact]
    public async Task Web_search_uses_the_public_data_and_names_it_after_the_yes()
    {
        var http = FakeHttp.Working();
        var web = new FakeWebLookup();
        var rig = new ExecRig(new WebSearchHandler(web, () => false) { PublicData = Lookup(http) });
        var held = await rig.Exec.ExecuteAsync(ExecRig.Act("web_search", "Aaj Jaipur ka mausam kaisa hai?", LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.True(held.NeedsConfirmation);
        Assert.Equal("Internet par Jaipur ka mausam dekh loon?", held.SpokenReply);
        Assert.Empty(http.Urls);                         // nothing fetched before the yes
        rig.Confirm.Enqueue(ExecRig.Yes());
        var done = await rig.Exec.TryResolvePendingAsync("haan", CancellationToken.None);
        Assert.Contains("18°C", done.Outcome!.SpokenReply);
        Assert.Contains("Open-Meteo", done.Outcome.SpokenReply);
        Assert.Empty(web.Queries);                       // never Wikipedia for the weather
    }

    [Fact]
    public async Task A_standing_web_choice_answers_the_weather_without_asking()
    {
        var rig = new ExecRig(new WebSearchHandler(new FakeWebLookup(), () => true) { PublicData = Lookup(FakeHttp.Working()) });
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("web_search", "weather in jaipur", LanguageCode.English), "t1", CancellationToken.None);
        Assert.False(o.NeedsConfirmation);
        Assert.Contains("Jaipur, India: now 18°C", o.SpokenReply);
    }

    // ---------------------------------------------------------------- LIVE (only with VAANI_LIVE_PUBLIC=1): one real call each, timings written out

    [Fact]
    public async Task Live_open_meteo_and_one_rss_feed()
    {
        if (Environment.GetEnvironmentVariable("VAANI_LIVE_PUBLIC") != "1") return;
        var transport = new VAANI.Brain.Gateway.Http.HttpClientTransport(VAANI.Brain.Gateway.Http.HttpClientTransport.CreateDefaultClient());
        var live = new PublicDataLookup(transport, () => null, () => new[] { "https://feeds.bbci.co.uk/news/world/rss.xml" });
        var w = await live.TryAnswerAsync("Aaj Jaipur ka mausam kaisa hai?", LanguageCode.Hinglish, CancellationToken.None);
        var n = await live.TryAnswerAsync("latest news", LanguageCode.English, CancellationToken.None);
        var outFile = Environment.GetEnvironmentVariable("VAANI_LIVE_OUT");
        if (outFile is { Length: > 0 })
            File.WriteAllText(outFile, $"weather: {w!.Status} {w.Ms} ms {w.SourceName}\n{w.Text}\n\nnews: {n!.Status} {n.Ms} ms {n.SourceName}\n{n.Text}\n");
        Assert.Equal(PublicDataStatus.Found, w!.Status);
        Assert.Equal(PublicDataStatus.Found, n!.Status);
    }
}
