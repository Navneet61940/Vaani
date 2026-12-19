// Redaction for every text that leaves the process through diagnostics (log lines, probe JSON, README, every zip entry).
// Built-in rules are pure regexes with a NAME (the zip self-check reports the name, never the matched value). Extra redactors
// (the Shell plugs in VAANI.Security.SecretRedactor.Redact, which is Windows-only and cannot be referenced from this net9.0 project)
// run after the built-in rules. Idempotent: Scan(Apply(x)) is empty for every built-in rule.
using System.Text.RegularExpressions;

namespace VAANI.Diagnostics;

public static class LogRedaction
{
    /// <summary>Names of the built-in rules (stable; used by the self-check, the docs and the tests).</summary>
    public static class Rules
    {
        public const string Jwt = "jwt";
        public const string CfAuthorization = "cf_authorization";
        public const string CfAccessToken = "cf_access_token";
        public const string Cookie = "cookie";
        public const string Bearer = "bearer";
        public const string Authorization = "authorization";
        public const string ApiKey = "api_key";
        public const string PrivateKey = "private_key";
        public const string Email = "email";
        public const string UserPath = "user_path";
        public const string UserNameSegment = "user_name_segment";
    }

    private sealed record Rule(string Name, Regex Pattern, MatchEvaluator Replace);

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);
    private const RegexOptions Opt = RegexOptions.CultureInvariant;

    // a value that is already a placeholder (<redacted>, <set>, [jwt] ...) is never matched again: Apply is idempotent
    private const string NotPlaceholder = @"(?![<\[])";

    private static readonly Rule[] Builtin =
    {
        new(Rules.PrivateKey,
            new Regex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z0-9 ]*PRIVATE KEY-----|\z)", Opt, MatchTimeout),
            _ => "[private-key]"),
        new(Rules.Jwt,
            new Regex(@"(?<![A-Za-z0-9_-])eyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}(?:\.[A-Za-z0-9_-]*)?", Opt, MatchTimeout),
            _ => "[jwt]"),
        new(Rules.CfAuthorization,
            new Regex(@"CF_Authorization(?<sep>(?>[""']?\s*[:=]\s*[""']?))" + NotPlaceholder + @"[^;\s,""'\\&]+", Opt | RegexOptions.IgnoreCase, MatchTimeout),
            m => "CF_Authorization" + m.Groups["sep"].Value + "<redacted>"),
        new(Rules.CfAccessToken,
            new Regex(@"(?<name>cf-access-(?:token|jwt-assertion))(?<sep>(?>[""']?\s*[:=]\s*[""']?))" + NotPlaceholder + @"[^\s;,""'\\&]+", Opt | RegexOptions.IgnoreCase, MatchTimeout),
            m => m.Groups["name"].Value + m.Groups["sep"].Value + "<redacted>"),
        // Cookie / Set-Cookie header: the whole value up to the end of the line or the closing quote
        new(Rules.Cookie,
            new Regex(@"(?<![A-Za-z0-9_])(?<name>(?:set-)?cookie)(?<sep>(?>[""']?\s*[:=]\s*[""']?))" + NotPlaceholder + @"[^\r\n""'\\]+", Opt | RegexOptions.IgnoreCase, MatchTimeout),
            m => m.Groups["name"].Value + m.Groups["sep"].Value + "<redacted>"),
        new(Rules.Authorization,
            new Regex(@"(?<![A-Za-z0-9_])(?<name>authorization)(?<sep>(?>[""']?\s*[:=]\s*[""']?))" + NotPlaceholder + @"[^\r\n""'\\]+", Opt | RegexOptions.IgnoreCase, MatchTimeout),
            m => m.Groups["name"].Value + m.Groups["sep"].Value + "<redacted>"),
        // Bearer / Basic credentials: the token must contain a digit or one of ._~+/=- (an ordinary word like "basic configuration" is not a credential)
        new(Rules.Bearer,
            new Regex(@"(?<![A-Za-z0-9_])(?<scheme>bearer|basic)\s+" + NotPlaceholder + @"(?=[A-Za-z0-9._~+/=-]*[0-9._~+/=-])[A-Za-z0-9._~+/=-]{8,}", Opt | RegexOptions.IgnoreCase, MatchTimeout),
            m => m.Groups["scheme"].Value + " <redacted>"),
        new(Rules.ApiKey,
            new Regex(@"(?<![A-Za-z0-9_-])(?:sk-[A-Za-z0-9_-]{12,}|gh[pousr]_[A-Za-z0-9]{12,}|github_pat_[A-Za-z0-9_]{12,}|AIza[0-9A-Za-z_-]{16,}|xox[abprs]-[A-Za-z0-9-]{8,}|mnx_[A-Za-z0-9_-]{6,}|AKIA[0-9A-Z]{12,})", Opt, MatchTimeout),
            _ => "[api-key]"),
        // assignment / query forms: api_key=..., apikey: ..., token=..., secret=..., password: ..., key=...
        new(Rules.ApiKey,
            new Regex(@"(?<![A-Za-z0-9])(?<name>api[_-]?key|access[_-]?key|access[_-]?token|auth[_-]?token|client[_-]?secret|secret|password|passwd|pwd|token)(?<sep>(?>[""']?\s*[:=]\s*[""']?))" + NotPlaceholder + @"[^\s""'&;,\\]{4,}", Opt | RegexOptions.IgnoreCase, MatchTimeout),
            m => m.Groups["name"].Value + m.Groups["sep"].Value + "<redacted>"),
        new(Rules.ApiKey,
            new Regex(@"(?<![A-Za-z0-9])(?<name>key)(?<sep>=[""']?)" + NotPlaceholder + @"[^\s""'&;,\\]{6,}", Opt | RegexOptions.IgnoreCase, MatchTimeout),
            m => m.Groups["name"].Value + m.Groups["sep"].Value + "<redacted>"),
        new(Rules.Email,
            new Regex(@"(?<![A-Za-z0-9._%+-])(?<local>[A-Za-z0-9._%+-]+)@(?<d1>[A-Za-z0-9-]+)(?<rest>(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,})(?![A-Za-z0-9-])", Opt, MatchTimeout),
            m => m.Groups["local"].Value[0] + "***@" + m.Groups["d1"].Value[0] + "***" + m.Groups["rest"].Value),
        new(Rules.UserPath,
            new Regex(@"[A-Za-z]:(?:\\{1,2}|/)Users(?:\\{1,2}|/)(?:[^\\/:*?""<>|\r\n]+(?=\\|/)|[^\\/:*?""<>|\r\n\s]+)", Opt | RegexOptions.IgnoreCase, MatchTimeout),
            _ => "%USERPROFILE%"),
    };

    private static readonly object Gate = new();
    private static readonly List<Func<string, string>> Extra = new();
    private static Rule? _userNameRule;
    private static string? _userName = SafeUserName();

    private static string? SafeUserName()
    {
        try { return Environment.UserName; } catch (Exception) { return null; }
    }

    /// <summary>Adds a redactor that runs after the built-in rules (for example VAANI.Security.SecretRedactor.Redact). Adding the same delegate twice is ignored.</summary>
    public static void AddRedactor(Func<string, string> redactor)
    {
        ArgumentNullException.ThrowIfNull(redactor);
        lock (Gate) { if (!Extra.Contains(redactor)) Extra.Add(redactor); }
    }

    /// <summary>Removes an extra redactor (tests).</summary>
    public static void RemoveRedactor(Func<string, string> redactor) { lock (Gate) Extra.Remove(redactor); }

    /// <summary>The Windows user name whose appearance as a path segment is shortened (default: the current user). Null/short = rule off. Tests set it.</summary>
    public static string? UserName
    {
        get { lock (Gate) return _userName; }
        set { lock (Gate) { _userName = value; _userNameRule = null; } }
    }

    private static Rule? UserNameRule()
    {
        lock (Gate)
        {
            if (_userNameRule is not null) return _userNameRule;
            var n = _userName;
            if (string.IsNullOrWhiteSpace(n) || n.Trim().Length < 3) return null;
            return _userNameRule = new Rule(Rules.UserNameSegment,
                new Regex(@"(?<=[\\/])" + Regex.Escape(n.Trim()) + @"(?=[\\/]|$)", Opt | RegexOptions.IgnoreCase | RegexOptions.Multiline, MatchTimeout),
                _ => "%USER%");
        }
    }

    /// <summary>Built-in rules, then every extra redactor. Never throws; a regex timeout or a failing redactor replaces the text with a marker (never the raw text).</summary>
    public static string Apply(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var s = text;
        try
        {
            foreach (var r in Builtin) s = r.Pattern.Replace(s, r.Replace);
            if (UserNameRule() is { } un) s = un.Pattern.Replace(s, un.Replace);
        }
        catch (RegexMatchTimeoutException) { return "[redaction-timeout]"; }
        catch (Exception) { return "[redaction-failed]"; }
        Func<string, string>[] extra;
        lock (Gate) extra = Extra.ToArray();
        foreach (var f in extra)
        {
            try { s = f(s) ?? ""; }
            catch (Exception) { return "[redaction-failed]"; }
        }
        return s;
    }

    /// <summary>Names of the built-in rules that still match <paramref name="text"/> (distinct, in rule order). Never returns a matched value.
    /// A regex timeout counts as a finding named "timeout" (fail closed).</summary>
    public static IReadOnlyList<string> Scan(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
        var found = new List<string>();
        try
        {
            foreach (var r in Builtin) if (!found.Contains(r.Name) && r.Pattern.IsMatch(text)) found.Add(r.Name);
            if (UserNameRule() is { } un && un.Pattern.IsMatch(text)) found.Add(un.Name);
        }
        catch (RegexMatchTimeoutException) { found.Add("timeout"); }
        return found;
    }

    // ------------------------------------------------------------------ secret-named fields

    private static readonly HashSet<string> SecretWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "jwt", "cookie", "cookies", "secret", "password", "passwd", "pwd", "authorization", "apikey", "key", "credential", "credentials", "bearer", "dpapi", "cipher",
    };

    /// <summary>True when a field / setting name looks secret: any word of the name (split on . _ - space and camelCase) is token, jwt, cookie,
    /// secret, password, key, authorization, credential ... ("tokens_in" and "monkey" are not secret; "apiKey", "session_token", "claude_key" are).</summary>
    public static bool IsSecretName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var word = new System.Text.StringBuilder();
        void Flush(ref bool hit) { if (word.Length > 0) { if (SecretWords.Contains(word.ToString())) hit = true; word.Clear(); } }
        var found = false;
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (!char.IsLetterOrDigit(c)) { Flush(ref found); continue; }
            if (char.IsUpper(c) && word.Length > 0 && char.IsLower(word[^1])) Flush(ref found);
            word.Append(c);
        }
        Flush(ref found);
        return found;
    }

    /// <summary>The value shown instead of a secret: "&lt;set&gt;" when something is stored, "&lt;empty&gt;" otherwise. The content is never inspected further.</summary>
    public static string MaskSecret(string? value) => string.IsNullOrWhiteSpace(value) ? "<empty>" : "<set>";
}
