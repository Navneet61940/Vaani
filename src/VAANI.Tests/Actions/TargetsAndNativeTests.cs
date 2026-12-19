// Pure target resolution (app names, folders, websites) and the pure parts of the real Windows device layer (2026-12-14). The launcher is
// tested with a replaced start function: it never starts anything. ONE read-only measurement on this PC: clock, battery, volume (no change).
using System.Diagnostics;
using VAANI.Brain.Actions;
using VAANI.Native.Device;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Actions;

public class TargetsAndNativeTests(ITestOutputHelper output)
{
    private static readonly IReadOnlyList<AppEntry> Apps = FakeApps.Typical().List();

    [Theory]
    [InlineData("Notepad", AppMatchKind.Exact, "Notepad")]
    [InlineData("  NOTEPAD  ", AppMatchKind.Exact, "Notepad")]
    [InlineData("calc", AppMatchKind.Exact, "Calculator")]                 // the executable name (calc.exe)
    [InlineData("chrome", AppMatchKind.Strong, "Google Chrome")]
    [InlineData("visual studio", AppMatchKind.Strong, "Visual Studio Code")]
    [InlineData("teams", AppMatchKind.Strong, "Microsoft Teams")]
    [InlineData("crome", AppMatchKind.Weak, "Google Chrome")]
    [InlineData("notpad", AppMatchKind.Weak, "Notepad")]
    [InlineData("photoshop", AppMatchKind.None, null)]
    [InlineData("microsoft", AppMatchKind.None, null)]
    [InlineData("", AppMatchKind.None, null)]
    [InlineData("the app", AppMatchKind.None, null)]
    public void App_names_match_what_is_installed(string query, AppMatchKind kind, string? best)
    {
        var m = AppNameMatcher.Find(query, Apps);
        Assert.Equal(kind, m.Kind);
        Assert.Equal(best, m.Best?.DisplayName);
        Assert.Equal(kind is AppMatchKind.Exact or AppMatchKind.Strong, m.Sure);
    }

    [Fact]
    public void A_start_menu_shortcut_is_preferred_over_the_same_name_on_path()
    {
        var list = new[] { new AppEntry("code", @"C:\bin\code.exe", AppSource.PathExe), new AppEntry("Code", @"C:\Start\Code.lnk", AppSource.StartMenu) };
        Assert.Equal(AppSource.StartMenu, AppNameMatcher.Find("code", list).Best!.Source);
    }

    [Theory]
    [InlineData("Google Chrome.lnk", "google chrome")]
    [InlineData("Visual Studio Code (User)", "visual studio code user")]
    [InlineData("Café App", "cafe")]
    [InlineData("नोटपैड", "नोटपैड")]
    public void Fold_normalises_names(string raw, string folded) => Assert.Equal(folded, AppNameMatcher.Fold(raw));

