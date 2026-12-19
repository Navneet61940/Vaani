// Owner decision 2026-12-13: "language auto-detect is not needed, REMOVE AUTO. Default language is Hinglish; the user can change it to Hindi or
// English in Settings, nothing else." These tests pin the three-language model end to end: the stored setting (fresh = Hinglish, "auto" migrates),
// the chip (three states), the Settings selector (three entries, in every display language), the speech-to-text tags (Whisper + voicemic never
// auto-detect) and the reply language (the setting, never guessed from the text).
using System.Reflection;
using System.Runtime.CompilerServices;
using VAANI.App.Composition;
using VAANI.Brain.Conversation;
using VAANI.Brain.Reflex;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Native.Stt;
using VAANI.Native.Stt.VoiceMic;
using VAANI.Security;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.Examiner;
using VAANI.Tests.Native.Stt.VoiceMic;
using VAANI.Tests.Wiring.Persistence;
using VAANI.Tests.Wiring.Voice;
using VAANI.Wiring;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Language;

public class NoAutoLanguageSettingTests
{
    private static async Task<(W4aGateway G, SettingsPortAdapter Port)> OpenAsync(W4aTemp t)
    {
        var g = await W4aGateway.OpenAsync(t);
        var perms = new PermissionManager(new NonDestructiveGuard());
        return (g, new SettingsPortAdapter(g.Store, g.Hub, g.Secrets, g.Settings, new Level3PermissionSettings(g.Settings, perms)));
    }

    private static async Task<string?> StoredAsync(W4aGateway g)
    {
        var all = await g.Settings.GetAllAsync();
        return all.Ok && all.Value!.TryGetValue(SettingKeys.ReplyLanguage, out var v) ? v : null;
    }

    [Fact]
    public async Task A_fresh_profile_is_Hinglish_and_the_setting_is_written_as_hinglish()
    {
        using var t = new W4aTemp(); var (g, port) = await OpenAsync(t);
        Assert.Null(await StoredAsync(g));
        var s = (await port.LoadAsync(default)).Value!;
        Assert.Equal(UserLanguage.Hinglish, s.Language);
        Assert.Equal("hinglish", await StoredAsync(g));
        Assert.Equal(UserLanguage.Hinglish, ShellSettings.Defaults(new[] { "OpenAI" }).Language);
        Assert.Equal(UserLanguage.Hinglish, default(UserLanguage));
        Assert.Equal(LanguageCode.Hinglish, VaaniLanguage.Default);
        Assert.Equal("conversation.language", SettingKeys.ReplyLanguage);
    }

    [Theory]
    [InlineData("auto")] [InlineData("AUTO")] [InlineData("")] [InlineData("  ")] [InlineData("klingon")] [InlineData("detect")]
    public async Task A_stored_auto_or_unknown_value_becomes_Hinglish_on_load_and_is_rewritten(string stored)
    {
        using var t = new W4aTemp(); var (g, port) = await OpenAsync(t);
        Assert.True((await g.Settings.UpdateAsync(SettingKeys.ReplyLanguage, stored)).Ok);
        var s = (await port.LoadAsync(default)).Value!;
        Assert.Equal(UserLanguage.Hinglish, s.Language);
        Assert.Equal("hinglish", await StoredAsync(g));
    }

    [Theory]
    [InlineData("hi", UserLanguage.Hindi)] [InlineData("en", UserLanguage.English)] [InlineData("hinglish", UserLanguage.Hinglish)]
    public async Task A_chosen_language_is_saved_and_survives_a_restart(string code, UserLanguage lang)
    {
        using var t = new W4aTemp(); var (g, port) = await OpenAsync(t);
        Assert.True((await port.SaveAsync(new ShellSettings(new Dictionary<string, bool>(), lang, false), default)).IsAvailable);
        Assert.Equal(code, await StoredAsync(g));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var (_, port2) = await OpenAsync(t);
        Assert.Equal(lang, (await port2.LoadAsync(default)).Value!.Language);
    }

