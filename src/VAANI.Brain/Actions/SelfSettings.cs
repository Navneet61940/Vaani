// SELF SETTINGS (owner, Jarvis contract 2026-12-14 point 1: "no manual setup"): Vaani changes HER OWN settings through the audited catalogue
// actions settings_get / settings_set, over this explicit WHITELIST only. Every entry: the spoken name the planner uses, the real settings key
// (the same keys the Settings view and the engines read), the value kind with its allowed values, and the RISK:
//   Light = reversible and private (language, speech engine, wake word): she says what she changes and does it (Level 2);
//   Ask   = privacy / network / brain (the OpenRouter brain model, support mode, internet search,
//           the speech model file): she asks first (Level 3; a standing Level-3 grant covers it like any other Level-3 act).
// Anything not listed here is refused (unknown key), a value outside the kind is refused (bad value); no secret, key or password is ever
// a self setting. A path setting must stay inside the person's own profile folder. "previous" as the value = undo Vaani's last change of
// that setting. Startup-with-Windows is NOT here: no setting for it exists (the installer's Run key is the only switch), so it is not faked.
// Where Windows itself needs the person's click (microphone / camera privacy, sign-in options, default apps) she opens the exact ms-settings:
// page (WindowsSettingsPages), says the ONE click needed and re-checks; she never changes an OS consent herself.
using VAANI.Core.Models;

namespace VAANI.Brain.Actions;

public enum SelfSettingRisk { Light, Ask }

public enum SelfSettingKind
{
    /// <summary>One of <see cref="SelfSettingSpec.Choices"/> (aliases map onto them).</summary>
    Choice,
    /// <summary>On / off, stored as <see cref="SelfSettingSpec.OnValue"/> / <see cref="SelfSettingSpec.OffValue"/>.</summary>
    OnOff,
    /// <summary>A plain https address (no user name, path or query), or a loopback http address when <see cref="SelfSettingSpec.AllowLoopbackHttp"/>.</summary>
    Url,
    /// <summary>A file inside the person's profile folder (fully qualified, no "..", no network path) with the extension <see cref="SelfSettingSpec.Extension"/>.</summary>
    ProfileFile,
    /// <summary>FX 2026-12-14: an OpenRouter model id vendor/model[:tag] (lower case letters, digits, . _ -).</summary>
    ModelId,
}

/// <summary>One whitelisted setting. <see cref="Name"/> = what the planner says ("language"), <see cref="Key"/> = the stored key.</summary>
public sealed record SelfSettingSpec(string Name, string Key, SelfSettingKind Kind, SelfSettingRisk Risk, string En, string Hi, string Hg)
{
    public IReadOnlyList<string> Choices { get; init; } = Array.Empty<string>();
    public string OnValue { get; init; } = "on";
    public string OffValue { get; init; } = "off";
    public bool AllowLoopbackHttp { get; init; }
    public string Extension { get; init; } = "";
    /// <summary>The change takes effect at the next start of Vaani (said in the confirmation line).</summary>
    public bool NeedsRestart { get; init; }
    /// <summary>FX 2026-12-14: listed in the planner's system text (<see cref="SelfSettings.NameList"/>). False = a per-turn hint names it (the system text
    /// is at its 9,000-character budget).</summary>
    public bool InPlannerList { get; init; } = true;

    public string Label(LanguageCode l) => l switch { LanguageCode.English => En, LanguageCode.Hindi => Hi, _ => Hg };
}

/// <summary>A checked value: <see cref="Stored"/> is what is written; <see cref="Error"/> is the plain reason when refused.</summary>
public sealed record SelfSettingValue(bool Ok, string Stored, string? Error)
{
    public static SelfSettingValue Bad(string why) => new(false, "", why);
}

public static class SelfSettings
{
    /// <summary>Value that means "put back what it was before my last change".</summary>
    public const string Previous = "previous";

    private static readonly string[] Langs = { "hinglish", "hi", "en" };

