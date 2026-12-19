namespace VAANI.Native.Tts;

/// <summary>Releases timing events as playback position advances (pure, testable).</summary>
public sealed class TimingScheduler
{
    private readonly List<TtsTimingEvent> _events;
    private int _next;
    public TimingScheduler(IEnumerable<TtsTimingEvent> events) => _events = events.OrderBy(e => e.TimeSeconds).ToList();
    public IReadOnlyList<TtsTimingEvent> Due(double positionSeconds)
    {
        var due = new List<TtsTimingEvent>();
        while (_next < _events.Count && _events[_next].TimeSeconds <= positionSeconds) due.Add(_events[_next++]);
        return due;
    }
    public int Remaining => _events.Count - _next;
}

/// <summary>
/// Adapter to the avatar without a project reference: pass
/// <c>(id, w, t) => avatar.PushViseme(new AvatarVisemeFrame(id, w, t))</c>. Only envelope frames are pushed
/// (id "envelope"); word/sentence boundaries carry no mouth shape and are not pushed as visemes.
/// </summary>
public static class AvatarTimingAdapter
{
    public const string EnvelopeId = "envelope";
    public static Action<TtsTimingEvent> ToSink(Action<string, float, double> pushViseme) => e =>
    {
        if (e.Kind == TtsTimingKind.Envelope) pushViseme(EnvelopeId, e.Weight, e.TimeSeconds);
    };
}
