using System;
using System.IO;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.Avatar.Shell;

public class AvatarSettingsViewModelTests
{
    private static async Task Settle() => await Task.Delay(60);

    private static (SettingsViewModel vm, AvatarMemoryPort port, FakeAvatarControl ctl) Make()
    {
        var port = new AvatarMemoryPort(); var ctl = new FakeAvatarControl();
        var vm = new SettingsViewModel(port, post: null, applyUiLanguage: _ => { });
        vm.Avatar.Attach(ctl);
        return (vm, port, ctl);
    }

    [Fact]
    public async Task Stored_options_load_into_the_view_and_are_applied_to_the_presence_without_writing_back()
    {
        var (vm, port, ctl) = Make();
        var f = Path.GetTempFileName(); var vrm = Path.ChangeExtension(f, ".vrm"); File.Move(f, vrm); File.WriteAllText(vrm, "x");
        try
        {
            port.Plain[SettingKeys.AvatarModelPath] = vrm; port.Plain[SettingKeys.AvatarLipSyncLatencyMs] = "-40";
            port.Plain[SettingKeys.AvatarHologramQuality] = "high"; port.Plain[SettingKeys.AvatarReduceMotion] = "on";
            var before = port.Plain.Count;
            await vm.LoadAsync();
            Assert.Equal(vrm, vm.Avatar.ModelPath); Assert.Equal(-40, vm.Avatar.LipSyncLatencyMs); Assert.Equal("-40", vm.Avatar.LatencyText);
            Assert.Equal(AvatarQuality.High, vm.Avatar.Quality); Assert.True(vm.Avatar.ReduceMotion);
            Assert.Equal(before, port.Plain.Count);                              // loading never writes
            Assert.Equal(new[] { vrm }, ctl.Paths);
            var o = Assert.Single(ctl.Options);
            Assert.Equal(new AvatarOptions(vrm, -40, AvatarQuality.High, true), o);
        }
        finally { File.Delete(vrm); }
    }

    [Fact]
    public async Task Latency_is_clamped_stored_and_applied_and_a_bad_entry_keeps_the_last_good_value()
    {
        var (vm, port, ctl) = Make();
        await vm.LoadAsync();
        vm.Avatar.LatencyText = "-30"; await Settle();
        Assert.Equal("-30", port.Plain[SettingKeys.AvatarLipSyncLatencyMs]); Assert.Equal(-30, ctl.Options[^1].LipSyncLatencyMs);
        vm.Avatar.LatencyText = "abc"; await Settle();
        Assert.Equal(-30, vm.Avatar.LipSyncLatencyMs); Assert.Contains("-125", vm.Avatar.LatencyStatus);
        vm.Avatar.LatencyText = "200"; await Settle();                       // out of range is refused, not clamped silently
        Assert.Equal(-30, vm.Avatar.LipSyncLatencyMs); Assert.NotEqual("", vm.Avatar.LatencyStatus);
        vm.Avatar.LipSyncLatencyMs = -9999; await Settle();                  // programmatic set clamps
        Assert.Equal(-125, vm.Avatar.LipSyncLatencyMs); Assert.Equal("-125", port.Plain[SettingKeys.AvatarLipSyncLatencyMs]);
    }

    [Fact]
    public async Task Quality_and_reduce_motion_are_stored_and_pushed_to_the_presence()
    {
        var (vm, port, ctl) = Make();
        await vm.LoadAsync();
        vm.Avatar.Quality = AvatarQuality.Low; vm.Avatar.ReduceMotion = true; await Settle();
        Assert.Equal("low", port.Plain[SettingKeys.AvatarHologramQuality]); Assert.Equal("on", port.Plain[SettingKeys.AvatarReduceMotion]);
        Assert.Equal(AvatarQuality.Low, ctl.Options[^1].Quality); Assert.True(ctl.Options[^1].ReduceMotion);
    }

