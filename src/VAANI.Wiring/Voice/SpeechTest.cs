// Settings > Speech "Test speech" (VX-c): records a few seconds from the chosen microphone and transcribes them locally.
// Nothing is faked: every failure is a typed kind with the exact reason. No model => no microphone is opened.
using VAANI.App.Interact;
using VAANI.Native.Mic;
using VAANI.Native.Stt;
using VAANI.Native.Tts;

namespace VAANI.Wiring.Voice;

public enum SpeechTestKind { Heard, LowConfidence, NoSpeech, SttUnavailable, MicFailed, SttFailed }

/// <summary><c>Text</c> is what was heard (Heard / LowConfidence); <c>Reason</c> is the exact cause for every other kind.</summary>
public sealed record SpeechTestResult(SpeechTestKind Kind, string Text, double Confidence, string? Reason, string? Device);

public interface ISpeechTester
{
    /// <param name="deviceIndex">Capture device index (a number from the microphone list); null = the system default (first device).</param>
    Task<SpeechTestResult> RunAsync(int? deviceIndex, TimeSpan duration, string languageTag, CancellationToken ct);
}

public sealed class SpeechTestService : ISpeechTester
{
    /// <summary>Average Whisper segment probability below this is reported as low confidence (the same default as voice.minConfidence).</summary>
    public const double LowConfidenceBelow = 0.60;

    private readonly IMicDeviceCatalog _devices;
    private readonly Func<int, IAudioCapture> _capture;
    private readonly IWavTranscriber _stt;
    private readonly Func<SttAvailability> _availability;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public SpeechTestService(IMicDeviceCatalog devices, Func<int, IAudioCapture> captureFactory, IWavTranscriber stt,
        Func<SttAvailability> availability, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _capture = captureFactory ?? throw new ArgumentNullException(nameof(captureFactory));
        _stt = stt ?? throw new ArgumentNullException(nameof(stt));
        _availability = availability ?? throw new ArgumentNullException(nameof(availability));
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The real thing: NAudio capture + the Whisper transcriber reading stt.model.path through <paramref name="readSetting"/>.</summary>
    public static SpeechTestService CreateDefault(Func<string, string?> readSetting, WhisperNetTranscriber? transcriber = null)
    {
        var t = transcriber ?? new WhisperNetTranscriber(readSetting, null, new[] { WhisperNetTranscriber.StandardModelDir });
        return new SpeechTestService(new NAudioMicDeviceCatalog(), i => new NAudioCapture(i), t, () => new WhisperSttAvailability(t).Recheck());
    }

    /// <summary>The same recording, transcribed by the runtime's voicemic engine (its sidecar). Availability = files present and no sticky sidecar fault.</summary>
    public static SpeechTestService CreateVoiceMic(VAANI.Native.Stt.VoiceMic.VoiceMicTranscriber voicemic)
    {
        ArgumentNullException.ThrowIfNull(voicemic);
        return new SpeechTestService(new NAudioMicDeviceCatalog(), i => new NAudioCapture(i), voicemic,
            () => SelectableSttAvailability.Map(voicemic.Probe(), voicemic.Sidecar?.Fault));
    }

    public async Task<SpeechTestResult> RunAsync(int? deviceIndex, TimeSpan duration, string languageTag, CancellationToken ct)
    {
        SttAvailability a;
        try { a = _availability(); }
        catch (Exception e) when (e is not OperationCanceledException)
        { return new(SpeechTestKind.SttUnavailable, "", 0, $"speech-to-text could not be checked ({e.GetType().Name}): {e.Message}", null); }
        if (!a.IsAvailable)
            return new(SpeechTestKind.SttUnavailable, "", 0, string.IsNullOrWhiteSpace(a.Reason) ? "speech-to-text is not available (" + a.Kind + ")" : a.Reason, null);

        IReadOnlyList<MicDevice> list;
        try { list = _devices.List(); }
        catch (Exception e) when (e is not OperationCanceledException) { return new(SpeechTestKind.MicFailed, "", 0, $"the microphone list could not be read ({e.GetType().Name}): {e.Message}", null); }
        if (list.Count == 0) return new(SpeechTestKind.MicFailed, "", 0, "no microphone / capture device was found", null);
        var idx = deviceIndex ?? list[0].Index;
        var dev = list.FirstOrDefault(d => d.Index == idx);
        if (dev is null) return new(SpeechTestKind.MicFailed, "", 0, $"capture device {idx} does not exist (available: {string.Join(", ", list.Select(d => d.Index + "=" + d.Name))})", null);

        var samples = new List<short>(16000 * 4);
        var gate = new object();
        IAudioCapture cap;
        try
        {
            cap = _capture(dev.Index);
            cap.FrameAvailable += f => { lock (gate) samples.AddRange(f); };
            cap.Start();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        { return new(SpeechTestKind.MicFailed, "", 0, $"could not open '{dev.Name}': {e.Message}", dev.Name); }

        try { await _delay(duration, ct).ConfigureAwait(false); }
        finally { try { cap.Stop(); } catch { } try { cap.Dispose(); } catch { } }   // a cancelled test (stop / kill switch) still closes the microphone

        short[] pcm; lock (gate) pcm = samples.ToArray();
        if (pcm.Length == 0) return new(SpeechTestKind.MicFailed, "", 0, $"'{dev.Name}' delivered no audio at all", dev.Name);
        var wav = PcmWavData.Build(pcm, NAudioMicrophoneInput.SampleRate);
        VoiceTranscription r;
        try { r = await _stt.TranscribeWavAsync(wav, languageTag, "whisper", ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { return new(SpeechTestKind.SttFailed, "", 0, $"speech engine failed ({e.GetType().Name}): {e.Message}", dev.Name); }

        if (!r.Succeeded)
        {
            var why = string.IsNullOrWhiteSpace(r.Error) ? "the speech engine returned no text and no reason" : r.Error!;
            return why == WhisperNetTranscriber.NoSpeechError
                ? new(SpeechTestKind.NoSpeech, "", 0, why, dev.Name)
                : new(SpeechTestKind.SttFailed, "", 0, why, dev.Name);
        }
        var text = (r.Transcript ?? "").Trim();
        if (text.Length == 0) return new(SpeechTestKind.NoSpeech, "", 0, WhisperNetTranscriber.NoSpeechError, dev.Name);
        return new(r.Confidence < LowConfidenceBelow ? SpeechTestKind.LowConfidence : SpeechTestKind.Heard, text, r.Confidence, null, dev.Name);
    }
}
