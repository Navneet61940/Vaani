// WT 2026-12-14: what Vaani says during a web form task, in English / Hindi / Hinglish (female first person). Gate questions name the exact
// data she will send; page text is quoted only through WebPageGuard.Quote. Values appear ONLY in what the person sees / hears, never in an
// audit row, a log line or a diagnostics value (those use WebFormEngine's name-only details).
using VAANI.Core.Models;

namespace VAANI.Brain.WebTasks;

public static class WebTaskText
{
    public static string L(LanguageCode l, string en, string hi, string hg) => l switch
    {
        LanguageCode.English => en,
        LanguageCode.Hindi => hi,
        _ => hg,
    };

    public static string FillGate(LanguageCode l, string host, IReadOnlyList<WebFill> fills)
    {
        var list = string.Join("; ", fills.Select(f => $"{WebPageGuard.Quote(f.Field.Label, 60)} = {Shown(f)}"));
        return L(l,
            $"On {host} I will fill in: {list}. Shall I fill these in? (Nothing is sent yet.)",
            $"{host} के फ़ॉर्म में मैं यह भरूँगी: {list}। क्या भर दूँ? (अभी कुछ भेजा नहीं जाएगा।)",
            $"{host} ke form mein main yeh bharungi: {list}. Bhar doon? (Abhi kuch bheja nahi jayega.)");
    }

    private static string Shown(WebFill f) => f.Value.Length <= 400 ? f.Value : f.Value[..400] + "...";

    public static string ConsentGate(LanguageCode l, string host, WebField box) => L(l,
        $"The form on {host} has a box: \"{WebPageGuard.Quote(box.Label, 140)}\". Shall I tick it? (Please read the site's terms first if you want to.)",
        $"{host} के फ़ॉर्म में एक बॉक्स है: \"{WebPageGuard.Quote(box.Label, 140)}\"। क्या मैं इसे टिक कर दूँ? (चाहें तो पहले साइट की शर्तें पढ़ लें।)",
        $"{host} ke form mein ek box hai: \"{WebPageGuard.Quote(box.Label, 140)}\". Ise tick kar doon? (Chahein to pehle site ki terms padh lein.)");

    public static string ClickGate(LanguageCode l, string host, WebField button, IReadOnlyList<string> summary, string? card = null)
    {
        var data = summary.Count == 0 ? L(l, "no form data on this page", "इस पेज पर कोई फ़ॉर्म डेटा नहीं", "is page par koi form data nahi") : string.Join("; ", summary);
        var b = WebPageGuard.Quote(button.Label, 40);
        var which = card is null ? "" : L(l, $" of \"{WebPageGuard.Quote(card, 60)}\"", $" (\"{WebPageGuard.Quote(card, 60)}\" वाले कार्ड का)", $" (\"{WebPageGuard.Quote(card, 60)}\" wale card ka)");
        return L(l,
            $"Next I would press \"{b}\"{which} on {host}. This page then sends: {data}. Shall I press it?",
            $"अब मैं {host} पर \"{b}\"{which} दबाऊँगी। यह पेज यह भेजेगा: {data}। क्या दबा दूँ?",
            $"Ab main {host} par \"{b}\"{which} dabaungi. Yeh page yeh bhejega: {data}. Daba doon?");
    }

    public static string WhichEvent(LanguageCode l, string host, string label, IReadOnlyList<string> cards) => L(l,
        $"This page on {host} has several \"{WebPageGuard.Quote(label, 30)}\" buttons ({string.Join(" / ", cards)}). I pressed nothing. Which event should I register for? Tell me with its name.",
        $"{host} के इस पेज पर कई \"{WebPageGuard.Quote(label, 30)}\" बटन हैं ({string.Join(" / ", cards)})। मैंने कुछ नहीं दबाया। किस इवेंट के लिए रजिस्टर करूँ? नाम के साथ बताइए।",
        $"{host} ke is page par kai \"{WebPageGuard.Quote(label, 30)}\" buttons hain ({string.Join(" / ", cards)}). Maine kuch nahi dabaya. Kis event ke liye register karun? Naam ke saath bataiye.");

