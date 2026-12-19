// Native WAV reader: RIFF/WAVE (PCM 8/16/24/32-bit, IEEE float 32-bit) -> mono float [-1,1] -> 16 kHz (the rate Whisper needs).
// Resampling is linear interpolation with a box pre-average when downsampling by more than 2x (adequate for speech; not studio grade).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Native.Stt;

public sealed record WavInfo(int SampleRate, int Channels, int BitsPerSample, bool IsFloat, int FrameCount);

public sealed class WavFormatException : Exception
{
    public WavFormatException(string message) : base(message) { }
}

public static class WavAudio
{
    public const int WhisperSampleRate = 16000;

    /// <summary>Decodes WAV bytes to mono float samples at the source rate.</summary>
    public static float[] DecodeMono(byte[] wav, out WavInfo info)
    {
        if (wav is null || wav.Length < 44) throw new WavFormatException("not a WAV file: too short");
        if (!Tag(wav, 0, "RIFF") || !Tag(wav, 8, "WAVE")) throw new WavFormatException("not a WAV file: missing RIFF/WAVE header");
        int pos = 12;
        int fmtTag = 0, channels = 0, rate = 0, bits = 0;
        int dataOff = -1, dataLen = 0;
        while (pos + 8 <= wav.Length)
        {
            int size = BitConverter.ToInt32(wav, pos + 4);
            int body = pos + 8;
            if (size < 0) throw new WavFormatException("corrupt WAV chunk size");
            if (Tag(wav, pos, "fmt "))
            {
                if (size < 16 || body + 16 > wav.Length) throw new WavFormatException("fmt chunk truncated");
                fmtTag = BitConverter.ToUInt16(wav, body);
                channels = BitConverter.ToUInt16(wav, body + 2);
                rate = BitConverter.ToInt32(wav, body + 4);
                bits = BitConverter.ToUInt16(wav, body + 14);
                if (fmtTag == 0xFFFE && size >= 26) fmtTag = BitConverter.ToUInt16(wav, body + 24); // WAVE_FORMAT_EXTENSIBLE sub-format
            }
            else if (Tag(wav, pos, "data"))
            {
                dataOff = body;
                dataLen = Math.Min(size, wav.Length - body); // tolerate streaming writers that leave a wrong size
                break;
            }
            pos = body + size + (size & 1);
        }
        if (channels <= 0 || rate <= 0) throw new WavFormatException("WAV has no fmt chunk");
        if (dataOff < 0) throw new WavFormatException("WAV has no data chunk");
        bool isFloat = fmtTag == 3;
        if (fmtTag != 1 && fmtTag != 3) throw new WavFormatException($"unsupported WAV encoding tag {fmtTag} (need PCM or IEEE float)");
        if (!(isFloat ? bits == 32 : bits is 8 or 16 or 24 or 32)) throw new WavFormatException($"unsupported WAV bit depth {bits}");

        int bytesPer = bits / 8;
        int frames = dataLen / (bytesPer * channels);
        var mono = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            double acc = 0;
            for (int c = 0; c < channels; c++)
            {
                int o = dataOff + (f * channels + c) * bytesPer;
                acc += bits switch
                {
                    8 => (wav[o] - 128) / 128.0,
                    16 => BitConverter.ToInt16(wav, o) / 32768.0,
                    24 => (((wav[o + 2] << 24) | (wav[o + 1] << 16) | (wav[o] << 8)) >> 8) / 8388608.0,
                    _ => isFloat ? BitConverter.ToSingle(wav, o) : BitConverter.ToInt32(wav, o) / 2147483648.0,
                };
            }
            mono[f] = (float)(acc / channels);
        }
        info = new WavInfo(rate, channels, bits, isFloat, frames);
        return mono;
    }

    /// <summary>Resamples mono audio to <paramref name="targetRate"/>.</summary>
    public static float[] Resample(float[] src, int srcRate, int targetRate = WhisperSampleRate)
    {
        if (srcRate <= 0 || targetRate <= 0) throw new ArgumentOutOfRangeException(nameof(srcRate));
        if (srcRate == targetRate || src.Length == 0) return (float[])src.Clone();
        double ratio = (double)srcRate / targetRate;
        int outLen = (int)Math.Floor(src.Length / ratio);
        var dst = new float[outLen];
        int half = ratio > 2 ? (int)(ratio / 2) : 0;
        for (int i = 0; i < outLen; i++)
        {
            double p = i * ratio;
            if (half > 0)
            {
                int c = (int)p, a = Math.Max(0, c - half), b = Math.Min(src.Length - 1, c + half);
                double s = 0; for (int k = a; k <= b; k++) s += src[k];
                dst[i] = (float)(s / (b - a + 1));
            }
            else
            {
                int i0 = (int)p; int i1 = Math.Min(i0 + 1, src.Length - 1);
                double fr = p - i0;
                dst[i] = (float)(src[i0] * (1 - fr) + src[i1] * fr);
            }
        }
        return dst;
    }

    /// <summary>WAV bytes -> 16 kHz mono float.</summary>
    public static float[] ToWhisperInput(byte[] wav, out WavInfo info)
        => Resample(DecodeMono(wav, out info), info.SampleRate, WhisperSampleRate);

    /// <summary>Builds a 16-bit mono PCM WAV (used by self-tests and helpers).</summary>
    public static byte[] EncodePcm16(float[] mono, int sampleRate, int channels = 1)
    {
        int dataLen = mono.Length * 2;
        using var ms = new MemoryStream(44 + dataLen);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray()); w.Write(36 + dataLen); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)channels);
        w.Write(sampleRate); w.Write(sampleRate * 2 * channels); w.Write((short)(2 * channels)); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(dataLen);
        foreach (var s in mono) w.Write((short)Math.Clamp((int)Math.Round(s * 32767.0), -32768, 32767));
        w.Flush();
        return ms.ToArray();
    }

    private static bool Tag(byte[] b, int off, string t)
        => off + 4 <= b.Length && b[off] == t[0] && b[off + 1] == t[1] && b[off + 2] == t[2] && b[off + 3] == t[3];
}
