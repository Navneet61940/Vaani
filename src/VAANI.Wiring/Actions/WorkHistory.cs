// Owner 2026-12-18: "Vaani must keep ALL working history and remember 10 days of it, found by keyword or by title / type". One read-only view over what is
// already recorded (nothing new is stored, nothing is deleted; the audit hash chain is untouched):
//   - work_records  : every background Work item (title, state, result)
//   - audit_logs    : every act Vaani did or refused (the person's own words, outcome, what it did)
// The handler work_history (Level 1, read only) answers "what did I ask you yesterday", "the sales work", "what files did you sort", and quotes the person's
// ORIGINAL words so a follow-up ("haan, wahi dobara karo") is planned from them by the normal planner (a history lookup never repeats an act by itself).
using System.Globalization;
using System.Text.RegularExpressions;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;

namespace VAANI.Wiring.Actions;

/// <summary>One line of the history. <see cref="Words"/> = what the person said (audit rows of acts only); <see cref="Detail"/> = what was done.</summary>
public sealed record HistoryItem(DateTimeOffset WhenUtc, string Kind, string Title, string State, string? Words, string? Detail, string Source);

public static class WorkHistory
{
    public const int RetentionDays = 10;
    public const int MaxLines = 8;
    public static readonly string[] Kinds = { "work", "code", "file", "system", "research", "app", "settings", "memory", "screen", "other" };

    private static readonly HashSet<string> TerminalOutcomes = new(StringComparer.OrdinalIgnoreCase) { "done", "completed", "finished", "verified", "passed", "failed", "cancelled" };
    // internal bookkeeping rows: the work item itself is in work_records, the agent / repo steps are summarised by their own end row
    private static readonly HashSet<string> Internal = new(StringComparer.OrdinalIgnoreCase) { "agent.dispatch", "work.start" };

    public static string KindOf(string action)
    {
        var a = (action ?? "").ToLowerInvariant();
        if (a.StartsWith("work", StringComparison.Ordinal)) return "work";
        if (a.StartsWith("repo_fix", StringComparison.Ordinal) || a.StartsWith("code", StringComparison.Ordinal)) return "code";
        if (a is "organize_folder" or "list_folder" or "open_folder" or "open_file") return "file";
        if (a is "system_status" or "os_do" or "os_troubleshoot" or "get_battery" or "get_volume" or "get_time" or "get_date" || a.StartsWith("volume", StringComparison.Ordinal)) return "system";
        if (a.StartsWith("research", StringComparison.Ordinal) || a is "web_search") return "research";
        if (a is "open_app" or "open_website") return "app";
        if (a.StartsWith("settings", StringComparison.Ordinal) || a is "open_settings_page") return "settings";
        if (a.StartsWith("remember", StringComparison.Ordinal) || a.StartsWith("forget", StringComparison.Ordinal) || a.StartsWith("recall", StringComparison.Ordinal) || a.StartsWith("memory", StringComparison.Ordinal)) return "memory";
        if (a.StartsWith("screen", StringComparison.Ordinal)) return "screen";
        return "other";
    }

