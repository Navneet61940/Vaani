// Pure policy (no I/O) for one spoken sentence (wave 2, A3.1). Modelled on VAANI.Brain/Ears/PolicyEars.cs.
// Decides from a validated LanguagePacket (model or degraded rules) + the phonetic wake-name hit + the current language preference:
//   (a) AddressedToVaani (the wake decision): packet.Addressed == yes AND confidence >= AddressedThreshold AND the wake name was heard
//       (WakeNameMatcher). "unsure" never fires; "no" never fires; "yes" on a sentence without the name never fires (a model that claims a
//       name-free sentence is addressed is not trusted for waking: the wake word is what the owner says, so it must be present).
//   (b) SwitchApplied: packet.SwitchRequest != none AND confidence >= SwitchThreshold AND packet.Addressed != no (an order to someone else,
//       e.g. "beta hindi mein bolo" said to a child, does not change Vaani's language).
//   (c) ReplyLanguage: the applied switch; else the person's language setting (Hinglish when none is given). Owner decision 2026-12-13:
//       the reply language is never guessed from the sentence (no packet.Language, no VaaniLanguageDetector) - packet.Language is only
//       a description of what was said.
// A NaN / infinite confidence (only possible on a hand-built packet) counts as 0; an out-of-range enum counts as no / none. Never throws.
using System.Globalization;
using VAANI.Core.Models;

namespace VAANI.Core.Language;

/// <summary>What the policy decided for one sentence.</summary>
public sealed record LanguageDecision(
    bool AddressedToVaani,
    bool SwitchApplied,
    LanguageCode ReplyLanguage,
    LanguageCode? NewPreference,
    string By,
    string Reason);

public static class LanguagePolicy
{
    public const double AddressedThreshold = 0.75;
    public const double SwitchThreshold = 0.7;
    public const double LanguageThreshold = 0.5;

    public static LanguageDecision Decide(LanguagePacket? packet, WakeNameHit? nameHit, LanguageCode currentPreference, string? utterance)
    {
        try
        {
            return DecideCore(packet, nameHit ?? WakeNameHit.None, currentPreference, utterance);
        }
        catch (Exception)
        {
            // unreachable by construction; a defect here must never wake Vaani or change her language
            var lang = VaaniLanguage.OrDefault(currentPreference);
            return new LanguageDecision(false, false, lang, null, LanguageWire.By_None, "policy error: not addressed, no switch");
        }
    }

    private static LanguageDecision DecideCore(LanguagePacket? p, WakeNameHit hit, LanguageCode pref, string? utterance)
    {
        if (p is null)
        {
            return new LanguageDecision(false, false, VaaniLanguage.OrDefault(pref), null, LanguageWire.By_None, "no understanding: not addressed, no switch");
        }

        var c = double.IsFinite(p.Confidence) ? Math.Clamp(p.Confidence, 0, 1) : 0;
        var conf = c.ToString("0.00", CultureInfo.InvariantCulture);
        var by = p.By ?? LanguageWire.By_None;
        var reasons = new List<string>(3);

        // (a) wake / addressed
        bool addressed;
        if (!Enum.IsDefined(p.Addressed) || p.Addressed != VaaniAddressed.Yes)
        {
            addressed = false;
            reasons.Add(p.Addressed == VaaniAddressed.Unsure ? "unsure who the sentence is for: not addressed" : "not addressed to Vaani");
        }
        else if (c < AddressedThreshold)
        {
            addressed = false;
            reasons.Add($"addressed with confidence {conf} (< {AddressedThreshold.ToString(CultureInfo.InvariantCulture)}): not addressed");
        }
        else if (!hit.Found)
        {
            addressed = false;
            reasons.Add("addressed=yes but the wake name was not heard in the sentence: not addressed");
        }
        else
        {
            addressed = true;
            reasons.Add("addressed to Vaani by name");
        }

        // (b) switch
        var target = Enum.IsDefined(p.SwitchRequest) ? LanguageWire.ToCode(p.SwitchRequest) : null;
        var switchApplied = false;
        if (target is not null)
        {
            if (p.Addressed == VaaniAddressed.No) reasons.Add("switch request said to someone else: ignored");
            else if (c < SwitchThreshold) reasons.Add($"switch request with confidence {conf} (< {SwitchThreshold.ToString(CultureInfo.InvariantCulture)}): ignored");
            else { switchApplied = true; reasons.Add($"switch to {LanguageWire.Name(p.SwitchRequest)}"); }
        }

        // (c) reply language
        var reply = switchApplied ? target!.Value : VaaniLanguage.OrDefault(pref);

        return new LanguageDecision(addressed, switchApplied, reply, switchApplied ? reply : null, by, string.Join("; ", reasons));
    }
}
