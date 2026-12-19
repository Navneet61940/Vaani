// FX 2026-12-14 (acceptance run 3, internet class: weather and news were answered from Wikipedia - "the sources only describe Jaipur" - or from the
// model's memory). Keyless, free, PUBLIC, read-only data for the two questions people ask most:
//   WEATHER  Open-Meteo (geocoding-api.open-meteo.com + api.open-meteo.com, no API key): the place from the sentence (else the profile setting
//            weather.city), the current temperature / sky / humidity / wind and today's high, low and rain chance;
//   NEWS     public RSS feeds (a short, editable list in Settings > Brain & internet, setting news.feeds; default: well-known Indian and world feeds):
//            headlines with their source and time, filtered by the topic words when there are any.
// The answer is built FROM THE FETCHED DATA ONLY (never the model's memory), names the source and the time, and is honest when offline. These requests
// go through the same web_search action, so the existing internet permission (ask once / standing choice) and the private-words check apply unchanged.
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using VAANI.Brain.Gateway;
using VAANI.Core.Models;

namespace VAANI.Wiring.Research;

public enum PublicQueryKind { Web, Weather, News }

/// <summary>What a search query asks for (weather / news / anything else) and its place or topic words. Pure, deterministic.</summary>
public sealed record PublicQuery(PublicQueryKind Kind, string Subject)
{
    private static readonly Regex WeatherWords = new(@"\b(weather|forecast|temperature|temp|mausam|mosam|tapmaan|taapmaan|barish|baarish|baarsih|rain(?:fall|ing|y)?|humidity|garmi|thand|thandi|dhoop|kohra|fog|degree|digri)\b|मौसम|तापमान|बारिश|बरसात|ठंड|गर्मी|कोहरा",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NewsWords = new(@"\b(news|headlines?|khabar|khabrein|khabren|samachar|breaking|latest\s+updates?)\b|खबर|ख़बर|समाचार|न्यूज़|न्यूज",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Words that are never a place or a topic (question words, time words, the weather / news words themselves).</summary>
    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "weather", "forecast", "temperature", "temp", "mausam", "mosam", "tapmaan", "taapmaan", "barish", "baarish", "rain", "rainfall", "humidity", "garmi", "thand", "thandi",
        "dhoop", "kohra", "fog", "degree", "digri", "news", "headline", "headlines", "khabar", "khabrein", "khabren", "samachar", "breaking", "latest", "update", "updates",
        "today", "todays", "today's", "now", "right", "current", "currently", "tomorrow", "tonight", "this", "week", "aaj", "abhi", "kal", "aj", "is", "the", "a", "an", "in", "at", "of", "for",
        "about", "on", "what", "what's", "whats", "how", "hows", "how's", "is", "will", "be", "it", "there", "kya", "kaisa", "kaise", "kaisi", "hai", "hain", "hoga", "hogi", "ka", "ki", "ke",
        "mein", "me", "mai", "par", "se", "ko", "batao", "bataiye", "bata", "do", "dijiye", "dikhao", "please", "tell", "me", "show", "check", "give", "kuch", "koi", "taaza", "taza",
        "news", "and", "or", "december", "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "2025", "2026", "2027",
        "आज", "अभी", "कल", "का", "की", "के", "में", "क्या", "कैसा", "कैसी", "है", "हैं", "बताओ", "बताइए", "मौसम", "खबर", "खबरें", "समाचार", "ताज़ा", "ताजा", "पर",
    };

    public static PublicQuery Classify(string? query)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return new(PublicQueryKind.Web, "");
        var kind = WeatherWords.IsMatch(q) ? PublicQueryKind.Weather : NewsWords.IsMatch(q) ? PublicQueryKind.News : PublicQueryKind.Web;
        if (kind == PublicQueryKind.Web) return new(kind, q);
        var words = Regex.Split(q, @"[^\p{L}\p{M}\p{N}'.-]+").Select(w => w.Trim('\'', '.', '-')).Where(w => w.Length > 1 && !Stop.Contains(w) && !Regex.IsMatch(w, @"^\d+$"));
        return new(kind, string.Join(' ', words).Trim());
    }
}