    [Fact]
    public void The_stored_value_maps_exactly_three_ways()
    {
        Assert.Equal(LanguageCode.Hinglish, VaaniLanguage.Parse(null));
        Assert.Equal(LanguageCode.Hinglish, VaaniLanguage.Parse("auto"));
        Assert.Equal(LanguageCode.Hindi, VaaniLanguage.Parse("hi"));
        Assert.Equal(LanguageCode.Hindi, VaaniLanguage.Parse("Hindi"));
        Assert.Equal(LanguageCode.English, VaaniLanguage.Parse("en"));
        Assert.Equal(LanguageCode.English, VaaniLanguage.Parse("English"));
        Assert.Equal("hinglish", VaaniLanguage.ToStored(LanguageCode.Auto));
        Assert.Equal(new[] { LanguageCode.Hinglish, LanguageCode.Hindi, LanguageCode.English }, VaaniLanguage.Choices);
        Assert.Equal(new[] { "Hinglish", "Hindi", "English" }, Enum.GetNames<UserLanguage>());   // no "Auto" member at all
    }
}

public class NoAutoLanguageShellTests
{
    [Fact]
    public void The_chip_has_exactly_three_states_starting_at_Hinglish_and_never_says_Auto()
    {
        var chip = new LanguageChipViewModel();
        var seen = new List<(UserLanguage, string)> { (chip.Override, chip.Label) };
        for (var i = 0; i < 6; i++) { chip.Cycle(); seen.Add((chip.Override, chip.Label)); }
        Assert.Equal((UserLanguage.Hinglish, "Hinglish"), seen[0]);
        Assert.Equal((UserLanguage.Hindi, "HI"), seen[1]);
        Assert.Equal((UserLanguage.English, "EN"), seen[2]);
        Assert.Equal((UserLanguage.Hinglish, "Hinglish"), seen[3]);
        Assert.Equal(3, seen.Distinct().Count());
        Assert.DoesNotContain(seen, s => s.Item2.Contains("Auto", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_detected_language_never_changes_the_chip()
    {
        var chip = new LanguageChipViewModel();
        var changed = 0; chip.OverrideChanged += _ => changed++;
        chip.SetDetected(UserLanguage.English);
        Assert.Equal(UserLanguage.Hinglish, chip.Override); Assert.Equal("Hinglish", chip.Label); Assert.Equal(0, changed);
        Assert.Equal(UserLanguage.English, chip.Detected);
    }

    [Theory]
    [InlineData(UiLanguage.English, "Hinglish", "Hindi", "English")]
    [InlineData(UiLanguage.Hindi, "हिंग्लिश (Hinglish)", "हिन्दी (Hindi)", "अंग्रेज़ी (English)")]
    [InlineData(UiLanguage.Hinglish, "Hinglish", "Hindi", "English")]
    public void The_settings_selector_shows_exactly_three_entries_in_each_display_language(UiLanguage ui, string hinglish, string hindi, string english)
    {
        using var scope = UiText.OverrideForCurrentThread(ui);
        using var vm = new SettingsViewModel(new VAANI.Tests.Shell.Settings.MemorySettingsPort(), a => a());
        Assert.Equal(new[] { UserLanguage.Hinglish, UserLanguage.Hindi, UserLanguage.English }, vm.LanguageOptions);
        Assert.Equal(UserLanguage.Hinglish, vm.SelectedLanguage);
        var labels = vm.LanguageOptions.Select(LanguageNameConverter.LanguageLongName).ToArray();
        Assert.Equal(new[] { hinglish, hindi, english }, labels);
        Assert.DoesNotContain(labels, l => l.Contains("Auto", StringComparison.OrdinalIgnoreCase) || l.Contains("detect", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("Automatic", UiText.Get("settings.language.help"));
        Assert.DoesNotContain("Auto", UiText.Get("ribbon.lang.tip"));
    }
}

public class NoAutoLanguageSpeechToTextTests
{
    [Theory]
    [InlineData("hinglish", "hi")] [InlineData("hi", "hi")] [InlineData("en", "en")]
    [InlineData(null, "hi")] [InlineData("", "hi")] [InlineData("auto", "hi")] [InlineData("AUTO", "hi")] [InlineData("xx", "hi")]
    public void Whisper_tags_decode_hinglish_and_hindi_as_hi_english_as_en_and_never_auto(string? tag, string expected)
    {
        var (lang, label) = WhisperNetTranscriber.MapLanguage(tag);
        Assert.Equal(expected, lang);
        Assert.DoesNotContain("auto", label);
    }

    [Fact]
    public void Whisper_has_no_language_detection_on_the_default_path()
    {
        // the restricted hi|en detection of the last wave is gone: no property to turn it on, and the source makes no detection call
        Assert.Null(typeof(WhisperNetTranscriber).GetProperty("AutoLanguageCandidates", BindingFlags.Public | BindingFlags.Instance));
        Assert.Null(typeof(WhisperNetTranscriber).GetProperty("LastLanguageDetectMs", BindingFlags.Public | BindingFlags.Instance));
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "src", "VAANI.Native", "Stt", "WhisperNetTranscriber.cs"));
        Assert.DoesNotContain("DetectLanguageWithProbability", src);
        Assert.DoesNotContain("ChangeLanguage(", src);
        // only Mic Lab's explicit experiment tag reaches Whisper's own "auto"
        Assert.Equal("auto", WhisperNetTranscriber.MapLanguage(WhisperNetTranscriber.LabAutoDetectTag).WhisperLang);
    }

    [Theory]
    [InlineData("hinglish", "hi")] [InlineData("hi", "hi")] [InlineData("en", "en")] [InlineData("en-IN", "en")]
    [InlineData(null, "hi")] [InlineData("", "hi")] [InlineData("auto", "hi")] [InlineData("unknown", "hi")]
    public void Voicemic_always_sends_a_concrete_language(string? tag, string expected)
    {
        var lang = VoiceMicProtocol.MapLanguage(tag);
        Assert.Equal(expected, lang);
        var q = VoiceMicProtocol.VoiceUri("127.0.0.1", 5000, lang).Query;
        Assert.Contains("language=" + expected, q);
        Assert.DoesNotContain("language=auto", q);
        Assert.DoesNotContain("language=&", q + "&");
    }

    [Fact]
    public async Task A_voicemic_utterance_with_no_or_an_auto_tag_connects_with_language_hi()
    {
        foreach (var tag in new[] { "auto", "" })
        {
            await using var rig = new VoiceMicRig();
            using var u = rig.Transcriber.BeginUtterance(tag);
            u.Feed(VoiceMicRig.Tone(512));
            var r = await u.FinishAsync(CancellationToken.None);
            Assert.Contains("language=hi", rig.Server.Paths.Single());
            Assert.Contains(";lang=hi", r.Engine);
        }
    }

    [Fact]
    public void The_sidecar_script_resolves_every_missing_or_auto_language_to_hi_and_keeps_the_vaani_keywords()
    {
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "voicemic-sidecar", "server.py"));
        Assert.Contains("def resolve_language(", script);
        Assert.Contains("DEFAULT_LANGUAGE = \"hi\"", script);
        Assert.Contains("language = resolve_language(query.get(\"language\", [\"\"])[0], self.args.language)", script);
        Assert.DoesNotContain("language = None", script);
        Assert.Equal("Vaani,वाणी,Hi Vaani,wake up Vaani", new VoiceMicSidecarOptions("py", "s.py", "m.cact").BuildArguments().SkipWhile(a => a != "--keywords").Skip(1).First());
    }

    [Theory]
    [InlineData(LanguageCode.Hinglish, "hinglish")] [InlineData(LanguageCode.Hindi, "hi")] [InlineData(LanguageCode.English, "en")] [InlineData(LanguageCode.Auto, "hinglish")]
    public void The_voice_loop_listens_in_the_setting_and_never_with_an_auto_tag(LanguageCode setting, string tag)
        => Assert.Equal(tag, VoiceConversationLoop.SttTag(setting));

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
}

public class NoAutoLanguageReplyTests
{
    [Fact]
    public async Task The_voice_loop_replies_in_the_setting_even_when_the_words_are_in_another_language()
    {
        var mic = new FakeMic(); var clock = new ManualTimeProvider(); var voice = new FakeVoice(clock); var h = new VoiceKit.Handler();
        // the understanding model says the sentence is English with high confidence: the reply language still follows the setting
        await using var loop = new VoiceConversationLoop(mic, mic, null, VoiceKit.Understanding("english", "yes"), voice, null, h.Delegate, null, clock);
        Assert.Equal(LanguageCode.Hinglish, loop.LanguagePreference);                       // default
        await loop.ProcessTranscriptAsync("Vaani, open notepad please", requireWake: false);
        Assert.Equal(LanguageCode.Hinglish, Assert.Single(h.Calls).Language);
        loop.SetLanguagePreference(LanguageCode.Hindi);
        await loop.ProcessTranscriptAsync("Vaani, open notepad please", requireWake: false);
        Assert.Equal(LanguageCode.Hindi, h.Calls[1].Language);
        loop.SetLanguagePreference(LanguageCode.Auto);                                       // never a mode: it means the default
        Assert.Equal(LanguageCode.Hinglish, loop.LanguagePreference);
    }

