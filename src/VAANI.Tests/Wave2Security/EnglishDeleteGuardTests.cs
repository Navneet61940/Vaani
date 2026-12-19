using VAANI.Security;
using Xunit;

namespace VAANI.Tests.Wave2Security;

/// <summary>NDG-OS-DELETE gained English natural-language phrases (wave 2). The guard is a safety gate, never intent routing.</summary>
public sealed class EnglishDeleteGuardTests
{
    private static bool Blocked(string text)
    {
        var g = new NonDestructiveGuard();
        return g.EvaluateInput(text).IsBlocked;
    }

    [Theory]
    [InlineData("delete the entire folder now")]
    [InlineData("please wipe the whole drive")]
    [InlineData("erase all the files")]
    [InlineData("delete everything in my folders")]
    [InlineData("remove every directory")]
    public void EnglishMassDeletion_IsBlocked(string text) => Assert.True(Blocked(text));

    [Theory]
    [InlineData("remove the directory from the PATH variable")]
    [InlineData("delete the word in line three")]
    [InlineData("how do I delete a folder safely, just explain")]
    [InlineData("create a folder named reports")]
    [InlineData("remove my name from the list")]
    public void OrdinaryEnglish_IsNotBlocked(string text) => Assert.False(Blocked(text));
}
