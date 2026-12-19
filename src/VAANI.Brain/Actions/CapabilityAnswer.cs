// "What can you do?" answered WITHOUT any brain, from the REAL action catalogue (owner report 2026-12-15). Only the actions that have a handler
// in THIS runtime are named (the runtime passes its handler names; a sale build has no self-update handler, so it is never named); every
// item says plainly when it asks first. Nothing here is a promise beyond the catalogue: the list is grouped, short, and in the person's
// language (English / Hindi in Devanagari / Hinglish in Roman), female first person, and says openly that she is an AI.
using VAANI.Core.Models;

namespace VAANI.Brain.Actions;

public static class CapabilityAnswer
{
    /// <summary>The stop orders are part of the executor itself (never a separate handler): always available.</summary>
    public static readonly IReadOnlyList<string> BuiltIn = new[] { "stop_speech", "stop_all", "cancel_one" };

    private sealed record Item(string[] Actions, string En, string Hi, string Hg);
    private sealed record Group(string En, string Hi, string Hg, Item[] Items);

    private static readonly Group[] Groups =
    {
        new("On this PC", "इस PC पर", "Is PC par", new Item[]
        {
            new(new[] { "get_time", "get_date", "get_battery", "get_volume" }, "tell the time, date, battery and volume", "समय, तारीख, बैटरी और वॉल्यूम बताना", "time, date, battery aur volume batana"),
            new(new[] { "volume_set", "volume_up", "volume_down", "volume_mute", "volume_unmute" }, "change or mute the volume", "वॉल्यूम बदलना या म्यूट करना", "volume badalna ya mute karna"),
            new(new[] { "open_app", "open_folder", "open_file", "open_website" }, "open apps, folders, files and websites", "ऐप, फ़ोल्डर, फ़ाइलें और वेबसाइट खोलना", "apps, folders, files aur websites kholna"),
            new(new[] { "list_folder" }, "list the files in your Desktop, Downloads or Documents", "आपके Desktop, Downloads या Documents की फ़ाइलें गिनाना", "aapke Desktop, Downloads ya Documents ki files batana"),
            new(new[] { "work_history" }, "remember the last 10 days of what I did and what you asked, and find it by keyword, title or type", "पिछले 10 दिनों में मैंने क्या किया और आपने क्या कहा, यह याद रखना और कीवर्ड, टाइटल या टाइप से ढूँढना", "pichhle 10 dinon mein maine kya kiya aur aapne kya kaha, yaad rakhna aur keyword, title ya type se dhoondhna"),
            new(new[] { "organize_folder" }, "sort a messy folder into folders by type (I ask first, delete nothing, and can undo it)", "बिखरे फ़ोल्डर को प्रकार के हिसाब से छाँटना (पहले पूछती हूँ, कुछ मिटाती नहीं, वापस भी कर सकती हूँ)", "bikhre folder ko type ke hisaab se chhantna (pehle poochti hoon, kuch mitati nahi, wapas bhi kar sakti hoon)"),
            new(new[] { "system_status" }, "check how busy your PC is: CPU, memory, disks and what is using them", "PC कितना व्यस्त है यह जाँचना: CPU, मेमोरी, डिस्क और कौन क्या खा रहा है", "PC kitna busy hai check karna: CPU, memory, disks aur kaun kya kha raha hai"),
            new(new[] { "open_settings_page" }, "open the right Windows settings page for you", "आपके लिए सही Windows सेटिंग पेज खोलना", "aapke liye sahi Windows settings page kholna"),
            new(new[] { "os_find", "os_do", "os_troubleshoot" }, "explain or do Windows tasks and check PC problems", "Windows के काम समझाना या करना और PC की गड़बड़ जाँचना", "Windows ke kaam samjhana ya karna aur PC ki gadbad check karna"),
        }),
        new("Reading and finding", "पढ़ना और ढूँढना", "Padhna aur dhoondhna", new Item[]
        {
            new(new[] { "read_document" }, "read any file or folder here and answer from it", "यहाँ की कोई भी फ़ाइल या फ़ोल्डर पढ़कर उससे जवाब देना", "yahan ki koi bhi file ya folder padh kar usse jawab dena"),
            new(new[] { "read_aloud" }, "read a document or the screen aloud", "डॉक्यूमेंट या स्क्रीन पढ़कर सुनाना", "document ya screen padh kar sunana"),
            new(new[] { "screen_explain" }, "explain what is on your screen", "आपकी स्क्रीन पर जो है उसे समझाना", "aapki screen par jo hai use samjhana"),
            new(new[] { "web_search" }, "search the internet and name the source", "इंटरनेट पर ढूँढकर स्रोत बताना", "internet par dhoondh kar source batana"),
        }),
        new("Making and changing", "बनाना और बदलना", "Banana aur badalna", new Item[]
        {
            new(new[] { "create_document" }, "write a new document (docx, xlsx, csv, pdf)", "नया डॉक्यूमेंट बनाना (docx, xlsx, csv, pdf)", "naya document banana (docx, xlsx, csv, pdf)"),
            new(new[] { "repo_fix" }, "change and test code in a folder you name", "आपके बताए फ़ोल्डर में कोड बदलना और टेस्ट करना", "aapke bataye folder mein code badalna aur test karna"),
            new(new[] { "preview_show", "preview_hide" }, "show a live preview window while code changes", "कोड बदलते समय लाइव प्रीव्यू विंडो दिखाना", "code badalte waqt live preview window dikhana"),
            new(new[] { "run_sandbox" }, "run a command in an isolated sandbox", "अलग सैंडबॉक्स में कमांड चलाना", "alag sandbox mein command chalana"),
            new(new[] { "add_file_reader" }, "write a reader for a new file type", "नई तरह की फ़ाइल के लिए रीडर बनाना", "nayi tarah ki file ke liye reader banana"),
            new(new[] { "web_form_task" }, "fill a web form in your browser", "आपके ब्राउज़र में वेब फ़ॉर्म भरना", "aapke browser mein web form bharna"),
        }),
        new("Screen and mail", "स्क्रीन और मेल", "Screen aur mail", new Item[]
        {
            new(new[] { "screenshot_save" }, "take a screenshot", "स्क्रीनशॉट लेना", "screenshot lena"),
            new(new[] { "compose_email", "send_email" }, "write or send an Outlook mail", "Outlook से मेल लिखना या भेजना", "Outlook se mail likhna ya bhejna"),
            new(new[] { "window_list", "window_arrange", "work_back", "work_forward", "work_trail", "session_start", "session_stop", "live_start", "live_stop" }, "list your windows and pop-ups, arrange them side by side or in a grid, and go back or forward over what I changed",
                "आपकी विंडो और पॉप-अप बताना, उन्हें अगल-बगल या ग्रिड में सजाना, और मेरे बदलावों में पीछे-आगे जाना", "aapki windows aur popups batana, unhe baju baju ya grid mein arrange karna, aur mere badlavon mein wapas-aage jana"),
            new(new[] { "screen_click", "screen_click_named", "screen_type", "screen_hotkey", "screen_scroll" }, "click, type, press keys or scroll when you tell me",
                "आपके कहने पर क्लिक, टाइप, की दबाना या स्क्रॉल करना", "aapke kehne par click, type, keys dabana ya scroll karna"),
        }),
        new("Cameras", "कैमरे", "Cameras", new Item[]
        {
            new(new[] { "camera_capture" }, "take one photo with this PC's camera", "इस PC के कैमरे से एक फ़ोटो लेना", "is PC ke camera se ek photo lena"),
            new(new[] { "cctv_add", "cctv_list", "cctv_test", "cctv_snapshot", "cctv_watch", "cctv_status", "cctv_enroll", "cctv_people" },
                "add and watch CCTV cameras and tell you who came", "CCTV कैमरे जोड़ना, उन पर नज़र रखना और बताना कि कौन आया", "CCTV cameras add karna, un par nazar rakhna aur batana ki kaun aaya"),
        }),
        new("Myself", "मैं खुद", "Main khud", new Item[]
        {
            new(new[] { "window_state" }, "change my own window (full screen, always on top)", "अपनी विंडो बदलना (फ़ुल स्क्रीन, हमेशा ऊपर)", "apni window badalna (full screen, hamesha upar)"),
            new(new[] { "settings_get", "settings_set" }, "read and change my own settings", "अपनी सेटिंग देखना और बदलना", "apni settings dekhna aur badalna"),
            new(new[] { "switch_provider" }, "change which AI provider answers you", "कौन सा AI प्रोवाइडर जवाब दे, यह बदलना", "kaunsa AI provider jawab de, yeh badalna"),
            new(new[] { "use_skill" }, "use the skills you imported", "आपकी जोड़ी हुई स्किल्स इस्तेमाल करना", "aapki jodi hui skills use karna"),
            new(new[] { "stop_speech", "stop_all", "cancel_one" }, "stop talking, stop one task or stop everything at once", "बोलना रोकना, एक काम रोकना या सब कुछ एक साथ रोकना", "bolna rokna, ek kaam rokna ya sab kuch ek saath rokna"),
        }),
    };

