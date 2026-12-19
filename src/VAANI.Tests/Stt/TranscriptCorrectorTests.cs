using VAANI.Brain.Reflex;
using Xunit;

namespace VAANI.Tests.Stt;

// Owner 2026-12-18: misheard command words are repaired by sound in English, Hindi (Devanagari) and Hinglish; real words never change.
public sealed class TranscriptCorrectorTests
{
    private static string Fix(string s) => TranscriptCorrector.Fix(s, out _);

    [Theory]
    [InlineData("वाणी, केल पमिलेटर ओबन करो,", "वाणी, कैलकुलेटर ओपन करो,")]
    [InlineData("वाणी, केलकुलेटर ओपन दो", "वाणी, कैलकुलेटर ओपन दो")]
    [InlineData("calculater open karo", "calculator open karo")]
    [InlineData("kalkuleter kholo", "calculator kholo")]
    [InlineData("nodpad kholo", "notepad kholo")]
    [InlineData("नोटपेड खोलो", "नोटपैड खोलो")]
    [InlineData("open the calcleter", "open the calculator")]
    [InlineData("ovan karo notepad", "open karo notepad")]
    public void A_misheard_command_word_is_repaired_in_its_own_script(string heard, string want) => Assert.Equal(want, Fix(heard));

    [Theory]
    [InlineData("calculate 2 plus 3")] [InlineData("what is the weather today")] [InlineData("आज मौसम कैसा है")] [InlineData("mujhe ek kahani sunao")]
    [InlineData("I opened the door")] [InlineData("stop live mode")] [InlineData("कैलकुलेटर ओपन करो")] [InlineData("open calculator")] [InlineData("steep hill")] [InlineData("kya haal hai")]
    [InlineData("the world is big")] [InlineData("explain chapter 3")] [InlineData("समझाओ चैप्टर तीन")]
    public void Real_words_and_already_correct_sentences_never_change(string heard) => Assert.Equal(heard, Fix(heard));

    [Fact]
    public void The_changes_are_reported()
    {
        TranscriptCorrector.Fix("केल पमिलेटर ओबन करो", out var ch);
        Assert.Equal(new[] { "कैलकुलेटर", "ओपन" }, ch.Select(c => c.To));
    }

    [Fact]
    public void An_installed_app_joins_the_vocabulary_and_a_misheard_name_is_repaired()
    {
        try
        {
            Assert.Equal("fotoshop kholo", Fix("fotoshop kholo"));            // not known yet
            TranscriptCorrector.SetInstalledApps(new[] { "Photoshop 2025", "Spotify", "VLC media player" });
            Assert.Equal("photoshop kholo", Fix("fotoshop kholo"));
            Assert.Equal("calculator kholo", Fix("kalkuleter kholo"));        // the base words still work
        }
        finally { TranscriptCorrector.SetInstalledApps(Array.Empty<string>()); }
    }

    [Theory]
    [InlineData("gmale kholo", "gmail kholo")]
    public void A_misheard_website_name_is_repaired_from_the_known_sites(string heard, string want)
    {
        try
        {
            TranscriptCorrector.SetInstalledApps(VAANI.Wiring.LiveMode.LiveSites.SiteNames());
            Assert.Equal(want, Fix(heard));
        }
        finally { TranscriptCorrector.SetInstalledApps(Array.Empty<string>()); }
    }
}
