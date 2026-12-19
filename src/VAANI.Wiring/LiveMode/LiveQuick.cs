// Owner 2026-12-18 ("if Vaani is delayed in Live everyone rejects us"): measured 8-13 s for EVERY step because each one is a ~3,000-token model call. A plain, complete order
// ("open notepad", "type hello world", "click five", "scroll down", "calculate 2 plus 3") needs no model to decide: it is turned into the same LiveStep the model would have
// returned and goes through the SAME risk check, step budget, takeover check and verification. Anything it does not fully understand returns null and goes to the model.
using System.Text.RegularExpressions;
using VAANI.Brain.Screen;

namespace VAANI.Wiring.LiveMode;

public static class LiveQuick
{
    public sealed record Plan(IReadOnlyList<LiveStep> Steps, bool More = false);   // More = the order is not finished after these steps: it is planned again once the screen has changed

    private static readonly string[] DigitWords = { "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine" };
    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Lead = new(@"^\s*(?:(?:hey|hello|ok|okay|please|vaani|वाणी|zara|jara|ab)[\s,]+)+", O);
    private static readonly Regex Open1 = new(@"^(?:open|launch|start|run)\s+(?:the\s+|my\s+)?(?<a>[\p{L}0-9][\p{L}0-9 ._+-]{1,30}?)(?:\s+app|\s+please)?$", O);
    private static readonly Regex Open2 = new(@"^(?<a>[\p{L}0-9][\p{L}0-9 ._+-]{1,30}?)\s+(?:kholo|khol\s*do|khol\s*dijiye|chalu\s*karo|shuru\s*karo|open\s*karo|चालू\s*करो|खोलो|खोल\s*दो)$", O);
    private static readonly Regex Open3 = new(@"^(?<a>[\p{L}\p{M}0-9 ]{2,30}?)\s+(?:खोलो|खोल\s*दो|खोलिए|चालू\s*करो)$", O);
    private static readonly Regex Type1 = new(@"^(?:type|write|enter)\s+(?<t>.+)$", O);
    private static readonly Regex Type2 = new(@"^(?:likho|likh\s*do|type\s*karo|लिखो|लिख\s*दो)\s+(?<t>.+)$", O);
    private static readonly Regex Type3 = new(@"^(?<t>.+?)\s+(?:likho|likh\s*do|type\s*karo|लिखो|लिख\s*दो)$", O);
    private static readonly Regex Click1 = new(@"^(?:click|press|tap|push|hit|select)\s+(?:on\s+)?(?:the\s+)?(?:number\s+|button\s+|key\s+)?(?<n>.+?)(?:\s+button|\s+key)?$", O);
    private static readonly Regex Click2 = new(@"^(?<n>.+?)\s+(?:dabao|dabana|daba\s*do|click\s*karo|press\s*karo|दबाओ|दबा\s*दो)$", O);
    private static readonly Regex Scroll = new(@"^(?:scroll\s+(?<d>up|down)|(?<d2>neeche|niche|upar|ऊपर|नीचे)\s+scroll(?:\s+karo)?|scroll\s+(?<d3>neeche|niche|upar)(?:\s+karo)?)$", O);
    private static readonly Regex Calc = new(@"^(?:calculate|compute|what\s+is|what's|whats|solve|hisab\s+lagao|kitna\s+hota\s+hai|कैलकुलेट\s+करो)?\s*(?<e>-?\d+(?:\.\d+)?(?:\s*(?:plus|minus|times|into|multiplied\s+by|divided\s+by|over|\+|-|\*|x|×|/|÷)\s*\d+(?:\.\d+)?)+)\s*\??$", O);
    // creative or open requests are the model's job, not a literal text to type / app name to open
    private static readonly Regex NotLiteral = new(@"\b(letter|email|mail|essay|report|story|poem|code|program|script|paragraph|summary|article|message to|reply to|file|folder|window|tab|link|website|page|pdf|document|chapter|setting|settings|everything|all|something)\b", O);

    // a "text" that is really more orders / a verb only ("notepad kholo aur hello" , "karo") is not typed word for word: the model decides
    private static readonly Regex Orders = new(@"(?:^|\s)(?:and|aur|then|phir|fir|baad|kholo|khol|open|click|dabao|press|scroll|karo|kar|kardo|do|dijiye|please|likho|type|write)(?:\s|$)|(?:खोलो|और|फिर|करो|कर|दो|लिखो)", O);