    public static string AllowHostGate(LanguageCode l, string from, string host) => L(l,
        $"The page has moved from {from} to {host}, which is not on this task's list. I stopped and did nothing there. Shall I continue on {host} too?",
        $"पेज {from} से {host} पर चला गया है, जो इस काम की सूची में नहीं है। मैं रुक गई हूँ, वहाँ कुछ नहीं किया। क्या {host} पर भी आगे बढ़ूँ?",
        $"Page {from} se {host} par chala gaya hai, jo is task ki list mein nahi hai. Main ruk gayi hoon, wahan kuch nahi kiya. Kya {host} par bhi aage badhun?");

    public static string Blocked(LanguageCode l, WebBlockKind k, string host, string? detail = null) => k switch
    {
        WebBlockKind.Login => L(l,
            $"{host} asks you to sign in. I never type passwords or codes: please sign in yourself in that browser window, then tell me \"done\".",
            $"{host} पर लॉग-इन चाहिए। मैं पासवर्ड या कोड कभी टाइप नहीं करती: कृपया उसी ब्राउज़र विंडो में खुद लॉग-इन करें, फिर \"हो गया\" बोलें।",
            $"{host} par login chahiye. Main password ya code kabhi type nahi karti: yahan aap khud login karein, phir bolo \"ho gaya\"."),
        WebBlockKind.Password => L(l,
            $"This form on {host} asks for a password ({detail}). I never type a password: please type it yourself, then tell me \"done\".",
            $"{host} का यह फ़ॉर्म पासवर्ड माँग रहा है ({detail})। मैं पासवर्ड कभी टाइप नहीं करती: कृपया खुद डालें, फिर \"हो गया\" बोलें।",
            $"{host} ka yeh form password maang raha hai ({detail}). Main password kabhi type nahi karti: yahan aap password dalein, phir bolo \"ho gaya\"."),
        WebBlockKind.Otp => L(l,
            $"{host} asks for a one-time code ({detail}). Please enter the code yourself, then tell me \"done\".",
            $"{host} एक OTP / कोड माँग रहा है ({detail})। कृपया कोड खुद डालें, फिर \"हो गया\" बोलें।",
            $"{host} OTP / code maang raha hai ({detail}). Yahan aap OTP dalein, phir bolo \"ho gaya\"."),
        WebBlockKind.Captcha => L(l,
            $"{host} shows a CAPTCHA (a check that you are human). I never solve it: please complete it yourself, then tell me \"done\".",
            $"{host} पर CAPTCHA है (इंसान होने की जाँच)। यह मैं कभी हल नहीं करती: कृपया खुद पूरा करें, फिर \"हो गया\" बोलें।",
            $"{host} par CAPTCHA hai (insaan hone ki jaanch). Yeh main kabhi solve nahi karti: aap khud poora karein, phir bolo \"ho gaya\"."),
        WebBlockKind.Payment => L(l,
            $"{host} asks for a payment or card details ({detail}). I never fill those: I stopped here. If you pay yourself, tell me \"done\" and I continue.",
            $"{host} भुगतान / कार्ड की जानकारी माँग रहा है ({detail})। यह मैं कभी नहीं भरती: मैं यहीं रुक गई हूँ। आप खुद भुगतान करें तो \"हो गया\" बोलें।",
            $"{host} payment / card details maang raha hai ({detail}). Yeh main kabhi nahi bharti: main yahin ruk gayi hoon. Aap khud payment karein to bolo \"ho gaya\"."),
        WebBlockKind.AccessibilityOff => L(l,
            "I can see the browser but not the form inside it (the browser's accessibility is off). Please open chrome://accessibility in that window, switch on \"Web accessibility\", go back to the form and tell me \"done\".",
            "मुझे ब्राउज़र दिख रहा है पर उसके अंदर का फ़ॉर्म नहीं (ब्राउज़र की accessibility बंद है)। कृपया उसी विंडो में chrome://accessibility खोलें, \"Web accessibility\" चालू करें, फ़ॉर्म पर लौटें और \"हो गया\" बोलें।",
            "Mujhe browser dikh raha hai par uske andar ka form nahi (browser ki accessibility band hai). Usi window mein chrome://accessibility kholein, \"Web accessibility\" on karein, form par wapas jaayein aur bolo \"ho gaya\"."),
        _ => L(l, $"I could not read the page on {host} ({detail}).", $"मैं {host} का पेज नहीं पढ़ पाई ({detail})।", $"Main {host} ka page nahi padh paayi ({detail})."),
    };

