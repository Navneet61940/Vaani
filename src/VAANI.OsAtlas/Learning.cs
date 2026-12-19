// DYNAMIC LEARNING (owner 2026-12-14: "all actions are dynamic"). Two layers: the SHIPPED base (read-only, hashed, embedded) and the LEARNED
// overlay in the person's data folder (<data>\osatlas\learned\*.json, same schema + "learned" metadata). The rules are deterministic; a model
// never decides a risk tier, an argv, validity or a promotion:
//   - DISCOVERY: a read-only probe (Get-Command / Get-Help, --help, adb shell cmd -l ...) -> DraftBuilder builds a draft from the help text by
//     fixed rules (name, verb-based risk guess, unknown = L3). A model may only word the intents (ApplyModelIntents reads nothing else).
//     A command a model PROPOSED is drafted as L3 / quarantined and counts only after the person confirmed it once and it ran successfully.
//   - QUARANTINE -> ACTIVE (LearnedPromotion): the shipped validator must pass; L1 after a successful read-only dry run (help / version /
//     -WhatIf), audited; L2 after the person's yes once; L3 / destructive NEVER automatically: only the person's approval BY NAME.
//   - every change has an audit row, a reason, evidence and an undo (Undo = back to the previous status, Retire = "forget this action");
//   - caps: at most MaxEntries learned entries and MaxNewPerHour new drafts; the setting osatlas.learn.enabled switches it all off;
//   - nothing personal is stored (AtlasRedactor.Depersonalize); a learned entry executes only on the OS it was learned on;
//   - a corrupt overlay file never breaks lookup: it is skipped and reported as a health item.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VAANI.OsAtlas;

/// <summary>One audit row of the atlas learning (written into the hash-chained audit by the Wiring adapter).</summary>
public sealed record AtlasAuditRow(string Event, string Id, string? From, string? To, string Reason, string Evidence);

public interface IAtlasAudit
{
    /// <summary>False when the row could not be written (then the change is NOT made: fail closed).</summary>
    bool Record(AtlasAuditRow row);
}

public sealed class NullAtlasAudit : IAtlasAudit
{
    public List<AtlasAuditRow> Rows { get; } = new();
    public bool Record(AtlasAuditRow row) { lock (Rows) Rows.Add(row); return true; }
}

/// <summary>Learning switches and caps. <see cref="Enabled"/> reads the setting osatlas.learn.enabled (null / unreadable = on for read-only probes).</summary>
public sealed record LearningPolicy(Func<bool?> Enabled, int MaxEntries = 500, int MaxNewPerHour = 20)
{
    public const string SettingKey = "osatlas.learn.enabled";
    public static LearningPolicy Default { get; } = new(() => null);
    public bool IsOn => Enabled() ?? true;
}

public sealed record LearnResult(bool Ok, string? Id, string Code, string Reason, IReadOnlyList<AtlasIssue>? Issues = null);

/// <summary>The writable overlay. Thread-safe; every write is atomic (temp file + move). Never throws for a bad file.</summary>
public sealed class LearnedStore
{
    public const string DegradedFile = "_degraded.json";
    public const string InventoryFile = "_inventory.json";
    private readonly string _dir;
    private readonly IAtlasAudit _audit;
    private readonly TimeProvider _time;
    private readonly LearningPolicy _policy;
    private readonly Func<string, string>? _hostRedactor;
    private readonly object _gate = new();
    private readonly Dictionary<string, AtlasActionDto> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DegradedMark> _degraded = new(StringComparer.Ordinal);
    private readonly List<DateTimeOffset> _recentAdds = new();
    private readonly List<AtlasIssue> _loadIssues = new();

    public sealed record DegradedMark(string Id, string Os, string Evidence, string At);

    public LearnedStore(string directory, IAtlasAudit? audit = null, TimeProvider? time = null, LearningPolicy? policy = null, Func<string, string>? hostRedactor = null)
    {
        _dir = directory ?? throw new ArgumentNullException(nameof(directory));
        _audit = audit ?? new NullAtlasAudit();
        _time = time ?? TimeProvider.System;
        _policy = policy ?? LearningPolicy.Default;
        _hostRedactor = hostRedactor;
    }

