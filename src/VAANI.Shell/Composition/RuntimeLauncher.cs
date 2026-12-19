using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.App.Composition;
using VAANI.Native.Mic;
using VAANI.Native.Tts;
using VAANI.Shell.ViewModels;
using VAANI.Wiring.Persistence;
using VAANI.Wiring.Assembly;

namespace VAANI.Shell.Composition;

/// <summary>
/// Builds the real runtime (VaaniRuntimeFactory.CreateDefaultAsync) for the app. Runs on a background task (RuntimeHost.StartAsync); a failure there is
/// shown in words by the host. The Windows speech output and the capture device are handed over when they can be created; whatever the runtime then
/// still lacks (no speech-to-text engine, no server-side stop) it reports itself in IVaaniRuntime.Unavailable.
/// </summary>
public static class RuntimeLauncher
{
    public static async Task<RuntimeStart> BuildDefaultAsync(CancellationToken ct, VaaniRuntimeOptions? options = null)
    {
        options ??= new VaaniRuntimeOptions();
        options.Host ??= new VaaniHostOptions();
        try { options.Host.VoiceOutput ??= new WindowsVoiceOutput(); } catch (Exception) { /* the runtime then reports the speaking voice as not available */ }
        options.Devices ??= VAANI.Native.Device.WindowsDevices.Create();   // the real device actions (battery, volume, folders, installed apps, browser)
        options.PiperVoice = true;   // setting voice.engine = piper uses the optional Piper voice when it is installed; the Windows voice is the default
        // 2026-12-14 Jarvis contract: never a dead end (the cloud brain -> her own small brain -> internet -> one question); her own settings; the one Windows click
        options.SelfBrainLadder = true;
        options.SettingsPages ??= new VAANI.Native.Device.WindowsSettingsPageOpener();
        options.MicrophoneAccess ??= new VAANI.Native.Device.WindowsMicrophoneAccess();
        // WT 2026-12-14: web form tasks in the person's own browser (UI Automation; every send / tick / press is asked; docs/HACKATHON_REGISTRATION_RUNBOOK.md)
        options.WebTasks ??= new VAANI.Wiring.WebTasks.WebTaskOptions { Driver = new VAANI.Native.Web.ChromeUiaPageDriver(new VAANI.Native.Web.SystemBrowserLauncher()) };
        try { options.Host.Microphone ??= new NAudioMicrophoneInput(); } catch (Exception) { /* the runtime then reports the microphone as not available */ }
        var parts = await VaaniRuntimeFactory.CreateDefaultAsync(options, ct).ConfigureAwait(false);
        // the real stores behind the Settings view: same settings service, secrets and gateway as the runtime, same provider definitions
        var store = new ProviderSettingsStore(parts.Graph.Settings, VaaniRuntimeFactory.DefaultDefinitions());
        var settings = new SettingsPortAdapter(store, parts.Gateway, parts.Secrets, parts.Graph.Settings, parts.Graph.Level3, parts.Runtime, InstalledVoiceNames)
        {
            OpenRouter = parts.OpenRouter,   // FX 2026-12-14 (D): the model picker of Settings > Brain & internet
        };
        return new RuntimeStart(parts.Runtime, new PermissionKillSwitch(parts.Graph.Permissions), settings);
    }

    /// <summary>Names of the voices Windows reports (OneCore + SAPI). The probe's own notes are not names; a failed probe yields an empty list and the settings view says so.</summary>
    public static IReadOnlyList<string> InstalledVoiceNames() =>
        new WindowsVoiceCatalog().Probe().Voices.Select(v => v.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
