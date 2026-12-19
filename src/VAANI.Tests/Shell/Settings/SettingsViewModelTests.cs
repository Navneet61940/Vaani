using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.Shell.Settings;

public class SettingsViewModelTests
{
    private const string Sentinel = "SENTINEL-KEY-w5ab-do-not-leak-91c2";

    private static SettingsViewModel Vm(MemorySettingsPort port, Action<UiLanguage>? apply = null) =>
        new(port, post: null, applyUiLanguage: apply ?? (_ => { }));

    private static SecureString Secret(string text) { var s = new SecureString(); foreach (var c in text) s.AppendChar(c); s.MakeReadOnly(); return s; }

    private static async Task Settle() => await Task.Delay(80);

    [Fact]
    public async Task Round_trip_ui_language_stt_path_embeddings_path_cap_terms_and_switches()
    {
        var model = Path.GetTempFileName(); var emb = Path.GetTempFileName();
        try
        {
            var port = new MemorySettingsPort();
            var vm = Vm(port);
            await vm.LoadAsync();
            vm.SelectedUiLanguage = UiLanguage.Hindi; await Settle();
            vm.SttModelPath = model; vm.EmbeddingsModelPath = emb;
            await vm.SavePathsAsync();
            vm.MonthlyCapText = "12.5"; await vm.SaveCapAsync();
            var p = vm.Providers.First(x => x.Name == "OpenAI");
            p.Model = "gpt-x"; p.PriceInText = "2.5"; p.PriceOutText = "10";
            await vm.SaveTermsAsync(p);
            p.IsOn = true; await Settle();

            Assert.Equal("hi", port.Plain[SettingKeys.UiLanguage]);
            Assert.Equal(model, port.Plain[SettingKeys.SttModelPath]);
            Assert.Equal(emb, port.Plain[SettingKeys.EmbeddingsModelPath]);

            var seen = UiLanguage.English;
            var vm2 = Vm(port, l => seen = l);
            await vm2.LoadAsync();
            Assert.Equal(UiLanguage.Hindi, vm2.SelectedUiLanguage);
            Assert.Equal(UiLanguage.Hindi, seen);                       // the stored language is applied on load
            Assert.Equal(model, vm2.SttModelPath);
            Assert.Equal(emb, vm2.EmbeddingsModelPath);
            Assert.Equal("12.5", vm2.MonthlyCapText);
            Assert.Contains("12.50", vm2.CapSummary); Assert.Contains("1.25", vm2.SpendSummary);
            var p2 = vm2.Providers.First(x => x.Name == "OpenAI");
            Assert.True(p2.IsOn); Assert.Equal("gpt-x", p2.Model); Assert.Equal("2.5", p2.PriceInText); Assert.Equal("10", p2.PriceOutText);
            Assert.Contains("2.5", p2.PriceSummary); Assert.Contains("10", p2.PriceSummary);
            Assert.False(vm2.Providers.First(x => x.Name == "Claude").IsOn);
        }
        finally { File.Delete(model); File.Delete(emb); }
    }

    [Fact]
    public async Task Providers_start_off_and_unpriced_provider_says_so()
    {
        var vm = Vm(new MemorySettingsPort());
        Assert.All(vm.Providers, p => Assert.False(p.IsOn));
        await vm.LoadAsync();
        Assert.All(vm.Providers, p => Assert.False(p.IsOn));
        Assert.Contains("not set", vm.Providers[0].PriceSummary);
        Assert.Contains("No key", vm.Providers[0].KeyStateText);
    }

    [Fact]
    public async Task A_missing_model_path_is_refused_and_a_bad_price_or_cap_is_refused_without_saving()
    {
        var port = new MemorySettingsPort(); var vm = Vm(port); await vm.LoadAsync();
        vm.SttModelPath = Path.Combine(Path.GetTempPath(), "vaani-no-such-model.bin");
        await vm.SavePathsAsync();
        Assert.Contains("does not exist", vm.PathsStatus); Assert.False(port.Plain.ContainsKey(SettingKeys.SttModelPath));
        vm.MonthlyCapText = "abc"; await vm.SaveCapAsync();
        Assert.Contains("number", vm.CapStatus); Assert.Null(port.Cap);
        var p = vm.Providers[0]; p.PriceInText = "-3"; await vm.SaveTermsAsync(p);
        Assert.Contains("number", p.TermsStatus); Assert.Empty(port.Terms);
    }

