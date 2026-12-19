// WT 2026-12-14: what a form control IS, from its kind and its label / hint (page data). The SAFETY classes come first and win over everything:
// a password / one-time code / CAPTCHA / payment control STOPS the task (the person does it himself); a marketing / newsletter box is never ticked
// unless the person asked; a terms / consent / privacy box is ticked only after the person's yes. Only then is a label mapped to one of the
// person's facts. A label that fits nothing is Unknown: a required one becomes ONE concrete question, an optional one stays empty. Nothing is invented.
using System.Text.RegularExpressions;

namespace VAANI.Brain.WebTasks;

public enum FieldRole { Fact, Consent, Marketing, Password, Otp, Captcha, Payment, Search, Unknown, Action, Ignore }

/// <summary>The class of a control. <see cref="FactKey"/> is set for <see cref="FieldRole.Fact"/> (one of <see cref="WebFacts.Keys"/>).</summary>
public sealed record FieldClass(FieldRole Role, string? FactKey = null)
{
    public bool IsBlocker => Role is FieldRole.Password or FieldRole.Otp or FieldRole.Captcha or FieldRole.Payment;
}

public static partial class WebFieldClassifier
{
    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // ---- safety classes (checked first) ----
    [GeneratedRegex(@"\bpass\s*-?\s*words?\b|\bpasscode\b|\bpass\s*phrase\b|\bpin\b(?!\s*code)|पासवर्ड", O)] private static partial Regex PasswordWords();
    [GeneratedRegex(@"\botp\b|one[\s-]*time\s*(pass(word|code)?|code|pin)|verification\s*code|security\s*code|confirmation\s*code|\b(?:6|six|4|four)[\s-]*digit\s*code|enter\s+(?:the\s+)?code|ओटीपी", O)] private static partial Regex OtpWords();
    [GeneratedRegex(@"captcha|re-?captcha|h-?captcha|turnstile|i'?m\s+not\s+a\s+robot|not\s+a\s+robot|verify\s+(?:that\s+)?you\s+are\s+(?:a\s+)?human|are\s+you\s+(?:a\s+)?human|(?:type|enter)\s+the\s+(?:characters|text|letters|code)\s+(?:you\s+see|in\s+the\s+image|shown)|security\s+check", O)] private static partial Regex CaptchaWords();
    [GeneratedRegex(@"card\s*(?:number|no\.?|holder)|credit\s*card|debit\s*card|\bcvv\b|\bcvc\b|\bcsc\b|expir(?:y|ation)\s*(?:date)?|\bmm\s*/\s*yy\b|\bupi\b|\bvpa\b|net\s*banking|\biban\b|\bifsc\b|account\s*number|billing\s*address|\bpay\s*(?:now|₹|rs)|payment", O)] private static partial Regex PaymentWords();

    // ---- boxes ----
    [GeneratedRegex(@"newsletter|marketing|promotion(?:al|s)?|special\s+offers?|\boffers?\b|\bdeals\b|subscribe|subscription|product\s+updates|news\s+and\s+updates|updates\s+(?:and|&)\s+(?:news|offers)|whats\s*app\s+updates|sms\s+updates|partners?\s+(?:may|to)\s+contact|share\s+my\s+(?:data|details|information)\s+with\s+(?:sponsors|partners|third)|sponsors?\s+(?:may|can)\s+(?:contact|email)|receive\s+(?:emails?|communications?|messages?)|communication\s+preferences|mailing\s+list", O)] private static partial Regex MarketingWords();
    [GeneratedRegex(@"terms|conditions|\bt\s*&\s*c\b|\btnc\b|privacy|policy|consent|i\s+(?:have\s+read|accept|agree|confirm|understand|acknowledge)|agree\s+to|code\s+of\s+conduct|\brules\b|guidelines|\bgdpr\b|data\s+processing|eligib|declar|undertak|शर्त|सहमत", O)] private static partial Regex ConsentWords();

