using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VAANI.Diagnostics;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.Shell.DiagnosticsUi;

internal static class DiagnosticsUiHelpers
{
    internal static IEnumerable<string> AllStrings(object o) =>
        o.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0).Select(p => { try { return p.GetValue(o); } catch { return null; } })
            .SelectMany(v => v switch { string s => new[] { s }, IEnumerable<string> e => e, _ => Array.Empty<string>() });
}

internal sealed class FakeTime : TimeProvider
{
    private readonly DateTimeOffset _now;
    public FakeTime(DateTimeOffset now) => _now = now;
    public override DateTimeOffset GetUtcNow() => _now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

public class DiagnosticsViewModelTests
{
    private static (DiagnosticsSettingsViewModel vm, FakeDiagnostics svc, FakeSupport sup, MemorySettings set) Make(FakeDiagnostics? svc = null, string? savePath = @"C:\out\d.zip")
    {
        svc ??= new FakeDiagnostics(); var sup = new FakeSupport(); var set = new MemorySettings();
        var vm = new DiagnosticsSettingsViewModel(() => svc, set, null, sup, _ => savePath, _ => { }, new FakeTime(new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.Zero)));
        return (vm, svc, sup, set);
    }

    [Fact]
    public async Task Export_first_shows_the_plan_and_writes_nothing_until_confirmed()
    {
        var (vm, svc, _, _) = Make(new FakeDiagnostics { Plan = new ExportPlan(new[] { "system.json" }, 2, 4096, 5, true, true) });
        await vm.BeginExportAsync();
        Assert.True(vm.ExportPanelOpen); Assert.Empty(svc.Exports);
        Assert.False(vm.IncludeVoiceTakes); Assert.False(vm.IncludeSupportText);
        Assert.Contains("system.json", vm.PlanEntries);
    }

    [Fact]
    public async Task Voice_and_text_are_included_only_when_the_person_ticks_them()
    {
        var (vm, svc, _, _) = Make(new FakeDiagnostics { Plan = new ExportPlan(new[] { "a" }, 1, 1, 5, true, true) });
        await vm.BeginExportAsync(); await vm.ConfirmExportAsync();
        Assert.False(svc.Exports[0].IncludeVoiceTakes); Assert.False(svc.Exports[0].IncludeSupportText);
        await vm.BeginExportAsync(); vm.IncludeVoiceTakes = true; vm.IncludeSupportText = true; await vm.ConfirmExportAsync();
        Assert.True(svc.Exports[1].IncludeVoiceTakes); Assert.True(svc.Exports[1].IncludeSupportText);
    }

    [Fact]
    public async Task Ticks_are_ignored_when_the_plan_has_no_recordings_or_text()
    {
        var (vm, _, _, _) = Make();      // plan: 0 takes, no support text
        await vm.BeginExportAsync();
        vm.IncludeVoiceTakes = true; vm.IncludeSupportText = true;
        Assert.False(vm.IncludeVoiceTakes); Assert.False(vm.IncludeSupportText); Assert.NotEqual("", vm.VoiceTakesNote);
    }

    [Fact]
    public async Task Cancelling_the_save_dialog_exports_nothing_and_keeps_the_panel()
    {
        var (vm, svc, _, _) = Make(savePath: null);
        await vm.BeginExportAsync(); await vm.ConfirmExportAsync();
        Assert.Empty(svc.Exports); Assert.True(vm.ExportPanelOpen);
    }

    [Fact]
    public async Task A_good_export_shows_path_size_and_entry_count()
    {
        var (vm, _, _, _) = Make();
        await vm.BeginExportAsync(); await vm.ConfirmExportAsync();
        Assert.True(vm.ExportOk); Assert.Contains(@"C:\out\d.zip", vm.ExportResultText); Assert.Contains("4.0 KB", vm.ExportResultText); Assert.Contains("3", vm.ExportResultText);
        Assert.False(vm.ExportPanelOpen); Assert.False(vm.ExportBlocked);
    }

