using System;
using System.Collections.Generic;
using VAANI.Shell.Theme;

namespace VAANI.Shell.Tray;

public enum TrayCommandId { Open = 1, StopAll = 2, KillSwitch = 3, Quit = 4 }

/// <summary>One row of the tray menu. Separator rows have no command.</summary>
public sealed record TrayMenuItem(TrayCommandId? Id, string Text, bool Checked = false, bool Enabled = true)
{
    public bool IsSeparator => Id is null;
}

/// <summary>
/// Pure tray menu: Open, Stop all, Kill switch (checked while engaged), Quit. Every action is injected, so the model is
/// testable without a tray icon, a window or a hotkey. The kill switch is a toggle: choosing it flips the live state.
/// </summary>
public sealed class TrayMenuModel
{
    private readonly Action _open, _stopAll, _quit;
    private readonly Func<bool> _killSwitchOn;
    private readonly Action<bool> _setKillSwitch;
    private readonly Func<UiLanguage> _language;

    public TrayMenuModel(Action open, Action stopAll, Func<bool> killSwitchOn, Action<bool> setKillSwitch, Action quit, Func<UiLanguage>? language = null)
    {
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _stopAll = stopAll ?? throw new ArgumentNullException(nameof(stopAll));
        _killSwitchOn = killSwitchOn ?? throw new ArgumentNullException(nameof(killSwitchOn));
        _setKillSwitch = setKillSwitch ?? throw new ArgumentNullException(nameof(setKillSwitch));
        _quit = quit ?? throw new ArgumentNullException(nameof(quit));
        _language = language ?? (() => UiText.Language);
    }

    public IReadOnlyList<TrayMenuItem> Items()
    {
        var lang = _language();
        string T(string en, string hi, string hinglish) => lang switch { UiLanguage.Hindi => hi, UiLanguage.Hinglish => hinglish, _ => en };
        return new[]
        {
            new TrayMenuItem(TrayCommandId.Open, T("Open Vaani", "वाणी खोलें", "Vaani kholein")),
            new TrayMenuItem(TrayCommandId.StopAll, T("Stop all", "सब रोकें", "Sab rokein")),
            new TrayMenuItem(TrayCommandId.KillSwitch, T("Kill switch", "किल स्विच", "Kill switch"), Checked: _killSwitchOn()),
            new TrayMenuItem(null, ""),
            new TrayMenuItem(TrayCommandId.Quit, T("Quit", "बाहर निकलें", "Band karein")),
        };
    }

    /// <summary>Runs the command. Returns false for an unknown id (nothing happens).</summary>
    public bool Invoke(TrayCommandId id)
    {
        switch (id)
        {
            case TrayCommandId.Open: _open(); return true;
            case TrayCommandId.StopAll: _stopAll(); return true;
            case TrayCommandId.KillSwitch: _setKillSwitch(!_killSwitchOn()); return true;
            case TrayCommandId.Quit: _quit(); return true;
            default: return false;
        }
    }
}

public enum CloseDecision { CloseApp, HideToTray }

/// <summary>
/// What closing the main window does. Hides to the tray ONLY when the setting `ui.minimizeToTray` is on (default off),
/// the tray icon really exists, and the app is not already quitting. A missing tray never traps the user: the window closes.
/// </summary>
public static class MinimizeToTrayPolicy
{
    public const string SettingKey = "ui.minimizeToTray";

    public static CloseDecision Decide(Func<bool> minimizeToTraySetting, bool trayAvailable, bool quitRequested)
    {
        ArgumentNullException.ThrowIfNull(minimizeToTraySetting);
        if (quitRequested || !trayAvailable) return CloseDecision.CloseApp;
        return minimizeToTraySetting() ? CloseDecision.HideToTray : CloseDecision.CloseApp;
    }
}
