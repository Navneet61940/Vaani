using VAANI.Storage.Text;
using Xunit;

namespace VAANI.Tests.Wave2Search;

/// <summary>WAVE2 A3.6: unit tests of the deterministic cross-script normaliser (no DB, no model, no network).</summary>
public sealed class PhoneticKeyTests
{
    [Theory]
    [InlineData("घर", "ghar")]
    [InlineData("नौकरी", "naukrI")]
    [InlineData("हिंदी", "hindI")]
    [InlineData("हिन्दी", "hindI")]
    [InlineData("ज़िंदगी", "jindagI")]
    [InlineData("जिंदगी", "jindagI")]
    [InlineData("कमरा", "kamrA")]
    [InlineData("समझना", "samajhnA")]
    [InlineData("भारत", "bhArat")]
    [InlineData("नमस्ते", "namaste")]
    [InlineData("सरकार", "sarkAr")]
    [InlineData("मित्र", "mitra")]
    [InlineData("न", "na")]
    [InlineData("लड़का", "ladkA")]
    [InlineData("नमः", "namah")]
    [InlineData("दुःख", "dukh")]
    [InlineData("हँसना", "hansnA")]
    [InlineData("संबंध", "sanbandh")]
    [InlineData("सम्बन्ध", "sanbandh")]
    [InlineData("अच्छा", "achchhA")]
    [InlineData("क़िला", "kilA")]
    [InlineData("२०२६", "2026")]
    public void Devanagari_transliterates_to_marked_roman_with_schwa_deletion(string dev, string expected)
        => Assert.Equal(expected, DevanagariTransliterator.ToMarkedRoman(dev));

    [Theory]
    // the brief's required meetings
    [InlineData("नौकरी", "naukri")]
    [InlineData("घर", "ghar")]
    [InlineData("हिंदी", "hindi")]
    [InlineData("हिन्दी", "hindi")]
    [InlineData("हिंदी", "हिन्दी")]
    [InlineData("ज़िंदगी", "zindagi")]
    [InlineData("ज़िंदगी", "jindagi")]
    [InlineData("जिंदगी", "zindagi")]
    [InlineData("ज़िंदगी", "जिंदगी")]
    // more cross-script / spelling meetings
    [InlineData("अच्छा", "accha")]
    [InlineData("अच्छा", "achha")]
    [InlineData("अच्छा", "acha")]
    [InlineData("पानी", "paani")]
    [InlineData("पानी", "pani")]
    [InlineData("दूध", "doodh")]
    [InlineData("फ़िल्म", "film")]
    [InlineData("फिर", "phir")]
    [InlineData("फिर", "fir")]
    [InlineData("लड़का", "ladka")]
    [InlineData("पड़ा", "पडा")]
    [InlineData("दवाई", "dawai")]
    [InlineData("संबंध", "sambandh")]
    [InlineData("सम्बन्ध", "संबंध")]
    [InlineData("क़िला", "qila")]
    [InlineData("क़िला", "kila")]
    [InlineData("समझना", "samajhna")]
    public void Spelling_and_script_variants_meet(string a, string b)
    {
        Assert.True(PhoneticKey.AreVariants(a, b), $"{a} should meet {b}");
        Assert.True(PhoneticKey.AreVariants(b, a), $"{b} should meet {a} (symmetric)");
    }

    [Theory]
    // brief's near pairs: different words must NOT meet
    [InlineData("ghar", "gaur")]
    [InlineData("घर", "gaur")]
    [InlineData("dal", "dil")]
    [InlineData("दाल", "dil")]
    [InlineData("naukri", "nakri")]
    [InlineData("नौकरी", "nakri")]
    [InlineData("kal", "khal")]
    [InlineData("कल", "khal")]
    // vowel length is kept inside one script (Roman spelling is ambiguous only across scripts)
    [InlineData("kal", "kaal")]
    [InlineData("कल", "काल")]
    [InlineData("दिन", "दीन")]
    [InlineData("pakka", "paka")]
    [InlineData("पक्का", "पका")]
    // English minimal pairs stay apart (no Hindi respelling inside Latin text)
    [InlineData("seen", "sin")]
    [InlineData("feet", "fit")]
    [InlineData("pool", "pull")]
    [InlineData("wet", "vet")]
    [InlineData("west", "vest")]
    [InlineData("dinner", "diner")]
    [InlineData("hoping", "hopping")]
    [InlineData("filing", "filling")]
    [InlineData("bat", "baat")]
    [InlineData("this", "thi")]
    [InlineData("vishwas", "vishwa")]
    [InlineData("person", "pers")]
    [InlineData("garden", "gard")]
    // Hindi stemming must not merge different nouns
    [InlineData("कमरा", "कमर")]
    [InlineData("में", "म")]
    // aspiration, retroflex/dental etc.
    [InlineData("घर", "gar")]
    [InlineData("ठंडा", "danda")]
    [InlineData("chai", "chay")]
    public void Near_but_different_words_do_not_meet(string a, string b)
    {
        Assert.False(PhoneticKey.AreVariants(a, b), $"{a} must NOT meet {b}");
        Assert.False(PhoneticKey.AreVariants(b, a), $"{b} must NOT meet {a}");
    }

