using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Wiring;
using VAANI.Wiring.Voice;

namespace VAANI.Shell.Composition;

/// <summary>
/// IVoicePort over IVaaniRuntime: push-to-talk start/stop, the live caption (partial words) and the final sentence of a spoken turn.
/// The runtime's voice loop runs the turn itself, so <see cref="EngineRunsVoiceTurns"/> is true and the shell only shows what was heard.
/// "not available yet: ..." appears only when the runtime itself lists the microphone / speech-to-text as missing.
/// </summary>
public sealed class RuntimeVoicePort : RuntimePortBase, IVoicePort
{
    public RuntimeVoicePort(RuntimeHost host, IUiDispatcher ui) : base(host, ui) => Start();

    public event Action<string>? PartialHeard;
    public event Action<string>? FinalHeard;
    public bool EngineRunsVoiceTurns => true;

    public event Action<VoiceFaultNotice>? Faulted;
    public event Action<double>? LevelChanged;
    public event Action<VoicePhase, string?>? PhaseChanged;

    private IVoiceStatusSource? _status;

    protected override void Subscribe(IVaaniRuntime rt)
    {
        rt.Transcript += OnTranscript;
        var vs = rt.VoiceStatus;
        _status = vs;
        if (vs is null) return;
        vs.Fault += OnFault; vs.Level += OnLevel; vs.Phase += OnPhase;
    }

    protected override void Unsubscribe(IVaaniRuntime rt)
    {
        rt.Transcript -= OnTranscript;
        var vs = rt.VoiceStatus;
        if (vs is null) return;
        vs.Fault -= OnFault; vs.Level -= OnLevel; vs.Phase -= OnPhase;
        if (ReferenceEquals(_status, vs)) _status = null;
    }

    /// <summary>
    /// Whether the fault ends listening, from what the loop really does: no microphone / no live blocks / no speech-to-text model: listening does not start or stops;
    /// a failed transcription, a failed turn, a missing wake-word understanding for one sentence or a speech-output problem leave the ears open (the label then says so).
    /// An unknown kind never ends listening by guess: it is shown with its exact reason.
    /// </summary>
    public static bool EndsListening(VoiceFaultKind kind) => kind switch
    {
        VoiceFaultKind.MicUnavailable => true,
        VoiceFaultKind.MicStartFailed => true,
        VoiceFaultKind.SttNotInstalled => true,
        VoiceFaultKind.HandsFreeUnavailable => true,
        VoiceFaultKind.SttFailed => false,
        VoiceFaultKind.SttEmpty => false,
        VoiceFaultKind.NoSound => false,
        VoiceFaultKind.TtsUnavailable => false,
        VoiceFaultKind.TtsFailed => false,
        VoiceFaultKind.TurnFailed => false,
        VoiceFaultKind.WakeUnavailable => false,
        _ => false,
    };

    private void OnFault(VoiceFault f)
    {
        var n = new VoiceFaultNotice(f.Kind.ToString(), f.PlainReason ?? "", EndsListening(f.Kind), f.At);
        Ui.Post(() => Faulted?.Invoke(n));
    }

    private void OnLevel(VoiceLevel l) { var v = l.Rms; Ui.Post(() => LevelChanged?.Invoke(v)); }

    private void OnPhase(VoiceListenPhase p, string? text)
    {
        var phase = p switch
        {
            VoiceListenPhase.Off => VoicePhase.Off,
            VoiceListenPhase.Listening => VoicePhase.Listening,
            VoiceListenPhase.HearingSpeech => VoicePhase.HearingSpeech,
            VoiceListenPhase.Transcribing => VoicePhase.Transcribing,
            VoiceListenPhase.Heard => VoicePhase.Heard,
            VoiceListenPhase.NoSound => VoicePhase.NoSound,
            _ => VoicePhase.Listening,
        };
        Ui.Post(() => PhaseChanged?.Invoke(phase, text));
    }

    public PortResult SpeechToTextAvailability
    {
        get
        {
            if (NotReady() is { } nr) return nr;
            return _status is { } vs ? Map(vs.SpeechToText) : Availability;
        }
    }

    public PortResult RecheckSpeechToText()
    {
        if (NotReady() is { } nr) return nr;
        return _status is { } vs ? Map(vs.RecheckSpeechToText()) : Availability;
    }

    public async Task<PortResult> RecheckSpeechToTextAsync(CancellationToken ct)
    {
        if (NotReady() is { } nr) return nr;
        if (_status is not { } vs) return Availability;
        try { return Map(await vs.RecheckSpeechToTextAsync(ct).ConfigureAwait(false)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new PortResult(false, "the speech-to-text check failed - " + VAANI.Shell.ViewModels.RuntimeText.Describe(ex)); }
    }

    public void SetWindowActive(bool active)
    {
        try { _status?.SetWindowActive(active); } catch (Exception) { /* a status source that cannot take the hint must never break the window */ }
    }

    private static PortResult Map(SttAvailability a) =>
        a.IsAvailable ? PortResult.Ok() : new PortResult(false, string.IsNullOrWhiteSpace(a.Reason) ? "speech-to-text is not available (" + a.Kind + ")" : a.Reason!);

    public PortResult Availability
    {
        get
        {
            if (NotReady() is { } nr) return nr;
            return MicProblem(Host.Runtime!) is { } reason ? PortResult.Unavailable(reason) : PortResult.Ok();
        }
    }

    private static string? MicProblem(IVaaniRuntime rt)
    {
        var list = rt.Unavailable;
        var mic = list.FirstOrDefault(u => u.Id == "microphone") ?? list.FirstOrDefault(u => u.Id == "speech_to_text");
        return mic?.PlainReason;
    }

    public Task<PortResult> StartListeningAsync(CancellationToken ct)
    {
        if (NotReady() is { } nr) return Task.FromResult(nr);
        var rt = Host.Runtime!;
        if (MicProblem(rt) is { } reason) return Task.FromResult(PortResult.Unavailable(reason));
        try
        {
            return Task.FromResult(rt.StartListening()
                ? PortResult.Ok()
                : PortResult.Unavailable("the microphone could not be started (the runtime reported it is not available)"));
        }
        catch (Exception ex) { return Task.FromResult(new PortResult(false, "the microphone could not be started - " + VAANI.Shell.ViewModels.RuntimeText.Describe(ex))); }
    }

    public Task<PortResult> StopListeningAsync(CancellationToken ct)
    {
        if (NotReady() is { } nr) return Task.FromResult(nr);
        try { Host.Runtime!.StopListening(); return Task.FromResult(PortResult.Ok()); }
        catch (Exception ex) { return Task.FromResult(new PortResult(false, "listening could not be stopped - " + VAANI.Shell.ViewModels.RuntimeText.Describe(ex))); }
    }

    public Task<PortResult> StopSpeakingAsync(CancellationToken ct)
    {
        if (NotReady() is { } nr) return Task.FromResult(nr);
        try { Host.Runtime!.StopSpeech(); return Task.FromResult(PortResult.Ok()); }
        catch (Exception ex) { return Task.FromResult(new PortResult(false, "speech could not be stopped - " + VAANI.Shell.ViewModels.RuntimeText.Describe(ex))); }
    }

    private void OnTranscript(TranscriptEvent e)
    {
        if (!string.Equals(e.Source, "voice", StringComparison.Ordinal)) return; // the typed echo is shown by the conversation itself
        var text = e.Text ?? "";
        Ui.Post(() => { if (e.IsFinal) FinalHeard?.Invoke(text); else PartialHeard?.Invoke(text); });
    }
}
