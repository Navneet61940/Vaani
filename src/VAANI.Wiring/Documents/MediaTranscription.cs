// Owner 2026-12-15 ("Vaani can locally understand all files"): the spoken words of an audio / video FILE, offline. Windows Media Foundation (through
// NAudio) decodes the file's audio track (mp3, m4a, aac, wma, wav, flac, mp4, mov, wmv, avi, mkv ... whatever codecs Windows has), it is mixed to mono and
// resampled to 16 kHz, and Vaani's own Whisper model (the one the microphone uses; never downloaded) turns it into text with automatic language
// detection. The picture track of a video is not understood (said honestly by DocumentText). No length cap: the whole track is transcribed.
using VAANI.Native.Stt;
using VAANI.Storage;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace VAANI.Wiring.Documents;

public static class MediaTranscription
{
    public const int SampleRate = 16000;

    /// <summary>The file's audio as 16 kHz mono float samples (throws when Windows cannot decode it).</summary>
    public static float[] DecodeTo16kMono(string path, CancellationToken ct = default)
    {
        using var reader = new MediaFoundationReader(path);
        ISampleProvider src = reader.ToSampleProvider();
        if (src.WaveFormat.Channels > 1) src = new DownmixToMono(src);
        if (src.WaveFormat.SampleRate != SampleRate) src = new WdlResamplingSampleProvider(src, SampleRate);
        var all = new List<float>();
        var buf = new float[SampleRate * 4];
        int n;
        while ((n = src.Read(buf.AsSpan())) > 0)
        {
            ct.ThrowIfCancellationRequested();
            all.AddRange(new ArraySegment<float>(buf, 0, n));
        }
        return all.ToArray();
    }

    /// <summary>The transcriber DocumentText.MediaTranscriber uses: decode, then Whisper with automatic language detection and no wake-word prompt.</summary>
    public static Func<string, CancellationToken, Task<MediaText>> For(WhisperNetTranscriber whisper) => async (path, ct) =>
    {
        if (whisper.ModelMissingReason() is { } missing) return new MediaText(null, "audio / video: Vaani's speech model is not installed (" + missing + ")");
        float[] samples;
        try { samples = await Task.Run(() => DecodeTo16kMono(path, ct), ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new MediaText(null, "audio / video: Windows could not decode its sound (" + ex.GetType().Name + ": " + ex.Message + ")"); }
        if (samples.Length == 0) return new MediaText(null, "audio / video: the file has no sound track");
        var r = await whisper.TranscribeSamplesAsync(samples, WhisperNetTranscriber.LabAutoDetectTag, new WhisperDecodeOptions(), ct).ConfigureAwait(false);
        return r.Succeeded && !string.IsNullOrWhiteSpace(r.Transcript) ? new MediaText(r.Transcript, null) : new MediaText(null, "audio / video: " + (r.Error ?? "no speech was recognised"));
    };

    /// <summary>Averages all channels into one.</summary>
    private sealed class DownmixToMono(ISampleProvider source) : ISampleProvider
    {
        private readonly int _ch = source.WaveFormat.Channels;
        private float[] _buf = Array.Empty<float>();
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);

        public int Read(Span<float> buffer)
        {
            var need = buffer.Length * _ch;
            if (_buf.Length < need) _buf = new float[need];
            var got = source.Read(_buf.AsSpan(0, need));
            var frames = got / _ch;
            for (var i = 0; i < frames; i++)
            {
                float sum = 0;
                for (var c = 0; c < _ch; c++) sum += _buf[i * _ch + c];
                buffer[i] = sum / _ch;
            }
            return frames;
        }
    }
}
