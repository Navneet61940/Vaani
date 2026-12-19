// EXAMINER (EX-d-work-ui) Area 10: labels in English / Hindi / Hinglish, language switching, empty states.
using System.Text.RegularExpressions;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Integration;
using Xunit;

namespace VAANI.Tests.Examiner.Ui;

public class UiLabelTests
{
    // UiText.Language is process-wide static state; other tests may leave it non-English. Start every test from English.
    public UiLabelTests() { UiText.Language = UiLanguage.English; }

    private static readonly string[] NavAndStateKeys =
    {
        "rail.talk", "rail.research", "rail.screen", "rail.memory", "rail.settings", "work.title", "work.empty", "work.stop", "work.took", "send", "stopall",
        "empty.title", "empty.sub", "empty.hint", "input.placeholder", "research.title", "research.empty.title", "research.empty.sub", "research.limit",
        "memory.title", "memory.empty.title", "memory.empty.sub", "memory.limit", "ribbon.brain.na", "ribbon.provider.na", "ribbon.privacy.na",
    };

    [Fact, Trait("Examiner", "Check")]
    public void Every_key_the_views_ask_for_exists_so_no_bracketed_key_name_is_ever_shown()
    {
        var views = Path.Combine(UiKit.RepoRoot(), "src", "VAANI.Shell");
        var used = new HashSet<string>();
        foreach (var f in Directory.EnumerateFiles(views, "*.xaml", SearchOption.AllDirectories))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{th:(?:Live)?Loc\s+([A-Za-z0-9_.]+)\}")) used.Add(m.Groups[1].Value);
        Assert.True(used.Count > 30, "found only " + used.Count + " keys in the XAML");
        var missing = used.Where(k => !UiText.Has(k)).ToList();
        Assert.True(missing.Count == 0, "keys used in XAML but missing from UiText: " + string.Join(", ", missing));
    }

    [Fact, Trait("Examiner", "Check")]
    public void Hindi_has_a_real_Devanagari_text_for_every_key_that_has_words()
    {
        var bad = new List<string>();
        foreach (var k in UiText.Keys)
        {
            var en = UiText.Get(k, UiLanguage.English);
            var hi = UiText.Get(k, UiLanguage.Hindi);
            if (!en.Any(char.IsLetter)) continue;
            if (!ExamLang.HasDevanagari(hi) && !string.Equals(en, hi, StringComparison.Ordinal)) bad.Add(k + " => '" + hi + "'");
            if (string.IsNullOrWhiteSpace(hi)) bad.Add(k + " => empty");
        }
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
        // keys whose Hindi equals the English text must be brand / single-token labels, never a sentence
        var sameSentences = UiText.Keys.Where(k => UiText.Get(k, UiLanguage.English) == UiText.Get(k, UiLanguage.Hindi) && UiText.Get(k, UiLanguage.English).Contains(' ')).ToList();
        Assert.True(sameSentences.Count == 0, "Hindi falls back to an English sentence for: " + string.Join(", ", sameSentences));
    }

    [Fact, Trait("Examiner", "Check")]
    public void Hinglish_texts_that_exist_are_Roman_script_and_never_contain_Devanagari()
    {
        var bad = UiText.Keys.Where(k => UiText.HinglishText(k) is { Length: > 0 } h && ExamLang.HasDevanagari(h) && k != "settings.ui.hi").ToList();
        Assert.True(bad.Count == 0, string.Join(", ", bad));
    }

    // Finding EXD-15 (MEDIUM): Hinglish is a first-class language (USER_GUIDE_HINGLISH.md) but the Hinglish table only covers settings.* and screen.*;
    // every Talk / Work / Memory / Research / ribbon label silently shows English when the person picks Hinglish.
    [Fact, Trait("Examiner", "Defect")]
    public void EXD_15_the_main_window_labels_and_empty_states_exist_in_Hinglish()
    {
        var missing = NavAndStateKeys.Where(k => string.IsNullOrEmpty(UiText.HinglishText(k))).ToList();
        var all = UiText.Keys.Count(k => string.IsNullOrEmpty(UiText.HinglishText(k)));
        Assert.True(missing.Count == 0, $"{missing.Count}/{NavAndStateKeys.Length} main-window keys have no Hinglish text ({string.Join(", ", missing)}); {all}/{UiText.Keys.Count} keys overall fall back to English");
    }

