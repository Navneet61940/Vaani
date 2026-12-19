namespace VAANI.Native.Tts;

/// <summary>
/// Amplitude envelope from PCM (pure). This is an ENVELOPE, not visemes: there is no phoneme data in the
/// synthesised audio, so events are labelled TtsTimingKind.Envelope.
/// </summary>
public static class PcmEnvelope
{
    public static IReadOnlyList<TtsTimingEvent> Compute(PcmWavData pcm, int frameMs = 40, double silenceFloor = 0.02)
    {
        var list = new List<TtsTimingEvent>();
        if (pcm.Samples.Length == 0) return list;
        int frame = Math.Max(1, pcm.SampleRate * frameMs / 1000) * pcm.Channels;
        var rms = new List<double>();
        for (int i = 0; i < pcm.Samples.Length; i += frame)
        {
            int end = Math.Min(pcm.Samples.Length, i + frame);
            double sum = 0;
            for (int j = i; j < end; j++) { double v = pcm.Samples[j] / 32768.0; sum += v * v; }
            rms.Add(Math.Sqrt(sum / Math.Max(1, end - i)));
        }
        double peak = rms.Max();
        double frameSec = frameMs / 1000.0;
        for (int k = 0; k < rms.Count; k++)
        {
            float w = peak <= 1e-6 ? 0f : (float)Math.Clamp(rms[k] / peak, 0, 1);
            if (w < silenceFloor) w = 0f;
            list.Add(new TtsTimingEvent(TtsTimingKind.Envelope, "envelope", w, k * frameSec, frameSec));
        }
        return list;
    }
}
