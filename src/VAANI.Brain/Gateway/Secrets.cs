// API keys for the gateway (PLAN_2026-12-12 section 9 rule 2: keys never in code, logs or chat).
// Legacy reference: src/VAANI.Connectors/CloudApiProviderManager.cs lines 152-156 (DPAPI unprotect) and line 166, which put the
// Gemini key in the query string and echoed up to 200 chars of the error body (lines 209/243/270) - both leak paths are closed here:
// keys travel only in headers as SecretValue, and every error text is redacted.
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Brain.Gateway;

/// <summary>Wraps a secret. ToString / debugger display / JSON serialisation never show the value.</summary>
[DebuggerDisplay("***")]
public sealed class SecretValue
{
    private readonly string _value;

    public SecretValue(string value)
    {
        _value = value ?? string.Empty;
    }

    public bool IsEmpty => string.IsNullOrWhiteSpace(_value);

    /// <summary>Only the HTTP transport (same assembly) reads the raw value, at the wire.</summary>
    internal string Reveal() => _value;

    /// <summary>Constant-time comparison, so tests and callers can check a value without revealing it.</summary>
    public bool Matches(string? candidate)
    {
        if (candidate is null) return false;
        var a = Encoding.UTF8.GetBytes(_value);
        var b = Encoding.UTF8.GetBytes(candidate);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    public override string ToString() => "***";
}

/// <summary>Source of API keys (implemented over DPAPI / the OS credential store in the App layer).</summary>
public interface ISecretProvider
{
    bool TryGetSecret(string name, [NotNullWhen(true)] out SecretValue? value);
}

/// <summary>Removes secrets from any text that may reach a log, an error or an exception message.</summary>
public static class SecretRedactor
{
    public const string Mask = "***";

    private static readonly Regex KeyQueryParam = new(
        @"(?i)([?&;](?:key|api_key|apikey|api-key|access_token|token|x-goog-api-key)=)[^&\s""'#;]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BearerToken = new(
        @"(?i)(bearer\s+)[A-Za-z0-9._\-~+/=]{8,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Error/log text: removes the known secret (raw, URL-encoded, trimmed) plus key-like query parameters and
    /// bearer tokens.</summary>
    public static string Redact(string? text, SecretValue? secret)
    {
        var result = RedactExact(text, secret);
        result = KeyQueryParam.Replace(result, "$1" + Mask);
        result = BearerToken.Replace(result, "$1" + Mask);
        return result;
    }

    /// <summary>Removes only the known secret (raw, URL-encoded, trimmed). Used on provider bodies before parsing, so a
    /// key echoed by a provider cannot reach any parsed error text, while ordinary model output stays untouched.</summary>
    public static string RedactExact(string? text, SecretValue? secret)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var result = text;
        if (secret is not null && !secret.IsEmpty)
        {
            var raw = secret.Reveal();
            result = result.Replace(raw, Mask, StringComparison.Ordinal);
            var escaped = Uri.EscapeDataString(raw);
            if (!string.Equals(escaped, raw, StringComparison.Ordinal))
                result = result.Replace(escaped, Mask, StringComparison.Ordinal);
            var trimmed = raw.Trim();
            if (trimmed.Length > 0 && !string.Equals(trimmed, raw, StringComparison.Ordinal))
                result = result.Replace(trimmed, Mask, StringComparison.Ordinal);
        }
        return result;
    }
}