    [Fact]
    public async Task Level3_toggle_goes_to_the_port_apply_path_both_ways()
    {
        var port = new MemorySettingsPort(); var vm = Vm(port); await vm.LoadAsync();
        Assert.False(vm.Level3Enabled); Assert.Empty(port.Level3Calls);
        vm.Level3Enabled = true; await Settle();
        vm.Level3Enabled = false; await Settle();
        Assert.Equal(new[] { true, false }, port.Level3Calls);
    }

    [Fact]
    public async Task Loading_a_stored_level3_does_not_call_apply_again()
    {
        var port = new MemorySettingsPort(); await port.SetLevel3Async(true, default); port.Level3Calls.Clear();
        var vm = Vm(port); await vm.LoadAsync();
        Assert.True(vm.Level3Enabled); Assert.Empty(port.Level3Calls);
    }

    [Fact]
    public async Task Key_is_stored_through_the_port_and_never_appears_in_any_property_tostring_or_status()
    {
        var port = new MemorySettingsPort(); var vm = Vm(port); await vm.LoadAsync();
        var p = vm.Providers[0];
        var key = Secret(Sentinel);
        await vm.SaveProviderKeyAsync(p, key);

        Assert.Equal(Sentinel, port.LastKeyPlain);                 // the port received it (this is the only place it exists)
        Assert.True(p.KeySaved); Assert.Contains("saved", p.KeyStatus);
        Assert.Throws<ObjectDisposedException>(() => key.Length);  // the view-model disposed it
        AssertNoSentinel(vm); AssertNoSentinel(p);
        foreach (var x in vm.Providers) AssertNoSentinel(x);
        foreach (var e in vm.Engines) AssertNoSentinel(e);
        Assert.DoesNotContain(Sentinel, string.Join("|", port.Log) + string.Join("|", port.KeyCalls));
    }

    [Fact]
    public async Task A_failed_key_save_reports_the_reason_not_the_key_and_empty_key_is_refused()
    {
        var port = new MemorySettingsPort { FailKeyWith = "the disk is read-only" };
        var vm = Vm(port); await vm.LoadAsync();
        var p = vm.Providers[0];
        await vm.SaveProviderKeyAsync(p, Secret(Sentinel));
        Assert.False(p.KeySaved); Assert.Contains("read-only", p.KeyStatus); Assert.DoesNotContain(Sentinel, p.KeyStatus);
        Assert.Empty(port.KeysSaved);
        port.KeyCalls.Clear();
        await vm.SaveProviderKeyAsync(p, Secret(""));
        Assert.Empty(port.KeyCalls); Assert.Contains("first", p.KeyStatus);
        await vm.SaveProviderKeyAsync(p, null);
        Assert.Empty(port.KeyCalls);
    }

    private static void AssertNoSentinel(object o)
    {
        Assert.DoesNotContain(Sentinel, o.ToString() ?? "");
        foreach (var prop in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(x => x.GetIndexParameters().Length == 0))
        {
            object? v; try { v = prop.GetValue(o); } catch { continue; }
            if (v is string s) Assert.DoesNotContain(Sentinel, s);
            else if (v is SecureString) Assert.Fail("a SecureString is exposed as a property: " + prop.Name);
            else if (v is IEnumerable en && v is not string) foreach (var item in en) Assert.DoesNotContain(Sentinel, item?.ToString() ?? "");
        }
    }

    // ---- speech status: honest, from the runtime facts the port reports ----

    [Fact]
    public async Task Speech_section_shows_ready_and_the_runtimes_own_reason_for_missing_engines_and_voices()
    {
        var port = new MemorySettingsPort
        {
            Speech = new SpeechStatus(new[]
            {
                new EngineStatus("speech_to_text", false, "speech-to-text engine is not installed"),
                new EngineStatus("text_to_speech", true, ""),
                new EngineStatus("microphone", false, "microphone is not available (no voice engine is connected)"),
            }, new[] { "Zira", "Hemant" }, ""),
        };
        var vm = Vm(port); await vm.LoadAsync();
        Assert.Equal(3, vm.Engines.Count);
        Assert.Equal("not available yet: speech-to-text engine is not installed", vm.Engines[0].State);
        Assert.Equal("ready", vm.Engines[1].State);
        Assert.StartsWith("not available yet: microphone", vm.Engines[2].State);
        Assert.Equal("Zira, Hemant", vm.VoicesText);

        port.Speech = new SpeechStatus(new[] { new EngineStatus("text_to_speech", true, "") }, Array.Empty<string>(), "no voices were reported");
        await vm.LoadAsync();
        Assert.Equal("not available yet: no voices were reported", vm.VoicesText);
    }

