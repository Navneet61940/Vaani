// Wave 7 (EXD-09, EXB-23, EXC-06): one deterministic, pure redactor for every text that is written to vaani.db (memory notes,
// trigger log, audit detail, work records) or sent to a model / overlay (screen text). It replaces the VALUE of a secret with
// "[redacted]" and keeps the surrounding words, so a note or a log line still says what happened ("password: [redacted]").
//
// Covered: well-known key prefixes (sk-, AKIA/ASIA, ghp_/gho_/ghs_/github_pat_, AIza, xox?-, JWT), Bearer/Basic/Authorization values,
// PEM private-key blocks, connection-string secrets (Password=/Pwd=/AccountKey=/SharedAccessKey=/SharedAccessSignature=), secret
// query parameters (?key= &token= &sig= ...), password / passcode / PIN / OTP / CVV / token / API-key assignments and phrases in
// English, Hindi (Devanagari) and Hinglish ("password hai abc@123", "आपका ओटीपी 482913 है", "aapka OTP 482913 hai"), and long
// random-looking tokens.
//
// Deliberately NOT redacted (negative tests in VAANI.Tests/Wave7/W7bSecretRedactorTests.cs): ordinary sentences, the word
// "password" on its own or followed by an ordinary word ("password is incorrect", "password reset link"), dates, amounts,
// phone-free numbers, GUIDs, file names and identifiers. Pure lower-case hex strings (hashes) are kept unless a secret word or
// key=/token= context marks them, because audit hash chains and file digests must stay readable.
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Security;

/// <summary>Replaces secret values (keys, passwords, OTPs, PINs, tokens, private keys, connection-string secrets) with
/// <see cref="Mask"/>. Static, pure and thread-safe.</summary>
/// <remarks>VAANI.Brain.Gateway.SecretRedactor (known-key redaction for gateway errors) has the same simple name: a file that imports
/// both namespaces must qualify the one it means.</remarks>
public static class SecretRedactor
{
    /// <summary>The replacement text for a secret value.</summary>
    public const string Mask = "[redacted]";

    private const RegexOptions Opt = RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(250);

    // "word boundary" that also works for Devanagari (whose vowel signs are Mc, which .NET \w / \b do not count as word chars).
    private const string B1 = @"(?<![\p{L}\p{M}\p{Nd}_])";
    private const string B2 = @"(?![\p{L}\p{M}\p{Nd}_])";

    // A value token: no whitespace, no quotes, no brackets (so "[redacted]" is never re-matched).
    private const string Val = @"[^\s""'<>\[\]]{1,256}";

    private static readonly Regex PemBlock = new(
        @"-----BEGIN[ A-Z0-9]*PRIVATE KEY-----[\s\S]*?(?:-----END[ A-Z0-9]*PRIVATE KEY-----|$)", Opt, Budget);

    // Connection-string secrets: only inside a ';'-delimited string (the value may contain spaces up to the next ';').
    private static readonly Regex ConnStringSecret = new(
        @"(?<=^|;|\s)(?<k>Password|Pwd|User[ ]?Password|AccountKey|SharedAccessKey|SharedAccessSignature|ClientSecret)(?<s>[ \t]*=[ \t]*)(?<v>""[^""]*""|'[^']*'|[^;\r\n]+)",
        Opt, Budget);

    private static readonly Regex Authorization = new(
        @"(?<k>\bAuthorization[ \t]*[:=][ \t]*)(?:(?<scheme>Bearer|Basic|Token|Digest|Negotiate)[ \t]+)?(?<v>[^\s""'<>\[\]]{4,})", Opt, Budget);

    private static readonly Regex BearerToken = new(
        @"(?<k>\b(?:Bearer|Basic)[ \t]+)(?<v>[A-Za-z0-9._\-~+/=]{8,})", Opt, Budget);

    private static readonly Regex SecretQueryParam = new(
        @"(?<k>[?&;#](?:key|api_key|apikey|api-key|access_token|refresh_token|id_token|token|auth|sig|signature|password|passwd|pwd|secret|client_secret|x-goog-api-key|otp|pin)=)(?<v>[^&\s""'#;<>\[\]]+)",
        Opt, Budget);

    private static readonly Regex KnownKeyPrefix = new(
        @"(?<![A-Za-z0-9])(?:" +
        @"sk-[A-Za-z0-9_\-]{8,}" +                     // OpenAI / Anthropic (sk-ant-), Stripe (sk_live is below)
        @"|[sr]k_(?:live|test)_[A-Za-z0-9]{8,}" +      // Stripe secret / restricted keys
        @"|(?:AKIA|ASIA)[0-9A-Z]{16}" +                // AWS access key id
        @"|gh[pousr]_[A-Za-z0-9]{16,}" +               // GitHub tokens
        @"|github_pat_[A-Za-z0-9_]{20,}" +
        @"|AIza[0-9A-Za-z_\-]{10,}" +                  // Google API key
        @"|xox[abprse]-[A-Za-z0-9\-]{10,}" +           // Slack
        @"|glpat-[A-Za-z0-9_\-]{16,}" +                // GitLab
        @"|eyJ[A-Za-z0-9_\-]{6,}\.[A-Za-z0-9_\-]{6,}(?:\.[A-Za-z0-9_\-]*)?" + // JWT
        @")", RegexOptions.Compiled | RegexOptions.CultureInvariant, Budget);