    [Fact]
    public async Task A_blocked_export_lists_entry_and_rule_and_is_not_shown_as_saved()
    {
        var (vm, _, _, _) = Make(new FakeDiagnostics { Result = new ExportResult(false, null, Array.Empty<string>(), new[] { new RedactionFinding("logs/a.jsonl", "jwt", 12) }, "blocked") });
        await vm.BeginExportAsync(); await vm.ConfirmExportAsync();
        Assert.True(vm.ExportBlocked); Assert.False(vm.ExportOk); Assert.Equal("", vm.ExportResultText);
        Assert.Contains("logs/a.jsonl", vm.Blocked[0].Text); Assert.Contains("jwt", vm.Blocked[0].Text);
    }

    [Fact]
    public async Task An_export_error_is_shown_in_words()
    {
        var (vm, _, _, _) = Make(new FakeDiagnostics { Result = new ExportResult(false, null, Array.Empty<string>(), Array.Empty<RedactionFinding>(), "disk full") });
        await vm.BeginExportAsync(); await vm.ConfirmExportAsync();
        Assert.False(vm.ExportOk); Assert.Contains("disk full", vm.ExportResultText);
    }

    [Fact]
    public async Task Support_mode_is_off_by_default_turns_on_with_a_24_hour_expiry_and_is_persisted()
    {
        var (vm, _, sup, set) = Make();
        Assert.False(vm.SupportModeOn); Assert.False(vm.SupportChipVisible);
        vm.SupportModeOn = true; await Task.Delay(50);
        Assert.True(vm.SupportChipVisible); Assert.Equal(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero), sup.ExpiresUtc);
        Assert.Contains("08:00", vm.SupportChipText);
        Assert.Equal(sup.ExpiresUtc!.Value.ToString("o"), set.Plain[SupportMode.SettingKey]);
        vm.SupportModeOn = false; await Task.Delay(50);
        Assert.False(vm.SupportChipVisible); Assert.Equal("", set.Plain[SupportMode.SettingKey]);
    }

    [Fact]
    public async Task Support_mode_is_restored_at_start_from_a_future_expiry_and_not_from_a_past_one()
    {
        var (vm, _, sup, set) = Make();
        set.Plain[SupportMode.SettingKey] = new DateTimeOffset(2026, 12, 13, 20, 0, 0, TimeSpan.Zero).ToString("o");
        await vm.RestoreSupportModeAsync();
        Assert.True(vm.SupportModeOn); Assert.NotNull(sup.ExpiresUtc);
        var (vm2, _, sup2, set2) = Make();
        set2.Plain[SupportMode.SettingKey] = new DateTimeOffset(2026, 12, 12, 20, 0, 0, TimeSpan.Zero).ToString("o");
        await vm2.RestoreSupportModeAsync();
        Assert.False(vm2.SupportModeOn); Assert.Null(sup2.ExpiresUtc);
    }

    [Fact]
    public async Task A_failed_support_mode_save_is_said_out_loud()
    {
        var (vm, _, _, set) = Make(); set.FailSave = true;
        vm.SupportModeOn = true; await Task.Delay(50);
        Assert.Contains("disk full", vm.SupportStatus);
    }

    [Fact]
    public async Task Health_rows_map_status_titles_and_fixes()
    {
        var (vm, _, _, _) = Make(new FakeDiagnostics { Health = new[]
        {
            new HealthItem("logs", HealthStatus.Green, "health.logs.title", "writable"),
            new HealthItem("mic", HealthStatus.Amber, "health.mic.title", "1 device", "health.mic.fix"),
            new HealthItem("stt_model", HealthStatus.Red, "health.stt_model.title", "missing", "health.stt_model.fix"),
            new HealthItem("odd", HealthStatus.Green, "health.not.a.key", "x"),
        } });
        await vm.RunHealthAsync();
        Assert.Equal(new[] { "ok", "warn", "bad", "ok" }, vm.HealthRows.Select(r => r.Tone).ToArray());
        Assert.Equal(UiText.Get("health.mic.title"), vm.HealthRows[1].Title);
        Assert.Equal(UiText.Get("health.mic.fix"), vm.HealthRows[1].Fix); Assert.Equal("", vm.HealthRows[0].Fix);
        Assert.Equal("odd", vm.HealthRows[3].Title);                       // an unknown key falls back to the id, never "[key]"
        Assert.Equal(UiText.Format("diag.health.summary", 2, 1, 1), vm.HealthSummary); Assert.Equal("bad", vm.HealthSummaryTone);
    }

    [Fact]
    public async Task A_sentinel_token_in_health_or_export_text_never_reaches_a_view_model_string()
    {
        var svc = new FakeDiagnostics
        {
            Health = new[] { new HealthItem("access", HealthStatus.Red, "health.access.title", "CF_Authorization=" + Sentinel.Jwt, "health.access.fix") },
            Result = new ExportResult(false, null, Array.Empty<string>(), Array.Empty<RedactionFinding>(), "failed " + Sentinel.Jwt),
        };
        var (vm, _, _, _) = Make(svc);
        await vm.RunHealthAsync(); await vm.BeginExportAsync(); await vm.ConfirmExportAsync();
        var strings = DiagnosticsUiHelpers.AllStrings(vm).Concat(vm.HealthRows.SelectMany(DiagnosticsUiHelpers.AllStrings)).ToList();
        Assert.DoesNotContain(strings, s => s.Contains("eyJ") || s.Contains(Sentinel.Jwt));
    }

    [Fact]
    public void Without_a_service_nothing_can_run_and_the_card_says_so()
    {
        var vm = new DiagnosticsSettingsViewModel(() => null, new MemorySettings(), null, new FakeSupport());
        Assert.False(vm.IsAvailable); Assert.NotEqual("", vm.UnavailableText);
        Assert.False(vm.ExportCommand.CanExecute(null)); Assert.False(vm.HealthCheckCommand.CanExecute(null)); Assert.False(vm.OpenLogFolderCommand.CanExecute(null));
    }

    [Fact]
    public void Changing_the_level_sets_it_on_the_service()
    {
        var (vm, svc, _, _) = Make();
        vm.SelectedLevel = KLogLevel.Debug;
        Assert.Equal(KLogLevel.Debug, svc.MinLevel);
    }
}