    [Theory]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("", "abc", 3)]
    [InlineData("same", "same", 0)]
    public void Levenshtein_is_correct(string a, string b, int d) => Assert.Equal(d, AppNameMatcher.Levenshtein(a, b));

    [Theory]
    [InlineData("downloads", KnownFolderId.Downloads)]
    [InlineData("Downloads folder", KnownFolderId.Downloads)]
    [InlineData("डाउनलोड्स", KnownFolderId.Downloads)]
    [InlineData("my documents", KnownFolderId.Documents)]
    [InlineData("photos", KnownFolderId.Pictures)]
    [InlineData("वीडियो", KnownFolderId.Videos)]
    public void Spoken_known_folder_names_resolve(string name, KnownFolderId id) => Assert.Equal(id, FolderTargets.KnownByName(name));

    [Theory]
    [InlineData("projects")]
    [InlineData("1")]
    [InlineData("")]
    public void Other_names_are_not_known_folders(string name) => Assert.Null(FolderTargets.KnownByName(name));

    [Theory]
    [InlineData("downloads", FolderStatus.Ok, true)]
    [InlineData(@"C:\Users\asha", FolderStatus.Ok, true)]
    [InlineData(@"c:/users/asha/music", FolderStatus.Ok, true)]
    [InlineData(@"D:\Work\Vaani", FolderStatus.Ok, false)]
    [InlineData(@"C:\Users\asha\LinkOut", FolderStatus.Ok, false)]
    [InlineData(@"C:\", FolderStatus.Ok, false)]
    [InlineData("videos", FolderStatus.NotFound, false)]
    [InlineData(@"Z:\nope", FolderStatus.NotFound, false)]
    [InlineData(@"\\nas\backup", FolderStatus.Invalid, false)]
    [InlineData(@"\??\C:\x", FolderStatus.Invalid, false)]
    [InlineData(@"..\..\Windows", FolderStatus.Invalid, false)]
    [InlineData(@"C:\a:b", FolderStatus.Invalid, false)]
    [InlineData("", FolderStatus.Invalid, false)]
    public void Folder_targets_resolve_safely(string target, FolderStatus status, bool inside)
    {
        var f = FolderTargets.Resolve(target, new FakeFolders());
        Assert.Equal(status, f.Status);
        Assert.Equal(inside, f.InsideProfile);
    }

    [Fact]
    public void Without_a_file_system_nothing_resolves()
    {
        Assert.Equal(FolderStatus.NotFound, FolderTargets.Resolve("downloads", null).Status);
    }

    [Theory]
    [InlineData("youtube.com", WebStatus.Ok, true)]
    [InlineData("https://m.youtube.com/watch?v=x", WebStatus.Ok, true)]
    [InlineData("https://www.irctc.co.in/nget/train-search", WebStatus.Ok, true)]
    [InlineData("https://notyoutube.com", WebStatus.Ok, false)]               // a look-alike host is NOT the common site
    [InlineData("https://youtube.com.evil.example", WebStatus.Ok, false)]
    [InlineData("http://youtube.com", WebStatus.NotHttps, false)]
    [InlineData("ftp://files.example.com", WebStatus.NotHttps, false)]
    [InlineData("mailto:a@b.com", WebStatus.NotHttps, false)]
    [InlineData("https://127.0.0.1/", WebStatus.Invalid, false)]
    [InlineData("https://intranet/", WebStatus.Invalid, false)]
    [InlineData("you tube.com", WebStatus.Invalid, false)]
    public void Website_targets_follow_the_https_rule(string target, WebStatus status, bool common)
    {
        var w = WebTargets.Resolve(target);
        Assert.Equal(status, w.Status);
        Assert.Equal(common, w.CommonSite);
    }

    // ---- native, pure parts ----

    [Theory]
    [InlineData(1, 8, 70, true, 70, true, true)]
    [InlineData(0, 0, 45, true, 45, false, false)]
    [InlineData(1, 128, 255, false, null, true, null)]      // a desktop: no system battery
    [InlineData(255, 255, 255, true, null, null, null)]     // unknown everything
    public void Power_status_bytes_are_read_honestly(byte ac, byte flag, byte pct, bool hasBattery, int? percent, bool? plugged, bool? charging)
    {
        var p = WindowsPowerStatusReader.Interpret(ac, flag, pct);
        Assert.Equal(new PowerReading(hasBattery, percent, plugged, charging), p);
    }

    [Fact]
    public void The_shell_launcher_starts_shortcuts_and_exes_without_arguments_and_refuses_anything_else()
    {
        var lnk = WindowsShellLauncher.StartInfoFor(new AppEntry("Chrome", @"C:\Start\Chrome.lnk", AppSource.StartMenu))!;
        Assert.True(lnk.UseShellExecute);
        Assert.Equal("", lnk.Arguments);
        var exe = WindowsShellLauncher.StartInfoFor(new AppEntry("Notepad", @"C:\Windows\System32\notepad.exe", AppSource.PathExe))!;
        Assert.False(exe.UseShellExecute);
        Assert.Empty(exe.ArgumentList);
        Assert.True(WindowsShellLauncher.StartInfoFor(new AppEntry("Settings", "ms-settings:", AppSource.Builtin))!.UseShellExecute);
        Assert.Null(WindowsShellLauncher.StartInfoFor(new AppEntry("x", "https://evil.example/x.exe", AppSource.AppPaths)));
        Assert.Null(WindowsShellLauncher.StartInfoFor(new AppEntry("x", @"\\server\x.exe", AppSource.AppPaths)));
        Assert.Null(WindowsShellLauncher.StartInfoFor(new AppEntry("x", @"C:\x\run.bat", AppSource.AppPaths)));
        Assert.Null(WindowsShellLauncher.StartInfoFor(new AppEntry("x", "ms-settings:", AppSource.PathExe)));
    }

    [Fact]
    public void The_shell_launcher_opens_a_folder_as_one_argument_and_only_https_pages()
    {
        var seen = new List<ProcessStartInfo>();
        var launcher = new WindowsShellLauncher(psi => { seen.Add(psi); return true; });
        var dir = Path.GetTempPath();
        Assert.Equal(LaunchOutcome.Started, launcher.OpenFolder(dir));
        Assert.EndsWith("explorer.exe", seen[0].FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new[] { dir }, seen[0].ArgumentList);
        Assert.Equal(LaunchOutcome.NotFound, launcher.OpenFolder(@"Z:\definitely\not\here"));
        Assert.Equal(LaunchOutcome.Failed, launcher.OpenUrl(new Uri("http://youtube.com")));
        Assert.Equal(LaunchOutcome.Started, launcher.OpenUrl(new Uri("https://youtube.com")));
        Assert.Equal("https://youtube.com/", seen[^1].FileName);
        Assert.Equal(2, seen.Count);
        Assert.Equal(LaunchOutcome.NotFound, launcher.StartApp(new AppEntry("Gone", @"Z:\gone\gone.exe", AppSource.PathExe)));
        Assert.Equal(2, seen.Count);                                   // nothing started for a missing app
    }

    /// <summary>The ONE real read on this PC (read only: nothing is changed or opened). Values are printed for the report.</summary>
    [Fact]
    public void Real_read_only_measurement_on_this_pc_clock_battery_volume()
    {
        var sw = Stopwatch.StartNew();
        var now = TimeProvider.System.GetLocalNow();
        var tClock = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var power = new WindowsPowerStatusReader().Read();
        var tPower = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var volume = new CoreAudioSystemVolume().Read();
        var tVolume = sw.Elapsed.TotalMilliseconds;
        var facts = new SituationFacts(now, power, volume);
        output.WriteLine($"REAL READ clock={facts.Date} {facts.LocalTime} {facts.Weekday} {facts.UtcOffset} ({tClock:0.000} ms); battery={facts.Battery} raw={power} ({tPower:0.000} ms); volume={facts.VolumeText} ({tVolume:0.0} ms)");
        Assert.True(now.Year >= 2026);
        Assert.NotNull(power);                                         // GetSystemPowerStatus answers on every Windows PC
    }
}
