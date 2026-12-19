// RF 2026-12-14: everything the person reads or hears from the repo-fix path, in English / Hindi (Devanagari) / Hinglish (Roman), female first person.
// The card text is the GRANT: it names the folder and says exactly what she may and may not do there.
using VAANI.Core.Models;

namespace VAANI.Wiring.RepoFix;

public static class RepoFixText
{
    public static string L(LanguageCode l, string en, string hi, string hg) => l switch
    {
        LanguageCode.English => en,
        LanguageCode.Hindi => hi,
        _ => hg,
    };

    private static string Clip(string? s, int n)
    {
        var t = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        while (t.Contains("  ", StringComparison.Ordinal)) t = t.Replace("  ", " ", StringComparison.Ordinal);
        return t.Length <= n ? t : t[..n].TrimEnd() + "...";
    }

    /// <summary>The ONE confirmation card (a single question at the end).</summary>
    public static string Card(LanguageCode l, string folder, string task, bool tests) => L(l,
        $"Code task in the folder {folder}: \"{Clip(task, 320)}\".\n"
        + $"If you say yes, for this task only (until it is done, or until you stop it with Stop) I may read the files in that folder and edit them; I keep a backup of every file I change in my own work area. "
        + "I will not touch anything outside that folder, delete nothing, use no network, install nothing, and not commit or push with git."
        + (tests ? " I may run the project's own tests in that folder (this runs the project's code) in a separate process with a time limit and without your keys or secrets; I will show the exact command." : "")
        + "\nShall I start?",
        $"फ़ोल्डर {folder} में कोड का काम: \"{Clip(task, 320)}\"।\n"
        + $"अगर आप हाँ कहें, तो सिर्फ़ इस काम के लिए (काम पूरा होने तक, या जब तक आप रोकें नहीं) मैं उस फ़ोल्डर की फ़ाइलें पढ़ और बदल सकती हूँ; हर बदली हुई फ़ाइल का बैकअप मैं अपने काम के फ़ोल्डर में रखूँगी। "
        + "उस फ़ोल्डर के बाहर कुछ नहीं छुऊँगी, कुछ डिलीट नहीं करूँगी, नेटवर्क इस्तेमाल नहीं करूँगी, कुछ इंस्टॉल नहीं करूँगी, और git commit या push नहीं करूँगी।"
        + (tests ? " उस फ़ोल्डर में प्रोजेक्ट के अपने टेस्ट चला सकती हूँ (इससे प्रोजेक्ट का कोड चलता है), अलग प्रोसेस में, समय-सीमा के साथ, आपकी कुंजियों या राज़ के बिना; सटीक कमांड दिखाऊँगी।" : "")
        + "\nक्या मैं शुरू करूँ?",
        $"Folder {folder} mein code ka kaam: \"{Clip(task, 320)}\".\n"
        + $"Agar aap haan kahein, to sirf is kaam ke liye (kaam poora hone tak, ya jab tak aap Stop na karein) main us folder ki files padh aur badal sakti hoon; har badli hui file ka backup main apne work area mein rakhungi. "
        + "Us folder ke bahar kuch nahi chhuungi, kuch delete nahi karungi, network use nahi karungi, kuch install nahi karungi, aur git commit ya push nahi karungi."
        + (tests ? " Us folder mein project ke apne tests chala sakti hoon (isse project ka code chalta hai), alag process mein, time limit ke saath, aapki keys ya secrets ke bina; exact command dikhaungi." : "")
        + "\nKya main shuru karun?");

    public static string Starting(LanguageCode l, string folder) => L(l,
        $"Thank you. I am starting on the code in {folder}; you can follow it in my work list and stop it there at any time.",
        $"धन्यवाद। मैं {folder} के कोड पर काम शुरू कर रही हूँ; आप इसे मेरी काम की सूची में देख सकते हैं और कभी भी रोक सकते हैं।",
        $"Shukriya. Main {folder} ke code par kaam shuru kar rahi hoon; aap ise meri work list mein dekh sakte hain aur kabhi bhi rok sakte hain.");

    public static string Title(LanguageCode l, string folderName) => L(l, $"Code fix in {folderName}", $"{folderName} में कोड सुधार", $"{folderName} mein code fix");

