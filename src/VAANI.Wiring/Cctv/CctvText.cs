// Owner 2026-12-15 (CCTV + camera): what Vaani says, in English / Hindi / Hinglish (her voice is feminine: "karti hoon", "li", "dekhi").
// Passwords never appear in any of these texts.
using System.Globalization;
using VAANI.Core.Models;

namespace VAANI.Wiring.Cctv;

public static class CctvText
{
    internal static string L(LanguageCode l, string en, string hi, string hg) => l switch
    {
        LanguageCode.English => en,
        LanguageCode.Hindi => hi,
        _ => hg,
    };

    public static string Clock(DateTimeOffset t) => t.ToLocalTime().ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
    public static string Day(DateTimeOffset t) => t.ToLocalTime().ToString("d MMM", CultureInfo.InvariantCulture);

    public static string Seconds(TimeSpan d) => d.TotalSeconds < 90 ? $"{Math.Max(1, Math.Round(d.TotalSeconds))} s" : $"{Math.Round(d.TotalMinutes)} min";

    public static string NotConnected(LanguageCode l) => L(l, "The camera feature is not connected in this Vaani.", "इस वाणी में कैमरा सुविधा जुड़ी नहीं है।", "Is Vaani mein camera feature juda nahi hai.");

    public static string AutoStartBlocked(LanguageCode l) => L(l,
        "The CCTV watch was on when I closed, but the kill switch is on, so I did not start it. Release the kill switch and say \"watch the cameras\".",
        "पिछली बार CCTV निगरानी चालू थी, पर किल स्विच चालू है, इसलिए मैंने इसे शुरू नहीं किया। किल स्विच हटाकर \"कैमरों पर नज़र रखो\" बोलिए।",
        "Pichhli baar CCTV nigrani chalu thi, par kill switch on hai, isliye maine ise shuru nahi kiya. Kill switch hata kar \"cameras par nazar rakho\" boliye.");

    public static string NoCameras(LanguageCode l) => L(l,
        "No CCTV camera is added yet. Say for example: \"add CCTV camera Gate, IP 192.168.1.64, user admin, password ...\".",
        "अभी कोई CCTV कैमरा नहीं जोड़ा गया है। जैसे बोलिए: \"CCTV कैमरा Gate जोड़ो, IP 192.168.1.64, user admin, password ...\"।",
        "Abhi koi CCTV camera add nahi hai. Aise boliye: \"CCTV camera Gate add karo, IP 192.168.1.64, user admin, password ...\".");

