// The inverted index: normalisation (English / Hindi / Hinglish), O(1) alias hits, ranked retrieval in three languages, OS filtering, the 5 ms budget,
// and OS detection (Windows 10 vs 11 by build, Linux by os-release).
using System.Diagnostics;
using VAANI.OsAtlas;
using Xunit;

namespace VAANI.Tests.Atlas;

public class AtlasIndexTests
{
    private static AtlasCatalog Shipped => AtlasCatalog.Shipped;

    [Theory]
    [InlineData("Mera IP-address DIKHAO!!", "mera ip adres dikhao")]
    [InlineData("dikhaao", "dikhao")]
    [InlineData("internet", "internet")]
    [InlineData("off", "off")]
    [InlineData("phone", "fone")]
    public void Fold_lowercases_strips_punctuation_and_folds_roman_hindi_spelling(string input, string expected) =>
        Assert.Equal(expected, TextNormalizer.Fold(input));

    [Fact]
    public void Devanagari_nukta_and_chandrabindu_are_folded()
    {
        Assert.Equal(TextNormalizer.Fold("आवाज"), TextNormalizer.Fold("आवाज़"));
        Assert.Equal(TextNormalizer.Fold("हूं"), TextNormalizer.Fold("हूँ"));
    }

    [Fact]
    public void Invisible_characters_never_split_or_hide_a_word()
    {
        Assert.Equal(TextNormalizer.Fold("wifi"), TextNormalizer.Fold("wi\u200Bfi"));
        Assert.Equal(TextNormalizer.Fold("ping"), TextNormalizer.Fold("pi\u200Dng\u202E"));
    }

    [Fact]
    public void Stop_words_go_and_cross_script_synonyms_meet()
    {
        Assert.Equal(TextNormalizer.Tokens("wifi"), TextNormalizer.Tokens("वाईफाई"));
        Assert.Equal(TextNormalizer.Tokens("wifi"), TextNormalizer.Tokens("wi fi"));
        Assert.Equal(TextNormalizer.Tokens("battery"), TextNormalizer.Tokens("बैटरी"));
        Assert.DoesNotContain(TextNormalizer.FoldToken("kya"), TextNormalizer.Tokens("kya hai mera"));
        Assert.Empty(TextNormalizer.Tokens("  ,,, "));
        Assert.Empty(TextNormalizer.Tokens(null));
    }

    [Theory]
    // English
    [InlineData("what is my ip address", "net.ip.show")]
    [InlineData("show me the wifi networks around", "net.wifi.list")]
    [InlineData("which program is using the most cpu", "proc.top_cpu")]
    [InlineData("how much disk space is free", "disk.free")]
    [InlineData("restart the computer", "power.restart")]
    [InlineData("my computer is slow", "pb.slow_pc")]
    // Hinglish
    [InlineData("mera ip address dikhao", "net.ip.show")]
    [InlineData("internet nahi chal raha yaar", "pb.no_internet")]
    [InlineData("awaaz nahi aa rahi", "pb.no_sound")]
    [InlineData("battery kitni bachi hai", "power.battery.status")]
    [InlineData("computer band karo", "power.shutdown")]
    [InlineData("kitni ram hai", "hw.memory.info")]
    // Hindi
    [InlineData("मेरा आईपी एड्रेस दिखाओ", "net.ip.show")]
    [InlineData("इंटरनेट नहीं चल रहा", "pb.no_internet")]
    [InlineData("डिस्क में कितनी जगह खाली है", "disk.free")]
    [InlineData("कंप्यूटर धीमा चल रहा है", "pb.slow_pc")]
    public void Retrieval_ranks_the_right_entry_first_in_three_languages(string query, string expected)
    {
        var hits = Shipped.Find(query, "windows11", 5);
        Assert.NotEmpty(hits);
        Assert.Equal(expected, hits[0].Id);
    }

    [Fact]
    public void An_exact_intent_is_an_O1_alias_hit_in_each_language()
    {
        Assert.Equal("net.ip.show", Shipped.Index.ExactAlias("show my ip address"));
        Assert.Equal("net.ip.show", Shipped.Index.ExactAlias("मेरा आईपी एड्रेस दिखाओ"));
        Assert.Equal("net.ip.show", Shipped.Index.ExactAlias("Mera IP address dikhaao"));
        Assert.Null(Shipped.Index.ExactAlias("make me a sandwich"));
    }

    [Fact]
    public void Unavailable_entries_are_left_out_for_that_os_unless_asked()
    {
        Assert.DoesNotContain(Shipped.Find("ping a website", "ios", 5), h => h.Id == "net.ping");
        var all = Shipped.Find("ping a website", "ios", 5, includeUnavailable: true);
        Assert.Contains(all, h => h.Id == "net.ping" && !h.Available);
    }

    [Fact]
    public void Nonsense_finds_nothing()
    {
        Assert.Empty(Shipped.Find("qwxz plorf", "windows11"));
        Assert.Empty(Shipped.Find("", "windows11"));
    }

    [Fact]
    public void Retrieval_is_under_five_milliseconds_warm()
    {
        var queries = new[] { "internet nahi chal raha", "मेरा आईपी एड्रेस दिखाओ", "which program is using the most cpu", "disk full ho gayi", "computer band karo" };
        foreach (var q in queries) Shipped.Find(q, "windows11");   // warm up (JIT)
        var sw = Stopwatch.StartNew();
        const int n = 200;
        for (var i = 0; i < n; i++) Shipped.Find(queries[i % queries.Length], "windows11");
        var perQuery = sw.Elapsed.TotalMilliseconds / n;
        Assert.True(perQuery < 5, $"{perQuery:0.000} ms per query");
    }

    [Theory]
    [InlineData(10, 19045, "windows10", true)]
    [InlineData(10, 21999, "windows10", true)]
    [InlineData(10, 22000, "windows11", true)]
    [InlineData(10, 26300, "windows11", true)]
    [InlineData(6, 9600, "windows10", false)]
    public void Windows_10_and_11_are_told_apart_by_build(int major, int build, string os, bool canExecute)
    {
        var h = OsDetector.FromWindowsVersion(major, build);
        Assert.Equal(os, h.Os);
        Assert.Equal(canExecute, h.CanExecute);
    }

    [Theory]
    [InlineData("ID=ubuntu\nVERSION_ID=\"24.04\"", "ubuntu")]
    [InlineData("ID=\"centos\"\nVERSION_ID=\"9\"", "centos")]
    [InlineData("ID=rocky\nID_LIKE=\"rhel centos fedora\"", "centos")]
    [InlineData("ID=debian", "linux_generic")]
    [InlineData(null, "linux_generic")]
    public void Linux_is_read_from_os_release_and_is_reference_only(string? text, string os)
    {
        var h = OsDetector.FromOsRelease(text);
        Assert.Equal(os, h.Os);
        Assert.False(h.CanExecute);
    }

    [Fact]
    public void This_host_is_windows_11_and_can_execute()
    {
        var h = OsDetector.Current();
        Assert.True(OperatingSystem.IsWindows());
        Assert.Equal(Environment.OSVersion.Version.Build >= 22000 ? "windows11" : "windows10", h.Os);
        Assert.True(h.CanExecute);
    }

    [Theory]
    [InlineData("windows11", "windows10")]
    [InlineData("windows10", "windows11")]
    [InlineData("ubuntu", "linux_generic")]
    [InlineData("centos", "linux_generic")]
    [InlineData("ios", null)]
    public void Sibling_variants_for_a_degraded_command(string os, string? sibling) => Assert.Equal(sibling, OsHost.SiblingOf(os));
}
