using System.Security.Cryptography;

namespace VAANI.Voice;

public sealed record VoiceprintProfile(
    string UserId,
    string DisplayName,
    double[] Embedding,
    double BaselinePitchHz,
    int SampleCount,
    IReadOnlyList<string> EnrolledAudioHashes,
    DateTimeOffset EnrolledAtUtc);

public sealed record SpeakerVerificationResult(
    bool IsAuthorized,
    double SimilarityScore,
    double Threshold,
    string Classification, // Authorized | UnauthorizedSpeaker | BackgroundNoise | PlaybackSuspected | NotEnrolled
    double RmsEnergy,
    double SpectralFlatness,
    double EstimatedPitchHz,
    string Reason);

/// <summary>
/// Local-only acoustic voiceprint enrollment and speaker verification engine.
/// Extracts a 20-dimensional harmonic/formant/pitch acoustic embedding directly from PCM audio
/// without uploading any biometric data. Includes noise-floor and replay-playback heuristics.
/// </summary>
public sealed class SpeakerVerificationService
{
    /// <summary>
    /// Honest biometric trade-off notice: local acoustic speaker verification reduces accidental
    /// activations from other voices in the room, but cannot guarantee zero false accepts (FAR)
    /// or zero false rejects (FRR) under severe noise or high-fidelity spoofing. Always pair
    /// Level 4 (Sensitive) operations with explicit UI confirmation and optional secondary PIN.
    /// </summary>
    public const string HonestBiometricNotice =
        "Local acoustic speaker verification is a privacy & room-isolation gate, not a perfect biometric lock. " +
        "Higher thresholds lower False Accept Rate (FAR) but increase False Reject Rate (FRR). " +
        "Use Level 4 explicit confirmation + secondary PIN for sensitive actions.";

    private static readonly double[] BandFrequenciesHz =
    [
        100, 150, 220, 320, 450, 620, 850, 1150,
        1500, 1950, 2500, 3100, 3800, 4600, 5600, 6800
    ];

    private readonly object _sync = new();
    private VoiceprintProfile? _enrolledProfile;
    private readonly HashSet<string> _recentUtteranceHashes = new(StringComparer.Ordinal);
    private double _verificationThreshold = 0.84;

    public bool IsEnrolled
    {
        get { lock (_sync) return _enrolledProfile is not null; }
    }

    public double VerificationThreshold
    {
        get { lock (_sync) return _verificationThreshold; }
        set { lock (_sync) _verificationThreshold = Math.Clamp(value, 0.55, 0.98); }
    }

    public VoiceprintProfile? GetEnrolledProfile()
    {
        lock (_sync) return _enrolledProfile;
    }

    public void LoadProfile(VoiceprintProfile? profile)
    {
        lock (_sync)
        {
            _enrolledProfile = profile;
            _recentUtteranceHashes.Clear();
            if (profile?.EnrolledAudioHashes is not null)
            {
                foreach (var h in profile.EnrolledAudioHashes) _recentUtteranceHashes.Add(h);
            }
        }
    }

    public void ClearEnrollment()
    {
        lock (_sync)
        {
            _enrolledProfile = null;
            _recentUtteranceHashes.Clear();
        }
    }

    public VoiceprintProfile EnrollFromSamples(
        string userId,
        string displayName,
        IReadOnlyList<float[]> pcmSamples,
        int sampleRate = 16000)
    {
        if (pcmSamples is null || pcmSamples.Count == 0)
            throw new ArgumentException("At least one audio sample is required for voiceprint enrollment.", nameof(pcmSamples));

        var embeddings = new List<double[]>();
        var pitches = new List<double>();
        var hashes = new List<string>();

        foreach (var sample in pcmSamples)
        {
            if (sample is null || sample.Length < 256) continue;
            var feat = ExtractFeatures(sample, sampleRate);
            if (feat.RmsEnergy < 0.015 || feat.SpectralFlatness > 0.72) continue;
            embeddings.Add(feat.Embedding);
            pitches.Add(feat.PitchHz);
            hashes.Add(ComputeQuantizedAudioHash(sample));
        }

        if (embeddings.Count == 0)
            throw new InvalidOperationException("No valid speech samples found (audio was silent or pure background noise).");

        var dim = embeddings[0].Length;
        var centroid = new double[dim];
        foreach (var vec in embeddings)
        {
            for (int i = 0; i < dim; i++) centroid[i] += vec[i];
        }
        for (int i = 0; i < dim; i++) centroid[i] /= embeddings.Count;
        NormalizeInPlace(centroid);

        var avgPitch = pitches.Average();
        var profile = new VoiceprintProfile(
            userId,
            string.IsNullOrWhiteSpace(displayName) ? "Authorized User" : displayName.Trim(),
            centroid,
            Math.Round(avgPitch, 1),
            embeddings.Count,
            hashes,
            DateTimeOffset.UtcNow);

        LoadProfile(profile);
        return profile;
    }

