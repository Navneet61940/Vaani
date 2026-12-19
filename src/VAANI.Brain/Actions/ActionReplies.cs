// Every sentence the device action handlers and the fast path say, in English, Hindi (Devanagari) and Hinglish (Roman). Rules (owner 2026-12-13/14):
// Vaani speaks of herself in the FEMININE first person ("khol rahi hoon", "nahi khol sakti", "badal payi"); short, natural, varied
// (a line is never repeated twice in a row for the same situation); never "As an AI"; when something cannot be done the sentence says
// exactly what is missing (no battery, app not found, folder missing, no speaker) and never pretends. Numbers stay digits on screen.
// (Kept from the stopped reflex-lane work of 2026-12-14; the app lines now name ANY installed app, not a closed list.)
using System.Collections.Concurrent;
using VAANI.Core.Models;

namespace VAANI.Brain.Actions;

public static class ActionReplies
{
    // ---------------------------------------------------------------- variety

    private static readonly ConcurrentDictionary<string, int> Turn = new(StringComparer.Ordinal);

    /// <summary>The next line of a set: round-robin per situation, so the same line is never said twice in a row.</summary>
    private static string Next(string key, string[] lines)
    {
        if (lines.Length == 1) return lines[0];
        var n = Turn.AddOrUpdate(key, 0, (_, v) => v + 1);
        return lines[n % lines.Length];
    }

    private static string[] Of(LanguageCode l, string[] en, string[] hi, string[] hg) => l switch
    {
        LanguageCode.English => en,
        LanguageCode.Hindi => hi,
        _ => hg,
    };

    private static string Pick(string key, LanguageCode l, string[] en, string[] hi, string[] hg) => Next(key + "/" + l, Of(l, en, hi, hg));

    // ---------------------------------------------------------------- names

    public static string FolderName(KnownFolderId f, LanguageCode l) => l == LanguageCode.Hindi
        ? f switch
        {
            KnownFolderId.Downloads => "डाउनलोड्स", KnownFolderId.Documents => "डॉक्यूमेंट्स", KnownFolderId.Desktop => "डेस्कटॉप",
            KnownFolderId.Pictures => "पिक्चर्स", KnownFolderId.Music => "म्यूज़िक", _ => "वीडियोज़",
        }
        : f.ToString();

    /// <summary>"A, B or C" in the person's language.</summary>
    public static string OrList(IReadOnlyList<string> names, LanguageCode l)
    {
        if (names.Count == 0) return "";
        if (names.Count == 1) return names[0];
        var or = l switch { LanguageCode.English => " or ", LanguageCode.Hindi => " या ", _ => " ya " };
        return string.Join(", ", names.Take(names.Count - 1)) + or + names[^1];
    }

    // ---------------------------------------------------------------- battery

    public static string Battery(LanguageCode l, PowerReading? p)
    {
        if (p is null)
            return Pick("bat.none", l, new[] { "I could not read the battery from Windows right now." },
                new[] { "मैं अभी Windows से बैटरी की जानकारी नहीं पढ़ पाई।" },
                new[] { "Main abhi Windows se battery ki jaankari nahi padh payi." });
        if (!p.HasBattery)
            return Pick("bat.desktop", l, new[] { "This computer has no battery; it runs on mains power, so there is no battery level to tell." },
                new[] { "इस कंप्यूटर में बैटरी नहीं है, यह सीधे बिजली से चलता है, इसलिए बताने को बैटरी का कोई लेवल नहीं है।" },
                new[] { "Is computer mein battery nahi hai, yeh seedhe bijli se chalta hai, isliye batane ko battery ka koi level nahi hai." });
        if (p.Percent is not { } pc)
            return Pick("bat.unknown", l, new[] { "There is a battery, but Windows does not report its level right now." },
                new[] { "बैटरी तो है, पर Windows अभी उसका लेवल नहीं बता रहा।" },
                new[] { "Battery to hai, par Windows abhi uska level nahi bata raha." });
        if (p.Charging == true)
            return Pick("bat.charging", l,
                new[] { $"Battery is at {pc} percent and charging.", $"{pc} percent, and it is charging." },
                new[] { $"बैटरी {pc} प्रतिशत है और चार्ज हो रही है।", $"अभी {pc} प्रतिशत बैटरी है, चार्जिंग चालू है।" },
                new[] { $"Battery {pc} percent hai aur charge ho rahi hai.", $"Abhi {pc} percent battery hai, charging chalu hai." });
        if (p.PluggedIn == true)
            return Pick("bat.plugged", l,
                new[] { $"Battery is at {pc} percent; the charger is plugged in but it is not charging right now." },
                new[] { $"बैटरी {pc} प्रतिशत है; चार्जर लगा है, पर अभी चार्ज नहीं हो रही।" },
                new[] { $"Battery {pc} percent hai; charger laga hai, par abhi charge nahi ho rahi." });
        if (p.PluggedIn == false)
            return Pick("bat.onbattery", l,
                new[] { $"Battery is at {pc} percent, running on battery.", $"{pc} percent left; the charger is not plugged in." },
                new[] { $"बैटरी {pc} प्रतिशत बची है, चार्जर नहीं लगा है।", $"अभी {pc} प्रतिशत बैटरी बची है, कंप्यूटर बैटरी पर चल रहा है।" },
                new[] { $"Battery {pc} percent bachi hai, charger nahi laga hai.", $"Abhi {pc} percent battery bachi hai, computer battery par chal raha hai." });
        return Pick("bat.level", l, new[] { $"Battery is at {pc} percent." }, new[] { $"बैटरी {pc} प्रतिशत है।" }, new[] { $"Battery {pc} percent hai." });
    }

