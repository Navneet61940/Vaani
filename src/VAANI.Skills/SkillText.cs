// What the person reads for each imported / failed zip, in their language (English / Hindi / Hinglish in Roman letters). Plain words, female
// first person, no internal codes.
using VAANI.Core.Models;

namespace VAANI.Skills;

public static class SkillText
{
    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.English => en, LanguageCode.Hindi => hi, _ => hg };

    public static string Imported(LanguageCode l, string pack, int skills) => L(l,
        $"Imported \"{pack}\" with {skills} skills.",
        $"\"{pack}\" जोड़ दिया, इसमें {skills} स्किल हैं।",
        $"\"{pack}\" jod diya, ismein {skills} skills hain.");

    public static string Upgraded(LanguageCode l, string pack, string from, string to, int skills) => L(l,
        $"Updated \"{pack}\" from version {Or(from)} to {Or(to)} ({skills} skills); your on/off choices are kept.",
        $"\"{pack}\" को वर्ज़न {Or(from)} से {Or(to)} कर दिया ({skills} स्किल); आपकी चालू/बंद सेटिंग वैसी ही है।",
        $"\"{pack}\" ko version {Or(from)} se {Or(to)} kar diya ({skills} skills); aapki on/off setting waisi hi hai.");

    public static string AlreadyThere(LanguageCode l, string pack) => L(l,
        $"\"{pack}\" is already imported at this version, so I left it as it is.",
        $"\"{pack}\" इसी वर्ज़न में पहले से है, इसलिए मैंने उसे वैसा ही छोड़ दिया।",
        $"\"{pack}\" isi version mein pehle se hai, isliye maine use waisa hi chhod diya.");

    public static string Renamed(LanguageCode l, string pack, string id) => L(l,
        $" A different pack already uses the name, so this one is \"{id}\".",
        $" यह नाम दूसरे पैक का है, इसलिए यह \"{id}\" नाम से जुड़ा।",
        $" Yeh naam doosre pack ka hai, isliye yeh \"{id}\" naam se juda.");

    public static string Failed(LanguageCode l, ImportFailure code, string detail) => code switch
    {
        ImportFailure.NotAZip => L(l, "This is not a zip file I can open, so nothing was added.", "यह ऐसी ज़िप फ़ाइल नहीं है जिसे मैं खोल सकूँ, इसलिए कुछ नहीं जोड़ा।", "Yeh aisi zip file nahi hai jise main khol sakun, isliye kuch nahi joda."),
        ImportFailure.Unsafe => L(l, $"The zip has an unsafe file ({detail}), so I added nothing from it.", $"ज़िप में एक असुरक्षित फ़ाइल है ({detail}), इसलिए मैंने इससे कुछ नहीं जोड़ा।", $"Zip mein ek unsafe file hai ({detail}), isliye maine isse kuch nahi joda."),
        ImportFailure.TooLarge => L(l, $"The zip is too large ({detail}), so nothing was added.", $"ज़िप बहुत बड़ी है ({detail}), इसलिए कुछ नहीं जोड़ा।", $"Zip bahut badi hai ({detail}), isliye kuch nahi joda."),
        ImportFailure.TooManyFiles => L(l, $"The zip has too many files ({detail}), so nothing was added.", $"ज़िप में बहुत ज़्यादा फ़ाइलें हैं ({detail}), इसलिए कुछ नहीं जोड़ा।", $"Zip mein bahut zyada files hain ({detail}), isliye kuch nahi joda."),
        ImportFailure.ZipBomb => L(l, "The zip expands far more than a real pack does (it looks like a zip bomb), so I stopped and added nothing.", "ज़िप खुलकर असली पैक से बहुत ज़्यादा बड़ी हो जाती है (ज़िप बम जैसी), इसलिए मैंने रोक दिया और कुछ नहीं जोड़ा।", "Zip khulkar asli pack se bahut zyada badi ho jaati hai (zip bomb jaisi), isliye maine rok diya aur kuch nahi joda."),
        ImportFailure.TooDeep => L(l, "The zip holds zips inside zips too deeply, so nothing was added.", "ज़िप के अंदर ज़िप बहुत गहराई तक है, इसलिए कुछ नहीं जोड़ा।", "Zip ke andar zip bahut gehrai tak hai, isliye kuch nahi joda."),
        ImportFailure.NoSkills => L(l, "I found no skill, command or agent with a name and a description in it, so nothing was added.", "इसमें नाम और विवरण वाली कोई स्किल, कमांड या एजेंट नहीं मिला, इसलिए कुछ नहीं जोड़ा।", "Ismein naam aur description wali koi skill, command ya agent nahi mila, isliye kuch nahi joda."),
        ImportFailure.OverCap => L(l, $"The skill library would go over its size limit ({detail}), so nothing was added. Remove a pack or raise the limit.", $"स्किल लाइब्रेरी अपनी सीमा से बड़ी हो जाती ({detail}), इसलिए कुछ नहीं जोड़ा। कोई पैक हटाइए या सीमा बढ़ाइए।", $"Skill library apni limit se badi ho jaati ({detail}), isliye kuch nahi joda. Koi pack hataiye ya limit badhaiye."),
        ImportFailure.Cancelled => L(l, "Stopped before it finished, so nothing of it was added.", "पूरा होने से पहले रुक गया, इसलिए इसमें से कुछ नहीं जोड़ा।", "Poora hone se pehle ruk gaya, isliye ismein se kuch nahi joda."),
        ImportFailure.NotFound => L(l, "I could not find this file or folder.", "मुझे यह फ़ाइल या फ़ोल्डर नहीं मिला।", "Mujhe yeh file ya folder nahi mila."),
        ImportFailure.OlderVersion => L(l, $"A newer version is already imported ({detail}), so I kept it.", $"इसका नया वर्ज़न पहले से है ({detail}), इसलिए मैंने वही रखा।", $"Iska naya version pehle se hai ({detail}), isliye maine wahi rakha."),
        _ => L(l, $"I could not read or write the files ({detail}), so nothing was added.", $"मैं फ़ाइलें पढ़/लिख नहीं पाई ({detail}), इसलिए कुछ नहीं जोड़ा।", $"Main files padh/likh nahi payi ({detail}), isliye kuch nahi joda."),
    };

    public static string NotASkillPackFolder(LanguageCode l) => L(l,
        "This is not a skill pack skills folder (it needs index.json and a packs folder).",
        "यह skill pack का स्किल फ़ोल्डर नहीं है (इसमें index.json और packs फ़ोल्डर होना चाहिए)।",
        "Yeh skill pack ka skills folder nahi hai (ismein index.json aur packs folder hona chahiye).");

    private static string Or(string v) => string.IsNullOrWhiteSpace(v) ? "?" : v;
}