    private static readonly Regex Words = new("trigger=[^\"]*\"(.*?)\"(?=;|$)", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex Done = new(@"result=\w+; what=(.*)$", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>The audit rows worth showing as history: finished acts (not the internal bookkeeping rows).</summary>
    public static IEnumerable<HistoryItem> FromAudit(IEnumerable<AuditLogEntry> rows)
    {
        foreach (var e in rows)
        {
            if (Internal.Contains(e.Action)) continue;
            if (e.Action.StartsWith("repo_fix.", StringComparison.OrdinalIgnoreCase) && !e.Action.Equals("repo_fix.end", StringComparison.OrdinalIgnoreCase)) continue;
            var refused = e.Outcome.StartsWith("refused", StringComparison.OrdinalIgnoreCase);
            if (!refused && !TerminalOutcomes.Contains(e.Outcome)) continue;   // authorized / held_for_yes / Skipped / started are steps, not results
            if (!DateTimeOffset.TryParse(e.TimestampUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) continue;
            var words = Words.Match(e.Detail) is { Success: true } m ? m.Groups[1].Value.Trim() : null;
            var what = Done.Match(e.Detail) is { Success: true } d ? d.Groups[1].Value.Trim() : null;
            var title = Clip(!string.IsNullOrEmpty(words) ? words : !string.IsNullOrEmpty(what) ? what : e.Detail, 110);
            yield return new HistoryItem(at, KindOf(e.Action), title, refused ? "Refused" : e.Outcome, string.IsNullOrEmpty(words) ? null : words, what ?? (words is null ? Clip(e.Detail, 200) : null), "audit:" + e.Action);
        }
    }

    public static IEnumerable<HistoryItem> FromWork(IEnumerable<WorkRecord> rows) =>
        rows.Select(r => new HistoryItem(r.StartedUtc, "work", Clip(r.Title, 110), r.State, null, string.IsNullOrWhiteSpace(r.Progress) ? null : Clip(r.Progress, 200), "work"));

    /// <summary>The window, the type and the keywords. Keywords are matched against the title, the person's words, what was done, the type and the state;
    /// more matching words rank higher, ties newest first. A kind that is not one of <see cref="Kinds"/> is treated as one more keyword (never silently dropped).</summary>
    public static IReadOnlyList<HistoryItem> Search(IEnumerable<HistoryItem> all, string? query, string? kind, int days, DateTimeOffset nowUtc)
    {
        days = Math.Clamp(days <= 0 ? RetentionDays : days, 1, RetentionDays);
        var since = nowUtc - TimeSpan.FromDays(days);
        var tokens = Tokens(query).ToList();
        string? kindFilter = null;
        if (!string.IsNullOrWhiteSpace(kind))
        {
            var k = kind.Trim().ToLowerInvariant();
            if (Kinds.Contains(k)) kindFilter = k; else tokens.AddRange(Tokens(kind));
        }
        var scored = new List<(HistoryItem Item, int Score)>();
        foreach (var it in all)
        {
            if (it.WhenUtc < since || it.WhenUtc > nowUtc.AddMinutes(5)) continue;
            if (kindFilter is not null && it.Kind != kindFilter) continue;
            var hay = (it.Title + " " + it.Words + " " + it.Detail + " " + it.Kind + " " + it.State).ToLowerInvariant();
            var score = tokens.Count == 0 ? 1 : tokens.Count(t => hay.Contains(t, StringComparison.Ordinal));
            if (score > 0) scored.Add((it, score));
        }
        return scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Item.WhenUtc).Select(x => x.Item).ToList();
    }

    private static IEnumerable<string> Tokens(string? q) =>
        Regex.Split((q ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(t => t.Length >= 2).Distinct();

    internal static string Clip(string? s, int n) => string.IsNullOrEmpty(s) ? "" : s.Length <= n ? s : s[..n].TrimEnd() + "…";
}

public sealed class WorkHistoryHandler(WorkRecordStore? work, AuditLogService? audit, TimeProvider? time = null) : ILocalizedActionHandler
{
    public string Name => "work_history";
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public string Actor => "memory-agent";
    public string Describe(ActionRequest r) => "look up what I did in the last " + WorkHistory.RetentionDays + " days (read only)";

    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.Hindi => hi, LanguageCode.Hinglish => hg, _ => en };
    private static string Arg(ActionRequest r, string k) => r.Args is not null && r.Args.TryGetValue(k, out var v) ? v.Trim() : "";

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (work is null && audit is null) return new(false, "no history store is connected", ActionReplies.NotConnected(lang));
        var clock = time ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        int.TryParse(Arg(r, "days"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var days);
        // the person's words may sit in the target (the planner often puts the keywords there); the query argument wins
        var query = Arg(r, "query") is { Length: > 0 } q ? q : (r.Target ?? "").Trim();
        var span = Math.Clamp(days <= 0 ? WorkHistory.RetentionDays : days, 1, WorkHistory.RetentionDays);
        var since = now - TimeSpan.FromDays(span);
        var all = new List<HistoryItem>();
        string? problem = null;
        try { if (work is not null) all.AddRange(WorkHistory.FromWork(await work.ListSinceAsync(since, 2000, ct).ConfigureAwait(false))); }
        catch (Exception ex) when (ex is not OperationCanceledException) { problem = "work records: " + ex.GetType().Name; }
        try { if (audit is not null) all.AddRange(WorkHistory.FromAudit(await audit.ListSinceAsync(since, 8000, ct).ConfigureAwait(false))); }
        catch (Exception ex) when (ex is not OperationCanceledException) { problem = (problem is null ? "" : problem + "; ") + "action log: " + ex.GetType().Name; }
        if (all.Count == 0 && problem is not null)
            return new(false, problem, L(lang, "I could not read my history just now.", "मैं अभी अपनी हिस्ट्री नहीं पढ़ पाई।", "Main abhi apni history nahi padh payi."));

        var hits = WorkHistory.Search(all, query, Arg(r, "kind"), span, now);
        var zone = clock.LocalTimeZone;
        string Fmt(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, zone).ToString("dd MMM HH:mm", CultureInfo.InvariantCulture);
        var what = query.Length > 0 ? $"\"{WorkHistory.Clip(query, 40)}\"" : (Arg(r, "kind").Length > 0 ? Arg(r, "kind") : "");
        if (hits.Count == 0)
            return new(true, "no history", L(lang,
                $"I found nothing{(what.Length > 0 ? " for " + what : "")} in the last {span} days. I keep {WorkHistory.RetentionDays} days of history.",
                $"पिछले {span} दिनों में{(what.Length > 0 ? " " + what + " के लिए" : "")} मुझे कुछ नहीं मिला। मैं {WorkHistory.RetentionDays} दिन की हिस्ट्री रखती हूँ।",
                $"Pichhle {span} dinon mein{(what.Length > 0 ? " " + what + " ke liye" : "")} mujhe kuch nahi mila. Main {WorkHistory.RetentionDays} din ki history rakhti hoon."));

        var shown = hits.Take(WorkHistory.MaxLines).ToList();
        var lines = shown.Select(h => $"• {Fmt(h.WhenUtc)} [{h.Kind}] {h.Title} ({h.State})");
        var head = L(lang, $"{hits.Count} item(s){(what.Length > 0 ? " for " + what : "")} in the last {span} days:",
            $"पिछले {span} दिनों में{(what.Length > 0 ? " " + what + " के" : "")} {hits.Count} आइटम:", $"Pichhle {span} dinon mein{(what.Length > 0 ? " " + what + " ke" : "")} {hits.Count} item:");
        var spoken = head + "\n" + string.Join("\n", lines) + (hits.Count > shown.Count ? "\n" + L(lang, $"…and {hits.Count - shown.Count} more (narrow it by a keyword or a type).", $"…और {hits.Count - shown.Count} (कीवर्ड या टाइप से छाँटिए)।", $"…aur {hits.Count - shown.Count} (keyword ya type se chhaantiye).") : "");
        // an act the person asked for: quote the ORIGINAL words so "haan, dobara karo" is planned from them (this lookup never repeats an act itself)
        if (shown[0].Words is { Length: > 0 } words && shown[0].Kind != "work")
            spoken += "\n" + L(lang, $"Your words then were: \"{WorkHistory.Clip(words, 160)}\". Shall I do that again?", $"तब आपने कहा था: \"{WorkHistory.Clip(words, 160)}\"। क्या मैं इसे फिर करूँ?", $"Tab aapne kaha tha: \"{WorkHistory.Clip(words, 160)}\". Kya main ise phir karun?");
        return new(true, $"history {hits.Count} found", spoken);
    }
}

/// <summary>The offered-action line for work_history (kept out of the planner's 9,000-char system text).</summary>
public static class WorkHistoryHint
{
    public const string Line = "work_history target <keywords or title, optional> args {query?, kind? work|code|file|system|research|app|settings|memory|screen, days? 1-10}: I look up what I did and what the person asked in the LAST 10 DAYS "
        + "(background work, code fixes, file / system / research / app acts, settings), read only, act at once; use it when the person asks what was done / asked earlier (\"kal kya kiya\", \"pichhle hafte wala sales kaam\", "
        + "\"jo gaana kal chalaya\") or wants an earlier request repeated: look it up first, quote the earlier words, then plan the repeat only after the person says yes.";

    public static Func<string, string?> With(Func<string, string?>? other) => text =>
    {
        string? theirs = null;
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var mine = ConversationPrompt.ActionLinePrefix + Line;
        return string.IsNullOrWhiteSpace(theirs) ? mine : theirs + "\n" + mine;
    };
}