    [Fact]
    public async Task Without_an_engine_status_source_the_view_model_says_so_instead_of_inventing_engines()
    {
        var vm = Vm(new MemorySettingsPort { Speech = null }); await vm.LoadAsync();
        Assert.Empty(vm.Engines); Assert.NotEmpty(vm.SpeechStatusNote); Assert.Equal("", vm.VoicesText);
    }

    // ---- localisation: every Settings / Screen string in EN, HI, Hinglish ----

    private static string[] LocalisedKeys() => UiText.Keys.Where(k => k.StartsWith("settings.", StringComparison.Ordinal) || k.StartsWith("screen.", StringComparison.Ordinal)).ToArray();

    [Fact]
    public void Every_settings_and_screen_key_exists_in_all_three_languages_non_empty_with_matching_placeholders()
    {
        var keys = LocalisedKeys();
        Assert.True(keys.Length >= 60, "expected the Settings/Screen string table, got " + keys.Length);
        var deva = new Regex("[ऀ-ॿ]");
        foreach (var k in keys)
        {
            var en = UiText.Get(k, UiLanguage.English); var hi = UiText.Get(k, UiLanguage.Hindi); var hl = UiText.Get(k, UiLanguage.Hinglish);
            Assert.False(string.IsNullOrWhiteSpace(en), k + " en"); Assert.False(string.IsNullOrWhiteSpace(UiText.Hindi(k)), k + " hi");
            Assert.False(string.IsNullOrWhiteSpace(UiText.HinglishText(k)), k + " hinglish");
            Assert.DoesNotContain("[" + k + "]", en + hi + hl);
            Assert.Matches(deva, hi);                                         // Hindi is Devanagari
            if (k != "settings.ui.hi") { Assert.DoesNotMatch(deva, hl); Assert.DoesNotMatch(deva, en); }   // Hinglish and English are Roman script
            int Holes(string s) => Regex.Matches(s, @"\{\d\}").Count;
            Assert.Equal(Holes(en), Holes(hi)); Assert.Equal(Holes(en), Holes(hl));
        }
    }

    [Fact]
    public void Language_switch_changes_the_settings_strings_live_and_hinglish_differs_from_english()
    {
        using (UiText.OverrideForCurrentThread(UiLanguage.English)) Assert.Equal("Settings", UiText.Get("settings.title"));
        using (UiText.OverrideForCurrentThread(UiLanguage.Hindi)) { Assert.Equal("सेटिंग्स", UiText.Get("settings.title")); Assert.Equal("सेटिंग्स", LocalizedText.Instance["settings.title"]); }
        using (UiText.OverrideForCurrentThread(UiLanguage.Hinglish))
        {
            Assert.Contains("Default mein off", UiText.Get("settings.provider.note"));
            Assert.Equal(UiText.Get("settings.provider.note"), LocalizedText.Instance["settings.provider.note"]);
        }
        Assert.Equal(UiLanguage.Hinglish, UiText.Parse("hinglish")); Assert.Equal(UiLanguage.Hindi, UiText.Parse("hi")); Assert.Equal(UiLanguage.English, UiText.Parse("en"));
    }

    [Fact]
    public void View_model_sentences_follow_the_ui_language_including_provider_labels()
    {
        var vm = Vm(new MemorySettingsPort());
        using (UiText.OverrideForCurrentThread(UiLanguage.Hindi))
        {
            Assert.Contains("AI सहायक", vm.AboutText);
            Assert.Equal("OpenAI इस्तेमाल करें", vm.Providers[0].UseLabel);
        }
        using (UiText.OverrideForCurrentThread(UiLanguage.Hinglish)) Assert.Contains("insaan nahi", vm.AboutText);
        Assert.Contains("AI assistant, not a person", vm.AboutText);   // English stays the default
        Assert.Equal("Use OpenAI", vm.Providers[0].UseLabel);
    }

    [Fact]
    public void Language_codes_round_trip()
    {
        foreach (var l in new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish })
            Assert.Equal(l, UiText.Parse(SettingsViewModel.UiLanguageCode(l)));
    }
}