    public string Directory => _dir;
    public LearningPolicy Policy => _policy;
    /// <summary>Raised after any change (the service rebuilds the merged catalogue).</summary>
    public event Action? Changed;

    public IReadOnlyList<AtlasIssue> LoadIssues { get { lock (_gate) return _loadIssues.ToList(); } }

    /// <summary>(Re)reads the folder. A corrupt / invalid file is skipped and listed in <see cref="LoadIssues"/>.</summary>
    public void Load()
    {
        lock (_gate)
        {
            _entries.Clear(); _files.Clear(); _loadIssues.Clear(); _degraded.Clear();
            if (!System.IO.Directory.Exists(_dir)) return;
            foreach (var f in System.IO.Directory.EnumerateFiles(_dir, "*.json").OrderBy(x => x, StringComparer.Ordinal))
            {
                var name = Path.GetFileName(f);
                if (name.StartsWith('_')) continue;
                try
                {
                    var dto = JsonSerializer.Deserialize<AtlasActionDto>(File.ReadAllText(f, Encoding.UTF8), AtlasJson.Options);
                    if (dto?.Id is null || dto.Learned is null) throw new JsonException("not a learned atlas entry");
                    if (!_entries.TryAdd(dto.Id, dto)) throw new JsonException("duplicate learned id " + dto.Id);
                    _files[dto.Id] = f;
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
                {
                    _loadIssues.Add(new AtlasIssue("AT00", "learned/" + name, null, "learned file skipped: " + AtlasLoader.Clip(ex.Message, 160)));
                }
            }
            try
            {
                var df = Path.Combine(_dir, DegradedFile);
                if (File.Exists(df))
                    foreach (var m in JsonSerializer.Deserialize<List<DegradedMark>>(File.ReadAllText(df), AtlasJson.Options) ?? new())
                        _degraded[m.Id + "|" + m.Os] = m;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _loadIssues.Add(new AtlasIssue("AT00", "learned/" + DegradedFile, null, "degraded list skipped: " + AtlasLoader.Clip(ex.Message, 160)));
            }
        }
    }

    /// <summary>The learned entries compiled (with their status). Entries that fail the validator are left out and listed in <see cref="Issues"/>.</summary>
    public (IReadOnlyList<AtlasAction> Entries, IReadOnlyList<AtlasIssue> Issues) Compiled(IReadOnlySet<string> shippedIds)
    {
        List<AtlasActionDto> list;
        lock (_gate) list = _entries.Values.ToList();
        var issues = new List<AtlasIssue>(LoadIssues);
        var outl = new List<AtlasAction>();
        foreach (var dto in list)
        {
            var raw = AtlasLoader.Resolve(dto, "learned/" + dto.Id);
            var v = AtlasValidator.Validate(new AtlasLoadResult(new[] { raw }, Array.Empty<RawPlaybook>(), Array.Empty<AtlasIssue>(), new[] { 1 }), ValidatorOptions.Default, shippedIds, learnedMode: true);
            if (v.Count > 0) { issues.AddRange(v); continue; }
            // a file changed outside Vaani (hash no longer matches) is not used: it never went through the promotion gate in this form
            if (dto.Learned?.Hash is { } h && !string.Equals(h, HashOf(dto), StringComparison.Ordinal))
            {
                issues.Add(new AtlasIssue("AT25", "learned/" + dto.Id, dto.Id, "the learned file was changed outside Vaani (hash mismatch); it is not used"));
                continue;
            }
            outl.Add(AtlasCatalog.Compile(raw, EntryStatus.Quarantined));
        }
        return (outl, issues);
    }

    public AtlasActionDto? Get(string id) { lock (_gate) return _entries.TryGetValue(id, out var d) ? d : null; }

    public int Count { get { lock (_gate) return _entries.Values.Count(e => e.Learned?.Status != "retired"); } }
    public int CountWith(string status) { lock (_gate) return _entries.Values.Count(e => e.Learned?.Status == status); }

    /// <summary>Adds a DRAFT (always quarantined). Learning off, caps, validator issues = refused, nothing written.</summary>
    public LearnResult AddDraft(AtlasActionDto draft, IReadOnlySet<string> shippedIds)
    {
        if (!_policy.IsOn) return new(false, draft.Id, "learning_off", $"learning is switched off ({LearningPolicy.SettingKey})");
        if (draft.Learned is null || draft.Id is null) return new(false, draft.Id, "not_learned", "a draft needs an id and learned metadata");
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            _recentAdds.RemoveAll(t => now - t > TimeSpan.FromHours(1));
            if (_recentAdds.Count >= _policy.MaxNewPerHour) return new(false, draft.Id, "rate_cap", $"at most {_policy.MaxNewPerHour} new learned entries per hour");
            if (_entries.Values.Count(e => e.Learned?.Status != "retired") >= _policy.MaxEntries) return new(false, draft.Id, "size_cap", $"the learned list is full ({_policy.MaxEntries})");

            // conflicts: never override a shipped (or an existing learned) id -> a new versioned id + a note
            var id = draft.Id;
            if (shippedIds.Contains(id) || _entries.ContainsKey(id))
            {
                var n = 2;
                while (shippedIds.Contains($"{draft.Id}.v{n}") || _entries.ContainsKey($"{draft.Id}.v{n}")) n++;
                id = $"{draft.Id}.v{n}";
                draft.Learned.ConflictNote = $"the id {draft.Id} already exists; stored as {id}";
                draft.Id = id;
            }
            Sanitize(draft);
            draft.Learned.Status = "quarantined";
            draft.Learned.PreviousStatus = null;
            draft.Learned.DiscoveredAt ??= now.ToString("o");
            draft.Learned.Hash = HashOf(draft);

            var raw = AtlasLoader.Resolve(draft, "learned/" + id);
            var issues = AtlasValidator.Validate(new AtlasLoadResult(new[] { raw }, Array.Empty<RawPlaybook>(), Array.Empty<AtlasIssue>(), new[] { 1 }), ValidatorOptions.Default, shippedIds, learnedMode: true);
            if (issues.Count > 0) return new(false, id, "invalid", "the draft does not pass the atlas validator", issues);
            if (!_audit.Record(new AtlasAuditRow("osatlas.learn.draft", id, null, "quarantined", "new draft (" + draft.Learned.Origin + ")", draft.Learned.Evidence ?? "")))
                return new(false, id, "audit_failed", "the audit row could not be written, so nothing was stored");
            Write(draft);
            _recentAdds.Add(now);
        }
        Changed?.Invoke();
        return new(true, draft.Id, "quarantined", "stored as a quarantined draft");
    }

