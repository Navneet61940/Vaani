// voicemic as Vaani's alternative speech-to-text engine (setting stt.engine = voicemic). Vaani keeps capturing the microphone itself (NAudio,
// device selection, Remote Audio detection, NoSound faults) and streams 16 kHz mono PCM to the sidecar while the user speaks: partial text
// arrives during the utterance, the final text right after it. A whole WAV (push-to-talk, Test speech) goes through the same session.
// CONFIDENCE: voicemic gives no probability. Every voicemic result carries the FIXED value 0.70 (docs/VOICEMIC_STT.md): above the default
// minimum 0.60 for normal spoken commands, below the 0.80 a spoken Level 3 / 4 act needs (those wait for a typed yes) and below the 0.85
// the voice guard needs for a destructive verb (refused) - so voicemic alone can never authorise a sensitive or destructive action.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using VAANI.App.Interact;
using VAANI.Native.Mic;

namespace VAANI.Native.Stt.VoiceMic;

public enum VoiceMicProbeKind { Ready, PythonMissing, ScriptMissing, ModelMissing, ModelInvalid }

/// <summary>Cheap preflight (files only, nothing is started). Reason is the exact English cause (null when Ready).</summary>
public sealed record VoiceMicProbe(VoiceMicProbeKind Kind, string? Reason, string? PythonPath, string? ScriptPath, string? ModelPath)
{
    public bool IsReady => Kind == VoiceMicProbeKind.Ready;
}

public sealed class VoiceMicTranscriber : IWavTranscriber, IStreamingSpeechToText, IDisposable
{
    public const string EngineName = "voicemic";
    public const string SettingPython = "stt.voicemic.python";
    public const string SettingModel = "stt.voicemic.model";
    public const string SettingScript = "stt.voicemic.script";
    public const string SettingThreads = "stt.voicemic.threads";
    /// <summary>The fixed confidence of every voicemic result (the engine reports none). Must stay below PermissionManager.VoiceSensitiveConfidence (0.80).</summary>
    public const double FixedConfidence = 0.70;
    /// <summary>Smallest believable model file (shruti.cact is 29.5 MB).</summary>
    public const long MinModelBytes = 1024 * 1024;

    private readonly Func<string, string?> _settings;
    private readonly Func<VoiceMicSidecarOptions, VoiceMicSidecar> _sidecarFactory;
    private readonly Func<string, bool> _exists;
    private readonly Func<string, long?> _length;
    private readonly Func<IEnumerable<string>> _pythonCandidates;
    private readonly string _defaultModel;
    private readonly Func<string?> _defaultScript;
    private readonly object _gate = new();
    private VoiceMicSidecar? _sidecar;
    private StreamingSttMetrics? _last;
    private bool _disposed;

    /// <summary>Send timeout per step and the wait for the rest of the text after "stop".</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan FinishTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <param name="settings">Reads stt.voicemic.* (null = not set).</param>
    /// <param name="sidecarFactory">Creates the sidecar for given options (tests pass a fake launcher). Null = the real child process.</param>
    /// <param name="fileExists">File check (tests). Null = File.Exists.</param>
    /// <param name="pythonCandidates">Where to look for python.exe when the setting is empty. Null = %USERPROFILE%\.voicemic\venv, PATH.</param>
    /// <param name="defaultModel">Model when the setting is empty. Null = %USERPROFILE%\.voicemic\shruti.cact.</param>
    /// <param name="defaultScript">Script when the setting is empty. Null = voicemic-sidecar\server.py next to the app, else tools\voicemic-sidecar\server.py above it.</param>
    public VoiceMicTranscriber(Func<string, string?> settings, Func<VoiceMicSidecarOptions, VoiceMicSidecar>? sidecarFactory = null,
        Func<string, bool>? fileExists = null, Func<IEnumerable<string>>? pythonCandidates = null, string? defaultModel = null,
        Func<string?>? defaultScript = null, Func<string, long?>? fileLength = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _exists = fileExists ?? File.Exists;
        _sidecarFactory = sidecarFactory ?? (o => new VoiceMicSidecar(o, null, _exists));
        _length = fileLength ?? (p => { try { return new FileInfo(p).Length; } catch (Exception) { return null; } });
        _pythonCandidates = pythonCandidates ?? DefaultPythonCandidates;
        _defaultModel = defaultModel ?? DefaultModelPath;
        _defaultScript = defaultScript ?? FindDefaultScript;
    }

