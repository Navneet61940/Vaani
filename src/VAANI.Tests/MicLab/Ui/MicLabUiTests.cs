using VAANI.MicLab.Core;
using VAANI.MicLab.Ui;
using Xunit;

namespace VAANI.Tests.MicLab.Ui;

public class MicLabCommandLineTests
{
    [Fact]
    public void SelfTest_with_defaults()
    {
        var c = MicLabCommandLine.Parse(new[] { "--selftest", "out.png" });
        Assert.True(c.Ok); Assert.True(c.IsSelfTest);
        Assert.Equal("out.png", c.SelfTestPath);
        Assert.Equal((1440, 900), (c.Width, c.Height));
        Assert.Equal("history", c.Tab);
    }

    [Fact]
    public void SelfTest_size_and_tab()
    {
        var c = MicLabCommandLine.Parse(new[] { "--selftest", "a.png", "--size", "1100x700", "--tab", "Compare" });
        Assert.True(c.Ok);
        Assert.Equal((1100, 700), (c.Width, c.Height));
        Assert.Equal("compare", c.Tab);
        var d = MicLabCommandLine.Parse(new[] { "--tab=diagnostics", "--selftest=b.png", "--size=1920X1080" });
        Assert.True(d.Ok); Assert.Equal("diagnostics", d.Tab); Assert.Equal(1920, d.Width);
    }

    [Theory]
    [InlineData("--selftest")]
    [InlineData("--selftest", "--size", "1440x900")]
    [InlineData("--selftest", "a.png", "--size")]
    [InlineData("--selftest", "a.png", "--size", "big")]
    [InlineData("--selftest", "a.png", "--size", "100x100")]
    [InlineData("--selftest", "a.png", "--size", "1440x-5")]
    [InlineData("--selftest", "a.png", "--tab", "nope")]
    [InlineData("--selftest", "a.png", "--tab")]
    [InlineData("--selftest", "a.png", "--state", "asleep")]
    [InlineData("--selftest", "a.png", "--bogus")]
    [InlineData("--tab", "history")]
    [InlineData("--size", "1440x900")]
    public void Bad_arguments_are_errors_with_a_reason(params string[] args)
    {
        var c = MicLabCommandLine.Parse(args);
        Assert.False(c.Ok);
        Assert.False(string.IsNullOrWhiteSpace(c.Error));
        Assert.False(c.IsSelfTest);
    }

    [Fact]
    public void No_arguments_is_a_normal_start()
    {
        var c = MicLabCommandLine.Parse(Array.Empty<string>());
        Assert.True(c.Ok); Assert.False(c.IsSelfTest);
    }

    [Fact]
    public void Selftest_with_bad_arguments_returns_exit_code_2()
    {
        var r = MicLabSelfTest.Run(MicLabCommandLine.Parse(new[] { "--selftest", "a.png", "--size", "10x10" }));
        Assert.Equal(2, r.ExitCode);
    }
}

public class MainViewModelTests
{
    private static async Task<(MainViewModel Vm, FakeController Ctl, FakeAudio Audio)> Ready(bool withModel = true, bool withDevices = true)
    {
        var t = UiTestData.Create(withModel, withDevices);
        await t.Vm.InitializeAsync();
        return t;
    }

    [Fact]
    public async Task Devices_are_listed_and_the_RDP_banner_follows_the_selection()
    {
        var (vm, _, audio) = await Ready();
        Assert.Equal(2, vm.Devices.Count);
        Assert.Equal(UiTestData.Mic.Name, vm.SelectedDevice!.Device.Name);   // physical preferred
        Assert.False(vm.HasDeviceBanner);
        Assert.Equal("physical mic", vm.DeviceKindText);
        Assert.Contains(0, audio.Opened);                                      // monitor opened on the selected device

        vm.SelectedDevice = vm.Devices.Single(d => d.Device.Kind == DeviceKind.RdpRemoteAudio);
        Assert.True(vm.HasDeviceBanner);
        Assert.Equal("RDP audio warning", vm.DeviceBannerEn);
        Assert.Equal("RDP चेतावनी", vm.DeviceBannerHi);
        Assert.Equal(ChipTone.Warn, vm.DeviceTone);
    }

    [Fact]
    public async Task No_device_found_is_reported_verbatim_not_hidden()
    {
        var (vm, _, _) = await Ready(withDevices: false);
        Assert.Empty(vm.Devices);
        Assert.Contains(vm.Errors, e => e.Contains("No capture device found"));
        Assert.False(vm.RecordEnabled);
        Assert.Equal("No microphone selected", vm.RecordBlockedReason);
    }

