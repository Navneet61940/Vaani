// THE ACTION CATALOGUE (owner order 2026-12-14: "do not block the agent; intent-based understanding; a serious action is confirmed first, then
// executed, like Jarvis"). ONE registry of everything Vaani can really do. Each entry: name, target + argument schema, the RISK TIER (the
// existing PermissionTier of VAANI.Core; PermissionManager / NonDestructiveGuard / the TurnExecutor confirmation flow apply it, nothing
// parallel is invented here), whether it asks every time, a one-line description for the planner prompt and the spoken confirmation line in
// English / Hindi / Hinglish. The handlers live in VAANI.Wiring.Actions and are bound by name; a test proves every entry has one with the same tier.
//
// Who uses it:
//   - ConversationPrompt: the planner sees ONLY these names (compact one-line signatures), so it can pick an act it can really do.
//   - ConversationPlanValidator / ConversationEngine: an act whose name is not here, or whose target / args break the schema, is rejected with a
//     typed reason (ActionCheckCode) and the person is asked instead of anything being guessed.
//   - TurnExecutor: the confirmation question is the entry's spoken line in the person's language.
// Tier rules (existing, PLAN 2026-12-12 section 12 / PermissionManager): Level1Read = read only; Level2Assist = reversible, changes nothing
// lasting (runs at once and says what it did); Level3Execute = needs the person's yes (or their standing grant); Level4Sensitive = always a yes.
// Deleting, sending, paying, installing, changing system settings, running commands and typing into other apps are Level 3 / 4 or are not in
// the catalogue at all (then the planner must reply, never act). Entries marked RisesPerRequest may become Level 3 + ask for one request
// (a folder outside the person's profile, a website that is not a common site, an app name that only looks similar).
// NOT in the catalogue (no real implementation exists, so it is not faked): set_reminder / set_timer (the app has no personal reminder
// scheduler: SchedulerService only runs connector automations), brightness, messages (WhatsApp / SMS), payments, installs, file delete.
// send_email / compose_email exist since 2026-12-15 as CONTEXTUAL entries (below) through the installed Outlook; send_email is Level 4.
using System.Globalization;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Brain.Actions;

public enum ArgKind { Text, Integer, Path, Url }

/// <summary>One argument (or the target) of an action. <see cref="Min"/>/<see cref="Max"/> bound an Integer.</summary>
public sealed record ActionArgSpec(string Name, ArgKind Kind, bool Required, string Hint, int Min = 0, int Max = 0);

/// <summary>Typed reasons why an action request does not fit the catalogue.</summary>
public enum ActionCheckCode { Ok, UnknownAction, MissingTarget, UnknownArg, MissingArg, BadArg }

public sealed record ActionCheck(ActionCheckCode Code, string Detail)
{
    public static ActionCheck Fine { get; } = new(ActionCheckCode.Ok, "");
    public bool Ok => Code == ActionCheckCode.Ok;
    /// <summary>Wire form of the code ("unknown_action", "bad_arg" ...), used in the validator reason and the diagnostics.</summary>
    public string Wire => Code switch
    {
        ActionCheckCode.UnknownAction => "unknown_action",
        ActionCheckCode.MissingTarget => "missing_target",
        ActionCheckCode.UnknownArg => "unknown_arg",
        ActionCheckCode.MissingArg => "missing_arg",
        ActionCheckCode.BadArg => "bad_arg",
        _ => "ok",
    };
    public string Reason => Ok ? "" : $"{Wire}: {Detail}";
}

/// <summary>One thing Vaani can do. <see cref="Target"/> null = the action takes no target.</summary>
public sealed record ActionSpec(string Name, PermissionTier Tier, ActionArgSpec? Target, IReadOnlyList<ActionArgSpec> Args, string Summary,
    Func<ActionRequest, LanguageCode, string> Confirm)
{
    /// <summary>Asks the person every time, even under a Level-3 standing grant (screen input, provider switch).</summary>
    public bool AsksEachTime { get; init; }
    /// <summary>The handler may raise the tier for one request (see the file header).</summary>
    public bool RisesPerRequest { get; init; }
    /// <summary>A stop-class control (stop_all / stop_speech / cancel_one): runs first, never blocked, never asks.</summary>
    public bool Control { get; init; }
    /// <summary>OA 2026-12-14 (OS atlas): the argument names come from elsewhere (os_do: the chosen atlas entry declares and type-checks them), so
    /// <see cref="ActionCatalog.Check"/> accepts any identifier-shaped argument name; the handler refuses names the atlas entry does not declare.</summary>
    public bool OpenArgs { get; init; }
    /// <summary>True when the person is asked before it runs (Level 3 / 4 or ask-each-time). Level 3 may be covered by a standing grant.</summary>
    public bool ConfirmsFirst => !Control && (AsksEachTime || Tier >= PermissionTier.Level3Execute);

    /// <summary>The compact planner line: <c>name(target: hint; arg: hint) - summary [ask]</c>.</summary>
    public string Signature
    {
        get
        {
            var parts = new List<string>();
            if (Target is { } t) parts.Add((t.Required ? "target: " : "target?: ") + t.Hint);
            parts.AddRange(Args.Select(a => a.Name + (a.Required ? ": " : "?: ") + a.Hint));
            var tag = ConfirmsFirst ? " [ask]" : RisesPerRequest ? " [asks if risky]" : "";
            return $"{Name}({string.Join("; ", parts)}) - {Summary}{tag}";
        }
    }
}

public static class ActionCatalog
{
    private static readonly IReadOnlyList<ActionArgSpec> NoArgs = Array.Empty<ActionArgSpec>();

    private static string Clip(string? s, int max = 80)
    {
        var t = ConversationText.Clip(s, max);
        return t.Length == 0 ? "?" : t;
    }

    private static string A(ActionRequest r, string key) => r.Args.TryGetValue(key, out var v) ? v ?? "" : "";

    private static string L(LanguageCode l, string en, string hi, string hg) => l switch
    {
        LanguageCode.English => en,
        LanguageCode.Hindi => hi,
        _ => hg,
    };

    /// <summary>Every entry, in prompt order (everyday things first).</summary>
    public static IReadOnlyList<ActionSpec> All { get; } = Build();

