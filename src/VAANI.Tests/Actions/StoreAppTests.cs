using VAANI.Brain.Actions;
using VAANI.Native.Device;
using Xunit;
namespace VAANI.Tests.Actions;

public class StoreAppTests
{
    [Fact]
    public void A_packaged_app_line_becomes_a_Store_entry_started_through_the_shell()
    {
        var e = WindowsAppIndex.ParseStoreApp("Paint|Microsoft.Paint_8wekyb3d8bbwe!App");
        Assert.NotNull(e); Assert.Equal("Paint", e!.DisplayName); Assert.Equal(AppSource.Store, e.Source);
        var psi = WindowsShellLauncher.StartInfoFor(e)!;
        Assert.True(psi.UseShellExecute); Assert.Equal(@"shell:AppsFolder\Microsoft.Paint_8wekyb3d8bbwe!App", psi.FileName);
    }

    [Theory]
    [InlineData("Notepad++|{6D809377-6AF0-444B-8957-A3773F02200E}\\Notepad++\\notepad++.exe")]   // a classic exe: the Start menu scan has it
    [InlineData("Uninstall Thing|Pkg.Thing_abc!App")]
    [InlineData("")] [InlineData("no separator")] [InlineData("|X!App")] [InlineData("Name|")]
    public void Anything_that_is_not_a_packaged_app_is_ignored(string line) => Assert.Null(WindowsAppIndex.ParseStoreApp(line));
}
