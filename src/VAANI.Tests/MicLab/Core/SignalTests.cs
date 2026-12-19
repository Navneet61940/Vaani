using VAANI.MicLab.Core;
using VAANI.Native.Mic;
using Xunit;

using System;
using System.Collections.Generic;
using System.Linq;

namespace VAANI.Tests.MicLab.Core;

public class LevelMathTests
{
    [Fact]
    public void Dbfs_floor_and_full_scale()
    {
        Assert.Equal(-96, LevelMath.FloorDbfs);
        Assert.Equal(-96, LevelMath.ToDbfs(0));
        Assert.Equal(-96, LevelMath.ToDbfs(1e-9));
        Assert.Equal(-96, LevelMath.ToDbfs(double.NaN));
        Assert.Equal(0, LevelMath.ToDbfs(1), 6);
        Assert.Equal(-6.0206, LevelMath.ToDbfs(0.5), 3);
    }

    [Fact]
    public void Half_scale_constant_block_reads_minus_six_db()
    {
        var r = LevelMath.Measure(Enumerable.Repeat((short)16384, 320).ToArray());
        Assert.Equal(-6.02, r.PeakDbfs, 2); Assert.Equal(-6.02, r.RmsDbfs, 2);
        Assert.False(r.Clipped); Assert.False(r.DigitalSilence);
    }

    [Fact]
    public void Clipping_is_any_sample_at_the_rails()
    {
        Assert.True(LevelMath.Measure(new short[] { 0, 32767, 5 }).Clipped);
        Assert.True(LevelMath.Measure(new short[] { 0, -32768, 5 }).Clipped);
        Assert.False(LevelMath.Measure(new short[] { 0, 32000, -32000 }).Clipped);
    }

    [Fact]
    public void Digital_silence_is_zeros_or_plus_minus_one()
    {
        Assert.True(LevelMath.Measure(new short[320]).DigitalSilence);
        Assert.True(LevelMath.Measure(new short[] { 0, 1, -1, 0 }).DigitalSilence);
        Assert.False(LevelMath.Measure(new short[] { 0, 2, 0 }).DigitalSilence);
        Assert.Equal(-96, LevelMath.Measure(new short[320]).RmsDbfs);
        Assert.True(LevelMath.Measure(ReadOnlySpan<short>.Empty).DigitalSilence);
    }
}

public class SignalMonitorTests
{
    [Fact]
    public void No_signal_after_three_seconds_of_digital_silence_not_before()
    {
        var m = new SignalMonitor();
        SignalStatus s = null!;
        for (int i = 0; i < 149; i++) s = m.Push(new short[320], false);
        Assert.False(s.NoSignal); Assert.Equal(2.98, s.SilentSeconds, 2);
        s = m.Push(new short[320], false);
        Assert.True(s.NoSignal);
    }

    [Fact]
    public void Any_real_sound_resets_the_no_signal_timer()
    {
        var m = new SignalMonitor();
        for (int i = 0; i < 200; i++) m.Push(new short[320], false);
        var s = m.Push(Pcm.Tone(20), true);
        Assert.False(s.NoSignal); Assert.Equal(0, s.SilentSeconds); Assert.True(s.SpeechDetected);
    }

    [Fact]
    public void Clipping_warning_holds_for_about_one_second()
    {
        var m = new SignalMonitor();
        Assert.True(m.Push(new short[] { 32767, -32768, 100 }, true).ClippingWarning);
        SignalStatus s = null!;
        for (int i = 0; i < 49; i++) s = m.Push(Pcm.Tone(20, 0.2), true);
        Assert.True(s.ClippingWarning);
        s = m.Push(Pcm.Tone(20, 0.2), true);
        Assert.False(s.ClippingWarning);
    }

    [Fact]
    public void Reset_clears_state()
    {
        var m = new SignalMonitor();
        for (int i = 0; i < 200; i++) m.Push(new short[320], false);
        m.Reset();
        Assert.False(m.Push(new short[320], false).NoSignal);
    }
}

public class RoomCheckTests
{
    [Fact]
    public void Quiet_room_is_ok_and_verdict_is_quiet_in_both_languages()
    {
        var r = RoomCheck.Analyze(Pcm.Noise(1500, 30));
        Assert.True(r.Ok); Assert.Null(r.Error);
        Assert.InRange(r.NoiseFloorDbfs, -70, -60);
        Assert.StartsWith("Quiet room", r.VerdictEn);
        Assert.True(DevanagariTransliterator.ContainsDevanagari(r.VerdictHi));
        Assert.Equal(1.5, r.Seconds, 3);
    }

