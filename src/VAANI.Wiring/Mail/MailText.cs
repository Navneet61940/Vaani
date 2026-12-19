// Owner 2026-12-15 (mail + screenshot): what the person hears, in English / Hindi / Hinglish, female first person. Every failure names its reason.
using System.Globalization;
using VAANI.Core.Models;
using VAANI.Native.Screen;

namespace VAANI.Wiring.Mail;

public static class MailText
{
    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.English => en, LanguageCode.Hindi => hi, _ => hg };

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(CultureInfo.InvariantCulture) + " bytes",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / (1024.0 * 1024.0)).ToString("0.##", CultureInfo.InvariantCulture) + " MB",
    };

    // ------------------------------------------------------------------ screenshot

    public static string ShotSaved(LanguageCode l, ScreenshotResult r)
    {
        var what = r.Subject == "the whole screen" ? L(l, "the whole screen", "पूरी स्क्रीन", "poori screen") : $"\"{r.Subject}\"";
        var masked = r.MaskedPasswordFields + r.MaskedSecretWords;
        var maskLine = masked == 0 ? "" : L(l,
            $" I blacked out {r.MaskedPasswordFields} password field(s) and {r.MaskedSecretWords} secret-looking word(s).",
            $" मैंने {r.MaskedPasswordFields} पासवर्ड फ़ील्ड और {r.MaskedSecretWords} गुप्त दिखने वाले शब्द काले कर दिए।",
            $" Maine {r.MaskedPasswordFields} password field aur {r.MaskedSecretWords} secret jaise dikhne wale shabd kaale kar diye.");
        return L(l,
            $"I took a screenshot of {what} ({r.Width}x{r.Height}, {Size(r.Bytes)}) and saved it here: {r.File}. Note: the picture contains whatever was on the screen.{maskLine}",
            $"मैंने {what} का स्क्रीनशॉट ले लिया ({r.Width}x{r.Height}, {Size(r.Bytes)}) और यहाँ सेव किया: {r.File}। ध्यान दें: इस तस्वीर में वह सब है जो स्क्रीन पर दिख रहा था।{maskLine}",
            $"Maine {what} ka screenshot le liya ({r.Width}x{r.Height}, {Size(r.Bytes)}) aur yahan save kiya: {r.File}. Dhyan dijiye: is tasveer mein woh sab hai jo screen par dikh raha tha.{maskLine}");
    }

    public static string ShotFailed(LanguageCode l, ScreenshotResult r) => r.Error switch
    {
        ScreenshotError.SensitiveWindow => L(l,
            $"I did not take the screenshot: a password or security window is open ({r.Detail}). Close it and ask me again?",
            $"मैंने स्क्रीनशॉट नहीं लिया: पासवर्ड या सुरक्षा वाली विंडो खुली है ({r.Detail})। उसे बंद करके फिर कहेंगे?",
            $"Maine screenshot nahi liya: password ya security wali window khuli hai ({r.Detail}). Use band karke phir kahenge?"),
        ScreenshotError.WindowNotFound => L(l,
            $"I could not find that window ({r.Detail}), so I took no screenshot. Which window do you mean?",
            $"मुझे वह विंडो नहीं मिली ({r.Detail}), इसलिए स्क्रीनशॉट नहीं लिया। आप कौन सी विंडो कह रहे हैं?",
            $"Mujhe woh window nahi mili ({r.Detail}), isliye screenshot nahi liya. Aap kaun si window keh rahe hain?"),
        ScreenshotError.WindowMinimized => L(l,
            $"The window \"{r.Subject}\" is minimised, so there is nothing to capture. Open it and ask me again?",
            $"\"{r.Subject}\" विंडो छोटी (minimise) की हुई है, इसलिए कुछ कैप्चर नहीं हुआ। उसे खोलकर फिर कहेंगे?",
            $"\"{r.Subject}\" window minimise hai, isliye kuch capture nahi hua. Use kholkar phir kahenge?"),
        ScreenshotError.NoWindow => L(l,
            "There is no app window in front besides mine, so I took no screenshot. Shall I take the whole screen instead?",
            "मेरी विंडो के अलावा सामने कोई ऐप विंडो नहीं है, इसलिए स्क्रीनशॉट नहीं लिया। क्या पूरी स्क्रीन का ले लूँ?",
            "Meri window ke alawa saamne koi app window nahi hai, isliye screenshot nahi liya. Kya poori screen ka le loon?"),
        _ => L(l,
            $"I could not take the screenshot: {r.Detail}. Nothing was saved.",
            $"मैं स्क्रीनशॉट नहीं ले पाई: {r.Detail}। कुछ सेव नहीं हुआ।",
            $"Main screenshot nahi le payi: {r.Detail}. Kuch save nahi hua."),
    };

    public static string ShotNotConnected(LanguageCode l) => L(l,
        "I cannot take screenshots on this computer (no screen capture is connected).",
        "मैं इस कंप्यूटर पर स्क्रीनशॉट नहीं ले सकती (स्क्रीन कैप्चर जुड़ा नहीं है)।",
        "Main is computer par screenshot nahi le sakti (screen capture juda nahi hai).");

    // ------------------------------------------------------------------ mail: why it cannot be done

    public static string NotUsable(LanguageCode l, MailStatus s) => s.Problem switch
    {
        MailProblem.NoProfile or MailProblem.NoAccount => L(l,
            $"I cannot do the email: {s.Detail}. Please open Outlook once and add your mail account, then ask me again. Nothing was sent.",
            $"मैं ईमेल नहीं कर सकती: Outlook में अभी कोई मेल अकाउंट सेट नहीं है ({s.Detail})। एक बार Outlook खोलकर अपना अकाउंट जोड़ दीजिए, फिर कहिए। कुछ नहीं भेजा गया।",
            $"Main email nahi kar sakti: Outlook mein abhi koi mail account set nahi hai ({s.Detail}). Ek baar Outlook kholkar apna account jod dijiye, phir kahiye. Kuch nahi bheja gaya."),
        MailProblem.AsksForProfile => L(l,
            $"I cannot do the email right now: {s.Detail}, and it would open that question on your screen. Please start Outlook yourself, then ask me again. Nothing was sent.",
            $"अभी ईमेल नहीं कर सकती: Outlook हर बार प्रोफ़ाइल पूछता है, और वह सवाल आपकी स्क्रीन पर खुल जाता। पहले Outlook खुद खोल लीजिए, फिर कहिए। कुछ नहीं भेजा गया।",
            $"Abhi email nahi kar sakti: Outlook har baar profile poochhta hai, aur woh sawaal aapki screen par khul jaata. Pehle Outlook khud khol lijiye, phir kahiye. Kuch nahi bheja gaya."),
        _ => L(l,
            $"I cannot do the email: {s.Detail}. Nothing was sent.",
            $"मैं ईमेल नहीं कर सकती: {s.Detail}। कुछ नहीं भेजा गया।",
            $"Main email nahi kar sakti: {s.Detail}. Kuch nahi bheja gaya."),
    };

    public static string NoRecipient(LanguageCode l) => L(l,
        "Whom should I send it to? Tell me the email address or the name in your Outlook contacts.",
        "किसे भेजूँ? ईमेल पता या Outlook कॉन्टैक्ट का नाम बता दीजिए।",
        "Kisko bhejun? Email address ya Outlook contact ka naam bata dijiye.");

    public static string Unresolved(LanguageCode l, MailResolution r)
    {
        if (r.Candidates.Count > 1)
        {
            var list = string.Join("; ", r.Candidates);
            return L(l, $"\"{r.Said}\" matches several contacts: {list}. Which one should I use?",
                $"\"{r.Said}\" से कई कॉन्टैक्ट मिले: {list}। किसे भेजूँ?",
                $"\"{r.Said}\" se kai contacts mile: {list}. Kisko bhejun?");
        }
        return L(l, $"I could not find an address for \"{r.Said}\" ({r.Problem}). What is the email address?",
            $"\"{r.Said}\" का पता नहीं मिला ({r.Problem})। ईमेल पता क्या है?",
            $"\"{r.Said}\" ka address nahi mila ({r.Problem}). Email address kya hai?");
    }

    public static string NoScreenshot(LanguageCode l) => L(l,
        "I have not taken a screenshot yet to attach. Shall I take one first?",
        "जोड़ने के लिए मैंने अभी कोई स्क्रीनशॉट नहीं लिया है। पहले ले लूँ?",
        "Attach karne ke liye maine abhi koi screenshot nahi liya hai. Pehle le loon?");

    public static string BadAttachment(LanguageCode l, string item, string why) => L(l,
        $"I cannot attach \"{item}\": {why}. Nothing was sent.",
        $"मैं \"{item}\" नहीं जोड़ सकती: {why}। कुछ नहीं भेजा गया।",
        $"Main \"{item}\" attach nahi kar sakti: {why}. Kuch nahi bheja gaya.");

    public static string EmptyMail(LanguageCode l) => L(l,
        "The mail has no subject, no text and no attachment. What should I write?",
        "मेल में न विषय है, न टेक्स्ट, न अटैचमेंट। क्या लिखूँ?",
        "Mail mein na subject hai, na text, na attachment. Kya likhun?");

    // ------------------------------------------------------------------ the card

    private static string Who(MailRecipient r) => r.Name is { Length: > 0 } n && !string.Equals(n, r.Address, StringComparison.OrdinalIgnoreCase)
        ? (MailAddress.IsAddress(r.Said) ? $"{n} <{r.Address}>" : $"{r.Said} = {n} <{r.Address}> (address book)")
        : r.Address;

    private static string Files(LanguageCode l, MailPlan p) => p.Attachments.Count == 0
        ? L(l, "none", "कोई नहीं", "koi nahi")
        : string.Join(", ", p.Attachments.Select(a => $"{Path.GetFileName(a.Path)} ({Size(a.Bytes)})"));

    /// <summary>The exact mail, as the card shows it (from, to, cc, subject, attachments with sizes, text).</summary>
    public static string Exact(LanguageCode l, MailPlan p)
    {
        var to = p.To.Count == 0 ? L(l, "(nobody yet)", "(अभी कोई नहीं)", "(abhi koi nahi)") : string.Join(", ", p.To.Select(Who));
        var cc = p.Cc.Count == 0 ? "" : " Cc: " + string.Join(", ", p.Cc.Select(Who)) + ".";
        var from = p.From is { } f ? (f.Address.Length > 0 ? f.Address : f.DisplayName) : "Outlook";
        var subject = p.Subject.Length == 0 ? L(l, "(no subject)", "(कोई विषय नहीं)", "(koi subject nahi)") : p.Subject;
        var body = p.Body.Length == 0 ? L(l, "(empty)", "(खाली)", "(khaali)") : p.Body;
        var shot = p.HasScreenshot ? L(l, " The screenshot shows whatever was on the screen.", " स्क्रीनशॉट में वह सब है जो स्क्रीन पर था।", " Screenshot mein woh sab hai jo screen par tha.") : "";
        return L(l,
            $"From: {from}. To: {to}.{cc} Subject: \"{subject}\". Attachments: {Files(l, p)}. Text: \"{body}\".{shot}",
            $"किससे: {from}। किसे: {to}।{cc} विषय: \"{subject}\"। अटैचमेंट: {Files(l, p)}। टेक्स्ट: \"{body}\"।{shot}",
            $"Kisse: {from}. Kisko: {to}.{cc} Subject: \"{subject}\". Attachments: {Files(l, p)}. Text: \"{body}\".{shot}");
    }

    public static string SendCard(LanguageCode l, MailPlan p) => L(l,
        $"Shall I send this email now? {Exact(l, p)}",
        $"क्या मैं यह ईमेल अभी भेज दूँ? {Exact(l, p)}",
        $"Kya main yeh email abhi bhej doon? {Exact(l, p)}");

    public static string DraftCard(LanguageCode l, MailPlan p) => L(l,
        $"Shall I make this email as a draft in Outlook and open it for you? Nothing will be sent. {Exact(l, p)}",
        $"क्या मैं यह ईमेल Outlook में ड्राफ़्ट बनाकर आपके लिए खोल दूँ? कुछ भेजा नहीं जाएगा। {Exact(l, p)}",
        $"Kya main yeh email Outlook mein draft bana kar aapke liye khol doon? Kuch bheja nahi jayega. {Exact(l, p)}");

    // ------------------------------------------------------------------ results

    public static string NeedYes(LanguageCode l) => L(l, "I send a mail only after your yes to that exact mail. Nothing was sent.",
        "मैं मेल सिर्फ़ उसी मेल पर आपकी हाँ के बाद भेजती हूँ। कुछ नहीं भेजा गया।", "Main mail sirf usi mail par aapki haan ke baad bhejti hoon. Kuch nahi bheja gaya.");

    public static string Changed(LanguageCode l, MailPlan now) => L(l,
        $"The mail changed after I asked (now: {Exact(l, now)}), so I sent nothing. Ask me again and I will show it again.",
        $"पूछने के बाद मेल बदल गया (अब: {Exact(l, now)}), इसलिए कुछ नहीं भेजा। फिर कहिए, मैं दोबारा दिखाऊँगी।",
        $"Poochhne ke baad mail badal gaya (ab: {Exact(l, now)}), isliye kuch nahi bheja. Phir kahiye, main dobara dikhaungi.");

    public static string Sent(LanguageCode l, MailPlan p, string? from)
    {
        var to = string.Join(", ", p.To.Select(r => r.Address));
        return L(l,
            $"Sent: \"{(p.Subject.Length == 0 ? "(no subject)" : p.Subject)}\" to {to} from {from ?? "Outlook"}, with {p.Attachments.Count} attachment(s). Outlook delivers it from the Outbox.",
            $"भेज दिया: \"{p.Subject}\" {to} को, {from ?? "Outlook"} से, {p.Attachments.Count} अटैचमेंट के साथ। Outlook इसे Outbox से पहुँचाएगा।",
            $"Bhej diya: \"{p.Subject}\" {to} ko, {from ?? "Outlook"} se, {p.Attachments.Count} attachment ke saath. Outlook ise Outbox se pahunchayega.");
    }

    public static string SendFailed(LanguageCode l, string why) => L(l,
        $"The email was not sent: {why}.", $"ईमेल नहीं भेजा गया: {why}।", $"Email nahi bheja gaya: {why}.");

    public static string Drafted(LanguageCode l, MailPlan p) => L(l,
        $"I made the draft in Outlook and opened it for you ({p.Attachments.Count} attachment(s)). I sent nothing; you can check it and press Send yourself.",
        $"मैंने Outlook में ड्राफ़्ट बनाकर आपके लिए खोल दिया ({p.Attachments.Count} अटैचमेंट)। मैंने कुछ नहीं भेजा; आप देखकर खुद Send दबा सकते हैं।",
        $"Maine Outlook mein draft bana kar aapke liye khol diya ({p.Attachments.Count} attachment). Maine kuch nahi bheja; aap dekh kar khud Send daba sakte hain.");

    public static string DraftFailed(LanguageCode l, string why) => L(l,
        $"I could not make the draft: {why}.", $"ड्राफ़्ट नहीं बन पाया: {why}।", $"Draft nahi ban paya: {why}.");

    public static string DefaultShotSubject(LanguageCode l, DateTimeOffset at) => L(l,
        "Screenshot " + at.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture), "स्क्रीनशॉट " + at.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture),
        "Screenshot " + at.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture));

    public static string DefaultShotBody(LanguageCode l) => L(l, "Please find the screenshot attached.", "स्क्रीनशॉट साथ में भेजा है।", "Screenshot saath mein bheja hai.");
}
