// Wave 7 (EXD-19, AJSES-07): the only claim-verification code Vaani has. It used to say "suggests consistent coverage" for ANY two sources, so 12000 vs 900
// m3/s were vouched for as consistent. This comparer is deliberately small and honest about what it is:
//   * two claims are about the SAME statement when their non-numeric content words overlap strongly (the wording frame is the same);
//   * they CONTRADICT when, in that same frame, the numbers they state differ materially (more than 10 %).
// It does not read meaning. A pair it cannot compare is reported as "not compared", never as "consistent". The numbers are read as digits (ASCII,
// Devanagari digits, thousands separators "12,000" and "1,20,000"); spelled-out numbers are not compared.
using System.Globalization;
using System.Text.RegularExpressions;
using VAANI.Core.Models;

namespace VAANI.Research;

/// <summary>One detected disagreement between two sources.</summary>
public sealed record ClaimContradiction(ResearchCitation First, ResearchCitation Second, string FirstValue, string SecondValue);

public static class ClaimComparer
{
    /// <summary>Relative difference above which two numbers in the same statement frame count as different (10 %).</summary>
    public const double RelativeTolerance = 0.10;
    private const int MinSharedWords = 4;
    private const double MinOverlap = 0.7;

    private static readonly Regex Number = new(@"(?<![\p{L}\p{Nd}])[0-9०-९]+(?:[.,][0-9०-९]+)*(?![\p{L}\p{Nd}])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Word = new(@"[\p{L}\p{M}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Every pair of citations whose claims share a frame but state different numbers.</summary>
    public static IReadOnlyList<ClaimContradiction> FindContradictions(IReadOnlyList<ResearchCitation> citations)
    {
        var result = new List<ClaimContradiction>();
        var parsed = citations.Select(c => (c, Words: ContentWords(c.ClaimSummary), Nums: Numbers(c.ClaimSummary))).ToList();
        for (var i = 0; i < parsed.Count; i++)
            for (var j = i + 1; j < parsed.Count; j++)
            {
                var a = parsed[i]; var b = parsed[j];
                if (a.Nums.Count == 0 || b.Nums.Count == 0) continue;
                if (!SameFrame(a.Words, b.Words)) continue;
                if (Differs(a.Nums, b.Nums, out var va, out var vb)) result.Add(new ClaimContradiction(a.c, b.c, va, vb));
            }
        return result;
    }

    /// <summary>The disagreement as a plain sentence in the person's language.</summary>
    public static string Describe(ClaimContradiction c, LanguageCode language) => language switch
    {
        LanguageCode.Hindi => $"\"{c.First.Title}\" ({c.First.Url}) और \"{c.Second.Title}\" ({c.Second.Url}) एक ही बात पर अलग संख्या बताते हैं: {c.FirstValue} बनाम {c.SecondValue}। कौन सही है, यह इन स्रोतों से तय नहीं होता।",
        LanguageCode.Hinglish => $"\"{c.First.Title}\" ({c.First.Url}) aur \"{c.Second.Title}\" ({c.Second.Url}) ek hi baat par alag number batate hain: {c.FirstValue} banam {c.SecondValue}. Kaun sahi hai, yeh in sources se tay nahi hota.",
        _ => $"Contradiction: \"{c.First.Title}\" ({c.First.Url}) and \"{c.Second.Title}\" ({c.Second.Url}) give different numbers for the same statement: {c.FirstValue} vs {c.SecondValue}. These sources alone cannot say which is right.",
    };

    private static bool SameFrame(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return false;
        var shared = a.Count(b.Contains);
        return shared >= MinSharedWords && shared / (double)Math.Min(a.Count, b.Count) >= MinOverlap;
    }

    private static bool Differs(IReadOnlyList<double> a, IReadOnlyList<double> b, out string va, out string vb)
    {
        va = vb = "";
        // numbers are compared in order of appearance; when the counts differ only the first of each is compared (the leading figure is the claim's subject)
        var n = a.Count == b.Count ? a.Count : 1;
        for (var k = 0; k < n; k++)
        {
            var x = a[k]; var y = b[k];
            var scale = Math.Max(Math.Abs(x), Math.Abs(y));
            if (scale == 0) continue;
            if (Math.Abs(x - y) / scale > RelativeTolerance)
            {
                va = Format(x); vb = Format(y);
                return true;
            }
        }
        return false;
    }

    private static string Format(double d) => d.ToString("0.####", CultureInfo.InvariantCulture);

    private static HashSet<string> ContentWords(string text)
    {
        var s = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Word.Matches(Number.Replace(text ?? "", " ")))
            if (m.Value.Length >= 3) s.Add(m.Value.ToLowerInvariant());
        return s;
    }

    private static List<double> Numbers(string text)
    {
        var list = new List<double>();
        foreach (Match m in Number.Matches(text ?? ""))
        {
            var ascii = new string(m.Value.Select(c => c is >= '०' and <= '९' ? (char)('0' + (c - '०')) : c).ToArray());
            // "12,000" and "1,20,000": a comma that is not followed by exactly the rest of a number is a separator; a lone ",5" is not expected here
            var digits = ascii.Replace(",", "");
            if (double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) list.Add(d);
        }
        return list;
    }
}