    // ---------------------------------------------------------------- volume

    public static string NoSpeaker(LanguageCode l) => Pick("vol.nodevice", l,
        new[] { "I could not find a speaker or sound device on this computer, so I could not read or change the volume." },
        new[] { "मुझे इस कंप्यूटर पर कोई स्पीकर या साउंड डिवाइस नहीं मिला, इसलिए मैं वॉल्यूम न पढ़ पाई, न बदल पाई।" },
        new[] { "Mujhe is computer par koi speaker ya sound device nahi mila, isliye main volume na padh payi, na badal payi." });

    public static string VolumeIs(LanguageCode l, VolumeReading v) => v.Muted
        ? Pick("vol.get.muted", l, new[] { $"Sound is muted right now; the volume is set to {v.Level} percent." },
            new[] { $"अभी आवाज़ म्यूट है; वॉल्यूम {v.Level} प्रतिशत पर है।" },
            new[] { $"Abhi awaaz mute hai; volume {v.Level} percent par hai." })
        : Pick("vol.get", l, new[] { $"The volume is at {v.Level} percent.", $"Volume is {v.Level} percent right now." },
            new[] { $"वॉल्यूम अभी {v.Level} प्रतिशत है।", $"अभी वॉल्यूम {v.Level} प्रतिशत पर है।" },
            new[] { $"Volume abhi {v.Level} percent hai.", $"Abhi volume {v.Level} percent par hai." });

    public static string VolumeSet(LanguageCode l, int level) => Pick("vol.set", l,
        new[] { $"Volume set to {level} percent.", $"Done, the volume is at {level} percent now." },
        new[] { $"वॉल्यूम {level} प्रतिशत कर दिया।", $"ठीक है, अब वॉल्यूम {level} प्रतिशत पर है।" },
        new[] { $"Volume {level} percent kar diya.", $"Theek hai, ab volume {level} percent par hai." });

    public static string VolumeUp(LanguageCode l, int level) => Pick("vol.up", l,
        new[] { $"Turned it up, the volume is {level} percent now.", $"A little louder: {level} percent." },
        new[] { $"वॉल्यूम बढ़ा दिया, अब {level} प्रतिशत है।", $"थोड़ी आवाज़ बढ़ा दी, अब {level} प्रतिशत।" },
        new[] { $"Volume badha diya, ab {level} percent hai.", $"Thodi awaaz badha di, ab {level} percent." });

    public static string VolumeDown(LanguageCode l, int level) => Pick("vol.down", l,
        new[] { $"Turned it down, the volume is {level} percent now.", $"A little softer: {level} percent." },
        new[] { $"वॉल्यूम कम कर दिया, अब {level} प्रतिशत है।", $"थोड़ी आवाज़ कम कर दी, अब {level} प्रतिशत।" },
        new[] { $"Volume kam kar diya, ab {level} percent hai.", $"Thodi awaaz kam kar di, ab {level} percent." });

