// SELF SETTINGS + the Windows page + the internet rung (Jarvis contract point 1 and rung 3), through the REAL TurnExecutor, PermissionManager,
// NonDestructiveGuard and audit rows, with fake stores / opener / probe / web lookup. Whitelist only (unknown key refused, bad value refused,
// nothing written), light = say and do, privacy / network / brain = ask first, every change says how to undo ("pehle jaisa kar dun?").
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Models;
using VAANI.Tests.Actions;
using VAANI.Tests.Diagnostics;
using VAANI.Wiring.Actions;
using Xunit;

namespace VAANI.Tests.SelfBrainLadder;

public class SelfServiceTests
{
    private const string Profile = @"C:\Users\asha";
    private static readonly LanguageCode[] Langs = { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish };

    private static (ExecRig Rig, FakeSettingsStore Store, SettingsSetHandler Set) SettingsRig()
    {
        var store = new FakeSettingsStore();
        var set = new SettingsSetHandler(store, () => Profile);
        var rig = new ExecRig(new SettingsGetHandler(store), set);
        return (rig, store, set);
    }

    private static ActionRequest Set(string target, string value) => new("settings_set", target, new Dictionary<string, string> { ["value"] = value });

    // ---- whitelist ----

    [Theory]
    [InlineData("language", "conversation.language")]
    [InlineData("conversation.language", "conversation.language")]
    [InlineData("ui_language", "ui.language")]
    [InlineData("voice", "voice.engine")]
    [InlineData("stt", "stt.engine")]
    [InlineData("wake_word", "voice.wakeWord.required")]
    [InlineData("support_mode", "diagnostics.supportMode.untilUtc")]
    [InlineData("web", "research.web.enabled")]
    [InlineData("stt_model", "stt.model.path")]
    [InlineData(" \"LANGUAGE\" ", "conversation.language")]
    public void Whitelisted_names_and_keys_are_found(string name, string key) => Assert.Equal(key, SelfSettings.Find(name)!.Key);

