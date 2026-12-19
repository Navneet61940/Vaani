namespace VAANI.Shell.Theme;

/// <summary>
/// UI strings of the avatar chooser (owner 2026-12-15; partial of UiText, merged lazily, see UiText.ExtensionTables).
/// Format: (Key, English, Hindi in Devanagari, Hinglish in Roman letters). Prefixes: avatar.chooser., hub.s.avatar_chooser.
/// Licence names, authors and permission values are NOT here: they are read from the model file and shown as the file states them.
/// </summary>
public static partial class UiText
{
    private static readonly (string Key, string En, string Hi, string Hinglish)[] AvatarChooserEntries =
    {
        // ---- the settings card (Settings > Look) ----
        ("hub.s.avatar_chooser.title", "Choose avatar", "अवतार चुनें", "Avatar chunein"),
        ("hub.s.avatar_chooser.help", "Pick how Vaani looks: her hologram or another model.", "चुनें कि वाणी कैसी दिखे: उसका होलोग्राम या कोई दूसरा मॉडल।",
            "Chunein ki Vaani kaisi dikhe: uska hologram ya koi doosra model."),
        ("hub.s.avatar_chooser.tip", "Select changes the look at once. The licence line is read from the model file itself.",
            "चुनें दबाते ही रूप बदल जाता है। लाइसेंस की पंक्ति मॉडल फ़ाइल से ही पढ़ी जाती है।",
            "Select dabate hi roop badal jata hai. Licence ki line model file se hi padhi jati hai."),
        ("hub.s.avatar_chooser.kw", "avatar look model hologram girl change chooser", "अवतार रूप मॉडल होलोग्राम लड़की बदलें", "avatar roop model hologram ladki badlo"),

        ("avatar.chooser.title", "Avatar", "अवतार", "Avatar"),
        ("avatar.chooser.intro", "Owner edition: these avatars come from the avatar catalogue. Licences are read from each model file.",
            "मालिक संस्करण: ये अवतार अवतार सूची से आते हैं। हर मॉडल फ़ाइल से उसका लाइसेंस पढ़ा जाता है।",
            "Owner edition: yeh avatars avatar list se aate hain. Har model file se uska licence padha jata hai."),
        ("avatar.chooser.intro.sale", "Avatars with a licence stated in their model file.", "वे अवतार जिनकी मॉडल फ़ाइल में लाइसेंस लिखा है।",
            "Woh avatars jinki model file mein licence likha hai."),
        ("avatar.chooser.refresh", "Check again", "फिर से जाँचें", "Phir se check karein"),

        // ---- the four owner entries (owner 2026-12-15) ----
        ("avatar.chooser.e.hologram.name", "Hologram + smoke girl", "होलोग्राम + धुएँ वाली लड़की", "Hologram + smoke wali ladki"),
        ("avatar.chooser.e.hologram.desc", "Vaani's default look: the translucent blue-violet hologram with glowing eyes, flowing hair and code rain. No model file is chosen; she uses the figure in her avatar folder.",
            "वाणी का अपना रूप: चमकती आँखों, लहराते बालों और कोड की बारिश वाला पारदर्शी नीला-बैंगनी होलोग्राम। कोई मॉडल फ़ाइल नहीं चुनी जाती; वह अपने अवतार फ़ोल्डर की आकृति लेती है।",
            "Vaani ka apna roop: chamakti aankhon, lehrate baalon aur code ki baarish wala transparent neela-baingani hologram. Koi model file nahi chuni jati; woh apne avatar folder ki figure leti hai."),
        ("avatar.chooser.e.vaani_blender.name", "Vaani (Blender)", "वाणी (ब्लेंडर)", "Vaani (Blender)"),
        ("avatar.chooser.e.vaani_blender.desc", "Vaani's own avatar, being made in Blender. It can be selected when its VRM file is finished.",
            "वाणी का अपना अवतार, जो ब्लेंडर में बन रहा है। इसकी VRM फ़ाइल पूरी होने पर इसे चुना जा सकेगा।",
            "Vaani ka apna avatar, jo Blender mein ban raha hai. Iski VRM file poori hone par ise chuna ja sakega."),
        ("avatar.chooser.e.anime_vrm.name", "Anime VRM", "एनीमे VRM", "Anime VRM"),
        ("avatar.chooser.e.anime_vrm.desc", "An anime-style VRM figure, drawn in Vaani's hologram look.",
            "एनीमे शैली की VRM आकृति, वाणी के होलोग्राम रूप में दिखती है।",
            "Anime style ki VRM figure, Vaani ke hologram roop mein dikhti hai."),
        ("avatar.chooser.e.alina_cc4.name", "Alina (CC4)", "अलीना (CC4)", "Alina (CC4)"),
        ("avatar.chooser.e.alina_cc4.desc", "A realistic Character Creator 4 figure. Licence unknown: owner demo only.",
            "कैरेक्टर क्रिएटर 4 की यथार्थ जैसी आकृति। लाइसेंस अज्ञात: सिर्फ़ मालिक के डेमो के लिए।",
            "Character Creator 4 ki realistic figure. Licence pata nahi: sirf owner ke demo ke liye."),

        // ---- licence line ----
        ("avatar.chooser.licence", "Licence: {0}", "लाइसेंस: {0}", "Licence: {0}"),
        ("avatar.chooser.licence.unknown", "unknown (the model file states none)", "अज्ञात (मॉडल फ़ाइल में कोई नहीं लिखा)", "pata nahi (model file mein koi nahi likha)"),
        ("avatar.chooser.licence.builtin", "Vaani's own built-in look (no model file)", "वाणी का अपना बना-बनाया रूप (कोई मॉडल फ़ाइल नहीं)", "Vaani ka apna built-in roop (koi model file nahi)"),
        ("avatar.chooser.licence.unnamed", "licence without a name", "बिना नाम का लाइसेंस", "bina naam ka licence"),
        ("avatar.chooser.licence.by", "by {0}", "निर्माता {0}", "banane wale {0}"),
        ("avatar.chooser.perm.commercial", "commercial use: {0}", "व्यावसायिक उपयोग: {0}", "commercial use: {0}"),
        ("avatar.chooser.perm.modification", "changes: {0}", "बदलाव: {0}", "badlaav: {0}"),
        ("avatar.chooser.perm.redistribution", "sharing the file: {0}", "फ़ाइल आगे देना: {0}", "file aage dena: {0}"),
        ("avatar.chooser.perm.credit", "credit: {0}", "श्रेय: {0}", "credit: {0}"),
        ("avatar.chooser.modelname", "Model name in the file: {0}", "फ़ाइल में मॉडल का नाम: {0}", "File mein model ka naam: {0}"),

        // ---- availability ----
        ("avatar.chooser.avail.default", "Ready (Vaani's default)", "तैयार (वाणी का अपना रूप)", "Taiyaar (Vaani ka apna roop)"),
        ("avatar.chooser.avail.ready", "Ready", "तैयार", "Taiyaar"),
        ("avatar.chooser.avail.clay", "Ready, but no figure is in the avatar folder: the plain clay bust shows",
            "तैयार, पर अवतार फ़ोल्डर में कोई आकृति नहीं: सादी मिट्टी की प्रतिमा दिखेगी",
            "Taiyaar, par avatar folder mein koi figure nahi: saadi clay bust dikhegi"),
        ("avatar.chooser.avail.notbuilt", "Not built yet: its VRM file is not there yet", "अभी बना नहीं: इसकी VRM फ़ाइल अभी नहीं है",
            "Abhi bana nahi: iski VRM file abhi nahi hai"),
        ("avatar.chooser.avail.missing", "File not found: {0}", "फ़ाइल नहीं मिली: {0}", "File nahi mili: {0}"),
        ("avatar.chooser.avail.convert", "Not loadable yet: {0} format, needs conversion to VRM (Vaani loads VRM only)",
            "अभी लोड नहीं हो सकता: {0} मॉडल है, इसे VRM में बदलना होगा (वाणी सिर्फ़ VRM लोड करती है)",
            "Abhi load nahi ho sakta: {0} model hai, ise VRM mein badalna hoga (Vaani sirf VRM load karti hai)"),
        ("avatar.chooser.avail.unusable", "Cannot be used: {0}", "इस्तेमाल नहीं हो सकता: {0}", "Use nahi ho sakta: {0}"),

        // ---- buttons and status ----
        ("avatar.chooser.select", "Select", "चुनें", "Chunein"),
        ("avatar.chooser.inuse", "In use", "इस्तेमाल में", "Chal raha hai"),
        ("avatar.chooser.select.automation", "Select avatar {0}", "अवतार {0} चुनें", "Avatar {0} chunein"),
        ("avatar.chooser.status.live", "{0} selected: showing now.", "{0} चुना गया: अभी दिख रहा है।", "{0} chun liya: abhi dikh raha hai."),
        ("avatar.chooser.status.restart", "{0} selected and saved: it shows after Vaani restarts (no avatar renderer is running now).",
            "{0} चुना और सहेजा गया: वाणी के दोबारा शुरू होने पर दिखेगा (अभी कोई अवतार रेंडरर नहीं चल रहा)।",
            "{0} chun ke save kiya: Vaani dobara shuru hone par dikhega (abhi koi avatar renderer nahi chal raha)."),
        ("avatar.chooser.status.cannot", "{0} cannot be selected: {1}", "{0} नहीं चुना जा सकता: {1}", "{0} nahi chuna ja sakta: {1}"),
        ("avatar.chooser.status.failed", "{0} was not selected: {1}", "{0} नहीं चुना गया: {1}", "{0} nahi chuna gaya: {1}"),
        ("avatar.chooser.catalogue.fail", "The avatar list cannot be read: {0}", "अवतार सूची पढ़ी नहीं जा सकी: {0}", "Avatar list padhi nahi ja saki: {0}"),
        ("avatar.chooser.override.fail", "Your avatar list file was not used ({0}); the default list is shown.",
            "आपकी अवतार सूची फ़ाइल इस्तेमाल नहीं हुई ({0}); पहले से तय सूची दिख रही है।",
            "Aapki avatar list file use nahi hui ({0}); default list dikh rahi hai."),
    };
}
