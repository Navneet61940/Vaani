// voicemic.json: the optional voicemic speech-to-text engine (stt.engine = voicemic) - which python / sidecar script / model Vaani would use, the
// sidecar's state (pid, model load time, RAM, crashes, restarts, last fault) and, in an export, whether python can import voicemic. Never audio,
// never text. Health ids: voicemic_python, voicemic_model, voicemic_sidecar, voicemic_setup. With stt.engine = whisper nothing is required, so every
// item is Green ("not used") unless something is actually broken while chosen. voicemic_setup / "setup" = the installer's (or Start Menu) setup
// result from logs\voicemic-setup-result.json: state ok / failed / skipped + step name + exit code + time only (no text, no paths), plus whether
// the venv, the model and the cached engine library are there for this user.
using System.Diagnostics;
using System.Text.Json.Nodes;
using VAANI.Diagnostics;
using VAANI.Diagnostics.Probes;
using VAANI.Native.Stt.VoiceMic;
using VAANI.Wiring.Voice;

namespace VAANI.Wiring.Diagnostics;

public sealed class VoiceMicHealthProbe : ProbeBase
{
    public override string Name => "voicemic";

    private readonly Func<string, string?> _setting;
    private readonly Func<VoiceMicTranscriber?>? _running;
    private readonly Func<string, (bool Ok, string Detail)> _importCheck;
    private readonly Func<VoiceMicSetupResult?> _setupResult;
    private readonly Func<VoiceMicInstallState> _install;

    /// <param name="settingReader">stt.engine and stt.voicemic.*.</param>
    /// <param name="runningEngine">The runtime's voicemic engine (its sidecar state); null = no runtime in this process.</param>
    /// <param name="importCheck">Runs python and imports voicemic (export only). Null = the real check (15 s limit).</param>
    /// <param name="setupResult">The last setup result. Null = <see cref="VoiceMicSetupResult.Read"/> from the data root's logs folder.</param>
    /// <param name="install">What of the default install exists. Null = <see cref="VoiceMicInstall.Check"/> for this user.</param>
    public VoiceMicHealthProbe(Func<string, string?> settingReader, Func<VoiceMicTranscriber?>? runningEngine = null, Func<string, (bool Ok, string Detail)>? importCheck = null,
        Func<VoiceMicSetupResult?>? setupResult = null, Func<VoiceMicInstallState>? install = null)
    {
        _setupResult = setupResult ?? (() => VoiceMicSetupResult.Read());
        _install = install ?? (() => VoiceMicInstall.Check());
        _setting = settingReader ?? throw new ArgumentNullException(nameof(settingReader));
        _running = runningEngine;
        _importCheck = importCheck ?? ImportCheck;
    }

    protected override Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var chosen = SttEngineSelector.Parse(_setting(SttEngineSelector.SettingKey)) == SttEngineKind.VoiceMic;
        VoiceMicTranscriber? live = null;
        try { live = _running?.Invoke(); } catch (Exception) { live = null; }
        using var own = live is null ? new VoiceMicTranscriber(_setting) : null;   // path resolution only: nothing is started
        var vm = live ?? own!;
        var probe = vm.Probe();
        var root = new JsonObject
        {
            ["engine_setting"] = chosen ? "voicemic" : "whisper",
            ["preflight"] = probe.Kind.ToString(),
            ["preflight_reason"] = probe.Reason is null ? null : LogRedaction.Apply(probe.Reason),
            ["python"] = probe.PythonPath is null ? null : LogRedaction.Apply(probe.PythonPath),
            ["script_found"] = probe.ScriptPath is { } sp && File.Exists(sp),
            ["model_file"] = Path.GetFileName(probe.ModelPath ?? ""),
            ["keywords"] = new JsonArray(VoiceMicKeywords.All.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray()),
            ["fixed_confidence"] = VoiceMicTranscriber.FixedConfidence,
        };
        try
        {
            if (probe.ModelPath is { } mp && File.Exists(mp)) root["model_size_mb"] = Math.Round(new FileInfo(mp).Length / 1048576.0, 1);
        }
        catch (Exception e) { root["model_error"] = e.GetType().Name; }