public class DiagnosticsUiTextTests
{
    private static readonly string[] HealthIds =
    {
        "logs", "mic", "mic_remote", "mic_level", "stt_model", "stt_runtime", "voices", "voices_hindi", "disk", "memory", "power_plan", "dns", "tls", "proxy",
        "brain", "audit", "support_mode", "probe_error",
        "voicemic_python", "voicemic_model", "voicemic_sidecar", "voicemic_setup",
    };

    [Fact]
    public void Every_health_item_of_docs_section_8_has_a_title_and_a_fix_in_all_three_languages()
    {
        foreach (var id in HealthIds)
            foreach (var kind in new[] { "title", "fix" })
            {
                var key = $"health.{id}.{kind}";
                Assert.True(UiText.Has(key), key);
                foreach (var lang in new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish })
                    Assert.False(string.IsNullOrWhiteSpace(UiText.Get(key, lang)), key + " " + lang);
            }
    }

    [Fact]
    public void The_diagnostics_table_is_registered_and_complete()
    {
        var table = UiText.ExtensionTables.Single(t => t.Source == "UiTextDiagnostics.cs");
        Assert.True(table.Entries.Count > 40, "entries: " + table.Entries.Count);
        Assert.All(table.Entries, e => { Assert.False(string.IsNullOrWhiteSpace(e.En)); Assert.False(string.IsNullOrWhiteSpace(e.Hi)); Assert.False(string.IsNullOrWhiteSpace(e.Hinglish)); });
    }

    [Fact]
    public void Placeholders_match_in_the_three_languages()
    {
        var table = UiText.ExtensionTables.Single(t => t.Source == "UiTextDiagnostics.cs");
        int Count(string s) => System.Text.RegularExpressions.Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Distinct().Count();
        foreach (var e in table.Entries) { Assert.Equal(Count(e.En), Count(e.Hi)); Assert.Equal(Count(e.En), Count(e.Hinglish)); }
    }
}
