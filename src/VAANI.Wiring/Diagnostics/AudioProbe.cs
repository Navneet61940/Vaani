// audio.json: capture + render devices (NAudio core audio), default flags, "Remote Audio" (RDP) detection, and a short level probe on the
// microphone that reports RMS / peak ONLY (the samples are summed and thrown away, nothing is kept). Honest failure when there is no device.
// Health ids: mic, mic_remote, mic_level. All device access sits behind two small interfaces so the logic is tested over fakes.
using System.Text.Json.Nodes;
using VAANI.Diagnostics;
using VAANI.Diagnostics.Probes;

namespace VAANI.Wiring.Diagnostics;

/// <summary>One audio endpoint. <see cref="Flow"/> = "capture" | "render".</summary>
public sealed record AudioEndpoint(string Name, string Flow, string State, bool IsDefault, bool IsDefaultCommunications);

public interface IAudioEndpointSource
{
    IReadOnlyList<AudioEndpoint> List();
}

/// <summary>Result of the level probe: loudness numbers only.</summary>
public sealed record InputLevelResult(bool Ok, string? Error, double Rms, double Peak, int Blocks, double Seconds);

public interface IInputLevelMeter
{
    Task<InputLevelResult> MeasureAsync(TimeSpan duration, int deviceIndex, CancellationToken ct);
}

/// <summary>Endpoints through the Windows core audio API (NAudio MMDeviceEnumerator).</summary>
public sealed class NAudioEndpointSource : IAudioEndpointSource
{
    public IReadOnlyList<AudioEndpoint> List()
    {
        var list = new List<AudioEndpoint>();
        using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        foreach (var flow in new[] { NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DataFlow.Render })
        {
            string? defId = null, defComm = null;
            try { using var d = en.GetDefaultAudioEndpoint(flow, NAudio.CoreAudioApi.Role.Console); defId = d.ID; } catch (Exception) { /* no default device of this kind */ }
            try { using var d = en.GetDefaultAudioEndpoint(flow, NAudio.CoreAudioApi.Role.Communications); defComm = d.ID; } catch (Exception) { }
            foreach (var dev in en.EnumerateAudioEndPoints(flow, NAudio.CoreAudioApi.DeviceState.All))
            {
                using (dev)
                {
                    string name; try { name = dev.FriendlyName; } catch (Exception) { name = "(unnamed device)"; }
                    list.Add(new AudioEndpoint(name, flow == NAudio.CoreAudioApi.DataFlow.Capture ? "capture" : "render", dev.State.ToString(),
                        defId is not null && dev.ID == defId, defComm is not null && dev.ID == defComm));
                }
            }
        }
        return list;
    }
}

/// <summary>Level probe over the Native live microphone source (default device when index is -1). Samples are measured and discarded.</summary>
public sealed class NativeInputLevelMeter : IInputLevelMeter
{
    private readonly Func<VAANI.Native.Mic.IMicFrameSource> _factory;
    public NativeInputLevelMeter(Func<VAANI.Native.Mic.IMicFrameSource>? factory = null) => _factory = factory ?? (() => new VAANI.Native.Mic.NAudioMicFrameSource());

    public async Task<InputLevelResult> MeasureAsync(TimeSpan duration, int deviceIndex, CancellationToken ct)
    {
        using var src = _factory();
        double sumSq = 0, peak = 0; long samples = 0; int blocks = 0;
        var gate = new object();
        void OnFrame(short[] pcm)
        {
            lock (gate)
            {
                blocks++;
                foreach (var s in pcm) { var v = s / 32768.0; sumSq += v * v; var a = Math.Abs(v); if (a > peak) peak = a; }
                samples += pcm.Length;
            }
        }
        src.Frame += OnFrame;
        var start = src.Start(deviceIndex);
        if (!start.Started) return new InputLevelResult(false, start.Failure + ": " + start.Detail, 0, 0, 0, 0);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try { await Task.Delay(duration, ct).ConfigureAwait(false); }
        finally { src.Frame -= OnFrame; src.Stop(); }
        lock (gate)
        {
            var rms = samples == 0 ? 0 : Math.Sqrt(sumSq / samples);
            return new InputLevelResult(true, null, rms, peak, blocks, sw.Elapsed.TotalSeconds);
        }
    }
}

public sealed class AudioProbe : ProbeBase
{
    public override string Name => "audio";

    private readonly IAudioEndpointSource _endpoints;
    private readonly IInputLevelMeter _meter;
    private readonly Func<int> _deviceIndex;
    private readonly Func<string?> _levelSkipReason;
    private readonly TimeSpan _levelDuration;

    /// <param name="deviceIndex">The microphone number of the setting voice.input.device (-1 = default).</param>
    /// <param name="levelSkipReason">Non-null = do not open the microphone now (Vaani is listening on it); the text is reported as the reason.</param>
    public AudioProbe(IAudioEndpointSource? endpoints = null, IInputLevelMeter? meter = null, Func<int>? deviceIndex = null, Func<string?>? levelSkipReason = null, TimeSpan? levelDuration = null)
    {
        _endpoints = endpoints ?? new NAudioEndpointSource();
        _meter = meter ?? new NativeInputLevelMeter();
        _deviceIndex = deviceIndex ?? (() => -1);
        _levelSkipReason = levelSkipReason ?? (() => null);
        _levelDuration = levelDuration ?? TimeSpan.FromSeconds(2);
    }

    public static bool IsRemoteAudio(string? deviceName) => deviceName?.Contains("Remote Audio", StringComparison.OrdinalIgnoreCase) == true;

