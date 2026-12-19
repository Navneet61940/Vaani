// Owner 2026-12-17 (plan section 5): the ALWAYS-ASK list of Live Mode. A step the loop is about to run is checked HERE; a risky one is never run from the loop: the loop
// stops, says what waits, and runs it only after the person's own spoken yes (confidence >= 0.80). This is a safety guard on the ACT (the control's name, the chord, the
// text about to be typed), never a router of the person's words: what the person WANTS is understood by the model. NonDestructiveGuard still runs on every step as well.
using System.Text.RegularExpressions;

namespace VAANI.Wiring.LiveMode;

public static partial class LiveRisk
{
    // whole-word names of controls that send, pay, buy, delete, install or confirm (English, Hindi, Hinglish). "Sender profile" / "Save draft" are NOT matches.
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(send|submit|pay|payment|pay\s+now|buy|buy\s+now|purchase|place\s+order|order|checkout|delete|remove|erase|discard|install|uninstall|format|reset|sign\s*out|log\s*out|confirm|post|publish|transfer|"
        + @"bhejo|bhej\s*do|bheje|bhejen|delete\s*karo|hatao|hata\s*do|mitao|mita\s*do|kharido|bhugtan|jama|install\s*karo|"
        + @"भेजें|भेजो|भेज\s*दो|भुगतान|खरीदें|खरीदो|हटाएं|हटाओ|मिटाएं|मिटाओ|इंस्टॉल|जमा\s*करें|पुष्टि)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RiskyName();

    // keys that send, close, quit, open Run or delete
    private static readonly HashSet<string> RiskyChords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ctrl+enter", "ctrl+shift+enter", "alt+f4", "win+r", "ctrl+shift+delete", "shift+delete", "delete", "del", "ctrl+shift+esc", "ctrl+alt+delete", "win+x", "alt+s", "ctrl+d",
    };

    // typed text that is a command line (NonDestructiveGuard blocks the worst of it; this keeps ANY command from being typed unattended)
    [GeneratedRegex(@"^\s*(cmd|powershell|pwsh|rm|del|rd|rmdir|format|shutdown|curl|wget|sudo|reg|net\s+user|sc|taskkill|schtasks|iex|invoke-)\b|&&|\|\s*(sh|bash|iex)\b|;\s*(rm|del)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommandLike();

    // secrets: a password / PIN / OTP / CVV / card number is never typed by the loop, whatever the model says in its "say" line (measured 2026-12-17: it typed "12345" while saying it could not)
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(pass\s*word|passwd|passcode|pass\s*phrase|pin|otp|cvv|cvc|card\s*number|secret\s*key|api\s*key|pasword|paswrd|पासवर्ड|पिन|ओटीपी|सीवीवी|कार्ड\s*नंबर)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretWords();

    /// <summary>null = the step may run inside the loop; otherwise a short reason (the control / key / text kind) the person must say yes to.</summary>
    public static string? Check(LiveStep step, string? itemText = null, IReadOnlyList<string>? personWords = null, string? focusedKind = null)
    {
        switch (step.Do)
        {
            case "click_named":
            case "click_item":
                var name = (step.Name ?? "").Length > 0 ? step.Name! : itemText ?? "";
                if (RiskyName().IsMatch(name)) return $"click \"{Trim(name)}\"";
                if (itemText is { Length: > 0 } && RiskyName().IsMatch(itemText)) return $"click \"{Trim(itemText)}\"";
                return null;
            case "hotkey":
                return RiskyChords.Contains((step.Chord ?? "").Replace(" ", "")) ? $"press {step.Chord}" : null;
            case "type":
                if (CommandLike().IsMatch(step.Text ?? "")) return "type a command line";
                if (string.Equals(focusedKind, "password", StringComparison.OrdinalIgnoreCase)) return "type into a password field";
                if (personWords is not null && personWords.Any(w => SecretWords().IsMatch(w))) return "type a password or secret";
                return null;
            default:
                return null;
        }
    }

    private static string Trim(string s) => s.Length <= 40 ? s : s[..40] + "...";
}