    [Fact]
    public void Noisy_room_is_flagged()
    {
        var r = RoomCheck.Analyze(Pcm.Noise(1500, 800));
        Assert.True(r.Ok);
        Assert.InRange(r.NoiseFloorDbfs, -40, -34);
        Assert.StartsWith("Noisy room", r.VerdictEn);
    }

    [Fact]
    public void A_short_loud_burst_does_not_decide_the_floor()
    {
        var pcm = Pcm.Cat(Pcm.Noise(700, 30), Pcm.Tone(100, 0.6), Pcm.Noise(700, 30, 2));
        var r = RoomCheck.Analyze(pcm);
        Assert.InRange(r.NoiseFloorDbfs, -70, -60);
        Assert.True(r.PeakDbfs > -10);
    }

    [Fact]
    public void All_zero_audio_is_no_signal()
    {
        var r = RoomCheck.Analyze(Pcm.Silence(1500));
        Assert.False(r.Ok);
        Assert.Contains("no-signal", r.Error);
        Assert.StartsWith("No signal", r.VerdictEn);
    }

    [Fact]
    public void Too_little_audio_is_an_honest_failure()
    {
        var r = RoomCheck.Analyze(Pcm.Noise(40, 30));
        Assert.False(r.Ok); Assert.NotNull(r.Error);
        Assert.False(RoomCheck.Analyze(null!).Ok);
    }
}

public class EndpointerTests
{
    private static (List<(EndpointEvent Ev, double At)> Events, Endpointer Ep) Run(EndpointOptions o, params short[][] parts)
    {
        var ep = new Endpointer(o); var ev = new List<(EndpointEvent, double)>();
        foreach (var b in Pcm.Blocks(Pcm.Cat(parts)))
        {
            var e = ep.Push(b);
            if (e != EndpointEvent.None) ev.Add((e, ep.ElapsedMs));
        }
        return (ev, ep);
    }

    [Fact]
    public void Speech_starts_after_debounce_and_ends_after_the_silence_hangover()
    {
        var (ev, ep) = Run(new EndpointOptions(), Pcm.Silence(500), Pcm.Tone(1000), Pcm.Silence(1500));
        Assert.Equal(2, ev.Count);
        Assert.Equal(EndpointEvent.SpeechStarted, ev[0].Ev); Assert.Equal(560, ev[0].At, 1);   // 500 ms silence + 60 ms debounce
        Assert.Equal(EndpointEvent.SpeechEnded, ev[1].Ev); Assert.Equal(2200, ev[1].At, 1);    // 1500 ms + 700 ms hangover
        Assert.Equal(1500, ep.SpeechEndOffsetMs!.Value, 1);
        Assert.Equal(1500, ep.TrailingSilenceMs, 1);                                            // all 1500 ms of trailing silence were pushed
        Assert.False(ep.InSpeech);
    }

    [Fact]
    public void Trailing_silence_at_the_end_event_equals_the_hangover()
    {
        var ep = new Endpointer(new EndpointOptions());
        foreach (var b in Pcm.Blocks(Pcm.Cat(Pcm.Tone(400), Pcm.Silence(2000))))
            if (ep.Push(b) == EndpointEvent.SpeechEnded) { Assert.Equal(700, ep.TrailingSilenceMs, 1); Assert.Equal(400, ep.SpeechEndOffsetMs!.Value, 1); return; }
        Assert.Fail("no SpeechEnded");
    }

    [Fact]
    public void A_burst_shorter_than_the_debounce_is_not_speech()
    {
        var (ev, ep) = Run(new EndpointOptions(), Pcm.Silence(300), Pcm.Tone(40), Pcm.Silence(1000));
        Assert.Empty(ev); Assert.Null(ep.SpeechEndOffsetMs);
    }

    [Fact]
    public void Silence_hangover_is_clamped_to_300_2000()
    {
        Assert.Equal(300, new Endpointer(new EndpointOptions(SilenceMs: 50)).EffectiveSilenceMs);
        Assert.Equal(2000, new Endpointer(new EndpointOptions(SilenceMs: 9000)).EffectiveSilenceMs);
        var (ev, _) = Run(new EndpointOptions(SilenceMs: 50), Pcm.Tone(400), Pcm.Silence(1000));
        Assert.Equal(700, ev.Last().At, 1); // 400 + 300
    }