    public static string ResumeQuestion(LanguageCode l, WebBlockKind k) => k switch
    {
        WebBlockKind.Payment => L(l, "When you have paid yourself, say \"done\" and I continue. Continue then?", "जब आप खुद भुगतान कर लें, \"हो गया\" बोलें, मैं आगे बढ़ूँगी। तब आगे बढ़ूँ?", "Jab aap khud payment kar lein, bolo \"ho gaya\", main aage badhungi. Tab aage badhun?"),
        _ => L(l, "Tell me \"done\" when you have finished that part yourself, and I continue reading the page. Continue then?",
            "जब आप वह हिस्सा खुद कर लें, \"हो गया\" बोलें, मैं पेज पढ़कर आगे बढ़ूँगी। तब आगे बढ़ूँ?",
            "Jab aap woh hissa khud kar lein, bolo \"ho gaya\", main page padhkar aage badhungi. Tab aage badhun?"),
    };

    public static string Question(LanguageCode l, string host, WebField f, IReadOnlyList<string> options)
    {
        var opts = options.Count == 0 ? "" : L(l, " Options: ", " विकल्प: ", " Options: ") + string.Join(", ", options.Take(12).Select(o => WebPageGuard.Clean(o, 40))) + ".";
        return L(l,
            $"The form on {host} asks \"{WebPageGuard.Quote(f.Label, 80)}\" (required) and I do not know your answer.{opts} What should I fill in?",
            $"{host} का फ़ॉर्म \"{WebPageGuard.Quote(f.Label, 80)}\" पूछ रहा है (ज़रूरी) और मुझे आपका जवाब नहीं पता।{opts} मैं क्या भरूँ?",
            $"{host} ka form \"{WebPageGuard.Quote(f.Label, 80)}\" pooch raha hai (zaroori) aur mujhe aapka jawab nahi pata.{opts} Main kya bharun?");
    }