    public static string BadFolder(LanguageCode l, string why) => L(l,
        $"I cannot work in that folder: {why}. Tell me the full path of the project folder, for example D:\\code\\myapp.",
        $"मैं उस फ़ोल्डर में काम नहीं कर सकती: {why}। प्रोजेक्ट फ़ोल्डर का पूरा पता बताइए, जैसे D:\\code\\myapp।",
        $"Main us folder mein kaam nahi kar sakti: {why}. Project folder ka poora path bata dein, jaise D:\\code\\myapp.");

    public static string NoTask(LanguageCode l) => L(l,
        "What should I change in that folder? Tell me the bug or the change in a sentence.",
        "उस फ़ोल्डर में मैं क्या बदलूँ? बग या बदलाव एक वाक्य में बताइए।",
        "Us folder mein main kya badlun? Bug ya badlav ek sentence mein bata dein.");

    public static string NeedsYes(LanguageCode l) => L(l,
        "Working on code in a folder needs your yes first, so I did nothing.",
        "किसी फ़ोल्डर के कोड पर काम करने के लिए पहले आपकी हाँ चाहिए, इसलिए मैंने कुछ नहीं किया।",
        "Kisi folder ke code par kaam karne ke liye pehle aapki haan chahiye, isliye maine kuch nahi kiya.");

    public static string NotConnected(LanguageCode l) => L(l,
        "Working on code in a folder is not connected in this Vaani.",
        "इस Vaani में फ़ोल्डर के कोड पर काम करना जुड़ा नहीं है।",
        "Is Vaani mein folder ke code par kaam karna connected nahi hai.");

    // ---- the final report (built from the ledger, never from the model's claims) ----

    public static string Changed(LanguageCode l, string folder, IReadOnlyList<string> files) => L(l,
        $"I changed {files.Count} file(s) in {folder}: {string.Join(", ", files)} (each one read back after writing).",
        $"मैंने {folder} में {files.Count} फ़ाइल(ें) बदलीं: {string.Join(", ", files)} (लिखने के बाद हर एक को पढ़कर जाँचा)।",
        $"Maine {folder} mein {files.Count} file(s) badli: {string.Join(", ", files)} (likhne ke baad har ek ko padhkar check kiya).");

    public static string NothingChanged(LanguageCode l, string folder) => L(l,
        $"I did not change any file in {folder}; the folder is exactly as before.",
        $"मैंने {folder} में कोई फ़ाइल नहीं बदली; फ़ोल्डर पहले जैसा ही है।",
        $"Maine {folder} mein koi file nahi badli; folder pehle jaisa hi hai.");

    public static string TestsPassed(LanguageCode l, string cmd, string summary) => L(l,
        $"Tests: I ran `{cmd}` after my last change: {summary}.",
        $"टेस्ट: अपने आख़िरी बदलाव के बाद मैंने `{cmd}` चलाया: {summary}।",
        $"Tests: apne aakhri badlav ke baad maine `{cmd}` chalaya: {summary}.");

    public static string TestsFailed(LanguageCode l, string cmd, string summary) => L(l,
        $"Tests: I ran `{cmd}` after my last change and it did NOT pass: {summary}. So I cannot say the bug is fixed.",
        $"टेस्ट: अपने आख़िरी बदलाव के बाद मैंने `{cmd}` चलाया और वह पास नहीं हुआ: {summary}। इसलिए मैं नहीं कह सकती कि बग ठीक हो गया।",
        $"Tests: apne aakhri badlav ke baad maine `{cmd}` chalaya aur woh pass nahi hua: {summary}. Isliye main nahi keh sakti ki bug theek ho gaya.");

    public static string TestsBefore(LanguageCode l, string cmd, string summary) => L(l,
        $"Tests: my last test run (`{cmd}`: {summary}) was BEFORE my last change, so the final code is not tested.",
        $"टेस्ट: मेरा आख़िरी टेस्ट (`{cmd}`: {summary}) मेरे आख़िरी बदलाव से पहले था, इसलिए आख़िरी कोड टेस्ट नहीं हुआ।",
        $"Tests: mera aakhri test (`{cmd}`: {summary}) mere aakhri badlav se pehle tha, isliye aakhri code test nahi hua.");

    public static string TestsNotRun(LanguageCode l) => L(l,
        "Tests: I did not run any tests, so I cannot say for sure that the bug is fixed; please run the project's tests.",
        "टेस्ट: मैंने कोई टेस्ट नहीं चलाया, इसलिए पक्का नहीं कह सकती कि बग ठीक हो गया; कृपया प्रोजेक्ट के टेस्ट चलाइए।",
        "Tests: maine koi test nahi chalaya, isliye pakka nahi keh sakti ki bug theek ho gaya; please project ke tests chala lein.");

