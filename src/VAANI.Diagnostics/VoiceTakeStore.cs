// Support-mode audio: the last MaxTakes utterances as 16 kHz mono 16-bit WAV files. Nothing is kept while support mode is OFF
// (Save returns null), and PurgeWhenOff removes leftovers at start-up when support mode ran out. Never throws.
using System.Globalization;
using System.Text;

namespace VAANI.Diagnostics;

public sealed class VoiceTakeStore : IVoiceTakeStore
{
    public const int SampleRate = 16000;
    private readonly string _dir;
    private readonly object _gate = new();
    private int _seq;

    /// <summary>The process store under <see cref="DiagnosticsPaths.VoiceTakes"/> (resolved at first use).</summary>
    public static VoiceTakeStore Default { get; } = new();

    public VoiceTakeStore(string? directory = null, int maxTakes = 20)
    {
        _dir = directory is null ? DiagnosticsPaths.VoiceTakes : Path.GetFullPath(directory);
        MaxTakes = Math.Max(1, maxTakes);
    }

    public int MaxTakes { get; }
    public string Directory => _dir;

    public string? Save(ReadOnlySpan<short> pcm16kMono, string? turnId)
    {
        try
        {
            if (!SupportMode.IsOn || pcm16kMono.Length == 0) return null;
            var safeTurn = Sanitize(turnId);
            var name = "take-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)
                + "-" + Interlocked.Increment(ref _seq).ToString(CultureInfo.InvariantCulture) + (safeTurn.Length > 0 ? "-" + safeTurn : "") + ".wav";
            var bytes = WavBytes(pcm16kMono);
            lock (_gate)
            {
                System.IO.Directory.CreateDirectory(_dir);
                File.WriteAllBytes(Path.Combine(_dir, name), bytes);
                Prune();
            }
            return name;
        }
        catch (Exception e)
        {
            VaaniLog.Warn("voice.take_failed", new { error = e.GetType().Name }, e);
            return null;
        }
    }

    public IReadOnlyList<string> List()
    {
        try
        {
            if (!System.IO.Directory.Exists(_dir)) return Array.Empty<string>();
            return new DirectoryInfo(_dir).GetFiles("take-*.wav").OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => f.Name).ToList();
        }
        catch (Exception) { return Array.Empty<string>(); }
    }

    public void DeleteAll()
    {
        try { lock (_gate) foreach (var n in List()) { try { File.Delete(Path.Combine(_dir, n)); } catch (Exception) { } } }
        catch (Exception) { }
    }

    /// <summary>Deletes every take when support mode is OFF (called at start-up and when the person switches it off).</summary>
    public void PurgeWhenOff() { if (!SupportMode.IsOn) DeleteAll(); }

    private void Prune()
    {
        var all = List();
        for (var i = 0; i < all.Count - MaxTakes; i++) { try { File.Delete(Path.Combine(_dir, all[i])); } catch (Exception) { } }
    }

    private static string Sanitize(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "";
        var sb = new StringBuilder();
        foreach (var c in id) if (char.IsAsciiLetterOrDigit(c) || c == '-') sb.Append(c);
        return sb.Length > 24 ? sb.ToString(0, 24) : sb.ToString();
    }

    /// <summary>16 kHz mono 16-bit PCM WAV (44-byte header).</summary>
    public static byte[] WavBytes(ReadOnlySpan<short> pcm)
    {
        var data = pcm.Length * 2;
        var b = new byte[44 + data];
        void W(int at, string t) { for (var i = 0; i < t.Length; i++) b[at + i] = (byte)t[i]; }
        void I(int at, int v) => BitConverter.GetBytes(v).CopyTo(b, at);
        void H(int at, short v) => BitConverter.GetBytes(v).CopyTo(b, at);
        W(0, "RIFF"); I(4, 36 + data); W(8, "WAVE"); W(12, "fmt "); I(16, 16); H(20, 1); H(22, 1);
        I(24, SampleRate); I(28, SampleRate * 2); H(32, 2); H(34, 16); W(36, "data"); I(40, data);
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm).CopyTo(b.AsSpan(44));
        return b;
    }
}