    // Words that name a secret.
    private const string StrongWords =
        @"passwords?|passwd|passwort|pass[ \-]?word|pwd|passcode|pass[ \-]?code|pin[ \-]?code|pincode|pin|otp|one[ \-]time[ \-](?:password|code)|cvv|cvc|upi[ \-]?pin|atm[ \-]?pin" +
        @"|पासवर्ड|पास्वर्ड|पासकोड|पिन|ओटीपी|सीवीवी|गुप्त[ ]?शब्द|गुप्तशब्द";
    private const string WeakWords =
        @"api[ _\-]?key|apikey|access[ _\-]?key|secret[ _\-]?key|access[ _\-]?token|auth[ _\-]?token|refresh[ _\-]?token|client[ _\-]?secret|private[ _\-]?key|token|secret|key" +
        @"|टोकन|कुंजी|चाबी";
    private const string NumericWords = @"pin[ \-]?code|pincode|pin|otp|one[ \-]time[ \-](?:password|code)|cvv|cvc|upi[ \-]?pin|atm[ \-]?pin|पिन|ओटीपी|सीवीवी";

    // "password: x", "password = x", "api_key: x" (same line only).
    private static readonly Regex Assignment = new(
        B1 + @"(?<w>" + StrongWords + "|" + WeakWords + ")" + B2 + @"(?<s>[ \t]*[:=][ \t]*)(?:""(?<q>[^""\r\n]{1,256})""|'(?<q>[^'\r\n]{1,256})'|(?<v>" + Val + "))",
        Opt, Budget);

    // "password is x", "mera password hunter2 hai", "पासवर्ड hunter2 है", "OTP is 482913", "आपका ओटीपी 482913 है".
    private const string Connector =
        @"(?:[ \t]+(?:code|number|no\.?|kod|कोड|नंबर|नम्बर))?(?:[ \t]+(?:is|was|=|hai|he|hain|h|tha|thi|hoga|hogi|ka|ki|ke|bhi|wala|wali|है|हैं|था|थी|होगा|का|की|के|भी))?";
    private static readonly Regex Phrase = new(
        B1 + @"(?<w>" + StrongWords + "|" + WeakWords + ")" + B2 + Connector + @"[ \t]+(?:""(?<q>[^""\r\n]{1,256})""|'(?<q>[^'\r\n]{1,256})'|(?<v>" + Val + "))",
        Opt, Budget);

    // Long random-looking run of characters (no context needed).
    private static readonly Regex LongToken = new(@"(?<![A-Za-z0-9+/=_\-])[A-Za-z0-9+/=_\-]{20,}(?![A-Za-z0-9+/=_\-])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, Budget);

    private static readonly Regex Guid = new(@"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$",
        Opt, Budget);

    private static readonly Regex StrongWordOnly = new("^(?:" + StrongWords + ")$", Opt, Budget);
    private static readonly Regex NumericWordOnly = new("^(?:" + NumericWords + ")$", Opt, Budget);

    // Ordinary words that follow "password:" / "password is" in UI text and normal speech; they are not secrets.
    private static readonly HashSet<string> NotAValue = new(StringComparer.OrdinalIgnoreCase)
    {
        "required", "incorrect", "invalid", "wrong", "missing", "expired", "changed", "reset", "here", "hidden", "empty", "none", "null",
        "n/a", "na", "not", "set", "updated", "saved", "strong", "weak", "too", "must", "should", "field", "manager", "protected",
        "galat", "sahi", "badla", "badal", "bhool", "bhul", "nahi", "nahin", "mat", "kya", "kaise", "kab", "ke", "ka", "ki",
        "गलत", "सही", "नहीं", "मत", "क्या", "कैसे", "बदला", "भूल",
    };

    /// <summary>Returns <paramref name="text"/> with every secret value replaced by <see cref="Mask"/>. Null gives an empty string.</summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        try
        {
            var r = PemBlock.Replace(text, Mask);
            r = ConnStringSecret.Replace(r, m => InConnectionString(m) ? m.Groups["k"].Value + m.Groups["s"].Value + Mask : m.Value);
            r = Authorization.Replace(r, m => m.Groups["k"].Value + (m.Groups["scheme"].Success ? m.Groups["scheme"].Value + " " : string.Empty) + Mask);
            r = BearerToken.Replace(r, m => m.Groups["k"].Value + Mask);
            r = SecretQueryParam.Replace(r, m => m.Groups["k"].Value + Mask);
            r = KnownKeyPrefix.Replace(r, Mask);
            r = Assignment.Replace(r, m => ReplaceValue(m, assignment: true));
            r = Phrase.Replace(r, m => ReplaceValue(m, assignment: false));
            r = LongToken.Replace(r, m => LooksRandom(m.Value) ? Mask : m.Value);
            return r;
        }
        catch (RegexMatchTimeoutException)
        {
            // Fail closed: a text the redactor cannot finish in time is not written anywhere in readable form.
            return Mask;
        }
    }