    /// <summary>The whitelist, in the order settings_get lists it.</summary>
    public static IReadOnlyList<SelfSettingSpec> All { get; } = new List<SelfSettingSpec>
    {
        new("language", "conversation.language", SelfSettingKind.Choice, SelfSettingRisk.Light, "conversation language", "बातचीत की भाषा", "baat-cheet ki bhasha") { Choices = Langs },
        new("ui_language", "ui.language", SelfSettingKind.Choice, SelfSettingRisk.Light, "screen language", "स्क्रीन की भाषा", "screen ki bhasha") { Choices = Langs, NeedsRestart = true },
        new("voice", "voice.engine", SelfSettingKind.Choice, SelfSettingRisk.Light, "voice engine", "आवाज़ का इंजन", "awaaz ka engine") { Choices = new[] { "windows", "piper" } },
        new("stt", "stt.engine", SelfSettingKind.Choice, SelfSettingRisk.Light, "speech-to-text engine", "सुनने का इंजन", "sunne ka engine") { Choices = new[] { "whisper", "voicemic" } },
        new("wake_word", "voice.wakeWord.required", SelfSettingKind.OnOff, SelfSettingRisk.Light, "wake word always needed", "हर बार नाम ज़रूरी", "har baar naam zaroori"),
        new("support_mode", "diagnostics.supportMode.untilUtc", SelfSettingKind.OnOff, SelfSettingRisk.Ask, "support mode (detailed logs, 24 h)", "सपोर्ट मोड (24 घंटे विस्तृत लॉग)", "support mode (24 ghante detailed log)"),
        new("web", "research.web.enabled", SelfSettingKind.OnOff, SelfSettingRisk.Ask, "internet search without asking", "बिना पूछे इंटरनेट खोज", "bina poochhe internet search"),
        new("stt_model", "stt.model.path", SelfSettingKind.ProfileFile, SelfSettingRisk.Ask, "speech model file", "सुनने का मॉडल फ़ाइल", "sunne ka model file") { Extension = ".bin" },
        // FX 2026-12-14 (D): the OpenRouter brain model. A brain setting: Level 3,
        // she asks first. Not in the planner's system text (budget): a per-turn hint names them when the sentence is about a model / OpenRouter.
        new("cloud_model", "gateway.provider.openrouter.model", SelfSettingKind.ModelId, SelfSettingRisk.Ask, "OpenRouter brain model", "OpenRouter दिमाग़ का मॉडल", "OpenRouter dimaag ka model") { InPlannerList = false },
    };


