// SU 2026-12-14: localisation completeness of the redesigned Settings (every key the page uses exists in English, Hindi and Hinglish, same
// placeholders, no English sentence in Hindi, no Devanagari in Hinglish) and the contrast of the page's colour tokens (dark, light).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.Shell.SettingsHub;

public class SettingsHubTextTests
{
    private static readonly string ShellDir = FindShellDir();

    private static string FindShellDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "VAANI.Shell"))) d = d.Parent;
        return d is null ? "" : Path.Combine(d.FullName, "src", "VAANI.Shell");
    }

    private static IReadOnlyList<(string Key, string En, string Hi, string Hinglish)> Table =>
        UiText.ExtensionTables.Single(t => t.Source == "UiTextSettingsHub.cs").Entries;

    /// <summary>Product names and units that may stay in Latin letters inside Hindi text.</summary>
    private static readonly HashSet<string> LatinAllowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "Vaani", "SkillPack", "Piper", "OpenRouter", "Gemini", "Claude", "OpenAI", "GPT", "Qwen", "llama", "GGUF", "OneCore", "SAPI", "Whisper", "voicemic", "Windows", "Mic", "Lab", "MCP", "zip", "VRM", "vrm", "AI", "API", "KB", "MB", "ms", "SKILL", "md",
        "Technology", "X", "Hinglish", "Hindi", "English", 
    };

    public static IEnumerable<object[]> UsedKeys()
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var f in new[] { @"Views\SettingsView.xaml", @"Views\SkillsPage.xaml", @"Views\SettingsKit.xaml" })
            foreach (Match m in Regex.Matches(File.ReadAllText(Path.Combine(ShellDir, f)), @"LiveLoc ((hub|skills)\.[A-Za-z0-9_.]+)\}")) keys.Add(m.Groups[1].Value);
        foreach (var f in new[] { @"ViewModels\SettingsPageViewModel.cs", @"ViewModels\SkillsPageViewModel.cs", @"ViewModels\SettingsViewModel.cs", @"Views\SkillsPage.xaml.cs", @"Theme\SettingsText.cs" })
            foreach (Match m in Regex.Matches(File.ReadAllText(Path.Combine(ShellDir, f)), "\"((hub|skills)\\.[A-Za-z0-9_.]+[A-Za-z0-9_])\"")) keys.Add(m.Groups[1].Value);
        return keys.Select(k => new object[] { k });
    }

    [Theory]
    [MemberData(nameof(UsedKeys))]
    public void Every_key_the_page_uses_exists_in_all_three_languages(string key)
    {
        Assert.True(UiText.Has(key), "missing key " + key);
        foreach (var l in new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish })
            Assert.False(string.IsNullOrWhiteSpace(UiText.Get(key, l)), key + " " + l);
        Assert.False(string.IsNullOrWhiteSpace(UiText.HinglishText(key)), "no Hinglish for " + key);
    }

    [Fact]
    public void The_page_uses_well_over_a_hundred_keys_and_the_scan_finds_them()
    {
        Assert.True(Directory.Exists(ShellDir), "source folder not found from " + AppContext.BaseDirectory);
        Assert.True(UsedKeys().Count() > 100);
        Assert.True(Table.Count > 250);
    }

    [Fact]
    public void Every_card_and_category_has_title_help_tip_and_search_words_in_three_languages()
    {
        foreach (var s in SettingsCatalog.Settings)
            foreach (var part in new[] { "title", "help", "tip", "kw" })
                foreach (var l in new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish })
                    Assert.False(UiText.Get("hub.s." + s.Id + "." + part, l).StartsWith('['), s.Id + "." + part + " " + l);
        foreach (var c in SettingsCatalog.Categories)
            foreach (var key in new[] { "hub.cat." + c.Id, "hub.cat." + c.Id + ".help" })
                Assert.True(UiText.Has(key), key);
    }

    [Fact]
    public void Placeholders_match_in_every_language()
    {
        static string P(string s) => string.Join(",", Regex.Matches(s, @"\{\d\}").Select(m => m.Value).OrderBy(x => x));
        foreach (var (key, en, hi, hing) in Table)
        {
            Assert.True(P(en) == P(hi), key + ": Hindi placeholders differ");
            Assert.True(P(en) == P(hing), key + ": Hinglish placeholders differ");
            _ = string.Format(en, "a", "b", "c"); _ = string.Format(hi, "a", "b", "c"); _ = string.Format(hing, "a", "b", "c");
        }
    }

    [Fact]
    public void Hindi_texts_are_Devanagari_with_only_product_names_in_Latin()
    {
        foreach (var (key, _, hi, _) in Table)
        {
            Assert.True(hi.Any(c => c >= 'ऀ' && c <= 'ॿ'), key + ": no Devanagari in the Hindi text");
            var latin = Regex.Matches(hi, "[A-Za-z]+").Select(m => m.Value).Where(w => !LatinAllowed.Contains(w)).ToList();
            Assert.True(latin.Count == 0, key + ": English inside the Hindi text: " + string.Join(" ", latin));
        }
    }

    [Fact]
    public void Hinglish_texts_are_roman_letters_and_most_sentences_are_not_just_the_English()
    {
        var sentences = 0; var same = 0;
        foreach (var (key, en, _, hing) in Table)
        {
            Assert.False(hing.Any(c => c >= 'ऀ' && c <= 'ॿ'), key + ": Devanagari inside Hinglish");
            if (en.Split(' ').Length >= 4) { sentences++; if (string.Equals(en, hing, StringComparison.OrdinalIgnoreCase)) same++; }
        }
        Assert.True(same * 10 <= sentences, $"{same} of {sentences} Hinglish sentences are the English text");
    }

    [Fact]
    public void No_key_of_the_page_repeats_inside_its_table_or_in_another_table()
    {
        var mine = Table.Select(e => e.Key).ToList();
        Assert.Equal(mine.Count, mine.Distinct().Count());
        foreach (var (source, entries) in UiText.ExtensionTables.Where(t => t.Source != "UiTextSettingsHub.cs"))
            Assert.Empty(entries.Select(e => e.Key).Intersect(mine));
    }

    [Theory]
    [InlineData(UiLanguage.Hinglish, "Badal diya", "pehle jaisa karun?")]
    [InlineData(UiLanguage.Hindi, "बदल दिया", "पहले जैसा करूँ?")]
    [InlineData(UiLanguage.English, "Changed", "Undo?")]
    public void The_toast_text_reads_naturally_in_each_language(UiLanguage lang, string start, string end)
    {
        var t = UiText.Format("hub.toast.changed", lang, "X");
        Assert.StartsWith(start, t);
        Assert.EndsWith(end, t);
    }
}