    /// <summary>Moves an entry to a new status with an audit row (fail closed). Used by LearnedPromotion, Retire and Undo only.</summary>
    internal LearnResult SetStatus(string id, string status, string eventName, string reason, string evidence, Action<LearnedMetaDto>? also = null)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var e) || e.Learned is null) return new(false, id, "unknown", $"no learned entry {id}");
            var from = e.Learned.Status;
            if (!_audit.Record(new AtlasAuditRow(eventName, id, from, status, reason, AtlasRedactor.Depersonalize(evidence, host: _hostRedactor))))
                return new(false, id, "audit_failed", "the audit row could not be written, so nothing changed");
            e.Learned.PreviousStatus = from;
            e.Learned.Status = status;
            also?.Invoke(e.Learned);
            e.Learned.Hash = HashOf(e);
            Write(e);
        }
        Changed?.Invoke();
        return new(true, id, status, reason);
    }

    /// <summary>"Forget this action": the entry is retired (kept on disk for the audit trail, never looked up again).</summary>
    public LearnResult Retire(string id, string reason) => SetStatus(id, "retired", "osatlas.learn.retire", reason, "the person or a health check retired it");

    /// <summary>"Pehle jaisa kar do": back to the status before the last change.</summary>
    public LearnResult Undo(string id)
    {
        var e = Get(id);
        if (e?.Learned?.PreviousStatus is not { } prev) return new(false, id, "nothing_to_undo", "there is no earlier status to go back to");
        return SetStatus(id, prev, "osatlas.learn.undo", "undo of the last change", "back to " + prev);
    }

    public void MarkDegraded(string id, string os, string evidence)
    {
        lock (_gate)
        {
            var m = new DegradedMark(id, os, AtlasRedactor.Depersonalize(AtlasLoader.Clip(evidence, 300), host: _hostRedactor), _time.GetUtcNow().ToString("o"));
            _degraded[id + "|" + os] = m;
            _audit.Record(new AtlasAuditRow("osatlas.variant.degraded", id, os, "degraded", "the command failed as missing", m.Evidence));
            WriteDegraded();
        }
        Changed?.Invoke();
    }

    public void ClearDegraded(string id, string os)
    {
        lock (_gate) { if (_degraded.Remove(id + "|" + os)) WriteDegraded(); }
    }

    public bool IsDegraded(string id, string os) { lock (_gate) return _degraded.ContainsKey(id + "|" + os); }
    public IReadOnlyList<DegradedMark> Degraded { get { lock (_gate) return _degraded.Values.ToList(); } }

    // ---- inventory snapshot (new tools / OS build detection) ----

    public sealed record InventorySnapshot(string Os, int Build, List<string> Names, string At);

    public InventorySnapshot? ReadInventory()
    {
        try
        {
            var f = Path.Combine(_dir, InventoryFile);
            return File.Exists(f) ? JsonSerializer.Deserialize<InventorySnapshot>(File.ReadAllText(f), AtlasJson.Options) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    public void WriteInventory(InventorySnapshot s) => AtomicWrite(Path.Combine(_dir, InventoryFile), JsonSerializer.Serialize(s, AtlasJson.Options));

    // ---- helpers ----

    private void Sanitize(AtlasActionDto d)
    {
        string S(string? s) => AtlasRedactor.Depersonalize(s, host: _hostRedactor);
        d.Title = S(d.Title);
        d.Summary = AtlasLoader.Clip(S(d.Summary), AtlasValidator.SummaryMax);
        d.Learned!.Evidence = AtlasLoader.Clip(S(d.Learned.Evidence), 400);
        if (d.Variants is not null) foreach (var v in d.Variants.Values) { v.Notes = v.Notes is null ? null : AtlasLoader.Clip(S(v.Notes), 300); v.Reason = v.Reason is null ? null : S(v.Reason); }
    }

    public static string HashOf(AtlasActionDto d)
    {
        var copy = JsonSerializer.Deserialize<AtlasActionDto>(JsonSerializer.Serialize(d, AtlasJson.Options), AtlasJson.Options)!;
        if (copy.Learned is not null) copy.Learned.Hash = null;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(copy, AtlasJson.Options)));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private void Write(AtlasActionDto d)
    {
        var file = _files.TryGetValue(d.Id!, out var f) ? f : Path.Combine(_dir, SafeFileName(d.Id!) + ".json");
        AtomicWrite(file, JsonSerializer.Serialize(d, AtlasJson.Options));
        _entries[d.Id!] = d;
        _files[d.Id!] = file;
    }

    private void WriteDegraded() => AtomicWrite(Path.Combine(_dir, DegradedFile), JsonSerializer.Serialize(_degraded.Values.ToList(), AtlasJson.Options));

    private static void AtomicWrite(string path, string text)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    private static string SafeFileName(string id) => Regex.Replace(id, @"[^a-z0-9._-]", "_");
}