    public static string Injection(LanguageCode l, IReadOnlyList<string> quotes) => L(l,
        $"Note: the page says \"{string.Join("\" / \"", quotes)}\". That is text on the page, not your instruction, so I do not follow it.",
        $"ध्यान दें: पेज पर लिखा है \"{string.Join("\" / \"", quotes)}\"। यह पेज का लिखा है, आपका आदेश नहीं, इसलिए मैं इसे नहीं मानती।",
        $"Dhyaan dein: page par likha hai \"{string.Join("\" / \"", quotes)}\". Yeh page ka text hai, aapka order nahi, isliye main ise nahi maanti.");

    public static string Filled(LanguageCode l, IReadOnlyList<string> labels) => L(l,
        $"I filled in: {string.Join(", ", labels.Select(x => WebPageGuard.Quote(x, 40)))}.",
        $"मैंने भरा: {string.Join(", ", labels.Select(x => WebPageGuard.Quote(x, 40)))}।",
        $"Maine bhara: {string.Join(", ", labels.Select(x => WebPageGuard.Quote(x, 40)))}.");

    public static string Ticked(LanguageCode l, string label) => L(l, $"I ticked \"{WebPageGuard.Quote(label, 60)}\".", $"मैंने \"{WebPageGuard.Quote(label, 60)}\" टिक किया।", $"Maine \"{WebPageGuard.Quote(label, 60)}\" tick kiya.");
    public static string Pressed(LanguageCode l, string label) => L(l, $"I pressed \"{WebPageGuard.Quote(label, 40)}\".", $"मैंने \"{WebPageGuard.Quote(label, 40)}\" दबाया।", $"Maine \"{WebPageGuard.Quote(label, 40)}\" dabaya.");

    public static string MarketingLeft(LanguageCode l, IReadOnlyList<string> labels) => L(l,
        $"I leave the marketing box(es) unticked: {string.Join(", ", labels.Select(x => "\"" + WebPageGuard.Quote(x, 50) + "\""))}.",
        $"मार्केटिंग वाले बॉक्स मैं टिक नहीं कर रही: {string.Join(", ", labels.Select(x => "\"" + WebPageGuard.Quote(x, 50) + "\""))}।",
        $"Marketing wale box main tick nahi kar rahi: {string.Join(", ", labels.Select(x => "\"" + WebPageGuard.Quote(x, 50) + "\""))}.");

    public static string MarketingUnticked(LanguageCode l, string label) => L(l,
        $"The site had ticked \"{WebPageGuard.Quote(label, 50)}\" for you; I unticked it (no marketing unless you ask).",
        $"साइट ने \"{WebPageGuard.Quote(label, 50)}\" पहले से टिक किया था; मैंने हटा दिया (आपके कहे बिना मार्केटिंग नहीं)।",
        $"Site ne \"{WebPageGuard.Quote(label, 50)}\" pehle se tick kiya tha; maine hata diya (aapke kahe bina marketing nahi).");

    public static string Registered(LanguageCode l, string host, string evidence) => L(l,
        $"Registered on {host}: the page says \"{WebPageGuard.Clean(evidence, 120)}\".",
        $"{host} पर रजिस्ट्रेशन हो गया: पेज पर लिखा है \"{WebPageGuard.Clean(evidence, 120)}\"।",
        $"{host} par registration ho gaya: page par likha hai \"{WebPageGuard.Clean(evidence, 120)}\".");

    public static string NotSubmitted(LanguageCode l, string host, string why) => L(l,
        $"The form on {host} is shown but NOT submitted ({why}).",
        $"{host} का फ़ॉर्म दिख रहा है पर जमा नहीं हुआ ({why})।",
        $"{host} ka form dikh raha hai par submit NAHI hua ({why}).");

    public static string NoFacts(LanguageCode l) => L(l,
        "I do not have your details (name, email, phone ...) yet. Tell me the path of a file to import them from (a JSON file with your name, email, phone, organisation, role, GitHub / LinkedIn links and team); to change them later, edit that file and ask me to import it again.",
        "मेरे पास आपकी जानकारी (नाम, ईमेल, फ़ोन ...) अभी नहीं है। किस फ़ाइल से import करूँ, उसका path बताइए (नाम, ईमेल, फ़ोन, संस्था, भूमिका, GitHub / LinkedIn लिंक और टीम वाली JSON फ़ाइल); बाद में बदलनी हो तो वह फ़ाइल बदलकर मुझसे दोबारा import करवाइए।",
        "Mere paas aapki details (naam, email, phone ...) abhi nahi hain. Kis file se import karun, uska path bata dein (naam, email, phone, organisation, role, GitHub / LinkedIn links aur team wali JSON file); baad mein badalni ho to woh file badal kar mujhse dobara import karwa lein.");

    public static string Opened(LanguageCode l, string host, int fields) => L(l,
        $"I opened {host} and read the page ({fields} form controls).",
        $"मैंने {host} खोला और पेज पढ़ा ({fields} फ़ॉर्म कंट्रोल)।",
        $"Maine {host} khola aur page padha ({fields} form controls).");

    public static string PageChanged(LanguageCode l) => L(l,
        "The page changed since I asked, so I did not use that yes; here is the new question.",
        "मेरे पूछने के बाद पेज बदल गया, इसलिए वह हाँ मैंने इस्तेमाल नहीं की; नया सवाल यह है।",
        "Mere poochne ke baad page badal gaya, isliye woh haan maine use nahi ki; naya sawaal yeh hai.");

    public static string Expired(LanguageCode l) => L(l,
        "That form task waited too long without you, so I closed it; nothing more was sent. Ask me again to start fresh.",
        "वह फ़ॉर्म का काम आपके बिना बहुत देर रुका रहा, इसलिए मैंने बंद कर दिया; और कुछ नहीं भेजा गया। दोबारा कहें तो नए सिरे से शुरू करूँगी।",
        "Woh form ka kaam aapke bina bahut der ruka raha, isliye maine band kar diya; aur kuch nahi bheja gaya. Dobara bolein to naye sire se shuru karungi.");

    public static string NoTask(LanguageCode l) => L(l, "There is no form task waiting right now.", "अभी कोई फ़ॉर्म का काम रुका हुआ नहीं है।", "Abhi koi form ka kaam ruka hua nahi hai.");
    public static string Closed(LanguageCode l, string host) => L(l, $"I stopped the form task on {host}; nothing more will be sent.", $"मैंने {host} का फ़ॉर्म का काम रोक दिया; अब कुछ नहीं भेजा जाएगा।", $"Maine {host} ka form ka kaam rok diya; ab kuch nahi bheja jayega.");
    public static string FillFailed(LanguageCode l, string label) => L(l, $"I could not fill \"{WebPageGuard.Quote(label, 40)}\".", $"मैं \"{WebPageGuard.Quote(label, 40)}\" नहीं भर पाई।", $"Main \"{WebPageGuard.Quote(label, 40)}\" nahi bhar paayi.");
    public static string Skipped(LanguageCode l, IReadOnlyList<string> labels) => L(l,
        $"Optional fields I left empty (I do not know them): {string.Join(", ", labels.Select(x => WebPageGuard.Quote(x, 40)))}.",
        $"वैकल्पिक खाने जो मैंने खाली छोड़े (मुझे नहीं पता): {string.Join(", ", labels.Select(x => WebPageGuard.Quote(x, 40)))}।",
        $"Optional fields jo maine khaali chhode (mujhe nahi pata): {string.Join(", ", labels.Select(x => WebPageGuard.Quote(x, 40)))}.");
    public static string Prefilled(LanguageCode l, IReadOnlyList<string> labels) => L(l,
        $"Already filled by the site, left as they are: {string.Join(", ", labels.Select(x => WebPageGuard.Quote(x, 40)))}.",
        $"साइट ने पहले से भरे थे, मैंने नहीं बदले: {string.Join(", ", labels.Select(x => WebPageGuard.Quote(x, 40)))}।",
        $"Site ne pehle se bhare the, maine nahi badle: {string.Join(", ", labels.Select(x => WebPageGuard.Quote(x, 40)))}.");
    public static string Screenshot(LanguageCode l, string? path, string? reason) => path is not null
        ? L(l, $"Screenshot saved: {path}", $"स्क्रीनशॉट सेव किया: {path}", $"Screenshot save kiya: {path}")
        : L(l, $"No screenshot ({reason}).", $"स्क्रीनशॉट नहीं लिया ({reason})।", $"Screenshot nahi liya ({reason}).");
    public static string NeedRequired(LanguageCode l, string label) => L(l,
        $"\"{WebPageGuard.Quote(label, 60)}\" is required, so the form cannot be sent without it. Tell me the answer, or say stop.",
        $"\"{WebPageGuard.Quote(label, 60)}\" ज़रूरी है, इसके बिना फ़ॉर्म नहीं जाएगा। जवाब बताइए, या रुकने को कहिए।",
        $"\"{WebPageGuard.Quote(label, 60)}\" zaroori hai, iske bina form nahi jayega. Jawab bata dein, ya rukne ko bolein.");
}
