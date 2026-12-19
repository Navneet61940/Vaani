// Number words 0..100 for the reflex lane: English, Hindi (Devanagari) and Hinglish (Roman). Used both ways: to READ a level the person said
// ("volume pachaas kar do", "वॉल्यूम पचास करो", "volume to fifty") and to SAY a time ("do baj kar paanch minute"). Hindi numbers are irregular,
// so they are a full table, not composed.
namespace VAANI.Brain.Reflex;

public static class NumberWords
{
    public static readonly string[] Devanagari =
    {
        "शून्य", "एक", "दो", "तीन", "चार", "पाँच", "छह", "सात", "आठ", "नौ", "दस",
        "ग्यारह", "बारह", "तेरह", "चौदह", "पंद्रह", "सोलह", "सत्रह", "अठारह", "उन्नीस", "बीस",
        "इक्कीस", "बाईस", "तेईस", "चौबीस", "पच्चीस", "छब्बीस", "सत्ताईस", "अट्ठाईस", "उनतीस", "तीस",
        "इकतीस", "बत्तीस", "तैंतीस", "चौंतीस", "पैंतीस", "छत्तीस", "सैंतीस", "अड़तीस", "उनतालीस", "चालीस",
        "इकतालीस", "बयालीस", "तैंतालीस", "चवालीस", "पैंतालीस", "छियालीस", "सैंतालीस", "अड़तालीस", "उनचास", "पचास",
        "इक्यावन", "बावन", "तिरपन", "चौवन", "पचपन", "छप्पन", "सत्तावन", "अट्ठावन", "उनसठ", "साठ",
        "इकसठ", "बासठ", "तिरसठ", "चौंसठ", "पैंसठ", "छियासठ", "सड़सठ", "अड़सठ", "उनहत्तर", "सत्तर",
        "इकहत्तर", "बहत्तर", "तिहत्तर", "चौहत्तर", "पचहत्तर", "छिहत्तर", "सतहत्तर", "अठहत्तर", "उन्यासी", "अस्सी",
        "इक्यासी", "बयासी", "तिरासी", "चौरासी", "पचासी", "छियासी", "सत्तासी", "अट्ठासी", "नवासी", "नब्बे",
        "इक्यानवे", "बानवे", "तिरानवे", "चौरानवे", "पचानवे", "छियानवे", "सत्तानवे", "अट्ठानवे", "निन्यानवे", "सौ",
    };

    public static readonly string[] Roman =
    {
        "shunya", "ek", "do", "teen", "chaar", "paanch", "chhah", "saat", "aath", "nau", "das",
        "gyaarah", "baarah", "terah", "chaudah", "pandrah", "solah", "satrah", "athaarah", "unnees", "bees",
        "ikkees", "baaees", "teyees", "chaubees", "pachchees", "chhabbees", "sattaaees", "atthaaees", "untees", "tees",
        "ikattees", "battees", "taintees", "chauntees", "paintees", "chhattees", "saintees", "adtees", "untaalees", "chaalees",
        "iktaalees", "bayaalees", "taintaalees", "chavaalees", "paintaalees", "chhiyaalees", "saintaalees", "adtaalees", "unchaas", "pachaas",
        "ikyaavan", "baavan", "tirpan", "chauvan", "pachpan", "chhappan", "sattaavan", "atthaavan", "unsath", "saath",
        "iksath", "baasath", "tirsath", "chaunsath", "painsath", "chhiyaasath", "sadsath", "adsath", "unhattar", "sattar",
        "ikhattar", "bahattar", "tihattar", "chauhattar", "pachhattar", "chhihattar", "satattar", "athhattar", "unyaasi", "assi",
        "ikyaasi", "bayaasi", "tiraasi", "chauraasi", "pachaasi", "chhiyaasi", "sattaasi", "atthaasi", "navaasi", "nabbe",
        "ikyaanve", "baanve", "tiraanve", "chauraanve", "pachaanve", "chhiyaanve", "sattaanve", "atthaanve", "ninyaanve", "sau",
    };

    private static readonly string[] EnglishUnits =
    {
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
    };
    private static readonly string[] EnglishTens = { "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety" };

    /// <summary>English words for 0..100 ("twenty-five").</summary>
    public static string English(int n)
    {
        if (n < 0 || n > 100) return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (n == 100) return "one hundred";
        if (n < 20) return EnglishUnits[n];
        return n % 10 == 0 ? EnglishTens[n / 10] : EnglishTens[n / 10] + "-" + EnglishUnits[n % 10];
    }

    // spoken-word -> value (single token). Common Roman spellings that speech-to-text produces are listed too (unambiguous variants only).
    private static readonly Dictionary<string, int> Single = BuildSingle();

    private static Dictionary<string, int> BuildSingle()
    {
        var d = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i <= 100; i++)
        {
            d[ReflexMatcher.NormToken(Devanagari[i])] = i;
            d[Roman[i]] = i;
            if (i < 20) d[EnglishUnits[i]] = i;
        }
        for (var t = 2; t <= 9; t++) d[EnglishTens[t]] = t * 10;
        d["hundred"] = 100;
        // frequent alternative Roman spellings (each maps to ONE number; nothing that is also a common word: "do" stays 2 only inside a level slot)
        foreach (var (w, v) in new (string, int)[]
                 {
                     ("panch", 5), ("paanch", 5), ("chhe", 6), ("che", 6), ("chhah", 6), ("aath", 8), ("dus", 10), ("bis", 20), ("tis", 30),
                     ("pachis", 25), ("pacchis", 25), ("pachees", 25), ("chalis", 40), ("chaalis", 40), ("chalees", 40), ("pachas", 50), ("pachaas", 50),
                     ("saath", 60), ("sathh", 60), ("sattar", 70), ("satter", 70), ("pachattar", 75), ("pachhattar", 75), ("assi", 80), ("nabbe", 90),
                     ("sau", 100),
                 })
            d[w] = v;
        return d;
    }

    /// <summary>Reads a level 0..100 from one or two tokens (already normalised): "50", "fifty", "twenty five", "pachaas", "पचास", "ek sau", "one hundred".
    /// False for anything else (no guessing).</summary>
    public static bool TryParseLevel(IReadOnlyList<string> tokens, out int value)
    {
        value = -1;
        if (tokens.Count == 1)
        {
            var t = tokens[0];
            if (t.Length is > 0 and <= 3 && t.All(char.IsAsciiDigit))
            {
                value = int.Parse(t, System.Globalization.CultureInfo.InvariantCulture);
                return value is >= 0 and <= 100;
            }
            return Single.TryGetValue(t, out value);
        }
        if (tokens.Count == 2)
        {
            var (a, b) = (tokens[0], tokens[1]);
            // "twenty five"
            var tens = Array.IndexOf(EnglishTens, a);
            if (tens >= 2 && Array.IndexOf(EnglishUnits, b) is var u && u is >= 1 and <= 9) { value = tens * 10 + u; return true; }
            // "one hundred" / "ek sau" / "एक सौ"
            if ((a is "one" or "a" or "ek" || a == ReflexMatcher.NormToken("एक")) && (b is "hundred" or "sau" || b == ReflexMatcher.NormToken("सौ"))) { value = 100; return true; }
        }
        return false;
    }
}