    public SpeakerVerificationResult Verify(ReadOnlySpan<float> pcm, int sampleRate = 16000)
    {
        VoiceprintProfile? profile;
        double threshold;
        lock (_sync)
        {
            profile = _enrolledProfile;
            threshold = _verificationThreshold;
        }

        if (profile is null)
        {
            return new SpeakerVerificationResult(
                IsAuthorized: true,
                SimilarityScore: 1.0,
                Threshold: threshold,
                Classification: "NotEnrolled",
                RmsEnergy: 0,
                SpectralFlatness: 0,
                EstimatedPitchHz: 0,
                Reason: "No voiceprint enrolled yet; speaker gate bypassed until enrollment.");
        }

        if (pcm.Length < 256)
        {
            return new SpeakerVerificationResult(
                false, 0, threshold, "BackgroundNoise", 0, 1.0, 0,
                "Audio capture too short for speaker verification.");
        }

        var feat = ExtractFeatures(pcm, sampleRate);

        // 1. Background noise / silence rejection (broadband noise has high flatness or high ZCR > 0.35)
        if (feat.RmsEnergy < 0.015 || feat.SpectralFlatness > 0.60 || feat.ZeroCrossingRate > 0.35)
        {
            return new SpeakerVerificationResult(
                false, 0, threshold, "BackgroundNoise",
                Math.Round(feat.RmsEnergy, 4), Math.Round(feat.SpectralFlatness, 4), Math.Round(feat.PitchHz, 1),
                $"Rejected as background noise or silence (RMS={feat.RmsEnergy:F3}, flatness={feat.SpectralFlatness:F2}, ZCR={feat.ZeroCrossingRate:F2}).");
        }

        // 2. Recorded voice playback / replay rejection
        var audioHash = ComputeQuantizedAudioHash(pcm);
        bool isExactReplay;
        lock (_sync)
        {
            isExactReplay = _recentUtteranceHashes.Contains(audioHash);
        }

        // Detect either exact replay of an enrolled/prior recording OR severe band-limited / flat-envelope speaker playback
        bool isBandLimitedPlayback = feat.HighBandEnergyRatio < 0.015 && feat.TemporalModulation < 0.08;
        if (isExactReplay || isBandLimitedPlayback)
        {
            var detail = isExactReplay
                ? "Exact replay of previously recorded/enrolled audio detected."
                : $"Band-limited / flat-envelope recorded playback suspected (highBand={feat.HighBandEnergyRatio:F4}, mod={feat.TemporalModulation:F4}).";
            return new SpeakerVerificationResult(
                false, 0, threshold, "PlaybackSuspected",
                Math.Round(feat.RmsEnergy, 4), Math.Round(feat.SpectralFlatness, 4), Math.Round(feat.PitchHz, 1),
                detail);
        }

        // 3. Cosine similarity + fundamental pitch proximity
        var cosine = CosineSimilarity(profile.Embedding, feat.Embedding);
        var pitchDiffRatio = profile.BaselinePitchHz > 0
            ? Math.Abs(feat.PitchHz - profile.BaselinePitchHz) / profile.BaselinePitchHz
            : 0;
        var adjustedScore = Math.Clamp(cosine - Math.Max(0, pitchDiffRatio - 0.18) * 0.45, 0, 1);

        if (adjustedScore >= threshold)
        {
            lock (_sync)
            {
                _recentUtteranceHashes.Add(audioHash);
                if (_recentUtteranceHashes.Count > 64) _recentUtteranceHashes.Clear();
            }
            return new SpeakerVerificationResult(
                true, Math.Round(adjustedScore, 4), threshold, "Authorized",
                Math.Round(feat.RmsEnergy, 4), Math.Round(feat.SpectralFlatness, 4), Math.Round(feat.PitchHz, 1),
                $"Authorized speaker '{profile.DisplayName}' verified (score {adjustedScore:F3} >= {threshold:F2}).");
        }

        return new SpeakerVerificationResult(
            false, Math.Round(adjustedScore, 4), threshold, "UnauthorizedSpeaker",
            Math.Round(feat.RmsEnergy, 4), Math.Round(feat.SpectralFlatness, 4), Math.Round(feat.PitchHz, 1),
            $"Rejected unauthorized speaker (score {adjustedScore:F3} < {threshold:F2}, pitch {feat.PitchHz:F0}Hz vs {profile.BaselinePitchHz:F0}Hz).");
    }