    private static IReadOnlyList<ActionSpec> Build()
    {
        var level = new ActionArgSpec("level", ArgKind.Integer, true, "0-100", 0, 100);
        var step = new ActionArgSpec("step", ArgKind.Integer, false, "1-50, default 10", 1, 50);
        return new List<ActionSpec>
        {
            new("get_time", PermissionTier.Level1Read, null, NoArgs, "say the time (from the clock)",
                (_, l) => L(l, "Shall I tell you the time?", "क्या मैं समय बता दूँ?", "Time bata doon?")),
            new("get_date", PermissionTier.Level1Read, null, NoArgs, "say today's date and weekday",
                (_, l) => L(l, "Shall I tell you today's date?", "क्या मैं आज की तारीख बता दूँ?", "Aaj ki date bata doon?")),
            new("get_battery", PermissionTier.Level1Read, null, NoArgs, "say battery level and charging",
                (_, l) => L(l, "Shall I check the battery?", "क्या मैं बैटरी देख लूँ?", "Battery check kar loon?")),
            new("get_volume", PermissionTier.Level1Read, null, NoArgs, "say the speaker volume",
                (_, l) => L(l, "Shall I check the volume?", "क्या मैं वॉल्यूम देख लूँ?", "Volume check kar loon?")),
            new("volume_set", PermissionTier.Level2Assist, null, new[] { level }, "set the speaker volume",
                (r, l) => L(l, $"Shall I set the volume to {Clip(A(r, "level"), 4)} percent?", $"क्या वॉल्यूम {Clip(A(r, "level"), 4)} प्रतिशत कर दूँ?", $"Volume {Clip(A(r, "level"), 4)} percent kar doon?")),
            new("volume_up", PermissionTier.Level2Assist, null, new[] { step }, "turn the volume up",
                (_, l) => L(l, "Shall I turn the volume up?", "क्या वॉल्यूम बढ़ा दूँ?", "Volume badha doon?")),
            new("volume_down", PermissionTier.Level2Assist, null, new[] { step }, "turn the volume down",
                (_, l) => L(l, "Shall I turn the volume down?", "क्या वॉल्यूम कम कर दूँ?", "Volume kam kar doon?")),
            new("volume_mute", PermissionTier.Level2Assist, null, NoArgs, "mute the speaker",
                (_, l) => L(l, "Shall I mute the sound?", "क्या आवाज़ म्यूट कर दूँ?", "Awaaz mute kar doon?")),
            new("volume_unmute", PermissionTier.Level2Assist, null, NoArgs, "unmute the speaker",
                (_, l) => L(l, "Shall I turn the sound back on?", "क्या आवाज़ वापस चालू कर दूँ?", "Awaaz wapas chalu kar doon?")),
            new("open_folder", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Path, true, "a path, or downloads|documents|desktop|pictures|music|videos"),
                NoArgs, "open a folder in File Explorer",
                (r, l) => L(l, $"Shall I open the folder {Clip(r.Target)}?", $"क्या मैं {Clip(r.Target)} फ़ोल्डर खोल दूँ?", $"{Clip(r.Target)} folder khol doon?")) { RisesPerRequest = true },
            new("open_app", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, "the app's name as said (any installed app)"),
                NoArgs, "start an installed app",
                (r, l) => L(l, $"Shall I open {Clip(r.Target)}?", $"क्या मैं {Clip(r.Target)} खोल दूँ?", $"{Clip(r.Target)} khol doon?")) { RisesPerRequest = true },
            new("open_website", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Url, true, "an https address or a site name like youtube.com"),
                NoArgs, "open a website (https only)",
                (r, l) => L(l, $"Shall I open {SiteOf(r.Target)} in your browser?", $"क्या मैं {SiteOf(r.Target)} ब्राउज़र में खोल दूँ?", $"{SiteOf(r.Target)} browser mein khol doon?")) { RisesPerRequest = true },
            new("window_state", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, "fullscreen|alwaysOnTop|minimizeToTray|normal|hardRefresh"),
                NoArgs, "change Vaani's own window",
                (r, l) => L(l, $"Shall I change my window to {Clip(r.Target, 30)}?", $"क्या मैं अपनी विंडो {Clip(r.Target, 30)} कर दूँ?", $"Apni window {Clip(r.Target, 30)} kar doon?")),
            // 2026-12-14 Jarvis contract: her OWN settings (whitelist in SelfSettings.cs; privacy / network / brain keys rise to Level 3 and ask),
            // the one Windows page that needs the person's click, and the internet rung of the failure ladder (asks when private or web search is off)
            new("settings_get", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Text, true, SelfSettings.NameList),
                NoArgs, "read my setting",
                (r, l) => L(l, $"Shall I check my setting {Clip(r.Target, 30)}?", $"क्या मैं अपनी सेटिंग {Clip(r.Target, 30)} देख लूँ?", $"Apni setting {Clip(r.Target, 30)} dekh loon?")),
            new("settings_set", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, "as settings_get"),
                new[] { new ActionArgSpec("value", ArgKind.Text, true, "new value or previous") }, "change my own setting",
                (r, l) => SettingConfirm(r, l)) { RisesPerRequest = true },
            new("open_settings_page", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, WindowsSettingsPages.NameList),
                NoArgs, "page for the person's own click",
                (r, l) => L(l, $"Shall I open the Windows {Clip(r.Target, 30)} settings page?", $"क्या मैं Windows की {Clip(r.Target, 30)} सेटिंग खोल दूँ?", $"Windows ki {Clip(r.Target, 30)} setting khol doon?")),
            new("web_search", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, "search words"),
                NoArgs, "facts I lack: internet, source named",
                (r, l) => L(l, $"Shall I search the internet for \"{Clip(r.Target, 60)}\"?", $"क्या मैं इंटरनेट पर \"{Clip(r.Target, 60)}\" ढूँढ लूँ?", $"Internet par \"{Clip(r.Target, 60)}\" dhoondh loon?")) { RisesPerRequest = true },
            new("create_document", PermissionTier.Level3Execute, new ActionArgSpec("target", ArgKind.Text, true, "the title"),
                new[] { new ActionArgSpec("format", ArgKind.Text, true, "docx|csv|xlsx|pdf"), new ActionArgSpec("body", ArgKind.Text, false, "short text, max 300 chars") },
                "write a new document file",
                (r, l) => L(l, $"Shall I create a {Clip(A(r, "format"), 8)} document called \"{Clip(r.Target, 60)}\"?", $"क्या मैं \"{Clip(r.Target, 60)}\" नाम का {Clip(A(r, "format"), 8)} डॉक्यूमेंट बना दूँ?", $"\"{Clip(r.Target, 60)}\" naam ka {Clip(A(r, "format"), 8)} document bana doon?")),
            new("run_sandbox", PermissionTier.Level3Execute, null,
                new[] { new ActionArgSpec("tool", ArgKind.Text, true, "the program"), new ActionArgSpec("arguments", ArgKind.Text, false, "its arguments"), new ActionArgSpec("source_dir", ArgKind.Path, false, "a folder to copy in") },
                "run a command in the isolated sandbox",
                (r, l) => L(l, $"Shall I run \"{Clip(A(r, "tool") + " " + A(r, "arguments"), 60)}\" in the sandbox?", $"क्या मैं सैंडबॉक्स में \"{Clip(A(r, "tool") + " " + A(r, "arguments"), 60)}\" चला दूँ?", $"Sandbox mein \"{Clip(A(r, "tool") + " " + A(r, "arguments"), 60)}\" chala doon?")),
            // FW screen class 2026-12-14: "explain the topic on my screen" picked screen_click (0, 0); reading / explaining is its own READ-ONLY action
            new("screen_explain", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Text, false, "what to explain"),
                NoArgs, "read the screen and explain it (read only, no click)",
                (r, l) => L(l, "Shall I read your screen and explain it?", "क्या मैं आपकी स्क्रीन पढ़कर उसका विषय बता दूँ?", "Aapki screen padhkar uska topic bata doon?")),
            new("screen_click", PermissionTier.Level3Execute, null,
                new[] { new ActionArgSpec("x", ArgKind.Integer, true, "pixels", 0, 100000), new ActionArgSpec("y", ArgKind.Integer, true, "pixels", 0, 100000) },
                "click a point, only when told to click",
                (r, l) => L(l, $"Shall I click on the screen at {Clip(A(r, "x"), 6)}, {Clip(A(r, "y"), 6)}?", $"क्या मैं स्क्रीन पर {Clip(A(r, "x"), 6)}, {Clip(A(r, "y"), 6)} पर क्लिक कर दूँ?", $"Screen par {Clip(A(r, "x"), 6)}, {Clip(A(r, "y"), 6)} par click kar doon?")) { AsksEachTime = true },
            new("screen_type", PermissionTier.Level3Execute, new ActionArgSpec("target", ArgKind.Text, false, "the text"),
                new[] { new ActionArgSpec("text", ArgKind.Text, false, "the text to type") }, "type text into the app in front",
                (r, l) => L(l, $"Shall I type this: \"{Clip(TextOr(r, "text"), 60)}\"?", $"क्या मैं यह टाइप कर दूँ: \"{Clip(TextOr(r, "text"), 60)}\"?", $"Yeh type kar doon: \"{Clip(TextOr(r, "text"), 60)}\"?")) { AsksEachTime = true },
            new("screen_click_named", PermissionTier.Level3Execute, new ActionArgSpec("target", ArgKind.Text, false, "the control name"),
                new[] { new ActionArgSpec("name", ArgKind.Text, false, "the control name"), new ActionArgSpec("control_type", ArgKind.Text, false, "button|link|...") },
                "click a named button or control",
                (r, l) => L(l, $"Shall I click \"{Clip(TextOr(r, "name"), 40)}\" on the screen?", $"क्या मैं स्क्रीन पर \"{Clip(TextOr(r, "name"), 40)}\" पर क्लिक कर दूँ?", $"Screen par \"{Clip(TextOr(r, "name"), 40)}\" par click kar doon?")) { AsksEachTime = true },
            new("screen_hotkey", PermissionTier.Level3Execute, new ActionArgSpec("target", ArgKind.Text, false, "keys like ctrl+s"),
                new[] { new ActionArgSpec("chord", ArgKind.Text, false, "same") }, "press a key combination",
                (r, l) => L(l, $"Shall I press {Clip(TextOr(r, "chord"), 30)}?", $"क्या मैं {Clip(TextOr(r, "chord"), 30)} दबा दूँ?", $"{Clip(TextOr(r, "chord"), 30)} press kar doon?")) { AsksEachTime = true },
            new("switch_provider", PermissionTier.Level3Execute, new ActionArgSpec("target", ArgKind.Text, false, "the provider the person named"),
                new[] { new ActionArgSpec("text", ArgKind.Text, false, "their words") }, "change which AI provider answers",
                (_, l) => L(l, "Shall I change which AI provider answers you?", "क्या मैं बदल दूँ कि कौन सा AI प्रोवाइडर आपको जवाब दे?", "Jawab dene wala AI provider badal doon?")) { AsksEachTime = true },
            new("stop_speech", PermissionTier.Level1Read, null, NoArgs, "stop talking",
                (_, l) => L(l, "Shall I stop talking?", "क्या मैं बोलना बंद कर दूँ?", "Bolna band kar doon?")) { Control = true },
            new("stop_all", PermissionTier.Level1Read, null, NoArgs, "stop everything (speech, work, listening)",
                (_, l) => L(l, "Shall I stop everything?", "क्या मैं सब कुछ रोक दूँ?", "Sab kuch rok doon?")) { Control = true },
            new("cancel_one", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Text, false, "work id or title"), NoArgs, "cancel one running work item",
                (r, l) => L(l, $"Shall I cancel {Clip(r.Target, 60)}?", $"क्या मैं {Clip(r.Target, 60)} रद्द कर दूँ?", $"{Clip(r.Target, 60)} cancel kar doon?")) { Control = true },
        };
    }

    private static string TextOr(ActionRequest r, string key) => A(r, key) is { Length: > 0 } v ? v : r.Target;

    /// <summary>"Apni setting baat-cheet ki bhasha ko English kar doon?" (a whitelisted name is said by its label, anything else as given).</summary>
    private static string SettingConfirm(ActionRequest r, LanguageCode l)
    {
        var spec = SelfSettings.Find(r.Target);
        var name = spec?.Label(l) ?? Clip(r.Target, 30);
        var raw = A(r, "value");
        var undo = string.Equals(raw.Trim(), SelfSettings.Previous, StringComparison.OrdinalIgnoreCase);
        var norm = spec is null || undo ? null : SelfSettings.Normalize(spec, raw, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var value = norm is { Ok: true } ? SelfSettings.Display(spec!, norm.Stored, l) : Clip(raw, 40);
        if (undo) return L(l, $"Shall I put my setting {name} back as it was?", $"क्या मैं अपनी सेटिंग {name} पहले जैसी कर दूँ?", $"Apni setting {name} pehle jaisi kar doon?");
        return L(l, $"Shall I change my setting {name} to {value}?", $"क्या मैं अपनी सेटिंग {name} को {value} कर दूँ?", $"Apni setting {name} ko {value} kar doon?");
    }

    private static string SiteOf(string? target)
    {
        var w = WebTargets.Resolve(target);
        return w.Host.Length > 0 ? w.Host : Clip(target, 60);
    }

    /// <summary>SK 2026-12-14 (skills): CONTEXTUAL entries. They are real catalogue actions (schema, tier, handler, confirmation line) but are NOT in
    /// <see cref="All"/> / <see cref="PromptBlock"/>: the planner sees one only in a turn whose situation offers it (use_skill is shown with the skill
    /// shortlist, ConversationPrompt.SkillShortlistHeader), so the planner system text does not grow (measured 8,990 of its 9,000-char budget).</summary>
    public static IReadOnlyList<ActionSpec> Contextual { get; } = new List<ActionSpec>
    {
        // QA 2026-12-17 TC-TXT-08: "Desktop par kaun si files hain" had no tool. READ ONLY (names only), inside the person's own folders.
        new("list_folder", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Path, true, "downloads|documents|desktop|pictures|music|videos or a path inside them"),
        NoArgs, "list the names of the files in a folder (read only)",
        (r, l) => L(l, $"Shall I look at the files in {Clip(r.Target)}?", $"क्या मैं {Clip(r.Target)} की फ़ाइलें देख लूँ?", $"{Clip(r.Target)} ki files dekh loon?")),
        // QA 2026-12-18 HARD-06: "how busy is my PC (CPU / RAM / disk / what is using it)" had no tool. READ ONLY: numbers and program names only.
        new("system_status", PermissionTier.Level1Read, null, NoArgs, "read the PC's CPU, memory, disks and busiest programs (read only)",
            (_, l) => L(l, "Shall I check how busy your PC is?", "क्या मैं देख लूँ कि आपका पीसी कितना व्यस्त है?", "Dekh loon aapka PC kitna busy hai?")),
        // owner 2026-12-18: the last 10 days of everything Vaani did, by keyword / title / type. READ ONLY.
        new("work_history", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Text, false, "keywords or a title of the earlier work, optional"),
            new[] { new ActionArgSpec("kind", ArgKind.Text, false, "work|code|file|system|research|app|settings|memory|screen"), new ActionArgSpec("days", ArgKind.Text, false, "1 to 10 (default 10)") },
            "look up what I did and what was asked in the last 10 days (read only)",
            (_, l) => L(l, "Shall I look through my history?", "क्या मैं अपनी हिस्ट्री देख लूँ?", "Apni history dekh loon?")),
        // QA 2026-12-18 HARD-04: sorting a messy folder had no tool. Level 3 and asked EVERY time with the exact plan on the card; only MOVES files
        // (no delete, no overwrite, no sub-folder content, no program / system files), every move is journalled, and mode undo puts them back
        new("organize_folder", PermissionTier.Level3Execute, new ActionArgSpec("target", ArgKind.Path, true, "the folder's full path, or downloads|documents|desktop|pictures|music|videos"),
            new[] { new ActionArgSpec("mode", ArgKind.Text, false, "by_type (default) | undo (put the last sort of that folder back)") },
            "sort the loose files of a folder into sub-folders by type (moves only, asks first, can be undone)",
            (r, l) => L(l, $"Shall I sort the files in {Clip(r.Target)} into folders by type?", $"क्या मैं {Clip(r.Target)} की फ़ाइलें प्रकार के हिसाब से फ़ोल्डरों में रख दूँ?", $"{Clip(r.Target)} ki files type ke hisaab se folders mein rakh doon?")) { AsksEachTime = true },
        new("use_skill", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Text, true, "a skill id from skills_that_may_fit"),
            NoArgs, "load that imported skill's method for this request (read only, runs nothing)",
            (r, l) => L(l, $"Shall I use the skill {Clip(r.Target, 60)} for this?", $"क्या मैं इसके लिए {Clip(r.Target, 60)} स्किल इस्तेमाल करूँ?", $"Iske liye {Clip(r.Target, 60)} skill use karun?")),
        // OA 2026-12-14 OS ATLAS (docs/OS_ATLAS.md): shown only with the situation's atlas shortlist (ConversationPrompt.AtlasShortlistHeader). The tier of
        // os_do comes from the ATLAS entry (L1 read / L2 change / L3 asks with the exact command), never from the planner; another OS = explain only
        new("os_find", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Text, true, "the task in the person's words or an atlas id"),
            new[] { new ActionArgSpec("os", ArgKind.Text, false, "windows11|windows10|linux|ubuntu|centos|macos|android|ios") },
            "explain how to do an OS task (any OS, read only)",
            (r, l) => L(l, $"Shall I look up how to do \"{Clip(r.Target, 50)}\"?", $"क्या मैं देख लूँ कि \"{Clip(r.Target, 50)}\" कैसे होता है?", $"Dekh loon \"{Clip(r.Target, 50)}\" kaise hota hai?")),
        new("os_do", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Text, true, "an atlas id from the OS list"),
            NoArgs, "run that OS action here (args as the list shows)",
            (r, l) => L(l, $"Shall I run the computer action {Clip(r.Target, 40)}?", $"क्या मैं कंप्यूटर का काम {Clip(r.Target, 40)} चला दूँ?", $"Computer ka kaam {Clip(r.Target, 40)} chala doon?")) { RisesPerRequest = true, OpenArgs = true },
        new("os_troubleshoot", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Text, true, "a pb. id from the OS list or the problem"),
            NoArgs, "read-only checks for a PC problem, then fixes one by one",
            (r, l) => L(l, $"Shall I check what is wrong ({Clip(r.Target, 40)})?", $"क्या मैं जाँच लूँ कि क्या गड़बड़ है ({Clip(r.Target, 40)})?", $"Check kar loon kya gadbad hai ({Clip(r.Target, 40)})?")) { RisesPerRequest = true },
        // WT 2026-12-14 WEB FORM TASK (docs/HACKATHON_REGISTRATION_RUNBOOK.md): shown only through the turn's notes when the sentence is about a form /
        // registration or a form task is paused (VAANI.Wiring.WebTasks.WebTaskWiring.Hint). Opening + reading is Level 2; every personal value batch,
        // consent tick and submit / next click is its own Level-3 question with the exact data (the handler's RiskOf); login / password / OTP / CAPTCHA /
        // payment = the person does it himself
        new("web_form_task", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, "the https page of the form, \"current\" = the browser page in front, \"continue\", or \"stop\""),
            new[]
            {
                new ActionArgSpec("browser", ArgKind.Text, false, "chrome|edge|default|current (= the window already showing that site)"),
                new ActionArgSpec("event", ArgKind.Text, false, "the event / card name when a page lists several"),
                new ActionArgSpec("facts_from", ArgKind.Path, false, "a file with the person's details to import first"),
                new ActionArgSpec("field", ArgKind.Text, false, "the form field I asked about"),
                new ActionArgSpec("value", ArgKind.Text, false, "the person's answer for that field"),
                new ActionArgSpec("gate", ArgKind.Text, false, "the step id I asked about"),
            },
            "fill a web form for the person in their browser; asks before personal data, ticks and every submit",
            (r, l) => L(l, $"Shall I fill the form at {Clip(r.Target, 60)} for you? I will ask before sending anything.",
                $"क्या मैं {Clip(r.Target, 60)} का फ़ॉर्म आपके लिए भर दूँ? कुछ भी भेजने से पहले पूछूँगी।",
                $"{Clip(r.Target, 60)} ka form aapke liye bhar doon? Kuch bhi bhejne se pehle poochungi.")) { RisesPerRequest = true },
        // RF 2026-12-14 REPO FIX (docs/PLAN_REPO_FIX_2026-12-14.md): shown only through the turn's notes when the sentence names a folder / repo AND asks
        // for a change (VAANI.Wiring.RepoFix.RepoFixWiring.Hint). For a real folder the handler's RiskOf raises it to Level 3, asked EVERY time (a standing
        // grant never covers it): the person's yes to that ONE card is the grant for exactly that folder and this task; then a bounded tool loop reads,
        // edits (backup + read-back) and runs the project's own tests inside that folder only
        new("repo_fix", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Path, true, "the folder's full path as the person named it"),
            new[] { new ActionArgSpec("task", ArgKind.Text, false, "the change in one line") },
            "read, change and test code inside that folder myself; asks first",
            (r, l) => L(l, $"Shall I work on the code in the folder {Clip(r.Target, 80)}?",
                $"क्या मैं {Clip(r.Target, 80)} फ़ोल्डर के कोड पर काम करूँ?",
                $"Kya main {Clip(r.Target, 80)} folder ke code par kaam karun?")) { RisesPerRequest = true },
        // Owner 2026-12-15 READ DOCUMENT ("read this file and answer, with all file types, no cap"): shown only through the turn's notes when the sentence
        // names an existing file / folder (typed or attached; VAANI.Wiring.Documents.DocumentWiring.Hint). Read only, so Level 2: it runs at once and says
        // what it does; places that hold keys / secrets are refused by the handler. Every part of every file is read locally, then answered
        new("read_document", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Path, true, "the file's or folder's full path as the person named it"),
            new[] { new ActionArgSpec("question", ArgKind.Text, false, "the person's question in one line") },
            "read that file or folder here (any kind) and answer from it",
            (r, l) => L(l, $"Shall I read {Clip(r.Target, 80)} and answer from it?",
                $"क्या मैं {Clip(r.Target, 80)} पढ़कर उससे जवाब दूँ?",
                $"Kya main {Clip(r.Target, 80)} padh kar usse jawab doon?")),
        // Owner 2026-12-15 SELF-WRITTEN READERS ("she adds new functionality herself"): offered only for a named file whose type Vaani has no reader
        // for. Level 3, asked every time: it writes a program and later runs it (VAANI.Wiring.Documents.AddReaderHandler; Vaani's own test must pass)
        new("add_file_reader", PermissionTier.Level3Execute, new ActionArgSpec("target", ArgKind.Path, true, "a file of the new type (full path)"),
            NoArgs, "write, test and then use a reader for that file type; asks first",
            (r, l) => L(l, $"Shall I write a reader for files like {Clip(r.Target, 80)}?",
                $"क्या मैं {Clip(r.Target, 80)} जैसी फ़ाइलों के लिए रीडर बनाऊँ?",
                $"Kya main {Clip(r.Target, 80)} jaisi files ke liye reader banaun?")) { AsksEachTime = true },
        // Owner 2026-12-15 CAMERA + CCTV (VAANI.Wiring.Cctv): offered only when the sentence is about a camera / CCTV / who came (CctvWiring.Hint).
        // camera_capture = one photo from this PC's webcam (Level 2, stays on this PC; with a question its text is read and answered). cctv_add stores
        // a credential, cctv_remove forgets one, cctv_watch start = continuous monitoring: base Level 2 RAISED to Level 3 by the handler's RiskOf for
        // every request that would act (asks first); a request that only asks for a missing detail / a stop runs at once. The rest read / one picture
        new("camera_capture", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, false, "camera name if several"),
            new[] { new ActionArgSpec("question", ArgKind.Text, false, "what to read / answer from the photo") }, "take one photo with this PC's camera",
            (r, l) => L(l, "Shall I take a photo with this PC's camera?", "क्या मैं इस PC के कैमरे से फ़ोटो लूँ?", "Kya main is PC ke camera se photo lun?")),
        new("cctv_add", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, false, "the camera's name"),
            new[]
            {
                new ActionArgSpec("host", ArgKind.Text, false, "IP address"), new ActionArgSpec("password", ArgKind.Text, false, "the camera password"),
                new ActionArgSpec("user", ArgKind.Text, false, "default admin"), new ActionArgSpec("port", ArgKind.Integer, false, "default 80", 1, 65535),
                new ActionArgSpec("channel", ArgKind.Integer, false, "default 1", 1, 64),
            },
            "add a Hikvision CCTV camera (asks first)",
            (r, l) => L(l, $"Shall I add the CCTV camera {Clip(r.Target, 40)}?", $"क्या मैं CCTV कैमरा {Clip(r.Target, 40)} जोड़ दूँ?", $"CCTV camera {Clip(r.Target, 40)} add kar doon?")) { RisesPerRequest = true },
        new("cctv_remove", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, "the camera's name or number"), NoArgs, "remove a CCTV camera (asks first)",
            (r, l) => L(l, $"Shall I remove the camera {Clip(r.Target, 40)}?", $"क्या मैं कैमरा {Clip(r.Target, 40)} हटा दूँ?", $"Camera {Clip(r.Target, 40)} hata doon?")) { RisesPerRequest = true },
        new("cctv_list", PermissionTier.Level1Read, null, NoArgs, "list the CCTV cameras",
            (_, l) => L(l, "Shall I list the cameras?", "क्या मैं कैमरों की सूची बताऊँ?", "Cameras ki list bataun?")),
        new("cctv_test", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, false, "camera name, number or all"), NoArgs, "check a camera's login and picture",
            (r, l) => L(l, $"Shall I check the camera {Clip(r.Target, 40)}?", $"क्या मैं कैमरा {Clip(r.Target, 40)} जाँच लूँ?", $"Camera {Clip(r.Target, 40)} check kar loon?")),
        new("cctv_snapshot", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, false, "the camera's name or number"), NoArgs, "one picture from a CCTV camera",
            (r, l) => L(l, $"Shall I take a picture from the camera {Clip(r.Target, 40)}?", $"क्या मैं कैमरा {Clip(r.Target, 40)} से तस्वीर लूँ?", $"Camera {Clip(r.Target, 40)} se picture lun?")),
        new("cctv_watch", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, "start or stop"),
            new[] { new ActionArgSpec("resume", ArgKind.Text, false, "never set (Vaani's own start at app open)") }, "watch the cameras and tell when a person comes",
            (r, l) => L(l, "Shall I watch your cameras and tell you when someone comes?", "क्या मैं आपके कैमरों पर नज़र रखूँ और कोई आए तो बताऊँ?", "Kya main aapke cameras par nazar rakhun aur koi aaye to bataun?")) { RisesPerRequest = true },
        new("cctv_status", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Text, false, "camera or today"), NoArgs, "the watch, the cameras and who came",
            (_, l) => L(l, "Shall I tell you the CCTV status and who came?", "क्या मैं CCTV की स्थिति और कौन आया, बताऊँ?", "CCTV ka status aur kaun aaya, bataun?")),
        // owner 2026-12-15 ("Rahul aaya"): faces Vaani knows (SFace features only, DPAPI, on this PC). Enrol / forget rise to Level 3 per request (asks)
        new("cctv_enroll", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, "the person's name"),
            new[] { new ActionArgSpec("photo", ArgKind.Path, false, "a picture path; default the last photo I showed") }, "remember a person's face from a photo (asks first)",
            (r, l) => L(l, $"Shall I remember this face as {Clip(r.Target, 40)}?", $"क्या मैं यह चेहरा {Clip(r.Target, 40)} नाम से याद रखूँ?", $"Kya main yeh chehra {Clip(r.Target, 40)} naam se yaad rakhun?")) { RisesPerRequest = true },
        new("cctv_forget", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, "the person's name"), NoArgs, "forget a person's face (asks first)",
            (r, l) => L(l, $"Shall I forget {Clip(r.Target, 40)}'s face?", $"क्या मैं {Clip(r.Target, 40)} का चेहरा भूल जाऊँ?", $"Kya main {Clip(r.Target, 40)} ka chehra bhool jaun?")) { RisesPerRequest = true },
        new("cctv_people", PermissionTier.Level1Read, null, NoArgs, "whose faces I know",
            (_, l) => L(l, "Shall I tell you whose faces I know?", "क्या मैं बताऊँ कि मुझे किन के चेहरे याद हैं?", "Bataun mujhe kin ke chehre yaad hain?")),
        // Owner 2026-12-15 VOICE DOCUMENT MODE ("open the document, read it, explain, keep scrolling - smoothly by voice"; VAANI.Wiring.VoiceDoc). Offered
        // per turn only (VoiceDocWiring.Hint): read_aloud while a reading is open or a document / the screen is named; screen_scroll for scroll words or
        // right after a scroll; open_file for a named document file. read_aloud only reads (Level 2 like read_document). screen_scroll is Level 2 through
        // the window's own scroll pattern and rises to Level 3, asked every time, for the key fallback (argued in ScreenScrollHandler.cs). open_file is
        // Level 2 inside the person's profile and asks outside it (like open_folder)
        new("read_aloud", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Path, false, "a file path, or \"screen\" (the window in front); none = the open reading"),
            new[]
            {
                new ActionArgSpec("do", ArgKind.Text, false, "start|restart|next|back|repeat|goto|explain|summary|stop"),
                new ActionArgSpec("page", ArgKind.Integer, false, "page number for goto", 1, 100000),
                new ActionArgSpec("part", ArgKind.Integer, false, "part number for goto", 1, 100000),
                new ActionArgSpec("question", ArgKind.Text, false, "what to explain, in one line"),
            },
            "read a document or the screen aloud, part by part, and go on / back / explain",
            (r, l) => L(l, "Shall I read it aloud?", "क्या मैं इसे पढ़कर सुनाऊँ?", "Kya main ise padh kar sunaun?")),
        new("screen_scroll", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, true, "down|up|page_down|page_up|top|bottom"),
            new[] { new ActionArgSpec("times", ArgKind.Integer, false, "1-20, default 1", 1, 20), new ActionArgSpec("way", ArgKind.Text, false, "keys (only when I asked)") },
            "scroll the window in front (not mine)",
            (r, l) => L(l, $"Shall I scroll the window in front {Clip(r.Target, 20)}?", $"क्या मैं सामने की विंडो {Clip(r.Target, 20)} स्क्रॉल कर दूँ?", $"Kya main saamne ki window {Clip(r.Target, 20)} scroll kar doon?")) { RisesPerRequest = true },
        new("open_file", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Path, true, "the document file's full path"),
            NoArgs, "open a document file in its own app",
            (r, l) => L(l, $"Shall I open {Clip(r.Target, 80)}?", $"क्या मैं {Clip(r.Target, 80)} खोल दूँ?", $"Kya main {Clip(r.Target, 80)} khol doon?")) { RisesPerRequest = true },
        // Owner 2026-12-15 MAIL ("take a screenshot of it and attach it in an email"; VAANI.Wiring.Mail). Offered only when the sentence is about a
        // screenshot or a mail (MailWiring.Hint). screenshot_save saves a PNG in Vaani's work folder and says the path (Level 2); with "then" it hands the
        // picture to compose_email / send_email, which are HELD for the person's yes as usual. compose_email = an Outlook DRAFT shown to the person (Level 3,
        // nothing sent); send_email = Level 4, the card ALWAYS shows the exact recipients, subject and attachment names / sizes; sent via Outlook's default account
        new("screenshot_save", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, false, "screen|window|<a window's title or program>"),
            new[]
            {
                new ActionArgSpec("then", ArgKind.Text, false, "send_email|compose_email"), new ActionArgSpec("to", ArgKind.Text, false, "recipients for then"),
                new ActionArgSpec("subject", ArgKind.Text, false, "mail subject for then"), new ActionArgSpec("body", ArgKind.Text, false, "mail text for then"),
            },
            "save a screenshot (PNG) and say where",
            (r, l) => L(l, "Shall I take a screenshot?", "क्या मैं स्क्रीनशॉट ले लूँ?", "Screenshot le loon?")),
        new("compose_email", PermissionTier.Level3Execute, new ActionArgSpec("target", ArgKind.Text, false, "recipients: addresses or names, comma-separated"),
            new[]
            {
                new ActionArgSpec("to", ArgKind.Text, false, "recipients (same as target)"), new ActionArgSpec("subject", ArgKind.Text, false, "the subject"), new ActionArgSpec("body", ArgKind.Text, false, "the mail text"),
                new ActionArgSpec("cc", ArgKind.Text, false, "cc recipients"), new ActionArgSpec("attach", ArgKind.Text, false, "file paths separated by ; or \"screenshot\""),
            },
            "make an Outlook draft and show it (sends nothing)",
            (r, l) => L(l, $"Shall I make an email draft to {Clip(r.Target, 60)}?", $"क्या मैं {Clip(r.Target, 60)} के लिए ईमेल का ड्राफ़्ट बना दूँ?", $"{Clip(r.Target, 60)} ke liye email ka draft bana doon?")),
        new("send_email", PermissionTier.Level4Sensitive, new ActionArgSpec("target", ArgKind.Text, false, "recipients: addresses or names, comma-separated"),
            new[]
            {
                new ActionArgSpec("to", ArgKind.Text, false, "recipients (same as target)"), new ActionArgSpec("subject", ArgKind.Text, false, "the subject"), new ActionArgSpec("body", ArgKind.Text, false, "the mail text"),
                new ActionArgSpec("cc", ArgKind.Text, false, "cc recipients"), new ActionArgSpec("attach", ArgKind.Text, false, "file paths separated by ; or \"screenshot\""),
            },
            "send an email through Outlook (always asks with the exact mail)",
            (r, l) => L(l, $"Shall I send an email to {Clip(TextOr(r, "to"), 60)}?", $"क्या मैं {Clip(TextOr(r, "to"), 60)} को ईमेल भेज दूँ?", $"{Clip(TextOr(r, "to"), 60)} ko email bhej doon?")) { AsksEachTime = true },
        // Owner 2026-12-15 LIVE PREVIEW ("show the UI in another window while Vaani changes code, all by voice"): offered only when the sentence is about
        // the preview, or (window open) asks to make this page bigger / close it (VAANI.Wiring.Preview.PreviewWiring). Vaani's own window, no focus
        // change, nothing on the PC changes: Level 2, runs at once and says what it did
        new("preview_show", PermissionTier.Level2Assist, new ActionArgSpec("target", ArgKind.Text, false, "the project folder / page, or the local dev-server URL the person named; empty = the running code task"),
            new[] { new ActionArgSpec("size", ArgKind.Text, false, "large = make the window big") },
            "open my Live Preview window beside the person (the change + the page, live)",
            (r, l) => L(l, "Shall I show the live preview?", "क्या मैं लाइव प्रीव्यू दिखाऊँ?", "Live preview dikhaun?")),
        new("preview_hide", PermissionTier.Level2Assist, null, NoArgs, "close my Live Preview window",
            (r, l) => L(l, "Shall I close the live preview?", "क्या मैं लाइव प्रीव्यू बंद कर दूँ?", "Live preview band kar doon?")),
        // Owner 2026-12-15 WINDOW DESK + WORK TRAIL (docs/PLAN_WORKTRAIL_WINDOWDESK_2026-12-15.md; VAANI.Wiring.WindowDesk). Offered per turn (WindowDeskWiring.Hint)
        // and by the self brain's screen mode (ScreenBrainPrompt). They only decide where windows SIT: nothing is sent to another app, nothing is closed,
        // every arrange is undone by work_back (the same Level-2 argument as screen_scroll). Sensitive windows and Vaani's own window are never touched
        new("window_list", PermissionTier.Level1Read, new ActionArgSpec("target", ArgKind.Text, false, "popups = only dialogs / pop-ups; empty = all windows"), NoArgs,
            "list the open windows and pop-ups (title, app, monitor, state)",
            (_, l) => L(l, "Shall I list your open windows?", "क्या मैं आपकी खुली विंडो बताऊँ?", "Kya main aapki khuli windows bataun?")),
        new("window_arrange", PermissionTier.Level2Assist,
            new ActionArgSpec("target", ArgKind.Text, true, "left_right|top_bottom|grid|cascade|left|right|top|bottom|center|maximize|minimize|restore|focus"),
            new[]
            {
                new ActionArgSpec("windows", ArgKind.Text, false, "app or title words separated by commas; empty = the top windows"),
                new ActionArgSpec("count", ArgKind.Integer, false, "how many top windows when none are named", 1, 9),
                new ActionArgSpec("monitor", ArgKind.Integer, false, "monitor number from the left, default the one they are on", 1, 8),
            },
            "place windows on the screen (side by side, grid, halves, maximize, focus); undone by work_back",
            (r, l) => L(l, $"Shall I arrange the windows ({Clip(r.Target, 20)})?", $"क्या मैं विंडो ({Clip(r.Target, 20)}) सजा दूँ?", $"Kya main windows ({Clip(r.Target, 20)}) arrange kar doon?")),
        new("work_back", PermissionTier.Level2Assist, null,
            new[] { new ActionArgSpec("times", ArgKind.Integer, false, "1-10, default 1", 1, 10) },
            "undo my last window changes (go back in the work trail)",
            (_, l) => L(l, "Shall I go back one step?", "क्या मैं एक कदम पीछे जाऊँ?", "Kya main ek step wapas jaun?")),
        new("work_forward", PermissionTier.Level2Assist, null,
            new[] { new ActionArgSpec("times", ArgKind.Integer, false, "1-10, default 1", 1, 10) },
            "redo what I just undid (go forward in the work trail)",
            (_, l) => L(l, "Shall I go forward one step?", "क्या मैं एक कदम आगे जाऊँ?", "Kya main ek step aage jaun?")),
        new("work_trail", PermissionTier.Level1Read, null, NoArgs, "tell what I did with the windows and where I am in it",
            (_, l) => L(l, "Shall I tell you what I did with the windows?", "क्या मैं बताऊँ कि मैंने विंडो के साथ क्या किया?", "Kya main bataun maine windows ke saath kya kiya?")),
        new("session_start", PermissionTier.Level3Execute, null,
            new[] { new ActionArgSpec("minutes", ArgKind.Integer, false, "1-60, default 10", 1, 60) },
            "allow me to do window and screen work (arrange, list, undo, scroll) for a while without asking each step; everything else still asks",
            (r, l) => L(l, "Shall I do window and screen work for the next few minutes without asking each step? I will still ask before anything else.",
                "क्या मैं अगले कुछ मिनट विंडो और स्क्रीन का काम हर कदम पर पूछे बिना करूँ? बाकी हर चीज़ से पहले पूछूँगी।",
                "Kya main agle kuch minute windows aur screen ka kaam har step par poochhe bina karun? Baaki sab se pehle poochhungi.")),
        new("session_stop", PermissionTier.Level1Read, null, NoArgs, "end the task session: I ask before every act again",
            (_, l) => L(l, "Shall I end the session?", "क्या मैं सेशन ख़त्म कर दूँ?", "Kya main session khatam kar doon?")),
        new("live_start", PermissionTier.Level2Assist, null,   // owner 2026-12-18: "live mode on" by voice switches it on at once (no yes); the risky acts inside Live Mode still ask

            new[] { new ActionArgSpec("minutes", ArgKind.Integer, false, "1-30, default 10", 1, 30), new ActionArgSpec("goal", ArgKind.Text, false, "the order to do first on the screen, as the person said it") },
            "Live Mode: I watch the screen and click, type, press keys and open apps by the person's voice, one step at a time, until they say stop; send / submit / pay / delete / install and commands still ask",
            (r, l) => L(l, "Shall I go live: watch your screen and do what you say, step by step, for the next few minutes? I still ask before send, pay, delete or install.",
                "क्या मैं लाइव मोड चालू करूँ: आपकी स्क्रीन देखकर, आप जो कहें वो एक-एक कदम करूँ? भेजने, पेमेंट, डिलीट या इंस्टॉल से पहले पूछूँगी।",
                "Kya main live mode chalu karun: tumhari screen dekhkar, jo bolo woh ek-ek step karun? Bhejne, payment, delete ya install se pehle poochhungi.")),
        new("live_stop", PermissionTier.Level1Read, null, NoArgs, "switch Live Mode off",
            (_, l) => L(l, "Shall I switch Live Mode off?", "क्या मैं लाइव मोड बंद कर दूँ?", "Kya main live mode band kar doon?")),
    };

    private static readonly Dictionary<string, ActionSpec> ByName = All.Concat(Contextual).ToDictionary(s => s.Name, StringComparer.Ordinal);

    /// <summary>The entry with exactly this name (names are lower-case snake_case), or null.</summary>
    public static ActionSpec? Find(string? name) => name is not null && ByName.TryGetValue(name, out var s) ? s : null;

    /// <summary>The spoken confirmation question for a request in the person's language (the entry's line; a generic one for an unknown name).</summary>
    public static string ConfirmLine(ActionRequest r, LanguageCode lang) => Find(r?.Action) is { } s
        ? s.Confirm(r!, lang)
        : L(lang, "Shall I do that?", "क्या मैं यह कर दूँ?", "Yeh kar doon?");

    /// <summary>Checks a request against the schema. Never throws.</summary>
    public static ActionCheck Check(ActionRequest? r)
    {
        if (r is null) return new(ActionCheckCode.UnknownAction, "no action");
        var spec = Find(r.Action);
        if (spec is null) return new(ActionCheckCode.UnknownAction, $"'{ConversationText.Clip(r.Action, 40)}' is not in the action catalogue");
        var target = r.Target ?? "";
        // an action without a target ignores one (models often fill "system" / "none"): harmless, never a rejection
        if (spec.Target is null) { }
        else if (string.IsNullOrWhiteSpace(target))
        {
            if (spec.Target.Required) return new(ActionCheckCode.MissingTarget, $"{spec.Name} needs a target ({spec.Target.Hint})");
        }
        else if (CheckValue(spec.Target, target) is { } bad) return new(ActionCheckCode.BadArg, $"target: {bad}");

        var args = r.Args ?? new Dictionary<string, string>();
        foreach (var (key, value) in args)
        {
            var a = spec.Args.FirstOrDefault(x => x.Name == key);
            if (a is null && spec.OpenArgs)
            {
                // os_do: the atlas entry owns the argument schema (typed + escaped there); here only the shape of the name is checked
                if (!ConversationText.IsIdentifier(key, ConversationPlanValidator.ArgKeyMax)) return new(ActionCheckCode.UnknownArg, $"{spec.Name}: '{ConversationText.Clip(key, 40)}' is not an argument name");
                continue;
            }
            if (a is null) return new(ActionCheckCode.UnknownArg, $"{spec.Name} has no argument '{ConversationText.Clip(key, 40)}'");
            if (string.IsNullOrWhiteSpace(value))
            {
                if (a.Required) return new(ActionCheckCode.MissingArg, $"{spec.Name} needs {a.Name} ({a.Hint})");
                continue;
            }
            if (CheckValue(a, value) is { } bad) return new(ActionCheckCode.BadArg, $"{a.Name}: {bad}");
        }
        foreach (var a in spec.Args.Where(a => a.Required))
            if (!args.TryGetValue(a.Name, out var v) || string.IsNullOrWhiteSpace(v)) return new(ActionCheckCode.MissingArg, $"{spec.Name} needs {a.Name} ({a.Hint})");
        return ActionCheck.Fine;
    }

    private static string? CheckValue(ActionArgSpec a, string value)
    {
        switch (a.Kind)
        {
            case ArgKind.Integer:
                if (!int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return $"'{ConversationText.Clip(value, 20)}' is not a whole number";
                if (n < a.Min || n > a.Max) return $"{n} is outside {a.Min}..{a.Max}";
                return null;
            case ArgKind.Url:
                var w = WebTargets.Resolve(value);
                return w.Ok ? null : w.Reason;
            case ArgKind.Path:
                var p = value.Trim();
                if (p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith("//", StringComparison.Ordinal)) return "network and device paths are not allowed";
                if (p.Replace('/', '\\').Split('\\').Any(s => s == "..")) return "'..' is not allowed in a path";
                return null;
            default:
                return null;
        }
    }

    /// <summary>The block the planner prompt shows: one compact line per entry.</summary>
    public static string PromptBlock() => string.Join("\n", All.Select(s => s.Signature));
}