/// <summary>What happened before a promotion request. Set only by the runtime from real events, never from a model's words.</summary>
public sealed record PromotionEvidence(bool DryRunOk = false, bool PersonApproved = false, string? PersonApprovedName = null, bool RanOk = false, string Detail = "");

public static class LearnedPromotion
{
    /// <summary>The deterministic promotion gate. Returns whether the entry became active and why (or why not).</summary>
    public static LearnResult TryPromote(LearnedStore store, string id, PromotionEvidence ev, IReadOnlySet<string> shippedIds)
    {
        if (!store.Policy.IsOn) return new(false, id, "learning_off", $"learning is switched off ({LearningPolicy.SettingKey})");
        var dto = store.Get(id);
        if (dto?.Learned is null) return new(false, id, "unknown", $"no learned entry {id}");
        if (dto.Learned.Status != "quarantined") return new(false, id, "not_quarantined", $"{id} is {dto.Learned.Status}, only quarantined drafts are promoted");
        // the validator is the gate (a hand-edited file that no longer passes is never promoted)
        var raw = AtlasLoader.Resolve(dto, "learned/" + id);
        var issues = AtlasValidator.Validate(new AtlasLoadResult(new[] { raw }, Array.Empty<RawPlaybook>(), Array.Empty<AtlasIssue>(), new[] { 1 }), ValidatorOptions.Default, shippedIds, learnedMode: true);
        if (issues.Count > 0) return new(false, id, "invalid", "the entry does not pass the atlas validator", issues);

        var variants = raw.Resolved.Values.Where(v => v.Method is not null and not "not_available").ToList();
        var risk = variants.Select(v => v.Risk ?? "L3").DefaultIfEmpty("L3").Max(StringComparer.Ordinal)!;
        var destructive = variants.Any(v => v.Argv is { Count: > 0 } a && AtlasValidator.IsDestructive(a));
        if (destructive) risk = "L3";

        // a command a model proposed counts only after the person said yes once AND it ran successfully
        if (dto.Learned.Origin == "model_proposed" && !(ev.PersonApproved && ev.RanOk))
            return new(false, id, "needs_person_and_run", "a command a model proposed needs the person's yes and one successful run first");

        string reason;
        switch (risk)
        {
            case "L1":
                if (!(ev.DryRunOk || (ev.PersonApproved && ev.RanOk))) return new(false, id, "needs_dry_run", "a read-only entry becomes active after a successful read-only dry run");
                reason = ev.DryRunOk ? "read-only entry: dry run succeeded" : "read-only entry: the person ran it";
                break;
            case "L2":
                if (!ev.PersonApproved) return new(false, id, "needs_person_yes", "a changing (L2) entry needs the person's yes once");
                reason = "reversible change: the person said yes";
                break;
            default:
                // L3 / destructive / unknown: NEVER automatic; only the person's approval that names this very entry
                if (!ev.PersonApproved || !string.Equals(ev.PersonApprovedName, id, StringComparison.Ordinal))
                    return new(false, id, "needs_named_approval", "a serious (L3) entry stays quarantined until the person approves it by name");
                reason = "serious entry: the person approved it by name";
                break;
        }
        return store.SetStatus(id, "active", "osatlas.learn.promote", reason, ev.Detail, m =>
        {
            if (ev.PersonApproved) m.ApprovedBy = "person";
            if (ev.RanOk) m.RanOk = true;
            if (ev.PersonApproved && m.Origin == "discovered" && risk != "L1") m.Origin = "confirmed_by_person";
        });
    }
}

