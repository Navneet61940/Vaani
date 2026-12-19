using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using VAANI.Native.Stt;
using global::Windows.Media.SpeechSynthesis;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Native.Stt;

/// <summary>Live timing of the real speech engine: model load vs the first and second transcription of the same sentence (CPU).</summary>
public class SttLatencyLiveTests
{
    private readonly ITestOutputHelper _out;
    public SttLatencyLiveTests(ITestOutputHelper o) => _out = o;

    private static async Task<byte[]?> Synth(string text, string lang)
    {
        var v = SpeechSynthesizer.AllVoices.FirstOrDefault(x => x.Language.StartsWith(lang, StringComparison.OrdinalIgnoreCase));
        if (v is null) return null;
        using var s = new SpeechSynthesizer { Voice = v };
        using var st = await s.SynthesizeTextToStreamAsync(text);
        using var ms = new MemoryStream(); await st.AsStreamForRead().CopyToAsync(ms); return ms.ToArray();
    }

    [Fact, Trait("Category", "Live")]
    public async Task Measure_load_first_and_second_transcription()
    {
        var model = SttLiveTests.FindModel();
        if (model is null) { _out.WriteLine("SKIPPED: no ggml model"); return; }
        var wav = await Synth("Please open the notes and write a short reminder for tomorrow morning.", "en");
        if (wav is null) { _out.WriteLine("SKIPPED: no en voice"); return; }
        var audioSec = (wav.Length - 44) / 2.0 / (BitConverter.ToInt32(wav, 24));
        using var t = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? model : null);
        await t.TranscribeWavAsync(wav, "en");   // warm: load the model once
        foreach (var th in new[] { 4, 6, 8, 10, 12, 14 })
        {
            t.Threads = th;
            var sw = Stopwatch.StartNew();
            var r = await t.TranscribeWavAsync(wav, "en"); var ms = sw.ElapsedMilliseconds;
            _out.WriteLine($"MEASURED threads={th} audio={audioSec:F1}s run={ms} ms ({ms / 1000.0 / audioSec:F1}x realtime) conf={r.Confidence:F2} ok={r.Succeeded}");
            Assert.True(r.Succeeded);
        }
    }
}