    private static readonly Dictionary<string, SelfSettingSpec> ByName = All.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, SelfSettingSpec> ByKey = All.ToDictionary(s => s.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>The names for the planner line ("language|ui_language|..."): only the entries listed in the system text.</summary>
    public static string NameList => string.Join("|", All.Where(s => s.InPlannerList).Select(s => s.Name));

    private static readonly System.Text.RegularExpressions.Regex ModelIdRx = new(@"^[a-z0-9][a-z0-9._-]{0,63}/[a-z0-9][a-z0-9._-]{0,127}(:[a-z0-9._-]{1,32})?$",
        System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>True for vendor/model[:tag] (the OpenRouter id shape).</summary>
    public static bool IsModelId(string? v) => v is { Length: > 2 and <= 200 } && ModelIdRx.IsMatch(v);

    /// <summary>The entry for a spoken name or a stored key (case-insensitive, surrounding spaces / quotes ignored), or null = not whitelisted.</summary>
    public static SelfSettingSpec? Find(string? nameOrKey)
    {
        var n = (nameOrKey ?? "").Trim().Trim('"', '\'').Trim();
        if (n.Length == 0) return null;
        return ByName.TryGetValue(n, out var s) ? s : ByKey.TryGetValue(n, out var k) ? k : null;
    }

    /// <summary>Checks and normalises a value for <paramref name="spec"/>. <paramref name="profileDir"/> = the person's profile folder (path settings).
    /// Never throws. "previous" is NOT handled here (the handler resolves it to the remembered value first).</summary>
    public static SelfSettingValue Normalize(SelfSettingSpec spec, string? raw, string? profileDir = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var v = (raw ?? "").Trim().Trim('"', '\'').Trim();
        if (v.Length == 0) return SelfSettingValue.Bad("no value was given");
        if (v.Length > 400) return SelfSettingValue.Bad("the value is too long");
        if (v.Any(char.IsControl)) return SelfSettingValue.Bad("the value contains control characters");
        switch (spec.Kind)
        {
            case SelfSettingKind.Choice:
            {
                var c = ChoiceAlias(v.ToLowerInvariant());
                var hit = spec.Choices.FirstOrDefault(x => string.Equals(x, c, StringComparison.OrdinalIgnoreCase));
                return hit is null ? SelfSettingValue.Bad($"'{Clip(v)}' is not one of {string.Join(", ", spec.Choices)}") : new(true, hit, null);
            }
            case SelfSettingKind.OnOff:
            {
                var on = OnOff(v);
                return on is null ? SelfSettingValue.Bad($"'{Clip(v)}' is not on or off") : new(true, on.Value ? spec.OnValue : spec.OffValue, null);
            }
            case SelfSettingKind.Url:
            {
                if (!Uri.TryCreate(v, UriKind.Absolute, out var u)) return SelfSettingValue.Bad("not a web address");
                if (!string.IsNullOrEmpty(u.UserInfo)) return SelfSettingValue.Bad("an address with a user name is not allowed");
                if (u.Query.Length > 0 || u.Fragment.Length > 0 || u.AbsolutePath is not ("/" or "")) return SelfSettingValue.Bad("only a plain address (no path, no query) is allowed");
                var loop = u.IsLoopback;
                if (u.Scheme == Uri.UriSchemeHttps || (spec.AllowLoopbackHttp && loop && u.Scheme == Uri.UriSchemeHttp))
                    return new(true, u.GetLeftPart(UriPartial.Authority), null);
                return SelfSettingValue.Bad(spec.AllowLoopbackHttp ? "only https, or http on this computer (127.0.0.1)" : "only https addresses are allowed");
            }
            case SelfSettingKind.ProfileFile:
            {
                if (string.IsNullOrWhiteSpace(profileDir)) return SelfSettingValue.Bad("the profile folder is not known, so no path can be checked");
                if (v.StartsWith(@"\\", StringComparison.Ordinal) || v.StartsWith("//", StringComparison.Ordinal)) return SelfSettingValue.Bad("network paths are not allowed");
                if (v.Replace('/', '\\').Split('\\').Any(s => s == "..")) return SelfSettingValue.Bad("'..' is not allowed in a path");
                if (!Path.IsPathFullyQualified(v)) return SelfSettingValue.Bad("the path must be a full path such as C:\\Users\\name\\...");
                string full, root;
                try { full = Path.GetFullPath(v); root = Path.GetFullPath(profileDir).TrimEnd('\\') + "\\"; }
                catch (Exception) { return SelfSettingValue.Bad("the path is not valid"); }
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return SelfSettingValue.Bad("the path must be inside your own profile folder");
                if (spec.Extension.Length > 0 && !full.EndsWith(spec.Extension, StringComparison.OrdinalIgnoreCase)) return SelfSettingValue.Bad($"the file must end with {spec.Extension}");
                return new(true, full, null);
            }
            case SelfSettingKind.ModelId:
            {
                var id = v.ToLowerInvariant();
                return IsModelId(id) ? new(true, id, null) : SelfSettingValue.Bad($"'{Clip(v)}' is not a model id like vendor/model");
            }
            default:
                return SelfSettingValue.Bad("unknown setting kind");
        }
    }

    /// <summary>How a stored value is said back ("Hinglish", "on") in the person's language; empty = "not set".</summary>
    public static string Display(SelfSettingSpec spec, string? stored, LanguageCode l)
    {
        var v = (stored ?? "").Trim();
        if (spec.Kind == SelfSettingKind.OnOff)
        {
            // every on/off self setting is off when unset; support mode is on while its stored expiry parses (the store writes "" for off)
            var on = v.Length > 0 && (string.Equals(v, spec.OnValue, StringComparison.OrdinalIgnoreCase) || OnOff(v) == true
                || spec.Key == "diagnostics.supportMode.untilUtc" && SupportModeOn(v));
            return l switch { LanguageCode.English => on ? "on" : "off", LanguageCode.Hindi => on ? "चालू" : "बंद", _ => on ? "on" : "off" };
        }
        if (v.Length == 0) return l switch { LanguageCode.English => "not set (default)", LanguageCode.Hindi => "सेट नहीं (डिफ़ॉल्ट)", _ => "set nahi (default)" };
        if (spec.Kind == SelfSettingKind.Choice)
            return v.ToLowerInvariant() switch
            {
                "hinglish" => "Hinglish",
                "hi" => l == LanguageCode.Hindi ? "हिंदी" : "Hindi",
                "en" => l == LanguageCode.Hindi ? "अंग्रेज़ी" : "English",
                "whisper" => "Whisper",
                "voicemic" => "voicemic",
                _ => Clip(v),
            };
        return Clip(v, 120);
    }

    /// <summary>A stored support-mode value (an ISO expiry) counts as on while it parses; the store writes "" for off.</summary>
    private static bool SupportModeOn(string v) => DateTimeOffset.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out _);

    private static string ChoiceAlias(string v) => v switch
    {
        "hindi" or "हिंदी" or "हिन्दी" => "hi",
        "english" or "angrezi" or "अंग्रेज़ी" or "अंग्रेजी" => "en",
        "hinglish" or "roman hindi" => "hinglish",
        _ => v,
    };

    /// <summary>on / off words in the three languages; null = neither.</summary>
    public static bool? OnOff(string? v) => (v ?? "").Trim().ToLowerInvariant() switch
    {
        "on" or "true" or "yes" or "1" or "haan" or "chalu" or "enable" or "enabled" or "चालू" or "हाँ" => true,
        "off" or "false" or "no" or "0" or "nahi" or "band" or "disable" or "disabled" or "बंद" or "नहीं" => false,
        _ => null,
    };

    private static string Clip(string s, int max = 40) => s.Length <= max ? s : s[..max] + "...";
}

/// <summary>The Windows Settings pages Vaani may open for the ONE click Windows needs from the person (she never flips an OS consent herself).
/// Closed map: the page URI is a constant, never built from the person's words.</summary>
public sealed record SettingsPage(string Name, string Uri, string En, string Hi, string Hg, string ClickEn, string ClickHi, string ClickHg)
{
    public string Label(LanguageCode l) => l switch { LanguageCode.English => En, LanguageCode.Hindi => Hi, _ => Hg };
    public string Click(LanguageCode l) => l switch { LanguageCode.English => ClickEn, LanguageCode.Hindi => ClickHi, _ => ClickHg };
}

public static class WindowsSettingsPages
{
    public static IReadOnlyList<SettingsPage> All { get; } = new[]
    {
        new SettingsPage("microphone", "ms-settings:privacy-microphone", "Microphone privacy", "माइक्रोफ़ोन प्राइवेसी", "Microphone privacy",
            "switch on 'Microphone access' and 'Let desktop apps access your microphone'", "'Microphone access' और 'Let desktop apps access your microphone' को On कर दीजिए",
            "'Microphone access' aur 'Let desktop apps access your microphone' ko On kar dijiye"),
        new SettingsPage("camera", "ms-settings:privacy-webcam", "Camera privacy", "कैमरा प्राइवेसी", "Camera privacy",
            "switch on 'Camera access' and 'Let desktop apps access your camera'", "'Camera access' और 'Let desktop apps access your camera' को On कर दीजिए",
            "'Camera access' aur 'Let desktop apps access your camera' ko On kar dijiye"),
        new SettingsPage("signin", "ms-settings:signinoptions", "Sign-in options", "साइन-इन विकल्प", "Sign-in options",
            "choose the sign-in option you want there yourself (I never type a password or code)", "वहाँ अपना साइन-इन विकल्प खुद चुन लीजिए (मैं कभी पासवर्ड या कोड नहीं लिखती)",
            "wahan apna sign-in option khud chun lijiye (main kabhi password ya code nahi likhti)"),
        new SettingsPage("default_apps", "ms-settings:defaultapps", "Default apps", "डिफ़ॉल्ट ऐप्स", "Default apps",
            "pick the app you want as the default there", "वहाँ जो ऐप डिफ़ॉल्ट चाहिए उसे चुन लीजिए", "wahan jo app default chahiye use chun lijiye"),
        new SettingsPage("sound", "ms-settings:sound", "Sound", "साउंड", "Sound",
            "choose your microphone under 'Input'", "'Input' में अपना माइक्रोफ़ोन चुन लीजिए", "'Input' mein apna microphone chun lijiye"),
    };

