namespace VAANI.Shell.Theme;

/// <summary>
/// UI strings of the Live Preview window (owner 2026-12-15; partial of UiText, merged lazily like the other extension tables).
/// Format: (Key, English, Hindi in Devanagari, Hinglish in Roman letters). Prefix: preview.
/// </summary>
public static partial class UiText
{
    private static readonly (string Key, string En, string Hi, string Hinglish)[] PreviewEntries =
    {
        ("preview.window.title", "Vaani - Live preview", "Vaani - लाइव प्रीव्यू", "Vaani - Live preview"),
        ("preview.heading", "Live preview", "लाइव प्रीव्यू", "Live preview"),
        ("preview.change.title", "Last change", "आख़िरी बदलाव", "Aakhri badlav"),
        ("preview.live.title", "Live view", "लाइव व्यू", "Live view"),
        ("preview.files.title", "Changed files", "बदली गई फ़ाइलें", "Badli gayi files"),
        ("preview.test.title", "Last test", "आख़िरी टेस्ट", "Aakhri test"),
        ("preview.idle", "No code work is running. When Vaani changes code, it appears here live.",
            "अभी कोई कोड का काम नहीं चल रहा। Vaani कोड बदलेगी तो वह यहाँ लाइव दिखेगा।",
            "Abhi koi code ka kaam nahi chal raha. Vaani code badlegi to woh yahan live dikhega."),
        ("preview.status.running", "Working", "काम चल रहा है", "Kaam chal raha hai"),
        ("preview.status.done", "Finished", "पूरा हुआ", "Poora hua"),
        ("preview.status.stopped", "Ended: {0}", "रुका: {0}", "Ruka: {0}"),
        ("preview.status.watching", "Showing the folder", "फ़ोल्डर दिख रहा है", "Folder dikh raha hai"),
        ("preview.nochange", "No change yet: this is the page as it is now.", "अभी कोई बदलाव नहीं: पेज अभी जैसा है वैसा दिख रहा है।",
            "Abhi koi badlav nahi: page abhi jaisa hai waisa dikh raha hai."),
        ("preview.nofile", "No file has been changed yet.", "अभी कोई फ़ाइल नहीं बदली।", "Abhi koi file nahi badli."),
        ("preview.counts", "+{0} / -{1} lines", "+{0} / -{1} लाइनें", "+{0} / -{1} lines"),
        ("preview.counts.inexact", "+{0} / -{1} lines (shown as replaced)", "+{0} / -{1} लाइनें (पूरी बदली दिखाई)", "+{0} / -{1} lines (poori badli dikhayi)"),
        ("preview.edits", "{0} edits so far", "अब तक {0} बदलाव", "Ab tak {0} badlav"),
        ("preview.nolive", "This project has no web page to show (no index.html). The changed files and the last test are shown instead.",
            "इस प्रोजेक्ट में दिखाने को कोई वेब पेज नहीं है (index.html नहीं)। इसलिए बदली फ़ाइलें और आख़िरी टेस्ट दिख रहे हैं।",
            "Is project mein dikhane ko koi web page nahi hai (index.html nahi). Isliye badli files aur aakhri test dikh rahe hain."),
        ("preview.notest", "No test has run yet.", "अभी कोई टेस्ट नहीं चला।", "Abhi koi test nahi chala."),
        ("preview.test.passed", "Passed: {0}", "पास: {0}", "Pass: {0}"),
        ("preview.test.failed", "Failed: {0}", "फ़ेल: {0}", "Fail: {0}"),
        ("preview.test.notrun", "Could not run: {0}", "चल नहीं पाया: {0}", "Chal nahi paaya: {0}"),
        ("preview.web.missing", "The page cannot be shown: the WebView2 runtime of Windows is not available ({0}).",
            "पेज नहीं दिखा सकती: Windows का WebView2 runtime उपलब्ध नहीं है ({0})।",
            "Page nahi dikha sakti: Windows ka WebView2 runtime available nahi hai ({0})."),
        ("preview.web.blocked", "Kept inside the project: a link to {0} was not opened.", "प्रोजेक्ट के अंदर ही रखा: {0} का लिंक नहीं खोला।",
            "Project ke andar hi rakha: {0} ka link nahi khola."),
    };
}