    public sealed record AcousticFeatures(
        double[] Embedding,
        double RmsEnergy,
        double SpectralFlatness,
        double PitchHz,
        double HighBandEnergyRatio,
        double TemporalModulation,
        double ZeroCrossingRate);

    public static AcousticFeatures ExtractFeatures(ReadOnlySpan<float> pcm, int sampleRate)
    {
        int n = Math.Min(pcm.Length, sampleRate * 2); // Up to 2s window
        double sumSq = 0;
        int zc = 0;
        for (int i = 0; i < n; i++)
        {
            double s = pcm[i];
            sumSq += s * s;
            if (i > 0 && ((pcm[i - 1] >= 0 && pcm[i] < 0) || (pcm[i - 1] < 0 && pcm[i] >= 0))) zc++;
        }
        double rms = Math.Sqrt(sumSq / n);
        double zcr = (double)zc / Math.Max(1, n - 1);

        // Compute 16 short-time Hann-windowed spectral band energies (256-sample frames, 62.5Hz resolution)
        var bandPowers = new double[BandFrequenciesHz.Length];
        double totalPower = 1e-12;
        double logSum = 0;
        double weightedFreq = 0;

        for (int b = 0; b < BandFrequenciesHz.Length; b++)
        {
            double f = BandFrequenciesHz[b];
            double p = ComputeFrameAveragedBandPower(pcm[..n], f, sampleRate);
            bandPowers[b] = p;
            totalPower += p;
            logSum += Math.Log(p + 1e-12);
            weightedFreq += p * f;
        }

        double geoMean = Math.Exp(logSum / BandFrequenciesHz.Length);
        double arithMean = totalPower / BandFrequenciesHz.Length;
        double spectralFlatness = Math.Clamp(geoMean / Math.Max(arithMean, 1e-12), 0, 1);
        double centroidNorm = Math.Clamp((weightedFreq / totalPower) / 4000.0, 0, 1);

        // High-frequency energy ratio (bands >= 3800 Hz) for playback cutoff detection
        double highPower = 0;
        for (int b = 12; b < BandFrequenciesHz.Length; b++) highPower += bandPowers[b];
        double highBandRatio = highPower / totalPower;

        // Temporal envelope modulation across 8 sub-frames
        int frameLen = Math.Max(32, n / 8);
        var frameRms = new double[8];
        for (int f = 0; f < 8; f++)
        {
            int start = Math.Min(f * frameLen, Math.Max(0, n - frameLen));
            double fSq = 0;
            for (int i = 0; i < frameLen && start + i < n; i++) fSq += pcm[start + i] * pcm[start + i];
            frameRms[f] = Math.Sqrt(fSq / frameLen);
        }
        double meanFrameRms = frameRms.Average();
        double temporalMod = Math.Sqrt(frameRms.Select(v => (v - meanFrameRms) * (v - meanFrameRms)).Average()) / Math.Max(meanFrameRms, 1e-6);

        // Fundamental pitch estimate via autocorrelation (75 Hz - 350 Hz)
        double pitchHz = EstimatePitchHz(pcm[..Math.Min(n, 4096)], sampleRate);
        double pitchNorm = Math.Clamp((pitchHz - 70.0) / 300.0, 0, 1);

        var emb = new double[20];
        for (int b = 0; b < 16; b++)
        {
            emb[b] = Math.Log10(1.0 + (bandPowers[b] / totalPower) * 100.0);
        }
        emb[16] = pitchNorm * 2.0;
        emb[17] = Math.Clamp(zcr * 5.0, 0, 2.0);
        emb[18] = centroidNorm * 1.5;
        emb[19] = Math.Clamp(temporalMod, 0, 1.5);
        NormalizeInPlace(emb);

        return new AcousticFeatures(emb, rms, spectralFlatness, pitchHz, highBandRatio, temporalMod, zcr);
    }

