using VAANI.MicLab.Core;
using Xunit;

using System;
using System.Linq;

namespace VAANI.Tests.MicLab.Core;

public class ErrorRateTests
{
    [Fact]
    public void Identical_text_has_zero_wer_and_cer()
    {
        Assert.Equal(0, ErrorRate.Wer("the cat sat", "the cat sat").Rate);
        Assert.Equal(0, ErrorRate.Cer("the cat sat", "the cat sat").Rate);
    }

    [Fact]
    public void Wer_counts_substitution_and_insertion()
    {
        var e = ErrorRate.Wer("the cat sat", "the dog sat on");
        Assert.Equal(1, e.Substitutions); Assert.Equal(0, e.Deletions); Assert.Equal(1, e.Insertions);
        Assert.Equal(3, e.RefCount);
        Assert.Equal(2 / 3.0, e.Rate, 6);
    }

    [Fact]
    public void Wer_counts_deletion()
    {
        var e = ErrorRate.Wer("a b c", "a c");
        Assert.Equal(1, e.Deletions); Assert.Equal(0, e.Substitutions); Assert.Equal(0, e.Insertions);
    }

    [Fact]
    public void Empty_reference_rules()
    {
        Assert.Equal(0, ErrorRate.Wer("", "").Rate);
        Assert.Equal(1, ErrorRate.Wer("", "something").Rate);
        Assert.Equal(1, ErrorRate.Wer("one two", "").Rate); // all deleted
    }

    [Fact]
    public void Cer_ignores_spaces_and_counts_characters()
    {
        Assert.Equal(0, ErrorRate.Cer("ab c", "abc").Rate);
        var e = ErrorRate.Cer("kitten", "sitting");
        Assert.Equal(3, e.Distance); Assert.Equal(6, e.RefCount); Assert.Equal(1, e.Insertions);
    }

    [Fact]
    public void Cer_works_on_devanagari()
    {
        var e = ErrorRate.Cer("कल सुबह", "कल सुबे");
        Assert.Equal(1, e.Distance); Assert.Equal(6, e.RefCount);
    }
}

public class TextNormalizerTests
{
    [Fact]
    public void Lowercases_strips_punctuation_collapses_whitespace()
        => Assert.Equal("hello world its 9 30", TextNormalizer.Normalize("Hello,   World!  It's 9:30."));

    [Fact]
    public void Strips_devanagari_danda_and_double_danda()
    {
        Assert.Equal("मैं घर जा रहा हूँ", TextNormalizer.Normalize("मैं घर जा रहा हूँ।"));
        Assert.Equal("राम आया", TextNormalizer.Normalize("राम आया॥"));
    }

    [Fact]
    public void Devanagari_digits_become_ascii()
        => Assert.Equal("123 baje", TextNormalizer.Normalize("१२३ baje"));

    [Fact]
    public void Spelled_out_numbers_are_off_by_default_and_on_by_option()
    {
        Assert.Equal("9 baje", TextNormalizer.Normalize("9 baje"));
        Assert.Equal("nine baje", TextNormalizer.Normalize("9 baje", new NormalizeOptions(SpellOutNumerals: true)));
        Assert.Equal("one hundred twenty", TextNormalizer.Normalize("120", new NormalizeOptions(SpellOutNumerals: true)));
        Assert.Equal("two thousand twenty six", TextNormalizer.Normalize("2026", new NormalizeOptions(SpellOutNumerals: true)));
    }

    [Fact]
    public void Transliteration_option_is_off_by_default()
    {
        Assert.Equal("कल", TextNormalizer.Normalize("कल"));
        Assert.Equal("kal", TextNormalizer.Normalize("कल", new NormalizeOptions(TransliterateDevanagari: true)));
    }

    [Fact]
    public void Empty_and_null_are_empty() { Assert.Equal("", TextNormalizer.Normalize("")); Assert.Equal("", TextNormalizer.Normalize(null!)); }

    [Fact]
    public void Precomposed_and_decomposed_nukta_compare_equal()
        => Assert.Equal(TextNormalizer.Normalize("ज़"), TextNormalizer.Normalize("ज़"));
}

public class DevanagariTransliteratorTests
{
    [Theory]
    [InlineData("कल सुबह", "kal subah")]
    [InlineData("मैं", "main")]
    [InlineData("हूँ", "hoon")]
    [InlineData("आप कैसे हैं", "aap kaise hain")]
    [InlineData("क्या", "kyaa")]
    [InlineData("ज्ञान", "gyaan")]
    [InlineData("संसार", "sansaar")]
    [InlineData("रिमाइंडर", "rimaaindar")]
    [InlineData("नमः", "namah")]
    [InlineData("कमला", "kamalaa")] // documented limit: no schwa deletion inside words, and the final long vowel stays
    public void Table_is_deterministic(string deva, string roman) => Assert.Equal(roman, DevanagariTransliterator.ToRoman(deva));