    [Fact]
    public void A_pause_shorter_than_the_hangover_does_not_end_speech()
    {
        var (ev, _) = Run(new EndpointOptions(), Pcm.Tone(400), Pcm.Silence(500), Pcm.Tone(400), Pcm.Silence(1000));
        Assert.Equal(new[] { EndpointEvent.SpeechStarted, EndpointEvent.SpeechEnded }, ev.Select(e => e.Ev).ToArray());
    }

    [Fact]
    public void Max_take_length_fires_once()
    {
        var (ev, ep) = Run(new EndpointOptions(MaxTakeMs: 1000), Pcm.Tone(3000));
        Assert.Equal(1, ev.Count(e => e.Ev == EndpointEvent.MaxLengthReached));
        Assert.Equal(1000, ev.Single(e => e.Ev == EndpointEvent.MaxLengthReached).At, 1);
    }

    [Fact]
    public void Quiet_audio_below_the_threshold_is_never_speech()
    {
        var (ev, _) = Run(new EndpointOptions(), Pcm.Noise(2000, 100)); // rms ~ 0.0018
        Assert.Empty(ev);
    }

    [Fact]
    public void Reset_starts_over()
    {
        var (_, ep) = Run(new EndpointOptions(), Pcm.Tone(400));
        ep.Reset();
        Assert.Equal(0, ep.ElapsedMs); Assert.Null(ep.SpeechEndOffsetMs); Assert.False(ep.InSpeech);
    }
}

public class DeviceClassifierTests
{
    [Theory]
    [InlineData("Remote Audio", DeviceKind.RdpRemoteAudio)]
    [InlineData("Microphone (Remote Audio)", DeviceKind.RdpRemoteAudio)]
    [InlineData("REMOTE AUDIO", DeviceKind.RdpRemoteAudio)]
    [InlineData("RDP Audio Input", DeviceKind.RdpRemoteAudio)]
    [InlineData("CABLE Output (VB-Audio Virtual Cable)", DeviceKind.Virtual)]
    [InlineData("Voicemeeter Out B1 (VB-Audio Voicemeeter VAIO)", DeviceKind.Virtual)]
    [InlineData("Stereo Mix (Realtek High Definition Audio)", DeviceKind.Virtual)]
    [InlineData("Virtual Microphone", DeviceKind.Virtual)]
    [InlineData("Microphone (Realtek High Definition Audio)", DeviceKind.Physical)]
    [InlineData("Headset Microphone (USB Audio Device)", DeviceKind.Physical)]
    [InlineData("", DeviceKind.Physical)]
    public void Classifies_by_name(string name, DeviceKind kind) => Assert.Equal(kind, DeviceClassifier.Classify(name));

    [Fact]
    public void Rdp_device_gets_the_english_and_hindi_banner()
    {
        var d = DeviceClassifier.Describe(new MicDevice(2, "Remote Audio", 1));
        Assert.Equal(DeviceKind.RdpRemoteAudio, d.Kind);
        Assert.Equal("This is the RDP remote-audio device; enable 'Record from this computer' in your RDP client (Local Resources > Remote audio > Settings) or run on the PC with its own mic.", d.WarningEn);
        Assert.True(DevanagariTransliterator.ContainsDevanagari(d.WarningHi!));
        Assert.Contains("Record from this computer", d.WarningHi);
    }

    [Fact]
    public void Virtual_gets_a_banner_physical_gets_none()
    {
        Assert.NotNull(DeviceClassifier.Describe(new MicDevice(1, "CABLE Output", 2)).WarningEn);
        var p = DeviceClassifier.Describe(new MicDevice(0, "Microphone (USB)", 1));
        Assert.Null(p.WarningEn); Assert.Null(p.WarningHi); Assert.Equal(0, p.Index); Assert.Equal(1, p.Channels);
    }

    private sealed class Inner : IMicDeviceCatalog
    {
        public Func<IReadOnlyList<MicDevice>> F = () => Array.Empty<MicDevice>();
        public IReadOnlyList<MicDevice> List() => F();
    }

    [Fact]
    public void Catalog_classifies_and_never_throws()
    {
        var inner = new Inner { F = () => new[] { new MicDevice(0, "Remote Audio", 1), new MicDevice(1, "Mic", 1) } };
        var l = new NAudioLabDeviceCatalog(inner).List();
        Assert.Equal(new[] { DeviceKind.RdpRemoteAudio, DeviceKind.Physical }, l.Select(d => d.Kind).ToArray());
        inner.F = () => throw new InvalidOperationException("driver exploded");
        Assert.Empty(new NAudioLabDeviceCatalog(inner).List());
    }
}