    [Theory]
    [InlineData(LanguageCode.English, "मेरे लिए एक छोटी कविता लिखो")]
    [InlineData(LanguageCode.Hindi, "write me a short poem please")]
    [InlineData(LanguageCode.Hinglish, "write me a short poem please")]
    public async Task The_engine_uses_the_setting_not_the_text_when_it_answers_itself(LanguageCode setting, string text)
    {
        var engine = new ConversationEngine(new ScriptedPlanner((_, _, _) => throw new InvalidOperationException("planner down")), new ListTriggerLog(), null, null, ConversationEngine.DefaultClarifyThreshold);
        var r = await engine.TurnAsync(text, Kit.Ctx(setting), default);
        Assert.Equal(setting, r.Language);
    }

    [Fact]
    public async Task With_no_setting_given_the_engine_answers_in_Hinglish_not_in_the_language_of_the_text()
    {
        var engine = new ConversationEngine(new ScriptedPlanner((_, _, _) => throw new InvalidOperationException("planner down")), new ListTriggerLog(), null, null, ConversationEngine.DefaultClarifyThreshold);
        Assert.Equal(LanguageCode.Hinglish, (await engine.TurnAsync("please write me a short poem about the rain", Kit.Ctx(), default)).Language);
        Assert.Equal(LanguageCode.Hinglish, (await engine.TurnAsync("बारिश पर एक छोटी कविता लिखो", Kit.Ctx(), default)).Language);
        Assert.Contains("\"language_hint\":\"hinglish\"", ConversationPrompt.BuildUserPrompt("hello", Kit.Ctx()));
    }

