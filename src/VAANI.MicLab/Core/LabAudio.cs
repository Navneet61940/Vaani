// Microphone side of the lab: always-on monitor (levels, room check) + takes, on top of the app's IMicFrameSource (NAudio, 16 kHz mono PCM16).
// Threading: frames arrive on the capture thread; state is guarded by one lock; events are raised OUTSIDE the lock (the UI marshals to its Dispatcher).
// Device problems are typed (LabAudioFailure), never thrown. Level events are throttled by AUDIO time (one per >= 50 ms of audio = <= 20 per second).
using VAANI.Native.Mic;

namespace VAANI.MicLab.Core;

public sealed class LabAudio : ILabAudio
{
    public const int SampleRate = 16000;
    public const int LevelIntervalMs = 50;
    /// <summary>No audio frame for this long while the monitor is open = device lost / blocked (Fault).</summary>
    public const double StallSeconds = 2.5;

    private readonly IMicFrameSource _source;
    private readonly ILabDeviceCatalog _catalog;
    private readonly TimeProvider _time;
    private readonly bool _ownsSource;
    private readonly object _gate = new();
    private readonly SignalMonitor _signal = new();

    private LabDevice? _device;
    private bool _subscribed, _disposed;
    private ITimer? _stallTimer;
    private long _lastFrameTs;
    private bool _stallFired;
    private long _levelAcc;
    private bool _firstLevel = true;
    private double _threshold = new EndpointOptions().Threshold;

    // take state
    private bool _recording;
    private List<short[]> _buffer = new();
    private short[] _preRoll = Array.Empty<short>();
    private Endpointer? _ep;
    private RecorderOptions _opts = new();
    private long _startTs;
    private bool _clipped;
    private int _takeSeq;

    // room check state
    private List<short>? _room;
    private int _roomTarget;
    private TaskCompletionSource? _roomDone;

    public LabAudio() : this(new NAudioMicFrameSource(), new NAudioLabDeviceCatalog(), null, true) { }

    public LabAudio(IMicFrameSource source, ILabDeviceCatalog catalog, TimeProvider? time = null) : this(source, catalog, time, false) { }

