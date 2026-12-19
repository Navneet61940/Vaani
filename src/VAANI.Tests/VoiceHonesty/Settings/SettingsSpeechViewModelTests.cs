// VX-c: Settings > Speech tells the truth (model line, picker, microphone list, wake word, test speech). Fakes only.
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using Xunit;
using static VAANI.Tests.VoiceHonesty.Settings.SpeechKit;

namespace VAANI.Tests.VoiceHonesty.Settings;

public class SettingsSpeechModelLineTests
{
    [Theory]
    [InlineData(SttModelKind.NotConfigured, "setting 'stt.model.path' is empty (no Whisper ggml model is configured)", "settings.speech.model.missing", false)]
    [InlineData(SttModelKind.ModelMissing, "the model file 'D:\\m\\ggml.bin' does not exist", "settings.speech.model.missing", false)]
    [InlineData(SttModelKind.ModelInvalid, "the model file is only 10 bytes (a Whisper ggml model is at least 1048576 bytes): it is empty or cut off", "settings.speech.model.invalid", false)]
    [InlineData(SttModelKind.RuntimeMissing, "the native Whisper library (whisper.dll) was not found: the Whisper.net.Runtime package is not installed with this app", "settings.speech.model.runtime", false)]
    [InlineData(SttModelKind.NoTranscriber, "no speech-to-text engine is attached", "settings.speech.model.runtime", false)]
    public async Task Every_unusable_state_shows_its_exact_reason_in_all_three_languages(SttModelKind kind, string reason, string key, bool ready)
    {
        var port = new SpeechSettingsPort { Stt = Status(kind, reason, "D:\\m\\ggml.bin") };
        var vm = Vm(port); await vm.LoadAsync();
        foreach (var lang in new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish })
        {
            using var _ = UiText.OverrideForCurrentThread(lang);
            Assert.Equal(UiText.Format(key, reason), vm.SttModelStatusText);     // the reason is passed through unchanged
            Assert.Contains(reason, vm.SttModelStatusText);
        }
        Assert.Equal(ready, vm.SttModelIsReady);
    }

    [Theory, MemberData(nameof(SpeechKit.Languages), MemberType = typeof(SpeechKit))]
    public async Task Installed_shows_the_file_name_and_is_ready(UiLanguage lang)
    {
        var port = new SpeechSettingsPort { Stt = Status(SttModelKind.Installed, null, "D:\\models\\ggml-small.bin") };
        var vm = Vm(port); await vm.LoadAsync();
        using var _ = UiText.OverrideForCurrentThread(lang);
        Assert.Equal(UiText.Format("settings.speech.model.installed", "ggml-small.bin"), vm.SttModelStatusText);
        Assert.True(vm.SttModelIsReady);
    }

    [Fact]
    public async Task A_check_that_cannot_run_says_unknown_with_its_reason_and_is_never_ready()
    {
        var port = new SpeechSettingsPort { Stt = PortResult<SttModelStatus>.Unavailable("the runtime is not started") };
        var vm = Vm(port); await vm.LoadAsync();
        Assert.Contains("the runtime is not started", vm.SttModelStatusText);
        Assert.False(vm.SttModelIsReady);
    }

    [Theory, MemberData(nameof(SpeechKit.Languages), MemberType = typeof(SpeechKit))]
    public void The_recommended_model_is_text_only_with_the_exact_facts(UiLanguage lang)
    {
        using var _ = UiText.OverrideForCurrentThread(lang);
        var vm = Vm(new SpeechSettingsPort());
        var t = vm.SttRecommendedModelText;
        Assert.Contains("ggml-large-v3-turbo-q5_0.bin", t);
        Assert.Contains("574 MB", t);
        Assert.Contains("https://huggingface.co/ggerganov/whisper.cpp", t);
    }

    [Fact]
    public async Task The_status_line_follows_the_display_language()
    {
        var port = new SpeechSettingsPort { Stt = Status(SttModelKind.ModelMissing, "missing file", "x.bin") };
        var vm = Vm(port); await vm.LoadAsync();
        string en, hi;
        using (UiText.OverrideForCurrentThread(UiLanguage.English)) en = vm.SttModelStatusText;
        using (UiText.OverrideForCurrentThread(UiLanguage.Hindi)) hi = vm.SttModelStatusText;
        Assert.NotEqual(en, hi);
        Assert.Contains("missing file", hi);
    }
}