    [Fact]
    public async Task Apply_refuses_a_bad_path_with_the_reason_and_stores_nothing()
    {
        var (vm, port, ctl) = Make();
        await vm.LoadAsync();
        vm.Avatar.ModelPath = Path.Combine(Path.GetTempPath(), "vaani-avd-nope.vrm");
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        await vm.Avatar.ApplyModelAsync();
        Assert.Contains("file not found", vm.Avatar.ModelStatus);
        Assert.False(port.Plain.ContainsKey(SettingKeys.AvatarModelPath)); Assert.Empty(ctl.Paths.FindAll(p => p.Length > 0));
    }

    [Fact]
    public async Task Browse_applies_the_chosen_file_and_clear_goes_back_to_discovery()
    {
        var (vm, port, ctl) = Make();
        var f = Path.ChangeExtension(Path.GetTempFileName(), ".vrm"); File.WriteAllText(f, "x");
        try
        {
            ctl.OnPath = p => p.Length == 0 ? AvatarModelInfo.ClayBust : FakeAvatarControl.Seed();
            await vm.LoadAsync();
            vm.Avatar.BrowseFile = () => f;
            vm.Avatar.BrowseCommand.Execute(null); await Settle();
            Assert.Equal(f, port.Plain[SettingKeys.AvatarModelPath]); Assert.Equal(f, ctl.Paths[^1]);
            Assert.True(vm.Avatar.IsVrmLoaded);
            using (UiText.OverrideForCurrentThread(UiLanguage.English))
            {
                Assert.Equal("Loaded: Seed-san", vm.Avatar.LoadedText);
                Assert.Equal("Licence: VRM Public License 1.0", vm.Avatar.LicenceText);
                Assert.Equal("Avatar: Seed-san (VRM) - VRM Public License 1.0", vm.Avatar.AboutLine);
            }
            Assert.NotEqual("", vm.Avatar.AttributionText);
            await vm.Avatar.ClearAsync();
            Assert.Equal("", port.Plain[SettingKeys.AvatarModelPath]); Assert.Equal("", ctl.Paths[^1]); Assert.Equal("", vm.Avatar.ModelPath);
            Assert.False(vm.Avatar.IsVrmLoaded); Assert.Equal("", vm.Avatar.AttributionText);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public async Task Cancelled_browse_changes_nothing()
    {
        var (vm, port, ctl) = Make();
        await vm.LoadAsync(); var n = ctl.Paths.Count;
        vm.Avatar.BrowseFile = () => null;
        vm.Avatar.BrowseCommand.Execute(null); await Settle();
        Assert.Equal(n, ctl.Paths.Count); Assert.False(port.Plain.ContainsKey(SettingKeys.AvatarModelPath));
    }

    [Fact]
    public async Task A_refused_write_is_shown_and_the_presence_is_not_told()
    {
        var (vm, port, ctl) = Make();
        await vm.LoadAsync(); var n = ctl.Paths.Count;
        var f = Path.ChangeExtension(Path.GetTempFileName(), ".vrm"); File.WriteAllText(f, "x");
        try
        {
            port.Refuse = "store is read only"; vm.Avatar.ModelPath = f;
            await vm.Avatar.ApplyModelAsync();
            Assert.Contains("store is read only", vm.Avatar.ModelStatus); Assert.Equal(n, ctl.Paths.Count);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public async Task A_typed_load_failure_from_the_presence_is_shown_and_the_clay_bust_label_stays_honest()
    {
        var (vm, _, ctl) = Make();
        await vm.LoadAsync();
        ctl.Current = AvatarModelInfo.ClayBust with { Failure = "VRM file is truncated" }; ctl.Raise();
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.Equal("This avatar file cannot be used: VRM file is truncated", vm.Avatar.FailureText);
        Assert.Contains("clay bust", vm.Avatar.AboutLine);
        Assert.Contains("model not used: VRM file is truncated", vm.Avatar.DiagnosticsLine);
    }

    [Fact]
    public void Without_a_presence_the_view_model_shows_the_clay_bust_and_does_not_crash()
    {
        var vm = new SettingsViewModel(new AvatarMemoryPort(), post: null, applyUiLanguage: _ => { });
        Assert.False(vm.Avatar.HasControl); Assert.False(vm.Avatar.IsVrmLoaded);
        vm.Avatar.Quality = AvatarQuality.High; vm.Avatar.ReduceMotion = true;
    }
}
