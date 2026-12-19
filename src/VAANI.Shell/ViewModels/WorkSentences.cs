using System;
using System.Collections.Concurrent;
using System.Linq;
using VAANI.Core.Models;
using VAANI.Shell.Theme;
using VAANI.Wiring;

namespace VAANI.Shell.ViewModels;

/// <summary>
/// The sentences the window itself says about a work item that ended (Wave 7, EXD-01 / EXD-02 / EXD-03): in the language of the person's conversation,
/// not always English. Engine text (the failure reason) is never the whole sentence; it only follows the sentence as detail.
/// </summary>
public static class WorkSentences
{
    private static string T(UiLanguage l, string en, string hi, string hing) => RuntimeText.T(l, en, hi, hing);

    public static string Finished(UiLanguage l, string title) => T(l, "Finished: " + title, "पूरा हुआ: " + title, "Poora hua: " + title);
    public static string Stopped(UiLanguage l, string title) => T(l, "Stopped: " + title, "रोक दिया गया: " + title, "Rok diya gaya: " + title);
    public static string Failed(UiLanguage l, string title, string? detail)
    {
        var d = string.IsNullOrWhiteSpace(detail) ? "" : " - " + Short(detail);
        return T(l, "This task could not be finished: " + title + d, "यह काम पूरा नहीं हो सका: " + title + d, "Yeh kaam poora nahi ho saka: " + title + d);
    }

    // row texts (a finished row's summary when the engine gave no result text)
    public static string RowFailed(UiLanguage l, string? detail)
    {
        // EXD-02: the engine's own text (a scripted reason, an exception message) is not shown to the person; it stays in the audit trail. <detail> is kept for callers.
        return T(l, "this task could not be finished", "यह काम पूरा नहीं हो सका", "yeh kaam poora nahi ho saka");
    }
    public static string RowStopped(UiLanguage l) => T(l, "stopped before it finished", "पूरा होने से पहले रोक दिया गया", "poora hone se pehle rok diya gaya");
    public static string RowWaiting(UiLanguage l) => T(l, "waiting to start", "शुरू होने की प्रतीक्षा में", "shuru hone ka intezaar");
    public static string RowWorking(UiLanguage l) => T(l, "working on it", "काम चल रहा है", "kaam chal raha hai");

    /// <summary>One line, at most 160 characters, no line breaks (the engine's text can be long or multi-line).</summary>
    public static string Short(string detail)
    {
        var one = string.Join(" ", detail.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
        return one.Length <= 160 ? one : VAANI.App.Interact.TextCut.Cut(one, 160) + "...";
    }

    public static UiLanguage Of(LanguageCode l) => l switch { LanguageCode.Hindi => UiLanguage.Hindi, LanguageCode.Hinglish => UiLanguage.Hinglish, _ => UiLanguage.English };
}

/// <summary>
/// Which language a work item was asked for in. The conversation port notes the language of every work turn by its goal; the work list and the
/// completion notice read it back by the item's title (a title is the goal cut to 60 characters). A title with Devanagari letters is Hindi whatever
/// was noted. Unknown = the display language. Thread-safe.
/// </summary>
public sealed class WorkLanguageBook
{
    private readonly ConcurrentDictionary<string, UiLanguage> _byGoal = new(StringComparer.Ordinal);
    private volatile int _last = -1;

    public void Note(string? goal, LanguageCode language)
    {
        var l = WorkSentences.Of(language);
        _last = (int)l;
        if (!string.IsNullOrWhiteSpace(goal)) _byGoal[goal!] = l;
    }

    public UiLanguage Resolve(string title)
    {
        if (title.Any(c => c is >= 'ऀ' and <= 'ॿ')) return UiLanguage.Hindi;
        foreach (var kv in _byGoal) if (kv.Key.StartsWith(title, StringComparison.Ordinal) || title.StartsWith(kv.Key, StringComparison.Ordinal)) return kv.Value;
        return _last >= 0 ? (UiLanguage)_last : UiText.Language;
    }

    public UiLanguage Resolve(WorkItemView w) => Resolve(w.Title);
}