    [Theory]
    // documented, accepted: Roman spelling cannot tell vowel length / gemination, so across scripts both meet
    [InlineData("kal", "काल")]
    [InlineData("kal", "कल")]
    [InlineData("pakka", "पका")]
    public void Cross_script_ambiguity_is_accepted_by_design(string roman, string dev)
        => Assert.True(PhoneticKey.AreVariants(roman, dev));

    [Fact]
    public void Identical_tokens_are_exact_not_variants()
    {
        Assert.False(PhoneticKey.AreVariants("ghar", "ghar"));
        Assert.False(PhoneticKey.AreVariants("Ghar", "ghar"));
        Assert.False(PhoneticKey.AreVariants("घर", "घर"));
    }

    [Theory]
    [InlineData("files", "file")]
    [InlineData("studies", "studi")]
    [InlineData("study", "studi")]
    [InlineData("studied", "studi")]
    [InlineData("boxes", "box")]
    [InlineData("matches", "match")]
    [InlineData("classes", "class")]
    [InlineData("running", "run")]
    [InlineData("hoping", "hope")]
    [InlineData("hopping", "hop")]
    [InlineData("filing", "file")]
    [InlineData("filling", "fill")]
    [InlineData("making", "make")]
    [InlineData("indexed", "index")]
    [InlineData("related", "relate")]
    [InlineData("agreed", "agree")]
    [InlineData("speed", "speed")]
    [InlineData("need", "need")]
    [InlineData("used", "used")]
    [InlineData("doing", "doing")]
    [InlineData("thing", "thing")]
    [InlineData("bring", "bring")]
    [InlineData("this", "this")]
    [InlineData("class", "class")]
    [InlineData("vishwas", "vishwas")]
    [InlineData("person", "person")]
    [InlineData("day", "day")]
    [InlineData("naukriyon", "naukri")]
    [InlineData("kahaniyan", "kahani")]
    [InlineData("ladkiyaan", "ladki")]
    [InlineData("doodhwala", "doodhwala")]
    [InlineData("bus", "bus")]
    [InlineData("v2", "v2")]
    public void Latin_stemmer_is_conservative(string word, string expected)
        => Assert.Equal(expected, LightStemmer.StemLatin(word));

    [Theory]
    [InlineData("नौकरियों", "नौकरी")]
    [InlineData("लड़कियाँ", "लड़की")]
    [InlineData("लड़कियां", "लड़की")]
    [InlineData("घरों", "घर")]
    [InlineData("बातें", "बात")]
    [InlineData("किताबें", "किताब")]
    [InlineData("माताओं", "माता")]
    [InlineData("में", "में")]
    [InlineData("हैं", "हैं")]
    [InlineData("कमरा", "कमरा")]
    [InlineData("घर", "घर")]
    public void Devanagari_stemmer_is_conservative(string word, string expected)
        => Assert.Equal(expected, LightStemmer.StemDevanagari(word));

    [Theory]
    [InlineData("files", "file")]
    [InlineData("running", "run")]
    [InlineData("naukriyon", "naukri")]
    [InlineData("नौकरियों", "नौकरी")]
    [InlineData("नौकरियों", "naukri")]
    [InlineData("naukriyon", "नौकरी")]
    [InlineData("घरों", "घर")]
    [InlineData("घरों", "ghar")]
    [InlineData("घरों", "gharon")]
    [InlineData("बातें", "baat")]
    public void Stems_meet_in_all_three_languages(string a, string b)
        => Assert.True(PhoneticKey.AreVariants(a, b), $"{a} should meet {b}");

    [Theory]
    [InlineData("2026")]
    [InlineData("१२३")]
    [InlineData("abcघर")]
    public void Digits_and_mixed_script_tokens_have_no_variants(string token)
    {
        var k = PhoneticKey.Compute(token);
        Assert.Equal(TokenScript.Other, k.Script);
        Assert.Empty(k.SameScriptKeys);
        Assert.Empty(k.CrossScriptKeys);
    }

    [Fact]
    public void Keys_are_deterministic_across_calls()
    {
        foreach (var w in new[] { "नौकरी", "naukri", "ज़िंदगी", "running", "घरों" })
        {
            var a = PhoneticKey.Compute(w);
            var b = PhoneticKey.Compute(w);
            Assert.Equal(a.Script, b.Script);
            Assert.Equal(a.SameScriptKeys, b.SameScriptKeys);
            Assert.Equal(a.CrossScriptKeys, b.CrossScriptKeys);
            Assert.Equal(a.CrossScriptKeys, PhoneticKey.For(w).CrossScriptKeys);
        }
    }
}
