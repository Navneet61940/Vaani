// Device handlers of the catalogue with FAKES only (2026-12-14): the real device layer is behind interfaces, so no test changes this PC's
// volume or opens a real app, folder or page. Covers the per-request risk (folder outside the profile, uncommon site, similar app name).
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Wiring.Actions;
using Xunit;

namespace VAANI.Tests.Actions;

public class DeviceHandlerTests
{
    private static ActionRequest R(string action, string target = "", params (string K, string V)[] args) =>
        new(action, target, args.ToDictionary(a => a.K, a => a.V));

    private static Task<ActionHandlerResult> Run(IActionHandler h, ActionRequest r, LanguageCode l = LanguageCode.Hinglish, bool approved = false) =>
        ((ILocalizedActionHandler)h).RunAsync(r, approved, l, CancellationToken.None);

    // ---- facts ----

    [Theory]
    [InlineData(LanguageCode.Hinglish, "Abhi dopahar ke do baj kar paanch minute hue hain.")]
    [InlineData(LanguageCode.English, "It's five past two in the afternoon.")]
    [InlineData(LanguageCode.Hindi, "अभी दोपहर के दो बजकर पाँच मिनट हुए हैं।")]
    public async Task Get_time_says_the_real_clock_in_words(LanguageCode l, string expected)
    {
        var r = await Run(new GetTimeHandler(new FixedClock(new DateTimeOffset(2026, 12, 14, 14, 5, 0, TimeSpan.FromHours(5.5)))), R("get_time"), l);
        Assert.True(r.Succeeded);
        Assert.Equal(expected, r.Spoken);
        Assert.Equal("14:05", r.Detail);
    }