    [Fact]
    public async Task A_concrete_language_reported_by_the_planner_is_still_used()
    {
        // the planner JSON contract's own "language" field stays: the model reports the language of its reply
        var engine = Kit.Engine(Kit.Reply("hindi", "ठीक है, मैं अभी बताती हूँ।"), new ListTriggerLog());
        var r = await engine.TurnAsync("tell me something", Kit.Ctx(LanguageCode.English), default);
        Assert.Equal(LanguageCode.Hindi, r.Language);
    }

    [Theory]
    [InlineData("what time is it", LanguageCode.Hinglish, "Abhi")]
    [InlineData("time kya hai", LanguageCode.English, "It is")]
    [InlineData("how are you", LanguageCode.Hindi, "")]
    public void Reflex_answers_follow_the_setting(string said, LanguageCode setting, string start)
    {
        var r = new ReflexLane().Try(said, setting);
        Assert.True(r.Matched);
        Assert.Equal(setting, r.Language);
        if (start.Length > 0) Assert.StartsWith(start, r.Reply);
        if (setting == LanguageCode.Hindi) Assert.Matches("[ऀ-ॿ]", r.Reply);
    }

    [Fact]
    public void The_language_policy_never_takes_the_reply_language_from_the_sentence()
    {
        // a confident packet that says "english" with a Hinglish setting: Hinglish; no setting (Auto): Hinglish, not the detector
        var packet = new LanguagePacket(SpokenLanguage.English, LanguageSwitchRequest.None, VaaniAddressed.Yes, 0.99, "model");
        Assert.Equal(LanguageCode.Hinglish, LanguagePolicy.Decide(packet, WakeNameHit.None, LanguageCode.Hinglish, "open the door please").ReplyLanguage);
        Assert.Equal(LanguageCode.Hinglish, LanguagePolicy.Decide(packet, WakeNameHit.None, LanguageCode.Auto, "open the door please").ReplyLanguage);
        Assert.Equal(LanguageCode.Hinglish, LanguagePolicy.Decide(null, WakeNameHit.None, LanguageCode.Auto, "open the door please").ReplyLanguage);
        // an explicit spoken switch still works (it is a request, not a guess)
        var sw = packet with { SwitchRequest = LanguageSwitchRequest.Hindi };
        Assert.Equal(LanguageCode.Hindi, LanguagePolicy.Decide(sw, WakeNameHit.None, LanguageCode.Hinglish, "hindi mein bolo").ReplyLanguage);
    }