    // ---- facts (order matters: specific before general) ----
    private static readonly (string Key, Regex Pattern)[] FactPatterns =
    {
        ("team_name", new Regex(@"team\s*(?:'?s)?\s*name|name\s+of\s+(?:your\s+)?team|squad\s+name|टीम\s*(?:का)?\s*नाम", O)),
        ("team_size", new Regex(@"team\s*size|size\s+of\s+(?:your\s+)?team|number\s+of\s+(?:team\s*)?(?:members|participants|people)|no\.?\s+of\s+(?:team\s*)?members|how\s+many\s+(?:team\s*)?members|members?\s+count", O)),
        ("team_members", new Regex(@"team\s*mates?|team\s+members?|members?\s+(?:names?|details|list)|names?\s+of\s+(?:your\s+)?(?:team\s*)?members|co-?participants|other\s+members|add\s+members", O)),
        ("ai_disclosure", new Regex(@"\bai\b.{0,40}(?:use|usage|tools?|assist|disclos|declar|involv|help)|(?:use|usage|tools?|assist|disclos|declar|involv).{0,40}\bai\b|artificial\s+intelligence|\bllms?\b|chat\s*gpt|copilot|anything\s+else|additional\s+(?:info|information|notes|comments|details)|\bnotes?\b|\bremarks?\b|comments?|tell\s+us\s+(?:more|about\s+(?:your\s+)?team)|about\s+(?:your\s+)?team", O)),
        ("first_name", new Regex(@"first\s*name|given\s*name|fore\s*name|\bfname\b", O)),
        ("last_name", new Regex(@"last\s*name|sur\s*name|family\s*name|\blname\b", O)),
        ("email", new Regex(@"e-?\s*mail|email\s*(?:address|id)|ईमेल", O)),
        ("phone", new Regex(@"phone|mobile|\bcell\b|contact\s*(?:number|no\.?)|whats\s*app\s*(?:number|no\.?)?|\btel(?:ephone)?\b|फ़ोन|फोन|मोबाइल", O)),
        ("github", new Regex(@"git\s*hub", O)),
        ("linkedin", new Regex(@"linked\s*-?\s*in", O)),
        ("organisation", new Regex(@"organi[sz]ation|organi[sz]ation\s*name|company|employer|college|university|institut(?:e|ion)|school|\borg\b|affiliation|workplace|कॉलेज|संस्था", O)),
        ("role", new Regex(@"\brole\b|designation|occupation|job\s*title|position|profession|current\s*status|you\s+are\s+a|student\s+or\s+(?:working\s+)?professional|\bi\s+am\s+a\b|भूमिका", O)),
        ("full_name", new Regex(@"full\s*name|your\s*name|\bname\b|participant\s*name|applicant\s*name|नाम", O)),
        ("country", new Regex(@"\bcountry\b|nationality|देश", O)),
        ("city", new Regex(@"\bcity\b|town|location|शहर", O)),
    };

    // ---- the github REPO / project link is NOT the profile (owner rule: only the profile link; no repo is created) ----
    [GeneratedRegex(@"repo(?:sitory)?|project\s+(?:link|url)|submission\s+(?:link|url)|demo\s+(?:link|url)|source\s+code|code\s+link", O)] private static partial Regex RepoWords();
    [GeneratedRegex(@"\bsearch\b|खोज", O)] private static partial Regex SearchWords();

