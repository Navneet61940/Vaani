// Viseme timeline types (AVATAR wave, AV-b). SAPI 5 SPEI_VISEME events as plain data: id 0..21, offset in the audio, duration, next viseme.
namespace VAANI.Native.Tts;

/// <summary>Where the mouth shapes of an utterance come from.</summary>
public enum LipSyncSource
{
    /// <summary>Real viseme events from the speech engine (SAPI 5 SPEI_VISEME).</summary>
    Visemes,
    /// <summary>No viseme data (engine fell back, voice gives none): only the loudness envelope exists. Must be labelled "lip-sync: approximate (no viseme data)".</summary>
    ApproximateEnvelope,
}

/// <summary>One SAPI viseme: <paramref name="Id"/> 0..21, start in the audio, how long it lasts, and the next one.</summary>
public sealed record VisemeEvent(int Id, double OffsetSeconds, double DurationSeconds, int NextId)
{
    public const int Count = 22;
    public const int Closure = 21;
    public double EndSeconds => OffsetSeconds + DurationSeconds;
}

/// <summary>All visemes of one utterance in audio order.</summary>
public sealed record VisemeTimeline(IReadOnlyList<VisemeEvent> Events, double AudioSeconds, string VoiceDescription)
{
    public int Count => Events.Count;
    public IEnumerable<int> DistinctIds => Events.Select(e => e.Id).Distinct().OrderBy(x => x);
    public int ClosureCount => Events.Count(e => e.Id == VisemeEvent.Closure);
    public static VisemeTimeline Empty { get; } = new(Array.Empty<VisemeEvent>(), 0, "");
}

/// <summary>Speech engines that can shift their viseme times (audio device latency compensation).</summary>
public interface ILipSyncLatency
{
    /// <summary>Milliseconds added to every viseme time: positive = mouth later, negative = earlier. Clamped to -125..+45, default 0.</summary>
    double LatencyCompensationMs { get; set; }
}

/// <summary>The latency compensation range (ITU-R BT.1359 style detectability window: audio at most 45 ms ahead, 125 ms behind).</summary>
public static class LipSyncLatency
{
    public const double MinMs = -125, MaxMs = 45;
    public static double Clamp(double ms) => double.IsFinite(ms) ? Math.Clamp(ms, MinMs, MaxMs) : 0;
}
