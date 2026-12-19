// SU 2026-12-14: the page model of the redesigned Settings - search in three languages, Simple / Advanced, categories, per-setting reset,
// the undo toast, status chips and the "changed by Vaani" refresh. View-model only (no window).
using System;
using System.Linq;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.Shell.SettingsHub;

public class SettingsPageViewModelTests
{
    private static (SettingsViewModel Vm, DictSettingsPort Port, ManualTime Time) Make(Action<DictSettingsPort>? seed = null)
    {
        var port = new DictSettingsPort(); seed?.Invoke(port);
        var time = new ManualTime();
        var vm = new SettingsViewModel(port, applyUiLanguage: _ => { }, time: time);
        vm.LoadAsync().GetAwaiter().GetResult();
        return (vm, port, time);
    }

    private static string[] Visible(SettingsPageViewModel p) => p.Entries.Where(e => e.IsVisible).Select(e => e.Id).ToArray();

    // ---------------- search ----------------

    [Theory]
    [InlineData("awaaz", "voice_engine")]
    [InlineData("awaz", "voice_engine")]
    [InlineData("आवाज़", "voice_engine")]
    [InlineData("आवाज", "voice_engine")]
    [InlineData("voice", "voice_engine")]
    [InlineData("mic", "mic")]
    [InlineData("माइक", "mic")]
    [InlineData("headset", "mic")]
    [InlineData("internet", "web_search")]
    [InlineData("इंटरनेट", "web_search")]
    [InlineData("google", "web_search")]
    [InlineData("dimaag", "openrouter")]
    [InlineData("दिमाग़", "openrouter")]
    [InlineData("rang", "theme")]
    [InlineData("रंग", "theme")]
    [InlineData("dark", "theme")]
    [InlineData("zip", "skills_library")]
    [InlineData("plugin", "skills_library")]
    [InlineData("skillpack", "skills_library")]
    [InlineData("naam", "wake_word")]
    [InlineData("tray", "tray")]
    [InlineData("support", "support_mode")]
    [InlineData("whisper", "stt_engine")]
    [InlineData("bhasha", "reply_language")]
    [InlineData("भाषा", "reply_language")]
    [InlineData("language", "ui_language")]
    [InlineData("budget", "budget")]
    [InlineData("paisa", "budget")]
    [InlineData("vrm", "avatar_model")]
    [InlineData("privacy", "level3")]
    [InlineData("HOLOGRAM", "avatar_quality")]
    public void Search_finds_a_setting_by_name_or_plain_words_in_any_of_the_three_languages(string query, string expected)
    {
        var (vm, _, _) = Make();
        vm.Page.SearchText = query;
        Assert.True(vm.Page.IsSearching);
        Assert.Contains(expected, Visible(vm.Page));
    }

    [Fact]
    public void Search_with_two_words_needs_both_and_nonsense_finds_nothing_with_a_plain_message()
    {
        var (vm, _, _) = Make();
        vm.Page.SearchText = "awaaz piper";
        Assert.Contains("voice_engine", Visible(vm.Page));
        Assert.DoesNotContain("theme", Visible(vm.Page));
        vm.Page.SearchText = "xyzzy-qq";
        Assert.Empty(Visible(vm.Page));
        Assert.True(vm.Page.NoResults);
        Assert.Contains("xyzzy-qq", vm.Page.NoResultsText);
    }

    [Fact]
    public void Search_also_finds_advanced_settings_while_simple_view_is_on()
    {
        var (vm, _, _) = Make();
        Assert.True(vm.Page.IsSimple);
        Assert.False(vm.Page.E["providers"].IsVisible);
        vm.Page.SearchText = "openai";
        Assert.True(vm.Page.E["providers"].IsVisible);
        Assert.False(vm.Page.ShowSimpleHint);
    }

