// The cloud brain route. The providers the person switched on (OpenRouter, Gemini, Claude, OpenAI) are the brain of every turn that may leave this
// computer; the router tries them in preference order and a failure falls through to the next configured one. The privacy gate is not weakened:
//   - the prompt (the sentence, the recent lines and every context string) is checked by CloudTurnPrivacy BEFORE anything is sent; a turn that
//     carries a file path, an e-mail address, a phone number, a key / token / password / OTP / PIN, or a personal-data word stays on this computer
//     (the Private route: Vaani's own small brain), and the turn notes it (cloud.private_kept_local);
//   - the request is labelled Normal only when the check passed; a cloud provider never receives a Private request (the gateway refuses it anyway);
//   - the work layer keeps its own rule (a plan's privacy decides where work may go, the existing EscalationPolicy).
// No loopback proxy: every cloud provider is a registered external provider with its own key in the DPAPI store, spend in the ledger, audit in gateway.attempt.
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;
using VAANI.Wiring.Models;

namespace VAANI.Wiring;

public static partial class CloudTurnPrivacy
{
    [GeneratedRegex(@"[A-Za-z]:\\|\\\\[A-Za-z0-9]|(?:^|[\s""'(])/(?:home|Users|etc|var)/", RegexOptions.CultureInvariant)]
    private static partial Regex PathRx();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex EmailRx();

    [GeneratedRegex(@"(?<!\d)(?:\+?91[\s-]?)?[6-9]\d{4}[\s-]?\d{5}(?!\d)|(?<!\d)\d{4}\s?\d{4}\s?\d{4}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRx();   // Indian mobile numbers, 12-digit ids (Aadhaar shape)

    [GeneratedRegex(@"\b(?:password|passwd|passcode|otp|pin\s*(?:code|number)?|cvv|aadhaar|aadhar|pan\s*card|bank\s*account|account\s*number|ifsc|credit\s*card|debit\s*card|salary|medical|diagnosis|api\s*key|secret|token|private\s*key|my\s+files?|meri\s+files?|mere\s+documents?)\b|पासवर्ड|ओटीपी|आधार|पैन\s*कार्ड|बैंक\s*खाता|मेरी\s*फ़?फाइल",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WordsRx();

    // the same private-data words in Devanagari (\b does not work between Devanagari letters, so these are plain substrings)
    [GeneratedRegex("पासवर्ड|पासकोड|ओटीपी|आधार|पैन\\s*कार्ड|बैंक\\s*खाता|खाता\\s*संख्या|वेतन|सैलरी|मेडिकल|चिकित्सा|रोग\\s*निदान|क्रेडिट\\s*कार्ड|डेबिट\\s*कार्ड|एपीआई\\s*की|गुप्त\\s*कुंजी|मेरी\\s*फ़?ाइल|मेरी\\s*फ़ाइलें|टोकन", RegexOptions.CultureInvariant)]
    private static partial Regex HindiWordsRx();

    /// <summary>True when the text may carry private data (then it never leaves this computer). Conservative: a false "private" only keeps the turn local.</summary>
    public static bool IsPrivate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try
        {
            if (PathRx().IsMatch(text) || EmailRx().IsMatch(text) || NumberRx().IsMatch(text) || WordsRx().IsMatch(text) || HindiWordsRx().IsMatch(text)) return true;
            // the shared redactor (keys, bearer tokens, connection strings, "password: x") changes the text when it finds something
            return !string.Equals(VAANI.Security.SecretRedactor.Redact(text), text, StringComparison.Ordinal);
        }
        catch (RegexMatchTimeoutException) { return true; }
    }
}

public static class CloudBrainRoute
{
    /// <summary>The extra, explicit consent for FREE OpenRouter models (id ends ":free"; on / off; unset = off): OpenRouter itself does not log or train by
    /// default, but the serving provider's policy for free models is unknown.</summary>
    public const string FreeConsentKey = "cloud.openrouter.freeConsent";

    public static bool IsOn(string? v) => (v ?? "").Trim().ToLowerInvariant() is "on" or "true" or "1" or "yes";

    public static bool IsFreeModel(string? model) => model is not null && model.EndsWith(":free", StringComparison.OrdinalIgnoreCase);

    /// <summary>The cloud providers a turn may use, in preference order: the switched-on ones (<see cref="GatewayState.CloudOrder"/>), without a free OpenRouter
    /// model that has no consent. Empty = no cloud brain is set up.</summary>
    public static IReadOnlyList<string> UsableOrder(GatewayState state, bool freeConsent, string openRouterId)
    {
        var list = new List<string>();
        foreach (var id in state.CloudOrder)
        {
            if (string.Equals(id, openRouterId, StringComparison.OrdinalIgnoreCase) && IsFreeModel(state.Settings.Find(id)?.Model) && !freeConsent)
            {
                VAANI.Diagnostics.VaaniLog.Info("cloud.free_model_without_consent", new { provider = id });
                continue;
            }
            list.Add(id);
        }
        return list;
    }

    /// <summary>The delegate of a role that may use the cloud brain. <paramref name="freeConsent"/> = the extra consent for free OpenRouter models. A Private-looking
    /// prompt, no cloud provider switched on or no state = the local delegate unchanged (Vaani's own small brain answers through the failure ladder).</summary>
    public static Func<ModelRequest, CancellationToken, Task<string>> Delegate(ModelDelegates delegates, ModelRole role, Func<GatewayState?> state, string openRouterId,
        Func<bool>? freeConsent = null)
    {
        var local = delegates.For(role);
        return async (req, ct) =>
        {
            var s = state();
            if (s is null || s.CloudOrder.Count == 0) return await local(req, ct).ConfigureAwait(false);
            bool consent;
            try { consent = freeConsent?.Invoke() == true; } catch (Exception) { consent = false; }
            var order = UsableOrder(s, consent, openRouterId);
            if (order.Count == 0) return await local(req, ct).ConfigureAwait(false);
            if (CloudTurnPrivacy.IsPrivate(req.Prompt))
            {
                VAANI.Diagnostics.VaaniLog.Info("cloud.private_kept_local", new { provider = order[0] });
                VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("cloud", "private_kept_local");
                return await local(req, ct).ConfigureAwait(false);
            }
            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("cloud", order[0]);
            return await delegates.For(role, PrivacyClass.Normal, order)(req, ct).ConfigureAwait(false);
        };
    }

    /// <summary>The planner delegate (<see cref="Delegate"/> for <see cref="ModelRole.Planner"/>).</summary>
    public static Func<ModelRequest, CancellationToken, Task<string>> Planner(ModelDelegates delegates, Func<GatewayState?> state, string openRouterId, Func<bool>? freeConsent = null) =>
        Delegate(delegates, ModelRole.Planner, state, openRouterId, freeConsent);
}