/// <summary>One weather reading from Open-Meteo.</summary>
public sealed record WeatherReading(string Place, string? Country, double? TempC, double? FeelsC, int? Humidity, double? WindKmh, int? Code,
    double? MaxC, double? MinC, int? RainChance, string LocalTime);

public sealed record NewsItem(string Title, string Source, DateTimeOffset? Published);

public enum PublicDataStatus { Found, NotFound, Offline, NeedsPlace }

public sealed record PublicDataResult(PublicDataStatus Status, string Text, string SourceName, long Ms);

/// <summary>The weather / news rung of web_search. Never throws except for cancellation.</summary>
public sealed class PublicDataLookup
{
    public const string CitySettingKey = "weather.city";
    public const string FeedsSettingKey = "news.feeds";
    public const int MaxFeeds = 8, MaxHeadlines = 5;

    /// <summary>Default feeds: well-known Indian and world news, public RSS, read only. The person edits the list in Settings > Brain &amp; internet.</summary>
    public static readonly IReadOnlyList<string> DefaultFeeds = new[]
    {
        "https://feeds.bbci.co.uk/news/world/rss.xml",
        "https://www.thehindu.com/news/national/feeder/default.rss",
        "https://indianexpress.com/feed/",
        "https://timesofindia.indiatimes.com/rssfeedstopstories.cms",
    };

    private readonly IHttpTransport _http;
    private readonly Func<string?> _city;
    private readonly Func<IReadOnlyList<string>> _feeds;
    private readonly TimeProvider _time;