    public static string DefaultModelPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".voicemic", "shruti.cact");

    public static IEnumerable<string> DefaultPythonCandidates()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".voicemic", "venv", "Scripts", "python.exe");
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (dir.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;   // the Store stub only opens the Store
            string p;
            try { p = Path.Combine(dir.Trim().Trim('"'), "python.exe"); } catch (Exception) { continue; }
            yield return p;
        }
    }

    public static string? FindDefaultScript()
    {
        var next = Path.Combine(AppContext.BaseDirectory, "voicemic-sidecar", "server.py");
        if (File.Exists(next)) return next;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "tools", "voicemic-sidecar", "server.py");
            if (File.Exists(p)) return p;
        }
        return next;
    }

    private string? Setting(string key) { try { var v = _settings(key)?.Trim().Trim('"'); return string.IsNullOrWhiteSpace(v) ? null : v; } catch (Exception) { return null; } }

    public string? PythonPath => Setting(SettingPython) ?? _pythonCandidates().FirstOrDefault(p => { try { return _exists(p); } catch (Exception) { return false; } });
    public string ModelPath => Setting(SettingModel) ?? _defaultModel;
    public string? ScriptPath => Setting(SettingScript) ?? _defaultScript();
    public int Threads => int.TryParse(Setting(SettingThreads), out var t) && t is >= 1 and <= 16 ? t : 2;

    /// <summary>Files only: python, script, model (size sane). Never starts the sidecar.</summary>
    public VoiceMicProbe Probe()
    {
        var py = PythonPath; var script = ScriptPath; var model = ModelPath;
        if (py is null || !_exists(py))
            return new(VoiceMicProbeKind.PythonMissing, py is null
                ? $"no python.exe with voicemic was found: set '{SettingPython}' to the python.exe of the voicemic venv"
                : $"python.exe was not found at '{py}' (setting '{SettingPython}')", py, script, model);
        if (script is null || !_exists(script))
            return new(VoiceMicProbeKind.ScriptMissing, $"the voicemic sidecar script was not found ('{script ?? "voicemic-sidecar\\server.py"}'; setting '{SettingScript}')", py, script, model);
        if (!_exists(model))
            return new(VoiceMicProbeKind.ModelMissing, $"the voicemic model file '{model}' does not exist: run 'voicemic download' once or set '{SettingModel}'", py, script, model);
        if (_length(model) is { } len && len < MinModelBytes)
            return new(VoiceMicProbeKind.ModelInvalid, $"the voicemic model file is only {len} bytes: it is empty or cut off", py, script, model);
        return new(VoiceMicProbeKind.Ready, null, py, script, model);
    }

    /// <summary>The options the sidecar would run with now (null when the files are missing).</summary>
    public VoiceMicSidecarOptions? CurrentOptions()
    {
        var p = Probe();
        if (!p.IsReady) return null;
        return new VoiceMicSidecarOptions(p.PythonPath!, p.ScriptPath!, p.ModelPath!) { Threads = Threads };
    }

    /// <summary>The sidecar in use (created on first use; replaced when the settings change). Null before the first use.</summary>
    public VoiceMicSidecar? Sidecar { get { lock (_gate) return _sidecar; } }

    /// <summary>Forgets a sticky sidecar fault (Settings > Check / a changed setting).</summary>
    public void ResetFault() { lock (_gate) _sidecar?.ResetFault(); }

    private VoiceMicSidecar GetSidecar()
    {
        var probe = Probe();
        if (!probe.IsReady)
            throw new VoiceMicException(probe.Kind switch
            {
                VoiceMicProbeKind.PythonMissing => VoiceMicFaultKind.PythonMissing,
                VoiceMicProbeKind.ScriptMissing => VoiceMicFaultKind.ScriptMissing,
                _ => VoiceMicFaultKind.ModelMissing,
            }, probe.Reason ?? probe.Kind.ToString());
        var o = new VoiceMicSidecarOptions(probe.PythonPath!, probe.ScriptPath!, probe.ModelPath!) { Threads = Threads };
        VoiceMicSidecar? old = null;
        VoiceMicSidecar now;
        lock (_gate)
        {
            if (_disposed) throw new VoiceMicException(VoiceMicFaultKind.Disposed, "the voicemic engine was closed");
            if (_sidecar is null || _sidecar.Options.Key != o.Key) { old = _sidecar; _sidecar = _sidecarFactory(o); }
            now = _sidecar;
        }
        old?.Dispose();
        return now;
    }

    public bool IsStreamingActive => true;

    public void Prewarm()
    {
        try
        {
            if (!Probe().IsReady) return;
            var t = GetSidecar().EnsureReadyAsync(CancellationToken.None);
            _ = t.ContinueWith(static x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        catch (Exception) { /* the first utterance reports the reason */ }
    }

    public StreamingSttMetrics? LastMetrics { get { lock (_gate) return _last; } }
    internal void NoteMetrics(StreamingSttMetrics? m) { if (m is not null) lock (_gate) _last = m; }

    public IStreamingUtterance BeginUtterance(string languageTag) => new VoiceMicUtterance(this, languageTag);

    /// <summary>Starts the sidecar if needed and waits until it is ready (typed <see cref="VoiceMicException"/> otherwise).</summary>
    public Task<VoiceMicEndpoint> EnsureSidecarReadyAsync(CancellationToken ct = default) => GetSidecar().EnsureReadyAsync(ct);

    /// <summary>Engine label of a result: voicemic:shruti.cact;lang=hi;detected=hi (lang is always hi or en, never auto).</summary>
    internal string Label(string? languageTag, string? detected)
    {
        var lang = VoiceMicProtocol.MapLanguage(languageTag);
        string model; try { model = Path.GetFileName(ModelPath); } catch (Exception) { model = "?"; }
        return $"{EngineName}:{model};lang={lang}" + (string.IsNullOrEmpty(detected) ? "" : ";detected=" + detected);
    }

    /// <summary>Transcribes a whole 16-bit WAV (any rate / channels: converted to 16 kHz mono) through one sidecar session, as fast as it goes.</summary>
    public async Task<VoiceTranscription> TranscribeWavAsync(byte[] wav16kMono, string languageTag, string engine, CancellationToken ct)
    {
        short[] pcm;
        try
        {
            var f = WavAudio.ToWhisperInput(wav16kMono, out _);
            pcm = new short[f.Length];
            for (var i = 0; i < f.Length; i++) pcm[i] = (short)Math.Clamp((int)Math.Round(f[i] * 32767.0), short.MinValue, short.MaxValue);
        }
        catch (WavFormatException ex) { return new VoiceTranscription(false, "", 0, EngineName, $"audio not readable: {ex.Message}"); }
        if (pcm.Length < VoiceMicProtocol.SampleRate / 5) return new VoiceTranscription(false, "", 0, EngineName, "audio too short to transcribe");
        using var u = (VoiceMicUtterance)BeginUtterance(languageTag);
        const int block = 512;   // 32 ms, the sidecar's frame size
        for (var i = 0; i < pcm.Length; i += block) u.Feed(pcm[i..Math.Min(pcm.Length, i + block)]);
        return await u.FinishAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        VoiceMicSidecar? s;
        lock (_gate) { if (_disposed) return; _disposed = true; s = _sidecar; _sidecar = null; }
        s?.Dispose();
    }
}

/// <summary>One utterance: queued PCM is sent by a background pump (the audio thread never waits for the network), partials are raised as
/// they come, FinishAsync sends "stop" and returns the joined final text. Pause / Resume are sent in order with the audio.</summary>
internal sealed class VoiceMicUtterance : IStreamingUtterance
{
    private readonly VoiceMicTranscriber _owner;
    private readonly string _tag;
    private readonly Channel<object> _queue = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();
    private readonly Task<VoiceMicSessionResult> _pump;
    private long _samples;
    private double? _firstAudioAt, _firstPartialAt, _finishAt, _doneAt;
    private double _passSum, _passMax, _lagLast, _lagMax;
    private int _partials, _finals, _passes;
    private string? _language;
    private VoiceMicStats? _stats;
    private int _finished, _disposed;

    public VoiceMicUtterance(VoiceMicTranscriber owner, string languageTag)
    {
        _owner = owner; _tag = languageTag ?? "hinglish";   // no tag = the default language (Hinglish), never auto-detect
        _pump = Task.Run(PumpAsync);
    }

    public event Action<string>? Partial;

    public void Feed(short[] pcm16k)
    {
        if (pcm16k is null || pcm16k.Length == 0 || Volatile.Read(ref _finished) != 0) return;
        lock (_gate) { _firstAudioAt ??= _clock.Elapsed.TotalMilliseconds; _samples += pcm16k.Length; }
        _queue.Writer.TryWrite(pcm16k);
    }

    public void Pause() { if (Volatile.Read(ref _finished) == 0) _queue.Writer.TryWrite("pause"); }
    public void Resume() { if (Volatile.Read(ref _finished) == 0) _queue.Writer.TryWrite("resume"); }

    private async Task<VoiceMicSessionResult> PumpAsync()
    {
        var ct = _cts.Token;
        var ep = await _owner.EnsureSidecarReadyAsync(ct).ConfigureAwait(false);
        var uri = VoiceMicProtocol.VoiceUri(ep.Host, ep.Port, VoiceMicProtocol.MapLanguage(_tag));
        await using var session = await VoiceMicSession.ConnectAsync(uri, _owner.ConnectTimeout, ct).ConfigureAwait(false);
        session.Event += OnEvent;
        await foreach (var item in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            if (item is short[] pcm) await session.SendPcmAsync(VoiceMicProtocol.ToBytes(pcm), ct).ConfigureAwait(false);
            else if (item is string cmd) await session.SendCommandAsync(cmd, ct).ConfigureAwait(false);
        }
        lock (_gate) _finishAt ??= _clock.Elapsed.TotalMilliseconds;
        var r = await session.StopAsync(_owner.FinishTimeout, ct).ConfigureAwait(false);
        lock (_gate) { _doneAt = _clock.Elapsed.TotalMilliseconds; _stats = r.Stats; }
        return r;
    }

    private void OnEvent(VoiceMicEvent e)
    {
        string? partial = null;
        lock (_gate)
        {
            if (e.Language is { Length: > 0 } l) _language = l;
            switch (e.Type)
            {
                case "partial":
                    _partials++;
                    _firstPartialAt ??= _clock.Elapsed.TotalMilliseconds;
                    if (e.PassMs is { } p) { _passes++; _passSum += p; _passMax = Math.Max(_passMax, p); }
                    if (e.LagMs is { } g) { _lagLast = g; _lagMax = Math.Max(_lagMax, g); }
                    partial = e.PartialText;
                    break;
                case "final":
                    _finals++;
                    partial = null;
                    break;
            }
        }
        if (!string.IsNullOrWhiteSpace(partial)) { try { Partial?.Invoke(partial); } catch (Exception) { } }
    }

    public StreamingSttMetrics? Metrics
    {
        get
        {
            lock (_gate)
            {
                if (_firstAudioAt is null && _partials == 0 && _finals == 0) return null;
                var start = _firstAudioAt ?? 0;
                return new StreamingSttMetrics(_samples / (double)VoiceMicProtocol.SampleRate,
                    _firstPartialAt is { } fp ? Math.Round(fp - start, 1) : null,
                    _doneAt is { } d && _finishAt is { } f ? Math.Round(d - f, 1) : null,
                    _passes > 0 ? Math.Round(_passSum / _passes, 1) : null, _passes > 0 ? Math.Round(_passMax, 1) : null,
                    _partials > 0 ? Math.Round(_lagLast, 1) : null, _partials > 0 ? Math.Round(_lagMax, 1) : null,
                    _language, _partials, _finals, _stats?.RealtimeFactor);
            }
        }
    }

    public async Task<VoiceTranscription> FinishAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0) throw new InvalidOperationException("FinishAsync was already called");
        lock (_gate) _finishAt ??= _clock.Elapsed.TotalMilliseconds;
        _queue.Writer.TryComplete();
        VoiceMicSessionResult r;
        try
        {
            using var reg = ct.Register(() => { try { _cts.Cancel(); } catch (ObjectDisposedException) { } });
            r = await _pump.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (VoiceMicException e) { _owner.NoteMetrics(Metrics); return new VoiceTranscription(false, "", 0, VoiceMicTranscriber.EngineName, "voicemic: " + e.Message); }
        catch (Exception e) { _owner.NoteMetrics(Metrics); return new VoiceTranscription(false, "", 0, VoiceMicTranscriber.EngineName, "voicemic failed (" + e.GetType().Name + ")"); }
        _owner.NoteMetrics(Metrics);
        string? lang; lock (_gate) lang = _language;
        var label = _owner.Label(_tag, lang);
        var text = VoiceMicProtocol.JoinFinals(r.Finals);
        if (text.Length > 0) return new VoiceTranscription(true, text, VoiceMicTranscriber.FixedConfidence, label, null);
        if (r.Error is not null && !r.StoppedCleanly) return new VoiceTranscription(false, "", 0, label, "voicemic: " + r.Error);
        return new VoiceTranscription(false, "", 0, label, WhisperNetTranscriber.NoSpeechError);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _finished, 1);
        _queue.Writer.TryComplete();
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        _ = _pump.ContinueWith(t => { _ = t.Exception; _cts.Dispose(); }, TaskScheduler.Default);
    }
}
