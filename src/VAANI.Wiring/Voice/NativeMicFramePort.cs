// Bridge: the native live microphone (VAANI.Native.Mic.IMicFrameSource, ring buffer + typed start failure) as the loop's port.
// VAANI.Native cannot reference VAANI.Wiring, so the Wiring-side port is a separate small interface and this class adapts one to the other.
using NativeSource = VAANI.Native.Mic.IMicFrameSource;
using VAANI.Native.Mic;

namespace VAANI.Wiring.Voice;

public sealed class NativeMicFramePort : IMicFrameSource, IDisposable
{
    private readonly NativeSource _source;
    private readonly int _deviceIndex;

    public NativeMicFramePort(NativeSource source, int deviceIndex = -1)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _deviceIndex = deviceIndex;
    }

    public event Action<short[]>? Frame { add => _source.Frame += value; remove => _source.Frame -= value; }
    public bool ProvidesAudio => true;
    public NativeSource Source => _source;

    public MicFrameStart Start()
    {
        var r = _source.Start(_deviceIndex);
        if (r.Started) return new(true, null, MicFrameFailure.None);
        var f = r.Failure switch
        {
            MicStartFailure.NoDevice => MicFrameFailure.NoDevice,
            MicStartFailure.DeviceNotFound => MicFrameFailure.DeviceNotFound,
            MicStartFailure.OpenFailed => MicFrameFailure.OpenFailed,
            _ => MicFrameFailure.Other,
        };
        return new(false, r.Detail, f);
    }

    public void Stop() => _source.Stop();
    public void Dispose() => _source.Dispose();
}