    /// <summary>The answer on screen (grouped lines) and the shorter spoken form (the group names only). <paramref name="available"/> = the action
    /// names that have a handler in this runtime (the stop orders are added: they are part of the executor).</summary>
    public static (string Screen, string Spoken) Build(IEnumerable<string> available, LanguageCode lang)
    {
        var have = new HashSet<string>(available ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var b in BuiltIn) have.Add(b);
        // only catalogue actions count: a handler name the catalogue does not know is never advertised
        have.RemoveWhere(n => ActionCatalog.Find(n) is null);

        var lines = new List<string>();
        var groupNames = new List<string>();
        foreach (var g in Groups)
        {
            var items = g.Items.Where(i => i.Actions.Any(have.Contains)).Select(i => L(lang, i.En, i.Hi, i.Hg)).ToList();
            if (items.Count == 0) continue;
            var title = L(lang, g.En, g.Hi, g.Hg);
            groupNames.Add(title);
            lines.Add("• " + title + ": " + string.Join("; ", items) + (lang == LanguageCode.Hindi ? "।" : "."));
        }
        var intro = L(lang, "I am Vaani, an AI assistant. This is what I can do in this app:",
            "मैं वाणी हूँ, एक AI सहायक। इस ऐप में मैं यह कर सकती हूँ:",
            "Main Vaani hoon, ek AI assistant. Is app mein main yeh kar sakti hoon:");
        var outro = L(lang,
            "Before anything that changes something important (sending mail, clicking or typing for you, changing code) I ask you first. To understand free sentences I need my brain (the main brain); without it I can still do the plain ones: time, date, battery, volume, or opening an app or folder.",
            "कोई भी ज़रूरी बदलाव (मेल भेजना, आपके लिए क्लिक या टाइप करना, कोड बदलना) करने से पहले मैं आपसे पूछती हूँ। खुले वाक्य समझने के लिए मुझे अपना दिमाग़ (होस्टिंग) चाहिए; उसके बिना भी मैं सीधे काम कर सकती हूँ: समय, तारीख, बैटरी, वॉल्यूम, या कोई ऐप या फ़ोल्डर खोलना।",
            "Koi bhi zaroori badlaav (mail bhejna, aapke liye click ya type karna, code badalna) karne se pehle main aapse poochti hoon. Khule sentences samajhne ke liye mujhe apna dimaag (hosting) chahiye; uske bina bhi main seedhe kaam kar sakti hoon: time, date, battery, volume, ya koi app ya folder kholna.");
        var screen = intro + "\n" + string.Join("\n", lines) + "\n" + outro;
        var spoken = L(lang,
            $"I am Vaani, an AI assistant. I can help with: {string.Join(", ", groupNames)}. The full list is on the screen, and I ask before anything important.",
            $"मैं वाणी हूँ, एक AI सहायक। मैं इनमें मदद कर सकती हूँ: {string.Join(", ", groupNames)}। पूरी सूची स्क्रीन पर है, और ज़रूरी काम से पहले मैं पूछती हूँ।",
            $"Main Vaani hoon, ek AI assistant. Main inmein madad kar sakti hoon: {string.Join(", ", groupNames)}. Poori list screen par hai, aur zaroori kaam se pehle main poochti hoon.");
        return (screen, spoken);
    }

    private static string L(LanguageCode l, string en, string hi, string hg) => l switch
    {
        LanguageCode.English => en,
        LanguageCode.Hindi => hi,
        _ => hg,
    };
}
