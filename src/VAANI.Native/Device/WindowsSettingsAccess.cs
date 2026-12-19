// Where Windows itself needs the person's click (Jarvis contract 2026-12-14 point 1): Vaani opens the exact Windows Settings page and re-checks
// the state afterwards; she NEVER flips an OS consent, never types a password or a code, never bypasses UAC.
//   WindowsSettingsPageOpener  - opens ONLY an ms-settings: URI from the closed map WindowsSettingsPages (constant strings, never the person's words).
//   WindowsMicrophoneAccess    - reads the microphone privacy consent (HKCU CapabilityAccessManager ConsentStore\microphone "Value" and its
//                                NonPackaged entry for desktop apps) and whether a capture device exists. Read only.
using System;
using System.Diagnostics;
using System.Linq;
using VAANI.Brain.Actions;
using Microsoft.Win32;

namespace VAANI.Native.Device;

public sealed class WindowsSettingsPageOpener : ISettingsPageOpener
{
    private readonly Func<ProcessStartInfo, bool> _start;

    public WindowsSettingsPageOpener(Func<ProcessStartInfo, bool>? start = null)
    {
        _start = start ?? (psi => { using var p = Process.Start(psi); return true; });
    }

    public LaunchOutcome Open(string msSettingsUri)
    {
        try
        {
            // only a page of the closed map is ever opened
            if (WindowsSettingsPages.All.All(p => !string.Equals(p.Uri, msSettingsUri, StringComparison.Ordinal))) return LaunchOutcome.Failed;
            return _start(new ProcessStartInfo(msSettingsUri) { UseShellExecute = true }) ? LaunchOutcome.Started : LaunchOutcome.Failed;
        }
        catch (Exception) { return LaunchOutcome.Failed; }
    }
}

public sealed class WindowsMicrophoneAccess : IMicrophoneAccessProbe
{
    private const string ConsentKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    private readonly Func<int> _captureDevices;

    /// <param name="captureDevices">How many capture devices exist (default: the NAudio device list).</param>
    public WindowsMicrophoneAccess(Func<int>? captureDevices = null)
    {
        _captureDevices = captureDevices ?? (() => new VAANI.Native.Mic.NAudioMicDeviceCatalog().List().Count);
    }

    /// <summary>"Allow" / "Deny" of a consent value, null when unset / unreadable.</summary>
    public static bool? ParseConsent(object? value) => (value as string)?.Trim() switch
    {
        "Allow" => true,
        "Deny" => false,
        _ => null,
    };

    public bool? IsAvailable()
    {
        try
        {
            bool? global = null, desktop = null;
            using (var k = Registry.CurrentUser.OpenSubKey(ConsentKey)) global = ParseConsent(k?.GetValue("Value"));
            using (var k = Registry.CurrentUser.OpenSubKey(ConsentKey + @"\NonPackaged")) desktop = ParseConsent(k?.GetValue("Value"));
            if (global == false || desktop == false) return false;
            int devices;
            try { devices = _captureDevices(); } catch (Exception) { return null; }
            // an unset consent is Windows' default (allowed); only an explicit Deny blocks
            return devices > 0;
        }
        catch (Exception) { return null; }
    }
}