public class SettingsSpeechBrowseTests
{
    private static string TempBin() { var p = Path.Combine(Path.GetTempPath(), "vxc-" + Guid.NewGuid().ToString("N") + ".bin"); File.WriteAllBytes(p, new byte[16]); return p; }

    [Fact]
    public async Task Browse_fills_the_path_saves_it_rechecks_and_tells_the_shell()
    {
        var file = TempBin();
        try
        {
            var port = new SpeechSettingsPort { AfterRecheck = Status(SttModelKind.Installed, null, file) };
            var picker = new ScriptedPicker { Result = file };
            var vm = Vm(port, picker); await vm.LoadAsync();
            Assert.False(vm.SttModelIsReady);
            var shellHints = 0; vm.SpeechModelSaved += () => shellHints++;
            vm.BrowseSttModelCommand.Execute(null); await Settle();
            Assert.Equal(1, picker.Calls);
            Assert.Contains("*.bin", picker.LastFilter);
            Assert.Equal(file, vm.SttModelPath);
            Assert.Equal(file, port.Plain[SettingKeys.SttModelPath]);
            Assert.Equal(1, port.Rechecks);
            Assert.Equal(1, shellHints);
            Assert.True(vm.SttModelIsReady);
            Assert.Contains(Path.GetFileName(file), vm.SttModelStatusText);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task A_chosen_file_that_is_not_a_model_is_saved_but_shown_invalid_with_the_exact_reason()
    {
        var file = TempBin();
        try
        {
            const string why = "the model file is only 16 bytes (a Whisper ggml model is at least 1048576 bytes): it is empty or cut off";
            var port = new SpeechSettingsPort { AfterRecheck = Status(SttModelKind.ModelInvalid, why, file) };
            var vm = Vm(port, new ScriptedPicker { Result = file }); await vm.LoadAsync();
            vm.BrowseSttModelCommand.Execute(null); await Settle();
            Assert.False(vm.SttModelIsReady);
            Assert.Contains(why, vm.SttModelStatusText);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task A_cancelled_dialog_changes_nothing()
    {
        var port = new SpeechSettingsPort(); var picker = new ScriptedPicker { Result = null };
        var vm = Vm(port, picker); await vm.LoadAsync();
        var hints = 0; vm.SpeechModelSaved += () => hints++;
        vm.BrowseSttModelCommand.Execute(null); await Settle();
        Assert.Equal(1, picker.Calls);
        Assert.Empty(port.Log); Assert.Equal(0, hints); Assert.Equal("", vm.SttModelPath);
    }

    [Fact]
    public async Task A_dialog_that_throws_is_reported_not_swallowed()
    {
        var picker = new ScriptedPicker { Throw = new InvalidOperationException("no STA thread") };
        var vm = Vm(new SpeechSettingsPort(), picker); await vm.LoadAsync();
        vm.BrowseSttModelCommand.Execute(null); await Settle();
        Assert.Contains("no STA thread", vm.PathsStatus);
    }

    [Fact]
    public async Task A_typed_path_that_does_not_exist_is_refused_and_nothing_is_rechecked()
    {
        var port = new SpeechSettingsPort(); var vm = Vm(port); await vm.LoadAsync();
        vm.SttModelPath = Path.Combine(Path.GetTempPath(), "vxc-missing-" + Guid.NewGuid().ToString("N") + ".bin");
        await vm.SavePathsAsync();
        Assert.Contains(vm.SttModelPath, vm.PathsStatus);
        Assert.Equal(0, port.Rechecks); Assert.Empty(port.Plain);
    }

    [Fact]
    public async Task Clearing_the_path_rechecks_and_shows_not_configured()
    {
        var port = new SpeechSettingsPort { Stt = Status(SttModelKind.Installed, null, "x.bin"), AfterRecheck = Status(SttModelKind.NotConfigured, "setting 'stt.model.path' is empty (no Whisper ggml model is configured)") };
        var vm = Vm(port); await vm.LoadAsync();
        Assert.True(vm.SttModelIsReady);
        vm.SttModelPath = ""; await vm.SavePathsAsync();
        Assert.False(vm.SttModelIsReady);
        Assert.Contains("is empty", vm.SttModelStatusText);
    }

    [Fact]
    public async Task A_refused_save_is_shown_and_no_recheck_pretends_it_worked()
    {
        var file = TempBin();
        try
        {
            var port = new SpeechSettingsPort { SaveOverride = (_, _) => new PortResult(false, "the settings database is locked") };
            var vm = Vm(port, new ScriptedPicker { Result = file }); await vm.LoadAsync();
            vm.BrowseSttModelCommand.Execute(null); await Settle();
            Assert.Contains("the settings database is locked", vm.PathsStatus);
            Assert.Equal(0, port.Rechecks);
        }
        finally { File.Delete(file); }
    }
}

public class SettingsSpeechDeviceAndWakeTests
{
    [Fact]
    public async Task Default_microphone_is_first_then_the_systems_devices()
    {
        var port = new SpeechSettingsPort(); var vm = Vm(port); await vm.LoadAsync();
        Assert.Equal(new[] { UiText.Get("settings.speech.device.default"), "Realtek Mic", "USB Headset" }, vm.InputDevices);
        Assert.Equal(UiText.Get("settings.speech.device.default"), vm.SelectedInputDevice);
        Assert.Equal("", vm.InputDevicesNote);
    }

    [Fact]
    public async Task Choosing_a_device_saves_its_index_and_choosing_default_clears_it()
    {
        var port = new SpeechSettingsPort(); var vm = Vm(port); await vm.LoadAsync();
        vm.SelectedInputDevice = "USB Headset"; await Settle();
        Assert.Equal("1", port.Plain[SettingKeys.InputDevice]);
        vm.SelectedInputDevice = UiText.Get("settings.speech.device.default"); await Settle();
        Assert.Equal("", port.Plain[SettingKeys.InputDevice]);
    }

    [Fact]
    public async Task The_saved_device_is_selected_again_on_the_next_load()
    {
        var port = new SpeechSettingsPort(); port.Plain[SettingKeys.InputDevice] = "1";
        var vm = Vm(port); await vm.LoadAsync();
        Assert.Equal("USB Headset", vm.SelectedInputDevice);
        Assert.DoesNotContain(port.Log, l => l.StartsWith("set:" + SettingKeys.InputDevice));   // loading never writes
    }

    [Fact]
    public async Task A_saved_device_that_is_gone_is_shown_as_not_found_never_replaced_silently()
    {
        var port = new SpeechSettingsPort(); port.Plain[SettingKeys.InputDevice] = "7";
        var vm = Vm(port); await vm.LoadAsync();
        Assert.Equal(UiText.Format("settings.speech.device.notfound", 7), vm.SelectedInputDevice);
        Assert.Contains(vm.SelectedInputDevice, vm.InputDevices);
    }

    [Theory, MemberData(nameof(SpeechKit.Languages), MemberType = typeof(SpeechKit))]
    public async Task No_microphone_at_all_gives_an_honest_note(UiLanguage lang)
    {
        var port = new SpeechSettingsPort { Devices = PortResult<IReadOnlyList<InputDeviceInfo>>.Ok(Array.Empty<InputDeviceInfo>()) };
        var vm = Vm(port); await vm.LoadAsync();
        using var _ = UiText.OverrideForCurrentThread(lang);
        Assert.Single(vm.InputDevices);                                   // only "Default microphone"
        Assert.False(string.IsNullOrWhiteSpace(vm.InputDevicesNote));
    }

    [Fact]
    public async Task A_device_list_that_cannot_be_read_says_why()
    {
        var port = new SpeechSettingsPort { Devices = new PortResult<IReadOnlyList<InputDeviceInfo>>(false, "the microphone list could not be read (COMException): 0x88890004", null) };
        var vm = Vm(port); await vm.LoadAsync();
        Assert.Contains("0x88890004", vm.InputDevicesNote);
    }

    [Fact]
    public async Task Two_devices_with_the_same_name_stay_distinguishable()
    {
        var port = new SpeechSettingsPort { Devices = PortResult<IReadOnlyList<InputDeviceInfo>>.Ok(new[] { new InputDeviceInfo(0, "USB Mic"), new InputDeviceInfo(3, "USB Mic") }) };
        var vm = Vm(port); await vm.LoadAsync();
        Assert.Equal(3, vm.InputDevices.Distinct().Count());
        vm.SelectedInputDevice = vm.InputDevices[2]; await Settle();
        Assert.Equal("3", port.Plain[SettingKeys.InputDevice]);
    }

    [Fact]
    public async Task A_refused_device_save_is_shown()
    {
        var port = new SpeechSettingsPort { SaveOverride = (_, _) => new PortResult(false, "disk full") };
        var vm = Vm(port); await vm.LoadAsync();
        vm.SelectedInputDevice = "Realtek Mic"; await Settle();
        Assert.Contains("disk full", vm.SpeechSettingStatus);
    }

    [Fact]
    public async Task Wake_word_is_off_by_default_and_toggling_is_saved_as_on_off()
    {
        var port = new SpeechSettingsPort(); var vm = Vm(port); await vm.LoadAsync();
        Assert.False(vm.WakeWordRequired);
        vm.WakeWordRequired = true; await Settle();
        Assert.Equal("on", port.Plain[SettingKeys.WakeWordRequired]);
        vm.WakeWordRequired = false; await Settle();
        Assert.Equal("off", port.Plain[SettingKeys.WakeWordRequired]);
        var vm2 = Vm(port); await vm2.LoadAsync(); Assert.False(vm2.WakeWordRequired);
        port.Plain[SettingKeys.WakeWordRequired] = "on";
        var vm3 = Vm(port); await vm3.LoadAsync(); Assert.True(vm3.WakeWordRequired);
        Assert.Equal(2, port.Log.Count(l => l.StartsWith("set:" + SettingKeys.WakeWordRequired)));   // only the two toggles wrote: loading never writes
    }

    [Theory, MemberData(nameof(SpeechKit.Languages), MemberType = typeof(SpeechKit))]
    public void The_wake_help_states_the_default_clearly(UiLanguage lang)
    {
        using var _ = UiText.OverrideForCurrentThread(lang);
        var t = Vm(new SpeechSettingsPort()).WakeWordHelpText;
        Assert.Equal(UiText.Get("settings.speech.wake.help"), t);
        Assert.Contains(lang == UiLanguage.Hindi ? "वाणी" : "Vaani", t);
        if (lang == UiLanguage.English) { Assert.Contains("Off (default)", t); Assert.Contains("not in front or is in the tray", t); }
    }
}

public class SettingsSpeechTestButtonTests
{
    [Theory, MemberData(nameof(SpeechKit.Languages), MemberType = typeof(SpeechKit))]
    public async Task Heard_text_is_shown_as_is(UiLanguage lang)
    {
        using var _ = UiText.OverrideForCurrentThread(lang);
        var port = new SpeechSettingsPort { OnTest = (_, _, _) => Task.FromResult(Heard("notepad kholo please")) };
        var vm = Vm(port); await vm.LoadAsync();
        await vm.TestSpeechAsync();
        Assert.Equal(UiText.Format("settings.speech.test.heard", "notepad kholo please"), vm.TestSpeechResultText);
        Assert.False(vm.TestSpeechIsProblem); Assert.False(vm.TestSpeechIsRunning);
        Assert.Equal(TimeSpan.FromSeconds(3), Assert.Single(port.TestDurations));
    }

    [Fact]
    public async Task The_chosen_microphone_is_the_one_tested()
    {
        var port = new SpeechSettingsPort { OnTest = (_, _, _) => Task.FromResult(Heard("hello")) };
        var vm = Vm(port); await vm.LoadAsync();
        await vm.TestSpeechAsync();
        vm.SelectedInputDevice = "USB Headset"; await Settle();
        await vm.TestSpeechAsync();
        Assert.Equal(new int?[] { null, 1 }, port.TestDevices);
    }

    [Theory, MemberData(nameof(SpeechKit.Languages), MemberType = typeof(SpeechKit))]
    public async Task Low_confidence_is_shown_as_a_problem_and_never_as_a_plain_result(UiLanguage lang)
    {
        using var _ = UiText.OverrideForCurrentThread(lang);
        var port = new SpeechSettingsPort { OnTest = (_, _, _) => Task.FromResult(Heard("abhi kya time hua", 0.31, SpeechHeardKind.LowConfidence)) };
        var vm = Vm(port); await vm.LoadAsync();
        await vm.TestSpeechAsync();
        Assert.True(vm.TestSpeechIsProblem);
        Assert.Equal(UiText.Format("settings.speech.test.low", "abhi kya time hua", "0.31"), vm.TestSpeechResultText);
        Assert.NotEqual(UiText.Format("settings.speech.test.heard", "abhi kya time hua"), vm.TestSpeechResultText);
    }

    [Fact]
    public async Task No_words_is_a_problem()
    {
        var port = new SpeechSettingsPort { OnTest = (_, _, _) => Task.FromResult(Heard("", 0, SpeechHeardKind.NoSpeech)) };
        var vm = Vm(port); await vm.LoadAsync(); await vm.TestSpeechAsync();
        Assert.True(vm.TestSpeechIsProblem);
        Assert.Equal(UiText.Get("settings.speech.test.nospeech"), vm.TestSpeechResultText);
    }

    [Theory, MemberData(nameof(SpeechKit.Languages), MemberType = typeof(SpeechKit))]
    public async Task A_typed_failure_is_shown_with_its_exact_reason(UiLanguage lang)
    {
        using var _ = UiText.OverrideForCurrentThread(lang);
        const string why = "setting 'stt.model.path' is empty (no Whisper ggml model is configured)";
        var port = new SpeechSettingsPort { OnTest = (_, _, _) => Task.FromResult(Fail(why)) };
        var vm = Vm(port); await vm.LoadAsync(); await vm.TestSpeechAsync();
        Assert.True(vm.TestSpeechIsProblem);
        Assert.Equal(UiText.Format("settings.speech.test.fail", why), vm.TestSpeechResultText);
    }

    [Fact]
    public async Task A_port_that_throws_is_reported_not_swallowed()
    {
        var port = new SpeechSettingsPort { OnTest = (_, _, _) => throw new InvalidOperationException("device lost") };
        var vm = Vm(port); await vm.LoadAsync(); await vm.TestSpeechAsync();
        Assert.True(vm.TestSpeechIsProblem);
        Assert.Contains("device lost", vm.TestSpeechResultText);
        Assert.False(vm.TestSpeechIsRunning);
    }

    [Fact]
    public async Task While_it_runs_the_button_is_off_and_the_busy_flag_is_on()
    {
        var gate = new TaskCompletionSource<PortResult<SpeechTestOutcome>>();
        var port = new SpeechSettingsPort { OnTest = (_, _, _) => gate.Task };
        var vm = Vm(port); await vm.LoadAsync();
        var run = vm.TestSpeechAsync();
        Assert.True(vm.TestSpeechIsRunning);
        Assert.False(vm.TestSpeechCommand.CanExecute(null));
        Assert.Equal(UiText.Get("settings.speech.test.recording"), vm.TestSpeechResultText);
        await vm.TestSpeechAsync();                                          // a second click while running does nothing
        Assert.Single(port.TestDevices);
        gate.SetResult(Heard("done")); await run;
        Assert.False(vm.TestSpeechIsRunning); Assert.True(vm.TestSpeechCommand.CanExecute(null));
    }

    [Fact]
    public async Task Closing_Settings_during_a_test_cancels_it()
    {
        CancellationToken seen = default;
        var port = new SpeechSettingsPort { OnTest = (_, _, ct) => { seen = ct; return Task.Delay(Timeout.Infinite, ct).ContinueWith<PortResult<SpeechTestOutcome>>(_ => throw new OperationCanceledException(ct)); } };
        var vm = Vm(port); await vm.LoadAsync();
        var run = vm.TestSpeechAsync();
        vm.Dispose();
        await run;
        Assert.True(seen.IsCancellationRequested);
        Assert.False(vm.TestSpeechIsRunning);
    }
}
