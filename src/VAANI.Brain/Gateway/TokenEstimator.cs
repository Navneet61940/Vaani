// Token estimate used for the ledger's pre-call budget check and when a provider reports no usage.
// Estimate rule (EstimateTokens: Devanagari ~1.4 chars/token,
// other ~3.2 chars/token, +8 framing per message). Behaviour kept intact.
namespace VAANI.Brain.Gateway;

public static class TokenEstimator
{
    public static int Estimate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;

        int devanagariChars = 0;
        int otherChars = 0;
        foreach (var ch in text)
        {
            if (ch >= 'ऀ' && ch <= 'ॿ') devanagariChars++;
            else otherChars++;
        }

        var est = (devanagariChars / 1.4) + (otherChars / 3.2) + 8;
        return (int)Math.Ceiling(est);
    }

    /// <summary>Estimated prompt tokens of a request (system + every message).</summary>
    public static int EstimatePrompt(GatewayRequest request)
    {
        var total = Estimate(request.System);
        foreach (var m in request.Messages) total += Estimate(m.Content);
        return total;
    }
}
