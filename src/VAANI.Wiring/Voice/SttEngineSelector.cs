// Setting stt.engine = whisper (default, unchanged behaviour) | voicemic (the live sidecar). Read at EVERY call, so a change in Settings applies to
// the next utterance without a restart. No silent substitution: when voicemic is chosen and cannot run, the call fails with the typed reason;
// Whisper is NOT used instead.
using VAANI.App.Interact;
using VAANI.Native.Mic;
using VAANI.Native.Stt;
using VAANI.Native.Stt.VoiceMic;

namespace VAANI.Wiring.Voice;

public enum SttEngineKind { Whisper, VoiceMic }

public sealed class SttEngineSelector : IWavTranscriber, IStreamingSpeechToText, IDisposable
{
    public const string SettingKey = "stt.engine";

    private readonly Func<string, string?> _settings;
    private readonly IWavTranscriber _whisper;
    private readonly VoiceMicTranscriber? _voicemic;

    public SttEngineSelector(Func<string, string?> settings, IWavTranscriber whisper, VoiceMicTranscriber? voicemic)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _whisper = whisper ?? throw new ArgumentNullException(nameof(whisper));
        _voicemic = voicemic;
    }

    /// <summary>"voicemic" (any case) = VoiceMic; anything else, also empty, = Whisper (the default stays Whisper until the owner decides).</summary>
    public static SttEngineKind Parse(string? raw) =>
        string.Equals(raw?.Trim(), "voicemic", StringComparison.OrdinalIgnoreCase) ? SttEngineKind.VoiceMic : SttEngineKind.Whisper;

    public SttEngineKind Current { get { try { return Parse(_settings(SettingKey)); } catch (Exception) { return SttEngineKind.Whisper; } } }

    public IWavTranscriber Whisper => _whisper;
    public VoiceMicTranscriber? VoiceMic => _voicemic;

    public Task<VoiceTranscription> TranscribeWavAsync(byte[] wav16kMono, string languageTag, string engine, CancellationToken ct)
    {
        if (Current == SttEngineKind.Whisper) return _whisper.TranscribeWavAsync(wav16kMono, languageTag, engine, ct);
        if (_voicemic is null) return Task.FromResult(NotBuilt());
        return _voicemic.TranscribeWavAsync(wav16kMono, languageTag, engine, ct);
    }

    private static VoiceTranscription NotBuilt() =>
        new(false, "", 0, VoiceMicTranscriber.EngineName, "voicemic was chosen (stt.engine) but it is not available in this build");

    public bool IsStreamingActive => Current == SttEngineKind.VoiceMic && _voicemic is not null;

    public IStreamingUtterance BeginUtterance(string languageTag) =>
        _voicemic is not null && Current == SttEngineKind.VoiceMic ? _voicemic.BeginUtterance(languageTag)
            : throw new InvalidOperationException("the speech engine in use (Whisper) does not stream");

    public void Prewarm() { if (IsStreamingActive) _voicemic!.Prewarm(); }

    public StreamingSttMetrics? LastMetrics => IsStreamingActive ? _voicemic!.LastMetrics : null;

    /// <summary>Model file name and thread count of the engine in use (for the stt.call log line).</summary>
    public (string? Model, int? Threads) Info(Func<(string? Model, int? Threads)> whisperInfo)
    {
        if (Current == SttEngineKind.VoiceMic && _voicemic is not null)
        {
            string? model; try { model = Path.GetFileName(_voicemic.ModelPath); } catch (Exception) { model = null; }
            return (model, _voicemic.Threads);
        }
        return whisperInfo();
    }

    public void Dispose()
    {
        try { (_whisper as IDisposable)?.Dispose(); } catch (Exception) { }
        try { _voicemic?.Dispose(); } catch (Exception) { }
    }
}

/// <summary>One plain English line about the voicemic engine for Settings: files, then the sidecar state (pid, model load time, RAM, restarts, fault).</summary>
public static class VoiceMicStatus
{
    public static (bool Ready, string Detail) Describe(VoiceMicTranscriber vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        var p = vm.Probe();
        if (!p.IsReady) return (false, p.Reason ?? p.Kind.ToString());
        var s = vm.Sidecar;
        if (s?.Fault is { } f) return (false, "the speech sidecar failed (" + f.Kind + "): " + f.Reason);
        var files = $"python {p.PythonPath}; model {Path.GetFileName(p.ModelPath)}";
        if (s is null || s.State is VoiceMicSidecarState.NotStarted or VoiceMicSidecarState.Stopped)
            return (true, "Ready to start (" + files + "). The sidecar starts when listening starts.");
        if (s.State is VoiceMicSidecarState.Starting or VoiceMicSidecarState.Restarting)
            return (true, "The sidecar is starting (" + files + ").");
        var ram = s.WorkingSetBytes is { } b ? $", RAM {b / 1048576.0:0} MB" : "";
        var load = s.Endpoint?.LoadMs is { } ms ? $", model loaded in {ms:0} ms" : "";
        var restarts = s.Restarts > 0 ? $", restarted {s.Restarts}x" : "";
        return (true, $"Running (process {s.ProcessId}{load}{ram}{restarts}; {files}).");
    }
}

/// <summary>The preflight of the engine chosen by stt.engine. voicemic: python + sidecar script + model present, and no sticky sidecar fault.</summary>
public sealed class SelectableSttAvailability : ISttAvailability
{
    private readonly SttEngineSelector _selector;
    private readonly ISttAvailability _whisper;

    public SelectableSttAvailability(SttEngineSelector selector, ISttAvailability whisper)
    {
        _selector = selector ?? throw new ArgumentNullException(nameof(selector));
        _whisper = whisper ?? throw new ArgumentNullException(nameof(whisper));
    }

    public SttAvailability Availability => _selector.Current == SttEngineKind.Whisper ? _whisper.Availability : VoiceMic(false);
    public SttAvailability Recheck() => _selector.Current == SttEngineKind.Whisper ? _whisper.Recheck() : VoiceMic(true);

    private SttAvailability VoiceMic(bool recheck)
    {
        var vm = _selector.VoiceMic;
        if (vm is null) return new(SttAvailabilityKind.NoTranscriber, "voicemic was chosen (stt.engine) but it is not available in this build", null);
        if (recheck) vm.ResetFault();
        return Map(vm.Probe(), vm.Sidecar?.Fault);
    }

    public static SttAvailability Map(VoiceMicProbe p, VoiceMicFault? fault)
    {
        if (p.Kind == VoiceMicProbeKind.Ready && fault is { } f)
            return new(SttAvailabilityKind.RuntimeMissing, "the voicemic speech sidecar failed: " + f.Reason, p.ModelPath);
        return new(p.Kind switch
        {
            VoiceMicProbeKind.Ready => SttAvailabilityKind.Installed,
            VoiceMicProbeKind.ModelMissing => SttAvailabilityKind.ModelMissing,
            VoiceMicProbeKind.ModelInvalid => SttAvailabilityKind.ModelInvalid,
            _ => SttAvailabilityKind.RuntimeMissing,
        }, p.Reason, p.ModelPath);
    }
}
