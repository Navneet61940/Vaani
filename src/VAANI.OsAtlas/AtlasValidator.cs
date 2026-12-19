// OS ATLAS strict validator. The build (VAANI.OsAtlas.Cli validate, run after every build of the CLI) and the unit tests fail on ANY issue below.
// It is also the ONLY gate for learned entries (LearnedPromotion): a model never decides whether an entry is valid. Rule codes (docs/OS_ATLAS.md):
//   AT00 unreadable JSON / unknown field          AT01 schema_version mismatch               AT02 missing required field
//   AT03 bad id                                    AT04 unknown domain                        AT05 unknown os key
//   AT06 an OS variant is missing                  AT07 duplicate id                          AT08 the same intent phrase in two entries
//   AT09 English / Hindi (Devanagari) / Hinglish (Roman) intents missing or in the wrong script
//   AT10 unknown method / shell / privilege / output_parse / inherit problem                   AT11 a variant without "verified"
//   AT12 an available variant without a risk tier  AT13 an L3 action without the confirmation text in three languages
//   AT14 placeholder concatenated into an argv element (path/string), unknown placeholder, a required arg a command never uses
//   AT15 a destructive command (rm -rf, format, diskpart, dd, mkfs, reg delete, del /s, kill, shutdown, uninstall ...) not marked L3
//   AT16 L2 / L3 without undo (or "irreversible": true) or without verify                      AT17 method fields incomplete
//   AT18 bad argument spec                         AT19 VERIFIED_LOCAL on an OS this machine cannot run, or without evidence
//   AT20 a cmd.exe variant with a free-text placeholder (cmd parsing cannot be made safe)      AT21 an eval sink in argv
//   AT22 playbook errors                           AT23 a command variant without "source"    AT24 reversible + irreversible both set
//   AT25 learned metadata invalid                   AT26 summary longer than 100 characters (shortlist budget)
using System.Text.RegularExpressions;

namespace VAANI.OsAtlas;

public sealed record AtlasIssue(string Code, string File, string? Id, string Message)
{
    public override string ToString() => $"{Code} {File}{(Id is null ? "" : " [" + Id + "]")}: {Message}";
}

public sealed record ValidatorOptions(IReadOnlySet<string> LocalOs)
{
    /// <summary>This build machine is Windows: only windows11 / windows10 variants may claim VERIFIED_LOCAL.</summary>
    public static ValidatorOptions Default { get; } = new(new HashSet<string>(StringComparer.Ordinal) { "windows11", "windows10" });
}

public static partial class AtlasValidator
{
    public const int SummaryMax = 100;