public class SettingsContrastTests
{
    public static IEnumerable<object[]> Pairs() =>
        from light in new[] { false, true }
        from p in SettingsPalette.TextPairs
        select new object[] { light, p.Fg, p.Bg, p.Min };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Text_and_control_colours_keep_their_contrast_in_dark_and_light(bool light, string fg, string bg, double min)
    {
        var src = light ? SettingsPalette.Light : SettingsPalette.Dark;
        var ratio = Tokens.ContrastRatio(src[fg], src[bg]);
        Assert.True(ratio >= min, $"{(light ? "light" : "dark")}: {fg} {src[fg]} on {bg} {src[bg]} = {ratio:0.00} (< {min})");
    }

    [Fact]
    public void Both_palettes_define_every_key_with_a_valid_colour()
    {
        foreach (var src in new[] { SettingsPalette.Dark, SettingsPalette.Light })
            foreach (var k in SettingsPalette.Keys)
            {
                Assert.True(src.ContainsKey(k), k);
                Assert.Matches("^#[0-9A-Fa-f]{6}$", src[k]);
            }
    }

    [Fact]
    public void White_icons_on_every_category_colour_are_readable()
    {
        foreach (var (id, hex) in SettingsPalette.CategoryColors)
            Assert.True(Tokens.ContrastRatio("#FFFFFF", hex) >= 3.0, id + " " + hex);
        Assert.Equal(SettingsCatalog.Categories.Select(c => c.Id).OrderBy(x => x), SettingsPalette.CategoryColors.Keys.OrderBy(x => x));
    }

    [Fact]
    public void The_light_palette_is_the_Vaani_brand_and_the_primary_is_the_brand_blue()
    {
        Assert.Equal("#0B3CF2", SettingsPalette.Light["St.Primary"]);
        Assert.Equal("#3D63FF", SettingsPalette.Dark["St.Primary"]);    // the brand blue lifted for the night background (3:1 against the cards, white text 4.7:1)
        Assert.Equal("#FFFFFF", SettingsPalette.Light["St.Card"]);
        Assert.Equal("#F5F7FC", SettingsPalette.Light["St.Page"]);
        Assert.Equal("#0B1442", SettingsPalette.Dark["St.Rail"]);     // brand navy
    }

    [Fact]
    public void High_contrast_uses_the_Windows_system_colours()
    {
        VAANI.Tests.Shell.StaTestRunner.Run(() =>
        {
            var d = SettingsPalette.Build(light: false, highContrast: true);
            Assert.Equal(System.Windows.SystemColors.WindowTextColor, ((System.Windows.Media.SolidColorBrush)d["St.Ink"]).Color);
            Assert.Equal(System.Windows.SystemColors.WindowColor, ((System.Windows.Media.SolidColorBrush)d["St.Card"]).Color);
            Assert.Equal(System.Windows.SystemColors.HighlightColor, ((System.Windows.Media.SolidColorBrush)d["St.Primary"]).Color);
            var normal = SettingsPalette.Build(light: true);
            Assert.True((bool)normal["St.IsLight"]);
            foreach (var k in SettingsPalette.Keys) Assert.True(((System.Windows.Freezable)normal[k]).IsFrozen, k);
        });
    }
}
