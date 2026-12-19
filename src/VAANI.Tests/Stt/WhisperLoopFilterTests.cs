using VAANI.Native.Stt;
using Xunit;

namespace VAANI.Tests.Stt;

// Owner 2026-12-18: nobody spoke, yet the chat showed "कर दो, कर दो, ..." and "वाणी, वाणी, ..." as the person's own message (Whisper loops on silence).
public sealed class WhisperLoopFilterTests
{
    [Theory]
    [InlineData("कर दो, कर दो, कर दो, कर दो, कर दो, कर दो, कर दो, कर दो, कर दो, कर दो")]
    [InlineData("वाणी, वाणी, वाणी, वाणी, वाणी, वाणी, वाणी, वाणी, वाणी")]
    [InlineData("thank you thank you thank you thank you thank you thank you")]
    public void A_repeated_word_or_phrase_is_a_hallucination(string text) => Assert.True(WhisperNetTranscriber.IsRepetitionLoop(text));

    [Theory]
    [InlineData("Calculator band kar do")]
    [InlineData("वाणी, नोटपैड खोलो")]
    [InlineData("haan haan theek hai")]
    [InlineData("pehle A dabao phir B dabao phir C dabao aur ho gaya")]
    [InlineData("कर दो")]
    public void Real_speech_is_kept(string text) => Assert.False(WhisperNetTranscriber.IsRepetitionLoop(text));
}