    protected override async Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var health = new List<HealthItem>();
        var root = new JsonObject();
        IReadOnlyList<AudioEndpoint> all;
        try { all = _endpoints.List(); }
        catch (Exception e)
        {
            root["devices_error"] = e.GetType().Name + ": " + LogRedaction.Apply(e.Message);
            health.Add(new HealthItem("mic", HealthStatus.Red, "health.mic.title", "audio devices could not be listed (" + e.GetType().Name + ")", "health.mic.fix"));
            return new ProbeOutcome(root, health, "audio devices could not be listed");
        }
        root["capture"] = Devices(all, "capture");
        root["render"] = Devices(all, "render");

        var capture = all.Where(d => d.Flow == "capture").ToList();
        var active = capture.Where(d => d.State.Contains("Active", StringComparison.OrdinalIgnoreCase)).ToList();
        var defaultCapture = capture.FirstOrDefault(d => d.IsDefault) ?? active.FirstOrDefault();
        health.Add(active.Count > 0
            ? new HealthItem("mic", HealthStatus.Green, "health.mic.title", $"{active.Count} microphone(s); default: {defaultCapture?.Name ?? "?"}")
            : new HealthItem("mic", HealthStatus.Red, "health.mic.title", "no active microphone found (devices: " + capture.Count + ")", "health.mic.fix"));

        var remote = capture.Concat(all.Where(d => d.Flow == "render")).Where(d => IsRemoteAudio(d.Name)).ToList();
        root["remote_audio_devices"] = new JsonArray(remote.Select(d => (JsonNode?)JsonValue.Create(d.Flow + ": " + d.Name)).ToArray());
        var defaultIsRemote = defaultCapture is not null && IsRemoteAudio(defaultCapture.Name);
        health.Add(defaultIsRemote
            ? new HealthItem("mic_remote", HealthStatus.Amber, "health.mic_remote.title", "the default microphone is '" + defaultCapture!.Name + "' (Remote Desktop audio)", "health.mic_remote.fix")
            : new HealthItem("mic_remote", HealthStatus.Green, "health.mic_remote.title", remote.Count > 0 ? "Remote Audio devices exist but the default microphone is not one of them" : "no Remote Audio microphone"));

        // level probe: a few seconds of the default microphone, numbers only
        var skip = _levelSkipReason();
        if (active.Count == 0)
        {
            root["level_probe"] = new JsonObject { ["skipped"] = "no active microphone" };
            health.Add(new HealthItem("mic_level", HealthStatus.Red, "health.mic_level.title", "no level could be measured: no active microphone", "health.mic_level.fix"));
        }
        else if (skip is not null)
        {
            root["level_probe"] = new JsonObject { ["skipped"] = skip };
            health.Add(new HealthItem("mic_level", HealthStatus.Green, "health.mic_level.title", "level probe skipped: " + skip));
        }
        else
        {
            InputLevelResult r;
            try { r = await _meter.MeasureAsync(_levelDuration, _deviceIndex(), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { r = new InputLevelResult(false, e.GetType().Name + ": " + e.Message, 0, 0, 0, 0); }
            root["level_probe"] = new JsonObject
            {
                ["ok"] = r.Ok, ["error"] = r.Error is null ? null : LogRedaction.Apply(r.Error), ["seconds"] = Math.Round(r.Seconds, 2), ["blocks"] = r.Blocks,
                ["rms"] = Math.Round(r.Rms, 5), ["peak"] = Math.Round(r.Peak, 5),
                ["rms_dbfs"] = r.Rms > 0 ? Math.Round(20 * Math.Log10(r.Rms), 1) : null, ["peak_dbfs"] = r.Peak > 0 ? Math.Round(20 * Math.Log10(r.Peak), 1) : null,
                ["kept_audio"] = false,
            };
            health.Add(ClassifyLevel(r));
        }
        return new ProbeOutcome(root, health);
    }

    /// <summary>Pure rule (tested): is the measured background level plausible for a working microphone?</summary>
    public static HealthItem ClassifyLevel(InputLevelResult r)
    {
        const string title = "health.mic_level.title", fix = "health.mic_level.fix";
        if (!r.Ok) return new HealthItem("mic_level", HealthStatus.Red, title, "the microphone did not open: " + LogRedaction.Apply(r.Error ?? "unknown"), fix);
        if (r.Blocks == 0) return new HealthItem("mic_level", HealthStatus.Red, title, "the microphone opened but delivered no audio", fix);
        if (r.Peak <= 0) return new HealthItem("mic_level", HealthStatus.Red, title, "digital silence (peak 0): the microphone is muted, disabled or the wrong device", fix);
        if (r.Peak >= 0.99) return new HealthItem("mic_level", HealthStatus.Amber, title, $"the input clips (peak {r.Peak:F2}): the gain is too high", fix);
        if (r.Rms < 0.0003 && r.Peak < 0.003) return new HealthItem("mic_level", HealthStatus.Amber, title, $"very low level (rms {r.Rms:F5}, peak {r.Peak:F4}): the gain may be too low or the microphone muted", fix);
        return new HealthItem("mic_level", HealthStatus.Green, title, $"background level rms {r.Rms:F4}, peak {r.Peak:F3} over {r.Seconds:F1} s");
    }

    private static JsonArray Devices(IReadOnlyList<AudioEndpoint> all, string flow) =>
        new(all.Where(d => d.Flow == flow).Select(d => (JsonNode?)new JsonObject
        {
            ["name"] = d.Name, ["state"] = d.State, ["default"] = d.IsDefault, ["default_communications"] = d.IsDefaultCommunications, ["remote_audio"] = IsRemoteAudio(d.Name),
        }).ToArray());
}