    /// <summary>The class of a control (inputs, choices, boxes; buttons / links are <see cref="FieldRole.Action"/>).</summary>
    public static FieldClass Classify(WebField f)
    {
        ArgumentNullException.ThrowIfNull(f);
        var text = Norm(f.Label + " " + (f.Hint ?? "") + " " + (f.HtmlId ?? ""));
        if (f.Kind == WebFieldKind.Password) return new(FieldRole.Password);
        if (f.Kind == WebFieldKind.Frame) return CaptchaWords().IsMatch(text) ? new(FieldRole.Captcha) : PaymentWords().IsMatch(text) ? new(FieldRole.Payment) : new(FieldRole.Ignore);
        if (CaptchaWords().IsMatch(text)) return new(FieldRole.Captcha);
        if (f.Kind is WebFieldKind.Button or WebFieldKind.Link) return new(FieldRole.Action);
        if (PaymentWords().IsMatch(text) && f.Kind != WebFieldKind.Checkbox) return new(FieldRole.Payment);
        if (OtpWords().IsMatch(text) && f.Kind != WebFieldKind.Checkbox) return new(FieldRole.Otp);
        if (PasswordWords().IsMatch(text) && f.Kind != WebFieldKind.Checkbox) return new(FieldRole.Password);
        if (f.Kind == WebFieldKind.Checkbox)
        {
            // a box that is BOTH ("I agree to receive marketing emails") is marketing: it is never ticked unless the person asked
            if (MarketingWords().IsMatch(text)) return new(FieldRole.Marketing);
            if (ConsentWords().IsMatch(text)) return new(FieldRole.Consent);
            return new(FieldRole.Unknown);
        }
        if (SearchWords().IsMatch(text) && !f.Required) return new(FieldRole.Search);
        if (Regex.IsMatch(text, @"git\s*hub", O) && RepoWords().IsMatch(text)) return new(FieldRole.Unknown);
        if (RepoWords().IsMatch(text)) return new(FieldRole.Unknown);
        foreach (var (key, pattern) in FactPatterns)
            if (pattern.IsMatch(text)) return new(FieldRole.Fact, key);
        // the input type alone is a fact only for the unmistakable ones
        return f.Kind switch
        {
            WebFieldKind.Email => new(FieldRole.Fact, "email"),
            WebFieldKind.Phone => new(FieldRole.Fact, "phone"),
            _ => new(FieldRole.Unknown),
        };
    }

    // ---- buttons ----
    [GeneratedRegex(@"\b(register|registration|submit|confirm|apply|sign\s*up|signup|join|enrol+|participate|rsvp|complete|finish|done|save|next|continue|proceed|create\s+(?:team|profile|account)|book|reserve|get\s+started|send)\b|पंजीकरण|जमा|सबमिट", O)] private static partial Regex PrimaryButtonWords();
    [GeneratedRegex(@"\b(cancel|back|previous|reset|clear|close|dismiss|delete|remove|log\s*out|sign\s*out|share|menu|search|cookie|language|theme|dark\s+mode|help|faq|contact|download|print|copy|edit|skip)\b", O)] private static partial Regex NonPrimaryButtonWords();
    [GeneratedRegex(@"\b(log\s*in|login|sign\s*in|signin|continue\s+with|sign\s+in\s+with|log\s+in\s+with)\b", O)] private static partial Regex LoginButtonWords();
    [GeneratedRegex(@"\b(pay|payment|buy|purchase|checkout|donate|place\s+order)\b", O)] private static partial Regex PayButtonWords();

    public static bool IsLoginButton(WebField f) => f.IsClickable && LoginButtonWords().IsMatch(Norm(f.Label));
    public static bool IsPayButton(WebField f) => f.IsClickable && PayButtonWords().IsMatch(Norm(f.Label));

    /// <summary>True for a button / link that moves the form forward or sends it (register, submit, next ...). Every such click is a HARD GATE.</summary>
    public static bool IsPrimaryAction(WebField f)
    {
        if (!f.IsClickable || !f.Enabled) return false;
        var t = Norm(f.Label);
        if (t.Length == 0 || t.Length > 60) return false;
        if (t.EndsWith('?')) return false;   // an FAQ / accordion question ("Can I participate individually?") is not an action
        if (LoginButtonWords().IsMatch(t) || PayButtonWords().IsMatch(t)) return false;
        if (NonPrimaryButtonWords().IsMatch(t) && !Regex.IsMatch(t, @"\b(register|submit|apply|join|confirm)\b", O)) return false;
        return PrimaryButtonWords().IsMatch(t);
    }