    [Fact]
    public async Task A_monitor_that_does_not_open_shows_the_typed_failure()
    {
        var t = UiTestData.Create();
        t.Audio.NextOpen = new LabAudioStart(false, LabAudioFailure.DeviceBusy, "in use by another app", null);
        await t.Vm.InitializeAsync();
        await Task.Delay(100);
        Assert.Contains(t.Vm.Errors, e => e.Contains("DeviceBusy") && e.Contains("in use by another app"));
    }

    [Theory]
    [InlineData(LabLanguage.Auto, 0)]
    [InlineData(LabLanguage.Hindi, 1)]
    [InlineData(LabLanguage.English, 2)]
    [InlineData(LabLanguage.Hinglish, 3)]
    public async Task Language_mode_maps_to_TranscribeSettings(LabLanguage lang, int index)
    {
        var (vm, ctl, _) = await Ready();
        vm.SelectedLanguage = vm.LanguageOptions[index];
        Assert.Equal(lang, ctl.Settings.Language);
        Assert.Equal(lang, vm.BuildSettings().Language);
        Assert.Equal(UiTestData.Model, ctl.Settings.ModelPath);
    }

    [Fact]
    public void Language_options_describe_hinglish_as_hindi_words_in_roman_letters()
    {
        var (vm, _, _) = UiTestData.Create();
        Assert.Contains("Hindi words, Roman letters", vm.LanguageOptions.Single(o => o.Value == LabLanguage.Hinglish).Label);
        Assert.Equal(4, vm.LanguageOptions.Count);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(8, 8)]
    [InlineData(14, 14)]
    [InlineData(15, 14)]
    [InlineData(500, 14)]
    public async Task Threads_are_clamped_to_2_14(int input, int expected)
    {
        var (vm, ctl, _) = await Ready();
        vm.Threads = input;
        Assert.Equal(expected, vm.Threads);
        Assert.Equal(expected, ctl.Settings.Threads);
        Assert.Equal(expected + " threads", vm.ThreadsText);
    }

    [Fact]
    public void Default_threads_come_from_the_whisper_default_within_range()
    {
        var (vm, _, _) = UiTestData.Create();
        Assert.InRange(vm.Threads, TranscribeSettings.MinThreads, TranscribeSettings.MaxThreads);
    }

    [Theory]
    [InlineData(0, 300)]
    [InlineData(299, 300)]
    [InlineData(300, 300)]
    [InlineData(700, 700)]
    [InlineData(2000, 2000)]
    [InlineData(2001, 2000)]
    [InlineData(99999, 2000)]
    public async Task Silence_is_clamped_to_300_2000_and_reaches_the_recorder_options(int input, int expected)
    {
        var (vm, ctl, _) = await Ready();
        vm.SilenceMs = input;
        Assert.Equal(expected, vm.SilenceMs);
        Assert.Equal(expected, ctl.Recorder.EffectiveEndpoint.SilenceMs);
    }

    [Fact]
    public async Task Recorder_options_follow_mode_autostop_threshold_and_max_length()
    {
        var (vm, ctl, _) = await Ready();
        vm.HoldMode = true; vm.AutoStop = false; vm.Threshold = 0.05; vm.MaxSeconds = 12; vm.Streaming = true;
        Assert.Equal(RecordMode.HoldToTalk, ctl.Recorder.Mode);
        Assert.False(ctl.Recorder.AutoStop);
        Assert.Equal(0.05, ctl.Recorder.EffectiveEndpoint.Threshold, 3);
        Assert.Equal(12000, ctl.Recorder.EffectiveEndpoint.MaxTakeMs);
        Assert.True(ctl.StreamingEnabled);
        vm.HoldMode = false;
        Assert.Equal(RecordMode.Toggle, ctl.Recorder.Mode);
    }

    [Fact]
    public async Task Streaming_is_off_by_default()
    {
        var (vm, ctl, _) = await Ready();
        Assert.False(vm.Streaming); Assert.False(ctl.StreamingEnabled);
    }

    [Fact]
    public async Task Temperature_and_beam_only_when_chosen()
    {
        var (vm, ctl, _) = await Ready();
        Assert.Null(ctl.Settings.Temperature); Assert.Null(ctl.Settings.BeamSize);
        vm.UseTemperature = true; vm.Temperature = 0.4; vm.BeamSize = 5;
        Assert.Equal(0.4f, ctl.Settings.Temperature!.Value, 2);
        Assert.Equal(5, ctl.Settings.BeamSize);
        vm.UseTemperature = false; vm.BeamSize = 0;
        Assert.Null(ctl.Settings.Temperature); Assert.Null(ctl.Settings.BeamSize);
    }