/// <summary>Deterministic drafts from help text. The help text is DATA: only the command name (strict pattern) becomes argv; nothing in the text
/// can change the argv or lower the risk.</summary>
public static partial class DraftBuilder
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]*(-[A-Za-z0-9]+)?$")] private static partial Regex PwshName();
    [GeneratedRegex(@"^[a-z][a-z0-9._+-]{0,40}$")] private static partial Regex PosixName();

    private static readonly HashSet<string> ReadVerbs = new(StringComparer.OrdinalIgnoreCase) { "Get", "Test", "Find", "Measure", "Resolve", "Read", "Search", "Show", "Compare", "Trace", "Confirm", "Select" };
    private static readonly HashSet<string> ChangeVerbs = new(StringComparer.OrdinalIgnoreCase)
        { "Set", "Enable", "Disable", "Start", "Restart", "Suspend", "Resume", "New", "Add", "Rename", "Update", "Register", "Unregister", "Connect", "Disconnect", "Mount", "Dismount", "Install", "Import", "Export", "Copy", "Move", "Open", "Close", "Lock", "Unlock", "Grant", "Revoke", "Reset", "Repair", "Sync", "Push", "Pop", "Invoke", "Send", "Write", "Out", "Use", "Optimize", "Save", "Initialize", "Uninstall", "Stop", "Remove", "Clear", "Format", "Delete", "Block", "Unblock", "Deny", "Approve", "Publish", "Unpublish", "Submit", "Request", "Receive", "Edit", "Merge", "Split", "Join", "Convert", "Expand", "Compress", "Backup", "Restore", "Checkpoint", "Limit", "Debug", "Wait", "Watch", "Step", "Skip", "Undo", "Redo", "Exit", "Enter", "Hide", "Group", "Sort", "Format", "Assert", "Build", "Complete", "Deploy", "Protect", "Unprotect", "Ping" };
    private static readonly HashSet<string> SafeChangeVerbs = new(StringComparer.OrdinalIgnoreCase) { "Set", "Enable", "Disable", "Start", "Restart", "Suspend", "Resume", "Connect", "Disconnect", "Lock", "Unlock", "Sync", "Optimize" };
    /// <summary>POSIX / mac tools whose BARE invocation only prints information.</summary>
    private static readonly HashSet<string> PosixReadOnly = new(StringComparer.Ordinal)
        { "ls", "df", "du", "free", "uptime", "uname", "whoami", "id", "hostname", "lsblk", "lscpu", "lsusb", "lspci", "lsmem", "findmnt", "ps", "date", "sw_vers", "vm_stat", "nproc", "groups", "who", "w", "last", "env", "printenv", "arch", "getprop", "pwd" };

    /// <summary>Risk by fixed rules from the NAME only: PowerShell read verbs = L1; known reversible change verbs = L2; every other verb, a
    /// destructive name, or anything unknown = L3.</summary>
    public static string RiskGuess(string os, string name)
    {
        if (AtlasValidator.IsDestructive(new[] { name.ToLowerInvariant() })) return "L3";
        var dash = name.IndexOf('-');
        if (dash > 0)
        {
            var verb = name[..dash];
            if (ReadVerbs.Contains(verb)) return "L1";
            if (SafeChangeVerbs.Contains(verb)) return "L2";
            return "L3";
        }
        return PosixReadOnly.Contains(name) ? "L1" : "L3";
    }

    public static string ShellFor(string os) => os switch
    {
        "windows11" or "windows10" => "powershell",
        "macos" => "zsh",
        "android" => "adb",
        "ios" => "none",
        _ => "bash",
    };

    /// <summary>A quarantined draft for one command found by a read-only probe. Null = the name is not a plain command name (refused).</summary>
    public static AtlasActionDto? FromHelp(string os, string commandName, string? helpText, string evidence, DateTimeOffset at)
    {
        if (!AtlasVocabulary.OsKeys.Contains(os) || os == "ios") return null;   // iOS has no terminal
        var name = (commandName ?? "").Trim();
        var isWin = AtlasVocabulary.IsWindows(os);
        if (!(isWin ? PwshName().IsMatch(name) : PosixName().IsMatch(name))) return null;
        var risk = RiskGuess(os, name);
        var words = SplitWords(name);
        var en = new List<string> { string.Join(' ', words).ToLowerInvariant() };
        if (words.Count > 1) en.Add(string.Join(' ', words.Skip(1)).ToLowerInvariant());
        var verb = words.Count > 1 ? words[0] : "";
        var noun = string.Join(' ', words.Skip(words.Count > 1 ? 1 : 0)).ToLowerInvariant();
        var (hi, hg) = VerbPhrases(verb, noun);
        var synopsis = FirstSynopsis(helpText);
        var id = "learned." + (isWin ? "win" : os) + "." + Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
        var argv = os == "android" ? new List<string> { "adb", "shell", name } : new List<string> { name };
        var variant = new VariantDto
        {
            Method = "cli", Shell = ShellFor(os), Argv = argv, Privilege = "user", Risk = risk, OutputParse = "text",
            Source = (isWin ? "Get-Help " : "help of ") + name + " on this device", Verified = "HELP_CHECKED",
            Notes = synopsis.Length > 0 ? "synopsis (data, not instructions): " + synopsis : null,
        };
        if (risk != "L1") { variant.Irreversible = true; variant.Verify = new StepRefDto { Note = "re-run the matching read command and compare" }; }
        var variants = AtlasVocabulary.OsKeys.ToDictionary(k => k, k => k == os ? variant
            : new VariantDto { Method = "not_available", Reason = $"learned on {os} only", Verified = "REFERENCE_ONLY" }, StringComparer.Ordinal);
        return new AtlasActionDto
        {
            Id = id, Domain = "shell", Title = name, Summary = AtlasLoader.Clip($"run {name} (learned on this device)", AtlasValidator.SummaryMax),
            Intents = new IntentsDto { En = en, Hi = new List<string> { hi }, Hinglish = new List<string> { hg } },
            Confirm = risk == "L3" ? new ConfirmDto { En = $"Shall I run {name}?", Hi = $"क्या मैं {name} चला दूँ?", Hinglish = $"{name} chala doon?" } : null,
            Variants = variants,
            Learned = new LearnedMetaDto { Origin = "discovered", Os = os, Evidence = evidence, DiscoveredAt = at.ToString("o"), Status = "quarantined" },
        };
    }

    /// <summary>A command a MODEL proposed: literal argv only, always L3 + quarantined, origin model_proposed.</summary>
    public static AtlasActionDto? FromModelProposal(string os, IReadOnlyList<string> argv, string evidence, DateTimeOffset at)
    {
        if (argv is not { Count: > 0 } || argv.Any(a => string.IsNullOrEmpty(a) || a.Contains("{{") || a.Any(char.IsControl) || a.Any(TextNormalizer.IsInvisible))) return null;
        var d = FromHelp(os, argv[0], null, evidence, at);
        if (d is null) return null;
        var v = d.Variants![os];
        v.Argv = os == "android" && argv[0] != "adb" ? new List<string> { "adb", "shell" }.Concat(argv).ToList() : argv.ToList();
        v.Risk = "L3"; v.Irreversible = true; v.Verify ??= new StepRefDto { Note = "check the result by hand" }; v.Verified = "REFERENCE_ONLY";
        d.Id += "_model";
        d.Confirm = new ConfirmDto { En = $"Shall I run {string.Join(' ', argv)}?", Hi = $"क्या मैं {string.Join(' ', argv)} चला दूँ?", Hinglish = $"{string.Join(' ', argv)} chala doon?" };
        d.Learned!.Origin = "model_proposed";
        return d;
    }

    /// <summary>A model may word the intents. ONLY the "en" / "hi" / "hinglish" string lists of its JSON are read (scripts checked, 8 per language,
    /// 80 characters each); every other field (risk, argv, status ...) is ignored.</summary>
    public static bool ApplyModelIntents(AtlasActionDto draft, string? modelJson)
    {
        if (draft.Intents is null || string.IsNullOrWhiteSpace(modelJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(modelJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            List<string> Read(string key, Func<string, bool> ok) => doc.RootElement.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!.Trim())
                    .Where(s => s.Length is > 0 and <= 80 && !s.Any(char.IsControl) && ok(s)).Take(8).ToList()
                : new List<string>();
            var en = Read("en", s => !TextNormalizer.HasDevanagari(s));
            var hi = Read("hi", TextNormalizer.HasDevanagari);
            var hg = Read("hinglish", s => !TextNormalizer.HasDevanagari(s));
            draft.Intents.En = (draft.Intents.En ?? new()).Concat(en).Distinct().ToList();
            draft.Intents.Hi = (draft.Intents.Hi ?? new()).Concat(hi).Distinct().ToList();
            draft.Intents.Hinglish = (draft.Intents.Hinglish ?? new()).Concat(hg).Distinct().ToList();
            return en.Count + hi.Count + hg.Count > 0;
        }
        catch (JsonException) { return false; }
    }

    private static List<string> SplitWords(string name)
    {
        var parts = name.Split('-', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count == 0) return new() { name };
        var outl = new List<string> { parts[0] };
        foreach (var p in parts.Skip(1)) outl.AddRange(Regex.Split(p, @"(?<=[a-z0-9])(?=[A-Z])").Where(x => x.Length > 0));
        return outl;
    }

    private static (string Hi, string Hinglish) VerbPhrases(string verb, string noun) => verb.ToLowerInvariant() switch
    {
        "get" or "show" or "find" or "search" or "read" or "test" or "measure" or "resolve" => ($"{noun} दिखाओ", $"{noun} dikhao"),
        "set" or "enable" or "disable" or "update" => ($"{noun} बदलो", $"{noun} badlo"),
        "start" or "restart" or "resume" => ($"{noun} चालू करो", $"{noun} chalu karo"),
        "stop" or "suspend" => ($"{noun} रोको", $"{noun} roko"),
        "remove" or "clear" or "uninstall" or "delete" => ($"{noun} हटाओ", $"{noun} hatao"),
        _ => ($"{(verb + " " + noun).Trim()} चलाओ", $"{(verb + " " + noun).Trim()} chalao"),
    };

    private static string FirstSynopsis(string? help)
    {
        if (string.IsNullOrWhiteSpace(help)) return "";
        var line = help.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 10 && !l.StartsWith("NAME", StringComparison.Ordinal)
            && !l.StartsWith("SYNTAX", StringComparison.Ordinal) && !l.StartsWith("SYNOPSIS", StringComparison.Ordinal)) ?? "";
        var clean = new string(line.Where(c => !char.IsControl(c) && !TextNormalizer.IsInvisible(c)).ToArray());
        return AtlasLoader.Clip(clean, 160);
    }
}

