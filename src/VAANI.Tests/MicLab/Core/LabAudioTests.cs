using VAANI.MicLab.Core;
using VAANI.Native.Mic;
using Xunit;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Tests.MicLab.Core;

public class LabAudioTests
{
    private static (LabAudio Audio, FakeSource Src, FakeCatalog Cat, ManualTime Time) Make()
    {
        var src = new FakeSource(); var cat = new FakeCatalog(); var time = new ManualTime();
        return (new LabAudio(src, cat, time), src, cat, time);
    }

    // ------------------------------------------------------------ negatives: no device / not found / busy / open failed
    [Fact]
    public void No_device_is_a_typed_failure()
    {
        var (a, _, cat, _) = Make(); cat.Devices.Clear();
        var r = a.OpenMonitor(0);
        Assert.False(r.Started); Assert.Equal(LabAudioFailure.NoDevice, r.Failure);
        Assert.False(a.StartTake(0, new RecorderOptions()).Started);
        Assert.False(a.IsMonitoring); Assert.False(a.IsRecording);
    }

    [Fact]
    public void Unknown_device_index_lists_the_available_ones()
    {
        var (a, _, _, _) = Make();
        var r = a.OpenMonitor(9);
        Assert.Equal(LabAudioFailure.DeviceNotFound, r.Failure);
        Assert.Contains("0=Microphone (Test)", r.Detail);
    }

    [Theory]
    [InlineData("Could not open 'Microphone': AlreadyAllocated calling waveInOpen")]
    [InlineData("Could not open 'Microphone': MMSYSERR_ALLOCATED")]
    [InlineData("Could not open 'Microphone': the device is in use by another application")]
    public void Device_busy_is_recognised_from_the_error_text(string detail)
    {
        var (a, src, _, _) = Make();
        src.NextStart = new MicStartResult(false, MicStartFailure.OpenFailed, detail, null);
        var r = a.OpenMonitor(0);
        Assert.Equal(LabAudioFailure.DeviceBusy, r.Failure);
        Assert.Equal(detail, r.Detail); // verbatim
        Assert.False(a.IsMonitoring);
    }

    [Fact]
    public void Other_open_errors_are_OpenFailed_with_the_reason()
    {
        var (a, src, _, _) = Make();
        src.NextStart = new MicStartResult(false, MicStartFailure.OpenFailed, "Could not open 'Mic': BadDeviceId calling waveInOpen", null);
        var r = a.StartTake(0, new RecorderOptions());
        Assert.Equal(LabAudioFailure.OpenFailed, r.Failure); Assert.Contains("BadDeviceId", r.Detail);
    }

    [Fact]
    public void Disposed_audio_refuses_to_open()
    {
        var (a, _, _, _) = Make(); a.Dispose();
        Assert.Equal(LabAudioFailure.Disposed, a.OpenMonitor(0).Failure);
    }

    // ------------------------------------------------------------ monitor levels
    [Fact]
    public void Level_events_are_throttled_to_at_most_20_per_second()
    {
        var (a, src, _, _) = Make(); var n = 0; a.Level += _ => n++;
        Assert.True(a.OpenMonitor(0).Started);
        src.Emit(Pcm.Tone(1000));
        Assert.InRange(n, 10, 20);
    }

    [Fact]
    public void Three_seconds_of_zeros_raise_no_signal()
    {
        var (a, src, _, _) = Make(); SignalStatus? last = null; a.Level += s => last = s;
        a.OpenMonitor(0);
        src.Emit(Pcm.Silence(3200));
        Assert.True(last!.NoSignal); Assert.True(last.SilentSeconds >= 3.0);
    }

    [Fact]
    public void Speech_lamp_follows_the_level()
    {
        var (a, src, _, _) = Make(); var seen = new List<bool>(); a.Level += s => seen.Add(s.SpeechDetected);
        a.OpenMonitor(0);
        src.Emit(Pcm.Cat(Pcm.Silence(200), Pcm.Tone(200)));
        Assert.Contains(true, seen); Assert.Contains(false, seen);
    }

