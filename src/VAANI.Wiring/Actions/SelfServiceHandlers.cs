// Handlers of the 2026-12-14 Jarvis-contract catalogue entries. They run ONLY through TurnExecutor (kill switch, PermissionManager +
// NonDestructiveGuard on the description, the spoken-act confidence floor, the confirmation flow, the hash-chained audit rows), exactly like
// every other act; nothing here asks or decides by itself.
//   settings_get        Level 1: reads ONE whitelisted setting (SelfSettings) and says it.
//   settings_set        Level 2 for a light setting (she says what she changes and does it), Level 3 + asks for privacy / network / brain ones
//                       (IRequestRiskHandler). Applies through the real settings service (ISelfSettingsStore), says what changed and how to undo
//                       ("pehle jaisa kar dun?"); "previous" puts back the value before her last change of that setting. Unknown key / bad value
//                       = refused with ONE question, nothing written.
//   open_settings_page  Level 2: opens the exact ms-settings: page (closed map) and says the ONE click Windows needs from the person; for the
//                       microphone it re-checks the state afterwards (IMicrophoneAccessProbe) and says the result on its own. Never flips a consent.
//   web_search          Level 2 when web search is a standing choice (setting research.web.enabled on) and the words carry nothing private;
//                       otherwise Level 3 + asks once ("internet par dhoondh loon?"; a standing Level-3 grant covers it like any Level-3 act).
//                       Answers from the result with the source named; no result = says so + ONE concrete question.
// Spoken lines are in the person's language, female first person. Logs carry keys / codes only, never values or the person's words.
using System.Diagnostics;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Wiring.Actions;

/// <summary>Reads / writes Vaani's own settings (real: <see cref="SelfSettingsStore"/> over SettingsService + the main brain service; tests: a fake).</summary>
public interface ISelfSettingsStore
{
    /// <summary>The stored value, "" when not set; null when the settings cannot be read.</summary>
    Task<string?> ReadAsync(string key, CancellationToken ct);
    /// <summary>Writes and applies one value. Null = done; otherwise the plain reason it failed.</summary>
    Task<string?> WriteAsync(string key, string value, CancellationToken ct);
}

/// <summary>FX 2026-12-14 (acceptance run 3, language class: "kar di" was said while the chip and the next reply stayed Hinglish): a store that can tell
/// whether a written value is really IN EFFECT in the running app (the language the runtime uses, the brain model the gateway loaded). Null = live.</summary>
public interface ISelfSettingsLiveCheck
{
    /// <summary>Null when <paramref name="stored"/> is in effect for <paramref name="key"/>; otherwise the plain reason it is not (yet).</summary>
    string? NotLiveReason(string key, string stored);
}

/// <summary>FX 2026-12-14: the late-bound way from the runtime to the shell's Settings hub (the runtime is built before the window). Not attached = false
/// (nothing is claimed). The shell sets <see cref="Target"/> to a function that shows the category and returns true only when it is shown.</summary>
public sealed class VaaniSettingsBridge : IVaaniSettingsOpener
{
    public Func<string, bool>? Target { get; set; }
    public bool Open(string category)
    {
        var t = Target;
        if (t is null || string.IsNullOrWhiteSpace(category)) return false;
        try { return t(category); } catch (Exception) { return false; }
    }
}

/// <summary>The last change Vaani made to one of her settings (for "pehle jaisa kar do" / a yes to "Pehle jaisa kar dun?").</summary>
public sealed record SelfSettingChange(string Key, string Before, string After, DateTimeOffset At);

internal static class SelfText
{
    public static string L(LanguageCode l, string en, string hi, string hg) => l switch
    {
        LanguageCode.English => en,
        LanguageCode.Hindi => hi,
        _ => hg,
    };

    public static string Names(LanguageCode l) => string.Join(", ", SelfSettings.All.Take(6).Select(s => s.Label(l)));