    [Theory]
    [InlineData("openai_api_key_dpapi")]
    [InlineData("safety.killswitch.engaged")]
    [InlineData("permissions.level3")]
    [InlineData("voiceprint_dpapi_v1")]
    [InlineData("secondary_pin_dpapi_v1")]
    [InlineData("gateway.provider.openai.secret")]
    [InlineData("gateway.cap.monthly")]
    [InlineData("sandbox.allowedSourceRoots")]
    [InlineData("devtools.allowed")]
    [InlineData("startup")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_off_the_whitelist_is_unknown(string? key) => Assert.Null(SelfSettings.Find(key));

    [Fact]
    public void The_spoken_names_match_the_real_keys_the_app_reads()
    {
        Assert.Equal(VAANI.Core.Language.VaaniLanguage.SettingKey, SelfSettings.Find("language")!.Key);
        Assert.Equal(VAANI.Shell.Ports.SettingKeys.UiLanguage, SelfSettings.Find("ui_language")!.Key);
        Assert.Equal(VAANI.Wiring.Voice.SttEngineSelector.SettingKey, SelfSettings.Find("stt")!.Key);
        Assert.Equal(VAANI.Wiring.Assembly.VaaniRuntimeFactory.WakeWordRequiredSettingKey, SelfSettings.Find("wake_word")!.Key);
        Assert.Equal(VAANI.Diagnostics.SupportMode.SettingKey, SelfSettings.Find("support_mode")!.Key);
        Assert.Equal(VAANI.Wiring.ResearchWebWiring.SettingKey, SelfSettings.Find("web")!.Key);
        Assert.Equal(VAANI.Shell.Ports.SettingKeys.SttModelPath, SelfSettings.Find("stt_model")!.Key);
    }

    [Theory]
    [InlineData("language", "hindi", "hi")]
    [InlineData("language", "English", "en")]
    [InlineData("language", "हिंदी", "hi")]
    [InlineData("language", "hinglish", "hinglish")]
    [InlineData("ui_language", "en", "en")]
    [InlineData("stt", "voicemic", "voicemic")]
    [InlineData("wake_word", "haan", "on")]
    [InlineData("web", "off", "off")]
    [InlineData("support_mode", "chalu", "on")]
    [InlineData("stt_model", @"C:\Users\asha\models\ggml-small.bin", @"C:\Users\asha\models\ggml-small.bin")]
    public void Good_values_are_normalised(string name, string raw, string stored)
    {
        var v = SelfSettings.Normalize(SelfSettings.Find(name)!, raw, Profile);
        Assert.True(v.Ok, v.Error);
        Assert.Equal(stored, v.Stored);
    }

    [Theory]
    [InlineData("language", "french")]
    [InlineData("language", "")]
    [InlineData("voice", "alexa")]
    [InlineData("stt", "google")]
    [InlineData("stt_model", @"D:\models\ggml-small.bin")]
    [InlineData("stt_model", @"C:\Users\asha\..\bob\ggml.bin")]
    [InlineData("stt_model", @"\\server\share\ggml.bin")]
    [InlineData("stt_model", @"C:\Users\asha\models\evil.exe")]
    [InlineData("stt_model", "ggml-small.bin")]
    public void Bad_values_are_refused(string name, string raw) => Assert.False(SelfSettings.Normalize(SelfSettings.Find(name)!, raw, Profile).Ok);

    // ---- tiers: light = say and do, privacy / network / brain = ask ----

    [Theory]
    [InlineData("language", "en", false)]
    [InlineData("ui_language", "hi", false)]
    [InlineData("voice", "windows", false)]
    [InlineData("stt", "voicemic", false)]
    [InlineData("wake_word", "on", false)]
    [InlineData("support_mode", "on", true)]
    [InlineData("web", "on", true)]
    [InlineData("stt_model", @"C:\Users\asha\m\ggml.bin", true)]
    public void The_risk_of_each_setting_decides_whether_she_asks(string name, string value, bool asks)
    {
        var (_, _, set) = SettingsRig();
        var risk = set.RiskOf(Set(name, value), LanguageCode.Hinglish);
        Assert.Equal(asks ? PermissionTier.Level3Execute : PermissionTier.Level2Assist, risk.Tier);
        if (asks)
        {
            Assert.EndsWith("?", risk.ConfirmLine);
            Assert.Contains("pooch rahi hoon", risk.ConfirmLine);
            Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(risk.ConfirmLine));
        }
    }