    [Fact, Trait("Examiner", "Check")]
    public void Switching_the_UI_language_changes_the_labels_at_once_and_back()
    {
        var en = NavAndStateKeys.ToDictionary(k => k, k => UiText.Get(k, UiLanguage.English));
        using (new UiLangScope(UiLanguage.Hindi))
            foreach (var k in NavAndStateKeys) { Assert.Equal(UiText.Get(k, UiLanguage.Hindi), UiText.Get(k)); Assert.True(ExamLang.HasDevanagari(UiText.Get(k)), k); }
        using (new UiLangScope(UiLanguage.Hinglish))
            foreach (var k in NavAndStateKeys) Assert.False(ExamLang.HasDevanagari(UiText.Get(k)), k);
        foreach (var k in NavAndStateKeys) Assert.Equal(en[k], UiText.Get(k));
        Assert.Equal(UiLanguage.English, UiText.Language);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task The_display_language_box_applies_at_once_is_stored_and_survives_a_restart_in_all_three_languages()
    {
        using var sb = new ExamSandbox();
        try
        {
            await using (var a = await sb.StartRigAsync())
            {
                a.Vm.Settings.SelectedUiLanguage = UiLanguage.Hindi;
                Assert.Equal(UiLanguage.Hindi, UiText.Language);
                Assert.True(ExamLang.HasDevanagari(a.Vm.Settings.AboutText));
                Assert.True(await IntegrationRig.UntilAsync(() => a.SettingsPort.LoadDetailsAsync(default).Result.Value!.UiLanguageCode == "hi"));
                a.Vm.Settings.SelectedUiLanguage = UiLanguage.Hinglish;
                Assert.False(ExamLang.HasDevanagari(a.Vm.Settings.AboutText));
                Assert.NotEqual(UiText.Get("settings.about.text", UiLanguage.English), a.Vm.Settings.AboutText);
                Assert.True(await IntegrationRig.UntilAsync(() => a.SettingsPort.LoadDetailsAsync(default).Result.Value!.UiLanguageCode == "hinglish"));
            }
            UiText.Language = UiLanguage.English;
            await using var b = await sb.StartRigAsync();
            Assert.Equal(UiLanguage.Hinglish, UiText.Language);
            Assert.Equal(UiLanguage.Hinglish, b.Vm.Settings.SelectedUiLanguage);
        }
        finally { UiText.Language = UiLanguage.English; }
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Hindi)]
    [InlineData(UiLanguage.Hinglish)]
    public async Task Empty_states_say_plainly_that_there_is_nothing_in_every_language_and_show_no_raw_key(UiLanguage lang)
    {
        using var sb = new ExamSandbox();
        using var _ = new UiLangScope(lang);
        await using var rig = await sb.StartRigAsync();
        Assert.Empty(rig.Vm.Conversation.Turns);
        Assert.Empty(rig.Vm.WorkTray.Rows);
        Assert.False(rig.Vm.WorkTray.HasActive);
        Assert.True(rig.Vm.Memory.IsEmpty);
        Assert.True(rig.Vm.Research.IsEmpty);
        Assert.Equal(UiText.Get("work.empty"), rig.Vm.WorkTray.EmptyText);
        Assert.True(rig.Vm.WorkTray.Notice == "");
        Assert.DoesNotContain(UiKit.Strings(rig.Vm), s => Regex.IsMatch(s.Value, @"^\[[a-z]+(\.[a-z0-9]+)+\]$"));
        if (lang == UiLanguage.Hindi) Assert.True(ExamLang.HasDevanagari(rig.Vm.WorkTray.EmptyText));
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task The_language_chip_cycles_Hinglish_HI_EN_and_the_setting_is_the_one_sent_with_the_turn()
    {
        // owner decision 2026-12-13: no Auto. Hinglish is the default; the chip cycles Hinglish -> HI -> EN; an answer in another language never changes it
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r =>
        {
            r.Model.Plans["tell me one river fact"] = Wire.Reply("hindi", "गंगा भारत की सबसे लंबी नदी है।");
        });
        var chip = rig.Vm.Language;
        Assert.Equal("Hinglish", chip.Label);
        chip.Cycle(); Assert.Equal("HI", chip.Label);
        chip.Cycle(); Assert.Equal("EN", chip.Label);
        chip.Cycle(); Assert.Equal("Hinglish", chip.Label);
        await rig.TypeAsync("tell me one river fact");
        Assert.Contains("गंगा भारत की सबसे लंबी नदी है।", rig.TurnTexts);
        Assert.Equal("Hinglish", chip.Label);         // the model answered in Hindi: information only, the chip stays the setting
        Assert.Equal(VAANI.Shell.Ports.UserLanguage.Hinglish, chip.Override);
        Assert.Equal(VAANI.Shell.Ports.UserLanguage.Hindi, chip.Detected);
    }

    // Finding EXD-14 (MEDIUM): the microphone button text and tooltip ("Mic off", "Listening...", "Heard") are hard-coded English in MicViewModel.Label,
    // so a person who chose Hindi or Hinglish still reads an English mic button. Same for the runtime sentences in RuntimeText (English only by design note).
    [Theory, Trait("Examiner", "Defect")]
    [InlineData(UiLanguage.Hindi)]
    [InlineData(UiLanguage.Hinglish)]
    public void EXD_14_the_microphone_label_follows_the_display_language(UiLanguage lang)
    {
        using var _ = new UiLangScope(lang);
        var mic = new MicViewModel();
        var off = mic.Label;
        mic.StartListening();
        var listening = mic.Label;
        mic.Hear("namaste");
        var heard = mic.Label;
        var english = new[] { "Mic off", "Listening...", "Heard" };
        Assert.True(!english.Any(e => off.StartsWith(e) || listening.StartsWith(e) || heard.StartsWith(e)),
            $"[{lang}] mic labels are English: '{off}' / '{listening}' / '{heard}'");
    }
}