    // ------------------------------------------------------------ takes
    [Fact]
    public void Take_auto_stops_on_silence_and_keeps_pre_roll()
    {
        var (a, src, _, _) = Make();
        var takes = new List<Take>(); var evs = new List<EndpointEvent>();
        a.TakeCompleted += takes.Add; a.Endpoint += evs.Add;
        a.OpenMonitor(0);
        src.Emit(Pcm.Silence(400));                                   // fills the ring
        Assert.True(a.StartTake(0, new RecorderOptions()).Started);
        Assert.True(a.IsRecording);
        src.Emit(Pcm.Cat(Pcm.Silence(500), Pcm.Tone(500), Pcm.Silence(1500)));
        var t = Assert.Single(takes);
        Assert.Equal(StopReason.Silence, t.StopReason);
        Assert.False(t.SilenceOnly); Assert.False(t.Clipped);
        Assert.Equal(1300, t.SpeechEndOffsetMs!.Value, 0);            // 300 ms pre-roll + 500 + 500
        Assert.Equal(700, t.VadTailMs, 0);
        Assert.Equal(2.0, t.AudioSeconds, 3);                         // 300 + 500 + 500 + 700 ms
        Assert.Equal("Microphone (Test)", t.DeviceName);
        Assert.Contains(EndpointEvent.SpeechStarted, evs); Assert.Contains(EndpointEvent.SpeechEnded, evs);
        Assert.False(a.IsRecording);
    }

    [Fact]
    public void Silence_only_take_is_marked_and_has_no_speech_offset()
    {
        var (a, src, _, _) = Make(); a.OpenMonitor(0);
        a.StartTake(0, new RecorderOptions(AutoStop: false));
        src.Emit(Pcm.Silence(1000));
        var t = a.StopTake()!;
        Assert.True(t.SilenceOnly); Assert.Null(t.SpeechEndOffsetMs); Assert.Equal(0, t.VadTailMs);
        Assert.Equal(StopReason.User, t.StopReason);
    }

    [Fact]
    public void Clipped_take_is_marked()
    {
        var (a, src, _, _) = Make(); a.OpenMonitor(0);
        a.StartTake(0, new RecorderOptions(AutoStop: false));
        var loud = Pcm.Tone(400, 1.0, 200);
        loud[100] = 32767;
        src.Emit(loud);
        Assert.True(a.StopTake()!.Clipped);
    }

    [Fact]
    public void A_very_long_take_stops_at_the_maximum_length_exactly_once()
    {
        var (a, src, _, _) = Make(); var takes = new List<Take>(); a.TakeCompleted += takes.Add;
        a.OpenMonitor(0);
        a.StartTake(0, new RecorderOptions(Endpoint: new EndpointOptions(MaxTakeMs: 1000, PreRollMs: 0)));
        src.Emit(Pcm.Tone(5000));
        var t = Assert.Single(takes);
        Assert.Equal(StopReason.MaxLength, t.StopReason);
        Assert.Equal(1.0, t.AudioSeconds, 3);
        Assert.False(a.IsRecording);
    }

    [Fact]
    public void Hold_to_talk_ignores_silence_and_waits_for_the_user()
    {
        var (a, src, _, _) = Make(); var takes = new List<Take>(); a.TakeCompleted += takes.Add;
        a.OpenMonitor(0);
        a.StartTake(0, new RecorderOptions(Mode: RecordMode.HoldToTalk, AutoStop: true));
        src.Emit(Pcm.Cat(Pcm.Tone(400), Pcm.Silence(3000)));
        Assert.Empty(takes); Assert.True(a.IsRecording);
        Assert.NotNull(a.StopTake()); Assert.Single(takes);
    }

