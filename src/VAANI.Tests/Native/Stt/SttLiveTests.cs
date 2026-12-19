using VAANI.Native.Stt;
using global::Windows.Media.SpeechSynthesis;
using Xunit;
using Xunit.Abstractions;

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace VAANI.Tests.Native.Stt;

/// <summary>Live: real Whisper model + Windows SpeechSynthesizer voice. Early-returns with a message only when genuinely missing.</summary>
public class SttLiveTests
{
    private readonly ITestOutputHelper _out;
    public SttLiveTests(ITestOutputHelper o) => _out = o;

    public static string? FindModel()
    {
        var dirs = new[]
        {
            @"%LOCALAPPDATA%\Vaani\models",
            Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "", "Vaani"),
            
        };
        foreach (var d in dirs.Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFiles(d, "ggml-*.bin", SearchOption.AllDirectories)) return f;
        return null;
    }

    private static async Task<byte[]?> Synth(string text, string langPrefix)
    {
        var voice = SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.StartsWith(langPrefix, StringComparison.OrdinalIgnoreCase));
        if (voice is null) return null;
        using var synth = new SpeechSynthesizer { Voice = voice };
        using var stream = await synth.SynthesizeTextToStreamAsync(text);
        using var ms = new MemoryStream(); await stream.AsStreamForRead().CopyToAsync(ms); return ms.ToArray();
    }

    private async Task Run(string text, string voiceLang, string tag)
    {
        var model = FindModel();
        if (model is null) { _out.WriteLine("SKIPPED: no ggml-*.bin whisper model in known dirs (not downloading)."); return; }
        var wav = await Synth(text, voiceLang);
        if (wav is null) { _out.WriteLine($"SKIPPED: no installed Windows voice for '{voiceLang}'."); return; }
        using var t = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? model : null);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await t.TranscribeWavAsync(wav, tag);
        sw.Stop();
        _out.WriteLine($"MEASURED model={model} spoken='{text}' -> '{r.Transcript}' conf={r.Confidence:F2} engine={r.Engine} ms={sw.ElapsedMilliseconds} err={r.Error}");
        Assert.True(r.Succeeded, r.Error);
        Assert.False(string.IsNullOrWhiteSpace(r.Transcript));
        // Regression: without WithProbabilities() Whisper.net reports 0.00, which the voice permission fail-safe (0.60 / 0.80) would treat as 'unsure' and refuse every spoken command.
        Assert.True(r.Confidence >= 0.6, $"confidence {r.Confidence:F2} is below the 0.60 voice fail-safe floor");
    }

    [Fact, Trait("Category", "Live")]
    public Task English_sentence_is_transcribed() => Run("Please open the notes and write a short reminder for tomorrow morning.", "en", "en");

    [Fact, Trait("Category", "Live")]
    public Task Hindi_sentence_is_transcribed() => Run("कृपया कल सुबह के लिए एक छोटा सा अनुस्मारक लिखिए।", "hi", "hi");
}