    private static double ComputeFrameAveragedBandPower(ReadOnlySpan<float> samples, double targetFreq, int sampleRate)
    {
        const int frameSize = 256;
        const int hop = 256;
        if (samples.Length < frameSize) return ComputeGoertzelPowerHann(samples, targetFreq, sampleRate);

        double sum = 0;
        int frames = 0;
        for (int start = 0; start + frameSize <= samples.Length && frames < 32; start += hop)
        {
            sum += ComputeGoertzelPowerHann(samples.Slice(start, frameSize), targetFreq, sampleRate);
            frames++;
        }
        return frames > 0 ? sum / frames : 0;
    }

    private static double ComputeGoertzelPowerHann(ReadOnlySpan<float> samples, double targetFreq, int sampleRate)
    {
        int n = samples.Length;
        double omega = 2.0 * Math.PI * targetFreq / sampleRate;
        double coeff = 2.0 * Math.Cos(omega);
        double sPrev = 0, sPrev2 = 0;
        double invNm1 = n > 1 ? 1.0 / (n - 1) : 1.0;
        for (int i = 0; i < n; i++)
        {
            double hann = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i * invNm1));
            double s = samples[i] * hann + coeff * sPrev - sPrev2;
            sPrev2 = sPrev;
            sPrev = s;
        }
        double power = sPrev2 * sPrev2 + sPrev * sPrev - coeff * sPrev * sPrev2;
        return Math.Max(0, power / (n * (double)n));
    }

    private static double EstimatePitchHz(ReadOnlySpan<float> samples, int sampleRate)
    {
        int minLag = Math.Max(1, sampleRate / 350);
        int maxLag = Math.Min(samples.Length / 2, sampleRate / 75);
        if (maxLag <= minLag) return 150.0;

        int bestLag = minLag;
        double bestCorr = double.MinValue;
        for (int lag = minLag; lag <= maxLag; lag++)
        {
            double corr = 0;
            int limit = samples.Length - lag;
            for (int i = 0; i < limit; i++) corr += samples[i] * samples[i + lag];
            if (corr > bestCorr)
            {
                bestCorr = corr;
                bestLag = lag;
            }
        }
        return (double)sampleRate / bestLag;
    }

    private static string ComputeQuantizedAudioHash(ReadOnlySpan<float> pcm)
    {
        // Quantize first 2048 samples to 8-bit buckets so exact/near-exact replays hash identically
        int len = Math.Min(pcm.Length, 2048);
        var buf = new byte[len];
        for (int i = 0; i < len; i++)
        {
            var clamped = Math.Clamp(pcm[i], -1f, 1f);
            buf[i] = (byte)Math.Round((clamped + 1f) * 32f);
        }
        return Convert.ToHexString(SHA256.HashData(buf));
    }

    private static void NormalizeInPlace(double[] vec)
    {
        double norm = Math.Sqrt(vec.Sum(v => v * v));
        if (norm <= 1e-12) return;
        for (int i = 0; i < vec.Length; i++) vec[i] /= norm;
    }

    private static double CosineSimilarity(double[] a, double[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < n; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        var denom = Math.Sqrt(na) * Math.Sqrt(nb);
        return denom > 1e-12 ? Math.Clamp(dot / denom, 0, 1) : 0;
    }
}