    public PublicDataLookup(IHttpTransport http, Func<string?>? profileCity = null, Func<IReadOnlyList<string>>? feeds = null, TimeProvider? time = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _city = profileCity ?? (() => null);
        _feeds = feeds ?? (() => DefaultFeeds);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The feed list of a setting value (one https URL per line or comma; invalid lines dropped; empty = the defaults; at most 8).</summary>
    public static IReadOnlyList<string> ParseFeeds(string? setting)
    {
        var list = (setting ?? "").Split(new[] { '\n', '\r', ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsFeedUrl).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxFeeds).ToList();
        return list.Count == 0 ? DefaultFeeds : list;
    }

    /// <summary>https only, a real host, no user info, not a local / private address by name.</summary>
    public static bool IsFeedUrl(string? u) => Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Scheme == Uri.UriSchemeHttps && x.Host.Contains('.')
        && string.IsNullOrEmpty(x.UserInfo) && !x.IsLoopback && !IPAddress.TryParse(x.Host, out _);

    /// <summary>Weather or news for a classified query; null = not a weather / news query (the normal web search runs).</summary>
    public async Task<PublicDataResult?> TryAnswerAsync(string query, LanguageCode lang, CancellationToken ct)
    {
        var q = PublicQuery.Classify(query);
        return q.Kind switch
        {
            PublicQueryKind.Weather => await WeatherAsync(q.Subject, lang, ct).ConfigureAwait(false),
            PublicQueryKind.News => await NewsAsync(q.Subject, lang, ct).ConfigureAwait(false),
            _ => null,
        };
    }

    // ------------------------------------------------------------------ weather

    public async Task<PublicDataResult> WeatherAsync(string placeWords, LanguageCode lang, CancellationToken ct)
    {
        var started = _time.GetTimestamp();
        long Ms() => (long)_time.GetElapsedTime(started).TotalMilliseconds;
        var candidates = PlaceCandidates(placeWords);
        if (candidates.Count == 0 && _city() is { Length: > 0 } c) candidates.Add(c.Trim());
        if (candidates.Count == 0) return new(PublicDataStatus.NeedsPlace, PublicDataText.WhichPlace(lang), "Open-Meteo", Ms());
        try
        {
            (double Lat, double Lon, string Name, string? Country)? place = null;
            var reached = false;
            foreach (var cand in candidates.Take(3))
            {
                var body = await GetAsync("https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&format=json&name=" + Uri.EscapeDataString(cand), ct).ConfigureAwait(false);
                if (body is null) continue;
                reached = true;
                place = ParseGeocode(body);
                if (place is not null) break;
            }
            if (!reached) return new(PublicDataStatus.Offline, PublicDataText.Offline(lang, "Open-Meteo"), "Open-Meteo", Ms());
            if (place is not { } p) return new(PublicDataStatus.NotFound, PublicDataText.PlaceNotFound(lang, candidates[0]), "Open-Meteo", Ms());
            var url = "https://api.open-meteo.com/v1/forecast?latitude=" + p.Lat.ToString("0.####", CultureInfo.InvariantCulture) + "&longitude=" + p.Lon.ToString("0.####", CultureInfo.InvariantCulture)
                + "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m&daily=temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto&forecast_days=1";
            var r = await GetAsync(url, ct).ConfigureAwait(false);
            if (r is null) return new(PublicDataStatus.Offline, PublicDataText.Offline(lang, "Open-Meteo"), "Open-Meteo", Ms());
            var reading = ParseForecast(r, p.Name, p.Country);
            if (reading is null) return new(PublicDataStatus.NotFound, PublicDataText.NoData(lang, "Open-Meteo"), "Open-Meteo", Ms());
            return new(PublicDataStatus.Found, PublicDataText.Weather(lang, reading), "Open-Meteo (open-meteo.com)", Ms());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return new(PublicDataStatus.Offline, PublicDataText.Offline(lang, "Open-Meteo"), "Open-Meteo", Ms()); }
    }

    /// <summary>The place words to try: all of them together, then each word (longest first). At most 4.</summary>
    public static List<string> PlaceCandidates(string? words)
    {
        var w = (words ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(x => x.Length >= 3).ToList();
        var list = new List<string>();
        if (w.Count > 1) list.Add(string.Join(' ', w));
        list.AddRange(w.OrderByDescending(x => x.Length));
        return list.Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
    }

    public static (double Lat, double Lon, string Name, string? Country)? ParseGeocode(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("results", out var res) || res.ValueKind != JsonValueKind.Array || res.GetArrayLength() == 0) return null;
            var r = res[0];
            var lat = r.GetProperty("latitude").GetDouble();
            var lon = r.GetProperty("longitude").GetDouble();
            var name = r.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var country = r.TryGetProperty("country", out var c) ? c.GetString() : null;
            return (lat, lon, name, country);
        }
        catch (Exception) { return null; }
    }

