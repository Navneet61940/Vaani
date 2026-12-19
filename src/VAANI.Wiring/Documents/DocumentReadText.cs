// Owner 2026-12-15: what read_document says, in English / Hindi / Hinglish.
using System.Globalization;
using VAANI.Core.Models;

namespace VAANI.Wiring.Documents;

public static class DocumentReadText
{
    private static string L(LanguageCode l, string en, string hi, string hing) => l switch { LanguageCode.English => en, LanguageCode.Hindi => hi, _ => hing };

    private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    public static string Title(LanguageCode l, string name) => L(l, $"Reading {name}", $"{name} पढ़ रही हूँ", $"{name} padh rahi hoon");

    public static string Starting(LanguageCode l, string name) => L(l,
        $"I am reading {name} here on this PC; the answer comes when every part is read.",
        $"मैं {name} इसी PC पर पढ़ रही हूँ; हर हिस्सा पढ़ने के बाद जवाब दूँगी।",
        $"Main {name} isi PC par padh rahi hoon; har hissa padhne ke baad jawab doongi.");

    public static string DefaultQuestion(LanguageCode l) => L(l, "What is in it? Give a clear summary.", "इसमें क्या है? साफ़ सारांश दीजिए।", "Ismein kya hai? Saaf summary do.");

    public static string NotConnected(LanguageCode l) => L(l,
        "I cannot read documents and answer right now: no brain is connected.",
        "अभी मैं दस्तावेज़ पढ़कर जवाब नहीं दे सकती: कोई ब्रेन जुड़ा नहीं है।",
        "Abhi main document padh kar jawab nahi de sakti: koi brain juda nahi hai.");

    public static string BadTarget(LanguageCode l, string why) => L(l, $"I cannot read that: {why}.", $"मैं उसे नहीं पढ़ सकती: {why}।", $"Main use nahi padh sakti: {why}.");

    public static string NothingReadable(LanguageCode l, int files, IReadOnlyList<string> noText)
    {
        var list = string.Join("\n", noText.Select(x => "- " + x));
        return L(l, $"I found no readable text in {files} file(s):\n{list}",
            $"{files} फ़ाइल(ों) में पढ़ने लायक टेक्स्ट नहीं मिला:\n{list}",
            $"{files} file(s) mein padhne laayak text nahi mila:\n{list}");
    }

    public static string NotFound(LanguageCode l, string question) => L(l,
        $"I read every part of the files and found nothing about: {question}",
        $"मैंने फ़ाइलों का हर हिस्सा पढ़ा; इस बारे में कुछ नहीं मिला: {question}",
        $"Maine files ka har hissa padha; is baare mein kuch nahi mila: {question}");

    public static string PauseMemory(LanguageCode l, double freeGb) => L(l,
        $"Reading paused: the PC is low on memory ({freeGb:0.0} GB free). I continue when memory is back.",
        $"पढ़ना रुका है: PC की मेमोरी कम है ({freeGb:0.0} GB खाली)। मेमोरी लौटते ही जारी रखूँगी।",
        $"Padhna ruka hai: PC ki memory kam hai ({freeGb:0.0} GB free). Memory wapas aate hi jaari rakhoongi.");

    public static string PauseBrain(LanguageCode l, string why) => L(l,
        $"Reading paused: the brain is not answering ({why}). I keep trying; say stop to end it.",
        $"पढ़ना रुका है: ब्रेन जवाब नहीं दे रहा ({why})। मैं कोशिश करती रहूँगी; रोकना हो तो stop कहिए।",
        $"Padhna ruka hai: brain jawab nahi de raha ({why}). Main koshish karti rahoongi; rokna ho to stop boliye.");

    public static string Resumed(LanguageCode l) => L(l, "The brain answers again; reading goes on.", "ब्रेन फिर जवाब दे रहा है; पढ़ना जारी है।", "Brain phir jawab de raha hai; padhna jaari hai.");

    public static string Footer(LanguageCode l, DocumentReadReport r)
    {
        var read = r.FilesRead.Count == 1 ? r.FilesRead[0] : r.FilesRead.Count.ToString(CultureInfo.InvariantCulture);
        var line = L(l, $"Read: {read} ({N(r.Characters)} characters in {r.Parts} part(s), {r.ModelCalls} brain call(s), all on this PC).",
            $"पढ़ा: {read} ({N(r.Characters)} अक्षर, {r.Parts} हिस्से, {r.ModelCalls} ब्रेन कॉल, सब इसी PC पर)।",
            $"Padha: {read} ({N(r.Characters)} characters, {r.Parts} hisse, {r.ModelCalls} brain calls, sab isi PC par).");
        if (r.NoText.Count > 0)
            line += "\n" + L(l, "No text in: ", "इनमें टेक्स्ट नहीं मिला: ", "Inmein text nahi mila: ") + string.Join("; ", r.NoText);
        if (r.NewTypes.Count > 0)
        {
            var t = string.Join(", ", r.NewTypes);
            line += "\n" + L(l, $"I have no proper reader for {t} yet. I can write and test one myself: say \"make a reader for {t}\".",
                $"{t} के लिए मेरे पास अभी सही रीडर नहीं है। मैं खुद बनाकर जाँच सकती हूँ: बोलिए \"{t} का रीडर बनाओ\"।",
                $"{t} ke liye mere paas abhi sahi reader nahi hai. Main khud bana kar test kar sakti hoon: boliye \"{t} ka reader banao\".");
        }
        return line;
    }
}
