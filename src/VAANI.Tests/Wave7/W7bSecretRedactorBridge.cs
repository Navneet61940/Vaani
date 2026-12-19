// Wave 7 (W7b): VAANI.Security.SecretRedactor (the new general redactor for vaani.db writers and screen text) and the older
// VAANI.Brain.Gateway.SecretRedactor (known-key redaction for gateway errors) share a simple name. Test files that import both
// namespaces (for example Examiner/Security/SecurityLeakInjectionTests.cs, which must not be edited) would hit CS0104. This type
// sits in namespace VAANI.Tests, which name lookup reaches before the file-level using directives, and forwards each overload
// unchanged to its real implementation, so every test still exercises the product code.
using VAANI.Brain.Gateway;

namespace VAANI.Tests;

internal static class SecretRedactor
{
    public const string Mask = VAANI.Security.SecretRedactor.Mask;

    /// <summary>Forwards to VAANI.Security.SecretRedactor.Redact (pattern-based).</summary>
    public static string Redact(string? text) => VAANI.Security.SecretRedactor.Redact(text);

    /// <summary>Forwards to VAANI.Security.SecretRedactor.LooksLikeSecret.</summary>
    public static bool LooksLikeSecret(string text) => VAANI.Security.SecretRedactor.LooksLikeSecret(text);

    /// <summary>Forwards to VAANI.Brain.Gateway.SecretRedactor.Redact (known key + query parameters + bearer).</summary>
    public static string Redact(string? text, SecretValue? secret) => VAANI.Brain.Gateway.SecretRedactor.Redact(text, secret);

    /// <summary>Forwards to VAANI.Brain.Gateway.SecretRedactor.RedactExact.</summary>
    public static string RedactExact(string? text, SecretValue? secret) => VAANI.Brain.Gateway.SecretRedactor.RedactExact(text, secret);
}