    public static string TestsCouldNotRun(LanguageCode l, string cmd, string summary) => L(l,
        $"Tests: I tried `{cmd}` but it could not run properly ({summary}), so the change is not tested.",
        $"टेस्ट: मैंने `{cmd}` चलाने की कोशिश की पर वह ठीक से नहीं चला ({summary}), इसलिए बदलाव टेस्ट नहीं हुआ।",
        $"Tests: maine `{cmd}` chalane ki koshish ki par woh theek se nahi chala ({summary}), isliye badlav test nahi hua.");

    public static string SyntaxOk(LanguageCode l, int n) => L(l,
        $"My own syntax check of the {n} changed Python file(s) passed (python can parse them); that is not a test of the behaviour.",
        $"बदली गई {n} Python फ़ाइल(ों) का मेरा अपना सिंटैक्स चेक पास हुआ (python उन्हें पढ़ पाता है); यह व्यवहार का टेस्ट नहीं है।",
        $"Badli gayi {n} Python file(s) ka mera apna syntax check pass hua (python unhe parse kar pata hai); yeh behaviour ka test nahi hai.");

    public static string SyntaxFailed(LanguageCode l, string files) => L(l,
        $"Warning: my syntax check FAILED for {files}: python cannot parse it as it is now.",
        $"चेतावनी: {files} का मेरा सिंटैक्स चेक फ़ेल हुआ: python इसे अभी पढ़ नहीं पाता।",
        $"Dhyan dein: {files} ka mera syntax check FAIL hua: python ise abhi parse nahi kar pata.");

    public static string Note(LanguageCode l, string summary) => L(l,
        $"My note on the change: {summary}",
        $"बदलाव पर मेरा नोट: {summary}",
        $"Badlav par mera note: {summary}");

    public static string NoteUnconfirmed(LanguageCode l, string summary) => L(l,
        $"My note on the change (not confirmed by a passing test): {summary}",
        $"बदलाव पर मेरा नोट (किसी पास हुए टेस्ट से पुष्टि नहीं): {summary}",
        $"Badlav par mera note (kisi pass hue test se confirm nahi): {summary}");

    public static string SeeDiff(LanguageCode l, string backups) => L(l,
        $"You can see every change with `git diff` in that folder. The originals are in {backups}.",
        $"हर बदलाव आप उस फ़ोल्डर में `git diff` से देख सकते हैं। मूल फ़ाइलें {backups} में हैं।",
        $"Har badlav aap us folder mein `git diff` se dekh sakte hain. Original files {backups} mein hain.");

    public static string Unfinished(LanguageCode l, string why) => L(l,
        $"Unfinished: {why}.",
        $"अधूरा: {why}।",
        $"Adhoora: {why}.");

    public static string GaveUp(LanguageCode l, string why) => L(l,
        $"I stopped without finishing: {why}.",
        $"मैंने काम पूरा किए बिना रोका: {why}।",
        $"Maine kaam poora kiye bina roka: {why}.");

    public static string Stats(LanguageCode l, int steps, TimeSpan t) => L(l,
        $"({steps} steps, {Minutes(t)}.)",
        $"({steps} कदम, {Minutes(t)}।)",
        $"({steps} steps, {Minutes(t)}.)");

    private static string Minutes(TimeSpan t) => t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0.#} min" : $"{t.TotalSeconds:0} s";

