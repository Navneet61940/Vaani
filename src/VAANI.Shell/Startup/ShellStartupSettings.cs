using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using VAANI.App.Composition;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Storage;

namespace VAANI.Shell.Startup;

/// <summary>The two stored settings the shell needs before any window exists. Warning is set when the store could not be read (defaults are then used, never hidden).</summary>
public sealed record ShellStartupSettings(UiLanguage? Language, bool MinimizeToTray, string? Warning)
{
    public static ShellStartupSettings Defaults { get; } = new(null, false, null);
}

/// <summary>
/// Reads ui.language and ui.minimizeToTray straight from the settings table (read only; it never creates the database), so the display language is
/// known BEFORE the first window is created. A missing database is a first run (defaults). A database that cannot be read gives defaults + a warning.
/// </summary>
public static class ShellStartupSettingsReader
{
    public static ShellStartupSettings Read(string? databasePath = null)
    {
        var path = databasePath ?? VaaniPaths.Default().DatabasePath;
        try
        {
            if (!File.Exists(path)) return ShellStartupSettings.Defaults;
            var all = Task.Run(() => new SettingsRepository(new VaaniDatabase(path)).GetAllAsync()).GetAwaiter().GetResult();
            return FromSettings(all);
        }
        catch (Exception ex)
        {
            return ShellStartupSettings.Defaults with { Warning = "the stored settings could not be read (" + ex.GetType().Name + "); defaults are used" };
        }
    }

    /// <summary>Pure mapping (tested): an unknown language code is ignored, anything but on/true/1/yes means minimize-to-tray is off.</summary>
    public static ShellStartupSettings FromSettings(IReadOnlyDictionary<string, string> all)
    {
        all.TryGetValue(SettingKeys.UiLanguage, out var lang);
        all.TryGetValue(SettingKeys.MinimizeToTray, out var tray);
        return new ShellStartupSettings(UiText.Parse(lang), SettingKeys.ParseOn(tray), null);
    }

    /// <summary>--lang on the command line wins; otherwise the stored ui.language; otherwise Hinglish (owner 2026-12-13: Hinglish is the default
    /// for the screen text as well as for the conversation).</summary>
    public static UiLanguage ResolveLanguage(ShellCommandLine commandLine, ShellStartupSettings stored) =>
        commandLine.LanguageGiven ? commandLine.Language : stored.Language ?? UiLanguage.Hinglish;
}