    /// <summary>True when <see cref="Redact"/> would change the text, i.e. the text carries something secret-looking.</summary>
    public static bool LooksLikeSecret(string text) =>
        !string.IsNullOrEmpty(text) && !string.Equals(Redact(text), text, StringComparison.Ordinal);

    // A "Key=value" pair counts as a connection-string field only when a ';' separates it from a neighbouring field; a lone
    // "Password = x (note)" is left to the assignment rule, which redacts only the value token.
    private static bool InConnectionString(Match m)
    {
        var text = m.Result("$_");
        var end = m.Index + m.Length;
        if (end < text.Length && text[end] == ';') return true;
        var i = m.Index - 1;
        while (i >= 0 && (text[i] == ' ' || text[i] == '\t')) i--;
        return i >= 0 && text[i] == ';';
    }

    private static string ReplaceValue(Match m, bool assignment)
    {
        var quoted = m.Groups["q"].Success;
        var value = quoted ? m.Groups["q"].Value : m.Groups["v"].Value;
        if (value.Length == 0 || value.StartsWith(Mask, StringComparison.Ordinal)) return m.Value;
        var word = m.Groups["w"].Value;
        if (!IsSecretValue(word, value, assignment, quoted)) return m.Value;
        var valueGroup = quoted ? m.Groups["q"] : m.Groups["v"];
        var start = valueGroup.Index - m.Index;
        return m.Value[..start] + Mask + m.Value[(start + valueGroup.Length)..];
    }

    private static bool IsSecretValue(string word, string value, bool assignment, bool quoted)
    {
        var bare = value.TrimEnd('.', ',', ';', ')', '!', '?', '।');
        if (bare.Length == 0 || NotAValue.Contains(bare)) return false;
        var digits = bare.Count(char.IsDigit);
        var letters = bare.Count(char.IsLetter);
        var symbols = bare.Length - digits - letters;

        if (NumericWordOnly.IsMatch(word))
            // OTP / PIN / CVV: a 3..10-digit code (assignment form also accepts an alphanumeric code with a digit).
            return (digits >= 3 && digits <= 10 && letters == 0 && symbols <= 2) || (assignment && digits > 0 && bare.Length >= 3);

        if (StrongWordOnly.IsMatch(word))
        {
            if (assignment || quoted) return bare.Length >= 2;
            // phrase form ("password is x"): only a credential-looking value, never an ordinary word or a short count.
            return bare.Length >= 4 && ((digits > 0 && letters > 0) || symbols > 0 || digits >= 4);
        }

        // token / secret / key / api key: the value must look like a token.
        if (assignment || quoted) return bare.Length >= 6 && (digits > 0 || symbols > 0);
        return bare.Length >= 8 && digits > 0 && (letters > 0 || symbols > 0);
    }

    private static bool LooksRandom(string token)
    {
        if (Guid.IsMatch(token)) return false;
        // the longest run without '_' or '-': identifiers and file names ("Vaani_Report_2026Q4_Final_v2") are short runs.
        var longestRun = token.Split('_', '-').Max(s => s.Length);
        if (longestRun < 20) return false;
        int upper = 0, lower = 0, digit = 0, transitions = 0;
        char? prev = null;
        foreach (var c in token)
        {
            if (char.IsUpper(c)) upper++;
            else if (char.IsLower(c)) lower++;
            else if (char.IsDigit(c)) digit++;
            if (prev is { } p && char.IsDigit(p) != char.IsDigit(c) && (char.IsLetterOrDigit(p) && char.IsLetterOrDigit(c))) transitions++;
            prev = c;
        }
        if (upper == 0 || lower == 0 || digit < 2 || transitions < 4) return false;
        return Entropy(token) >= 3.5;
    }

    private static double Entropy(string s)
    {
        var counts = new Dictionary<char, int>();
        foreach (var c in s) counts[c] = counts.TryGetValue(c, out var n) ? n + 1 : 1;
        double h = 0;
        foreach (var n in counts.Values)
        {
            var p = (double)n / s.Length;
            h -= p * Math.Log2(p);
        }
        return h;
    }
}
