// QA 2026-12-17 TC-TXT-03: "247 * 38 step by step" went to the small model, which skipped the steps. A worked calculation is exact arithmetic,
// not a guess, so it is computed here (no model call) and ONLY when the person asked for the steps. A plain "247 * 38" is not taken (the
// planner / built-in math answers that). One binary operation on whole numbers (+ - x /), whole utterance only; anything else is NoMatch.
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using VAANI.Core.Models;

namespace VAANI.Brain.Reflex;

public sealed partial class ArithmeticReflex
{
    private const string StepCue = @"(?:step\s*by\s*step|with\s+steps?|show\s+(?:the\s+)?steps?|steps?\s+(?:mein|me|ke\s+saath|batao|dikhao)|samjhao|samjha\s*do|samjhaiye|kaise\s+(?:karte|hota|karenge)|विस्तार\s+से|स्टेप\s*बाय\s*स्टेप|समझाओ)";
    private const string Lead = @"(?:what\s+is|what\s+s|whats|calculate|calc|solve|compute|find|tell\s+me|please|pls|kya\s+hai|batao|bataiye|hisaab\s+karo|nikalo)";
    private const string Num = @"(\d{1,12})";
    private const string Op = @"\s*(\+|-|−|x|X|\*|×|/|÷|plus|minus|times|into|multiplied\s+by|divided\s+by|gunaa|guna)\s*";

    [GeneratedRegex(@"^\s*(?:" + StepCue + @"\s*[:,\-]?\s*)?(?:" + Lead + @"\s+)*" + Num + Op + Num + @"\s*(?:\?|\.|=)?\s*(?:" + StepCue + @")?\s*(?:\?|\.)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Shape();

    [GeneratedRegex(StepCue, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HasCue();

    public ReflexResult TryAnswer(string? text, LanguageCode languageHint = LanguageCode.Auto)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 120 || !HasCue().IsMatch(text)) return ReflexResult.NoMatch;
        var m = Shape().Match(text.Trim());
        if (!m.Success) return ReflexResult.NoMatch;
        if (!BigInteger.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var a)
            || !BigInteger.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var b)) return ReflexResult.NoMatch;
        var op = Normalise(m.Groups[2].Value);
        if (op == '\0') return ReflexResult.NoMatch;
        var lang = languageHint == LanguageCode.Auto ? LanguageCode.English : languageHint;
        var hing = lang != LanguageCode.English;
        var reply = Work(a, b, op, hing);
        return new ReflexResult(true, reply, lang, ReflexKind.Arithmetic) { Handler = "arithmetic_steps" };
    }

    private static char Normalise(string o) => o.ToLowerInvariant().Replace(" ", "") switch
    {
        "+" or "plus" => '+',
        "-" or "−" or "minus" => '-',
        "x" or "*" or "×" or "times" or "into" or "multipliedby" or "gunaa" or "guna" => '*',
        "/" or "÷" or "dividedby" => '/',
        _ => '\0',
    };

    private static string F(BigInteger v) => v.ToString("N0", CultureInfo.InvariantCulture).Replace(",", " ");

    private static string Work(BigInteger a, BigInteger b, char op, bool hing)
    {
        var sb = new StringBuilder();
        switch (op)
        {
            case '*':
            {
                sb.AppendLine($"{a} × {b}:");
                var digits = b.ToString().Select(c => c - '0').ToArray();
                var parts = new List<BigInteger>();
                int n = digits.Length, step = 1;
                for (int i = 0; i < n; i++)
                {
                    if (digits[i] == 0) continue;
                    var place = BigInteger.Pow(10, n - 1 - i);
                    var piece = digits[i] * place;
                    var prod = a * piece;
                    sb.AppendLine($"Step {step++}: {a} × {piece} = {prod}");
                    parts.Add(prod);
                }
                if (parts.Count == 0) { sb.AppendLine($"Step 1: {a} × 0 = 0"); parts.Add(0); }
                if (parts.Count > 1) sb.AppendLine($"Step {step}: {string.Join(" + ", parts)} = {a * b}");
                sb.Append($"{(hing ? "Jawab" : "Answer")}: {a} × {b} = {a * b}");
                break;
            }
            case '+':
            {
                sb.AppendLine($"{a} + {b}:");
                var digits = b.ToString().Select(c => c - '0').ToArray();
                var run = a; int n = digits.Length, step = 1;
                for (int i = 0; i < n; i++)
                {
                    if (digits[i] == 0) continue;
                    var piece = digits[i] * BigInteger.Pow(10, n - 1 - i);
                    sb.AppendLine($"Step {step++}: {run} + {piece} = {run + piece}");
                    run += piece;
                }
                sb.Append($"{(hing ? "Jawab" : "Answer")}: {a} + {b} = {a + b}");
                break;
            }
            case '-':
            {
                sb.AppendLine($"{a} − {b}:");
                var digits = b.ToString().Select(c => c - '0').ToArray();
                var run = a; int n = digits.Length, step = 1;
                for (int i = 0; i < n; i++)
                {
                    if (digits[i] == 0) continue;
                    var piece = digits[i] * BigInteger.Pow(10, n - 1 - i);
                    sb.AppendLine($"Step {step++}: {run} − {piece} = {run - piece}");
                    run -= piece;
                }
                sb.Append($"{(hing ? "Jawab" : "Answer")}: {a} − {b} = {a - b}");
                break;
            }
            default:
            {
                if (b.IsZero) return hing ? "Zero se divide nahi ho sakta: yeh define nahi hai." : "You cannot divide by zero: it is undefined.";
                var q = BigInteger.DivRem(a, b, out var r);
                sb.AppendLine($"{a} ÷ {b}:");
                sb.AppendLine($"Step 1: how many times does {b} fit into {a}? {q} times, because {b} × {q} = {b * q}");
                sb.AppendLine($"Step 2: {a} − {b * q} = {r}" + (r.IsZero ? " (nothing left over)" : " (left over)"));
                sb.Append($"{(hing ? "Jawab" : "Answer")}: {a} ÷ {b} = {q}" + (r.IsZero ? "" : $" remainder {r}"));
                break;
            }
        }
        return sb.ToString();
    }
}