    [Fact]
    public async Task A_light_change_is_done_at_once_says_what_changed_and_how_to_undo_and_is_audited()
    {
        var (rig, store, _) = SettingsRig();
        store.Values["conversation.language"] = "hinglish";
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("settings_set", "language", LanguageCode.Hinglish, ("value", "english")), "t1", CancellationToken.None);
        Assert.False(o.NeedsConfirmation);
        Assert.Null(o.ActFailure);
        Assert.Equal(("conversation.language", "en"), Assert.Single(store.Writes));
        Assert.Equal("Maine apni baat-cheet ki bhasha Hinglish se English kar di. Pehle jaisa kar dun?", o.SpokenReply);
        Assert.Equal(new[] { "authorized", "done" }, rig.Audit.Rows.Select(r => r.Outcome));
        Assert.Contains("conversation.language", rig.Audit.Rows[0].Extra);
    }

    [Fact]
    public async Task Previous_puts_back_what_it_was_before_her_last_change()
    {
        var (rig, store, _) = SettingsRig();
        store.Values["voice.engine"] = "windows";
        await rig.Exec.ExecuteAsync(ExecRig.Act("settings_set", "voice", LanguageCode.English, ("value", "piper")), "t1", CancellationToken.None);
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("settings_set", "voice", LanguageCode.English, ("value", "previous")), "t2", CancellationToken.None);
        Assert.Equal("windows", store.Values["voice.engine"]);
        Assert.Equal("Done: my voice engine is back to windows.", o.SpokenReply);
        var again = await rig.Exec.ExecuteAsync(ExecRig.Act("settings_set", "voice", LanguageCode.English, ("value", "previous")), "t3", CancellationToken.None);
        Assert.NotNull(again.ActFailure);   // nothing left to undo: she says so and asks for a value
        Assert.EndsWith("?", again.ActFailure);
    }

    [Fact]
    public async Task An_ask_setting_is_held_for_the_persons_yes_and_written_only_after_it()
    {
        var (rig, store, _) = SettingsRig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("settings_set", "web", LanguageCode.Hinglish, ("value", "on")), "t1", CancellationToken.None);
        Assert.True(o.NeedsConfirmation);
        Assert.Empty(store.Writes);
        Assert.Contains("internet", o.SpokenReply, StringComparison.OrdinalIgnoreCase);
        rig.Confirm.Enqueue(ExecRig.Yes());
        var yes = await rig.Exec.TryResolvePendingAsync("haan kar do", CancellationToken.None);
        Assert.Null(yes.Outcome!.ActFailure);
        Assert.Equal(("research.web.enabled", "on"), Assert.Single(store.Writes));
        Assert.Equal(new[] { "held_for_yes", "authorized", "done" }, rig.Audit.Rows.Select(r => r.Outcome));
    }

    [Theory]
    [InlineData("openai_api_key_dpapi", "x")]
    [InlineData("safety.killswitch.engaged", "false")]
    [InlineData("permissions.level3", "on")]
    [InlineData("password", "1234")]
    public async Task An_unknown_key_is_refused_nothing_is_written_and_she_asks_which_one(string key, string value)
    {
        var (rig, store, _) = SettingsRig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("settings_set", key, LanguageCode.Hinglish, ("value", value)), "t1", CancellationToken.None);
        Assert.Empty(store.Writes);
        Assert.NotNull(o.ActFailure);
        Assert.EndsWith("?", o.ActFailure);
        Assert.Equal(new[] { "authorized", "failed" }, rig.Audit.Rows.Select(r => r.Outcome));
    }

    [Theory]
    [InlineData("language", "klingon")]
    [InlineData("stt", "siri")]
    [InlineData("wake_word", "sometimes")]
    public async Task A_bad_value_is_refused_nothing_is_written_and_she_names_the_choices(string name, string value)
    {
        var (rig, store, _) = SettingsRig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("settings_set", name, LanguageCode.English, ("value", value)), "t1", CancellationToken.None);
        Assert.Empty(store.Writes);
        Assert.Contains("did not change", o.ActFailure);
        Assert.EndsWith("?", o.ActFailure);
    }

    [Fact]
    public async Task The_same_value_changes_nothing_and_a_failed_save_is_said_honestly()
    {
        var (rig, store, _) = SettingsRig();
        store.Values["stt.engine"] = "whisper";
        var same = await rig.Exec.ExecuteAsync(ExecRig.Act("settings_set", "stt", LanguageCode.Hinglish, ("value", "whisper")), "t1", CancellationToken.None);
        Assert.Empty(store.Writes);
        Assert.Contains("pehle se", same.SpokenReply);
        store.WriteError = "disk";
        var fail = await rig.Exec.ExecuteAsync(ExecRig.Act("settings_set", "stt", LanguageCode.Hinglish, ("value", "voicemic")), "t2", CancellationToken.None);
        Assert.Contains("save nahi kar paayi", fail.ActFailure);
        Assert.Equal("whisper", store.Values["stt.engine"]);
    }

    [Theory]
    [InlineData(LanguageCode.English, "My conversation language is Hindi.")]
    [InlineData(LanguageCode.Hindi, "मेरी बातचीत की भाषा अभी हिंदी है।")]
    [InlineData(LanguageCode.Hinglish, "Meri baat-cheet ki bhasha abhi Hindi hai.")]
    public async Task Settings_get_reads_one_whitelisted_setting_in_the_persons_language(LanguageCode l, string said)
    {
        var (rig, store, _) = SettingsRig();
        store.Values["conversation.language"] = "hi";
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("settings_get", "language", l), "t1", CancellationToken.None);
        Assert.Equal(said, o.SpokenReply);
        Assert.False(o.NeedsConfirmation);
    }

    [Fact]
    public async Task Settings_get_never_reads_a_key_off_the_whitelist()
    {
        var (rig, store, _) = SettingsRig();
        store.Values["openai_api_key_dpapi"] = "SECRET-VALUE";
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("settings_get", "openai_api_key_dpapi", LanguageCode.English), "t1", CancellationToken.None);
        Assert.DoesNotContain("SECRET-VALUE", o.ActFailure ?? "");
        Assert.DoesNotContain("SECRET-VALUE", o.SpokenReply ?? "");
    }

    [Fact]
    public async Task The_change_log_carries_the_key_never_the_value()
    {
        var log = new RecordingLog();
        using (VAANI.Diagnostics.VaaniLog.Capture(log))
        {
            var (rig, _, _) = SettingsRig();
            await rig.Exec.ExecuteAsync(ExecRig.Act("settings_set", "stt_model", LanguageCode.English, ("value", @"C:\Users\asha\secret-folder\ggml.bin")), "t1", CancellationToken.None);
            rig.Confirm.Enqueue(ExecRig.Yes());
            await rig.Exec.TryResolvePendingAsync("yes", CancellationToken.None);
        }
        var line = Assert.Single(log.Named("settings.changed"));
        Assert.Equal("stt.model.path", line.Fields!["key"]!.ToString());
        Assert.DoesNotContain("secret-folder", line.Fields.ToJsonString());
    }

    public static IEnumerable<object[]> SettingLines()
    {
        foreach (var l in Langs)
            foreach (var s in SelfSettings.All)
            {
                yield return new object[] { l, SelfServiceReplies.Changed(l, s, "A", "B"), true };
                yield return new object[] { l, SelfServiceReplies.AskToChange(l, s, "B"), true };
                yield return new object[] { l, SelfServiceReplies.BadValue(l, s), true };
            }
    }

    [Theory]
    [MemberData(nameof(SettingLines))]
    public void Every_setting_line_is_one_question_in_the_female_voice(LanguageCode l, string line, bool question)
    {
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(line));
        if (question) Assert.Equal(1, line.Count(c => c == '?'));
        if (l == LanguageCode.Hinglish) Assert.DoesNotContain(line, c => c >= 'ऀ' && c <= 'ॿ');
    }

    // ---- the Windows page for the person's one click ----

    [Theory]
    [InlineData("microphone", "ms-settings:privacy-microphone")]
    [InlineData("mic", "ms-settings:privacy-microphone")]
    [InlineData("camera", "ms-settings:privacy-webcam")]
    [InlineData("sign in", "ms-settings:signinoptions")]
    [InlineData("default apps", "ms-settings:defaultapps")]
    [InlineData("sound", "ms-settings:sound")]
    public async Task The_exact_page_is_opened_and_the_one_click_is_said(string target, string uri)
    {
        var opener = new FakePageOpener();
        var rig = new ExecRig(new OpenSettingsPageHandler(opener, null));
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("open_settings_page", target, LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.Equal(uri, Assert.Single(opener.Opened));
        Assert.False(o.NeedsConfirmation);
        Assert.Contains("khol di hai", o.SpokenReply);
        Assert.Contains("Please", o.SpokenReply);
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(o.SpokenReply));
    }

    [Theory]
    [InlineData("ms-settings:privacy-microphone")]
    [InlineData("registry")]
    [InlineData("uac")]
    [InlineData("windows-defender")]
    public async Task A_page_off_the_map_is_never_opened(string target)
    {
        var opener = new FakePageOpener();
        var rig = new ExecRig(new OpenSettingsPageHandler(opener, null));
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("open_settings_page", target, LanguageCode.English), "t1", CancellationToken.None);
        Assert.Empty(opener.Opened);
        Assert.EndsWith("?", o.ActFailure);
    }

    [Fact]
    public async Task After_the_microphone_page_she_re_checks_and_says_when_it_works()
    {
        var opener = new FakePageOpener();
        var mic = new FakeMicProbe { Value = false, OnAfter = 3 };
        var said = new List<string>();
        var h = new OpenSettingsPageHandler(opener, mic) { RecheckEvery = TimeSpan.FromMilliseconds(10), RecheckFor = TimeSpan.FromSeconds(5), Notify = (t, _) => { lock (said) said.Add(t); } };
        var o = await new ExecRig(h).Exec.ExecuteAsync(ExecRig.Act("open_settings_page", "microphone", LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.Contains("dekhti rahungi", o.SpokenReply);
        await h.Recheck;
        Assert.Equal(SelfServiceReplies.MicNowOn(LanguageCode.Hinglish), Assert.Single(said));
    }

    [Fact]
    public async Task If_the_microphone_stays_off_she_says_so_and_offers_the_page_again()
    {
        var mic = new FakeMicProbe { Value = false };
        var said = new List<string>();
        var h = new OpenSettingsPageHandler(new FakePageOpener(), mic) { RecheckEvery = TimeSpan.FromMilliseconds(10), RecheckFor = TimeSpan.FromMilliseconds(80), Notify = (t, _) => said.Add(t) };
        await new ExecRig(h).Exec.ExecuteAsync(ExecRig.Act("open_settings_page", "microphone", LanguageCode.English), "t1", CancellationToken.None);
        await h.Recheck;
        Assert.Equal(SelfServiceReplies.MicStillOff(LanguageCode.English), Assert.Single(said));
    }

    [Fact]
    public async Task A_working_microphone_needs_no_page_and_a_failed_open_is_said()
    {
        var opener = new FakePageOpener();
        var on = await new ExecRig(new OpenSettingsPageHandler(opener, new FakeMicProbe { Value = true })).Exec
            .ExecuteAsync(ExecRig.Act("open_settings_page", "microphone", LanguageCode.Hinglish), "t1", CancellationToken.None);
        // FX 2026-12-14 (acceptance run 3): the old "Assert.Empty(opener.Opened)" encoded the defect (the person asked to OPEN the page and nothing
        // opened). Now the page opens and she says that the microphone already works.
        Assert.Equal("ms-settings:privacy-microphone", Assert.Single(opener.Opened));
        Assert.Contains("pehle se chalu", on.SpokenReply);
        Assert.Contains("khol di hai", on.SpokenReply);
        var broken = new FakePageOpener { Outcome = LaunchOutcome.Failed };
        var fail = await new ExecRig(new OpenSettingsPageHandler(broken, null)).Exec.ExecuteAsync(ExecRig.Act("open_settings_page", "camera", LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.EndsWith("?", fail.ActFailure);
    }

    [Theory]
    [InlineData("ms-settings:privacy-microphone", true)]
    [InlineData("ms-settings:privacy-webcam", true)]
    [InlineData("ms-settings:windowsupdate", false)]
    [InlineData("https://evil.example.com", false)]
    [InlineData("cmd.exe", false)]
    public void The_real_opener_only_starts_a_page_of_the_closed_map(string uri, bool opens)
    {
        var started = new List<System.Diagnostics.ProcessStartInfo>();
        var o = new VAANI.Native.Device.WindowsSettingsPageOpener(psi => { started.Add(psi); return true; }).Open(uri);
        Assert.Equal(opens ? LaunchOutcome.Started : LaunchOutcome.Failed, o);
        Assert.Equal(opens ? 1 : 0, started.Count);
        if (opens) Assert.True(started[0].UseShellExecute);
    }

    [Theory]
    [InlineData("Allow", true)]
    [InlineData("Deny", false)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData(1, null)]
    public void The_microphone_consent_value_is_read_exactly(object? value, bool? expected) =>
        Assert.Equal(expected, VAANI.Native.Device.WindowsMicrophoneAccess.ParseConsent(value));

    // ---- the internet rung ----

    [Theory]
    [InlineData(true, "weather in delhi today", PermissionTier.Level2Assist)]
    [InlineData(false, "weather in delhi today", PermissionTier.Level3Execute)]
    [InlineData(true, "mail asha@example.com the report", PermissionTier.Level3Execute)]
    [InlineData(true, @"what is in C:\Users\asha\secret.txt", PermissionTier.Level3Execute)]
    [InlineData(true, "sk-abcdefghijklmnop1234 what is this key", PermissionTier.Level3Execute)]
    public void Web_search_asks_when_web_is_not_a_standing_choice_or_the_words_may_be_private(bool standing, string query, PermissionTier tier)
    {
        var h = new WebSearchHandler(new FakeWebLookup(), () => standing);
        var r = h.RiskOf(new ActionRequest("web_search", query, new Dictionary<string, string>()), LanguageCode.Hinglish);
        Assert.Equal(tier, r.Tier);
        if (tier == PermissionTier.Level3Execute) Assert.StartsWith("Internet par", r.ConfirmLine);
    }

    [Fact]
    public async Task A_found_answer_names_its_source()
    {
        var web = new FakeWebLookup();
        var rig = new ExecRig(new WebSearchHandler(web, () => true));
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("web_search", "capital of india", LanguageCode.English), "t1", CancellationToken.None);
        Assert.Null(o.ActFailure);
        Assert.Equal("From the internet (New Delhi — Wikipedia, en.wikipedia.org): New Delhi is the capital of India.", o.SpokenReply);
        Assert.Equal("capital of india", Assert.Single(web.Queries));
    }

    [Fact]
    public async Task The_answer_writer_is_used_and_a_failing_one_falls_back_to_the_source_text()
    {
        var web = new FakeWebLookup();
        var good = new ExecRig(new WebSearchHandler(web, () => true, (_, _, _, _) => Task.FromResult<string?>("Bharat ki rajdhani New Delhi hai.")));
        var a = await good.Exec.ExecuteAsync(ExecRig.Act("web_search", "capital of india", LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.Equal("Internet par mila (New Delhi — Wikipedia, en.wikipedia.org): Bharat ki rajdhani New Delhi hai.", a.SpokenReply);
        var bad = new ExecRig(new WebSearchHandler(web, () => true, (_, _, _, _) => throw new InvalidOperationException("no brain")));
        var b = await bad.Exec.ExecuteAsync(ExecRig.Act("web_search", "capital of india", LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.EndsWith("New Delhi is the capital of India.", b.SpokenReply);
    }

    [Theory]
    [InlineData(WebLookupStatus.NoResults)]
    [InlineData(WebLookupStatus.Failed)]
    public async Task No_result_says_so_and_asks_one_concrete_question(WebLookupStatus status)
    {
        var web = new FakeWebLookup { Result = new(status, Array.Empty<WebSource>()) };
        var o = await new ExecRig(new WebSearchHandler(web, () => true)).Exec.ExecuteAsync(ExecRig.Act("web_search", "zzqx", LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.NotNull(o.ActFailure);
        Assert.Equal(1, o.ActFailure!.Count(c => c == '?'));
        Assert.Equal(status == WebLookupStatus.NoResults ? LadderReplies.WebNothing(LanguageCode.Hinglish, "zzqx") : LadderReplies.WebFailed(LanguageCode.Hinglish), o.ActFailure);
    }

    [Fact]
    public async Task Without_a_web_lookup_she_says_it_is_not_connected_and_asks()
    {
        var o = await new ExecRig(new WebSearchHandler(null, () => true)).Exec.ExecuteAsync(ExecRig.Act("web_search", "news", LanguageCode.English), "t1", CancellationToken.None);
        Assert.Equal(LadderReplies.WebNotConnected(LanguageCode.English), o.ActFailure);
    }

    [Fact]
    public async Task A_private_web_search_is_held_and_runs_only_after_yes()
    {
        var web = new FakeWebLookup();
        var rig = new ExecRig(new WebSearchHandler(web, () => false));
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("web_search", "weather in pune", LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.True(o.NeedsConfirmation);
        // FX 2026-12-14 (owner E7): a weather / news question gets its own short ask line naming the place (the frame stays under 55 characters)
        Assert.Equal("Internet par pune ka mausam dekh loon?", o.SpokenReply);
        Assert.Empty(web.Queries);
        rig.Confirm.Enqueue(ExecRig.Yes());
        await rig.Exec.TryResolvePendingAsync("haan", CancellationToken.None);
        Assert.Single(web.Queries);
    }

    [Fact]
    public void The_wikipedia_summary_extract_is_read_from_the_fetched_text()
    {
        Assert.Equal("Delhi is the capital.", VAANI.Wiring.SelfBrain.ResearchWebLookup.Extract("{\"title\":\"Delhi\",\"extract\":\"Delhi is the capital.\",\"extract_html\":\" Delhi \"}"));
        Assert.Null(VAANI.Wiring.SelfBrain.ResearchWebLookup.Extract("<html>no json</html>"));
        Assert.Null(VAANI.Wiring.SelfBrain.ResearchWebLookup.Extract(null));
    }
}
