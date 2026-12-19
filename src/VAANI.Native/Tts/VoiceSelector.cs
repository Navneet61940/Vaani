using VAANI.Core.Models;

namespace VAANI.Native.Tts;

/// <summary>Pure voice selection by language. No silent fallback to another language.</summary>
public static class VoiceSelector
{
    public const string InstallHintTemplate =
        "Install the {0} voice: Windows Settings > Time & language > Speech > Manage voices > Add voices, then restart the app.";

    public static VoiceSelection Select(VoiceInventory inv, LanguageCode lang, string voiceName,
        HinglishVoicePolicy hinglish, bool textHasDevanagari = false)
    {
        string note = "";
        var effective = lang;
        if (lang == LanguageCode.Auto)
        {
            effective = textHasDevanagari ? LanguageCode.Hindi : LanguageCode.English;
            note = $"Auto language resolved to {effective} from the script of the text. ";
        }

        string[] wantedExact; string wantedPrimary; string label;
        switch (effective)
        {
            case LanguageCode.Hindi:
                wantedExact = new[] { "hi-IN" }; wantedPrimary = "hi"; label = "hi-IN (Hindi)"; break;
            case LanguageCode.Hinglish when hinglish == HinglishVoicePolicy.IndianEnglishVoice:
                wantedExact = new[] { "en-IN" }; wantedPrimary = ""; label = "en-IN (English, India)";
                note += "Hinglish request spoken with the Indian-English voice per setting HinglishVoicePolicy=IndianEnglishVoice. "; break;
            case LanguageCode.Hinglish:
                wantedExact = new[] { "hi-IN" }; wantedPrimary = "hi"; label = "hi-IN (Hindi)";
                note += "Hinglish request spoken with the Hindi voice per setting HinglishVoicePolicy=HindiVoice (Roman text is read by the Hindi voice as best it can). "; break;
            default:
                wantedExact = new[] { "en-IN", "en-US", "en-GB" }; wantedPrimary = "en"; label = "en-IN or another English voice"; break;
        }

        IEnumerable<VoiceInfo> pool = inv.Voices.Where(v =>
            wantedExact.Contains(v.LanguageTag, StringComparer.OrdinalIgnoreCase) ||
            (wantedPrimary.Length > 0 && v.PrimaryLanguage == wantedPrimary));

        bool named = !string.IsNullOrWhiteSpace(voiceName) && !voiceName.Equals("auto", StringComparison.OrdinalIgnoreCase);
        if (named)
        {
            var hit = pool.FirstOrDefault(v => v.Id.Equals(voiceName, StringComparison.OrdinalIgnoreCase) ||
                                               v.DisplayName.Contains(voiceName, StringComparison.OrdinalIgnoreCase));
            if (hit is null)
                return new VoiceSelection(null, label,
                    note + $"Voice '{voiceName}' is not installed for {label}. Installed: {inv.Describe()}.",
                    string.Format(InstallHintTemplate, label));
            return new VoiceSelection(hit, hit.LanguageTag, note + $"Voice chosen by name ({hit.DisplayName}). ", null);
        }

        // order: exact tag order, then OneCore before SAPI, then display name (stable)
        var best = pool
            .OrderBy(v => { int i = Array.FindIndex(wantedExact, t => t.Equals(v.LanguageTag, StringComparison.OrdinalIgnoreCase)); return i < 0 ? 99 : i; })
            .ThenBy(v => v.Gender.Equals("Female", StringComparison.OrdinalIgnoreCase) ? 0 : 1)   // Vaani is a woman: her own voice is a female one when the language has one
            .ThenBy(v => v.Engine)
            .ThenBy(v => v.DisplayName, StringComparer.Ordinal)
            .FirstOrDefault();
        if (best is null)
            return new VoiceSelection(null, label,
                note + $"No installed voice for {label}. Installed: {inv.Describe()}. No fallback to another language was made.",
                string.Format(InstallHintTemplate, label));
        if (effective == LanguageCode.English && !best.LanguageTag.Equals("en-IN", StringComparison.OrdinalIgnoreCase))
            note += $"No en-IN voice installed; using {best.LanguageTag} English voice. ";
        return new VoiceSelection(best, best.LanguageTag, note.Trim(), null);
    }
}
