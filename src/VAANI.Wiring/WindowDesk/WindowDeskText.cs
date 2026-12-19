// Owner 2026-12-15 (Window Desk): what window_list / window_arrange / work_back / work_forward / work_trail say, in English / Hindi / Hinglish. Female first person.
using System.Globalization;
using VAANI.Core.Models;
using VAANI.Native.Screen;

namespace VAANI.Wiring.WindowDesk;

public static class WindowDeskText
{
    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.English => en, LanguageCode.Hindi => hi, _ => hg };
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static string NotConnected(LanguageCode l) => L(l, "I cannot reach the screen on this computer right now.", "अभी मैं इस कंप्यूटर की स्क्रीन तक नहीं पहुँच पा रही।", "Abhi main is computer ki screen tak nahi pahunch pa rahi.");

    public static string LayoutName(LanguageCode l, string layout) => layout switch
    {
        "left_right" => L(l, "side by side", "अगल-बगल", "baju baju"),
        "top_bottom" => L(l, "one above the other", "ऊपर-नीचे", "upar neeche"),
        "grid" => L(l, "in a grid", "ग्रिड में", "grid mein"),
        "cascade" => L(l, "in a cascade", "सीढ़ीनुमा", "cascade mein"),
        "left" => L(l, "on the left half", "बाएँ आधे हिस्से में", "left half mein"),
        "right" => L(l, "on the right half", "दाएँ आधे हिस्से में", "right half mein"),
        "top" => L(l, "on the top half", "ऊपर के आधे हिस्से में", "upar ke half mein"),
        "bottom" => L(l, "on the bottom half", "नीचे के आधे हिस्से में", "neeche ke half mein"),
        "center" => L(l, "in the centre", "बीच में", "beech mein"),
        "maximize" => L(l, "maximised", "पूरी स्क्रीन पर", "poori screen par"),
        "minimize" => L(l, "minimised", "छोटा (minimize)", "minimize"),
        "restore" => L(l, "restored", "पहले जैसी", "pehle jaisi"),
        _ => L(l, "in front", "सामने", "saamne"),
    };

    private static string Names(IEnumerable<WindowLine> lines, int max = 4)
    {
        var t = lines.Select(x => "\"" + (x.Title.Length > 30 ? x.Title[..30] : x.Title) + "\"").ToList();
        return t.Count <= max ? string.Join(", ", t) : string.Join(", ", t.Take(max)) + " +" + N(t.Count - max);
    }

    public static string Arranged(LanguageCode l, ArrangeOutcome o)
    {
        var ok = o.Lines.Where(x => x.Outcome != TrailOutcome.Failed).ToList();
        var failed = o.Lines.Where(x => x.Outcome == TrailOutcome.Failed).ToList();
        var constrained = o.Lines.Where(x => x.Outcome == TrailOutcome.Constrained).ToList();
        var s = o.Layout == "focus"
            ? L(l, $"{Names(ok)} is in front. ", $"{Names(ok)} सामने है। ", $"{Names(ok)} saamne hai. ")
            : L(l, $"Done: {Names(ok)} {LayoutName(l, o.Layout)}. ", $"हो गया: {Names(ok)} {LayoutName(l, o.Layout)}। ", $"Ho gaya: {Names(ok)} {LayoutName(l, o.Layout)}. ");
        if (constrained.Count > 0)
            s += L(l, $"{Names(constrained)} kept a slightly different size (that app has its own limit). ", $"{Names(constrained)} ने अपना थोड़ा अलग साइज़ रखा (उस ऐप की अपनी सीमा है)। ", $"{Names(constrained)} ne apna thoda alag size rakha (us app ki apni limit hai). ");
        if (failed.Count > 0)
            s += L(l, $"I could not move {Names(failed)}. ", $"मैं {Names(failed)} को नहीं हिला पाई। ", $"Main {Names(failed)} ko nahi hila paayi. ");
        if (o.DroppedForward)
            s += L(l, "The steps I had undone are gone now. ", "जो कदम मैंने वापस किए थे, वे अब नहीं रहे। ", "Jo steps maine wapas kiye the, woh ab nahi rahe. ");
        return s.Trim();
    }

    public static string ArrangeFailed(LanguageCode l, ArrangeOutcome o) => o.Error switch
    {
        DeskError.UnknownLayout => L(l, "I do not know that arrangement. I can do side by side, one above the other, grid, cascade, left / right / top / bottom half, centre, maximise, minimise, restore or bring to front.",
            "मैं यह तरीका नहीं जानती। मैं अगल-बगल, ऊपर-नीचे, ग्रिड, cascade, आधा हिस्सा, बीच में, maximize, minimize, restore या सामने लाना कर सकती हूँ।",
            "Yeh tareeka main nahi jaanti. Main baju baju, upar neeche, grid, cascade, left / right / top / bottom half, beech mein, maximize, minimize, restore ya saamne lana kar sakti hoon."),
        DeskError.NoWindows => L(l, "I do not see a window I can arrange right now.", "अभी मुझे कोई ऐसी विंडो नहीं दिख रही जिसे मैं सजा सकूँ।", "Abhi mujhe koi aisi window nahi dikh rahi jise main arrange kar sakun."),
        DeskError.NotFound => L(l, $"I could not find: {string.Join(", ", o.Missing ?? Array.Empty<string>())}. Say \"which windows are open\" and I will list them.",
            $"मुझे ये नहीं मिलीं: {string.Join(", ", o.Missing ?? Array.Empty<string>())}। \"कौन सी विंडो खुली हैं\" कहें, मैं बता दूँगी।",
            $"Mujhe yeh nahi mili: {string.Join(", ", o.Missing ?? Array.Empty<string>())}. \"Kaun si windows khuli hain\" bolo, main bata dungi."),
        DeskError.TooMany => L(l, $"{o.Info} windows are too many to fit that way on the screen.", $"{o.Info} विंडो इस तरह स्क्रीन पर नहीं आ सकतीं।", $"{o.Info} windows is tarah screen par nahi aa sakti."),
        DeskError.BadMonitor => L(l, $"There is no such monitor. I see {o.Info}.", $"ऐसा कोई मॉनिटर नहीं है। मुझे {o.Info} दिख रहे हैं।", $"Aisa koi monitor nahi hai. Mujhe {o.Info} dikh rahe hain."),
        DeskError.AllFailed => L(l, "The windows did not move (they may be busy or protected).", "विंडो नहीं हिलीं (वे व्यस्त या सुरक्षित हो सकती हैं)।", "Windows nahi hili (woh busy ya protected ho sakti hain)."),
        _ => NotConnected(l),
    };

    public static string Listed(LanguageCode l, IReadOnlyList<ListedWindow> ws, bool popupsOnly)
    {
        if (ws.Count == 0) return popupsOnly ? L(l, "No pop-up or dialog is open.", "कोई पॉप-अप या डायलॉग खुला नहीं है।", "Koi popup ya dialog khula nahi hai.")
            : L(l, "I see no open windows.", "मुझे कोई खुली विंडो नहीं दिख रही।", "Mujhe koi khuli window nahi dikh rahi.");
        var shown = ws.Take(8).Select(w => $"{N(w.N)}. {(w.Title.Length > 40 ? w.Title[..40] : w.Title)} ({w.App}{(w.Popup ? ", popup" : "")}{(w.State != DeskShow.Normal ? ", " + w.State.ToString().ToLowerInvariant() : "")}{(w.Monitor > 1 ? ", monitor " + N(w.Monitor) : "")})");
        var more = ws.Count > 8 ? L(l, $" and {N(ws.Count - 8)} more", $" और {N(ws.Count - 8)}", $" aur {N(ws.Count - 8)}") : "";
        var head = popupsOnly ? L(l, $"{N(ws.Count)} pop-up(s): ", $"{N(ws.Count)} पॉप-अप: ", $"{N(ws.Count)} popup: ") : L(l, $"{N(ws.Count)} windows open: ", $"{N(ws.Count)} विंडो खुली हैं: ", $"{N(ws.Count)} windows khuli hain: ");
        return head + string.Join("; ", shown) + more + ".";
    }

    public static string Moved(LanguageCode l, bool back, TrailMove m)
    {
        if (!m.Ok)
            return m.Detail switch
            {
                "nothing to go back to" => L(l, "There is nothing to go back to.", "पीछे जाने के लिए कुछ नहीं है।", "Wapas jaane ke liye kuch nahi hai."),
                "nothing to go forward to" => L(l, "There is nothing to go forward to.", "आगे जाने के लिए कुछ नहीं है।", "Aage jaane ke liye kuch nahi hai."),
                "the windows did not answer" => L(l, "The windows did not answer, so I changed nothing.", "विंडो ने जवाब नहीं दिया, इसलिए मैंने कुछ नहीं बदला।", "Windows ne jawab nahi diya, isliye maine kuch nahi badla."),
                _ => back ? L(l, "I can only go back over things I cannot undo (like opening an app).", "पीछे सिर्फ़ वही बचा है जो मैं वापस नहीं कर सकती (जैसे ऐप खोलना)।", "Peeche sirf woh bacha hai jo main wapas nahi kar sakti (jaise app kholna).")
                    : L(l, "Ahead there is only something I cannot redo (like opening an app).", "आगे सिर्फ़ वही है जो मैं दोबारा नहीं कर सकती (जैसे ऐप खोलना)।", "Aage sirf woh hai jo main dobara nahi kar sakti (jaise app kholna)."),
            };
        var restored = m.Applied.Where(a => a.Outcome is TrailOutcome.Restored or TrailOutcome.Constrained).Select(a => "\"" + (a.Title.Length > 30 ? a.Title[..30] : a.Title) + "\"").Distinct().ToList();
        var closed = m.Applied.Where(a => a.Outcome == TrailOutcome.Closed).Select(a => "\"" + (a.Title.Length > 30 ? a.Title[..30] : a.Title) + "\"").Distinct().ToList();
        var failed = m.Applied.Where(a => a.Outcome == TrailOutcome.Failed).Select(a => "\"" + (a.Title.Length > 30 ? a.Title[..30] : a.Title) + "\"").Distinct().ToList();
        var s = back
            ? L(l, $"Went back {N(m.Moved)} step(s): {string.Join(", ", restored)} {(restored.Count == 1 ? "is" : "are")} as before. ", $"{N(m.Moved)} कदम पीछे गई: {string.Join(", ", restored)} पहले जैसी हैं। ", $"{N(m.Moved)} step wapas gayi: {string.Join(", ", restored)} pehle jaisi hain. ")
            : L(l, $"Went forward {N(m.Moved)} step(s): {string.Join(", ", restored)} {(restored.Count == 1 ? "is" : "are")} as arranged. ", $"{N(m.Moved)} कदम आगे गई: {string.Join(", ", restored)} जैसी सजाई थीं वैसी हैं। ", $"{N(m.Moved)} step aage gayi: {string.Join(", ", restored)} jaisi arrange ki thi waisi hain. ");
        if (restored.Count == 0) s = back ? L(l, "Went back, but none of those windows could be restored. ", "पीछे गई, पर उनमें से कोई विंडो वापस नहीं हो पाई। ", "Peeche gayi, par un mein se koi window wapas nahi ho paayi. ")
            : L(l, "Went forward, but none of those windows could be set again. ", "आगे गई, पर उनमें से कोई विंडो दोबारा नहीं सज पाई। ", "Aage gayi, par un mein se koi window dobara set nahi ho paayi. ");
        if (closed.Count > 0) s += L(l, $"{string.Join(", ", closed)} {(closed.Count == 1 ? "is" : "are")} closed now, so I could not restore it. ", $"{string.Join(", ", closed)} अब बंद है, इसलिए वापस नहीं कर पाई। ", $"{string.Join(", ", closed)} ab band hai, isliye wapas nahi kar paayi. ");
        if (failed.Count > 0) s += L(l, $"{string.Join(", ", failed)} did not answer. ", $"{string.Join(", ", failed)} ने जवाब नहीं दिया। ", $"{string.Join(", ", failed)} ne jawab nahi diya. ");
        if (m.PassedOver.Count > 0)
            s += L(l, $"I did not undo: {string.Join("; ", m.PassedOver.Take(3))} (I never close an app for you). ", $"मैंने वापस नहीं किया: {string.Join("; ", m.PassedOver.Take(3))} (मैं आपके लिए कोई ऐप बंद नहीं करती)। ", $"Maine wapas nahi kiya: {string.Join("; ", m.PassedOver.Take(3))} (main aapke liye koi app band nahi karti). ");
        return s.Trim();
    }

    public static string Trail(LanguageCode l, TrailView v)
    {
        if (v.Total == 0) return L(l, "I have not moved any windows yet.", "मैंने अभी तक कोई विंडो नहीं हिलाई।", "Maine abhi tak koi window nahi hilayi.");
        var lines = v.Recent.Select((s, i) => (s, idx: v.Total - v.Recent.Count + i + 1)).Select(x => $"{N(x.idx)}. {x.s.Description}{(x.s.Reversible ? "" : " (cannot be undone)")}{(x.idx == v.Cursor ? "  <- here" : "")}");
        var where = L(l, $"{N(v.Total)} step(s), I am at step {N(v.Cursor)}. ", $"{N(v.Total)} कदम, मैं कदम {N(v.Cursor)} पर हूँ। ", $"{N(v.Total)} step, main step {N(v.Cursor)} par hoon. ");
        var ways = (v.CanBack ? L(l, "I can go back. ", "मैं पीछे जा सकती हूँ। ", "Main wapas ja sakti hoon. ") : "") + (v.CanForward ? L(l, "I can go forward. ", "मैं आगे जा सकती हूँ। ", "Main aage ja sakti hoon. ") : "");
        return where + ways + string.Join(" | ", lines) + (v.LoadNote is { } n ? " (" + n + ")" : "");
    }
}