    [Fact]
    public async Task State_drives_the_record_button_labels_and_enabled_flag()
    {
        var (vm, ctl, _) = await Ready();
        Assert.Equal("Record", vm.RecordLabelEn); Assert.Equal("रिकॉर्ड करें", vm.RecordLabelHi);
        Assert.True(vm.RecordEnabled); Assert.Equal("idle", vm.StateText);

        ctl.Move(LabState.Recording);
        Assert.Equal("Stop", vm.RecordLabelEn); Assert.Equal("रोकें", vm.RecordLabelHi);
        Assert.True(vm.IsRecording); Assert.True(vm.RecordEnabled);          // can stop
        Assert.False(vm.CanEditInput); Assert.Equal(ChipTone.Pulse, vm.StateTone);

        ctl.Move(LabState.Transcribing);
        Assert.False(vm.RecordEnabled); Assert.True(vm.IsTranscribing);
        Assert.Contains("Esc", vm.RecordBlockedReason);

        ctl.Move(LabState.Error, "boom verbatim");
        Assert.Equal("error", vm.StateText); Assert.Equal(ChipTone.Bad, vm.StateTone);
        Assert.Equal("boom verbatim", vm.ErrorText);                         // verbatim in the result card
        Assert.True(vm.RecordEnabled);                                       // next Record clears the error

        ctl.Move(LabState.Idle);
        Assert.True(vm.RecordEnabled);
    }

    [Fact]
    public async Task Record_is_blocked_with_a_reason_when_no_model_is_chosen()
    {
        var (vm, ctl, _) = await Ready(withModel: false);
        Assert.False(vm.RecordEnabled);
        Assert.Contains("model", vm.RecordBlockedReason!, StringComparison.OrdinalIgnoreCase);
        vm.RecordCommand.Execute(null);
        Assert.Empty(ctl.Started);                       // disabled command: nothing starts, the reason is on screen
    }

    [Fact]
    public async Task Record_command_starts_on_the_selected_device_and_stops_on_second_press()
    {
        var (vm, ctl, _) = await Ready();
        vm.RecordCommand.Execute(null);
        Assert.Equal(new[] { 0 }, ctl.Started);
        Assert.True(vm.IsRecording);
        vm.RecordCommand.Execute(null);
        Assert.Equal(1, ctl.Stops);
    }

    [Fact]
    public async Task A_refused_start_shows_the_controller_error_verbatim()
    {
        var (vm, ctl, _) = await Ready();
        ctl.StartResult = false; ctl.LastError = "Device busy: another app holds the microphone";
        vm.RecordCommand.Execute(null);
        Assert.Equal("Device busy: another app holds the microphone", vm.ErrorText);
    }

    [Fact]
    public async Task Hold_to_talk_starts_on_press_and_stops_on_release_only_in_hold_mode()
    {
        var (vm, ctl, _) = await Ready();
        vm.HoldPress();                                  // toggle mode: ignored
        Assert.Empty(ctl.Started);
        vm.HoldMode = true;
        vm.HoldPress();
        Assert.Single(ctl.Started); Assert.True(vm.IsRecording);
        vm.HoldRelease();
        Assert.Equal(1, ctl.Stops);
    }

    [Fact]
    public async Task Escape_while_recording_calls_CancelRecording_and_ends_idle()
    {
        var (vm, ctl, _) = await Ready();
        vm.RecordCommand.Execute(null);
        vm.CancelCommand.Execute(null);
        Assert.Equal(1, ctl.CancelRecordings);
        Assert.Equal(0, ctl.Stops);
        Assert.Equal(LabState.Idle, vm.State);
        Assert.Empty(vm.History);
    }

    [Fact]
    public async Task Streaming_summary_is_shown_with_all_fields_and_cleared_on_next_recording()
    {
        var (vm, ctl, _) = await Ready();
        ctl.RaiseSummary(new StreamingSummary(4, 900, 2000, 1200, 800, "last partial reused"), UiTestData.MakeTake());
        Assert.True(vm.HasStreamingSummary);
        foreach (var part in new[] { "4 partials", "900 ms", "2.0 s".Replace("2.0 s", "2000 ms"), "1200 ms", "800 ms", "last partial reused" })
            Assert.Contains(part, vm.StreamingSummaryText);
        vm.RecordCommand.Execute(null);
        Assert.False(vm.HasStreamingSummary);
    }