    [Fact]
    public async Task The_real_runtime_answers_typed_turns_in_the_setting_default_Hinglish_never_in_the_language_of_the_text()
    {
        using var temp = new VAANI.Tests.Integration.IntTemp();
        await using var rig = await VAANI.Tests.Integration.IntegrationRig.StartAsync(temp, r => r.Model.FailRole(VAANI.Tests.Integration.ScriptedModelTransport.RolePlanner));
        Assert.Equal(LanguageCode.Hinglish, rig.Runtime.LanguageSetting);
        Assert.Equal(UserLanguage.Hinglish, rig.Vm.Language.Override);
        Assert.Equal(LanguageCode.Hinglish, rig.Loop!.LanguagePreference);
        var a = await rig.Runtime.SubmitTextAsync("please tell me something about rivers");          // English words, no override
        Assert.Equal(ConversationReplies.Degraded(LanguageCode.Hinglish), a.Result.ReplyText);
        rig.Runtime.SetLanguageSetting(LanguageCode.English);
        Assert.Equal(LanguageCode.English, rig.Loop.LanguagePreference);                            // the voice loop follows the setting at once
        var b = await rig.Runtime.SubmitTextAsync("नदियों के बारे में कुछ बताओ");                   // typed Devanagari, English setting: the SCRIPT wins for this turn (owner 2026-12-17, QA TC-TXT-04)
        Assert.Equal(ConversationReplies.Degraded(LanguageCode.Hindi), b.Result.ReplyText);
        // the chip (Settings selector) is the same value, saved and applied to the runtime
        rig.Vm.Language.SetOverride(UserLanguage.Hindi);
        Assert.True(await VAANI.Tests.Integration.IntegrationRig.UntilAsync(() => rig.Runtime.LanguageSetting == LanguageCode.Hindi));
        await rig.TypeAsync("please tell me something about rivers");
        Assert.Equal(ConversationReplies.Degraded(LanguageCode.Hindi), rig.TurnTexts.Last());
    }

    [Theory]
    [InlineData("auto", LanguageCode.Hinglish, UserLanguage.Hinglish)]
    [InlineData("hi", LanguageCode.Hindi, UserLanguage.Hindi)]
    [InlineData("en", LanguageCode.English, UserLanguage.English)]
    public async Task The_stored_setting_is_used_from_the_start_and_auto_is_read_as_Hinglish(string stored, LanguageCode code, UserLanguage chip)
    {
        using var temp = new VAANI.Tests.Integration.IntTemp();
        await VAANI.Tests.Integration.IntegrationRig.SeedSettingsAsync(temp, (SettingKeys.ReplyLanguage, stored));
        await using var rig = await VAANI.Tests.Integration.IntegrationRig.StartAsync(temp);
        Assert.Equal(code, rig.Runtime.LanguageSetting);
        Assert.Equal(code, rig.Loop!.LanguagePreference);
        Assert.Equal(chip, rig.Vm.Language.Override);
        Assert.Equal(chip, rig.Vm.Settings.SelectedLanguage);
        var all = await rig.Graph.Settings.GetAllAsync();
        Assert.Equal(VaaniLanguage.ToStored(code), all.Value![SettingKeys.ReplyLanguage]);   // "auto" was rewritten as "hinglish"
    }
}