    public static string VolumeAtMax(LanguageCode l) => Pick("vol.max", l, new[] { "The volume is already at 100 percent." },
        new[] { "वॉल्यूम पहले से ही 100 प्रतिशत पर है।" }, new[] { "Volume pehle se hi 100 percent par hai." });

    public static string VolumeAtZero(LanguageCode l) => Pick("vol.zero", l, new[] { "The volume is already at zero." },
        new[] { "वॉल्यूम पहले से ही शून्य पर है।" }, new[] { "Volume pehle se hi zero par hai." });

    public static string Muted(LanguageCode l) => Pick("vol.mute", l,
        new[] { "Muted.", "Okay, the sound is muted." },
        new[] { "आवाज़ म्यूट कर दी।", "ठीक है, म्यूट कर दिया।" },
        new[] { "Awaaz mute kar di.", "Theek hai, mute kar diya." });

    public static string Unmuted(LanguageCode l, int level) => Pick("vol.unmute", l,
        new[] { $"Sound is back on, at {level} percent." },
        new[] { $"आवाज़ वापस चालू कर दी, वॉल्यूम {level} प्रतिशत है।" },
        new[] { $"Awaaz wapas chalu kar di, volume {level} percent hai." });

    public static string VolumeFailed(LanguageCode l) => Pick("vol.failed", l,
        new[] { "I tried, but Windows did not let me change the volume." },
        new[] { "मैंने कोशिश की, पर Windows ने वॉल्यूम बदलने नहीं दिया।" },
        new[] { "Maine koshish ki, par Windows ne volume badalne nahi diya." });

    // ---------------------------------------------------------------- open folder

    public static string OpeningFolder(LanguageCode l, string name) => Pick("open.folder", l,
        new[] { $"Opening your {name} folder.", $"Sure, opening {name}.", $"Here is the {name} folder." },
        new[] { $"{name} फ़ोल्डर खोल रही हूँ।", $"जी, {name} फ़ोल्डर खोल रही हूँ।", $"ठीक है, {name} खोल रही हूँ।" },
        new[] { $"{name} folder khol rahi hoon.", $"Ji, {name} folder khol rahi hoon.", $"Theek hai, {name} khol rahi hoon." });

    public static string FolderMissing(LanguageCode l, string name) => Pick("open.folder.missing", l,
        new[] { $"I could not find a folder called {name} on this computer, so I did not open anything." },
        new[] { $"मुझे इस कंप्यूटर पर {name} नाम का फ़ोल्डर नहीं मिला, इसलिए मैंने कुछ नहीं खोला।" },
        new[] { $"Mujhe is computer par {name} naam ka folder nahi mila, isliye maine kuch nahi khola." });

    public static string FolderRefused(LanguageCode l, string reason) => Pick("open.folder.refused", l,
        new[] { $"I did not open that folder: {reason}." },
        new[] { $"मैंने वह फ़ोल्डर नहीं खोला: {reason}।" },
        new[] { $"Maine woh folder nahi khola: {reason}." });

    // ---------------------------------------------------------------- open app

    public static string OpeningApp(LanguageCode l, string app) => Pick("open.app", l,
        new[] { $"Opening {app}.", $"Sure, opening {app}.", $"Starting {app} now." },
        new[] { $"{app} खोल रही हूँ।", $"जी, {app} खोल रही हूँ।", $"ठीक है, {app} चला रही हूँ।" },
        new[] { $"{app} khol rahi hoon.", $"Ji, {app} khol rahi hoon.", $"Theek hai, {app} chala rahi hoon." });

    /// <summary>The app was not found; <paramref name="suggestions"/> (installed apps with a similar name) are offered as ONE question.</summary>
    public static string AppNotFound(LanguageCode l, string asked, IReadOnlyList<string> suggestions)
    {
        if (suggestions.Count == 0)
            return Pick("open.app.missing", l, new[] { $"I could not find an app called {asked} on this computer, so I did not open anything." },
                new[] { $"मुझे इस कंप्यूटर पर {asked} नाम का कोई ऐप नहीं मिला, इसलिए मैंने कुछ नहीं खोला।" },
                new[] { $"Mujhe is computer par {asked} naam ka koi app nahi mila, isliye maine kuch nahi khola." });
        var or = OrList(suggestions, l);
        return Pick("open.app.suggest", l, new[] { $"I could not find {asked}. Did you mean {or}?" },
            new[] { $"मुझे {asked} नहीं मिला। क्या आपका मतलब {or} था?" },
            new[] { $"Mujhe {asked} nahi mila. Kya aapka matlab {or} tha?" });
    }

