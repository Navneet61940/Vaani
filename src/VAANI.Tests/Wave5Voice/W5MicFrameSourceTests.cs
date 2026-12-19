using VAANI.Native.Mic;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Wave5Voice;

public class W5MicFrameSourceTests
{
    private static (NAudioMicFrameSource Src, FakeCapture Cap, FakeCatalog Cat, List<int> Opened) Make(bool throwOnStart = false)
    {
        var cat = new FakeCatalog(); var cap = new FakeCapture { ThrowOnStart = throwOnStart }; var opened = new List<int>();
        return (new NAudioMicFrameSource(cat, i => { opened.Add(i); return cap; }), cap, cat, opened);
    }

    [Fact]
    public void Ring_buffer_keeps_only_the_last_second_in_order_across_the_wrap()
    {
        var ring = new PcmRingBuffer(16000);
        for (var i = 0; i < 25; i++) ring.Append(Enumerable.Range(i * 1000, 1000).Select(v => (short)(v % 30000)).ToArray()); // 25000 samples
        Assert.Equal(16000, ring.Count);
        var last = ring.Last(1000);
        Assert.Equal((short)(24000 % 30000), last[0]);
        Assert.Equal((short)(24999 % 30000), last[^1]);
        Assert.Equal(16000, ring.Last(99999).Length);
        Assert.Empty(ring.Last(-5));
    }

    [Fact]
    public void Start_opens_the_first_device_publishes_blocks_and_keeps_a_pre_roll()
    {
        var (src, cap, _, opened) = Make();
        var seen = new List<short[]>();
        src.Frame += seen.Add;
        var r = src.Start();
        Assert.True(r.Started); Assert.Equal(MicStartFailure.None, r.Failure);
        Assert.Equal(new[] { 0 }, opened);
        Assert.True(cap.Started); Assert.True(src.IsRunning); Assert.Equal("Fake Mic", src.Device!.Name);
        for (var i = 0; i < 100; i++) cap.Push(Enumerable.Repeat((short)i, 320).ToArray()); // 2 s of 20 ms blocks
        Assert.Equal(100, seen.Count);
        var pre = src.PreRoll(60);
        Assert.Equal(960, pre.Length);
        Assert.Equal((short)97, pre[0]); Assert.Equal((short)99, pre[^1]); // the last three blocks = 60 ms
        Assert.Equal(16000, src.PreRoll(5000).Length); // capped at the 1 s ring
    }

    [Fact]
    public void Pre_roll_inside_a_frame_handler_already_contains_the_current_block()
    {
        var (src, cap, _, _) = Make();
        short[]? inside = null;
        src.Frame += b => inside = src.PreRoll(20);
        src.Start();
        cap.Push(W5Kit.Block(1234));
        Assert.Equal(W5Kit.Block(1234), inside);
    }

    [Fact]
    public void Selected_device_is_used_and_a_missing_one_is_reported_with_the_list()
    {
        var (src, _, _, opened) = Make();
        Assert.True(src.Start(1).Started);
        Assert.Equal(new[] { 1 }, opened);
        src.Stop();
        var (src2, _, _, opened2) = Make();
        var bad = src2.Start(7);
        Assert.False(bad.Started);
        Assert.Equal(MicStartFailure.DeviceNotFound, bad.Failure);
        Assert.Contains("0=Fake Mic", bad.Detail);
        Assert.Empty(opened2);
    }

    [Fact]
    public void No_device_and_open_failure_are_typed_not_thrown()
    {
        var (src, _, cat, _) = Make();
        cat.Devices.Clear();
        var none = src.Start();
        Assert.False(none.Started); Assert.Equal(MicStartFailure.NoDevice, none.Failure);

        var (src2, cap2, _, _) = Make(throwOnStart: true);
        var busy = src2.Start();
        Assert.False(busy.Started); Assert.Equal(MicStartFailure.OpenFailed, busy.Failure);
        Assert.Contains("in use", busy.Detail);
        Assert.True(cap2.Disposed); Assert.False(src2.IsRunning);
    }

    [Fact]
    public void Stop_closes_the_capture_and_disposed_source_refuses_to_start()
    {
        var (src, cap, _, _) = Make();
        src.Start(); src.Stop();
        Assert.True(cap.Stopped && cap.Disposed); Assert.False(src.IsRunning);
        src.Dispose();
        var r = src.Start();
        Assert.Equal(MicStartFailure.Disposed, r.Failure);
    }

    [Fact]
    public void A_throwing_subscriber_never_stops_the_capture_thread()
    {
        var (src, cap, _, _) = Make();
        var n = 0;
        src.Frame += _ => throw new InvalidOperationException("boom");
        src.Frame += _ => n++;
        src.Start();
        cap.Push(W5Kit.Loud()); cap.Push(W5Kit.Loud());
        Assert.Equal(0, n); // multicast stops at the throwing handler, but the capture callback itself survives
        Assert.Equal(640, src.PreRoll(1000).Length);
    }

    [Fact]
    public void Port_maps_typed_failures_for_the_loop()
    {
        var (src, _, cat, _) = Make();
        cat.Devices.Clear();
        var port = new NativeMicFramePort(src);
        Assert.True(port.ProvidesAudio);
        var st = port.Start();
        Assert.False(st.Started); Assert.Equal(MicFrameFailure.NoDevice, st.Failure); Assert.False(string.IsNullOrWhiteSpace(st.Reason));
        cat.Devices.Add(new MicDevice(0, "Fake Mic", 1));
        Assert.True(port.Start().Started);
    }
}