    [GeneratedRegex(@"^[a-z][a-z0-9_]*(\.[a-z0-9_]+)+$")] private static partial Regex IdRegex();
    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,31}$")] private static partial Regex ArgNameRegex();
    [GeneratedRegex(@"\{\{([^{}]*)\}\}")] private static partial Regex PlaceholderRegex();
    [GeneratedRegex(@"^\{\{([a-z][a-z0-9_]*)\}\}$")] private static partial Regex WholePlaceholderRegex();
    [GeneratedRegex(@"^[A-Za-z0-9_.:+-]{1,64}$")] private static partial Regex SafeEnumValueRegex();

    /// <summary>Commands that destroy data, stop work or tamper with security. Matched on the argv joined by spaces, lower case.</summary>
    private static readonly Regex Destructive = new(
        @"(^|\s)rm\s+(-\S*[rf]\S*|--recursive|--force)|(^|\s)rmdir(\s|$)|(^|\s)(format|format\.com)(\s|$)|format-volume|(^|\s)diskpart|(^|\s)clean(\s|$)|"
        + @"(^|\s)dd\s|(^|\s)mkfs|(^|\s)wipefs|(^|\s)shred|(^|\s)(s?fdisk|parted)(\s|$)|reg(\.exe)?\s+delete|(^|\s)(del|erase)(\s|$)|(^|\s)rd\s+/s|"
        + @"remove-item|clear-disk|initialize-disk|remove-partition|reset-physicaldisk|clear-recyclebin|cipher(\.exe)?\s+/w|vssadmin(\.exe)?\s+delete|bcdedit|"
        + @"diskutil\s+(erase|zero|secureerase|partitiondisk|deletevolume)|tmutil\s+delete|(^|\s)pm\s+(uninstall|clear)|"
        + @"(^|\s)(shutdown|reboot|poweroff|halt)(\.exe)?(\s|$)|restart-computer|stop-computer|systemctl\s+(poweroff|reboot|halt)|(^|\s)svc\s+power\s+(reboot|shutdown)|"
        + @"stop-process|taskkill|(^|\s)(kill|pkill|killall)(\s|$)|am\s+force-stop|"
        + @"uninstall|remove-appxpackage|(^|\s)(apt|apt-get|dnf|yum)\s+(remove|purge|autoremove)|(^|\s)rpm\s+-e|(^|\s)snap\s+remove|brew\s+uninstall|"
        + @"userdel|remove-localuser|net\s+user\s+\S+\s+/delete|set-mppreference\s+-disable|advfirewall\s+set\s+\S+\s+state\s+off|ufw\s+disable|"
        + @"winsock\s+reset|int\s+ip\s+reset|chmod\s+-r|chown\s+-r|csrutil\s+disable",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Things that would turn data into code inside the command (never allowed in argv).</summary>
    private static readonly Regex EvalSink = new(@"(^|[\s;|(])(invoke-expression|iex|eval|source)(\s|$)|-encodedcommand|(^|\s)(bash|sh|zsh)\s+-c(\s|$)|(^|\s)cmd(\.exe)?\s+/c|\[scriptblock\]::create",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsDestructive(IEnumerable<string> argv) => Destructive.IsMatch(string.Join(' ', argv));

    /// <summary>Validates loaded sources. <paramref name="extraIds"/> = ids that exist elsewhere (the shipped base, when validating learned entries).</summary>
    public static IReadOnlyList<AtlasIssue> Validate(AtlasLoadResult load, ValidatorOptions? options = null, IReadOnlySet<string>? extraIds = null, bool learnedMode = false)
    {
        options ??= ValidatorOptions.Default;
        var issues = new List<AtlasIssue>(load.LoadIssues);
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var phrases = new Dictionary<string, string>(StringComparer.Ordinal);
        var byId = new Dictionary<string, RawAction>(StringComparer.Ordinal);

        foreach (var ra in load.Actions)
        {
            var a = ra.Dto;
            var f = ra.File;
            var id = a.Id;
            void Add(string code, string msg) => issues.Add(new AtlasIssue(code, f, id, msg));

            if (string.IsNullOrWhiteSpace(id)) { Add("AT02", "id is missing"); continue; }
            if (!IdRegex().IsMatch(id)) Add("AT03", "id must be lower-case dotted words like net.wifi.list");
            if (ids.TryGetValue(id, out var other)) Add("AT07", $"duplicate id (also in {other})");
            else if (extraIds?.Contains(id) == true) Add("AT07", "duplicate id (already in the shipped atlas)");
            else { ids[id] = f; byId[id] = ra; }
            if (string.IsNullOrWhiteSpace(a.Domain)) Add("AT02", "domain is missing");
            else if (!AtlasVocabulary.Domains.Contains(a.Domain)) Add("AT04", $"unknown domain '{a.Domain}'");
            if (string.IsNullOrWhiteSpace(a.Title)) Add("AT02", "title is missing");
            if (string.IsNullOrWhiteSpace(a.Summary)) Add("AT02", "summary is missing");
            else if (a.Summary.Length > SummaryMax) Add("AT26", $"summary is {a.Summary.Length} characters (max {SummaryMax})");
            CheckIntents(a.Intents, Add);
            foreach (var ph in IntentPhrases(a.Intents))
            {
                if (phrases.TryGetValue(ph, out var owner) && owner != id) Add("AT08", $"intent '{ph}' is also an intent of {owner}");
                else phrases[ph] = id;
            }

            var args = CheckArgs(a.Args, Add);
            foreach (var (k, val) in a.ExampleArgs ?? new())
            {
                if (!args.TryGetValue(k, out var spec) || spec.Type is null) { Add("AT18", $"example_args names '{k}', which is not a declared arg"); continue; }
                var check = CommandBuilder.CheckValue(new AtlasArg(spec.Name!, spec.Type, spec.Required, spec.Pattern, spec.Min, spec.Max,
                    (IReadOnlyList<string>?)spec.Values ?? Array.Empty<string>(), spec.Sensitive, spec.Hint ?? "", spec.AllowLeadingDash), val ?? "");
                if (!check.Ok) Add("AT18", $"example_args {k}: {check.Why}");
            }
            if (a.Variants is null || a.Variants.Count == 0) { Add("AT02", "variants are missing"); continue; }
            foreach (var key in a.Variants.Keys.Where(k => !AtlasVocabulary.OsKeys.Contains(k))) Add("AT05", $"unknown os '{key}' (allowed: {string.Join(", ", AtlasVocabulary.OsKeys)})");
            foreach (var os in AtlasVocabulary.OsKeys.Where(k => !a.Variants.ContainsKey(k)))
                Add("AT06", $"no variant for {os}: add it, or \"method\": \"not_available\" with a \"reason\"");
            foreach (var e in ra.InheritErrors) Add("AT10", e);

            var anyL3 = false;
            var usedArgs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (os, raw) in a.Variants)
            {
                if (!AtlasVocabulary.OsKeys.Contains(os)) continue;
                var v = ra.Resolved.TryGetValue(os, out var rv) ? rv : raw;
                void AddV(string code, string msg) => Add(code, os + ": " + msg);
                if (string.IsNullOrWhiteSpace(raw.Verified)) AddV("AT11", "\"verified\" is missing (VERIFIED_LOCAL | HELP_CHECKED | REFERENCE_ONLY; never inherited)");
                else if (!AtlasVocabulary.Verified.Contains(raw.Verified)) AddV("AT10", $"unknown verified level '{raw.Verified}'");
                else if (raw.Verified == "VERIFIED_LOCAL")
                {
                    if (!options.LocalOs.Contains(os)) AddV("AT19", "VERIFIED_LOCAL is only possible for an OS this machine runs");
                    if (string.IsNullOrWhiteSpace(raw.VerifiedEvidence)) AddV("AT19", "VERIFIED_LOCAL needs verified_evidence (what ran and the output shape)");
                }
                if (string.IsNullOrWhiteSpace(v.Method) || !AtlasVocabulary.Methods.Contains(v.Method)) { AddV("AT10", $"unknown method '{v.Method}'"); continue; }
                if (v.Method == "not_available")
                {
                    if (string.IsNullOrWhiteSpace(v.Reason)) AddV("AT17", "not_available needs a reason");
                    continue;
                }
                if (v.Shell is not null && !AtlasVocabulary.Shells.Contains(v.Shell)) AddV("AT10", $"unknown shell '{v.Shell}'");
                if (string.IsNullOrWhiteSpace(v.Privilege) || !AtlasVocabulary.Privileges.Contains(v.Privilege)) AddV("AT10", $"unknown privilege '{v.Privilege}'");
                if (v.OutputParse is not null && !AtlasVocabulary.OutputParse.Contains(v.OutputParse)) AddV("AT10", $"unknown output_parse '{v.OutputParse}'");
                if (string.IsNullOrWhiteSpace(v.Risk)) { AddV("AT12", "risk tier is missing (L1 read | L2 reversible change | L3 serious)"); continue; }
                if (!AtlasVocabulary.Risks.Contains(v.Risk)) { AddV("AT12", $"unknown risk '{v.Risk}'"); continue; }
                if (v.Risk == "L3") anyL3 = true;
                if (v.Reversible == true && v.Irreversible == true) AddV("AT24", "reversible and irreversible cannot both be true");
                if (v.Risk is "L2" or "L3")
                {
                    if (v.Undo is null && v.Irreversible != true) AddV("AT16", $"{v.Risk} needs \"undo\" or \"irreversible\": true");
                    if (v.Verify is null) AddV("AT16", $"{v.Risk} needs \"verify\"");
                }
                if (v.Undo?.Argv is { } ua && ua.Any(t => PlaceholderRegex().IsMatch(t))) AddV("AT14", "undo argv must be literal (no placeholders)");
                if (v.Verify?.Argv is { } va && va.Any(t => PlaceholderRegex().IsMatch(t))) AddV("AT14", "verify argv must be literal (no placeholders)");
                switch (v.Method)
                {
                    case "cli":
                        if (v.Argv is null || v.Argv.Count == 0) { AddV("AT17", "cli needs argv"); break; }
                        if (string.IsNullOrWhiteSpace(v.Shell)) AddV("AT17", "cli needs shell");
                        if (string.IsNullOrWhiteSpace(v.Source)) AddV("AT23", "a command needs \"source\" (man page / official doc title)");
                        CheckArgv(os, v, args, AddV, usedArgs);
                        var cmd = v.Argv.Concat(v.Undo?.Argv ?? new()).ToList();
                        if (Destructive.IsMatch(string.Join(' ', v.Argv)) && v.Risk != "L3") AddV("AT15", $"destructive command '{string.Join(' ', v.Argv)}' must be L3");
                        if (EvalSink.IsMatch(string.Join(' ', cmd))) AddV("AT21", "argv contains an evaluation sink (Invoke-Expression / eval / sh -c / cmd /c / -EncodedCommand)");
                        break;
                    case "uri":
                        if (string.IsNullOrWhiteSpace(v.Uri)) AddV("AT17", "uri method needs uri");
                        else if (PlaceholderRegex().IsMatch(v.Uri)) AddV("AT14", "uri must be literal");
                        break;
                    case "api":
                        if (string.IsNullOrWhiteSpace(v.Api)) AddV("AT17", "api method needs api (e.g. vaani:volume_set)");
                        break;
                    case "shortcut":
                        if (string.IsNullOrWhiteSpace(v.Shortcut)) AddV("AT17", "shortcut method needs shortcut (the action name)");
                        break;
                    case "gui_steps":
                        if (v.Steps is null || v.Steps.Count == 0) AddV("AT17", "gui_steps needs steps");
                        break;
                }
            }
            if (anyL3 && !ConfirmOk(a.Confirm)) Add("AT13", "an L3 variant needs \"confirm\" with en, hi (Devanagari) and hinglish (Roman) text");
            foreach (var arg in args.Values.Where(x => x.Required && !usedArgs.Contains(x.Name!)))
                if (a.Variants.Values.Any(v => v.Argv is { Count: > 0 })) Add("AT14", $"required arg '{arg.Name}' is never used by a command");
            if (learnedMode || a.Learned is not null) CheckLearned(a.Learned, Add);
        }

        foreach (var rp in load.Playbooks) CheckPlaybook(rp, byId, extraIds, phrases, issues);
        return issues;
    }

    private static void CheckIntents(IntentsDto? i, Action<string, string> add)
    {
        if (i is null) { add("AT09", "intents are missing (en, hi, hinglish)"); return; }
        if (i.En is not { Count: > 0 } || i.En.Any(string.IsNullOrWhiteSpace)) add("AT09", "English intents are missing");
        else if (i.En.Any(TextNormalizer.HasDevanagari)) add("AT09", "English intents must be in Roman script");
        if (i.Hi is not { Count: > 0 } || i.Hi.Any(string.IsNullOrWhiteSpace)) add("AT09", "Hindi intents are missing");
        else if (!i.Hi.All(TextNormalizer.HasDevanagari)) add("AT09", "every Hindi intent must be written in Devanagari");
        if (i.Hinglish is not { Count: > 0 } || i.Hinglish.Any(string.IsNullOrWhiteSpace)) add("AT09", "Hinglish intents are missing");
        else if (i.Hinglish.Any(TextNormalizer.HasDevanagari)) add("AT09", "Hinglish intents must be in Roman script");
    }

    /// <summary>Normalised intent phrases of an entry (the alias keys checked for collisions).</summary>
    public static IEnumerable<string> IntentPhrases(IntentsDto? i) =>
        i is null ? Enumerable.Empty<string>()
            : (i.En ?? new()).Concat(i.Hi ?? new()).Concat(i.Hinglish ?? new()).Select(p => string.Join(' ', TextNormalizer.Tokens(p))).Where(p => p.Length > 0).Distinct();

    private static bool ConfirmOk(ConfirmDto? c) => c is not null && !string.IsNullOrWhiteSpace(c.En) && TextNormalizer.HasDevanagari(c.Hi)
        && !string.IsNullOrWhiteSpace(c.Hinglish) && !TextNormalizer.HasDevanagari(c.Hinglish) && !TextNormalizer.HasDevanagari(c.En);

    private static Dictionary<string, ArgDto> CheckArgs(List<ArgDto>? args, Action<string, string> add)
    {
        var map = new Dictionary<string, ArgDto>(StringComparer.Ordinal);
        foreach (var a in args ?? new())
        {
            if (a.Name is null || !ArgNameRegex().IsMatch(a.Name)) { add("AT18", $"arg name '{a.Name}' must be lower snake_case"); continue; }
            if (!map.TryAdd(a.Name, a)) add("AT18", $"arg '{a.Name}' is declared twice");
            if (a.Type is null || !AtlasVocabulary.ArgTypes.Contains(a.Type)) { add("AT18", $"arg '{a.Name}' has unknown type '{a.Type}' (path|string|int|enum|bool)"); continue; }
            if (string.IsNullOrWhiteSpace(a.Hint)) add("AT18", $"arg '{a.Name}' needs a hint");
            if (a.Type == "enum" && (a.Values is not { Count: > 0 } || a.Values.Any(v => !SafeEnumValueRegex().IsMatch(v))))
                add("AT18", $"enum arg '{a.Name}' needs values made of letters, digits and . _ : + -");
            if (a.Type == "int" && (a.Min is null || a.Max is null || a.Min > a.Max)) add("AT18", $"int arg '{a.Name}' needs min <= max");
            if (a.Pattern is not null)
            {
                try { _ = new Regex(a.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100)); }
                catch (ArgumentException) { add("AT18", $"arg '{a.Name}' pattern is not a valid regex"); }
                if (!a.Pattern.StartsWith('^') || !a.Pattern.EndsWith('$')) add("AT18", $"arg '{a.Name}' pattern must be anchored with ^ and $");
            }
            if (a.Type == "string" && a.Pattern is null) add("AT18", $"string arg '{a.Name}' needs a pattern (anchored regex) so free text cannot reach a command");
        }
        return map;
    }

    private static void CheckArgv(string os, VariantDto v, Dictionary<string, ArgDto> args, Action<string, string> add, HashSet<string> used)
    {
        foreach (var el in v.Argv!)
        {
            if (el is null || el.Length == 0) { add("AT14", "argv has an empty element"); continue; }
            if (el.Any(c => c is '\n' or '\r' or '\0')) add("AT14", "argv elements must be one line");
            foreach (Match m in PlaceholderRegex().Matches(el))
            {
                var name = m.Groups[1].Value;
                if (!args.TryGetValue(name, out var arg)) { add("AT14", $"placeholder {{{{{name}}}}} is not a declared arg"); continue; }
                used.Add(name);
                var whole = WholePlaceholderRegex().IsMatch(el);
                if (!whole && arg.Type is "path" or "string")
                    add("AT14", $"'{el}': a {arg.Type} placeholder must be a whole argv element (no concatenation into a shell string)");
                if (v.Shell == "cmd" && arg.Type is "path" or "string") add("AT20", $"cmd.exe variant with free-text placeholder {{{{{name}}}}}: use powershell or a direct exe");
            }
            var stripped = PlaceholderRegex().Replace(el, "");
            if (stripped.Contains("{{") || stripped.Contains("}}")) add("AT14", $"'{el}' has a malformed placeholder");
        }
    }

    private static void CheckLearned(LearnedMetaDto? m, Action<string, string> add)
    {
        if (m is null) { add("AT25", "a learned entry needs \"learned\" metadata"); return; }
        if (m.Origin is null || !AtlasVocabulary.Origins.Contains(m.Origin)) add("AT25", $"unknown origin '{m.Origin}'");
        if (m.Status is null || !AtlasVocabulary.Statuses.Contains(m.Status)) add("AT25", $"unknown status '{m.Status}'");
        if (string.IsNullOrWhiteSpace(m.Evidence)) add("AT25", "learned entry needs evidence (how it was found)");
        if (string.IsNullOrWhiteSpace(m.DiscoveredAt)) add("AT25", "learned entry needs discovered_at");
        if (m.Os is null || !AtlasVocabulary.OsKeys.Contains(m.Os)) add("AT25", $"learned entry needs the os it was learned on, not '{m.Os}'");
    }

    private static void CheckPlaybook(RawPlaybook rp, Dictionary<string, RawAction> byId, IReadOnlySet<string>? extraIds, Dictionary<string, string> phrases, List<AtlasIssue> issues)
    {
        var p = rp.Dto;
        void Add(string code, string msg) => issues.Add(new AtlasIssue(code, rp.File, p.Id, msg));
        if (string.IsNullOrWhiteSpace(p.Id) || !p.Id.StartsWith("pb.", StringComparison.Ordinal) || !IdRegex().IsMatch(p.Id)) { Add("AT22", "playbook id must look like pb.no_internet"); return; }
        if (byId.ContainsKey(p.Id)) Add("AT07", "playbook id equals an action id");
        if (string.IsNullOrWhiteSpace(p.Title) || string.IsNullOrWhiteSpace(p.Summary)) Add("AT02", "playbook needs title and summary");
        CheckIntents(p.Intents, Add);
        foreach (var ph in IntentPhrases(p.Intents))
        {
            if (phrases.TryGetValue(ph, out var owner) && owner != p.Id) Add("AT08", $"intent '{ph}' is also an intent of {owner}");
            else phrases[ph] = p.Id;
        }
        if (p.Diagnose is not { Count: > 0 }) Add("AT22", "playbook needs diagnose steps");
        if (p.Fixes is not { Count: > 0 }) Add("AT22", "playbook needs fix steps");
        if (p.Verify is not { Count: > 0 }) Add("AT22", "playbook needs verify steps");
        foreach (var s in p.Diagnose ?? new())
        {
            if (!Known(s.ActionId, byId, extraIds, out var ra)) { Add("AT22", $"diagnose step '{s.ActionId}' is not an atlas action"); continue; }
            if (ra is null) continue;
            foreach (var (os, v) in ra.Resolved)
                if (v.Method != "not_available" && v.Risk != "L1") Add("AT22", $"diagnose step {s.ActionId} is {v.Risk} on {os}: diagnose steps must be read only (L1)");
            CheckStepArgs(s, ra, Add, requireAll: true);
        }
        foreach (var s in (p.Fixes ?? new()).Concat(p.Verify ?? new()))
        {
            if (!Known(s.ActionId, byId, extraIds, out var ra)) { Add("AT22", $"step '{s.ActionId}' is not an atlas action"); continue; }
            // a fix may leave required args to be filled from the diagnosis (e.g. the pid of the busiest process); a verify step may not
            if (ra is not null) CheckStepArgs(s, ra, Add, requireAll: p.Verify?.Contains(s) == true);
        }
        foreach (var s in p.Fixes ?? new())
        {
            if (s.Risk is null || !AtlasVocabulary.Risks.Contains(s.Risk)) { Add("AT22", $"fix {s.ActionId} needs a risk tier"); continue; }
            if (!ConfirmOk(s.Confirm)) Add("AT22", $"fix {s.ActionId} needs confirm text in en, hi and hinglish");
            if (s.ActionId is not null && byId.TryGetValue(s.ActionId, out var ra))
            {
                var max = ra.Resolved.Values.Where(v => v.Method != "not_available" && v.Risk is not null).Select(v => v.Risk!).DefaultIfEmpty("L1").Max(StringComparer.Ordinal)!;
                if (string.CompareOrdinal(s.Risk, max) < 0) Add("AT22", $"fix {s.ActionId} says {s.Risk} but the action is {max}");
            }
        }
    }

    private static bool Known(string? id, Dictionary<string, RawAction> byId, IReadOnlySet<string>? extra, out RawAction? ra)
    {
        ra = null;
        if (id is null) return false;
        if (byId.TryGetValue(id, out var r)) { ra = r; return true; }
        return extra?.Contains(id) == true;
    }

    private static void CheckStepArgs(PlaybookStepDto s, RawAction ra, Action<string, string> add, bool requireAll)
    {
        var declared = (ra.Dto.Args ?? new()).Where(a => a.Name is not null).ToDictionary(a => a.Name!, StringComparer.Ordinal);
        foreach (var k in (s.Args ?? new()).Keys.Where(k => !declared.ContainsKey(k))) add("AT22", $"step {s.ActionId}: unknown arg '{k}'");
        foreach (var r in declared.Values.Where(a => requireAll && a.Required && !(s.Args?.ContainsKey(a.Name!) ?? false))) add("AT22", $"step {s.ActionId}: required arg '{r.Name}' missing");
    }
}