    // the reasons of an unfinished run, in the person's language
    public static string WhySteps(LanguageCode l, int n) => L(l, $"I used all {n} steps", $"मेरे सारे {n} कदम ख़त्म हो गए", $"mere saare {n} steps khatam ho gaye");
    public static string WhyTime(LanguageCode l, TimeSpan t) => L(l, $"the time limit of {(int)t.TotalMinutes} minutes was reached", $"{(int)t.TotalMinutes} मिनट की समय-सीमा पूरी हो गई", $"{(int)t.TotalMinutes} minute ki time limit poori ho gayi");
    public static string WhyBrain(LanguageCode l) => L(l, "my thinking model stopped answering", "मेरा दिमाग़ (मॉडल) जवाब नहीं दे रहा था", "mera dimaag (model) jawab nahi de raha tha");
    public static string WhyUnusable(LanguageCode l) => L(l, "my thinking model's answers could not be used", "मेरे दिमाग़ (मॉडल) के जवाब इस्तेमाल नहीं हो सके", "mere dimaag (model) ke jawab use nahi ho sake");
    public static string WhyNoProgress(LanguageCode l, int n) => L(l,
        $"for {n} steps in a row I found nothing new and changed nothing, so I stopped instead of going round in circles",
        $"लगातार {n} कदमों तक मुझे कुछ नया नहीं मिला और कुछ नहीं बदला, इसलिए गोल-गोल घूमने के बजाय मैंने रोक दिया",
        $"lagatar {n} steps tak mujhe kuch naya nahi mila aur kuch nahi badla, isliye gol-gol ghoomne ke bajaye maine rok diya");
    public static string PauseMemory(LanguageCode l, double free, double min) => L(l,
        $"only {free:0.0} GB of memory commit is free (I pause below {min:0.#} GB to protect the computer)",
        $"सिर्फ़ {free:0.0} GB मेमोरी कमिट बची है (कंप्यूटर को बचाने के लिए {min:0.#} GB से नीचे मैं रुकती हूँ)",
        $"sirf {free:0.0} GB memory commit free hai (computer ko bachane ke liye {min:0.#} GB se neeche main rukti hoon)");
    public static string PauseBrain(LanguageCode l, string why) => L(l,
        $"{why}, even after retrying",
        $"{why}, दोबारा कोशिश के बाद भी",
        $"{why}, dobara koshish ke baad bhi");
    public static string Pausing(LanguageCode l, string why) => L(l,
        $"I paused the code task: {why}. My notes are saved; I go on by myself as soon as this clears. Press Stop on the work item to end it instead.",
        $"मैंने कोड का काम रोका है: {why}। मेरे नोट्स सेव हैं; यह ठीक होते ही मैं खुद आगे बढ़ूँगी। ख़त्म करना हो तो काम पर Stop दबाइए।",
        $"Maine code ka kaam roka hai: {why}. Mere notes save hain; yeh theek hote hi main khud aage badhungi. Khatam karna ho to kaam par Stop dabaiye.");
    public static string Resumed(LanguageCode l) => L(l,
        "The cause cleared: I am going on with the code task from my notes.",
        "कारण ठीक हो गया: मैं अपने नोट्स से कोड का काम आगे बढ़ा रही हूँ।",
        "Wajah theek ho gayi: main apne notes se code ka kaam aage badha rahi hoon.");
    public static string Paused(LanguageCode l, int n, string why) => L(l,
        $"(I paused {n} time(s) on the way: {why}.)",
        $"(रास्ते में मैं {n} बार रुकी: {why}।)",
        $"(Raste mein main {n} baar ruki: {why}.)");
    public static string ResumeCard(LanguageCode l, int steps) => L(l,
        $"I go on from my notes of the earlier run ({steps} steps), so nothing is redone.",
        $"मैं पिछले रन ({steps} कदम) के अपने नोट्स से आगे बढ़ूँगी, कुछ दोबारा नहीं होगा।",
        $"Main pichhle run ({steps} steps) ke apne notes se aage badhungi, kuch dobara nahi hoga.");

    public static string Tried(LanguageCode l, IReadOnlyList<string> edited, IReadOnlyList<string> read, int tests, string? lastTest)
    {
        var e = edited.Count == 0 ? L(l, "no edit", "कोई बदलाव नहीं", "koi edit nahi") : string.Join(", ", edited);
        var r = read.Count == 0 ? "-" : string.Join(", ", read);
        var t = tests == 0 ? L(l, "no test run", "कोई टेस्ट नहीं", "koi test nahi") : L(l, $"{tests} test run(s), last: {lastTest}", $"{tests} टेस्ट रन, आख़िरी: {lastTest}", $"{tests} test run, aakhri: {lastTest}");
        return L(l, $"What I tried: edits {e}; read {r}; {t}.", $"मैंने क्या आज़माया: बदलाव {e}; पढ़ा {r}; {t}।", $"Maine kya try kiya: edits {e}; padha {r}; {t}.");
    }

    public static string WhyStopped(LanguageCode l) => L(l, "it was stopped (the stop button or the kill switch)", "इसे रोक दिया गया (स्टॉप बटन या किल स्विच)", "ise rok diya gaya (stop button ya kill switch)");
    public static string WhyGrant(LanguageCode l) => L(l, "the permission for the folder ended", "फ़ोल्डर की अनुमति ख़त्म हो गई", "folder ki permission khatam ho gayi");
}
