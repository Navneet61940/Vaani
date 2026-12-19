using System.IO;
using VAANI.MicLab.Content;
using VAANI.MicLab.Core;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.MicLab.Lab;

/// <summary>
/// Live and opt-in: a real Windows voice speaks an English reference, the real Whisper model transcribes it.
/// Runs only when VAANI_MICLAB_LIVE=1; skips with a stated reason (printed, not hidden) when there is no model or no voice.
/// SYNTHETIC speech: proves the pipeline, not accuracy on a human voice.
/// </summary>
public class LiveSyntheticTests
{
    private readonly ITestOutputHelper _out;
    public LiveSyntheticTests(ITestOutputHelper o) => _out = o;

    [Fact, Trait("Category", "Live")]
    public async Task English_reference_spoken_by_a_windows_voice_is_transcribed_with_low_WER()
    {
        if (Environment.GetEnvironmentVariable("VAANI_MICLAB_LIVE") != "1") { _out.WriteLine("SKIPPED: opt-in live test; set VAANI_MICLAB_LIVE=1 to run it."); return; }
        var models = new ModelCatalog().FindModels();
        var model = models.FirstOrDefault(m => m.Contains("turbo", StringComparison.OrdinalIgnoreCase)) ?? models.FirstOrDefault();
        if (model is null) { _out.WriteLine("SKIPPED: no ggml-*.bin model in " + string.Join("; ", ModelCatalog.DefaultFolders)); return; }

        var reference = ReferenceSet.Load().All.First(r => r.Id == "en-04");
        var audio = await new WindowsSyntheticSpeech().SynthesizeAsync(reference.Text, LabLanguage.English, CancellationToken.None);
        if (!audio.Ok) { _out.WriteLine("SKIPPED: no English Windows voice: " + audio.Error); return; }

        using var tr = new WhisperLabTranscriber();
        var settings = new TranscribeSettings(model, LabLanguage.English, 12);
        var res = await tr.TranscribeAsync(audio.Pcm16k, settings, CancellationToken.None);
        _out.WriteLine($"MEASURED (synthetic) model={Path.GetFileName(model)} voice={audio.VoiceName} audio={res.AudioSeconds:F1}s transcribe={res.Timings.TranscribeMs:F0}ms rtf={res.RealtimeFactor:F2} conf={res.Confidence:F2} text='{res.Text}'");
        Assert.True(res.Ok, res.Error);
        var item = AccuracyScorer.Score(reference, res.Text, null, true, res);
        _out.WriteLine($"WER={item.Wer.Rate:F3} CER={item.Cer.Rate:F3}");
        Assert.True(item.Wer.Rate <= 0.35, $"WER {item.Wer.Rate:F2} for '{res.Text}'");
    }

    [Fact]
    public void Installed_voices_listing_never_throws()
    {
        var voices = WindowsSyntheticSpeech.InstalledVoices();
        foreach (var v in voices) _out.WriteLine(v);
        Assert.NotNull(voices);
    }
}