    private LabAudio(IMicFrameSource source, ILabDeviceCatalog catalog, TimeProvider? time, bool ownsSource)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _time = time ?? TimeProvider.System;
        _ownsSource = ownsSource;
    }

    public event Action<SignalStatus>? Level;
    public event Action<EndpointEvent>? Endpoint;
    public event Action<Take>? TakeCompleted;
    public event Action<string>? Fault;

    public bool IsMonitoring { get { lock (_gate) return !_disposed && _device is not null && _source.IsRunning; } }
    public bool IsRecording { get { lock (_gate) return _recording; } }
    public LabDevice? Device { get { lock (_gate) return _device; } }

    public IReadOnlyList<LabDevice> ListDevices()
    {
        try { return _catalog.List(); } catch (Exception) { return Array.Empty<LabDevice>(); }
    }

    // ------------------------------------------------------------------ monitor
    public LabAudioStart OpenMonitor(int deviceIndex)
    {
        IReadOnlyList<LabDevice> list;
        lock (_gate)
        {
            if (_disposed) return new(false, LabAudioFailure.Disposed, "The microphone lab audio was closed.", null);
        }
        list = ListDevices();
        if (list.Count == 0) return new(false, LabAudioFailure.NoDevice, "No microphone / capture device was found on this computer.", null);
        var dev = deviceIndex < 0 ? list[0] : list.FirstOrDefault(d => d.Index == deviceIndex);
        if (dev is null)
            return new(false, LabAudioFailure.DeviceNotFound, $"Capture device {deviceIndex} does not exist. Available: {string.Join(", ", list.Select(d => $"{d.Index}={d.Name}"))}.", null);

        lock (_gate)
        {
            if (_device is not null && _device.Index == dev.Index && _source.IsRunning)
                return new(true, LabAudioFailure.None, $"Already listening on '{dev.Name}'.", _device);
            if (_recording) return new(false, LabAudioFailure.OpenFailed, "A take is recording: stop it before switching the device.", _device);
        }
        // a different device was open: close it first
        if (_source.IsRunning) { try { _source.Stop(); } catch (Exception) { } }
        lock (_gate)
        {
            _device = dev; _signal.Reset(); _levelAcc = 0; _firstLevel = true; _stallFired = false;
            _lastFrameTs = _time.GetTimestamp();
            if (!_subscribed) { _source.Frame += OnFrame; _subscribed = true; }
        }
        MicStartResult r;
        try { r = _source.Start(dev.Index); }
        catch (Exception ex) { r = new MicStartResult(false, MicStartFailure.OpenFailed, $"Could not open '{dev.Name}': {ex.Message}", null); }
        if (!r.Started)
        {
            lock (_gate) { _device = null; }
            return new(false, Map(r), r.Detail, dev);
        }
        lock (_gate)
        {
            _lastFrameTs = _time.GetTimestamp();
            _stallTimer ??= _time.CreateTimer(_ => CheckStall(), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
        }
        return new(true, LabAudioFailure.None, r.Detail, dev);
    }

    private static LabAudioFailure Map(MicStartResult r)
    {
        switch (r.Failure)
        {
            case MicStartFailure.NoDevice: return LabAudioFailure.NoDevice;
            case MicStartFailure.DeviceNotFound: return LabAudioFailure.DeviceNotFound;
            case MicStartFailure.Disposed: return LabAudioFailure.Disposed;
        }
        var d = (r.Detail ?? "").ToLowerInvariant();
        if (d.Contains("in use") || d.Contains("being used") || d.Contains("allocated") || d.Contains("mmsyserr_allocated") || d.Contains("already open") || d.Contains("busy"))
            return LabAudioFailure.DeviceBusy;
        return LabAudioFailure.OpenFailed;
    }

    public void CloseMonitor()
    {
        ITimer? t;
        lock (_gate)
        {
            _recording = false; _buffer = new(); _ep = null;
            FailRoomLocked();
            t = _stallTimer; _stallTimer = null; _device = null;
        }
        t?.Dispose();
        try { _source.Stop(); } catch (Exception) { }
    }

    // ------------------------------------------------------------------ room check
    public async Task<RoomCheckResult> RoomCheckAsync(TimeSpan duration, CancellationToken ct)
    {
        TaskCompletionSource done;
        int target;
        lock (_gate)
        {
            if (_disposed) return RoomFail("the lab audio was closed");
            if (_device is null || !_source.IsRunning) return RoomFail("the microphone is not open: open a device first");
            if (_recording) return RoomFail("a take is recording: the room check needs a quiet monitor");
            if (_room is not null) return RoomFail("a room check is already running");
            target = Math.Max(SampleRate / 2, (int)(duration.TotalSeconds * SampleRate));
            _room = new List<short>(target); _roomTarget = target;
            done = _roomDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var timeout = Task.Delay(duration + TimeSpan.FromSeconds(3), _time, linked.Token);
            var first = await Task.WhenAny(done.Task, timeout).ConfigureAwait(false);
            linked.Cancel();
            if (first != done.Task)
            {
                if (ct.IsCancellationRequested) return RoomFail("the room check was cancelled");
                return RoomFail($"no audio arrived within {(duration + TimeSpan.FromSeconds(3)).TotalSeconds:F1} s: the microphone delivers no frames");
            }
        }
        catch (OperationCanceledException) { return RoomFail("the room check was cancelled"); }
        finally { }
        short[] pcm;
        lock (_gate) { pcm = _room?.ToArray() ?? Array.Empty<short>(); _room = null; _roomDone = null; }
        return RoomCheck.Analyze(pcm, SampleRate);
    }

    private static RoomCheckResult RoomFail(string why)
        => new(false, LevelMath.FloorDbfs, LevelMath.FloorDbfs, 0, "Room check failed: " + why, "कमरे की जाँच नहीं हो सकी: " + why, why);

    private void FailRoomLocked()
    {
        if (_roomDone is { } d) d.TrySetResult();
        _room = null; _roomDone = null;
    }

    // ------------------------------------------------------------------ takes
    public LabAudioStart StartTake(int deviceIndex, RecorderOptions options)
    {
        options ??= new RecorderOptions();
        var open = OpenMonitor(deviceIndex);
        if (!open.Started) return open;
        lock (_gate)
        {
            if (_recording) return new(false, LabAudioFailure.OpenFailed, "A take is already recording.", _device);
            var ep = options.EffectiveEndpoint;
            _preRoll = ep.PreRollMs > 0 ? SafePreRoll(ep.PreRollMs) : Array.Empty<short>();
            _buffer = new List<short[]>(); _clipped = false;
            _ep = new Endpointer(ep); _opts = options; _threshold = ep.Threshold;
            _startTs = _time.GetTimestamp();
            _recording = true;
            return new(true, LabAudioFailure.None, $"Recording on '{_device?.Name}'.", _device);
        }
    }

    private short[] SafePreRoll(int ms)
    {
        try { return _source.PreRoll(ms) ?? Array.Empty<short>(); } catch (Exception) { return Array.Empty<short>(); }
    }

    public Take? StopTake(StopReason reason = StopReason.User)
    {
        Take? take;
        lock (_gate) { take = _recording ? FinishLocked(reason) : null; }
        if (take is not null) TakeCompleted?.Invoke(take);
        return take;
    }

    public void CancelTake()
    {
        lock (_gate) { _recording = false; _buffer = new(); _ep = null; _preRoll = Array.Empty<short>(); }
    }

    public short[] SnapshotTake()
    {
        lock (_gate) { return _recording ? Concat(_preRoll, _buffer) : Array.Empty<short>(); }
    }

    private static short[] Concat(short[] pre, List<short[]> blocks)
    {
        var n = pre.Length; foreach (var b in blocks) n += b.Length;
        var r = new short[n];
        Array.Copy(pre, r, pre.Length);
        var o = pre.Length;
        foreach (var b in blocks) { Array.Copy(b, 0, r, o, b.Length); o += b.Length; }
        return r;
    }

    private Take FinishLocked(StopReason reason)
    {
        var ep = _ep!;
        var pcm = Concat(_preRoll, _buffer);
        var preMs = _preRoll.Length * 1000.0 / SampleRate;
        double? end = ep.SpeechEndOffsetMs is { } e ? preMs + e : null;
        var recordMs = _time.GetElapsedTime(_startTs).TotalMilliseconds;
        var take = new Take($"take-{++_takeSeq:000}", _time.GetUtcNow().AddMilliseconds(-recordMs), pcm, reason, _device?.Name ?? "", recordMs,
            end is null ? 0 : ep.TrailingSilenceMs, end, _clipped, end is null, null);
        _recording = false; _buffer = new(); _ep = null; _preRoll = Array.Empty<short>();
        return take;
    }

    // ------------------------------------------------------------------ capture thread
    private void OnFrame(short[] block)
    {
        if (block is null || block.Length == 0) return;
        SignalStatus? status = null; EndpointEvent ev = EndpointEvent.None; Take? take = null;
        lock (_gate)
        {
            if (_disposed || _device is null) return;
            _lastFrameTs = _time.GetTimestamp(); _stallFired = false;
            var speech = LevelMath.Rms(block) >= _threshold;
            var st = _signal.Push(block, speech);
            _levelAcc += block.Length;
            if (_firstLevel || _levelAcc >= SampleRate * LevelIntervalMs / 1000) { _levelAcc = 0; _firstLevel = false; status = st; }
            if (_room is not null)
            {
                _room.AddRange(block);
                if (_room.Count >= _roomTarget) _roomDone?.TrySetResult();
            }
            if (_recording && _ep is not null)
            {
                _buffer.Add(block);
                if (st.Level.Clipped) _clipped = true;
                ev = _ep.Push(block);
                if (ev == EndpointEvent.MaxLengthReached) take = FinishLocked(StopReason.MaxLength);
                else if (ev == EndpointEvent.SpeechEnded && _opts.AutoStop && _opts.Mode == RecordMode.Toggle) take = FinishLocked(StopReason.Silence);
            }
        }
        if (status is not null) Level?.Invoke(status);
        if (ev != EndpointEvent.None) Endpoint?.Invoke(ev);
        if (take is not null) TakeCompleted?.Invoke(take);
    }

    /// <summary>Raises <see cref="Fault"/> (and ends a running take with DeviceError) when no audio frame arrived for <see cref="StallSeconds"/>. Called by an internal timer; public so it can be driven by tests.</summary>
    public bool CheckStall()
    {
        string? msg; Take? take = null;
        lock (_gate)
        {
            if (_disposed || _device is null || _stallFired || !_source.IsRunning) return false;
            var idle = _time.GetElapsedTime(_lastFrameTs).TotalSeconds;
            if (idle < StallSeconds) return false;
            _stallFired = true;
            msg = $"No audio from '{_device.Name}' for {idle:F1} s: the device was unplugged, disabled or taken by another program.";
            if (_recording) take = FinishLocked(StopReason.DeviceError);
            FailRoomLocked();
        }
        if (take is not null) TakeCompleted?.Invoke(take);
        Fault?.Invoke(msg);
        return true;
    }

    public void Dispose()
    {
        ITimer? t;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true; _recording = false; FailRoomLocked();
            t = _stallTimer; _stallTimer = null; _device = null;
        }
        t?.Dispose();
        if (_subscribed) { try { _source.Frame -= OnFrame; } catch (Exception) { } }
        try { _source.Stop(); } catch (Exception) { }
        if (_ownsSource) { try { _source.Dispose(); } catch (Exception) { } }
    }
}
