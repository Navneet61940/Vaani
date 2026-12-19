// OPT-IN live tests (skipped by default; the suite never starts Python):
//   VAANI_VOICEMIC_LIVE=1        the REAL sidecar (tools/voicemic-sidecar/server.py) with voicemic's model-less FakeEngine (--engine fake): proves
//                                 the process start, ready line, loopback WebSocket, partial/final protocol, pause/resume and the kill on dispose.
//   VAANI_VOICEMIC_LIVE_MODEL=1  the real Shruti model: streams WAV takes (VAANI_VOICEMIC_TAKES = a folder of 16 kHz mono WAVs) in REAL TIME through
//                                 the C# client and prints text, first-partial delay, final delay, pass/lag and the sidecar RAM. Never asserts accuracy.
// Python: setting-free discovery (VoiceMicTranscriber.DefaultPythonCandidates) or env VAANI_VOICEMIC_PYTHON.
using System.Diagnostics;
using System.Globalization;
using VAANI.App.Interact;
using VAANI.Native.Stt;
using VAANI.Native.Stt.VoiceMic;
using VAANI.Native.Tts;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Native.Stt.VoiceMic;

public sealed class VoiceMicLiveFactAttribute : FactAttribute
{
    public VoiceMicLiveFactAttribute(string variable)
    {
        if (Environment.GetEnvironmentVariable(variable) != "1")
            Skip = $"LIVE (opt-in): set {variable}=1 to start the real voicemic sidecar (needs the voicemic Python venv on this PC).";
    }
}

public class VoiceMicLiveTests
{
    private readonly ITestOutputHelper _out;
    public VoiceMicLiveTests(ITestOutputHelper output) => _out = output;

    private static string Python() =>
        Environment.GetEnvironmentVariable("VAANI_VOICEMIC_PYTHON") is { Length: > 0 } p ? p
        : VoiceMicTranscriber.DefaultPythonCandidates().FirstOrDefault(File.Exists) ?? throw new InvalidOperationException("no python.exe found");

    private static string Script() => Path.Combine(AppContext.BaseDirectory, "voicemic-sidecar", "server.py");

    [VoiceMicLiveFact("VAANI_VOICEMIC_LIVE")]
    public async Task The_real_sidecar_speaks_the_protocol_with_the_fake_engine_and_dies_with_dispose()
    {
        var o = new VoiceMicSidecarOptions(Python(), Script(), "") { Engine = "fake", ReadyTimeout = TimeSpan.FromSeconds(60) };
        var sidecar = new VoiceMicSidecar(o);
        int pid;
        try
        {
            var ep = await sidecar.EnsureReadyAsync();
            pid = ep.ProcessId;
            _out.WriteLine($"ready: port {ep.Port}, load {ep.LoadMs} ms, pid {pid}");
            Assert.True(VoiceMicProtocol.IsLoopbackHost(ep.Host));
            await using var s = await VoiceMicSession.ConnectAsync(VoiceMicProtocol.VoiceUri(ep.Host, ep.Port, null), TimeSpan.FromSeconds(10), CancellationToken.None);
            var events = new List<VoiceMicEvent>();
            s.Event += e => { lock (events) events.Add(e); };
            var tone = Enumerable.Range(0, 16000 * 2).Select(i => (short)(8000 * Math.Sin(2 * Math.PI * 220 * i / 16000.0))).ToArray();
            for (var i = 0; i < tone.Length; i += 512) await s.SendPcmAsync(VoiceMicProtocol.ToBytes(tone[i..Math.Min(tone.Length, i + 512)]), CancellationToken.None);
            await s.SendCommandAsync("pause", CancellationToken.None);
            await s.SendCommandAsync("resume", CancellationToken.None);
            var r = await s.StopAsync(TimeSpan.FromSeconds(20), CancellationToken.None);
            lock (events) _out.WriteLine(string.Join(" | ", events.Select(e => e.Type)));
            Assert.True(r.StoppedCleanly, r.Error);
            lock (events)
            {
                Assert.Contains(events, e => e.Type == "paused");
                Assert.Contains(events, e => e.Type == "resumed");
            }
            Assert.NotNull(r.Stats);
        }
        finally { sidecar.Dispose(); }
        var gone = false;
        for (var i = 0; i < 100 && !gone; i++) { try { using var p = Process.GetProcessById(pid); gone = p.HasExited; } catch (ArgumentException) { gone = true; } if (!gone) await Task.Delay(50); }
        Assert.True(gone, "the sidecar process is still running after Dispose");
    }

    [VoiceMicLiveFact("VAANI_VOICEMIC_LIVE_MODEL")]
    public async Task Real_model_real_time_takes_report_text_and_timings()
    {
        var folder = Environment.GetEnvironmentVariable("VAANI_VOICEMIC_TAKES") ?? throw new InvalidOperationException("set VAANI_VOICEMIC_TAKES");
        var settings = new Dictionary<string, string?> { ["stt.voicemic.python"] = Python(), ["stt.voicemic.script"] = Script() };
        using var t = new VoiceMicTranscriber(k => settings.TryGetValue(k, out var v) ? v : null);
        var swStart = Stopwatch.StartNew();
        var ep = await t.EnsureSidecarReadyAsync();
        _out.WriteLine($"sidecar ready after {swStart.ElapsedMilliseconds} ms (model load {ep.LoadMs} ms), pid {ep.ProcessId}, keywords: {string.Join(", ", VoiceMicKeywords.All)}");
        foreach (var wavPath in Directory.GetFiles(folder, "*.wav").OrderBy(p => p, StringComparer.Ordinal))
        {
            var wav = PcmWavData.TryParse(File.ReadAllBytes(wavPath))!;
            Assert.Equal(16000, wav.SampleRate);
            using var u = t.BeginUtterance("auto");
            var first = (double?)null; var clock = Stopwatch.StartNew();
            var partials = new List<string>();
            u.Partial += p => { lock (partials) { first ??= clock.Elapsed.TotalMilliseconds; partials.Add(p); } };
            const int block = 320;   // 20 ms, like the NAudio capture
            for (var i = 0; i < wav.Samples.Length; i += block)
            {
                u.Feed(wav.Samples[i..Math.Min(wav.Samples.Length, i + block)]);
                var due = (i + block) * 1000.0 / 16000;
                var wait = due - clock.Elapsed.TotalMilliseconds;
                if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait));
            }
            var endAudio = clock.Elapsed.TotalMilliseconds;
            var r = await u.FinishAsync(CancellationToken.None);
            var finalDelay = clock.Elapsed.TotalMilliseconds - endAudio;
            var m = u.Metrics;
            var s = t.Sidecar!;
            _out.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0}: audio {1:0.00} s | text: \"{2}\" ({3}) | first partial {4} ms after first audio | final {5:0} ms after last audio | partials {6} | pass_ms mean {7} max {8} | lag_ms last {9} max {10} | language {11} | engine rtf {12} | sidecar RAM {13:0} MB (peak {14:0} MB)",
                Path.GetFileName(wavPath), wav.Samples.Length / 16000.0, r.Transcript, r.Succeeded ? "ok" : r.Error, first?.ToString("0", CultureInfo.InvariantCulture) ?? "-", finalDelay,
                m?.Partials, m?.MeanPassMs, m?.MaxPassMs, m?.LastLagMs, m?.MaxLagMs, m?.Language, m?.EngineRealtimeFactor,
                (s.WorkingSetBytes ?? 0) / 1048576.0, (s.PeakWorkingSetBytes ?? 0) / 1048576.0));
            lock (partials) foreach (var p in partials) _out.WriteLine("   partial: " + p);
        }
    }
}
