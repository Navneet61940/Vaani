using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using VAANI.Shell.Theme;
using Xunit;

namespace VAANI.Tests.Ux;

/// <summary>Every UI string exists in English, Hindi (Devanagari) and Hinglish; keys are unique across the per-owner partial tables.</summary>
public class LocalizationPresenceTests
{
    private static readonly Regex Devanagari = new(@"[ऀ-ॿ]", RegexOptions.Compiled);

    /// <summary>Strings that may stay Latin in Hindi: brand names, keys that are a unit/number, a proper noun. Keep this list short.</summary>
    private static readonly HashSet<string> LatinHindiAllowed = new()
    {
        "app.name", "brand.vaani",
    };

    private static IEnumerable<string> AllKeys() => UiText.Keys.OrderBy(k => k, System.StringComparer.Ordinal);

    [Fact]
    public void Extension_tables_have_no_duplicate_keys_within_or_across_files()
    {
        var seen = new Dictionary<string, string>();
        var dups = new List<string>();
        foreach (var (source, entries) in UiText.ExtensionTables)
            foreach (var e in entries)
                if (!seen.TryAdd(e.Key, source)) dups.Add($"{e.Key} ({seen[e.Key]} and {source})");
        Assert.True(dups.Count == 0, "duplicate keys across UiText partial tables: " + string.Join("; ", dups));
    }

    [Fact]
    public void Extension_table_entries_are_complete_in_all_three_languages()
    {
        var bad = new List<string>();
        foreach (var (source, entries) in UiText.ExtensionTables)
            foreach (var (key, en, hi, hing) in entries)
            {
                if (string.IsNullOrWhiteSpace(key)) bad.Add(source + ": empty key");
                if (string.IsNullOrWhiteSpace(en)) bad.Add($"{source}:{key} no English");
                if (string.IsNullOrWhiteSpace(hing)) bad.Add($"{source}:{key} no Hinglish");
                if (string.IsNullOrWhiteSpace(hi)) bad.Add($"{source}:{key} no Hindi");
            }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    [Fact]
    public void Every_extension_Hindi_text_is_Devanagari_unless_allow_listed()
    {
        var bad = UiText.ExtensionTables.SelectMany(t => t.Entries.Select(e => (t.Source, e)))
            .Where(x => !LatinHindiAllowed.Contains(x.e.Key) && !Devanagari.IsMatch(x.e.Hi))
            .Select(x => $"{x.Source}:{x.e.Key}='{x.e.Hi}'").ToList();
        Assert.True(bad.Count == 0, "Hindi text without Devanagari: " + string.Join("; ", bad));
    }

    [Fact]
    public void Every_key_in_the_whole_UiText_has_English_Hindi_and_Hinglish_text_or_is_listed_as_known_gap()
    {
        // The pre-redesign table (UiText.cs) is checked too. Keys whose Hindi/Hinglish legitimately equals the English
        // (brand words) must be in LatinHindiAllowed; anything else missing is a failure the owning agent must fix.
        var missing = new List<string>();
        foreach (var key in AllKeys())
        {
            var en = UiText.Get(key, UiLanguage.English);
            var hi = UiText.Get(key, UiLanguage.Hindi);
            var hing = UiText.HinglishText(key);
            if (string.IsNullOrWhiteSpace(en)) missing.Add(key + " [en]");
            if (string.IsNullOrWhiteSpace(hi) || (hi == en && !LatinHindiAllowed.Contains(key) && Devanagari.IsMatch(en) == false && LooksTranslatable(en)))
                missing.Add(key + " [hi]");
            if (string.IsNullOrWhiteSpace(hing)) missing.Add(key + " [hinglish]");
            if (!string.IsNullOrWhiteSpace(hi) && hi != en && !Devanagari.IsMatch(hi) && !LatinHindiAllowed.Contains(key)) missing.Add(key + " [hi not Devanagari]");
        }
        Assert.True(missing.Count == 0, $"{missing.Count} localisation gaps: " + string.Join("; ", missing.Take(60)));
    }

    private static bool LooksTranslatable(string en) => en.Any(char.IsLetter) && en.Length > 3;

    [Fact]
    public void Lookup_merges_the_extension_tables_lazily_and_a_missing_key_shows_in_brackets()
    {
        foreach (var (_, entries) in UiText.ExtensionTables)
            foreach (var e in entries)
            {
                Assert.True(UiText.Has(e.Key));
                Assert.Equal(e.En, UiText.Get(e.Key, UiLanguage.English));
                Assert.Equal(e.Hi, UiText.Get(e.Key, UiLanguage.Hindi));
                Assert.Equal(e.Hinglish, UiText.Get(e.Key, UiLanguage.Hinglish));
            }
        Assert.Equal("[no.such.key.ux]", UiText.Get("no.such.key.ux"));
    }
}