    /// <summary>The confirmation question for a name that only looks like an installed app.</summary>
    public static string DidYouMeanApp(LanguageCode l, string asked, string app) => Pick("open.app.didyoumean", l,
        new[] { $"I did not find {asked}, but {app} is installed. Shall I open {app}?" },
        new[] { $"मुझे {asked} नहीं मिला, पर {app} इंस्टॉल है। क्या मैं {app} खोल दूँ?" },
        new[] { $"Mujhe {asked} nahi mila, par {app} install hai. {app} khol doon?" });

    public static string OpenFailed(LanguageCode l, string what) => Pick("open.failed", l,
        new[] { $"I tried to open {what}, but Windows did not start it." },
        new[] { $"मैंने {what} खोलने की कोशिश की, पर Windows ने उसे शुरू नहीं किया।" },
        new[] { $"Maine {what} kholne ki koshish ki, par Windows ne use shuru nahi kiya." });

    // ---------------------------------------------------------------- open website

    public static string OpeningSite(LanguageCode l, string host) => Pick("open.web", l,
        new[] { $"Opening {host} in your browser.", $"Sure, opening {host}." },
        new[] { $"{host} ब्राउज़र में खोल रही हूँ।", $"जी, {host} खोल रही हूँ।" },
        new[] { $"{host} browser mein khol rahi hoon.", $"Ji, {host} khol rahi hoon." });

    public static string SiteRefused(LanguageCode l, string reason) => Pick("open.web.refused", l,
        new[] { $"I did not open that address: {reason}." },
        new[] { $"मैंने वह पता नहीं खोला: {reason}।" },
        new[] { $"Maine woh address nahi khola: {reason}." });

    // ---------------------------------------------------------------- general

    public static string NotConnected(LanguageCode l) => Pick("device.none", l,
        new[] { "I can't do that on this computer: this control is not connected." },
        new[] { "मैं इस कंप्यूटर पर यह नहीं कर सकती: यह कंट्रोल जुड़ा नहीं है।" },
        new[] { "Main is computer par yeh nahi kar sakti: yeh control juda nahi hai." });

    /// <summary>Every fixed template in every language with sample values (for the feminine-voice and wording tests).</summary>
    public static IEnumerable<string> AllSamples()
    {
        foreach (var l in new[] { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish })
            for (var round = 0; round < 3; round++)   // three rounds: every variant of a 3-line set
            {
                yield return Battery(l, null);
                yield return Battery(l, new PowerReading(false, null, true, null));
                yield return Battery(l, new PowerReading(true, null, null, null));
                yield return Battery(l, new PowerReading(true, 80, true, true));
                yield return Battery(l, new PowerReading(true, 100, true, false));
                yield return Battery(l, new PowerReading(true, 40, false, false));
                yield return Battery(l, new PowerReading(true, 40, null, null));
                yield return NoSpeaker(l);
                yield return VolumeIs(l, new VolumeReading(30, false));
                yield return VolumeIs(l, new VolumeReading(30, true));
                yield return VolumeSet(l, 50);
                yield return VolumeUp(l, 60);
                yield return VolumeDown(l, 40);
                yield return VolumeAtMax(l);
                yield return VolumeAtZero(l);
                yield return Muted(l);
                yield return Unmuted(l, 50);
                yield return VolumeFailed(l);
                foreach (var f in Enum.GetValues<KnownFolderId>()) { yield return OpeningFolder(l, FolderName(f, l)); yield return FolderMissing(l, FolderName(f, l)); }
                yield return FolderRefused(l, "network paths are not opened");
                yield return OpeningApp(l, "Notepad");
                yield return AppNotFound(l, "Fotoshop", Array.Empty<string>());
                yield return AppNotFound(l, "Fotoshop", new[] { "Photos", "Paint" });
                yield return DidYouMeanApp(l, "crome", "Google Chrome");
                yield return OpenFailed(l, "Notepad");
                yield return OpeningSite(l, "youtube.com");
                yield return SiteRefused(l, "only https web addresses are opened");
                yield return NotConnected(l);
            }
    }
}