    public static string NameList => string.Join("|", All.Select(p => p.Name));

    public static SettingsPage? Find(string? name)
    {
        var n = (name ?? "").Trim().Trim('"', '\'').Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        n = n switch { "mic" or "microphone_privacy" => "microphone", "webcam" or "camera_privacy" => "camera", "sign_in" or "login" => "signin", "defaultapps" => "default_apps", _ => n };
        return All.FirstOrDefault(p => p.Name == n);
    }
}

/// <summary>FX 2026-12-14 (acceptance run 3: "Open microphone settings" opened nothing): Vaani's OWN Settings pages (the Settings hub categories) that
/// open_settings_page may show. Closed map; the category id is a constant. Not listed in the planner's system text (it is at its budget): the
/// microphone target opens the Listen &amp; talk page next to the Windows page, the other names come from a per-turn hint.</summary>
public sealed record VaaniSettingsPage(string Name, string Category, string En, string Hi, string Hg)
{
    public string Label(LanguageCode l) => l switch { LanguageCode.English => En, LanguageCode.Hindi => Hi, _ => Hg };
}

public static class VaaniSettingsPages
{
    public static IReadOnlyList<VaaniSettingsPage> All { get; } = new[]
    {
        new VaaniSettingsPage("vaani_listen", "listen", "Listen & talk", "सुनना और बोलना", "Sunna aur bolna"),
        new VaaniSettingsPage("vaani_brain", "brain", "Brain & internet", "दिमाग़ और इंटरनेट", "Dimaag aur internet"),
        new VaaniSettingsPage("vaani_language", "basic", "Language & voice", "भाषा और आवाज़", "Bhasha aur awaaz"),
        new VaaniSettingsPage("vaani_look", "look", "Look", "रूप-रंग", "Roop-rang"),
        new VaaniSettingsPage("vaani_privacy", "privacy", "Privacy & permissions", "गोपनीयता और अनुमति", "Privacy aur permission"),
        new VaaniSettingsPage("vaani_skills", "skills", "Skills & plugins", "स्किल्स और प्लगइन", "Skills aur plugins"),
        new VaaniSettingsPage("vaani_support", "support", "Help & advanced", "मदद और उन्नत", "Madad aur advanced"),
        new VaaniSettingsPage("vaani", "home", "Settings", "सेटिंग्स", "Settings"),
    };