    [Fact]
    public void Snapshot_returns_audio_so_far_and_empty_when_idle()
    {
        var (a, src, _, _) = Make(); a.OpenMonitor(0);
        Assert.Empty(a.SnapshotTake());
        a.StartTake(0, new RecorderOptions(AutoStop: false, Endpoint: new EndpointOptions(PreRollMs: 0)));
        src.Emit(Pcm.Tone(500));
        Assert.Equal(8000, a.SnapshotTake().Length);
    }

    [Fact]
    public void Stop_without_a_take_returns_null_and_cancel_discards()
    {
        var (a, src, _, _) = Make(); var n = 0; a.TakeCompleted += _ => n++;
        a.OpenMonitor(0);
        Assert.Null(a.StopTake());
        a.StartTake(0, new RecorderOptions(AutoStop: false)); src.Emit(Pcm.Tone(200));
        a.CancelTake();
        Assert.False(a.IsRecording); Assert.Null(a.StopTake()); Assert.Equal(0, n);
    }

    [Fact]
    public void Second_start_while_recording_is_refused()
    {
        var (a, _, _, _) = Make(); a.OpenMonitor(0);
        Assert.True(a.StartTake(0, new RecorderOptions()).Started);
        Assert.False(a.StartTake(0, new RecorderOptions()).Started);
    }

    // ------------------------------------------------------------ room check, stall
    [Fact]
    public async Task Room_check_collects_audio_and_judges_it()
    {
        var (a, src, _, _) = Make(); a.OpenMonitor(0);
        var task = a.RoomCheckAsync(TimeSpan.FromSeconds(1.5), CancellationToken.None);
        src.Emit(Pcm.Noise(1600, 30));
        var r = await task;
        Assert.True(r.Ok); Assert.StartsWith("Quiet room", r.VerdictEn);
    }

    [Fact]
    public async Task Room_check_without_an_open_monitor_fails_honestly()
    {
        var (a, _, _, _) = Make();
        var r = await a.RoomCheckAsync(TimeSpan.FromSeconds(1.5), CancellationToken.None);
        Assert.False(r.Ok); Assert.Contains("not open", r.Error);
    }

    [Fact]
    public async Task Room_check_on_muted_mic_says_no_signal()
    {
        var (a, src, _, _) = Make(); a.OpenMonitor(0);
        var task = a.RoomCheckAsync(TimeSpan.FromSeconds(1.5), CancellationToken.None);
        src.Emit(Pcm.Silence(1600));
        var r = await task;
        Assert.False(r.Ok); Assert.Contains("no-signal", r.Error);
    }

    [Fact]
    public void No_frames_for_a_while_raises_one_fault_and_ends_a_running_take()
    {
        var (a, src, _, time) = Make(); var faults = new List<string>(); var takes = new List<Take>();
        a.Fault += faults.Add; a.TakeCompleted += takes.Add;
        a.OpenMonitor(0); a.StartTake(0, new RecorderOptions(AutoStop: false)); src.Emit(Pcm.Tone(300));
        Assert.False(a.CheckStall());
        time.Advance(3000);
        Assert.True(a.CheckStall());
        Assert.False(a.CheckStall()); // once per stall
        Assert.Single(faults); Assert.Contains("Microphone (Test)", faults[0]);
        Assert.Equal(StopReason.DeviceError, Assert.Single(takes).StopReason);
        src.Emit(Pcm.Tone(20));       // frames are back: a new stall can be reported again
        time.Advance(3000);
        Assert.True(a.CheckStall());
    }

    [Fact]
    public void Closing_the_monitor_stops_the_source_and_discards_a_take()
    {
        var (a, src, _, _) = Make(); a.OpenMonitor(0); a.StartTake(0, new RecorderOptions());
        a.CloseMonitor();
        Assert.False(a.IsMonitoring); Assert.False(a.IsRecording); Assert.False(src.IsRunning);
    }
}
