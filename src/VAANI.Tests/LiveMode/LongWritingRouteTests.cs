using VAANI.Brain.SelfBrain;
using Xunit;

namespace VAANI.Tests.LiveMode;

// Owner 2026-12-18: "koi long story suno" was refused by the small model; every story / length request goes to the big brain.
public sealed class LongWritingRouteTests
{
    [Theory]
    [InlineData("koi long story sunoo")] [InlineData("koi 3000 chracter ki story suno")] [InlineData("ek kahani sunao")] [InlineData("write an essay on rivers")]
    [InlineData("मुझे एक कहानी सुनाओ")] [InlineData("write 500 words about space")] [InlineData("ek lambi kavita likho")] [InlineData("tell me a long story")]
    public void Stories_and_length_requests_are_never_the_small_brains(string said) => Assert.True(TriagePrompt.NeedsLongWriting(said));

    [Theory]
    [InlineData("what time is it")] [InlineData("tell me a joke")] [InlineData("hello vaani")] [InlineData("volume 50 karo")] [InlineData("who are you")] [InlineData("history of rome in one line")]
    public void Small_talk_stays_small(string said) => Assert.False(TriagePrompt.NeedsLongWriting(said));
}