// QA 2026-12-18 (hard exam HARD-04 / HARD-06). Two catalogue actions that had no tool:
//   system_status    Level 1, read only: CPU / memory / disks / busiest programs of THIS PC, measured now (ISystemMetrics). Names and numbers only.
//   organize_folder  Level 3, asked EVERY time with the exact plan on the card: sorts the loose files of a folder into sub-folders by type (FolderOrganizer:
//                    moves only, never deletes or overwrites, programs / shortcuts stay, every move journalled) or, with mode undo, puts the last sort back.
// Both run ONLY through TurnExecutor (kill switch, permission tier, confirmation, audit log) like every other act.
using System.Globalization;
using VAANI.Agents.RepoFix;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Wiring.Actions;

public sealed class SystemStatusHandler(ISystemMetrics? metrics) : DeviceHandler
{
    public override string Name => "system_status";
    public override string Actor => "device-agent";
    public override string Describe(ActionRequest r) => "read the CPU, memory, disk and program load of this PC (read only)";

    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.Hindi => hi, LanguageCode.Hinglish => hg, _ => en };
    private static string Gb(long bytes) => (bytes / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture);
    private static string Gb0(long bytes) => (bytes / 1073741824.0).ToString("0", CultureInfo.InvariantCulture);
    private static string Mem(long bytes) => bytes >= 1073741824 ? Gb(bytes) + " GB" : (bytes / 1048576.0).ToString("0", CultureInfo.InvariantCulture) + " MB";

    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        if (metrics is null) return new(false, "no system reader is connected", ActionReplies.NotConnected(lang));
        var m = Safe(metrics.Read);
        if (m is null) return new(false, "Windows gave no system numbers", L(lang, "Windows did not give me the system numbers just now. Please try again in a moment.",
            "Windows ने अभी सिस्टम के आँकड़े नहीं दिए। कृपया थोड़ी देर में फिर कहिए।", "Windows ne abhi system ke numbers nahi diye. Thodi der mein phir kahiye."));
        var parts = new List<string>();
        if (m.CpuPercent is { } cpu) parts.Add(L(lang, $"CPU is {cpu:0}% busy.", $"CPU {cpu:0}% व्यस्त है।", $"CPU {cpu:0}% busy hai."));
        if (m.RamTotalBytes is { } tot && m.RamUsedBytes is { } used && tot > 0)
            parts.Add(L(lang, $"Memory: {Gb(used)} of {Gb(tot)} GB in use ({used * 100.0 / tot:0}%).", $"मेमोरी: {Gb(tot)} GB में से {Gb(used)} GB इस्तेमाल में ({used * 100.0 / tot:0}%)।",
                $"Memory: {Gb(tot)} GB mein se {Gb(used)} GB use mein ({used * 100.0 / tot:0}%)."));
        if (m.Disks.Count > 0)
        {
            var disks = string.Join("; ", m.Disks.Select(d => L(lang, $"{d.Name} {Gb0(d.FreeBytes)} GB free of {Gb0(d.TotalBytes)} GB", $"{d.Name} {Gb0(d.TotalBytes)} GB में से {Gb0(d.FreeBytes)} GB खाली",
                $"{d.Name} {Gb0(d.TotalBytes)} GB mein se {Gb0(d.FreeBytes)} GB khaali")));
            parts.Add(L(lang, "Disks: ", "डिस्क: ", "Disks: ") + disks + ".");
        }
        if (m.TopByMemory.Count > 0)
            parts.Add(L(lang, "Using the most memory: ", "सबसे ज़्यादा मेमोरी: ", "Sabse zyada memory: ")
                + string.Join(", ", m.TopByMemory.Select(p => p.Name + (p.Count > 1 ? $" ({p.Count})" : "") + " " + Mem(p.WorkingSetBytes))) + ".");
        if (m.TopByCpu.Count > 0)
            parts.Add(L(lang, "Using the most CPU right now: ", "अभी सबसे ज़्यादा CPU: ", "Abhi sabse zyada CPU: ")
                + string.Join(", ", m.TopByCpu.Select(p => $"{p.Name} {p.CpuPercent:0.#}%")) + ".");
        if (m.Uptime is { } up)
        {
            var days = (int)up.TotalDays;
            parts.Add(L(lang, $"The PC has been on for {(days > 0 ? days + " d " : "")}{up.Hours} h.", $"पीसी {(days > 0 ? days + " दिन " : "")}{up.Hours} घंटे से चालू है।", $"PC {(days > 0 ? days + " din " : "")}{up.Hours} ghante se chalu hai."));
        }
        return new(true, "system status read", string.Join(" ", parts));
    }
}