    public static string NameList => string.Join("|", All.Select(p => p.Name));

    /// <summary>The page for a name ("vaani_listen", "vaani listen", "vaani-settings"), or null. Windows page names are NOT matched here.</summary>
    public static VaaniSettingsPage? Find(string? name)
    {
        var n = (name ?? "").Trim().Trim('"', '\'').Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        n = n switch { "vaani_settings" or "my_settings" or "vaani_home" => "vaani", "vaani_mic" or "vaani_microphone" or "vaani_voice_input" => "vaani_listen", "vaani_internet" => "vaani_brain", _ => n };
        return All.FirstOrDefault(p => p.Name == n);
    }

    /// <summary>The Listen &amp; talk page (shown next to the Windows microphone page).</summary>
    public static VaaniSettingsPage Listen => All[0];
}

/// <summary>Shows one of Vaani's own Settings pages (a Settings hub category id). Implemented by the shell; true only after the page is really shown.</summary>
public interface IVaaniSettingsOpener
{
    bool Open(string category);
}

/// <summary>Opens a Windows Settings page (ms-settings: URI from <see cref="WindowsSettingsPages"/> only). Real: VAANI.Native; tests: a fake. Never throws.</summary>
public interface ISettingsPageOpener
{
    LaunchOutcome Open(string msSettingsUri);
}

/// <summary>Is the microphone usable by Vaani right now (Windows privacy consent on AND a capture device present)? Null = cannot tell. Never throws.</summary>
public interface IMicrophoneAccessProbe
{
    bool? IsAvailable();
}

/// <summary>One internet result: the page it came from and the text Vaani answers from.</summary>
public sealed record WebSource(string Title, string Url, string Text);

public enum WebLookupStatus { Found, NoResults, Failed }

public sealed record WebLookupResult(WebLookupStatus Status, IReadOnlyList<WebSource> Sources, string? Detail = null);

/// <summary>The internet rung (VAANI.Research web search + page read, through the SSRF-guarded client). Never throws except for cancellation.</summary>
public interface IWebLookup
{
    Task<WebLookupResult> LookupAsync(string query, CancellationToken ct);
}
