// Tester PC 2026-12-13: Whisper (large-v3-turbo q5_0, lang=auto) heard "Vaani, abhi kya time hua hai" as "पुर्वी सुरी तुनती ..." / "मुरुवी ...", and some takes
// were auto-detected as es / ja / en. Owner decision 2026-12-13: auto-detect is REMOVED - the default path decodes the person's language (Hinglish = hi,
// the default) with a fixed wake-name prompt and never detects. The OLD behaviour is reproduced here only with Mic Lab's explicit experiment tag.
// LIVE test (real model, real takes, CPU): skipped unless VAANI_LIVE_TESTS=1. Runs every take twice - the OLD path (no prompt, Whisper detection) and the
// NEW default path (Hinglish, wake prompt) - and prints both texts side by side with transcribe_ms. It asserts nothing about the words (an honest
// measurement, not a gate).
//   VAANI_LIVE_WHISPER_MODEL  model file (default %LOCALAPPDATA%\Vaani\models\whisper-ggml\ggml-large-v3-turbo-q5_0.bin)
//   VAANI_LIVE_TAKES          ';'-separated folders of *.wav takes (default: the owner's two diagnostics exports of 2026-12-13)
//   VAANI_LIVE_OUT            optional file the side-by-side table is written to
using System.Diagnostics;
using System.Text;
using VAANI.Native.Stt;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Native.Stt;

public sealed class WhisperWakePromptLiveTests
{
    private readonly ITestOutputHelper _output;
    public WhisperWakePromptLiveTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Live_the_wake_prompt_in_hinglish_and_the_old_detection_side_by_side_on_the_owners_real_takes()
    {
        if (Environment.GetEnvironmentVariable("VAANI_LIVE_TESTS") != "1")
        {
            _output.WriteLine("LIVE-SKIPPED: set VAANI_LIVE_TESTS=1 (real Whisper model + the owner's voice takes, CPU, several minutes).");
            return;
        }
        var model = Environment.GetEnvironmentVariable("VAANI_LIVE_WHISPER_MODEL") is { Length: > 0 } m ? m : @"%LOCALAPPDATA%\Vaani\models\whisper-ggml\ggml-large-v3-turbo-q5_0.bin";
        var dirs = (Environment.GetEnvironmentVariable("VAANI_LIVE_TAKES") is { Length: > 0 } t ? t
            : @"C:\Logs\voice-takes;C:\Logs\old\vaani-diagnostics-20261213-123440\support\voice-takes")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.True(File.Exists(model), "no model at " + model);
        var takes = dirs.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.wav")).OrderBy(f => f).ToList();
        Assert.NotEmpty(takes);

        var oldPath = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? model : null) { DefaultPrompt = null };
        var newPath = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? model : null);
        // warm both (the model load is not part of transcribe_ms)
        var warm = new float[16000];
        await oldPath.TranscribeSamplesAsync(warm, WhisperNetTranscriber.LabAutoDetectTag);
        await newPath.TranscribeSamplesAsync(warm, "hinglish");

        var sb = new StringBuilder();
        sb.AppendLine("take | path | transcribe_ms | engine | text");
        foreach (var take in takes)
        {
            var wav = await File.ReadAllBytesAsync(take);
            foreach (var (name, tr, tag) in new[] { ("old (no prompt, Whisper detection)", oldPath, WhisperNetTranscriber.LabAutoDetectTag), ("new (wake prompt, hinglish)", newPath, "hinglish") })
            {
                var sw = Stopwatch.StartNew();
                var r = await tr.TranscribeWavAsync(wav, tag);
                sw.Stop();
                sb.AppendLine($"{Path.GetFileName(take)} | {name} | {sw.ElapsedMilliseconds} | {r.Engine} | {(r.Succeeded ? r.Transcript : "(" + r.Error + ")")}");
            }
        }
        var table = sb.ToString();
        _output.WriteLine(table);
        if (Environment.GetEnvironmentVariable("VAANI_LIVE_OUT") is { Length: > 0 } outFile) await File.WriteAllTextAsync(outFile, table, Encoding.UTF8);
        oldPath.Dispose(); newPath.Dispose();
    }
}