    /// <summary>A ranking of primary actions: the final ones (register / submit / confirm / apply) beat a step (next / continue); a button beats a link.</summary>
    public static int ActionRank(WebField f)
    {
        var t = Norm(f.Label);
        var final = Regex.IsMatch(t, @"\b(register|registration|submit|confirm|apply|sign\s*up|signup|join|enrol+|participate|rsvp|complete|finish)\b|पंजीकरण|सबमिट", O);
        // a label that STARTS with the verb ("Register now") beats one that only mentions it ("Individual and team registration")
        var leads = Regex.IsMatch(t, @"^(register|submit|confirm|apply|sign\s*up|join|enrol+|participate|rsvp|complete|finish|next|continue|proceed|save)\b", O);
        return (final ? 20 : 10) + (leads ? 5 : 0) + (f.Kind == WebFieldKind.Button ? 2 : 0);
    }

    // ---- page-level ----
    [GeneratedRegex(@"\b(sign\s*in|log\s*in|login)\b(?!\s*(?:as\s+)?(?:optional))|sign\s+in\s+to\s+continue|please\s+(?:log|sign)\s*in|you\s+(?:must|need\s+to)\s+(?:be\s+)?(?:log(?:ged)?|sign(?:ed)?)\s*in|लॉग\s*इन", O)] private static partial Regex LoginPageWords();
    [GeneratedRegex(@"successfully\s+registered|registered\s+successfully|registration\s+(?:is\s+)?(?:successful|complete|completed|confirmed|done|received)|you(?:'re|\s+are|\s+have\s+been)\s+(?:now\s+)?registered|thank\s+you\s+for\s+(?:registering|signing\s+up|applying|your\s+registration)|application\s+(?:has\s+been\s+)?(?:submitted|received)|you(?:'ve|\s+have)\s+(?:successfully\s+)?(?:registered|applied|joined)|^\s*registered\s*[.!]?\s*$|already\s+registered|registration\s+confirmed|पंजीकरण\s+सफल", O)] private static partial Regex SuccessWords();

    /// <summary>True when the page looks like a sign-in wall: a sign-in button / heading, and no form field Vaani could fill.</summary>
    public static bool LooksLikeLoginWall(WebPageSnapshot s)
    {
        var hasLoginButton = s.Fields.Any(IsLoginButton);
        var title = Norm(s.Title);
        var headings = s.Texts.Take(12).Select(Norm).ToList();
        var loginWords = LoginPageWords().IsMatch(title) || headings.Any(h => h.Length <= 80 && LoginPageWords().IsMatch(h));
        var fillable = s.Fields.Count(f => (f.IsInput || f.IsChoice) && Classify(f) is { Role: FieldRole.Fact });
        var primary = s.Fields.Any(IsPrimaryAction);
        // a sign-in button with no form to fill and no register / submit button = a wall; a sign-in heading over an email-only form = a wall
        if (hasLoginButton && fillable == 0 && !primary) return true;
        if (loginWords && fillable <= 1 && (hasLoginButton || !primary)) return true;
        return false;
    }

    /// <summary>The page says the registration went through.</summary>
    public static string? SuccessText(WebPageSnapshot s)
    {
        foreach (var t in s.Texts.Prepend(s.Title))
        {
            var n = Norm(t);
            if (n.Length > 0 && n.Length <= 300 && SuccessWords().IsMatch(n)) return t;
        }
        return null;
    }

    /// <summary>A CAPTCHA anywhere on the page (a frame, a field, or a text like "I'm not a robot").</summary>
    public static bool HasCaptcha(WebPageSnapshot s) =>
        s.Fields.Any(f => Classify(f).Role == FieldRole.Captcha) || s.Texts.Any(t => t.Length <= 200 && CaptchaWords().IsMatch(Norm(t)));

    public static string Norm(string? s) => Regex.Replace((s ?? "").Replace(' ', ' '), @"\s+", " ").Trim();
}