    public static WeatherReading? ParseForecast(string body, string place, string? country)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("current", out var cur) || cur.ValueKind != JsonValueKind.Object) return null;
            double? D(JsonElement o, string n) => o.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : null;
            double? First(string n) => root.TryGetProperty("daily", out var d) && d.TryGetProperty(n, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0
                && a[0].ValueKind == JsonValueKind.Number ? a[0].GetDouble() : null;
            var time = cur.TryGetProperty("time", out var t) ? t.GetString() ?? "" : "";
            var temp = D(cur, "temperature_2m");
            if (temp is null) return null;
            return new WeatherReading(place, country, temp, D(cur, "apparent_temperature"), (int?)D(cur, "relative_humidity_2m"), D(cur, "wind_speed_10m"),
                (int?)D(cur, "weather_code"), First("temperature_2m_max"), First("temperature_2m_min"), (int?)First("precipitation_probability_max"),
                time.Length >= 16 ? time[11..16] : time);
        }
        catch (Exception) { return null; }
    }

    // ------------------------------------------------------------------ news

    public async Task<PublicDataResult> NewsAsync(string topic, LanguageCode lang, CancellationToken ct)
    {
        var started = _time.GetTimestamp();
        long Ms() => (long)_time.GetElapsedTime(started).TotalMilliseconds;
        IReadOnlyList<string> feeds;
        try { feeds = _feeds(); } catch (Exception) { feeds = DefaultFeeds; }
        var tasks = feeds.Where(IsFeedUrl).Take(MaxFeeds).Select(async f =>
        {
            var body = await GetAsync(f, ct).ConfigureAwait(false);
            return body is null ? null : ParseFeed(body, f);
        }).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var reached = results.Count(r => r is not null);
        if (reached == 0) return new(PublicDataStatus.Offline, PublicDataText.Offline(lang, "RSS"), "RSS", Ms());
        var all = results.Where(r => r is not null).SelectMany(r => r!).ToList();
        var words = topic.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2).ToList();
        var picked = words.Count == 0 ? all : all.Where(i => words.Any(w => i.Title.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        if (picked.Count == 0) return new(PublicDataStatus.NotFound, PublicDataText.NoNews(lang, topic, reached), "RSS", Ms());
        var top = picked.OrderByDescending(i => i.Published ?? DateTimeOffset.MinValue).Take(MaxHeadlines).ToList();
        var sources = string.Join(", ", top.Select(i => i.Source).Distinct());
        return new(PublicDataStatus.Found, PublicDataText.News(lang, topic, top, _time), sources, Ms());
    }

    /// <summary>RSS 2.0 (channel/item) or Atom (feed/entry): title, publication time and the feed's own title as the source. Never throws.</summary>
    public static IReadOnlyList<NewsItem> ParseFeed(string xml, string url)
    {
        var list = new List<NewsItem>();
        try
        {
            var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4_000_000 };
            using var reader = System.Xml.XmlReader.Create(new StringReader(xml), settings);
            var doc = XDocument.Load(reader);
            var root = doc.Root;
            if (root is null) return list;
            XNamespace atom = "http://www.w3.org/2005/Atom";
            var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : "";
            if (root.Name.LocalName == "rss" || root.Name.LocalName == "RDF")
            {
                var channel = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "channel");
                var source = Clean(channel?.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value) is { Length: > 0 } st ? st : host;
                foreach (var it in root.Descendants().Where(e => e.Name.LocalName == "item").Take(40))
                {
                    var title = Clean(it.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value);
                    if (title.Length < 6) continue;
                    var date = it.Elements().FirstOrDefault(e => e.Name.LocalName is "pubDate" or "date")?.Value;
                    list.Add(new NewsItem(title, Short(source, host), ParseDate(date)));
                }
            }
            else if (root.Name == atom + "feed")
            {
                var source = Clean(root.Element(atom + "title")?.Value) is { Length: > 0 } st ? st : host;
                foreach (var it in root.Elements(atom + "entry").Take(40))
                {
                    var title = Clean(it.Element(atom + "title")?.Value);
                    if (title.Length < 6) continue;
                    list.Add(new NewsItem(title, Short(source, host), ParseDate(it.Element(atom + "updated")?.Value ?? it.Element(atom + "published")?.Value)));
                }
            }
        }
        catch (Exception) { }
        return list;
    }

    private static string Short(string source, string host)
    {
        var s = Regex.Replace(source, @"\s*[-|:]\s*(Latest|Top|Breaking|World|National|Home).*$", "", RegexOptions.IgnoreCase).Trim();
        if (s.Length > 40) s = s[..40].Trim();
        return s.Length == 0 ? host : s;
    }

    private static string Clean(string? s)
    {
        var t = WebUtility.HtmlDecode(Regex.Replace(s ?? "", "<[^>]+>", " "));
        t = Regex.Replace(t, @"\s+", " ").Trim();
        return t.Length > 200 ? t[..200].Trim() + "..." : t;
    }

    private static DateTimeOffset? ParseDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim().Replace(" GMT", " +0000").Replace(" IST", " +0530").Replace(" UTC", " +0000");
        string[] formats = { "ddd, dd MMM yyyy HH:mm:ss zzz", "ddd, d MMM yyyy HH:mm:ss zzz", "ddd, dd MMM yyyy HH:mm zzz", "ddd, dd MMM yyyy HH:mm:ss zz00", "yyyy-MM-ddTHH:mm:ssK", "yyyy-MM-ddTHH:mm:ss.fffK" };
        t = Regex.Replace(t, @"([+-]\d{2})(\d{2})$", "$1:$2");
        if (DateTimeOffset.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d)) return d;
        return DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d2) ? d2 : null;
    }

    // ------------------------------------------------------------------ http

    private async Task<string?> GetAsync(string url, CancellationToken ct)
    {
        try
        {
            var r = await _http.SendAsync(new HttpTransportRequest(HttpMethod.Get, new Uri(url), null) { Timeout = TimeSpan.FromSeconds(12) }, ct).ConfigureAwait(false);
            return r.IsSuccess && r.Body.Length > 0 ? r.Body : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
    }
}