        var health = new List<HealthItem>();
        const string notUsed = " (not used: stt.engine = whisper)";

        // python (+ the import check in an export, when the engine is chosen or python is there anyway)
        var pythonOk = probe.Kind != VoiceMicProbeKind.PythonMissing;
        string pythonDetail = pythonOk ? "python found: " + LogRedaction.Apply(probe.PythonPath ?? "") : LogRedaction.Apply(probe.Reason ?? "python.exe was not found");
        if (pythonOk && context.ForExport)
        {
            var (ok, detail) = SafeImport(probe.PythonPath!);
            root["import_check"] = new JsonObject { ["ok"] = ok, ["detail"] = LogRedaction.Apply(detail) };
            if (!ok) { pythonOk = false; pythonDetail = "python cannot import voicemic: " + LogRedaction.Apply(detail); }
            else pythonDetail += " (" + LogRedaction.Apply(detail) + ")";
        }
        health.Add(pythonOk || !chosen
            ? new HealthItem("voicemic_python", HealthStatus.Green, "health.voicemic_python.title", pythonDetail + (chosen ? "" : notUsed))
            : new HealthItem("voicemic_python", HealthStatus.Red, "health.voicemic_python.title", pythonDetail, "health.voicemic_python.fix"));

        long modelBytes = -1;
        try { if (probe.ModelPath is { } m2 && File.Exists(m2)) modelBytes = new FileInfo(m2).Length; } catch (Exception) { modelBytes = -1; }
        var modelOk = modelBytes >= VoiceMicTranscriber.MinModelBytes;
        var modelDetail = modelOk ? "model " + Path.GetFileName(probe.ModelPath ?? "") + $" ({modelBytes / 1048576.0:0.0} MB)"
            : modelBytes >= 0 ? $"the model file is only {modelBytes} bytes: it is empty or cut off"
            : $"the model file '{LogRedaction.Apply(probe.ModelPath ?? "")}' does not exist: run 'voicemic download' once or set stt.voicemic.model";
        health.Add(modelOk || !chosen
            ? new HealthItem("voicemic_model", HealthStatus.Green, "health.voicemic_model.title", modelDetail + (chosen ? "" : notUsed))
            : new HealthItem("voicemic_model", HealthStatus.Red, "health.voicemic_model.title", modelDetail, "health.voicemic_model.fix"));