public sealed class OrganizeFolderHandler(IFolderSystem? folders, string journalRoot, string? dataRoot, Func<DateTimeOffset>? now = null) : DeviceHandler, IRequestRiskHandler, IRequestPreparingHandler
{
    public override string Name => "organize_folder";
    public override string Actor => "shell-agent";
    public bool AsksEachTime => true;
    // the words of this line are read by the permission guard: it states a sort into sub-folders, never a removal
    public override string Describe(ActionRequest r) => $"put the loose files of '{ConversationText.Clip(r.Target, 80)}' into sub-folders by type, or put the last sort back";

    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.Hindi => hi, LanguageCode.Hinglish => hg, _ => en };

    private static string Mode(ActionRequest r) => r.Args is not null && r.Args.TryGetValue("mode", out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim().ToLowerInvariant() : "by_type";

    private (string? Path, string? Why) Folder(ActionRequest r, LanguageCode lang)
    {
        // owner QA 2026-12-18: "undo the sort" (the phrase this action itself offers) names no folder: it means the newest sort that can still be undone
        if ((string.IsNullOrWhiteSpace(r.Target) || r.Target.Trim().Equals("last", StringComparison.OrdinalIgnoreCase)) && Mode(r) == "undo" && FolderOrganizer.LastSortedFolder(journalRoot) is { } last) r = new ActionRequest(r.Action, last, r.Args);
        string? path;
        if (folders is not null)
        {
            var f = FolderTargets.Resolve(r.Target, folders);
            if (f.Status == FolderStatus.Invalid) return (null, f.Reason);
            if (f.Status == FolderStatus.NotFound) return (null, L(lang, "that folder does not exist: " + f.Display, "वह फ़ोल्डर नहीं है: " + f.Display, "woh folder nahi hai: " + f.Display));
            path = f.FullPath;
        }
        else
        {
            var t = (r.Target ?? "").Trim().Trim('"');
            if (Path.IsPathFullyQualified(t) && !Directory.Exists(t))
                return (null, L(lang, "that folder does not exist: " + t, "वह फ़ोल्डर नहीं है: " + t, "woh folder nahi hai: " + t));
            path = Path.IsPathFullyQualified(t) ? Path.GetFullPath(t) : null;
        }
        if (string.IsNullOrEmpty(path)) return (null, L(lang, "I need the folder's full path", "मुझे फ़ोल्डर का पूरा पाथ चाहिए", "Mujhe folder ka poora path chahiye"));
        path = path.TrimEnd('\\', '/');
        if (RepoFolderPolicy.Refusal(path, dataRoot) is { } refusal) return (null, refusal.Replace("granted", "sorted"));
        var real = folders?.RealPath(path);
        if (real is not null && RepoFolderPolicy.Refusal(real.TrimEnd('\\', '/'), dataRoot) is { } r2) return (null, r2.Replace("granted", "sorted") + " (the folder is a link to it)");
        return (path, null);
    }

    public Task<string?> PrepareAsync(ActionRequest r, LanguageCode lang, CancellationToken ct)
    {
        var mode = Mode(r);
        if (mode is not ("by_type" or "undo"))
            return Task.FromResult<string?>(L(lang, "I can sort a folder by type, or undo the last sort.", "मैं फ़ोल्डर को प्रकार से छाँट सकती हूँ, या पिछला छाँटना वापस कर सकती हूँ।", "Main folder ko type se chhant sakti hoon, ya pichhla chhantna wapas kar sakti hoon."));
        var (path, why) = Folder(r, lang);
        if (path is null) return Task.FromResult<string?>(L(lang, "I cannot sort that: " + why + ".", "मैं यह नहीं छाँट सकती: " + why + "।", "Main yeh nahi chhant sakti: " + why + "."));
        if (mode == "undo")
            return Task.FromResult<string?>(FolderOrganizer.HasUndo(path, journalRoot) ? null
                : L(lang, $"There is no earlier sort of {path} that I can put back.", $"{path} का कोई पिछला छाँटना नहीं है जिसे मैं वापस कर सकूँ।", $"{path} ka koi pichhla chhantna nahi hai jise main wapas kar sakun."));
        var plan = FolderOrganizer.Plan(path, out var planWhy);
        if (plan is null) return Task.FromResult<string?>(L(lang, "I cannot sort " + path + ": " + planWhy + ".", path + " को छाँट नहीं सकती: " + planWhy + "।", path + " ko chhant nahi sakti: " + planWhy + "."));
        if (plan.Moves.Count == 0)
            return Task.FromResult<string?>(L(lang, $"There is nothing to sort in {path}: no loose files (left alone: {plan.LeftPrograms} programs or shortcuts, {plan.LeftFolders} folders).",
                $"{path} में छाँटने को कुछ नहीं: कोई खुली फ़ाइल नहीं (छोड़े गए: {plan.LeftPrograms} प्रोग्राम या शॉर्टकट, {plan.LeftFolders} फ़ोल्डर)।",
                $"{path} mein chhantne ko kuch nahi: koi khuli file nahi (chhode gaye: {plan.LeftPrograms} program ya shortcut, {plan.LeftFolders} folder)."));
        return Task.FromResult<string?>(null);
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode lang)
    {
        var (path, _) = Folder(r, lang);
        if (path is null) return new ActionRisk(Tier, true);
        if (Mode(r) == "undo")
            return new ActionRisk(Tier, true, L(lang, $"Shall I put the files of the last sort of {path} back where they were?", $"क्या मैं {path} का पिछला छाँटना वापस कर दूँ, यानी फ़ाइलें पहले की जगह रख दूँ?",
                $"Kya main {path} ka pichhla chhantna wapas kar doon, yaani files pehle ki jagah rakh doon?"));
        var plan = FolderOrganizer.Plan(path, out _);
        if (plan is null || plan.Moves.Count == 0) return new ActionRisk(Tier, true);
        var summary = string.Join(", ", plan.Summary.Select(s => $"{s.Category} {s.Count}"));
        var left = plan.LeftPrograms > 0 ? L(lang, $" {plan.LeftPrograms} programs or shortcuts stay where they are.", $" {plan.LeftPrograms} प्रोग्राम या शॉर्टकट अपनी जगह रहेंगे।", $" {plan.LeftPrograms} program ya shortcut apni jagah rahenge.") : "";
        return new ActionRisk(Tier, true, L(lang,
            $"Shall I sort the {plan.Moves.Count} loose files in {path} into folders by type ({summary})? I only move files: nothing is deleted or overwritten.{left} You can say \"undo the sort\" to put them back.",
            $"क्या मैं {path} की {plan.Moves.Count} खुली फ़ाइलें प्रकार के हिसाब से फ़ोल्डरों में रख दूँ ({summary})? मैं सिर्फ़ फ़ाइलें हिलाती हूँ: कुछ मिटता या बदलता नहीं।{left} चाहें तो \"छाँटना वापस करो\" कहकर सब पहले जैसा कर सकते हैं।",
            $"Kya main {path} ki {plan.Moves.Count} khuli files ko type ke hisaab se folders mein rakh doon ({summary})? Main sirf files hilati hoon: kuch mitta ya badalta nahi.{left} Chaho to \"chhantna wapas karo\" bolkar sab pehle jaisa kar sakte ho."),
            $"put {plan.Moves.Count} loose files of {ConversationText.Clip(path, 80)} into sub-folders by type");
    }

    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        if (!userApproved) return new(false, "sorting a folder needs your yes", L(lang, "I only sort a folder after your yes.", "मैं फ़ोल्डर तभी छाँटती हूँ जब आप हाँ कहें।", "Main folder tabhi chhantti hoon jab aap haan kahein."));
        var (path, why) = Folder(r, lang);
        if (path is null) return new(false, why ?? "folder refused", L(lang, "I cannot sort that: " + why + ".", "मैं यह नहीं छाँट सकती: " + why + "।", "Main yeh nahi chhant sakti: " + why + "."));
        var t = (now ?? (() => DateTimeOffset.UtcNow))();
        if (Mode(r) == "undo")
        {
            var u = FolderOrganizer.Undo(path, journalRoot);
            if (u.NoJournal) return new(false, "nothing to undo", L(lang, $"There is no earlier sort of {path} to put back.", $"{path} का कोई पिछला छाँटना नहीं है।", $"{path} ka koi pichhla chhantna nahi hai."));
            var extra = (u.Missing > 0 ? L(lang, $" {u.Missing} files were no longer there.", $" {u.Missing} फ़ाइलें अब वहाँ नहीं थीं।", $" {u.Missing} files ab wahan nahi thin.") : "")
                + (u.Blocked > 0 ? L(lang, $" {u.Blocked} could not go back (their old place is taken or they are in use).", $" {u.Blocked} वापस नहीं जा सकीं (पुरानी जगह भरी है या वे इस्तेमाल में हैं)।", $" {u.Blocked} wapas nahi ja sakin (purani jagah bhari hai ya woh use mein hain).") : "");
            return new(u.Restored > 0 || u.Blocked == 0, $"restored {u.Restored}, missing {u.Missing}, blocked {u.Blocked}",
                L(lang, $"Done: {u.Restored} files are back where they were.", $"हो गया: {u.Restored} फ़ाइलें अपनी पहले की जगह वापस हैं।", $"Ho gaya: {u.Restored} files apni pehle ki jagah wapas hain.") + extra);
        }
        var plan = FolderOrganizer.Plan(path, out var planWhy);
        if (plan is null) return new(false, planWhy, L(lang, "I cannot sort it: " + planWhy + ".", "मैं इसे छाँट नहीं सकती: " + planWhy + "।", "Main ise chhant nahi sakti: " + planWhy + "."));
        if (plan.Moves.Count == 0) return new(true, "nothing to sort", L(lang, "There was nothing to sort any more.", "अब छाँटने को कुछ नहीं था।", "Ab chhantne ko kuch nahi tha."));
        var o = FolderOrganizer.Apply(plan, journalRoot, t);
        var sum = string.Join(", ", plan.Summary.Select(s => $"{s.Category} {s.Count}"));
        var fail = o.Failed.Count == 0 ? "" : L(lang, $" {o.Failed.Count} could not be moved and stayed: {string.Join("; ", o.Failed.Take(5))}.", $" {o.Failed.Count} हिल नहीं सकीं और वहीं रहीं: {string.Join("; ", o.Failed.Take(5))}।",
            $" {o.Failed.Count} hil nahi sakin aur wahin rahin: {string.Join("; ", o.Failed.Take(5))}.");
        return new(o.Moved > 0, $"moved {o.Moved} of {plan.Moves.Count}; journal {Path.GetFileName(o.JournalPath)}",
            L(lang, $"Sorted {o.Moved} files in {path}: {sum}. Nothing was deleted or overwritten. Say \"undo the sort\" to put them back.{fail}",
                $"{path} की {o.Moved} फ़ाइलें छाँट दीं: {sum}। कुछ मिटा या बदला नहीं। सब वापस करने के लिए \"छाँटना वापस करो\" कहिए।{fail}",
                $"{path} ki {o.Moved} files chhant di: {sum}. Kuch mita ya badla nahi. Sab wapas karne ke liye \"chhantna wapas karo\" kahiye.{fail}"));
    }
}

/// <summary>The one offered-action line for system_status and organize_folder (contextual entries kept out of the planner's 9,000-char system text). The
/// planner (a model) decides whether the sentence is about the PC's load / sorting a folder; no word list picks the action.</summary>
public static class SystemAndFolderHint
{
    public const string Line = "system_status (no target): I read the PC's CPU, memory, disks and the programs using the most, measured now, read only, act at once; use it when the person asks how busy / slow the PC is, "
        + "what is using CPU / RAM / disk space. organize_folder target <folder path or downloads|documents|desktop|pictures|music|videos> mode? by_type|undo: I sort the loose files of a folder into sub-folders by type "
        + "(only moves, never deletes, asks first with the plan) or, with mode undo, put the last sort back; use it when the person asks to organize / clean up / sort a messy folder (never for deleting).";

    public static Func<string, string?> With(Func<string, string?>? other) => text =>
    {
        string? theirs = null;
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var mine = ConversationPrompt.ActionLinePrefix + Line;
        return string.IsNullOrWhiteSpace(theirs) ? mine : theirs + "\n" + mine;
    };
}
