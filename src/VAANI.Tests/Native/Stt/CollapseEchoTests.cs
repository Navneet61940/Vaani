using VAANI.Native.Stt;
using Xunit;
namespace VAANI.Tests.Native.Stt;

public class CollapseEchoTests
{
    [Theory]
    [InlineData("Stop the live mode. Stop the live mode.", 2.0, "Stop the live mode.")]
    [InlineData("Open calculator. Open calculator.", 1.0, "Open calculator.")]
    [InlineData("calculator kholo calculator kholo", 1.0, "calculator kholo")]
    [InlineData("कैलकुलेटर खोलो कैलकुलेटर खोलो", 1.0, "कैलकुलेटर खोलो")]
    [InlineData("Open vendor. Open vendor.", 2.4, "Open vendor.")]   // the owner's real clip (2026-12-19 debugger): 0.6 s per word
    public void One_sentence_said_twice_faster_than_a_person_speaks_is_kept_once(string text, double sec, string want) => Assert.Equal(want, WhisperNetTranscriber.CollapseEcho(text, sec));

    [Theory]
    [InlineData("Open calculator. Open calculator.", 5.0)]            // a slow, deliberate repeat is the person's
    [InlineData("Play any song", 1.0)]
    [InlineData("Open the calculator now", 1.0)]
    [InlineData("Open calculator and then close calculator", 2.0)]
    public void Everything_else_stays_as_heard(string text, double sec) => Assert.Equal(text, WhisperNetTranscriber.CollapseEcho(text, sec));
}