    public static Plan? TryPlan(string? text, ScreenContext? ctx)
    {
        var t = Clean(text); if (t.Length == 0 || t.Split(' ').Length > 16) return null;
        // two sentences ("YouTube. Open YouTube", an echo or a repeat): only the last one is the order; if it is not a plain order alone the model decides
        if (Regex.IsMatch(t, @"[.!?।]\s+\S")) { var last = Regex.Split(t, @"(?<=[.!?।])\s+").Last(); return last.Length > 0 && last != t && !Regex.IsMatch(last, @"[.!?।]\s+\S") ? TryPlan(last, ctx) : null; }
        var m = Scroll.Match(t);
        if (m.Success)
        {
            var d = (m.Groups["d"].Success ? m.Groups["d"].Value : m.Groups["d2"].Success ? m.Groups["d2"].Value : m.Groups["d3"].Value).ToLowerInvariant();
            return One(new LiveStep("scroll", Direction: d is "up" or "upar" or "ऊपर" ? "up" : "down"));
        }
        if (CalcPlan(t, ctx) is { } calc) return calc;
        foreach (var rx in new[] { Type1, Type2, Type3 })
            if (rx.Match(t) is { Success: true } tm)
            {
                var literal = tm.Groups["t"].Value.Trim().Trim('"', '\'', '“', '”');
                if (literal.Length == 0 || literal.Split(' ').Length > 12 || NotLiteral.IsMatch(literal) || Orders.IsMatch(literal) || Regex.IsMatch(literal, @"^(?:a|an|the|some)\s", O)) return null;
                return One(new LiveStep("type", Text: literal));
            }
        foreach (var rx in new[] { Click1, Click2 })
            if (rx.Match(t) is { Success: true } cm && ItemNamed(ctx, cm.Groups["n"].Value) is { } item)
                return One(new LiveStep("click_named", Name: item));
        foreach (var rx in new[] { Open1, Open2, Open3 })
            if (rx.Match(t) is { Success: true } om)
            {
                var app = om.Groups["a"].Value.Trim();
                if (app.Length < 2 || app.Split(' ').Length > 3 || NotLiteral.IsMatch(app) || Regex.IsMatch(app, @"^(?:a|an|the|something|my)\b", O)) return null;
                return One(new LiveStep("open_app", App: app));
            }
        return null;
    }

    private static Plan One(LiveStep s) => new(new[] { s });

    private static string Clean(string? text)
    {
        var t = (text ?? "").Trim().TrimEnd('.', '!', '?', '।', ',').Trim();
        t = Lead.Replace(t, "");
        // "Go to the browser. Open YouTube." -> "Open YouTube."; "go to youtube" -> "open youtube" (only for a known website)
        t = Regex.Replace(t, @"^(?:go\s+to|switch\s+to|open)\s+(?:the\s+|my\s+)?(?:browser|chrome|google\s+chrome|edge)\s*[.,]\s*(?=\S)", "", O);
        if (Regex.Match(t, @"^(?:go\s+to|visit|browse\s+to)\s+(?<s>.+)$", O) is { Success: true } gm && LiveSites.TryUrl(gm.Groups["s"].Value, out _)) t = "open " + gm.Groups["s"].Value;
        t = Regex.Replace(t, @"\s+(?:please|na|yaar|zara)$", "", O);
        t = Regex.Replace(t, @"\s+(?:on|in|using|with)\s+(?:the\s+)?calculator(?:\s+app)?$", "", O);   // "calculate 3 plus 4 on the calculator": the calculator is where it is done, not part of the sum
        return t.Trim();
    }

    private static string Key(string s)
    {
        var k = new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        for (var d = 0; d < 10; d++) if (k == DigitWords[d].ToLowerInvariant()) return d.ToString();
        return k switch { "plus" or "add" => "plus", "minus" or "subtract" => "minus", "times" or "multiply" or "multiplyby" or "into" => "multiplyby", "divide" or "divideby" => "divideby", "equal" or "equals" => "equals", "point" or "dot" or "decimal" => "decimalseparator", _ => k };
    }

    /// <summary>The visible control's own name for what was said, only when exactly one control matches (never a guess).</summary>
    private static string? ItemNamed(ScreenContext? ctx, string said)
    {
        if (ctx is not { Ok: true } || string.IsNullOrWhiteSpace(said)) return null;
        var want = Key(said); if (want.Length == 0) return null;
        var hits = ctx.Items.Where(i => i.IsUia && !string.IsNullOrWhiteSpace(i.Text) && Key(i.Text) == want).Select(i => i.Text).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    private static Plan? CalcPlan(string t, ScreenContext? ctx)
    {
        var m = Calc.Match(t); if (!m.Success) return null;
        var title = ctx?.Window.Title ?? "";
        // the sum is clear but the calculator is not in front: open it (the loop plans the clicks as soon as it is the window in front, still without the model)
        if (!(title.Contains("Calculator", StringComparison.OrdinalIgnoreCase) || title.Contains("कैलकुलेटर"))) return new Plan(new[] { new LiveStep("open_app", App: "Calculator") }, More: true);
        if (ItemNamed(ctx, "equals") is not { } equals) return null;
        var steps = new List<LiveStep>();
        if (ItemNamed(ctx, "clear") is { } clear) steps.Add(new LiveStep("click_named", Name: clear));   // measured 2026-12-19: digits left from an earlier sum ended up in front of the new one
        var firstSumStep = steps.Count;
        foreach (Match tok in Regex.Matches(m.Groups["e"].Value, @"\d+(?:\.\d+)?|multiplied\s+by|divided\s+by|plus|minus|times|into|over|[+\-*/x×÷]", O))
        {
            var v = tok.Value.ToLowerInvariant();
            if (char.IsDigit(v[0]) || (v[0] == '-' && v.Length > 1))
            {
                foreach (var ch in v)
                {
                    string? name = ch == '-' ? ItemNamed(ctx, "minus") : ch == '.' ? ItemNamed(ctx, "decimalseparator") : ItemNamed(ctx, ch.ToString());
                    if (name is null) return null;
                    steps.Add(new LiveStep("click_named", Name: name));
                }
            }
            else
            {
                var op = v switch { "plus" or "+" => "plus", "minus" or "-" => "minus", "times" or "into" or "*" or "x" or "×" or "multiplied by" => "multiplyby", _ => "divideby" };
                if (ItemNamed(ctx, op) is not { } oname) return null;
                steps.Add(new LiveStep("click_named", Name: oname));
            }
        }
        if (steps.Count == firstSumStep || steps.Count > 40) return null;
        steps.Add(new LiveStep("click_named", Name: equals));
        return new Plan(steps);
    }
}