    public static string WhichCamera(LanguageCode l, string? asked, IReadOnlyList<CameraEntry> all) => all.Count == 0 ? NoCameras(l) : L(l,
        $"Which camera{(string.IsNullOrWhiteSpace(asked) ? "" : $" (\"{asked}\" fits {(all.Count > 1 ? "none or several" : "none")})")}? I have: {Names(all)}.",
        $"कौन सा कैमरा{(string.IsNullOrWhiteSpace(asked) ? "" : $" (\"{asked}\" से पक्का नहीं हुआ)")}? मेरे पास हैं: {Names(all)}।",
        $"Kaunsa camera{(string.IsNullOrWhiteSpace(asked) ? "" : $" (\"{asked}\" se pakka nahi hua)")}? Mere paas hain: {Names(all)}.");

    public static string Names(IReadOnlyList<CameraEntry> all) => string.Join(", ", all.Select((c, i) => $"{i + 1}. {c.Name}"));

    /// <summary>Who: "Rahul", "Rahul and an unknown person", "an unknown person", or "someone" (no face seen / no face models).</summary>
    public static string Who(LanguageCode l, CctvEvent e)
    {
        var names = string.Join(L(l, " and ", " और ", " aur "), e.Known);
        var strangers = e.Strangers switch
        {
            0 => "",
            1 => L(l, "an unknown person", "एक अनजान व्यक्ति", "koi anjaan insaan"),
            var n => L(l, $"{n} unknown people", $"{n} अनजान लोग", $"{n} anjaan log"),
        };
        if (names.Length > 0 && strangers.Length > 0) return names + L(l, " and ", " और ", " aur ") + strangers;
        if (names.Length > 0) return names;
        if (strangers.Length > 0) return strangers;
        return L(l, "someone", "कोई", "koi");
    }

    private static string Came(LanguageCode l, CctvEvent e) => e.Known.Count + e.Strangers > 1 ? L(l, "have come", "आए हैं", "aaye hain") : L(l, "has come", "आया है", "aaya hai");

    public static string PersonScreen(LanguageCode l, CctvEvent e)
    {
        // owner 2026-12-15: no photo is kept by the watch (his NVR records), so the line names none
        var photo = e.Why == "no picture of the moment" ? " " + L(l, "(no picture came from the camera)", "(कैमरे से तस्वीर नहीं आई)", "(camera se picture nahi aayi)") : "";
        var noFace = e.Faces == 0 && e.ConfirmedBy.Contains("Vaani person detector")
            ? L(l, " (no face visible, so I cannot say who)", " (चेहरा नहीं दिखा, इसलिए कौन है नहीं बता सकती)", " (chehra nahi dikha, isliye kaun hai nahi bata sakti)") : "";
        return L(l, $"At {e.CameraName}: {Who(l, e)} {Came(l, e)} ({Clock(e.At)}){noFace}. Seen by: {By(l, e)}.{photo}",
            $"{e.CameraName} पर {Who(l, e)} {Came(l, e)} ({Clock(e.At)}){noFace}। पहचाना: {By(l, e)}।{photo}",
            $"{e.CameraName} par {Who(l, e)} {Came(l, e)} ({Clock(e.At)}){noFace}. Pehchana: {By(l, e)}.{photo}");
    }

    public static string PersonSpoken(LanguageCode l, CctvEvent e) => L(l,
        $"At {e.CameraName}, {Who(l, e)} {Came(l, e)}, {Clock(e.At)}.", $"{e.CameraName} पर {Who(l, e)} {Came(l, e)}, {Clock(e.At)}।", $"{e.CameraName} par {Who(l, e)} {Came(l, e)}, {Clock(e.At)}.");

    public static string IdentifiedScreen(LanguageCode l, CctvEvent e) => L(l,
        $"At {e.CameraName} I now see the face: it is {string.Join(" and ", e.Known)} ({Clock(e.At)}).",
        $"{e.CameraName} पर अब चेहरा दिखा: {string.Join(" और ", e.Known)} हैं ({Clock(e.At)})।",
        $"{e.CameraName} par ab chehra dikha: {string.Join(" aur ", e.Known)} hain ({Clock(e.At)}).");

    public static string IdentifiedSpoken(LanguageCode l, CctvEvent e) => L(l,
        $"It is {string.Join(" and ", e.Known)} at {e.CameraName}.", $"{e.CameraName} पर {string.Join(" और ", e.Known)} हैं।", $"{e.CameraName} par {string.Join(" aur ", e.Known)} hain.");

    public static string By(LanguageCode l, CctvEvent e) => e.ConfirmedBy.Count == 0 ? "?" : string.Join(" + ", e.ConfirmedBy.Select(b => b switch
    {
        "camera AI (human)" => L(l, "the camera's own human detection", "कैमरे की अपनी इंसान पहचान", "camera ki apni insaan pehchaan"),
        "Vaani picture check" => L(l, "my picture check", "मेरी तस्वीर जाँच", "meri picture check"),
        "Vaani person detector" => L(l, "my person detector", "मेरा व्यक्ति डिटेक्टर", "mera person detector"),
        _ => b,
    }));

    public static string HealthScreen(LanguageCode l, CctvEvent e) => e.Kind switch
    {
        CctvEventKind.Offline => L(l, $"Camera {e.CameraName} is not reachable ({e.Why}). I keep trying.", $"कैमरा {e.CameraName} से संपर्क नहीं हो रहा ({e.Why})। मैं कोशिश करती रहूँगी।",
            $"Camera {e.CameraName} se connect nahi ho raha ({e.Why}). Main koshish karti rahungi."),
        CctvEventKind.Online => L(l, $"Camera {e.CameraName} is connected again.", $"कैमरा {e.CameraName} फिर से जुड़ गया है।", $"Camera {e.CameraName} phir se jud gaya hai."),
        CctvEventKind.AuthFailed => L(l, $"Camera {e.CameraName} refused my login ({e.Why}). I stopped trying so the camera does not lock the account; add the camera again with the right password.",
            $"कैमरा {e.CameraName} ने मेरा लॉगिन मना किया ({e.Why})। अकाउंट लॉक न हो इसलिए मैंने कोशिश रोक दी; सही पासवर्ड के साथ कैमरा फिर से जोड़िए।",
            $"Camera {e.CameraName} ne mera login mana kiya ({e.Why}). Account lock na ho isliye maine koshish rok di; sahi password ke saath camera dobara add kijiye."),
        _ => "",
    };

    public static string HealthSpoken(LanguageCode l, CctvEvent e) => e.Kind switch
    {
        CctvEventKind.Offline => L(l, $"Camera {e.CameraName} is not reachable.", $"कैमरा {e.CameraName} से संपर्क नहीं हो रहा।", $"Camera {e.CameraName} se connect nahi ho raha."),
        CctvEventKind.Online => L(l, $"Camera {e.CameraName} is connected again.", $"कैमरा {e.CameraName} फिर से जुड़ गया।", $"Camera {e.CameraName} phir se jud gaya."),
        CctvEventKind.AuthFailed => L(l, $"Camera {e.CameraName} refused my login.", $"कैमरा {e.CameraName} ने लॉगिन मना किया।", $"Camera {e.CameraName} ne login mana kiya."),
        _ => "",
    };
}