    [Fact]
    public async Task Escape_while_transcribing_cancels_the_transcription()
    {
        var (vm, ctl, _) = await Ready();
        ctl.Move(LabState.Transcribing);
        vm.CancelCommand.Execute(null);
        Assert.Equal(1, ctl.CancelTranscriptions);
    }

    [Fact]
    public async Task Level_events_update_meter_lamp_and_warnings()
    {
        var (vm, _, audio) = await Ready();
        audio.RaiseLevel(new SignalStatus(new LevelReading(-12, -30, false, false), false, false, 0, true));
        Assert.Equal(-12, vm.PeakDbfs); Assert.Equal(-30, vm.RmsDbfs);
        Assert.Equal(0.8, vm.PeakNorm, 3); Assert.Equal(0.5, vm.RmsNorm, 3);
        Assert.True(vm.SpeechDetected); Assert.False(vm.NoSignal); Assert.False(vm.Clipping);
        Assert.Equal("-12.0 dBFS", vm.PeakText);

        audio.RaiseLevel(new SignalStatus(new LevelReading(-96, -96, false, true), true, false, 3.2, false));
        Assert.True(vm.NoSignal); Assert.Equal(0, vm.PeakNorm); Assert.Equal("-inf dBFS", vm.PeakText);

        audio.RaiseLevel(new SignalStatus(new LevelReading(0, -6, true, false), false, true, 0, false));
        Assert.True(vm.Clipping); Assert.Equal(1, vm.PeakNorm);
    }

    [Fact]
    public void Norm_covers_the_minus60_to_0_scale()
    {
        Assert.Equal(0, MainViewModel.Norm(-90)); Assert.Equal(0, MainViewModel.Norm(-60));
        Assert.Equal(0.5, MainViewModel.Norm(-30), 6); Assert.Equal(1, MainViewModel.Norm(0)); Assert.Equal(1, MainViewModel.Norm(5));
    }

    [Fact]
    public async Task A_result_is_shown_exactly_and_kept_in_history_newest_first()
    {
        var (vm, ctl, _) = await Ready();
        var t1 = UiTestData.MakeTake("a"); var t2 = UiTestData.MakeTake("b");
        ctl.RaiseResult(UiTestData.Ok("हाँ, मैं वाणी हूँ।"), t1);
        Assert.Equal("हाँ, मैं वाणी हूँ।", vm.ResultText);
        Assert.True(vm.HasResult); Assert.Equal("hi", vm.ResultLanguage);
        Assert.Equal(4, vm.TimingSegments.Count);
        ctl.RaiseResult(UiTestData.Ok("Haan main Vaani hoon"), t2);
        Assert.Equal(2, vm.History.Count);
        Assert.Equal("Haan main Vaani hoon", vm.History[0].Text);
        Assert.Equal(2, vm.History[0].Number);
        Assert.Same(vm.History[0], vm.SelectedHistory);
    }

    [Fact]
    public async Task A_failed_transcription_shows_the_error_text_verbatim()
    {
        var (vm, ctl, _) = await Ready();
        ctl.RaiseResult(UiTestData.Fail("whisper.dll not found at C:\\x\\whisper.dll"), UiTestData.MakeTake());
        Assert.True(vm.HasError);
        Assert.Equal("whisper.dll not found at C:\\x\\whisper.dll", vm.ErrorText);
        Assert.Contains(vm.Errors, e => e.Contains("whisper.dll not found at C:\\x\\whisper.dll"));
        Assert.True(vm.History[0].IsError);
    }

    [Fact]
    public async Task Audio_faults_and_partials_are_surfaced()
    {
        var (vm, ctl, audio) = await Ready();
        audio.RaiseFault("device lost: USB mic unplugged");
        Assert.Contains(vm.Errors, e => e.Contains("device lost: USB mic unplugged"));
        ctl.RaisePartial(new PartialResult(2, "हाँ मैं", 3.0, 850));
        Assert.True(vm.HasPartial); Assert.Equal("हाँ मैं", vm.PartialText);
        Assert.Contains("850 ms", vm.PartialLatencyText);
    }