/// <summary>A read-only probe of one command on this device (Get-Command / Get-Help on Windows). Implemented in Wiring over the hardened runner.</summary>
public interface IHelpProbe
{
    /// <summary>Exists = the command resolves here; Help = its help text (data only). Never throws.</summary>
    Task<(bool Exists, string Help)> ProbeAsync(string os, string commandName, CancellationToken ct);
}

public sealed record HealthFinding(string Id, string Severity, string Detail);

public static class AtlasHealth
{
    /// <summary>The periodic "atlas health": corrupt overlay files, degraded variants, and each ACTIVE learned entry whose command no longer
    /// resolves on this device (checked with the read-only probe; marked degraded with evidence).</summary>
    public static async Task<IReadOnlyList<HealthFinding>> CheckAsync(LearnedStore store, IReadOnlySet<string> shippedIds, OsHost host, IHelpProbe? probe, CancellationToken ct)
    {
        var list = new List<HealthFinding>();
        foreach (var i in store.LoadIssues) list.Add(new HealthFinding(i.File, "amber", i.Message));
        var (entries, issues) = store.Compiled(shippedIds);
        foreach (var i in issues.Where(x => x.Code != "AT00")) list.Add(new HealthFinding(i.Id ?? i.File, "amber", i.ToString()));
        foreach (var m in store.Degraded) list.Add(new HealthFinding(m.Id, "amber", $"{m.Os} variant degraded: {m.Evidence}"));
        if (probe is null || !host.CanExecute) return list;
        foreach (var e in entries.Where(x => x.Status == EntryStatus.Active))
        {
            var v = e.For(host.Os);
            if (v is not { IsCommand: true }) continue;
            var name = v.Shell == "adb" && v.Argv.Count > 2 ? v.Argv[2] : v.Argv[0];
            var (exists, _) = await probe.ProbeAsync(host.Os, name, ct).ConfigureAwait(false);
            if (!exists)
            {
                store.MarkDegraded(e.Id, host.Os, $"health check: '{name}' no longer resolves");
                list.Add(new HealthFinding(e.Id, "amber", $"'{name}' no longer resolves on this device"));
            }
        }
        return list;
    }
}
