using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Startup;
using VAANI.Shell.Theme;
using VAANI.Shell.Tray;
using VAANI.Storage;
using VAANI.Tests.Wiring.Persistence;
using Xunit;

namespace VAANI.Tests.Shell.Startup;

/// <summary>ui.language is read from the real (temp) SQLite settings table BEFORE a window exists; --lang overrides it; ui.minimizeToTray defaults off.</summary>
public class ShellStartupSettingsTests
{
    private static async Task<string> DbWith(W4aTemp t, params (string key, string value)[] rows)
    {
        var path = t.Path_("vaani.db");
        var db = new VaaniDatabase(path);
        await db.InitializeAsync();
        var repo = new SettingsRepository(db);
        foreach (var (k, v) in rows) await repo.SetAsync(k, v);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        return path;
    }

    [Theory]
    [InlineData("hi", UiLanguage.Hindi)]
    [InlineData("hinglish", UiLanguage.Hinglish)]
    [InlineData("en", UiLanguage.English)]
    public async Task Stored_ui_language_is_read_from_the_database(string code, UiLanguage expected)
    {
        using var t = new W4aTemp();
        var path = await DbWith(t, (SettingKeys.UiLanguage, code));
        var s = ShellStartupSettingsReader.Read(path);
        Assert.Equal(expected, s.Language);
        Assert.Null(s.Warning);
        Assert.False(s.MinimizeToTray);                           // default off
    }

    [Fact]
    public async Task Minimize_to_tray_is_read_and_anything_but_on_means_off()
    {
        using var t = new W4aTemp();
        Assert.True(ShellStartupSettingsReader.Read(await DbWith(t, (SettingKeys.MinimizeToTray, "on"))).MinimizeToTray);
        Assert.Equal("ui.minimizeToTray", SettingKeys.MinimizeToTray);
        Assert.Equal(MinimizeToTrayPolicy.SettingKey, SettingKeys.MinimizeToTray);
        foreach (var raw in new[] { "off", "", "maybe", "0" }) Assert.False(SettingKeys.ParseOn(raw));
        Assert.True(SettingKeys.ParseOn("TRUE"));
    }

    [Fact]
    public void A_missing_database_is_a_first_run_with_defaults_and_is_not_created()
    {
        using var t = new W4aTemp();
        var path = t.Path_("nope.db");
        var s = ShellStartupSettingsReader.Read(path);
        Assert.Equal(ShellStartupSettings.Defaults, s);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void An_unreadable_database_gives_defaults_and_a_warning_never_a_crash()
    {
        using var t = new W4aTemp();
        var path = t.Path_("vaani.db");
        File.WriteAllText(path, "this is not a sqlite database at all, just text to be unreadable");
        var s = ShellStartupSettingsReader.Read(path);
        Assert.Null(s.Language); Assert.False(s.MinimizeToTray);
        Assert.Contains("could not be read", s.Warning);
    }

    [Fact]
    public void An_unknown_stored_language_code_is_ignored()
    {
        var s = ShellStartupSettingsReader.FromSettings(new Dictionary<string, string> { [SettingKeys.UiLanguage] = "klingon" });
        Assert.Null(s.Language);
    }

    [Fact]
    public void Command_line_lang_overrides_the_stored_language_and_absent_lang_uses_the_stored_one()
    {
        var stored = new ShellStartupSettings(UiLanguage.Hindi, false, null);
        Assert.Equal(UiLanguage.Hinglish, ShellStartupSettingsReader.ResolveLanguage(ShellCommandLine.Parse(new[] { "--lang", "hinglish" }), stored));
        Assert.Equal(UiLanguage.English, ShellStartupSettingsReader.ResolveLanguage(ShellCommandLine.Parse(new[] { "--lang=en" }), stored));   // explicit en beats stored hi
        Assert.Equal(UiLanguage.Hindi, ShellStartupSettingsReader.ResolveLanguage(ShellCommandLine.Parse(Array.Empty<string>()), stored));
        Assert.Equal(UiLanguage.Hinglish, ShellStartupSettingsReader.ResolveLanguage(ShellCommandLine.Parse(Array.Empty<string>()), ShellStartupSettings.Defaults));   // owner 2026-12-13: Hinglish is the default screen language
    }

    [Fact]
    public void The_lang_error_text_lists_en_hi_and_hinglish()
    {
        Assert.Contains("en, hi or hinglish", ShellCommandLine.Parse(new[] { "--lang", "fr" }).Error);
        Assert.Contains("en, hi or hinglish", ShellCommandLine.Parse(new[] { "--lang" }).Error);
        Assert.Equal(UiLanguage.Hinglish, ShellCommandLine.Parse(new[] { "--lang", "hinglish" }).Language);
        Assert.True(ShellCommandLine.Parse(new[] { "--lang", "hinglish" }).LanguageGiven);
        Assert.False(ShellCommandLine.Parse(Array.Empty<string>()).LanguageGiven);
    }
}
