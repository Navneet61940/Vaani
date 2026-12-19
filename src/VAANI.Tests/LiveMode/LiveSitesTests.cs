using VAANI.Wiring.LiveMode;
using Xunit;

namespace VAANI.Tests.LiveMode;

// Owner 2026-12-18: "Go to the browser. Open YouTube." looped on "click u8" for 45 s and then failed with "'YouTube' is not an installed app".
public sealed class LiveSitesTests
{
    [Theory]
    [InlineData("YouTube", "https://www.youtube.com")] [InlineData("youtube.", "https://www.youtube.com")] [InlineData("Gmail", "https://mail.google.com")]
    [InlineData("github.com", "https://github.com")] [InlineData("www.example.org/page", "https://www.example.org/page")] [InlineData("यूट्यूब", "https://www.youtube.com")]
    public void A_named_website_becomes_its_address(string said, string url) { Assert.True(LiveSites.TryUrl(said, out var u)); Assert.Equal(url, u); }

    [Theory]
    [InlineData("notepad")] [InlineData("calculator")] [InlineData("my report")] [InlineData("")] [InlineData("a b.com")]
    public void Programs_and_other_words_are_never_turned_into_an_address(string said) => Assert.False(LiveSites.TryUrl(said, out _));

    [Theory]
    [InlineData("Go to the browser. Open YouTube.", "YouTube")] [InlineData("go to youtube", "youtube")] [InlineData("Open YouTube", "YouTube")] [InlineData("visit github.com", "github.com")]
    public void The_quick_path_opens_a_website_without_the_model(string said, string app)
    {
        var p = LiveQuick.TryPlan(said, null); Assert.NotNull(p);
        Assert.Equal("open_app", p!.Steps[0].Do); Assert.Equal(app, p.Steps[0].App);
    }

    [Fact] public void Go_to_something_that_is_not_a_known_website_is_left_to_the_model() => Assert.Null(LiveQuick.TryPlan("go to sleep", null));
}