    [Fact]
    public void Search_counts_results_and_the_title_says_search()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var (vm, _, _) = Make();
        vm.Page.SearchText = "mic";
        Assert.Equal(vm.Page.Entries.Count(e => e.IsVisible), vm.Page.VisibleCount);
        Assert.Equal("Search results", vm.Page.PageTitle);
        Assert.Contains("found", vm.Page.ResultsText);
        vm.Page.ClearSearchCommand.Execute(null);
        Assert.False(vm.Page.IsSearching);
        Assert.Equal("Settings", vm.Page.PageTitle);
    }

    [Fact]
    public void Search_shows_category_headers_for_the_matching_categories_only()
    {
        var (vm, _, _) = Make();
        vm.Page.SearchText = "mic";
        Assert.True(vm.Page.Section["listen"]);
        Assert.False(vm.Page.Section["look"]);
    }

    [Theory]
    [InlineData("Awaaz", "avaj")]
    [InlineData("  Mic,  Lab! ", "mic lab")]
    [InlineData("ज़रूरी", "जरूरी")]
    [InlineData("Whisper", "vhisper")]
    [InlineData("", "")]
    public void Search_normalising_folds_case_punctuation_doubled_letters_w_v_z_j_and_the_nukta(string raw, string expected) =>
        Assert.Equal(expected, SettingsSearch.Normalize(raw));

    // ---------------- simple / advanced / categories ----------------

    [Fact]
    public void Simple_is_the_default_and_shows_only_the_simple_cards_on_home()
    {
        var (vm, _, _) = Make();
        Assert.True(vm.Page.IsSimple);
        Assert.Equal(SettingsCatalog.Home, vm.Page.Category);
        Assert.All(vm.Page.Entries, e => Assert.Equal(e.Def.Simple, e.IsVisible));
        Assert.True(vm.Page.ShowChips);
        Assert.True(vm.Page.ShowSimpleHint);
    }

    [Fact]
    public void Advanced_shows_every_card_and_the_choice_is_stored_as_ui_settings_view()
    {
        var (vm, port, _) = Make();
        vm.Page.IsAdvanced = true;
        Assert.All(vm.Page.Entries, e => Assert.True(e.IsVisible, e.Id));
        Assert.Equal("advanced", port.Store[SettingsViewModel.ViewKey]);
        vm.Page.ShowAdvancedCommand.Execute(null);
        vm.Page.IsSimple = true;
        Assert.Equal("simple", port.Store[SettingsViewModel.ViewKey]);
    }

    [Fact]
    public void A_stored_advanced_view_is_restored_at_load_without_writing_it_back()
    {
        var (vm, port, _) = Make(p => p.Store[SettingsViewModel.ViewKey] = "advanced");
        Assert.False(vm.Page.IsSimple);
        Assert.DoesNotContain(port.Saves, s => s.StartsWith(SettingsViewModel.ViewKey, StringComparison.Ordinal));
    }

    [Fact]
    public void ShowAll_shows_every_card_without_storing_a_choice()
    {
        var (vm, port, _) = Make();
        vm.Page.SearchText = "mic"; vm.Page.Category = "look";
        vm.Page.ShowAll();
        Assert.All(vm.Page.Entries, e => Assert.True(e.IsVisible));
        Assert.False(port.Store.ContainsKey(SettingsViewModel.ViewKey));
    }

    [Theory]
    [InlineData("basic")]
    [InlineData("brain")]
    [InlineData("listen")]
    [InlineData("look")]
    [InlineData("privacy")]
    [InlineData("support")]
    public void A_category_shows_only_its_own_cards_and_every_category_has_a_simple_card(string category)
    {
        var (vm, _, _) = Make();
        vm.Page.Navigate(category);
        Assert.All(vm.Page.Entries, e => Assert.Equal(e.Def.Category == category && e.Def.Simple, e.IsVisible));
        Assert.Contains(vm.Page.Entries, e => e.IsVisible);
        Assert.False(vm.Page.Section[category]);           // a single category has its page title, no section header
        Assert.Equal(UiText.Get("hub.cat." + category), vm.Page.PageTitle);
        Assert.False(vm.Page.ShowChips);
    }

    [Fact]
    public void The_skills_category_opens_the_skills_page_and_a_search_there_shows_the_settings_list()
    {
        var (vm, _, _) = Make();
        vm.Page.Navigate("skills");
        Assert.True(vm.Page.ShowSkillsPage);
        Assert.False(vm.Page.ShowSettingsList);
        Assert.False(vm.Page.NoResults);
        vm.Page.SearchText = "mic";
        Assert.False(vm.Page.ShowSkillsPage);
        Assert.True(vm.Page.ShowSettingsList);
    }

    [Fact]
    public void Selecting_a_rail_item_navigates_and_clears_the_search_like_the_main_rail()
    {
        var (vm, _, _) = Make();
        vm.Page.SearchText = "mic";
        var look = vm.Page.Categories.First(c => c.Id == "look");
        look.IsSelected = true;                           // what a click, the keyboard or UI Automation "Select" does
        Assert.Equal("look", vm.Page.Category);
        Assert.Equal("", vm.Page.SearchText);
        Assert.Single(vm.Page.Categories, c => c.IsSelected);
        vm.Page.NavigateCommand.Execute("brain");
        Assert.True(vm.Page.Categories.First(c => c.Id == "brain").IsSelected);
        Assert.False(look.IsSelected);
    }

    [Fact]
    public void An_unknown_category_falls_back_to_home()
    {
        var (vm, _, _) = Make();
        vm.Page.Category = "nope";
        Assert.Equal(SettingsCatalog.Home, vm.Page.Category);
    }

    [Fact]
    public void The_catalogue_is_complete_unique_and_every_card_has_texts()
    {
        Assert.Equal(SettingsCatalog.Settings.Count, SettingsCatalog.Settings.Select(s => s.Id).Distinct().Count());
        Assert.All(SettingsCatalog.Settings, s => Assert.Contains(SettingsCatalog.Categories, c => c.Id == s.Category));
        var (vm, _, _) = Make();
        Assert.Equal(SettingsCatalog.Settings.Count, vm.Page.Entries.Count);
        Assert.All(vm.Page.Entries, e => { Assert.False(e.Title.StartsWith('[')); Assert.False(e.Help.StartsWith('[')); Assert.False(e.Tip.StartsWith('[')); });
    }

    // ---------------- reset + toast + undo ----------------

    public static TheoryData<string, Action<SettingsViewModel>> NonDefault => new()
    {
        { "reply_language", s => s.SelectedLanguage = UserLanguage.English },
        { "ui_language", s => s.SelectedUiLanguage = UiLanguage.English },
        { "voice_engine", s => s.VoiceEnginePiper = true },
        { "web_search", s => s.WebSearchEnabled = true },
        { "wake_word", s => s.WakeWordRequired = true },
        { "stt_engine", s => s.SttEngineVoiceMic = true },
        { "theme", s => s.IsLightTheme = true },
        { "avatar_quality", s => s.Avatar.Quality = AvatarQuality.High },
        { "reduce_motion", s => s.Avatar.ReduceMotion = true },
        { "tray", s => s.MinimizeToTray = true },
        { "lipsync", s => s.Avatar.LatencyText = "-40" },
        { "level3", s => s.Level3Enabled = true },
        { "providers", s => s.Providers[0].IsOn = true },
        { "mic", s => s.SelectedInputDevice = s.InputDevices[1] },
    };

    [Theory]
    [MemberData(nameof(NonDefault))]
    public void Reset_puts_a_setting_back_to_its_default_and_the_toast_offers_to_undo_the_reset(string id, Action<SettingsViewModel> change)
    {
        using var _l = UiText.OverrideForCurrentThread(UiLanguage.Hinglish);   // the screen language starts at its default too
        var (vm, _, _) = Make();
        var e = vm.Page.E[id];
        Assert.False(e.CanReset, id + " starts at its default");
        var before = e.ValueText;
        change(vm);
        Assert.True(e.CanReset, id + " is not at its default after the change");
        var changed = e.ValueText;
        e.ResetCommand.Execute(null);
        Assert.False(e.CanReset);
        Assert.Equal(before, e.ValueText);
        Assert.True(vm.Page.ToastVisible);
        Assert.True(vm.Page.ToastCanUndo);
        vm.Page.UndoCommand.Execute(null);
        Assert.Equal(changed, e.ValueText);
        Assert.False(vm.Page.ToastCanUndo);
    }

    [Fact]
    public void Reset_writes_through_the_same_setting_key_as_before()
    {
        var (vm, port, _) = Make();
        vm.WakeWordRequired = true;
        Assert.Equal("on", port.Store[SettingKeys.WakeWordRequired]);
        vm.Page.E["wake_word"].ResetCommand.Execute(null);
        Assert.Equal("off", port.Store[SettingKeys.WakeWordRequired]);
        vm.WebSearchEnabled = true;
        vm.Page.E["web_search"].ResetCommand.Execute(null);
        Assert.Equal("off", port.Store[SettingsViewModel.WebSearchKey]);
    }

    [Fact]
    public void Cards_without_a_safe_default_offer_no_reset()
    {
        var (vm, _, _) = Make();
        foreach (var id in new[] { "budget", "speech_models", "speech_status", "avatar_model", "skills_safety", "about", "skills_library", "diagnostics" })
            Assert.False(vm.Page.E[id].Resettable, id);
    }

    [Fact]
    public void A_change_by_the_person_shows_the_hinglish_toast_and_undo_puts_it_back_and_saves()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hinglish);
        var (vm, port, _) = Make();
        vm.WakeWordRequired = true;
        vm.Page.NoteUserEdit(vm, nameof(SettingsViewModel.WakeWordRequired));
        Assert.True(vm.Page.ToastVisible);
        Assert.Contains("Badal diya", vm.Page.ToastText);
        Assert.Contains("pehle jaisa karun?", vm.Page.ToastText);
        vm.Page.UndoCommand.Execute(null);
        Assert.False(vm.WakeWordRequired);
        Assert.Equal("off", port.Store[SettingKeys.WakeWordRequired]);
        Assert.Contains("pehle jaisa", vm.Page.ToastText);
    }

    [Fact]
    public void A_change_made_by_the_program_shows_no_toast()
    {
        var (vm, _, _) = Make();
        vm.WakeWordRequired = true;
        Assert.False(vm.Page.ToastVisible);
    }

    [Fact]
    public void A_pushed_value_for_a_property_no_card_watches_shows_no_toast()
    {
        var (vm, _, _) = Make();
        vm.Page.NoteUserEdit(vm, "SomePropertyNoCardWatches");
        Assert.False(vm.Page.ToastVisible);
    }

    [Fact]
    public void A_stale_change_is_not_turned_into_a_toast_later()
    {
        var (vm, _, time) = Make();
        vm.WakeWordRequired = true;                               // a program change...
        time.Advance(TimeSpan.FromSeconds(10));
        vm.Page.NoteUserEdit(vm, nameof(SettingsViewModel.WakeWordRequired));   // ...then an edit that changed nothing
        Assert.False(vm.Page.ToastVisible);
    }

    [Fact]
    public void The_toast_hides_by_itself_after_its_life_and_can_be_closed()
    {
        var (vm, _, time) = Make();
        vm.Level3Enabled = true; vm.Page.NoteUserEdit(vm, nameof(SettingsViewModel.Level3Enabled));
        time.Advance(TimeSpan.FromSeconds(3)); vm.Page.Tick();
        Assert.True(vm.Page.ToastVisible);
        time.Advance(SettingsPageViewModel.ToastLife); vm.Page.Tick();
        Assert.False(vm.Page.ToastVisible);
        vm.Level3Enabled = false; vm.Page.NoteUserEdit(vm, nameof(SettingsViewModel.Level3Enabled));
        vm.Page.DismissToastCommand.Execute(null);
        Assert.False(vm.Page.ToastVisible);
    }

    [Fact]
    public void A_provider_switch_flipped_by_the_person_toasts_and_undo_switches_it_off_again()
    {
        var (vm, port, _) = Make();
        var p = vm.Providers[1];
        p.IsOn = true;
        vm.Page.NoteUserEdit(p, nameof(ProviderSwitchViewModel.IsOn));
        Assert.True(vm.Page.ToastCanUndo);
        vm.Page.UndoCommand.Execute(null);
        Assert.False(p.IsOn);
        Assert.Equal("off", port.Store["provider." + p.Name]);
    }

    [Fact]
    public void A_toast_needs_the_source_object_the_card_watches()
    {
        var (vm, _, _) = Make();
        vm.Avatar.ReduceMotion = true;
        vm.Page.NoteUserEdit(vm, nameof(AvatarSettingsViewModel.ReduceMotion));   // wrong source object: not the avatar card
        Assert.False(vm.Page.ToastVisible);
        vm.Avatar.ReduceMotion = false;
        vm.Page.NoteUserEdit(vm.Avatar, nameof(AvatarSettingsViewModel.ReduceMotion));
        Assert.True(vm.Page.ToastVisible);
    }

    [Fact]
    public void A_refused_change_that_goes_back_closes_the_undo_toast()
    {
        var (vm, port, _) = Make();
        vm.Page.SearchText = "";
        vm.Level3Enabled = true; vm.Page.NoteUserEdit(vm, nameof(SettingsViewModel.Level3Enabled));
        Assert.True(vm.Page.ToastVisible);
        // the program puts it back (as a refused save does): the toast must not offer to "undo" something that is already undone
        vm.Level3Enabled = false;
        Assert.False(vm.Page.ToastVisible);
    }

    // ---------------- changed by Vaani ----------------

    [Fact]
    public async Task A_setting_Vaani_changed_herself_shows_up_with_the_changed_by_Vaani_note()
    {
        var (vm, port, time) = Make();
        port.Store[SettingKeys.WakeWordRequired] = "on";          // settings_set wrote the store
        port.Store[SettingsViewModel.WebSearchKey] = "on";
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(await vm.RefreshFromStoreAsync());
        Assert.True(vm.WakeWordRequired);
        Assert.True(vm.WebSearchEnabled);
        foreach (var id in new[] { "wake_word", "web_search" }) Assert.True(vm.Page.E[id].ChangedByVaani, id);
        Assert.False(vm.Page.E["theme"].ChangedByVaani);
        Assert.False(vm.Page.ToastVisible);
        Assert.DoesNotContain(port.Saves, s => s.StartsWith(SettingKeys.WakeWordRequired, StringComparison.Ordinal));   // reading back never writes
        Assert.False(string.IsNullOrWhiteSpace(vm.Page.E["wake_word"].ChangedByVaaniText));
    }

    [Fact]
    public async Task Vaani_changing_the_reply_language_and_level3_is_picked_up_too()
    {
        var (vm, port, time) = Make();
        port.Store[SettingKeys.ReplyLanguage] = "en";
        port.Store["permissions.level3"] = "on";
        time.Advance(TimeSpan.FromSeconds(30));
        await vm.RefreshFromStoreAsync();
        Assert.Equal(UserLanguage.English, vm.SelectedLanguage);
        Assert.True(vm.Level3Enabled);
        Assert.True(vm.Page.E["reply_language"].ChangedByVaani);
        Assert.True(vm.Page.E["level3"].ChangedByVaani);
    }

    [Fact]
    public async Task The_store_is_not_read_back_right_after_the_person_changed_something()
    {
        var (vm, port, time) = Make();
        vm.WakeWordRequired = true; vm.Page.NoteUserEdit(vm, nameof(SettingsViewModel.WakeWordRequired));
        port.Store[SettingKeys.WakeWordRequired] = "off";        // e.g. the save is still on its way
        Assert.False(await vm.RefreshFromStoreAsync());
        Assert.True(vm.WakeWordRequired);
        time.Advance(SettingsPageViewModel.UserEditQuiet + TimeSpan.FromSeconds(1));
        Assert.True(await vm.RefreshFromStoreAsync());
        Assert.False(vm.WakeWordRequired);
    }

    [Fact]
    public async Task Text_the_person_is_typing_is_kept_unless_the_stored_value_itself_changed()
    {
        var (vm, port, time) = Make();
        vm.SttModelPath = @"C:\typing\model.bin";             // not saved yet
        time.Advance(TimeSpan.FromSeconds(30));
        await vm.RefreshFromStoreAsync();
        Assert.Equal(@"C:\typing\model.bin", vm.SttModelPath);
        port.Store[SettingKeys.SttModelPath] = @"C:\stored\model.bin";
        await vm.RefreshFromStoreAsync();
        Assert.Equal(@"C:\stored\model.bin", vm.SttModelPath);
    }

    [Fact]
    public async Task The_person_changing_the_setting_again_clears_the_changed_by_Vaani_note()
    {
        var (vm, port, time) = Make();
        port.Store[SettingKeys.WakeWordRequired] = "on";
        time.Advance(TimeSpan.FromSeconds(30));
        await vm.RefreshFromStoreAsync();
        Assert.True(vm.Page.E["wake_word"].ChangedByVaani);
        vm.WakeWordRequired = false; vm.Page.NoteUserEdit(vm, nameof(SettingsViewModel.WakeWordRequired));
        Assert.False(vm.Page.E["wake_word"].ChangedByVaani);
    }

    [Fact]
    public async Task A_refresh_with_nothing_changed_marks_nothing()
    {
        var (vm, _, time) = Make();
        time.Advance(TimeSpan.FromSeconds(30));
        await vm.RefreshFromStoreAsync();
        Assert.DoesNotContain(vm.Page.Entries, e => e.ChangedByVaani);
    }

    [Fact]
    public void Loading_the_store_is_never_shown_as_changed_by_Vaani_or_as_a_toast()
    {
        var (vm, _, _) = Make(p => { p.Store[SettingKeys.WakeWordRequired] = "on"; p.Store[SettingsViewModel.ThemeKey] = "light"; p.Store[SettingsViewModel.WebSearchKey] = "on"; });
        Assert.True(vm.WakeWordRequired); Assert.True(vm.IsLightTheme); Assert.True(vm.WebSearchEnabled);
        Assert.DoesNotContain(vm.Page.Entries, e => e.ChangedByVaani);
        Assert.False(vm.Page.ToastVisible);
    }

    // ---------------- new settings on old keys ----------------

    [Fact]
    public void Web_search_and_colours_are_stored_under_their_keys_and_a_failed_save_says_so()
    {
        var (vm, port, _) = Make();
        vm.WebSearchEnabled = true; vm.IsLightTheme = true;
        Assert.Equal("on", port.Store[SettingsViewModel.WebSearchKey]);
        Assert.Equal("light", port.Store[SettingsViewModel.ThemeKey]);
        Assert.Equal("research.web.enabled", SettingsViewModel.WebSearchKey);   // the key the research engine reads per search
        port.FailKeys.Add(SettingsViewModel.WebSearchKey);
        vm.WebSearchEnabled = false;
        Assert.Contains("read-only", vm.WebSearchStatus);
    }

    // ---------------- status chips ----------------

    [Fact]
    public void Status_chips_say_ok_or_needs_a_look_with_an_action()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var (vm, _, _) = Make();
        var chips = vm.Page.Chips.ToDictionary(c => c.Id);
        Assert.Equal(new[] { "brain", "mic", "voice" }, vm.Page.Chips.Select(c => c.Id));
        Assert.False(chips["brain"].IsOk);                       // no hosting, no provider with a key
        Assert.True(chips["mic"].IsOk);
        Assert.True(chips["voice"].IsOk);
        Assert.All(vm.Page.Chips, c => { Assert.True(c.HasAction); Assert.NotNull(c.ActionCommand); Assert.False(string.IsNullOrWhiteSpace(c.Text)); });
        Assert.Equal("Needs a look", chips["brain"].StateText);
        Assert.Equal("OK", chips["mic"].StateText);
        chips["brain"].ActionCommand!.Execute(null);             // "Fix it" opens the Brain page
        Assert.Equal("brain", vm.Page.Category);
    }

    [Fact]
    public void The_brain_chip_turns_ok_when_a_provider_with_a_saved_key_is_on()
    {
        var (vm, _, _) = Make(p => p.KeysSaved.Add("Claude"));
        vm.Providers.First(p => p.Name == "Claude").IsOn = true;
        Assert.True(vm.Page.Chips.First(c => c.Id == "brain").IsOk);
    }

    [Fact]
    public void The_mic_and_voice_chips_need_a_look_when_speech_is_not_ready()
    {
        var (vm, _, _) = Make(p => { p.SttReady = false; p.Speech = new SpeechStatus(new[] { new EngineStatus("text_to_speech", false, "no voice installed") }, Array.Empty<string>(), "none"); });
        Assert.False(vm.Page.Chips.First(c => c.Id == "mic").IsOk);
        Assert.False(vm.Page.Chips.First(c => c.Id == "voice").IsOk);
        Assert.Same(vm.TestSpeechCommand, vm.Page.Chips.First(c => c.Id == "mic").ActionCommand);
        Assert.Same(vm.TestVoiceCommand, vm.Page.Chips.First(c => c.Id == "voice").ActionCommand);
    }

    [Fact]
    public void Card_values_follow_the_settings()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var (vm, _, _) = Make();
        Assert.Equal("Off", vm.Page.E["wake_word"].ValueText);
        vm.WakeWordRequired = true;
        Assert.Equal("On", vm.Page.E["wake_word"].ValueText);
        Assert.Equal("0 of 2 on", vm.Page.E["providers"].ValueText);
        Assert.Equal("Dark", vm.Page.E["theme"].ValueText);
        Assert.Equal(vm.SelectedInputDevice, vm.Page.E["mic"].ValueText);
        Assert.StartsWith("Version", vm.Page.E["about"].ValueText);
    }

    [Fact]
    public void The_tip_toggles_and_labels_name_the_setting()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var (vm, _, _) = Make();
        var e = vm.Page.E["theme"];
        Assert.False(e.TipOpen);
        e.ToggleTipCommand.Execute(null);
        Assert.True(e.TipOpen);
        Assert.Contains("Colours", e.ResetLabel);
        Assert.Contains("Colours", e.TipLabel);
        Assert.Equal("Reset_theme", e.ResetAutomationId);
        Assert.Equal("Tip_theme", e.TipAutomationId);
        Assert.Equal("SettingCard_theme", e.CardAutomationId);
    }

    [Fact]
    public void Disposing_the_settings_disposes_the_page_and_stops_reacting()
    {
        var (vm, _, _) = Make();
        vm.Dispose();
        vm.Page.NoteUserEdit(vm, nameof(SettingsViewModel.WakeWordRequired));
        Assert.False(vm.Page.ToastVisible);
    }
}
