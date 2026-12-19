// The Piper speech engine: one piper.exe process per utterance (text on stdin as UTF-8, one line; --output_file to a temp WAV; 16-bit mono PCM,
// 22,050 Hz for the medium voices). No network is used: piper.exe and the voice model are local files (PiperLocator). Cancelling kills the process
// (and its child tree) at once, so stop / barge-in / pause keep working like for the Windows voice. The WAV is returned as <see cref="SynthOutput"/>
// and played through the same IWavPlayer path as every other engine; Piper gives no viseme data, so lip-sync is the labelled loudness envelope.
using System.Diagnostics;
using System.IO;
using System.Text;

namespace VAANI.Native.Tts;

/// <summary>One piper.exe run: the program, its arguments, the text for stdin and the WAV it must write.</summary>
public sealed record PiperRunSpec(string Exe, string WorkingDirectory, IReadOnlyList<string> Args, string Text, string OutputFile);

public sealed record PiperRunResult(int ExitCode, string StdErr);

/// <summary>Starts piper.exe. Tests give a fake (no process); production uses <see cref="PiperProcessRunner"/>.</summary>
public interface IPiperProcessRunner
{
    /// <summary>Runs to completion. When <paramref name="ct"/> is cancelled the process is killed and an OperationCanceledException is thrown.</summary>
    Task<PiperRunResult> RunAsync(PiperRunSpec spec, CancellationToken ct);
}

public sealed class PiperProcessRunner : IPiperProcessRunner
{
    public async Task<PiperRunResult> RunAsync(PiperRunSpec spec, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(spec.Exe)
        {
            WorkingDirectory = spec.WorkingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in spec.Args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        if (!p.Start()) throw new InvalidOperationException("piper.exe did not start");
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch (Exception) { /* already gone */ } });
        var err = p.StandardError.ReadToEndAsync();
        var outp = p.StandardOutput.ReadToEndAsync();   // drained so a full pipe never blocks piper
        try
        {
            await p.StandardInput.WriteLineAsync(spec.Text).ConfigureAwait(false);
            p.StandardInput.Close();
        }
        catch (IOException) { /* piper exited early: its exit code and stderr say why */ }
        await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        _ = await outp.ConfigureAwait(false);
        return new PiperRunResult(p.ExitCode, await err.ConfigureAwait(false));
    }
}

public sealed class PiperEngine
{
    private readonly PiperLocation _where;
    private readonly IPiperProcessRunner _runner;
    private readonly string _tempDir;

    public PiperEngine(PiperLocation where, IPiperProcessRunner? runner = null, string? tempDir = null)
    {
        _where = where ?? throw new ArgumentNullException(nameof(where));
        _runner = runner ?? new PiperProcessRunner();
        _tempDir = tempDir ?? Path.Combine(Path.GetTempPath(), "vaani-piper");
    }

    public PiperLocation Location => _where;

    /// <summary>The text Piper reads: one line (a line break would end the utterance), no control characters. Empty after cleaning = nothing to speak.</summary>
    public static string PrepareText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        var lastSpace = false;
        foreach (var c in text)
        {
            var ch = char.IsControl(c) || c == '\u2028' || c == '\u2029' ? ' ' : c;
            if (char.IsWhiteSpace(ch)) { if (!lastSpace) sb.Append(' '); lastSpace = true; }
            else { sb.Append(ch); lastSpace = false; }
        }
        return sb.ToString().Trim();
    }

    /// <summary>The command line: model, config, the output file and the speaking rate as length scale (1 / rate, clamped 0.5..2).</summary>
    public IReadOnlyList<string> BuildArgs(string outputFile, double rate)
    {
        var scale = rate > 0.01 ? 1.0 / rate : 1.0;
        scale = Math.Clamp(scale, 0.5, 2.0);
        return new[]
        {
            "--model", _where.ModelPath!, "--config", _where.ConfigPath!, "--output_file", outputFile,
            "--length_scale", scale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    /// <summary>Synthesises <paramref name="text"/> to a WAV. Throws <see cref="PiperException"/> on a failure (typed, with the reason) and
    /// OperationCanceledException when cancelled (the process is killed first). No network.</summary>
    public async Task<SynthOutput> SynthesizeAsync(string text, double rate, CancellationToken ct)
    {
        if (!_where.Available) throw new PiperException(PiperFailure.NotInstalled, _where.Reason);
        var line = PrepareText(text);
        if (line.Length == 0) throw new PiperException(PiperFailure.EmptyText, "nothing to speak");
        Directory.CreateDirectory(_tempDir);
        var wav = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var spec = new PiperRunSpec(_where.ExePath!, Path.GetDirectoryName(_where.ExePath!)!, BuildArgs(wav, rate), line, wav);
            PiperRunResult r;
            try { r = await _runner.RunAsync(spec, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { throw new PiperException(PiperFailure.StartFailed, "piper.exe could not be started (" + ex.GetType().Name + ")"); }
            if (r.ExitCode != 0)
                throw new PiperException(PiperFailure.ExitCode, "piper.exe stopped with exit code " + r.ExitCode + (string.IsNullOrWhiteSpace(r.StdErr) ? "" : ": " + Clip(r.StdErr)));
            if (!File.Exists(wav)) throw new PiperException(PiperFailure.NoAudio, "piper.exe wrote no audio file");
            var bytes = await File.ReadAllBytesAsync(wav, ct).ConfigureAwait(false);
            var pcm = PcmWavData.TryParse(bytes);
            if (pcm is null || pcm.Samples.Length == 0) throw new PiperException(PiperFailure.NoAudio, "piper.exe wrote an empty or unreadable audio file");
            return new SynthOutput(bytes, Array.Empty<TtsTimingEvent>())
            {
                LipSync = LipSyncSource.ApproximateEnvelope, LipSyncNote = "Piper gives no viseme data: only the loudness envelope",
            };
        }
        finally { try { File.Delete(wav); } catch (Exception) { /* a temp file only */ } }
    }

    private static string Clip(string s) { s = s.Trim().Replace('\r', ' ').Replace('\n', ' '); return s.Length > 200 ? s[..200] : s; }
}

public enum PiperFailure { NotInstalled, EmptyText, StartFailed, ExitCode, NoAudio }

public sealed class PiperException : Exception
{
    public PiperFailure Failure { get; }
    public PiperException(PiperFailure failure, string message) : base(message) => Failure = failure;
}