    public static void Mark(string name, long startTimestamp)
    {
        var turn = VAANI.Diagnostics.VaaniLog.CurrentTurn;
        turn?.Set("handler", name);
        turn?.Set("handler_ms", (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
    }
}

public sealed class SettingsGetHandler(ISelfSettingsStore? store) : ILocalizedActionHandler
{
    public string Name => "settings_get";
    public PermissionTier Tier => PermissionTier.Level1Read;
    public string Actor => "vaani-settings";
    public string Describe(ActionRequest r) => "read Vaani's own setting " + (SelfSettings.Find(r?.Target)?.Key ?? "(not whitelisted)");

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var l = VaaniLanguage.OrDefault(language);
        var start = Stopwatch.GetTimestamp();
        try
        {
            var spec = SelfSettings.Find(request.Target);
            if (spec is null) return new(false, "unknown_key", SelfServiceReplies.UnknownSetting(l));
            if (store is null) return new(false, "no settings store", SelfServiceReplies.SettingsUnavailable(l));
            var v = await store.ReadAsync(spec.Key, ct).ConfigureAwait(false);
            if (v is null) return new(false, "settings unreadable", SelfServiceReplies.SettingsUnavailable(l));
            return new(true, "read " + spec.Key, SelfServiceReplies.SettingIs(l, spec, SelfSettings.Display(spec, v, l)));
        }
        finally { SelfText.Mark(Name, start); }
    }
}

public sealed class SettingsSetHandler : ILocalizedActionHandler, IRequestRiskHandler
{
    private readonly ISelfSettingsStore? _store;
    private readonly Func<string?> _profile;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _before = new(StringComparer.OrdinalIgnoreCase);
    private SelfSettingChange? _last;

    /// <param name="profileDir">The person's profile folder (path settings must stay inside it). Default: %USERPROFILE%.</param>
    public SettingsSetHandler(ISelfSettingsStore? store, Func<string?>? profileDir = null, TimeProvider? time = null)
    {
        _store = store;
        _profile = profileDir ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _time = time ?? TimeProvider.System;
    }

    public string Name => "settings_set";
    public PermissionTier Tier => PermissionTier.Level2Assist;
    public string Actor => "vaani-settings";

    /// <summary>The last change Vaani made herself (null = none in this run). The planner hint and the undo use it.</summary>
    public SelfSettingChange? LastChange { get { lock (_gate) return _last; } }

    private static string Value(ActionRequest r) => r.Args.TryGetValue("value", out var v) ? v ?? "" : "";

    /// <summary>The value words that mean "put it back as it was" (the catalogue's "previous"; a model also writes "undo").</summary>
    public static bool IsPreviousWord(string? v) => (v ?? "").Trim().Trim('"', '\'').Trim().ToLowerInvariant() is SelfSettings.Previous or "undo" or "before" or "pehle jaisa" or "pehle jaisi" or "पहले जैसा" or "पहले जैसी";

    /// <summary>The whitelisted setting of a request. FX 2026-12-14: an undo whose target the model could not name ("pehle jaisa kar do" after a change)
    /// is the setting Vaani changed last.</summary>
    private SelfSettingSpec? SpecOf(ActionRequest? r)
    {
        var s = SelfSettings.Find(r?.Target);
        if (s is not null || r is null || !IsPreviousWord(Value(r))) return s;
        lock (_gate) return _last is { } l ? SelfSettings.Find(l.Key) : null;
    }

    /// <summary>FX 2026-12-14 (acceptance run 3: "pehle jaisa kar do" / a "haan" to "Pehle jaisa kar dun?" became a NORMAL set to the old value, undo:false):
    /// an undo is the value "previous", OR the value the setting had before Vaani's last change of it while it still holds the value she set - putting
    /// it back IS the undo. <paramref name="current"/> = the stored value now (null = not read yet).</summary>
    private bool IsUndo(ActionRequest r, SelfSettingSpec spec, string? current = null)
    {
        if (IsPreviousWord(Value(r))) return true;
        lock (_gate)
        {
            if (!_before.TryGetValue(spec.Key, out var before)) return false;
            var n = SelfSettings.Normalize(spec, Value(r), _profile());
            if (!n.Ok || !SameValue(spec, before, n.Stored)) return false;
            if (current is not null && _last is { } l && string.Equals(l.Key, spec.Key, StringComparison.OrdinalIgnoreCase) && !SameValue(spec, l.After, current)) return false;
            return true;
        }
    }

    public string Describe(ActionRequest r)
    {
        var spec = SpecOf(r);
        if (spec is null) return "change a setting that is not on Vaani's whitelist (refused)";
        return IsUndo(r!, spec) ? $"put Vaani's own setting {spec.Key} back to its value before her last change" : $"change Vaani's own setting {spec.Key}";
    }