        var s = vm.Sidecar;
        var side = new JsonObject
        {
            ["runtime_attached"] = live is not null,
            ["state"] = s?.State.ToString() ?? "NotStarted",
            ["pid"] = s?.ProcessId, ["load_ms"] = s?.Endpoint?.LoadMs, ["crashes"] = s?.Crashes, ["restarts"] = s?.Restarts,
            ["working_set_mb"] = s?.WorkingSetBytes is { } w ? Math.Round(w / 1048576.0, 1) : null,
            ["peak_working_set_mb"] = s?.PeakWorkingSetBytes is { } pk ? Math.Round(pk / 1048576.0, 1) : null,
            ["fault_kind"] = s?.Fault?.Kind.ToString(), ["fault"] = s?.Fault is { } f ? LogRedaction.Apply(f.Reason) : null,
        };
        root["sidecar"] = side;
        if (probe.ScriptPath is not { } script || !File.Exists(script))
            health.Add(new HealthItem("voicemic_sidecar", chosen ? HealthStatus.Red : HealthStatus.Green, "health.voicemic_sidecar.title",
                "the sidecar script voicemic-sidecar\\server.py was not found" + (chosen ? "" : notUsed), chosen ? "health.voicemic_sidecar.fix" : null));
        else if (s?.Fault is { } fault)
            health.Add(new HealthItem("voicemic_sidecar", chosen ? HealthStatus.Red : HealthStatus.Amber, "health.voicemic_sidecar.title",
                $"the sidecar failed ({fault.Kind}): {LogRedaction.Apply(fault.Reason)}", "health.voicemic_sidecar.fix"));
        else if (s is { State: VoiceMicSidecarState.Ready })
            health.Add(new HealthItem("voicemic_sidecar", HealthStatus.Green, "health.voicemic_sidecar.title",
                $"running (process {s.ProcessId}, model loaded in {s.Endpoint?.LoadMs:0} ms, restarts {s.Restarts})"));
        else if (live is null && chosen)
            health.Add(new HealthItem("voicemic_sidecar", HealthStatus.Amber, "health.voicemic_sidecar.title",
                "not checked: Vaani is not running in this process (the sidecar runs only inside Vaani)", "health.voicemic_sidecar.fix"));
        else
            health.Add(new HealthItem("voicemic_sidecar", HealthStatus.Green, "health.voicemic_sidecar.title",
                "not started yet (it starts when listening starts)" + (chosen ? "" : notUsed)));
        AddSetup(root, health, chosen);
        return Task.FromResult(new ProbeOutcome(root, health));
    }

    /// <summary>The installer's setup result (state only) and the default install's parts. Amber only for a failed setup while voicemic is not ready.</summary>
    private void AddSetup(JsonObject root, List<HealthItem> health, bool chosen)
    {
        VoiceMicSetupResult? r;
        try { r = _setupResult(); } catch (Exception) { r = new VoiceMicSetupResult("unreadable", "unknown", null, null, null); }
        VoiceMicInstallState inst;
        try { inst = _install(); } catch (Exception) { inst = new VoiceMicInstallState(false, false, false); }
        root["setup"] = new JsonObject
        {
            ["state"] = r?.State ?? "not_run",
            ["step"] = r?.Step,
            ["exit_code"] = r?.ExitCode,
            ["at"] = r?.At,
            ["source"] = r?.Source,
            ["venv_python"] = inst.VenvPython,
            ["model"] = inst.Model,
            ["engine_library_cached"] = inst.EngineLibrary,
        };
        var parts = inst.IsComplete ? "venv, model and engine library present" : "missing: " + inst.Missing;
        string detail = r is null ? "the setup has not run on this profile (" + parts + ")"
            : $"last setup: {r.State} (step {r.Step}" + (r.ExitCode is { } c ? $", code {c}" : "") + (r.At is { } at ? ", " + at : "") + (r.Source is { } so ? ", by " + so : "") + "); " + parts;
        var bad = r is { State: "failed" or "unreadable" } && !inst.IsComplete;
        health.Add(bad
            ? new HealthItem("voicemic_setup", chosen ? HealthStatus.Red : HealthStatus.Amber, "health.voicemic_setup.title", detail, "health.voicemic_setup.fix")
            : new HealthItem("voicemic_setup", HealthStatus.Green, "health.voicemic_setup.title", detail));
    }

    private (bool Ok, string Detail) SafeImport(string python)
    {
        try { return _importCheck(python); } catch (Exception e) { return (false, "the check failed (" + e.GetType().Name + ")"); }
    }

    /// <summary>python -I -c "import voicemic, cactus, websockets": prints the voicemic version. 15 s limit; the child is killed after it.</summary>
    public static (bool Ok, string Detail) ImportCheck(string python)
    {
        var psi = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-I", "-c", "import voicemic, cactus, websockets; print('voicemic ' + voicemic.__version__ + ', websockets ' + websockets.__version__)" }) psi.ArgumentList.Add(a);
        psi.Environment["HF_HUB_OFFLINE"] = "1"; psi.Environment["CACTUS_TELEMETRY"] = "0";
        using var p = Process.Start(psi);
        if (p is null) return (false, "python did not start");
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(15000)) { try { p.Kill(entireProcessTree: true); } catch (Exception) { } return (false, "python did not answer within 15 s"); }
        var o = outTask.GetAwaiter().GetResult().Trim(); var e = errTask.GetAwaiter().GetResult().Trim();
        if (p.ExitCode == 0) return (true, o);
        var last = e.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "exit code " + p.ExitCode;
        return (false, last.Length > 200 ? last[..200] : last);
    }
}
