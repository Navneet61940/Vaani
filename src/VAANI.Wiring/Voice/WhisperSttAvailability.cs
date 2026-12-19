// Adapter: the native Whisper preflight (VAANI.Native.Stt.WhisperNetTranscriber.Probe) as the Wiring-side ISttAvailability.
// VAANI.Native cannot reference VAANI.Wiring, so it has its own SttProbe type; the cause text is passed through unchanged.
using VAANI.Native.Stt;

namespace VAANI.Wiring.Voice;

public sealed class WhisperSttAvailability : ISttAvailability
{
    private readonly WhisperNetTranscriber _t;
    public WhisperSttAvailability(WhisperNetTranscriber transcriber) => _t = transcriber ?? throw new ArgumentNullException(nameof(transcriber));

    public SttAvailability Availability => Map(_t.Probe());
    public SttAvailability Recheck() => Map(_t.Recheck());

    internal static SttAvailability Map(SttProbe p) => new(p.Kind switch
    {
        SttProbeKind.Installed => SttAvailabilityKind.Installed,
        SttProbeKind.NotConfigured => SttAvailabilityKind.NotConfigured,
        SttProbeKind.ModelMissing => SttAvailabilityKind.ModelMissing,
        SttProbeKind.ModelInvalid => SttAvailabilityKind.ModelInvalid,
        _ => SttAvailabilityKind.RuntimeMissing,
    }, p.Reason, p.ModelPath);
}