    /// <summary>Light setting: Level 2, done at once. Privacy / network / brain setting: Level 3 + asks naming the change and why. Unknown / bad: Level 2
    /// (the run refuses it, nothing to ask about).</summary>
    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        var l = VaaniLanguage.OrDefault(language);
        var spec = SpecOf(r);
        if (spec is null || spec.Risk == SelfSettingRisk.Light) return new ActionRisk(PermissionTier.Level2Assist, false);
        string shown;
        if (IsUndo(r, spec)) shown = SelfText.L(l, "what it was before", "पहले जैसी", "pehle jaisi");
        else
        {
            var n = SelfSettings.Normalize(spec, Value(r), _profile());
            if (!n.Ok) return new ActionRisk(PermissionTier.Level2Assist, false);   // refused at run time, nothing to ask
            shown = SelfSettings.Display(spec, n.Stored, l);
        }
        return new ActionRisk(PermissionTier.Level3Execute, false, SelfServiceReplies.AskToChange(l, spec, shown), Describe(r));
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var l = VaaniLanguage.OrDefault(language);
        var start = Stopwatch.GetTimestamp();
        try
        {
            var spec = SpecOf(request);
            if (spec is null) return new(false, "unknown_key", SelfServiceReplies.UnknownSetting(l));
            if (_store is null) return new(false, "no settings store", SelfServiceReplies.SettingsUnavailable(l));
            var old = await _store.ReadAsync(spec.Key, ct).ConfigureAwait(false);
            if (old is null) return new(false, "settings unreadable", SelfServiceReplies.SettingsUnavailable(l));

            string stored;
            var undo = IsUndo(request, spec, old);
            if (undo)
            {
                string? before;
                lock (_gate) before = _before.TryGetValue(spec.Key, out var b) ? b : null;
                if (before is null) return new(false, "nothing to undo", SelfServiceReplies.NothingToUndo(l, spec));
                stored = before;
            }
            else
            {
                var n = SelfSettings.Normalize(spec, Value(request), _profile());
                if (!n.Ok) return new(false, "bad_value: " + n.Error, SelfServiceReplies.BadValue(l, spec));
                stored = n.Stored;
            }
            var oldShown = SelfSettings.Display(spec, old, l);
            if (!undo && SameValue(spec, old, stored)) return new(true, "unchanged " + spec.Key, SelfServiceReplies.AlreadySo(l, spec, oldShown));

            var error = await _store.WriteAsync(spec.Key, stored, ct).ConfigureAwait(false);
            if (error is not null) return new(false, "write failed", SelfServiceReplies.WriteFailed(l, spec));
            lock (_gate)
            {
                if (undo) { _before.Remove(spec.Key); _last = null; }
                else { _before[spec.Key] = old; _last = new SelfSettingChange(spec.Key, old, stored, _time.GetUtcNow()); }
            }
            var now = await _store.ReadAsync(spec.Key, ct).ConfigureAwait(false) ?? stored;
            // FX 2026-12-14: "kar di" only when the value is really in effect in the running app (the runtime language, the loaded brain model)
            string? notLive = null;
            if (_store is ISelfSettingsLiveCheck live)
            {
                try { notLive = live.NotLiveReason(spec.Key, stored); } catch (Exception) { notLive = "the running app could not be checked"; }
            }
            VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = spec.Key, by = "vaani", undo, approved = userApproved, live = notLive is null });
            var newShown = SelfSettings.Display(spec, now, l);
            if (notLive is not null)
                return new(false, "saved but not in effect: " + notLive, SelfServiceReplies.SavedNotLive(l, spec, newShown));
            return new(true, (undo ? "restored " : "changed ") + spec.Key,
                undo ? SelfServiceReplies.Restored(l, spec, newShown) : SelfServiceReplies.Changed(l, spec, oldShown, newShown));
        }
        finally { SelfText.Mark(Name, start); }
    }

    private static bool SameValue(SelfSettingSpec spec, string old, string stored)
    {
        if (spec.Key == "diagnostics.supportMode.untilUtc") return false;   // switching it on again renews the 24 h window
        if (spec.Kind == SelfSettingKind.OnOff)
            return (SelfSettings.OnOff(old) ?? string.Equals(old, spec.OnValue, StringComparison.OrdinalIgnoreCase)) == (SelfSettings.OnOff(stored) ?? false);
        return string.Equals(old.Trim(), stored.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class OpenSettingsPageHandler : ILocalizedActionHandler
{
    private readonly ISettingsPageOpener? _opener;
    private readonly IMicrophoneAccessProbe? _mic;
    private readonly TimeProvider _time;

    /// <summary>How often and how long the microphone is re-checked after the page was opened.</summary>
    public TimeSpan RecheckEvery { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan RecheckFor { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Where the re-check result is said (the runtime's Announce). Null = not said.</summary>
    public Action<string, LanguageCode>? Notify { get; set; }

    /// <summary>The running re-check (tests wait for it).</summary>
    public Task Recheck { get; private set; } = Task.CompletedTask;

    private readonly IVaaniSettingsOpener? _vaani;

    public OpenSettingsPageHandler(ISettingsPageOpener? opener, IMicrophoneAccessProbe? mic = null, TimeProvider? time = null, IVaaniSettingsOpener? vaaniSettings = null)
    {
        _opener = opener;
        _mic = mic;
        _time = time ?? TimeProvider.System;
        _vaani = vaaniSettings;
    }

    public string Name => "open_settings_page";
    public PermissionTier Tier => PermissionTier.Level2Assist;
    public string Actor => "vaani-settings";
    public string Describe(ActionRequest r) => VaaniSettingsPages.Find(r?.Target) is { } k
        ? "open Vaani's own Settings page " + k.Name
        : "open the Windows Settings page " + (WindowsSettingsPages.Find(r?.Target)?.Uri ?? "(not in the list)");

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    /// <summary>FX 2026-12-14 (acceptance run 3: "Open microphone settings" answered "Microphone pehle se chalu hai" and NOTHING opened): when the person
    /// asks to OPEN a page it is opened, always. The microphone opens the Windows privacy page AND Vaani's own Listen &amp; talk page (when the shell is
    /// attached); she says exactly what opened (and that the microphone already works, when it does) and never claims a page she could not open.</summary>
    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var l = VaaniLanguage.OrDefault(language);
        var start = Stopwatch.GetTimestamp();
        try
        {
            if (VaaniSettingsPages.Find(request.Target) is { } own)
            {
                if (!OpenOwn(own)) return Task.FromResult(new ActionHandlerResult(false, "vaani settings did not open", SelfServiceReplies.OwnPageFailed(l, own)));
                return Task.FromResult(new ActionHandlerResult(true, "opened vaani:" + own.Category, SelfServiceReplies.OwnPageOpened(l, own)));
            }
            var page = WindowsSettingsPages.Find(request.Target);
            if (page is null) return Task.FromResult(new ActionHandlerResult(false, "unknown page", SelfServiceReplies.UnknownPage(l)));
            var isMic = page.Name == "microphone";
            var micOn = isMic && Probe() == true;
            var windowsOpened = false;
            if (_opener is not null)
            {
                LaunchOutcome o;
                try { o = _opener.Open(page.Uri); } catch (Exception) { o = LaunchOutcome.Failed; }
                windowsOpened = o == LaunchOutcome.Started;
            }
            var ownOpened = isMic && OpenOwn(VaaniSettingsPages.Listen);
            if (!windowsOpened && !ownOpened)
                return Task.FromResult(_opener is null && !isMic
                    ? new ActionHandlerResult(false, "no settings opener", ActionReplies.NotConnected(l))
                    : new ActionHandlerResult(false, "page did not open", SelfServiceReplies.PageFailed(l, page)));
            if (windowsOpened) VAANI.Diagnostics.VaaniLog.Info("settings.page", new { page = page.Name });
            var recheck = windowsOpened && isMic && !micOn && _mic is not null;
            if (recheck) Recheck = RecheckMicAsync(l);
            string text;
            if (!windowsOpened) text = SelfServiceReplies.OwnPageOpened(l, VaaniSettingsPages.Listen) + " " + SelfServiceReplies.WindowsPageNotOpened(l, page);
            else if (micOn) text = SelfServiceReplies.MicOnPageOpened(l, page, ownOpened);
            else text = SelfServiceReplies.PageOpened(l, page, recheck) + (ownOpened ? " " + SelfServiceReplies.AlsoOwnPage(l, VaaniSettingsPages.Listen) : "");
            return Task.FromResult(new ActionHandlerResult(true, "opened " + (windowsOpened ? page.Uri : "vaani:listen"), text));
        }
        finally { SelfText.Mark(Name, start); }
    }

    private bool OpenOwn(VaaniSettingsPage p)
    {
        if (_vaani is null) return false;
        bool ok;
        try { ok = _vaani.Open(p.Category); } catch (Exception) { ok = false; }
        if (ok) VAANI.Diagnostics.VaaniLog.Info("settings.page", new { page = "vaani:" + p.Category });
        return ok;
    }

    private bool? Probe()
    {
        try { return _mic?.IsAvailable(); } catch (Exception) { return null; }
    }

    private async Task RecheckMicAsync(LanguageCode l)
    {
        var started = _time.GetTimestamp();
        try
        {
            while (_time.GetElapsedTime(started) < RecheckFor)
            {
                await Task.Delay(RecheckEvery, _time).ConfigureAwait(false);
                if (Probe() == true)
                {
                    VAANI.Diagnostics.VaaniLog.Info("settings.recheck", new { page = "microphone", ok = true });
                    Notify?.Invoke(SelfServiceReplies.MicNowOn(l), l);
                    return;
                }
            }
            VAANI.Diagnostics.VaaniLog.Info("settings.recheck", new { page = "microphone", ok = false });
            Notify?.Invoke(SelfServiceReplies.MicStillOff(l), l);
        }
        catch (Exception) { /* a re-check never breaks anything */ }
    }
}

public sealed class WebSearchHandler : ILocalizedActionHandler, IRequestRiskHandler
{
    private readonly IWebLookup? _lookup;
    private readonly Func<bool> _standingOn;
    private readonly Func<string, IReadOnlyList<WebSource>, LanguageCode, CancellationToken, Task<string?>>? _answer;

    /// <param name="lookup">The internet search + page read (null = not connected: an honest line, nothing searched).</param>
    /// <param name="standingOn">True when the person chose web search as a standing choice (setting research.web.enabled on).</param>
    /// <param name="answer">Optional: writes the answer from the sources in the person's language (a brain); null / a failure = the source's own text.</param>
    public WebSearchHandler(IWebLookup? lookup, Func<bool>? standingOn = null, Func<string, IReadOnlyList<WebSource>, LanguageCode, CancellationToken, Task<string?>>? answer = null)
    {
        _lookup = lookup;
        _standingOn = standingOn ?? (() => false);
        _answer = answer;
    }

    public string Name => "web_search";
    public PermissionTier Tier => PermissionTier.Level2Assist;
    public string Actor => "research-agent";
    public string Describe(ActionRequest r) => "search the internet for \"" + ConversationText.Clip(VAANI.Research.PrivacyQuerySanitizer.SanitizeForWebSearch(r?.Target ?? ""), 120) + "\"";

    /// <summary>True when the words may be private: the sanitiser removed something (a path, an e-mail, a key, a password) from them.</summary>
    public static bool MayBePrivate(string? query)
    {
        var q = System.Text.RegularExpressions.Regex.Replace((query ?? "").Trim(), @"\s+", " ");
        var s = VAANI.Research.PrivacyQuerySanitizer.SanitizeForWebSearch(q);
        return !string.Equals(q.Length > 240 ? q[..240].Trim() : q, s, StringComparison.Ordinal);
    }

    /// <summary>FX 2026-12-14 (E6): weather (Open-Meteo) and news (RSS) answered from keyless public data; null = only the general web search.</summary>
    public VAANI.Wiring.Research.PublicDataLookup? PublicData { get; init; }

    /// <summary>The topic shown in the ask line: at most this many characters (FX E7).</summary>
    public const int AskTopicMax = 40;

    /// <summary>FX 2026-12-14 (E7, acceptance run 3): the ONE short ask line before the internet is used, in the person's language: a weather / news
    /// question names the place / topic ("Jaipur ka mausam internet se dekh loon?"), anything else "Internet par "..." dhoondh loon?". The frame (the line
    /// without the topic) is shorter than 55 characters in every language.</summary>
    public static string AskLine(string? target, LanguageCode lang)
    {
        var l = VaaniLanguage.OrDefault(lang);
        var q = VAANI.Wiring.Research.PublicQuery.Classify(target);
        var topic = ConversationText.Clip(q.Kind == VAANI.Wiring.Research.PublicQueryKind.Web ? VAANI.Research.PrivacyQuerySanitizer.SanitizeForWebSearch(target ?? "") : q.Subject, AskTopicMax);
        return q.Kind switch
        {
            VAANI.Wiring.Research.PublicQueryKind.Weather => VAANI.Wiring.Research.PublicDataText.AskWeather(l, topic),
            VAANI.Wiring.Research.PublicQueryKind.News => VAANI.Wiring.Research.PublicDataText.AskNews(l, topic),
            _ => SelfText.L(l, $"Shall I search the internet for \"{topic}\"?", $"क्या मैं इंटरनेट पर \"{topic}\" ढूँढ लूँ?", $"Internet par \"{topic}\" dhoondh loon?"),
        };
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        bool standing;
        try { standing = _standingOn(); } catch (Exception) { standing = false; }
        if (standing && !MayBePrivate(r.Target)) return new ActionRisk(PermissionTier.Level2Assist, false);
        return new ActionRisk(PermissionTier.Level3Execute, false, AskLine(r.Target, VaaniLanguage.OrDefault(language)), Describe(r));
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var l = VaaniLanguage.OrDefault(language);
        var start = Stopwatch.GetTimestamp();
        try
        {
            var query = VAANI.Research.PrivacyQuerySanitizer.SanitizeForWebSearch(request.Target ?? "");
            if (query.Length == 0) return new(false, "empty query", SelfServiceReplies.WhatToSearch(l));
            // FX 2026-12-14 (E6): weather and news come from keyless public data (Open-Meteo / RSS), answered from the data only, source named
            if (PublicData is { } pd)
            {
                VAANI.Wiring.Research.PublicDataResult? pr;
                try { pr = await pd.TryAnswerAsync(query, l, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception) { pr = null; }
                if (pr is not null)
                {
                    VAANI.Diagnostics.VaaniLog.Info("web.public_data", new { status = pr.Status.ToString(), source = pr.SourceName, ms = pr.Ms });
                    return pr.Status == VAANI.Wiring.Research.PublicDataStatus.Found
                        ? new(true, "answered from " + pr.SourceName, pr.Text)
                        : new(false, "public data: " + pr.Status, pr.Text);
                }
            }
            if (_lookup is null) return new(false, "web lookup not connected", LadderReplies.WebNotConnected(l));
            WebLookupResult found;
            try { found = await _lookup.LookupAsync(query, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { found = new WebLookupResult(WebLookupStatus.Failed, Array.Empty<WebSource>(), "lookup threw"); }
            VAANI.Diagnostics.VaaniLog.Info("web.lookup", new { status = found.Status.ToString(), sources = found.Sources.Count });
            var shown = ConversationText.Clip(query, 60);
            switch (found.Status)
            {
                case WebLookupStatus.Found when found.Sources.Count > 0:
                {
                    var top = found.Sources[0];
                    string? text = null;
                    if (_answer is not null)
                    {
                        try { text = await _answer(query, found.Sources, l, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception) { text = null; }
                    }
                    text = string.IsNullOrWhiteSpace(text) ? ConversationText.Clip(top.Text, 360) : FeminineVoiceGuard.ApplyAndLog(ConversationText.Clip(text, 600));
                    if (string.IsNullOrWhiteSpace(text)) return new(false, "empty source", LadderReplies.WebNothing(l, shown));
                    return new(true, "answered from " + Host(top.Url), LadderReplies.WebAnswer(l, text, SourceName(top)));
                }
                case WebLookupStatus.Failed:
                    return new(false, "web lookup failed", LadderReplies.WebFailed(l));
                default:
                    return new(false, "no results", LadderReplies.WebNothing(l, shown));
            }
        }
        finally { SelfText.Mark(Name, start); }
    }

    private static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?";

    /// <summary>"Delhi — Wikipedia, en.wikipedia.org" (the title the page gave and its host).</summary>
    public static string SourceName(WebSource s)
    {
        var title = ConversationText.Clip(s.Title, 80);
        var host = Host(s.Url);
        return title.Length == 0 ? host : title.Contains(host, StringComparison.OrdinalIgnoreCase) ? title : title + ", " + host;
    }
}

/// <summary>The spoken lines of the self-service handlers (three languages, female first person; every question is ONE question).</summary>
public static class SelfServiceReplies
{
    private static string L(LanguageCode l, string en, string hi, string hg) => SelfText.L(l, en, hi, hg);

    public static string UnknownSetting(LanguageCode l) => L(l,
        $"That is not one of the settings I may change myself. Which one did you mean: {SelfText.Names(l)}?",
        $"यह उन सेटिंग्स में नहीं है जो मैं खुद बदल सकती हूँ। आपका मतलब किससे था: {SelfText.Names(l)}?",
        $"Yeh un settings mein nahi hai jo main khud badal sakti hoon. Aapka matlab kis se tha: {SelfText.Names(l)}?");

    public static string SettingsUnavailable(LanguageCode l) => L(l,
        "I could not read my settings right now, so I changed nothing. Shall I try again in a moment?",
        "मैं अभी अपनी सेटिंग्स नहीं पढ़ पाई, इसलिए कुछ नहीं बदला। क्या मैं थोड़ी देर में फिर कोशिश करूँ?",
        "Main abhi apni settings nahi padh paayi, isliye kuch nahi badla. Kya main thodi der mein phir koshish karun?");

    public static string SettingIs(LanguageCode l, SelfSettingSpec s, string shown) => L(l,
        $"My {s.En} is {shown}.", $"मेरी {s.Hi} अभी {shown} है।", $"Meri {s.Hg} abhi {shown} hai.");

    public static string BadValue(LanguageCode l, SelfSettingSpec s)
    {
        var allowed = s.Kind switch
        {
            SelfSettingKind.Choice => string.Join(" / ", s.Choices),
            SelfSettingKind.OnOff => "on / off",
            SelfSettingKind.Url => s.AllowLoopbackHttp ? "https://... / http://127.0.0.1:port" : "https://...",
            _ => L(l, "a file inside your own profile folder", "आपके प्रोफ़ाइल फ़ोल्डर के अंदर की फ़ाइल", "aapke profile folder ke andar ki file"),
        };
        return L(l, $"I did not change {s.En}: that value does not fit. Which one shall I set ({allowed})?",
            $"मैंने {s.Hi} नहीं बदली: यह मान ठीक नहीं बैठता। कौन सा रखूँ ({allowed})?",
            $"Maine {s.Hg} nahi badli: yeh value theek nahi baithti. Kaunsi rakhoon ({allowed})?");
    }

    public static string AlreadySo(LanguageCode l, SelfSettingSpec s, string shown) => L(l,
        $"My {s.En} is already {shown}, so nothing needed changing.", $"मेरी {s.Hi} पहले से {shown} है, कुछ बदलने की ज़रूरत नहीं थी।",
        $"Meri {s.Hg} pehle se {shown} hai, kuch badalne ki zaroorat nahi thi.");

    public static string WriteFailed(LanguageCode l, SelfSettingSpec s) => L(l,
        $"I could not save {s.En}, so it is unchanged. Shall I try again?", $"मैं {s.Hi} सेव नहीं कर पाई, वह पहले जैसी है। क्या फिर कोशिश करूँ?",
        $"Main {s.Hg} save nahi kar paayi, woh pehle jaisi hai. Kya phir koshish karun?");

    /// <summary>Done + how to undo: "Maine baat-cheet ki bhasha Hinglish se English kar di. Pehle jaisa kar dun?"</summary>
    public static string Changed(LanguageCode l, SelfSettingSpec s, string from, string to)
    {
        var restart = s.NeedsRestart ? L(l, " It applies the next time I start.", " यह अगली बार मेरे शुरू होने पर लागू होगी।", " Yeh agli baar mere shuru hone par lagu hogi.") : "";
        return L(l, $"I changed my {s.En} from {from} to {to}.{restart} Shall I put it back as it was?",
            $"मैंने अपनी {s.Hi} {from} से {to} कर दी।{restart} पहले जैसा कर दूँ?",
            $"Maine apni {s.Hg} {from} se {to} kar di.{restart} Pehle jaisa kar dun?");
    }

    /// <summary>Saved, but the running app does not use it yet: never "kar di" (FX 2026-12-14).</summary>
    public static string SavedNotLive(LanguageCode l, SelfSettingSpec s, string to) => L(l,
        $"I saved my {s.En} as {to}, but it is not in effect yet, so I'm not calling it done. Shall I try to apply it again?",
        $"मैंने अपनी {s.Hi} {to} सेव तो कर ली है, पर वह अभी लागू नहीं हुई, इसलिए मैं इसे पूरा नहीं कह रही। क्या फिर से लागू करने की कोशिश करूँ?",
        $"Maine apni {s.Hg} {to} save to kar li hai, par woh abhi lagu nahi hui, isliye main ise poora nahi keh rahi. Kya phir se lagu karne ki koshish karun?");

    public static string Restored(LanguageCode l, SelfSettingSpec s, string to) => L(l,
        $"Done: my {s.En} is back to {to}.", $"हो गया: मेरी {s.Hi} वापस {to} है।", $"Ho gaya: meri {s.Hg} wapas {to} hai.");

    public static string NothingToUndo(LanguageCode l, SelfSettingSpec s) => L(l,
        $"I have not changed {s.En} myself, so there is nothing to put back. What value would you like?",
        $"मैंने {s.Hi} खुद नहीं बदली, इसलिए वापस करने को कुछ नहीं है। कौन सा मान चाहिए?",
        $"Maine {s.Hg} khud nahi badli, isliye wapas karne ko kuch nahi hai. Kaunsi value chahiye?");

    /// <summary>The ask for a privacy / network / brain setting: what will change and why she asks.</summary>
    public static string AskToChange(LanguageCode l, SelfSettingSpec s, string to) => L(l,
        $"{Cap(s.En)} touches your privacy, the network or my brain, so I'm asking first: shall I set it to {to}?",
        $"{s.Hi} आपकी प्राइवेसी, नेटवर्क या मेरे दिमाग से जुड़ी है, इसलिए पहले पूछ रही हूँ: इसे {to} कर दूँ?",
        $"{Cap(s.Hg)} aapki privacy, network ya mere dimaag se judi hai, isliye pehle pooch rahi hoon: ise {to} kar dun?");

    public static string UnknownPage(LanguageCode l) => L(l,
        "I can open only these Windows pages: microphone, camera, sign-in, default apps, sound. Which one do you need?",
        "मैं Windows के ये पेज ही खोल सकती हूँ: माइक्रोफ़ोन, कैमरा, साइन-इन, डिफ़ॉल्ट ऐप्स, साउंड। आपको कौन सा चाहिए?",
        "Main Windows ke yeh page hi khol sakti hoon: microphone, camera, sign-in, default apps, sound. Aapko kaunsa chahiye?");

    public static string PageOpened(LanguageCode l, SettingsPage p, bool recheck)
    {
        var after = recheck
            ? L(l, " I'll keep checking and tell you when it works.", " मैं देखती रहूँगी और चलने पर बता दूँगी।", " Main dekhti rahungi aur chalne par bata dungi.")
            : L(l, " Windows needs this click from you; I never change it myself.", " यह क्लिक Windows आपसे ही चाहता है; मैं इसे खुद नहीं बदलती।", " Yeh click Windows aap se hi chahta hai; main ise khud nahi badalti.");
        return L(l, $"I opened Windows Settings, {p.En}. Please {p.ClickEn}.{after}",
            $"मैंने Windows सेटिंग्स में {p.Hi} खोल दी है। कृपया {p.ClickHi}।{after}",
            $"Maine Windows Settings mein {p.Hg} khol di hai. Please {p.ClickHg}.{after}");
    }

    public static string PageFailed(LanguageCode l, SettingsPage p) => L(l,
        $"Windows did not open the {p.En} page. Shall I try again?", $"Windows ने {p.Hi} पेज नहीं खोला। क्या फिर कोशिश करूँ?",
        $"Windows ne {p.Hg} page nahi khola. Kya phir koshish karun?");

    public static string MicAlreadyOn(LanguageCode l) => L(l,
        "The microphone is already allowed and connected, so no Windows change is needed.", "माइक्रोफ़ोन पहले से चालू और जुड़ा है, Windows में कुछ बदलने की ज़रूरत नहीं।",
        "Microphone pehle se chalu aur juda hai, Windows mein kuch badalne ki zaroorat nahi.");

    /// <summary>The microphone already works, and the page was opened anyway because the person asked for it.</summary>
    public static string MicOnPageOpened(LanguageCode l, SettingsPage p, bool ownToo) => L(l,
        $"The microphone is already allowed and working; I opened Windows Settings, {p.En}, as you asked{(ownToo ? ", and my own 'Listen & talk' settings too" : "")}.",
        $"माइक्रोफ़ोन पहले से चालू है और चल रहा है; आपके कहने पर मैंने Windows सेटिंग्स में {p.Hi} खोल दी है{(ownToo ? ", और अपनी 'सुनना और बोलना' सेटिंग्स भी" : "")}।",
        $"Microphone pehle se chalu hai aur chal raha hai; aapke kehne par maine Windows Settings mein {p.Hg} khol di hai{(ownToo ? ", aur apni 'Sunna aur bolna' settings bhi" : "")}.");

    /// <summary>One of Vaani's own Settings pages was opened.</summary>
    public static string OwnPageOpened(LanguageCode l, VaaniSettingsPage p) => L(l,
        $"I opened my Settings page '{p.En}'.", $"मैंने अपनी सेटिंग्स का पेज '{p.Hi}' खोल दिया है।", $"Maine apni Settings ka page '{p.Hg}' khol diya hai.");

    public static string AlsoOwnPage(LanguageCode l, VaaniSettingsPage p) => L(l,
        $"I also opened my own '{p.En}' settings.", $"मैंने अपनी '{p.Hi}' सेटिंग्स भी खोल दी हैं।", $"Maine apni '{p.Hg}' settings bhi khol di hain.");

    public static string OwnPageFailed(LanguageCode l, VaaniSettingsPage p) => L(l,
        $"My Settings page '{p.En}' did not open. Shall I try again?", $"मेरी सेटिंग्स का पेज '{p.Hi}' नहीं खुला। क्या फिर कोशिश करूँ?",
        $"Meri Settings ka page '{p.Hg}' nahi khula. Kya phir koshish karun?");

    public static string WindowsPageNotOpened(LanguageCode l, SettingsPage p) => L(l,
        $"The Windows {p.En} page did not open.", $"Windows का {p.Hi} पेज नहीं खुला।", $"Windows ka {p.Hg} page nahi khula.");

    public static string MicNowOn(LanguageCode l) => L(l,
        "Thank you, the microphone works for me now.", "धन्यवाद, अब माइक्रोफ़ोन मेरे लिए चल रहा है।", "Shukriya, ab microphone mere liye chal raha hai.");

    public static string MicStillOff(LanguageCode l) => L(l,
        "The microphone still looks off for me. Shall I open the page again?", "माइक्रोफ़ोन अभी भी मेरे लिए बंद लग रहा है। क्या मैं पेज फिर से खोल दूँ?",
        "Microphone abhi bhi mere liye band lag raha hai. Kya main page phir se khol doon?");

    public static string WhatToSearch(LanguageCode l) => L(l,
        "What exactly shall I look up on the internet?", "मैं इंटरनेट पर ठीक-ठीक क्या ढूँढूँ?", "Main internet par theek-theek kya dhoondhun?");

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
