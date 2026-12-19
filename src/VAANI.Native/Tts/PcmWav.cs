using System.IO;
namespace VAANI.Native.Tts;

/// <summary>Minimal RIFF/WAVE 16-bit PCM reader (pure).</summary>
public sealed record PcmWavData(int SampleRate, int Channels, short[] Samples)
{
    public double Seconds => SampleRate == 0 || Channels == 0 ? 0 : (double)Samples.Length / Channels / SampleRate;

    public static PcmWavData? TryParse(byte[] wav)
    {
        if (wav is null || wav.Length < 44) return null;
        if (!(wav[0] == 'R' && wav[1] == 'I' && wav[2] == 'F' && wav[3] == 'F')) return null;
        int pos = 12, rate = 0, ch = 0, bits = 0;
        while (pos + 8 <= wav.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
            int size = BitConverter.ToInt32(wav, pos + 4);
            int body = pos + 8;
            if (id == "fmt " && body + 16 <= wav.Length)
            {
                if (BitConverter.ToInt16(wav, body) != 1) return null; // PCM only
                ch = BitConverter.ToInt16(wav, body + 2);
                rate = BitConverter.ToInt32(wav, body + 4);
                bits = BitConverter.ToInt16(wav, body + 14);
            }
            else if (id == "data")
            {
                if (bits != 16 || ch < 1 || rate < 1) return null;
                int len = size < 0 || body + size > wav.Length ? wav.Length - body : size;
                var s = new short[len / 2];
                Buffer.BlockCopy(wav, body, s, 0, s.Length * 2);
                return new PcmWavData(rate, ch, s);
            }
            if (size < 0) return null;
            pos = body + size + (size & 1);
        }
        return null;
    }

    public static byte[] Build(short[] samples, int sampleRate, int channels = 1)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataLen = samples.Length * 2;
        w.Write("RIFF"u8.ToArray()); w.Write(36 + dataLen); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)channels);
        w.Write(sampleRate); w.Write(sampleRate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(dataLen);
        var b = new byte[dataLen]; Buffer.BlockCopy(samples, 0, b, 0, dataLen); w.Write(b);
        w.Flush();
        return ms.ToArray();
    }
}
