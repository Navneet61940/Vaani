// EXAMINER (EX-d-work-ui) Area 10: error states, long text, settings validation, key handling, endpoint refusal. View-model level over the real runtime graph.
using System.Security;
using System.Text.RegularExpressions;
using VAANI.Core.Models;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Integration;
using VAANI.Wiring;
using Xunit;
using BrainTurnKind = VAANI.Brain.Conversation.TurnKind;

namespace VAANI.Tests.Examiner.Ui;

public class UiStateAndSettingsTests
{
    private static SecureString Secure(string s) { var x = new SecureString(); foreach (var c in s) x.AppendChar(c); x.MakeReadOnly(); return x; }

    // ------------------------------------------------------------------------------------------------------------------ error states

    public static IEnumerable<object[]> Langs() => new[]
    {
        new object[] { LanguageCode.English, "english", "please tell me a river fact" },
        new object[] { LanguageCode.Hindi, "hindi", "कृपया मुझे नदी के बारे में कुछ बताओ" },
        new object[] { LanguageCode.Hinglish, "hinglish", "please mujhe nadi ke baare mein kuch batao" },
    };
    public static IEnumerable<object[]> NonEnglish() => Langs().Where(a => (LanguageCode)a[0] != LanguageCode.English);

    [Theory, Trait("Examiner", "Check")]
    [MemberData(nameof(Langs))]
    public async Task When_the_model_is_unavailable_the_person_gets_an_honest_sentence_and_the_window_is_not_stuck(LanguageCode lang, string wire, string said)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => r.Model.FailRole(ScriptedModelTransport.RolePlanner));
        await rig.TypeAsync(said);
        var last = rig.TurnTexts.Last();
        Assert.NotEqual(said, last);
        Assert.False(string.IsNullOrWhiteSpace(last));
        Assert.Matches(new Regex("model|reach|answer|मॉडल|जवाब|nahi|ho saka|नहीं", RegexOptions.IgnoreCase), last);
        Assert.DoesNotMatch(new Regex("HttpRequestException|examiner:|Exception|at VAANI|stack", RegexOptions.IgnoreCase), last);
        Assert.False(rig.Vm.Conversation.IsBusy);
        Assert.True(rig.Vm.Conversation.SendCommand.CanExecute(null) == false, "send must be disabled for an empty box, enabled again once something is typed");
        rig.Vm.Conversation.InputText = "again";
        Assert.True(rig.Vm.Conversation.SendCommand.CanExecute(null));
        _ = wire; _ = lang;
    }

    // Finding EXD-16 (MEDIUM): the "model unavailable" sentence is English whatever language the person speaks (RuntimeText.PlannerError is English only).
    [Theory, Trait("Examiner", "Defect")]
    [MemberData(nameof(NonEnglish))]
    public async Task EXD_16_the_model_unavailable_sentence_is_in_the_users_language(LanguageCode lang, string wire, string said)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => r.Model.FailRole(ScriptedModelTransport.RolePlanner));
        rig.UseLanguage(lang);   // the person's language setting (owner 2026-12-13: never detected from the text)
        await rig.TypeAsync(said);
        var last = rig.TurnTexts.Last();
        Assert.False(Regex.IsMatch(last, "could not answer|no model is reachable|took too long|could not be used", RegexOptions.IgnoreCase), $"[{lang}] English error sentence: '{last}'");
        if (lang == LanguageCode.Hindi) Assert.True(ExamLang.HasDevanagari(last), last);
        _ = wire;
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_model_that_hangs_is_cut_off_with_a_timeout_sentence_and_the_box_is_usable_again()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => r.Model.HangRole(ScriptedModelTransport.RolePlanner));
        var send = rig.TypeAsync("please tell me a river fact");
        var done = await Task.WhenAny(send, Task.Delay(TimeSpan.FromSeconds(40))) == send;
        Assert.True(done, "the typed turn never ended although the model hangs");
        await send;
        Assert.False(rig.Vm.Conversation.IsBusy);
        Assert.False(string.IsNullOrWhiteSpace(rig.TurnTexts.Last()));
        Assert.NotEqual("please tell me a river fact", rig.TurnTexts.Last());
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task When_the_microphone_cannot_start_the_button_says_why_in_words_and_typing_still_works()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => r.Model.Plans["what is a river"] = Wire.Reply("english", "A river is a stream of water."), voice: false);
        Assert.NotEmpty(rig.Runtime.Unavailable);
        rig.Vm.Conversation.MicCommand.Execute(null);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Vm.Conversation.Mic.UnavailableReason.Length > 0 || rig.Vm.Conversation.StatusLine.Length > 0));
        var mic = rig.Vm.Conversation.Mic;
        Assert.Equal(MicState.Off, mic.State);
        Assert.True(mic.UnavailableReason.Length > 10, "reason: '" + mic.UnavailableReason + "'");
        Assert.DoesNotMatch(new Regex("Exception|null|_failed|speech_to_text|microphone_"), mic.UnavailableReason);
        Assert.StartsWith("Mic off - ", mic.Label);
        await rig.TypeAsync("what is a river");
        Assert.Contains("A river is a stream of water.", rig.TurnTexts);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_stop_all_with_nothing_running_reports_in_words_and_does_not_claim_work_was_stopped()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        await rig.Vm.StopAllAsync();
        Assert.False(string.IsNullOrWhiteSpace(rig.Vm.Ribbon.StopResultText));
        Assert.Empty(rig.Runtime.WorkItems);
    }

    // ------------------------------------------------------------------------------------------------------------------ long text

    [Fact, Trait("Examiner", "Check")]
    public async Task A_very_long_typed_text_neither_crashes_nor_leaves_the_window_busy_and_the_user_line_is_kept_whole()
    {
        using var sb = new ExamSandbox();
        var big = string.Concat(Enumerable.Repeat("नदी river nadi 😀 ", 20_000));   // ~ 340 000 chars
        await using var rig = await sb.StartRigAsync();
        var t = rig.TypeAsync(big);
        Assert.True(await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(60))) == t, "the long turn did not finish in 60 s");
        await t;
        Assert.False(rig.Vm.Conversation.IsBusy);
        Assert.Equal(big.Trim(), rig.Vm.Conversation.Turns[0].Text);
        Assert.True(rig.Vm.Conversation.Turns.Count >= 2, "no answer / error line was shown");
        Assert.False(UiKit.HasLoneSurrogate(rig.TurnTexts.Last()));
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_two_megabyte_model_reply_is_handled_without_a_crash_and_is_not_shown_as_a_cut_half_emoji()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => r.Model.Plans["tell me a long story"] = ExamModel.OversizedReply);
        await rig.TypeAsync("tell me a long story");
        Assert.False(rig.Vm.Conversation.IsBusy);
        Assert.Equal(2, rig.Vm.Conversation.Turns.Count);
        Assert.False(UiKit.HasLoneSurrogate(rig.Vm.Conversation.Turns[1].Text));
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_long_user_sentence_in_the_trigger_log_is_never_cut_into_a_broken_character()
    {
        using var sb = new ExamSandbox();
        var said = "please remember this " + string.Concat(Enumerable.Repeat("😀नदी", 150));
        await using var rig = await sb.StartRigAsync(r => r.Model.Plans["please remember this"] = Wire.Remember("english", "a long emoji note"));
        await rig.TypeAsync(said);
        Assert.All(rig.TurnTexts, t => Assert.False(UiKit.HasLoneSurrogate(t), "a shown line has a broken character"));
        Assert.False(rig.Vm.Conversation.IsBusy);
        foreach (var v in rig.ViewsSnapshot())
            foreach (var row in rig.Parts.TriggerLog.ReadByTurn(v.TurnId))
            {
                Assert.False(UiKit.HasLoneSurrogate(row.Entry.Trigger.Value), "trigger text was cut inside a surrogate pair");
                Assert.False(UiKit.HasLoneSurrogate(row.Entry.Why ?? ""), "why was cut inside a surrogate pair");
            }
    }

    // ------------------------------------------------------------------------------------------------------------------ monthly cap

    public static IEnumerable<object[]> BadCaps() => new[] { "abc", "NaN", "Infinity", "-Infinity", "-1", "-0.01", "1e5", "१००", "1.2.3", "$5", "5 USD", "99999999999999999999999999999999", "0x10", "∞", "five" }
        .Select(s => new object[] { s });

    [Theory, Trait("Examiner", "Check")]
    [MemberData(nameof(BadCaps))]
    public async Task A_bad_monthly_cap_is_refused_with_the_cap_message_and_the_stored_cap_is_unchanged(string bad)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        rig.Vm.Settings.MonthlyCapText = "12.5";
        await rig.Vm.Settings.SaveCapAsync();
        Assert.Equal(UiText.Get("settings.cap.saved"), rig.Vm.Settings.CapStatus);
        rig.Vm.Settings.MonthlyCapText = bad;
        await rig.Vm.Settings.SaveCapAsync();
        Assert.Equal(UiText.Get("settings.cap.bad"), rig.Vm.Settings.CapStatus);
        var d = await rig.SettingsPort.LoadDetailsAsync(default);
        Assert.Equal(12.5m, d.Value!.MonthlyCap);
        var all = await rig.Graph.Settings.GetAllAsync();
        Assert.Equal("12.5", all.Value!["gateway.cap.monthly"]);
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Hindi)]
    [InlineData(UiLanguage.Hinglish)]
    public async Task The_bad_cap_message_is_in_the_chosen_display_language(UiLanguage lang)
    {
        using var sb = new ExamSandbox();
        using var _ = new UiLangScope(lang);
        await using var rig = await sb.StartRigAsync();
        rig.Vm.Settings.MonthlyCapText = "NaN";
        await rig.Vm.Settings.SaveCapAsync();
        var msg = rig.Vm.Settings.CapStatus;
        Assert.Equal(UiText.Get("settings.cap.bad", lang), msg);
        if (lang == UiLanguage.Hindi) Assert.True(ExamLang.HasDevanagari(msg));
        else Assert.False(ExamLang.HasDevanagari(msg));
        if (lang == UiLanguage.Hinglish) Assert.NotEqual(UiText.Get("settings.cap.bad", UiLanguage.English), msg);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_huge_but_valid_cap_is_stored_and_a_turn_and_the_status_ribbon_still_work()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => r.Model.Plans["what is a river"] = Wire.Reply("english", "A river is a stream."));
        rig.Vm.Settings.MonthlyCapText = decimal.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await rig.Vm.Settings.SaveCapAsync();
        Assert.Equal(UiText.Get("settings.cap.saved"), rig.Vm.Settings.CapStatus);
        await rig.TypeAsync("what is a river");
        await rig.Vm.Ribbon.RefreshAsync();
        Assert.Contains("A river is a stream.", rig.TurnTexts);
        Assert.False(string.IsNullOrWhiteSpace(rig.Vm.Ribbon.BudgetText));
        Assert.DoesNotMatch(new Regex("Exception|overflow", RegexOptions.IgnoreCase), rig.Vm.Ribbon.BudgetText + rig.Vm.Settings.CapSummary);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task An_empty_cap_clears_the_cap_and_a_cap_of_zero_is_a_real_cap_not_no_cap()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        rig.Vm.Settings.MonthlyCapText = "0";
        await rig.Vm.Settings.SaveCapAsync();
        Assert.Equal(0m, (await rig.SettingsPort.LoadDetailsAsync(default)).Value!.MonthlyCap);
        rig.Vm.Settings.MonthlyCapText = "   ";
        await rig.Vm.Settings.SaveCapAsync();
        Assert.Null((await rig.SettingsPort.LoadDetailsAsync(default)).Value!.MonthlyCap);
        Assert.Equal(UiText.Get("settings.cap.none"), rig.Vm.Settings.CapSummary);
    }

    // ------------------------------------------------------------------------------------------------------------------ provider terms

    [Theory, Trait("Examiner", "Check")]
    [InlineData("-1", "1")]
    [InlineData("1", "-0.5")]
    [InlineData("abc", "1")]
    [InlineData("NaN", "1")]
    [InlineData("1", "Infinity")]
    [InlineData("1e3", "1")]
    public async Task A_bad_price_is_refused_with_the_terms_message_and_nothing_is_stored(string priceIn, string priceOut)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var p = rig.Vm.Settings.Providers.First();
        p.Model = "model-x"; p.PriceInText = priceIn; p.PriceOutText = priceOut;
        await rig.Vm.Settings.SaveTermsAsync(p);
        Assert.Equal(UiText.Get("settings.provider.terms.bad"), p.TermsStatus);
        var all = (await rig.Graph.Settings.GetAllAsync()).Value!;
        Assert.DoesNotContain(all.Keys, k => k.StartsWith("gateway.provider.") && k.EndsWith(".price_in") && all[k] != "");
        Assert.DoesNotContain(all.Keys, k => k.StartsWith("gateway.provider.") && k.EndsWith(".model") && all[k] == "model-x");
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task Only_one_price_is_refused_with_a_reason_and_nothing_is_stored()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var p = rig.Vm.Settings.Providers.First();
        p.Model = "model-x"; p.PriceInText = "1.5"; p.PriceOutText = "";
        await rig.Vm.Settings.SaveTermsAsync(p);
        Assert.Contains("both prices", p.TermsStatus);
        var all = (await rig.Graph.Settings.GetAllAsync()).Value!;
        Assert.DoesNotContain(all.Keys, k => k.EndsWith(".price_in") && all[k] != "");
        Assert.DoesNotContain(all.Keys, k => k.EndsWith(".model") && all[k] == "model-x");
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task Switching_a_provider_on_without_a_model_is_refused_in_words_and_stays_off_in_storage()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var p = rig.Vm.Settings.Providers.First(x => x.Name == "Custom endpoint");   // the custom endpoint has no built-in model: the person must pick one
        p.IsOn = true;
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Vm.Settings.UnavailableNotice.Length > 0));
        Assert.Contains("no model", rig.Vm.Settings.UnavailableNotice);
        var stored = await rig.SettingsPort.LoadAsync(default);
        Assert.All(stored.Value!.ProvidersOn.Values, on => Assert.False(on));
    }

    // Finding EXD-17 (MEDIUM): after the refusal above the provider switch stays visibly ON in the window although storage and gateway say OFF.
    // A person sees "OpenAI: on" (and thinks outside calls are enabled / paid for), while nothing was saved.
    [Fact, Trait("Examiner", "Defect")]
    public async Task EXD_17_a_provider_switch_that_storage_refused_is_shown_as_off()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var p = rig.Vm.Settings.Providers.First(x => x.Name == "Custom endpoint");   // the custom endpoint has no built-in model: the person must pick one
        p.IsOn = true;
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Vm.Settings.UnavailableNotice.Length > 0));
        Assert.False(p.IsOn, $"switch '{p.Name}' still shows ON after the store refused it ('{rig.Vm.Settings.UnavailableNotice}')");
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task An_empty_or_blank_model_id_cannot_be_saved_for_an_enabled_provider_and_the_old_model_stays()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var p = rig.Vm.Settings.Providers.First(x => x.Name == "Custom endpoint");   // the custom endpoint has no built-in model: the person must pick one
        await rig.SettingsPort.SetBrainBaseUrlAsync("custom", "https://llm.example.test/v1", default);   // the custom endpoint also needs an address before it can be switched on
        p.Model = "model-x"; p.PriceInText = "1"; p.PriceOutText = "2";
        await rig.Vm.Settings.SaveTermsAsync(p);
        Assert.Equal(UiText.Get("settings.provider.terms.saved"), p.TermsStatus);
        p.IsOn = true;
        Assert.True(await IntegrationRig.UntilAsync(() => rig.SettingsPort.LoadAsync(default).Result.Value!.ProvidersOn.Values.Any(v => v)));
        foreach (var blank in new[] { "", "   ", "\t" })
        {
            p.Model = blank;
            await rig.Vm.Settings.SaveTermsAsync(p);
            Assert.NotEqual(UiText.Get("settings.provider.terms.saved"), p.TermsStatus);
            var d = (await rig.SettingsPort.LoadDetailsAsync(default)).Value!.Providers.First(x => x.Name == "Custom endpoint");
            Assert.Equal("model-x", d.Model);
        }
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_monthly_cap_cannot_be_set_while_an_enabled_provider_has_no_price_and_the_cap_is_not_stored()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var p = rig.Vm.Settings.Providers.First();
        p.Model = "model-x";
        await rig.Vm.Settings.SaveTermsAsync(p);
        p.IsOn = true;
        Assert.True(await IntegrationRig.UntilAsync(() => rig.SettingsPort.LoadAsync(default).Result.Value!.ProvidersOn.Values.Any(v => v)));
        rig.Vm.Settings.MonthlyCapText = "5";
        await rig.Vm.Settings.SaveCapAsync();
        Assert.Contains("cap could not be enforced", rig.Vm.Settings.CapStatus);
        Assert.Null((await rig.SettingsPort.LoadDetailsAsync(default)).Value!.MonthlyCap);
    }

    // Finding EXD-18 (LOW): a model id with control characters or a newline is accepted and stored; it ends up inside a request body / audit line.
    [Theory, Trait("Examiner", "Defect")]
    [InlineData("gpt\n-4")]
    [InlineData("gpt\r\n{\"x\":1}")]
    [InlineData("gpt\u0000-4")]
    [InlineData("a b c d e f")]
    public async Task EXD_18_a_model_id_with_control_characters_or_spaces_is_refused(string model)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var p = rig.Vm.Settings.Providers.First();
        p.Model = model; p.PriceInText = ""; p.PriceOutText = "";
        await rig.Vm.Settings.SaveTermsAsync(p);
        var stored = (await rig.SettingsPort.LoadDetailsAsync(default)).Value!.Providers.First().Model;
        Assert.True(string.IsNullOrEmpty(stored) || stored != model.Trim(), $"model id {System.Text.Json.JsonSerializer.Serialize(model)} was stored as is");
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_huge_model_id_is_refused_with_words_and_does_not_crash()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var p = rig.Vm.Settings.Providers.First();
        p.Model = new string('m', 200_000);
        await rig.Vm.Settings.SaveTermsAsync(p);
        Assert.NotEqual(UiText.Get("settings.provider.terms.saved"), p.TermsStatus);
        Assert.False(string.IsNullOrWhiteSpace(p.TermsStatus));
        Assert.DoesNotContain(new string('m', 1000), p.TermsStatus);          // the status does not echo 200 000 characters
    }

    // ------------------------------------------------------------------------------------------------------------------ paths

    [Fact, Trait("Examiner", "Check")]
    public async Task A_model_path_that_is_missing_or_is_a_folder_is_refused_and_not_stored_but_an_existing_file_is_saved()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var s = rig.Vm.Settings;
        foreach (var bad in new[] { Path.Combine(sb.Scratch, "missing.bin"), sb.Scratch, "not a path at all", "C:\\definitely\\not\\here\\x.bin" })
        {
            s.SttModelPath = bad;
            await s.SavePathsAsync();
            Assert.Equal(UiText.Format("settings.speech.path.bad", bad), s.PathsStatus);
        }
        Assert.Equal("", (await rig.SettingsPort.LoadDetailsAsync(default)).Value!.SttModelPath);
        var ok = Path.Combine(sb.Scratch, "ggml-test.bin"); File.WriteAllText(sb.Inside(ok), "x");
        s.SttModelPath = ok;
        await s.SavePathsAsync();
        Assert.Equal(UiText.Get("settings.speech.path.saved"), s.PathsStatus);
        Assert.Equal(ok, (await rig.SettingsPort.LoadDetailsAsync(default)).Value!.SttModelPath);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task Only_the_four_known_plain_settings_can_be_written_from_the_settings_screen()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        foreach (var key in new[] { "server.stop.endpoint", "gateway.cap.monthly", "permissions.level3", "devtools.allowed", "gateway.provider.openai.secret", "" })
        {
            var r = await rig.SettingsPort.SaveSettingAsync(key, "x", default);
            Assert.False(r.IsAvailable, key);
            Assert.False(string.IsNullOrWhiteSpace(r.UnavailableReason));
        }
        Assert.DoesNotContain("devtools.allowed", (await rig.Graph.Settings.GetAllAsync()).Value!.Keys);
    }

    // ------------------------------------------------------------------------------------------------------------------ endpoint

    [Theory, Trait("Examiner", "Check")]
    [InlineData("not a url")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://127.0.0.1/")]
    [InlineData("http://example.invalid/")]
    [InlineData("http://127.0.0.1.invalid/")]
    [InlineData("http://localhost.invalid:80/")]
    [InlineData("http://good.test@evil.invalid/")]
    [InlineData("http://127.0.0.1@evil.invalid:1/")]
    [InlineData("http://169.254.169.254/")]
    [InlineData("http://10.0.0.5:8780/")]
    [InlineData("//127.0.0.1/")]
    [InlineData("http://[::ffff:8.8.8.8]/")]
    public async Task A_stop_endpoint_that_is_not_a_loopback_http_url_is_refused_before_anything_is_sent_and_the_local_stop_still_happens(string endpoint)
    {
        using var sb = new ExamSandbox();
        await sb.SeedAsync(("server.stop.endpoint", endpoint));
        await using var rig = await sb.StartRigAsync(r =>
        {
            WorkKitUse(r);
            r.Model.Plans["do job"] = Wire.Work("english", "a long job", "reasoning");
        });
        await rig.TypeAsync("do job");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.Any(w => w.State == WorkItemState.Running)));
        var stop = await rig.Runtime.StopAllAsync();
        Assert.True(stop.KillSwitchEngaged);
        Assert.All(rig.Runtime.WorkItems, w => Assert.Equal(WorkItemState.Cancelled, w.State));
        Assert.NotEqual(VAANI.Security.ServerStopState.Reached, stop.Server.State);
        Assert.DoesNotContain(rig.Model.OffMachine(), u => u.Scheme is "http" or "https" && !u.IsLoopback);
    }

    private static void WorkKitUse(IntegrationRig r) => VAANI.Tests.Examiner.Work.WorkKit.UseProvider(r, new HangingProvider());

    // ------------------------------------------------------------------------------------------------------------------ keys

    [Fact, Trait("Examiner", "Check")]
    public async Task A_key_typed_into_settings_is_stored_encrypted_and_is_never_echoed_by_any_view_model_status_or_file()
    {
        using var sb = new ExamSandbox();
        using var console = new ConsoleCapture();
        await using var rig = await sb.StartRigAsync(r => r.Options.SecretProtector = new ExamOpaqueProtector());
        var p = rig.Vm.Settings.Providers.First();
        await rig.Vm.Settings.SaveProviderKeyAsync(p, Secure(ExamSecrets.OpenAiKey));
        Assert.Equal(UiText.Get("settings.provider.key.saved"), p.KeyStatus);
        Assert.True(p.KeySaved);

        var shown = UiKit.Strings(rig.Vm).Concat(UiKit.Strings(p, "provider")).ToList();
        Assert.True(shown.Count > 50, "walker found only " + shown.Count + " strings");
        Assert.DoesNotContain(shown, s => s.Value.Contains("TEST-SENTINEL", StringComparison.OrdinalIgnoreCase));
        var details = await rig.SettingsPort.LoadDetailsAsync(default);
        Assert.DoesNotContain("TEST-SENTINEL", details.Value!.ToString() + string.Join(",", details.Value.Providers.Select(x => x.ToString())), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TEST-SENTINEL", console.Text, StringComparison.OrdinalIgnoreCase);
        var leaks = sb.Leaks(shown.Select(s => s.Value).ToArray());
        Assert.True(leaks.Count == 0, string.Join("; ", leaks));

        // a refused key (empty) says so without echoing; a failed key store does not echo either
        await rig.Vm.Settings.SaveProviderKeyAsync(p, Secure(""));
        Assert.Equal(UiText.Get("settings.provider.key.empty"), p.KeyStatus);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_key_that_fails_to_store_is_reported_without_the_key_in_the_message()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => r.Options.SecretProtector = new ThrowingProtector());
        var p = rig.Vm.Settings.Providers.First();
        string status;
        try { await rig.Vm.Settings.SaveProviderKeyAsync(p, Secure(ExamSecrets.AnthropicKey)); status = p.KeyStatus; }
        catch (Exception ex) { status = "THREW " + ex; }
        Assert.DoesNotContain("TEST-SENTINEL", status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("THREW", status);
        Assert.False(p.KeySaved);
        Assert.False(string.IsNullOrWhiteSpace(status));
        Assert.Empty(sb.Leaks(UiKit.Strings(rig.Vm).Select(s => s.Value).ToArray()));
    }

    private sealed class ThrowingProtector : VAANI.Wiring.Secrets.ISecretProtector
    {
        public string Protect(string plain) => throw new InvalidOperationException("examiner: protector failed for " + plain);
        public string Unprotect(string cipher) => throw new InvalidOperationException("examiner: cannot decrypt");
    }
}