    [Fact]
    public async Task Retranscribe_uses_the_current_settings_and_adds_the_new_result()
    {
        var (vm, ctl, _) = await Ready();
        var take = UiTestData.MakeTake("rt");
        ctl.RaiseResult(UiTestData.Ok("first"), take);
        TranscribeSettings? seen = null;
        ctl.OnRetranscribe = (t, s) => { seen = s; return UiTestData.Ok("second", s); };
        vm.SelectedLanguage = vm.LanguageOptions[3]; vm.Threads = 6;
        vm.RetranscribeCommand.Execute(null);
        await Task.Delay(100);
        Assert.NotNull(seen);
        Assert.Equal(LabLanguage.Hinglish, seen!.Language); Assert.Equal(6, seen.Threads);
        Assert.Equal(2, vm.History.Count);
        Assert.Equal("second", vm.ResultText);
    }

    [Fact]
    public async Task Add_to_compare_selects_the_take()
    {
        var (vm, ctl, _) = await Ready();
        ctl.RaiseResult(UiTestData.Ok("x"), UiTestData.MakeTake());
        vm.AddToCompareCommand.Execute(null);
        Assert.Single(vm.CompareTakes);
        Assert.Same(vm.History[0], vm.SelectedCompareTake);
    }

    [Fact]
    public async Task Accuracy_sentences_come_from_the_reference_set_and_can_be_stepped()
    {
        var (vm, _, _) = await Ready();
        Assert.Equal(2, vm.Sentences.Count);
        Assert.Equal("hi-001", vm.CurrentSentence!.Id);
        Assert.Equal("नमस्ते कैसे हैं आप", vm.ReferenceText);
        vm.NextSentenceCommand.Execute(null);
        Assert.Equal("en-001", vm.CurrentSentence!.Id); Assert.Equal("Open the calendar", vm.ReferenceText);
        vm.NextSentenceCommand.Execute(null);
        Assert.Equal("hi-001", vm.CurrentSentence!.Id);                      // wraps
        vm.PrevSentenceCommand.Execute(null);
        Assert.Equal("en-001", vm.CurrentSentence!.Id);
        Assert.Contains("SYNTHETIC", MainViewModel.SyntheticLabel); Assert.Contains("not a human", MainViewModel.SyntheticLabel);
    }

    [Fact]
    public void The_sample_view_model_has_no_engine_and_says_so()
    {
        var vm = SampleData.Create();
        Assert.True(vm.IsSample); Assert.False(vm.HasEngine);
        Assert.True(vm.HasDeviceBanner);                                     // RDP banner sample
        Assert.NotEmpty(vm.CompareRows);
        Assert.Contains("not a measurement", SampleData.Banner);
        Assert.Contains(vm.ResultText, c => c >= '\u0900' && c <= '\u097F'); // Devanagari result
        vm.RecordCommand.Execute(null);
        Assert.Contains(vm.Errors, e => e.Contains("SAMPLE view"));
        foreach (var s in new[] { "recording", "transcribing", "error" }) Assert.NotNull(SampleData.Create(s));
    }
}

public class MicLabSelfTestRenderTests
{
    private static (int W, int H) PngSize(string path)
    {
        var b = File.ReadAllBytes(path);
        Assert.True(b.Length > 100);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, b[..4]);
        int W() => (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
        int H() => (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
        return (W(), H());
    }

    private static string Tmp(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "VaaniMicLabUiTests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    [Theory]
    [InlineData("history", 1440, 900)]
    [InlineData("compare", 1100, 700)]
    [InlineData("accuracy", 1280, 800)]
    [InlineData("diagnostics", 1440, 900)]
    public void Selftest_renders_a_png_of_the_requested_size_on_an_STA_thread(string tab, int w, int h)
    {
        var png = Tmp(tab + ".png");
        var cl = MicLabCommandLine.Parse(new[] { "--selftest", png, "--size", w + "x" + h, "--tab", tab });
        var r = SharedUiThread.Invoke(() => MicLabSelfTest.Run(cl));
        Assert.True(r.ExitCode == 0, r.Message);
        Assert.True(new FileInfo(png).Length > 10_000, "PNG is suspiciously small");
        Assert.Equal((w, h), PngSize(png));
    }

    [Theory]
    [InlineData("recording")]
    [InlineData("transcribing")]
    [InlineData("error")]
    public void Selftest_renders_the_other_sample_states(string state)
    {
        var png = Tmp(state + ".png");
        var cl = MicLabCommandLine.Parse(new[] { "--selftest", png, "--state", state });
        var r = SharedUiThread.Invoke(() => MicLabSelfTest.Run(cl));
        Assert.True(r.ExitCode == 0, r.Message);
        Assert.Equal((1440, 900), PngSize(png));
    }
}