/// <summary>The spoken lines built from the fetched data (three languages, female first person; numbers come only from the data).</summary>
public static class PublicDataText
{
    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.English => en, LanguageCode.Hindi => hi, _ => hg };
    private static string N(double? d) => d is { } v ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture) : "?";

    /// <summary>WMO weather code -> words.</summary>
    public static string Sky(int? code, LanguageCode l) => code switch
    {
        0 => L(l, "clear sky", "साफ़ आसमान", "saaf aasmaan"),
        1 or 2 => L(l, "partly cloudy", "हल्के बादल", "halke badal"),
        3 => L(l, "overcast", "घने बादल", "ghane badal"),
        45 or 48 => L(l, "fog", "कोहरा", "kohra"),
        51 or 53 or 55 or 56 or 57 => L(l, "drizzle", "बूँदाबाँदी", "boondabaandi"),
        61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => L(l, "rain", "बारिश", "baarish"),
        71 or 73 or 75 or 77 or 85 or 86 => L(l, "snow", "बर्फ़", "barf"),
        95 or 96 or 99 => L(l, "thunderstorm", "आँधी-तूफ़ान", "aandhi-toofan"),
        _ => L(l, "weather unclear", "मौसम साफ़ नहीं पता", "mausam saaf nahi pata"),
    };

    public static string Weather(LanguageCode l, WeatherReading w)
    {
        var place = w.Country is { Length: > 0 } c ? $"{w.Place}, {c}" : w.Place;
        var sky = Sky(w.Code, l);
        var rain = w.RainChance is { } r ? L(l, $"; chance of rain {r}%", $"; बारिश की संभावना {r}%", $"; baarish ki sambhavna {r}%") : "";
        var hum = w.Humidity is { } h ? L(l, $", humidity {h}%", $", नमी {h}%", $", nami {h}%") : "";
        return L(l,
            $"{place}: now {N(w.TempC)}°C, {sky}{hum}. Today up to {N(w.MaxC)}°C, down to {N(w.MinC)}°C{rain}. (Source: Open-Meteo, reading of {w.LocalTime} local time)",
            $"{place}: अभी {N(w.TempC)}°C, {sky}{hum}। आज ज़्यादा से ज़्यादा {N(w.MaxC)}°C, कम से कम {N(w.MinC)}°C{rain}। (स्रोत: Open-Meteo, वहाँ के समय {w.LocalTime} की रीडिंग)",
            $"{place}: abhi {N(w.TempC)}°C, {sky}{hum}. Aaj zyada se zyada {N(w.MaxC)}°C, kam se kam {N(w.MinC)}°C{rain}. (Source: Open-Meteo, wahan ke {w.LocalTime} baje ki reading)");
    }

    public static string News(LanguageCode l, string topic, IReadOnlyList<NewsItem> items, TimeProvider time)
    {
        var head = topic.Length > 0
            ? L(l, $"Latest headlines about {topic}:", $"{topic} की ताज़ा सुर्ख़ियाँ:", $"{topic} ki taaza khabrein:")
            : L(l, "Latest headlines:", "ताज़ा सुर्ख़ियाँ:", "Taaza khabrein:");
        var now = time.GetUtcNow();
        var lines = items.Select((i, n) => $"{n + 1}. {i.Title} ({i.Source}{(i.Published is { } p ? ", " + Ago(l, now - p) : "")})");
        return head + "\n" + string.Join("\n", lines);
    }

    private static string Ago(LanguageCode l, TimeSpan d)
    {
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        if (d.TotalMinutes < 60) { var m = Math.Max(1, (int)d.TotalMinutes); return L(l, $"{m} min ago", $"{m} मिनट पहले", $"{m} min pehle"); }
        if (d.TotalHours < 48) { var h = (int)d.TotalHours; return L(l, $"{h} h ago", $"{h} घंटे पहले", $"{h} ghante pehle"); }
        var days = (int)d.TotalDays; return L(l, $"{days} days ago", $"{days} दिन पहले", $"{days} din pehle");
    }

    public static string WhichPlace(LanguageCode l) => L(l, "Which city's weather shall I check?", "किस शहर का मौसम देखूँ?", "Kis shehar ka mausam dekhun?");

    public static string PlaceNotFound(LanguageCode l, string place) => L(l,
        $"I could not find a place called \"{place}\". Which city did you mean?", $"मुझे \"{place}\" नाम की जगह नहीं मिली। आपका मतलब किस शहर से था?",
        $"Mujhe \"{place}\" naam ki jagah nahi mili. Aapka matlab kis shehar se tha?");

    public static string Offline(LanguageCode l, string source) => L(l,
        $"I could not reach {source} on the internet right now, so I have no fresh data and I won't guess. Shall I try again in a minute?",
        $"मैं अभी इंटरनेट पर {source} तक नहीं पहुँच पाई, इसलिए ताज़ा जानकारी नहीं है और मैं अंदाज़ा नहीं लगाऊँगी। क्या एक मिनट में फिर कोशिश करूँ?",
        $"Main abhi internet par {source} tak nahi pahunch paayi, isliye taaza jaankari nahi hai aur main andaaza nahi lagaungi. Kya ek minute mein phir koshish karun?");

    public static string NoData(LanguageCode l, string source) => L(l,
        $"{source} gave no usable reading. Shall I try again?", $"{source} से काम की रीडिंग नहीं मिली। क्या फिर कोशिश करूँ?", $"{source} se kaam ki reading nahi mili. Kya phir koshish karun?");

    public static string NoNews(LanguageCode l, string topic, int feeds) => L(l,
        $"None of the {feeds} news feeds I read has a headline about \"{topic}\" right now. Shall I search the wider internet instead?",
        $"मेरे पढ़े {feeds} समाचार फ़ीड में अभी \"{topic}\" पर कोई सुर्ख़ी नहीं है। क्या बड़े इंटरनेट पर खोजूँ?",
        $"Maine jo {feeds} news feeds padhe unmein abhi \"{topic}\" par koi headline nahi hai. Kya bade internet par khojun?");

    /// <summary>E7: the short internet ask line in the setting's language (frame &lt; 55 characters + the topic).</summary>
    public static string AskWeather(LanguageCode l, string place) => place.Length == 0
        ? L(l, "Shall I check the weather on the internet?", "क्या मैं इंटरनेट पर मौसम देख लूँ?", "Internet par mausam dekh loon?")
        : L(l, $"Shall I check {place}'s weather on the internet?", $"क्या मैं इंटरनेट पर {place} का मौसम देख लूँ?", $"Internet par {place} ka mausam dekh loon?");

    public static string AskNews(LanguageCode l, string topic) => topic.Length == 0
        ? L(l, "Shall I read the latest news on the internet?", "क्या मैं इंटरनेट पर ताज़ा खबरें देख लूँ?", "Internet par taaza khabrein dekh loon?")
        : L(l, $"Shall I read the latest news on {topic} on the internet?", $"क्या मैं इंटरनेट पर {topic} की ताज़ा खबरें देख लूँ?", $"Internet par {topic} ki taaza khabrein dekh loon?");
}
