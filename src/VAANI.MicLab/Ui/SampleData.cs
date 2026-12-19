using VAANI.MicLab.Core;

namespace VAANI.MicLab.Ui;

/// <summary>
/// SAMPLE state for the layout selftest. Everything here is made up and the window says so (ribbon "SAMPLE DATA - not a measurement").
/// No engine, no microphone, no model: only view-model properties are filled.
/// </summary>
public static class SampleData
{
    public const string Banner = "SAMPLE DATA - not a measurement";

    public static MainViewModel Create(string state = "idle")
    {
        var vm = new MainViewModel(null, isSample: true);

        var mic = new LabDevice(0, "Microphone (Realtek High Definition Audio)", 2, DeviceKind.Physical, null, null);
        var rdp = VAANI.MicLab.Core.DeviceClassifier.Describe(new VAANI.Native.Mic.MicDevice(1, "Remote Audio", 2));
        vm.Devices.Add(new DeviceItem(mic)); vm.Devices.Add(new DeviceItem(rdp));
        vm.SelectedDevice = vm.Devices[1];

        vm.Models.Add(new ModelItem(@"%LOCALAPPDATA%\Vaani\models\whisper-ggml\ggml-large-v3-turbo-q5_0.bin"));
        vm.Models.Add(new ModelItem(@"%LOCALAPPDATA%\Vaani\models\whisper-ggml\ggml-small-q5_1.bin"));
        vm.SelectedModel = vm.Models[0];
        vm.ModelInfoText = "574 MB  |  sha256 1a2b3c4d5e6f...  |  ggml header OK   (sample values)";
        vm.SelectedLanguage = vm.LanguageOptions[3];
        vm.Threads = 10;
        vm.RoomText = "noise floor -61.2 dBFS, peak -48.0 dBFS";
        vm.RoomVerdictEn = "Quiet room. Good for testing.";
        vm.RoomVerdictHi = "कमरा शांत है। टेस्ट के लिए ठीक है।";

        // ---- history (newest first), sample takes
        var settings = new TranscribeSettings(vm.Models[0].Path, LabLanguage.Hindi, 10);
        var settingsH = settings with { Language = LabLanguage.Hinglish };
        var t1 = Sample("हाँ, मैं वाणी हूँ। कल सुबह नौ बजे रिमाइंडर लगा दो और फ़ाइल खोलो।", "hi", 0.93, 6.4, 6400, 620, 0, 2150, settings);
        var t2 = Sample("Haan, main Vaani hoon. Kal subah nau baje reminder laga do, aur file kholo.", "hi", 0.88, 5.1, 5100, 700, 0, 1830, settingsH);
        var t3 = Sample("Please open the calendar and show tomorrow's meetings.", "en", 0.97, 3.6, 3600, 700, 1900, 1210, settings with { Language = LabLanguage.English });
        AddHistory(vm, t3, false); AddHistory(vm, t2, false); AddHistory(vm, t1, false);  // t1 is the newest (top of the list)
        vm.SelectedHistory = vm.History[0];
        vm.CompareTakes.Add(vm.History[0]); vm.SelectedCompareTake = vm.History[0];

        // ---- current result = the Devanagari take
        var r = vm.History[0].Result;
        vm.HasResult = true;
        vm.ResultText = r.Text;
        vm.ResultLanguage = "hi (Hindi)";
        vm.ResultConfidence = "confidence 93 %";
        vm.ResultAudio = "6.4 s audio";
        vm.ResultRtf = "RTF 0.34x";
        vm.ResultEngine = "whisper.cpp (sample)  |  ggml-large-v3-turbo-q5_0.bin  |  Hindi  |  10 threads";
        vm.TimingSegments = new[]
        {
            new TimingSegment("record", 5780, ChipTone.Primary), new TimingSegment("VAD tail", 620, ChipTone.Warn),
            new TimingSegment("model load", 0, ChipTone.Neutral), new TimingSegment("transcribe", 2150, ChipTone.Pulse),
        };
        vm.AfterSpeechText = "You wait 2.8 s after you stop speaking (VAD tail + load + transcribe)";

        vm.StreamingSummaryText = MainViewModel.DescribeStreaming(new StreamingSummary(3, 880, 2150, 1300, 850, "SAMPLE values: the last partial covered all speech, so it was reused.")) + " (SAMPLE)";

        // ---- level
        vm.PeakDbfs = -9.8; vm.RmsDbfs = -24.6; vm.SpeechDetected = true;

        // ---- compare table (sample)
        foreach (var (thr, ms, rtf, wer, cer, txt) in new[]
        {
            (4, 3920, 0.61, 0.18, 0.07, "हाँ मैं वाणी हूँ कल सुबह नौ बजे रिमाइंडर लगा दो और फाइल खोलो"),
            (8, 2480, 0.39, 0.09, 0.03, "हाँ, मैं वाणी हूँ। कल सुबह नौ बजे रिमाइंडर लगा दो और फ़ाइल खोलो।"),
            (12, 2150, 0.34, 0.09, 0.03, "हाँ, मैं वाणी हूँ। कल सुबह नौ बजे रिमाइंडर लगा दो और फ़ाइल खोलो।"),
            (14, 2210, 0.35, 0.09, 0.03, "हाँ, मैं वाणी हूँ। कल सुबह नौ बजे रिमाइंडर लगा दो और फ़ाइल खोलो।"),
        })
            vm.CompareRows.Add(new CompareRowVm("ggml-large-v3-turbo-q5_0.bin", "Hindi", thr, txt, (wer * 100).ToString("0.0") + " %", (cer * 100).ToString("0.0") + " %",
                ms + " ms", rtf.ToString("0.00") + "x", false));
        vm.CompareStatus = "Sample table: 4 thread counts of take #1 (made-up numbers).";

        // ---- accuracy lab
        vm.LoadSampleSentences(new[]
        {
            new ReferenceSentence("hi-01", LabLanguage.Hindi, "कल सुबह सात बजे मुझे उठा देना", "reminder", false),
            new ReferenceSentence("hng-01", LabLanguage.Hinglish, "kal subah saat baje mujhe utha dena", "reminder", false),
        });
        vm.AccuracyStatus = "SYNTHETIC voice, not a human: hi-03  WER 12.5 %  CER 4.0 %   (sample)";
        vm.AccuracyOverall = "6 scored  |  overall WER 14.2 %  |  CER 5.1 %   (sample)";
        vm.LanguageAverages.Add(new LanguageAverageVm("Hindi", 3, "11.4 %", "3.9 %"));
        vm.LanguageAverages.Add(new LanguageAverageVm("English", 2, "4.0 %", "1.2 %"));
        vm.LanguageAverages.Add(new LanguageAverageVm("Hinglish", 1, "41.7 %", "18.3 %"));
        vm.WorstRows.Add(new AccuracyRowVm("hng-02", "Hinglish", "meri report wali file kholo", "मेरी रिपोर्ट वाली फाइल खोलो", "41.7 %", "18.3 %", false));
        vm.WorstRows.Add(new AccuracyRowVm("hi-01", "Hindi", "कल सुबह सात बजे मुझे उठा देना", "कल सुबह सात बजे उठा", "25.0 %", "9.5 %", true));
        vm.ReportStatus = "Not saved yet (sample).";

        // ---- diagnostics (sample)
        vm.DiagCpu = "Sample CPU, 16 logical cores";
        vm.DiagThreads = "10 threads";
        vm.DiagModel = vm.Models[0].Path + "  |  574 MB  |  sha256 1a2b3c4d5e6f";
        vm.DiagWhisperDll = @"C:\sample\runtimes\win-x64\whisper.dll";
        vm.AddError("SAMPLE error entry: Microphone monitor did not open (DeviceBusy): the device is in use by another application.", showInCard: false);

        switch (state)
        {
            case "recording":
                vm.SetState(LabState.Recording); vm.PeakDbfs = -6.5; vm.RmsDbfs = -19.8; vm.SpeechDetected = true; vm.Clipping = false;
                vm.PartialText = "हाँ, मैं वाणी हूँ। कल सुबह नौ बजे..."; vm.PartialLatencyText = "partial #3  |  4.0 s audio  |  latency 880 ms (sample)";
                break;
            case "transcribing":
                vm.SetState(LabState.Transcribing); vm.PeakDbfs = -60; vm.RmsDbfs = -70; vm.SpeechDetected = false;
                break;
            case "error":
                vm.SetState(LabState.Error); vm.NoSignal = true; vm.Clipping = true; vm.PeakDbfs = -0.2; vm.RmsDbfs = -8.4;
                vm.ErrorText = "Whisper model failed to load: ggml header magic mismatch in D:\\models\\broken.bin (sample error text, shown verbatim).";
                break;
        }
        return vm;
    }

    private static (Take Take, TranscribeResult Result) Sample(string text, string lang, double conf, double audioSec, double recordMs, double tailMs, double loadMs, double transcribeMs, TranscribeSettings s)
    {
        var take = new Take("sample-" + Guid.NewGuid().ToString("N")[..6], DateTimeOffset.Now, new short[(int)(audioSec * Take.SampleRate)], StopReason.Silence,
            "SAMPLE device", recordMs, tailMs, recordMs - tailMs, false, false, null);
        var res = new TranscribeResult(true, text, lang, conf, audioSec, new StageTimings(recordMs, tailMs, loadMs, transcribeMs), transcribeMs / (audioSec * 1000),
            "whisper.cpp (sample)", null, s);
        return (take, res);
    }

    private static void AddHistory(MainViewModel vm, (Take Take, TranscribeResult Result) s, bool synthetic)
        => vm.History.Insert(0, new HistoryItem(vm.History.Count + 1, s.Take, s.Result, synthetic, null));
}
