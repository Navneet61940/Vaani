using System.Diagnostics;
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Native.Tts;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Native.Tts;

/// <summary>Real Windows speech. Skips (with a message) only when the voice/device is genuinely missing.</summary>
[Collection("SapiCom")]   // AV-b: serialised with the viseme speaker tests (the late-bound SAPI COM binder is not safe across parallel test classes)
public class TtsLiveTests(ITestOutputHelper log)
{
    private static string Out(string name) => Path.Combine(Path.GetTempPath(), "vaani-tts-" + name + ".wav");

    [Fact, Trait("Category", "Live")]
    public void Inventory_is_probed_from_the_machine()
    {
        var inv = new WindowsVoiceCatalog().Probe();
        log.WriteLine("INVENTORY: " + inv.Describe());
        foreach (var n in inv.ProbeNotes) log.WriteLine("NOTE: " + n);
        Assert.True(inv.Voices.Count > 0 || inv.ProbeNotes.Count > 0, "probe returned neither voices nor an honest failure note");
    }

    [Theory, Trait("Category", "Live")]
    [InlineData(LanguageCode.English, "Hello. This is a real speech synthesis test of the native voice output.", "en")]
    [InlineData(LanguageCode.Hindi, "नमस्ते, यह देशी आवाज़ का परीक्षण है।", "hi")]
    public async Task Synthesises_real_speech_to_wav(LanguageCode lang, string text, string primary)
    {
        var o = new WindowsVoiceOutput();
        if (!o.Inventory.HasPrimary(primary))
        {
            log.WriteLine($"SKIPPED: no {primary} voice installed. Inventory: {o.Inventory.Describe()}");
            var miss = await o.SpeakDetailedAsync(text, new VoiceSpeakOptions(Language: lang));
            Assert.Equal(SpeakOutcome.VoiceNotInstalled, miss.Outcome); // honest typed result
            return;
        }
        var (res, output) = await o.SynthesizeAsync(text, new VoiceSpeakOptions(Language: lang));
        Assert.Equal(SpeakOutcome.Spoken, res.Outcome);
        Assert.NotNull(output);
        var pcm = PcmWavData.TryParse(output!.Wav);
        Assert.NotNull(pcm);
        Assert.True(pcm!.Seconds > 0.8, $"speech too short: {pcm.Seconds}s");
        double peak = pcm.Samples.Max(s => Math.Abs((int)s)); 
        Assert.True(peak > 1000, "audio is silent");
        File.WriteAllBytes(Out(primary), output.Wav);
        log.WriteLine($"MEASURED {lang}: voice={res.Voice!.DisplayName} [{res.Voice.Engine} {res.Voice.LanguageTag}] {pcm.Seconds:F2}s peak={peak} timing={res.TimingKinds} boundaries={output.Boundaries.Count} wav={Out(primary)} note={res.Note}");
        Assert.Contains("envelope", res.TimingKinds);
    }

    [Fact, Trait("Category", "Live")]
    public async Task Sapi_engine_also_synthesises_when_present()
    {
        var sapi = SapiEngine.ListVoices().FirstOrDefault(v => v.PrimaryLanguage == "en");
        if (sapi is null) { log.WriteLine("SKIPPED: no SAPI English voice."); return; }
        var o = await new SapiEngine().SynthesizeAsync(sapi, "SAPI fallback engine check.", 1.0, default);
        var pcm = PcmWavData.TryParse(o.Wav);
        Assert.NotNull(pcm); Assert.True(pcm!.Seconds > 0.5);
        log.WriteLine($"MEASURED SAPI {sapi.DisplayName}: {pcm.Seconds:F2}s");
    }

    [Fact, Trait("Category", "Live")]
    public async Task Stop_latency_is_measured_during_real_playback()
    {
        if (!NAudioWavPlayer.HasOutputDevice()) { log.WriteLine("SKIPPED: no audio output device on this machine (honest NoAudioDevice path covered in logic tests)."); return; }
        var o = new WindowsVoiceOutput();
        if (!o.Inventory.HasPrimary("en")) { log.WriteLine("SKIPPED: no English voice."); return; }
        string longText = string.Join(" ", Enumerable.Repeat("This sentence is spoken so that playback is still running when stop is called.", 8));
        var lat = new List<double>();
        for (int run = 0; run < 5; run++)
        {
            var speak = o.SpeakDetailedAsync(longText, new VoiceSpeakOptions(Language: LanguageCode.English, Volume: 0.05));
            // wait until audio is actually playing: first timing event or 4 s
            var first = new TaskCompletionSource(); o.Timing += _ => first.TrySetResult();
            await Task.WhenAny(first.Task, Task.Delay(8000));
            await Task.Delay(300);
            var sw = Stopwatch.StartNew();
            o.Stop();
            var r = await speak;
            sw.Stop();
            Assert.Equal(SpeakOutcome.Stopped, r.Outcome);
            lat.Add(sw.Elapsed.TotalMilliseconds);
        }
        log.WriteLine($"MEASURED Stop() -> SpeakAsync returned (ms): {string.Join(", ", lat.Select(x => x.ToString("F1")))}; median={lat.OrderBy(x => x).ElementAt(2):F1}");
        Assert.True(lat.Min() < 250, "Stop latency far above the ~100 ms barge-in target");
    }
}