    [Fact]
    public void Nukta_forms()
    {
        Assert.Equal("zaroor", DevanagariTransliterator.ToRoman("ज़रूर")); // ज़रूर
        Assert.Equal("faaidaa", DevanagariTransliterator.ToRoman("फ़ाइदा")); // फ़ाइदा
    }

    [Fact]
    public void Latin_digits_and_punctuation_pass_through_and_devanagari_digits_convert()
        => Assert.Equal("kal 9 baje", DevanagariTransliterator.ToRoman("kal ९ baje"));

    [Fact]
    public void ContainsDevanagari_detects_script()
    {
        Assert.True(DevanagariTransliterator.ContainsDevanagari("hello कल"));
        Assert.False(DevanagariTransliterator.ContainsDevanagari("hello kal"));
        Assert.False(DevanagariTransliterator.ContainsDevanagari(""));
    }

    [Fact]
    public void Same_input_same_output() => Assert.Equal(DevanagariTransliterator.ToRoman("मैं घर जा रहा हूँ"), DevanagariTransliterator.ToRoman("मैं घर जा रहा हूँ"));
}

public class AccuracyScorerTests
{
    private static ReferenceSentence R(string text, LabLanguage l, string id = "r1") => new(id, l, text, "test", false);

    [Fact]
    public void Hindi_reference_with_roman_hypothesis_is_compared_in_roman_and_says_so()
    {
        var it = AccuracyScorer.Score(R("मैं घर जा रहा हूँ", LabLanguage.Hindi), "main ghar jaa rahaa hoon", "t1", false, null);
        Assert.Equal(0, it.Wer.Rate);
        Assert.StartsWith("Roman", it.Comparison);
        Assert.Contains("script differs", it.Comparison);
        Assert.Equal("main ghar jaa rahaa hoon", it.NormalizedReference);
    }

    [Fact]
    public void Hindi_reference_with_devanagari_hypothesis_is_compared_in_devanagari()
    {
        var it = AccuracyScorer.Score(R("मैं घर जा रहा हूँ", LabLanguage.Hindi), "मैं घर जा रहा हूँ।", null, false, null);
        Assert.Equal(0, it.Wer.Rate);
        Assert.StartsWith("Devanagari", it.Comparison);
    }

    [Fact]
    public void Hinglish_transliterates_both_sides_even_when_only_one_has_devanagari()
    {
        var it = AccuracyScorer.Score(R("Kal subah 9 baje reminder laga do", LabLanguage.Hinglish), "कल सुबह 9 बजे रिमाइंडर लगा दो", null, false, null);
        Assert.Contains("transliterated", it.Comparison);
        Assert.StartsWith("kal subah 9 baje", it.NormalizedHypothesis);
        Assert.True(it.Wer.Rate > 0); // reminder vs rimaaindar: Hinglish WER is approximate by design
    }

    [Fact]
    public void English_roman_vs_roman_is_compared_as_written()
    {
        var it = AccuracyScorer.Score(R("Open the file", LabLanguage.English), "open the file.", null, true, null);
        Assert.Equal(0, it.Wer.Rate); Assert.True(it.Synthetic);
        Assert.StartsWith("Roman/Latin", it.Comparison);
    }

    [Fact]
    public void Summary_has_per_language_means_overall_and_worst_first()
    {
        var items = new[]
        {
            AccuracyScorer.Score(R("a b c d", LabLanguage.English, "e1"), "a b c d", null, false, null),         // 0
            AccuracyScorer.Score(R("a b c d", LabLanguage.English, "e2"), "a x c d", null, false, null),         // 0.25
            AccuracyScorer.Score(R("one two", LabLanguage.Hinglish, "h1"), "one", null, false, null),            // 0.5
        };
        var s = AccuracyScorer.Summarize(items, worst: 2);
        Assert.Equal(2, s.PerLanguage.Count);
        var en = s.PerLanguage.Single(l => l.Language == LabLanguage.English);
        Assert.Equal(2, en.Count); Assert.Equal(0.125, en.MeanWer, 6);
        Assert.Equal(new[] { "h1", "e2" }, s.Worst.Select(w => w.Reference.Id).ToArray());
        Assert.Equal(2 / 10.0, s.OverallWer, 6); // 2 word errors over 10 reference words
    }

    [Fact]
    public void Summary_of_nothing_is_zero() => Assert.Equal(0, AccuracyScorer.Summarize(Array.Empty<AccuracyItem>()).OverallWer);
}