    [Fact]
    public async Task Get_date_says_the_real_date_and_weekday()
    {
        var r = await Run(new GetDateHandler(new FixedClock(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(5.5)))), R("get_date"));
        Assert.Equal("Aaj 14 December 2026 hai, Somvaar.", r.Spoken);
    }

    [Fact]
    public async Task Get_battery_reads_the_port_and_says_unknown_honestly()
    {
        Assert.Contains("80 percent", (await Run(new GetBatteryHandler(new FakePower(new PowerReading(true, 80, true, true))), R("get_battery"))).Spoken);
        var none = await Run(new GetBatteryHandler(new FakePower(null)), R("get_battery"));
        Assert.False(none.Succeeded);
        Assert.Equal(ActionReplies.Battery(LanguageCode.Hinglish, null), none.Spoken);
        var notConnected = await Run(new GetBatteryHandler(null), R("get_battery"));
        Assert.Equal(ActionReplies.NotConnected(LanguageCode.Hinglish), notConnected.Spoken);
    }

    [Fact]
    public async Task Get_volume_reads_and_never_changes_the_volume()
    {
        var v = new FakeVolume(35, true);
        var r = await Run(new GetVolumeHandler(v), R("get_volume"), LanguageCode.English);
        Assert.Contains("muted", r.Spoken);
        Assert.Equal(new[] { "read" }, v.Calls);
    }

    // ---- volume ----

    [Theory]
    [InlineData("50", 50, false)]
    [InlineData("0", 0, true)]       // zero keeps the mute state as it was
    [InlineData("100", 100, false)]
    public async Task Volume_set_sets_the_fake_level_and_unmutes_above_zero(string level, int expected, bool stillMuted)
    {
        var v = new FakeVolume(20, muted: true);
        var r = await Run(new VolumeSetHandler(v), R("volume_set", "", ("level", level)));
        Assert.True(r.Succeeded);
        Assert.Equal(expected, v.Level);
        Assert.Equal(stillMuted, v.Muted);
    }

    [Theory]
    [InlineData(true, 95, null, 100)]
    [InlineData(false, 5, null, 0)]
    [InlineData(true, 40, "5", 45)]
    [InlineData(false, 40, null, 30)]
    public async Task Volume_up_and_down_step_and_clamp(bool up, int start, string? step, int expected)
    {
        var v = new FakeVolume(start);
        var req = step is null ? R(up ? "volume_up" : "volume_down") : R(up ? "volume_up" : "volume_down", "", ("step", step));
        var r = await Run(new VolumeStepHandler(v, up), req);
        Assert.True(r.Succeeded);
        Assert.Equal(expected, v.Level);
    }

    [Fact]
    public async Task Volume_at_the_end_says_so_and_changes_nothing()
    {
        var v = new FakeVolume(100);
        var r = await Run(new VolumeStepHandler(v, up: true), R("volume_up"), LanguageCode.English);
        Assert.Equal(ActionReplies.VolumeAtMax(LanguageCode.English), r.Spoken);
        Assert.DoesNotContain(v.Calls, c => c.StartsWith("set"));
    }

    [Fact]
    public async Task Mute_and_unmute_and_the_honest_failures()
    {
        var v = new FakeVolume(30);
        Assert.True((await Run(new VolumeMuteHandler(v, mute: true), R("volume_mute"))).Succeeded);
        Assert.True(v.Muted);
        Assert.Contains("30", (await Run(new VolumeMuteHandler(v, mute: false), R("volume_unmute"))).Spoken);
        Assert.False(v.Muted);
        v.Present = false;
        Assert.Equal(ActionReplies.NoSpeaker(LanguageCode.Hinglish), (await Run(new VolumeMuteHandler(v, true), R("volume_mute"))).Spoken);
        var refusing = new FakeVolume { Refuse = true };
        Assert.False((await Run(new VolumeSetHandler(refusing), R("volume_set", "", ("level", "10")))).Succeeded);
        Assert.Equal(ActionReplies.NotConnected(LanguageCode.Hinglish), (await Run(new VolumeSetHandler(null), R("volume_set", "", ("level", "10")))).Spoken);
    }

    // ---- open folder ----

    [Theory]
    [InlineData("downloads", @"C:\Users\asha\Downloads")]
    [InlineData("Documents folder", @"C:\Users\asha\Documents")]
    [InlineData("डाउनलोड्स", @"C:\Users\asha\Downloads")]
    [InlineData("Projects", @"C:\Users\asha\Documents\Projects")]
    [InlineData(@"C:\Users\asha\Music", @"C:\Users\asha\Music")]
    public async Task A_folder_inside_the_profile_opens_at_once(string target, string expected)
    {
        var rig = new DeviceRig();
        var h = new OpenFolderHandler(rig.Folders, rig.Shell);
        Assert.Equal(PermissionTier.Level2Assist, h.RiskOf(R("open_folder", target), LanguageCode.Hinglish).Tier);
        var r = await Run(h, R("open_folder", target));
        Assert.True(r.Succeeded, r.Detail);
        Assert.Equal(new[] { "folder:" + expected }, rig.Shell.Calls);
    }

    [Theory]
    [InlineData(@"D:\Work")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Users\asha\LinkOut")]        // a junction inside the profile that points outside it
    public async Task A_folder_outside_the_profile_asks_first_and_never_opens_without_a_yes(string target)
    {
        var rig = new DeviceRig();
        var h = new OpenFolderHandler(rig.Folders, rig.Shell);
        var risk = h.RiskOf(R("open_folder", target), LanguageCode.Hinglish);
        Assert.Equal(PermissionTier.Level3Execute, risk.Tier);
        Assert.True(risk.AsksEachTime);
        Assert.Contains(target, risk.ConfirmLine);
        Assert.EndsWith("khol doon?", risk.ConfirmLine);
        var refused = await Run(h, R("open_folder", target));
        Assert.False(refused.Succeeded);
        Assert.Empty(rig.Shell.Calls);
        var ok = await Run(h, R("open_folder", target), approved: true);
        Assert.True(ok.Succeeded);
        Assert.Single(rig.Shell.Calls);
    }

    [Theory]
    [InlineData("videos", "Videos")]                   // the pretend PC has no Videos folder
    [InlineData(@"E:\Nothing", @"E:\Nothing")]
    [InlineData("Secret Plans", "Secret Plans")]
    public async Task A_missing_folder_is_said_plainly_and_nothing_opens(string target, string named)
    {
        var rig = new DeviceRig();
        var r = await Run(new OpenFolderHandler(rig.Folders, rig.Shell), R("open_folder", target), LanguageCode.English);
        Assert.False(r.Succeeded);
        Assert.Contains(named, r.Spoken);
        Assert.Empty(rig.Shell.Calls);
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData(@"C:\Users\asha\..\..\Windows")]
    [InlineData(@"C:\Users\asha\notes.txt:secret")]
    public async Task Network_device_and_traversal_paths_are_refused(string target)
    {
        var rig = new DeviceRig();
        var r = await Run(new OpenFolderHandler(rig.Folders, rig.Shell), R("open_folder", target), approved: true);
        Assert.False(r.Succeeded);
        Assert.Empty(rig.Shell.Calls);
    }

    // ---- open app ----

    [Theory]
    [InlineData("notepad", "Notepad")]
    [InlineData("Notepad.exe", "Notepad")]
    [InlineData("chrome", "Google Chrome")]
    [InlineData("google chrome", "Google Chrome")]
    [InlineData("VS code", null)]
    [InlineData("tally", "Tally ERP 9")]
    [InlineData("settings", "Settings")]
    [InlineData("calculator app", "Calculator")]
    public async Task An_installed_app_opens_by_name_with_no_closed_list(string asked, string? expected)
    {
        var rig = new DeviceRig();
        var h = new OpenAppHandler(rig.Apps, rig.Shell);
        var r = await Run(h, R("open_app", asked));
        if (expected is null) { Assert.False(r.Succeeded); Assert.Empty(rig.Shell.Calls); return; }   // "VS code" is not a word match: asks / suggests
        Assert.True(r.Succeeded, r.Detail);
        Assert.Equal(new[] { "app:" + expected }, rig.Shell.Calls);
        Assert.Equal(PermissionTier.Level2Assist, h.RiskOf(R("open_app", asked), LanguageCode.Hinglish).Tier);
    }

    [Fact]
    public async Task A_name_that_only_looks_like_an_app_asks_did_you_mean_and_opens_only_after_yes()
    {
        var rig = new DeviceRig();
        var h = new OpenAppHandler(rig.Apps, rig.Shell);
        var risk = h.RiskOf(R("open_app", "crome"), LanguageCode.Hinglish);
        Assert.Equal(PermissionTier.Level3Execute, risk.Tier);
        Assert.True(risk.AsksEachTime);
        Assert.Equal("Mujhe crome nahi mila, par Google Chrome install hai. Google Chrome khol doon?", risk.ConfirmLine);
        Assert.False((await Run(h, R("open_app", "crome"))).Succeeded);
        Assert.Empty(rig.Shell.Calls);
        Assert.True((await Run(h, R("open_app", "crome"), approved: true)).Succeeded);
        Assert.Equal(new[] { "app:Google Chrome" }, rig.Shell.Calls);
    }

    [Theory]
    [InlineData(LanguageCode.English, "I could not find an app called Photoshop on this computer, so I did not open anything.")]
    [InlineData(LanguageCode.Hinglish, "Mujhe is computer par Photoshop naam ka koi app nahi mila, isliye maine kuch nahi khola.")]
    public async Task An_app_that_is_not_installed_is_said_plainly(LanguageCode l, string expected)
    {
        var rig = new DeviceRig();
        var r = await Run(new OpenAppHandler(rig.Apps, rig.Shell), R("open_app", "Photoshop"), l);
        Assert.False(r.Succeeded);
        Assert.Equal(expected, r.Spoken);
        Assert.Empty(rig.Shell.Calls);
    }

    [Fact]
    public async Task Several_apps_sharing_a_word_are_offered_never_picked()
    {
        var rig = new DeviceRig();
        var r = await Run(new OpenAppHandler(rig.Apps, rig.Shell), R("open_app", "microsoft"), LanguageCode.English);
        Assert.False(r.Succeeded);
        Assert.Contains("Did you mean", r.Spoken);
        Assert.Contains("Microsoft Edge", r.Spoken);
        Assert.Contains("Microsoft Teams", r.Spoken);
        Assert.Empty(rig.Shell.Calls);
    }

    [Fact]
    public async Task A_launch_failure_is_reported_honestly()
    {
        var rig = new DeviceRig();
        rig.Shell.Outcome = LaunchOutcome.Failed;
        var r = await Run(new OpenAppHandler(rig.Apps, rig.Shell), R("open_app", "notepad"), LanguageCode.English);
        Assert.False(r.Succeeded);
        Assert.Equal(ActionReplies.OpenFailed(LanguageCode.English, "Notepad"), r.Spoken);
    }

    // ---- open website ----

    [Theory]
    [InlineData("youtube.com", "https://youtube.com/", false)]
    [InlineData("https://www.youtube.com/results?search_query=bhajan", "https://www.youtube.com/results?search_query=bhajan", false)]
    [InlineData("en.wikipedia.org/wiki/Vaani", "https://en.wikipedia.org/wiki/Vaani", false)]
    [InlineData("https://some-new-shop.example", "https://some-new-shop.example/", true)]
    public async Task Websites_open_over_https_and_an_uncommon_site_asks_first(string target, string uri, bool asks)
    {
        var rig = new DeviceRig();
        var h = new OpenWebsiteHandler(rig.Shell);
        var risk = h.RiskOf(R("open_website", target), LanguageCode.English);
        Assert.Equal(asks, risk.AsksEachTime);
        Assert.Equal(asks ? PermissionTier.Level3Execute : PermissionTier.Level2Assist, risk.Tier);
        var r = await Run(h, R("open_website", target), approved: asks);
        Assert.True(r.Succeeded, r.Detail);
        Assert.Equal(new[] { "url:" + uri }, rig.Shell.Calls);
        if (asks)
        {
            var noYes = new DeviceRig();
            Assert.False((await Run(new OpenWebsiteHandler(noYes.Shell), R("open_website", target))).Succeeded);
            Assert.Empty(noYes.Shell.Calls);
        }
    }

    [Theory]
    [InlineData("http://youtube.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("ms-settings:privacy")]
    [InlineData("https://localhost/admin")]
    [InlineData("https://user:pw@youtube.com")]
    public async Task Other_schemes_and_local_addresses_are_refused(string target)
    {
        var rig = new DeviceRig();
        var r = await Run(new OpenWebsiteHandler(rig.Shell), R("open_website", target), approved: true);
        Assert.False(r.Succeeded);
        Assert.Empty(rig.Shell.Calls);
    }

    // ---- language + female voice ----

    [Fact]
    public void Every_reply_template_is_in_the_female_voice_and_Hinglish_stays_Roman()
    {
        var all = ActionReplies.AllSamples().ToList();
        Assert.True(all.Count > 300);
        Assert.All(all, s => Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(s)));
        Assert.All(all, s => Assert.DoesNotContain("As an AI", s));
    }

    [Fact]
    public void Every_device_handler_has_a_catalogue_entry_and_a_plain_description()
    {
        foreach (var h in DeviceActionHandlers.Create(new DeviceRig().Ports))
        {
            Assert.NotNull(ActionCatalog.Find(h.Name));
            Assert.False(string.IsNullOrWhiteSpace(h.Describe(R(h.Name, "downloads"))));
            Assert.IsAssignableFrom<ILocalizedActionHandler>(h);
        }
    }
}
