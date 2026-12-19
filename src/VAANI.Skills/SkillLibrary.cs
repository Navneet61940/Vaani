// The skill library (owner 2026-12-14): import skills / plugins from several zips (or a folder of zips) or copy the packs skill pack already
// has; keep them in &lt;profile&gt;\skills\packs\&lt;id&gt;\ with a registry (library.json); enable / disable per pack and per skill, trust, remove;
// retrieve the skills a request needs (SkillIndex, no model call) and load one as lower-authority guidance.
// Rules: every write stays inside the profile's skills folder (staging, then an atomic move: a failed zip leaves nothing); a pack's scripts, hooks
// and MCP servers are DATA (counted, listed, never started); a corrupt pack disables itself with a plain problem line, never crashes; a disabled
// pack is never enabled by Vaani on her own; no network; no secrets stored.
using VAANI.Core.Models;
using VAANI.Core.Skills;

namespace VAANI.Skills;

/// <summary>An audit row for the host's hash-chained audit log: action = skills.import / skills.enable / skills.disable / skills.trust /
/// skills.remove / skills.use / skills.corrupt; outcome = done / failed / skipped / refused.</summary>
public sealed record SkillAuditEvent(string Action, string Subject, string Outcome, string Detail);

public sealed class SkillLibraryOptions
{
    /// <summary>The library folder: &lt;profile&gt;\skills.</summary>
    public required string Root { get; init; }
    /// <summary>Total size cap of all packs (default 2 GB).</summary>
    public long CapBytes { get; init; } = 2L * 1024 * 1024 * 1024;
    public ExtractLimits Limits { get; init; } = ExtractLimits.Default;
    /// <summary>The person's language for import messages (read at each message).</summary>
    public Func<LanguageCode> Language { get; init; } = static () => LanguageCode.Hinglish;
    public Action<SkillAuditEvent>? Audit { get; init; }
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public Func<string, string?> Env { get; init; } = Environment.GetEnvironmentVariable;
    public string? AppBaseDirectory { get; init; } = AppContext.BaseDirectory;
    /// <summary>Replaces the built-in the prototype search places (tests). The env variable VAANI_SKILLPACK_SKILLS is still read first.</summary>
    public IReadOnlyList<string>? SkillPackCandidates { get; init; }
}

public sealed class SkillLibrary : ISkillLibraryPort, ISkillSelectorPort, ISkillLibraryDetails
{
    /// <summary>The planner's shortlist line is at most this long (header included).</summary>
    public const int ShortlistMaxChars = 500;
    public const int ShortlistMaxSkills = 3;

    private readonly SkillLibraryOptions _o;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _importGate = new(1, 1);
    private LibraryFile _file = new();
    private volatile SkillIndex _index = new(Array.Empty<IndexDoc>());
    private readonly List<string> _problems = new();

    public SkillLibrary(SkillLibraryOptions options)
    {
        _o = options ?? throw new ArgumentNullException(nameof(options));
        Root = Path.GetFullPath(_o.Root);
        try
        {
            Directory.CreateDirectory(PacksDir);
            CleanStaging();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _problems.Add("the skills folder could not be prepared (" + e.GetType().Name + ")"); }
        Load();
    }

    public string Root { get; }
    public string PacksDir => Path.Combine(Root, "packs");
    public string StagingDir => Path.Combine(Root, "staging");
    public string RegistryFile => Path.Combine(Root, "library.json");

    public event EventHandler? Changed;

    // ------------------------------------------------------------------ registry

    private void Load()
    {
        LibraryFile? file = null;
        try { file = LibraryFile.Read(RegistryFile); }
        catch (Exception e)
        {
            lock (_sync) _problems.Add("the skill list was damaged and was rebuilt from the pack folders (packs are off until you turn them on)");
            try { File.Move(RegistryFile, RegistryFile + ".corrupt-" + _o.Time.GetUtcNow().ToUnixTimeSeconds(), overwrite: true); } catch (Exception) { }
            Audit("skills.corrupt", "library.json", "rebuilt", e.GetType().Name);
        }
        file ??= Recover();
        foreach (var p in file.Packs) Verify(p);
        lock (_sync) _file = file;
        RebuildIndex();
    }

    /// <summary>Registry missing or damaged: every pack folder is indexed again; recovered packs come back OFF (Vaani never turns a pack on by herself).</summary>
    private LibraryFile Recover()
    {
        var lf = new LibraryFile();
        IEnumerable<string> dirs;
        try { dirs = Directory.Exists(PacksDir) ? Directory.EnumerateDirectories(PacksDir).ToList() : new List<string>(); }
        catch (Exception) { return lf; }
        foreach (var d in dirs)
        {
            try
            {
                var sp = PackScanner.Index(d, Path.GetFileName(d), CancellationToken.None) with { Id = Path.GetFileName(d) };
                if (sp.Items.Count == 0) continue;
                var rec = ToRecord(sp, sp.Id, "recovered from the pack folder");
                rec.Enabled = false;
                lf.Packs.Add(rec);
            }
            catch (Exception) { /* an unreadable folder stays out of the list */ }
        }
        if (lf.Packs.Count > 0) TrySave(lf);
        return lf;
    }

    /// <summary>A pack whose folder or skill files are gone disables itself with a plain problem (never a crash).</summary>
    private bool Verify(PackRecord p)
    {
        var dir = Path.Combine(PacksDir, p.Id);
        string? problem = null;
        if (!Directory.Exists(dir)) problem = "its folder is missing";
        else if (p.Skills.Any(s => !File.Exists(Path.Combine(dir, s.Path.Replace('/', Path.DirectorySeparatorChar))))) problem = "some of its skill files are missing";
        if (problem is null) return true;
        MarkCorrupt(p, problem);
        return false;
    }

    private void MarkCorrupt(PackRecord p, string problem)
    {
        var changed = false;
        lock (_sync)
        {
            if (p.Health != problem || p.Enabled) { p.Health = problem; p.Enabled = false; changed = true; }
            var line = $"pack \"{p.Name}\" turned itself off: {problem}";
            if (!_problems.Contains(line)) _problems.Add(line);
        }
        if (changed) Audit("skills.corrupt", p.Id, "disabled", problem);
    }

    private void TrySave(LibraryFile f)
    {
        try { Directory.CreateDirectory(Root); f.Write(RegistryFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { lock (_sync) { const string line = "the skill list could not be saved"; if (!_problems.Contains(line)) _problems.Add(line); } }
    }

    private void Save() { lock (_sync) TrySave(_file); }   // serialised under the lock: no list changes while it is written

    private void RebuildIndex()
    {
        List<IndexDoc> docs;
        lock (_sync)
        {
            docs = _file.Packs.Where(p => p.Enabled && p.Trust != SkillTrust.Blocked && p.Health is null)
                .SelectMany(p => p.Skills.Where(s => s.Enabled).Select(s => new IndexDoc(s.Id, p.Id, s.Name, s.Kind, s.Description,
                    string.Join(' ', p.Keywords) + " " + string.Join(' ', s.Headings) + " " + p.Id.Replace('-', ' '), s.BodyTerms, Reliability(s))))
                .ToList();
        }
        _index = new SkillIndex(docs);
    }

    private static double Reliability(SkillRecord s)
    {
        if (s.Uses == 0 && s.Helped == 0 && s.Failed == 0) return 1.0;
        var r = (s.Helped + 1.0) / (s.Helped + s.Failed + 2.0);
        return 0.8 + 0.3 * r;
    }

    private void RaiseChanged()
    {
        RebuildIndex();
        var h = Changed;
        if (h is null) return;
        foreach (var d in h.GetInvocationList().Cast<EventHandler>())
        {
            try { d(this, EventArgs.Empty); } catch (Exception) { /* a UI listener never breaks the library */ }
        }
    }

    private void Audit(string action, string subject, string outcome, string detail)
    {
        try { _o.Audit?.Invoke(new SkillAuditEvent(action, subject, outcome, detail)); } catch (Exception) { /* the audit sink reports its own failures */ }
    }

    private LanguageCode Lang()
    {
        try { return VAANI.Core.Language.VaaniLanguage.OrDefault(_o.Language()); } catch (Exception) { return LanguageCode.Hinglish; }
    }

    // ------------------------------------------------------------------ ISkillLibraryPort: read

    public IReadOnlyList<SkillPackInfo> Packs()
    {
        lock (_sync)
            return _file.Packs.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => new SkillPackInfo(p.Id, p.Name, p.Version, p.Description, p.Source,
                p.Count("skill"), p.Count("command"), p.Count("agent"), p.Hooks, p.McpServers.Count, p.Scripts.Count, p.SizeBytes, p.Enabled, p.Trust, p.ImportedAt)
            { LicenceFile = p.LicenceFile, Health = p.Health }).ToList();
    }

    public IReadOnlyList<SkillInfo> Skills(string packId)
    {
        lock (_sync)
        {
            var p = _file.Packs.FirstOrDefault(x => x.Id == packId);
            if (p is null) return Array.Empty<SkillInfo>();
            return p.Skills.Select(s => new SkillInfo(s.Id, p.Id, s.Name, s.Description, s.Enabled, s.Scripts.Count > 0)
            { Kind = s.Kind, Uses = s.Uses, Helped = s.Helped, Failed = s.Failed }).ToList();
        }
    }

    public string? FindSkillPackSkillsFolder()
    {
        try
        {
            var first = _o.Env(SkillPackLocator.EnvVar) is { Length: > 0 } e ? new[] { e } : Array.Empty<string>();
            var list = _o.SkillPackCandidates is null ? SkillPackLocator.Candidates(_o.Env, _o.AppBaseDirectory) : first.Concat(_o.SkillPackCandidates);
            return SkillPackLocator.Find(_o.Env, _o.AppBaseDirectory, list.ToList());
        }
        catch (Exception) { return null; }
    }

    // ------------------------------------------------------------------ import: zips

    public Task<ImportReport> ImportZipsAsync(IReadOnlyList<string> zipPaths, IProgress<ImportProgress>? progress, CancellationToken ct) =>
        Task.Run(() => ImportZipsCore(zipPaths ?? Array.Empty<string>(), progress, ct), CancellationToken.None);

    private async Task<ImportReport> ImportZipsCore(IReadOnlyList<string> inputs, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        // a folder in the list means "every zip in that folder"
        var zips = new List<string>();
        var items = new List<ImportItemResult>();
        foreach (var p in inputs.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            try
            {
                if (Directory.Exists(p)) zips.AddRange(Directory.EnumerateFiles(p, "*.zip", SearchOption.TopDirectoryOnly).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                else zips.Add(p);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { items.Add(new(Name(p), null, false, SkillText.Failed(Lang(), ImportFailure.Io, e.GetType().Name), 0)); }
        }
        await _importGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            for (var i = 0; i < zips.Count; i++)
            {
                var zip = zips[i];
                progress?.Report(new ImportProgress(i, zips.Count, Name(zip)));
                if (ct.IsCancellationRequested) { items.Add(new(Name(zip), null, false, SkillText.Failed(Lang(), ImportFailure.Cancelled, ""), 0)); continue; }
                items.AddRange(ImportOneZip(zip, ct));
            }
            progress?.Report(new ImportProgress(zips.Count, zips.Count, ""));
        }
        finally { _importGate.Release(); }
        if (items.Any(i => i.Ok && i.SkillsAdded > 0)) RaiseChanged();
        return new ImportReport(items);
    }

    private static string Name(string path) { try { return Path.GetFileName(path.TrimEnd('\\', '/')); } catch (Exception) { return path; } }

    private IReadOnlyList<ImportItemResult> ImportOneZip(string zip, CancellationToken ct)
    {
        var label = Name(zip);
        var stage = NewStage();
        try
        {
            var extracted = Path.Combine(stage, "x");
            SafeExtract.ExtractZip(zip, extracted, _o.Limits, ct);
            var roots = PackScanner.FindPackRoots(extracted, label, _o.Limits, 0, ct);
            var scanned = roots.Select(r => PackScanner.Index(r.Dir, r.FallbackName, ct)).ToList();
            return Commit(scanned, "zip: " + label, label, ct);
        }
        catch (OperationCanceledException) { return new[] { Fail(label, ImportFailure.Cancelled, "") }; }
        catch (SkillImportException e) { return new[] { Fail(label, e.Code, e.Message) }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or PathTooLongException) { return new[] { Fail(label, ImportFailure.Io, e.GetType().Name) }; }
        finally { DeleteTree(stage); }
    }

    private ImportItemResult Fail(string source, ImportFailure code, string detail)
    {
        Audit("skills.import", source, "failed", code + (detail.Length > 0 ? ": " + detail : ""));
        return new ImportItemResult(source, null, false, SkillText.Failed(Lang(), code, detail), 0);
    }

    private string NewStage()
    {
        var s = Path.Combine(StagingDir, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(s);
        return s;
    }

    // ------------------------------------------------------------------ import: SkillPack

    public Task<ImportReport> ImportFromSkillPackAsync(string skillpackSkillsFolder, IReadOnlyList<string>? packIds, IProgress<ImportProgress>? progress, CancellationToken ct) =>
        Task.Run(() => ImportSkillPackCore(skillpackSkillsFolder, packIds, progress, ct), CancellationToken.None);

    private async Task<ImportReport> ImportSkillPackCore(string folder, IReadOnlyList<string>? packIds, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        if (!SkillPackLocator.IsSkillPackSkillsFolder(folder))
            return new ImportReport(new[] { new ImportItemResult(Name(folder ?? ""), null, false, SkillText.NotASkillPackFolder(Lang()), 0) });
        var packsDir = Path.Combine(folder, "packs");
        List<string> names;
        try { names = Directory.EnumerateDirectories(packsDir).Select(Path.GetFileName).Where(n => n is not null).Select(n => n!).OrderBy(n => n, StringComparer.Ordinal).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new ImportReport(new[] { new ImportItemResult("skill pack", null, false, SkillText.Failed(Lang(), ImportFailure.Io, e.GetType().Name), 0) }); }
        var items = new List<ImportItemResult>();
        if (packIds is not null)
        {
            var wanted = packIds.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal).ToList();
            foreach (var missing in wanted.Where(w => !names.Contains(w, StringComparer.Ordinal))) items.Add(new(missing, null, false, SkillText.Failed(Lang(), ImportFailure.NotFound, ""), 0));
            names = names.Where(wanted.Contains).ToList();
        }
        var labels = SkillPackLabels(folder);
        await _importGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            for (var i = 0; i < names.Count; i++)
            {
                var pack = names[i];
                progress?.Report(new ImportProgress(i, names.Count, pack));
                if (ct.IsCancellationRequested) { items.Add(new(pack, null, false, SkillText.Failed(Lang(), ImportFailure.Cancelled, ""), 0)); continue; }
                items.AddRange(ImportOneSkillPackPack(Path.Combine(packsDir, pack), pack, labels.TryGetValue(pack, out var l) ? l : pack, ct));
            }
            progress?.Report(new ImportProgress(names.Count, names.Count, ""));
        }
        finally { _importGate.Release(); }
        if (items.Any(i => i.Ok && i.SkillsAdded > 0)) RaiseChanged();
        return new ImportReport(items);
    }

    /// <summary>plugins.json "imported": pack -> the zip label it came from ("SearchFit SEO-1.0.0-v41"); only this file and index.json are read.</summary>
    private static Dictionary<string, string> SkillPackLabels(string folder)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var f = Path.Combine(folder, "plugins.json");
            if (!File.Exists(f) || new FileInfo(f).Length > 4 * 1024 * 1024) return map;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
            if (doc.RootElement.TryGetProperty("imported", out var imp) && imp.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var p in imp.EnumerateObject())
                    if (p.Value.ValueKind == System.Text.Json.JsonValueKind.Object && p.Value.TryGetProperty("label", out var lab) && lab.ValueKind == System.Text.Json.JsonValueKind.String)
                        map[p.Name] = lab.GetString()!;
        }
        catch (Exception) { /* no labels: the folder names are used */ }
        return map;
    }

    private IReadOnlyList<ImportItemResult> ImportOneSkillPackPack(string dir, string pack, string label, CancellationToken ct)
    {
        var source = "skill pack: " + pack;
        // fast skip: the same pack at the same (known) version is already here
        var manifestVersion = PackScanner.Manifest(dir) is { } m && m.TryGetProperty("version", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString()!.Trim() : "";
        var version = manifestVersion.Length > 0 ? manifestVersion : PackScanner.ParsePackName(label).Version;
        PackRecord? have;
        lock (_sync) have = _file.Packs.FirstOrDefault(p => p.Id == pack && p.Source.StartsWith("skill pack", StringComparison.Ordinal));
        if (have is not null && version.Length > 0 && PackScanner.CompareVersions(have.Version, version) == 0)
        {
            Audit("skills.import", source, "skipped", "same version " + version);
            return new[] { new ImportItemResult(pack, have.Id, true, SkillText.AlreadyThere(Lang(), have.Name), 0) };
        }
        var stage = NewStage();
        try
        {
            var copy = Path.Combine(stage, "x");
            SafeExtract.CopyTree(dir, copy, _o.Limits, ct);
            var sp = PackScanner.Index(copy, label, ct);
            sp = sp with { Id = Frontmatter.Slug(pack).Length > 0 ? Frontmatter.Slug(pack) : sp.Id, Version = sp.Version.Length > 0 ? sp.Version : version };
            return Commit(new[] { sp }, source, pack, ct);
        }
        catch (OperationCanceledException) { return new[] { Fail(pack, ImportFailure.Cancelled, "") }; }
        catch (SkillImportException e) { return new[] { Fail(pack, e.Code, e.Message) }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PathTooLongException) { return new[] { Fail(pack, ImportFailure.Io, e.GetType().Name) }; }
        finally { DeleteTree(stage); }
    }

    // ------------------------------------------------------------------ commit (atomic per source)

    private enum PlanKind { New, Upgrade, Skip, Older }

    private sealed record CommitPlan(ScannedPack Pack, string Id, PlanKind Kind, PackRecord? Old, bool Renamed);

    /// <summary>All packs of ONE source go in together or not at all: each new folder is moved into packs\ (an upgraded pack's old folder is moved
    /// aside first), then the registry is written; any failure moves everything back.</summary>
    private IReadOnlyList<ImportItemResult> Commit(IReadOnlyList<ScannedPack> scanned, string source, string label, CancellationToken ct)
    {
        var lang = Lang();
        if (scanned.Count == 0 || scanned.All(s => s.Items.Count == 0)) return new[] { Fail(label, ImportFailure.NoSkills, "") };
        var plans = new List<CommitPlan>();
        var results = new List<ImportItemResult>();
        lock (_sync)
        {
            var taken = new HashSet<string>(_file.Packs.Select(p => p.Id), StringComparer.Ordinal);
            var batch = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sp in scanned.Where(s => s.Items.Count > 0))
            {
                var old = _file.Packs.FirstOrDefault(p => p.Id == sp.Id);
                if (old is not null && !batch.Contains(sp.Id) && string.Equals(old.Identity, sp.Identity, StringComparison.Ordinal))
                {
                    var kind = PlanKind.Upgrade;
                    var cmp = sp.Version.Length > 0 && old.Version.Length > 0 ? PackScanner.CompareVersions(sp.Version, old.Version) : 0;
                    if (cmp < 0) kind = PlanKind.Older;
                    else if (cmp == 0 && old.ContentHash == sp.ContentHash) kind = PlanKind.Skip;
                    plans.Add(new(sp, sp.Id, kind, old, false));
                    batch.Add(sp.Id);
                    continue;
                }
                // a DIFFERENT pack already uses the id (or a second pack of this zip has it): the new one gets a suffix
                var id = sp.Id;
                var renamed = false;
                if (taken.Contains(id) || batch.Contains(id))
                {
                    var n = 2;
                    while (taken.Contains(id + "-" + n) || batch.Contains(id + "-" + n)) n++;
                    id = id + "-" + n;
                    renamed = true;
                }
                batch.Add(id);
                plans.Add(new(sp, id, PlanKind.New, null, renamed));
            }
            // the size cap counts what the library will hold after this source
            var after = _file.Packs.Sum(p => p.SizeBytes)
                - plans.Where(p => p.Kind == PlanKind.Upgrade).Sum(p => p.Old!.SizeBytes)
                + plans.Where(p => p.Kind is PlanKind.New or PlanKind.Upgrade).Sum(p => p.Pack.SizeBytes);
            if (after > _o.CapBytes && plans.Any(p => p.Kind is PlanKind.New or PlanKind.Upgrade))
                return new[] { Fail(label, ImportFailure.OverCap, $"{after / (1024 * 1024)} MB of {_o.CapBytes / (1024 * 1024)} MB") };
        }
        foreach (var p in plans.Where(p => p.Kind is PlanKind.Skip or PlanKind.Older))
        {
            Audit("skills.import", source, "skipped", p.Kind == PlanKind.Older ? "older than installed " + p.Old!.Version : "same version");
            results.Add(p.Kind == PlanKind.Skip
                ? new ImportItemResult(label, p.Id, true, SkillText.AlreadyThere(lang, p.Old!.Name), 0)
                : new ImportItemResult(label, p.Id, false, SkillText.Failed(lang, ImportFailure.OlderVersion, p.Old!.Version), 0));
        }
        var moving = plans.Where(p => p.Kind is PlanKind.New or PlanKind.Upgrade).ToList();
        if (moving.Count == 0) return results;
        ct.ThrowIfCancellationRequested();

        var done = new List<(string From, string To)>();
        var aside = Path.Combine(StagingDir, "old-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            foreach (var p in moving)
            {
                var target = Path.Combine(PacksDir, p.Id);
                if (p.Kind == PlanKind.Upgrade && Directory.Exists(target))
                {
                    Directory.CreateDirectory(aside);
                    var keep = Path.Combine(aside, p.Id);
                    Directory.Move(target, keep);
                    done.Add((target, keep));
                }
                else if (Directory.Exists(target)) throw new IOException("a folder for " + p.Id + " is already there");
                Directory.Move(p.Pack.Root, target);
                done.Add((p.Pack.Root, target));
            }
            lock (_sync)
            {
                var next = new LibraryFile { Version = _file.Version, Packs = _file.Packs.ToList() };
                foreach (var p in moving)
                {
                    var rec = ToRecord(p.Pack, p.Id, source);
                    if (p.Old is { } old)
                    {
                        // an upgrade keeps the person's choices: on/off, trust, each skill's on/off and the learning counters
                        rec.Enabled = old.Enabled;
                        rec.Trust = old.Trust;
                        foreach (var s in rec.Skills)
                            if (old.Skills.FirstOrDefault(o => o.Id == s.Id) is { } os) { s.Enabled = os.Enabled; s.Uses = os.Uses; s.Helped = os.Helped; s.Failed = os.Failed; }
                        next.Packs.RemoveAll(x => x.Id == old.Id);
                    }
                    next.Packs.Add(rec);
                }
                next.Write(RegistryFile);
                _file = next;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // roll back: newest move first
            for (var i = done.Count - 1; i >= 0; i--)
            {
                try { if (Directory.Exists(done[i].To) && !Directory.Exists(done[i].From)) Directory.Move(done[i].To, done[i].From); } catch (Exception) { }
            }
            return results.Append(Fail(label, ImportFailure.Io, e.GetType().Name)).ToList();
        }
        finally { DeleteTree(aside); }

        foreach (var p in moving)
        {
            var skills = p.Pack.Items.Count;
            var msg = p.Kind == PlanKind.Upgrade ? SkillText.Upgraded(lang, p.Pack.Name, p.Old!.Version, p.Pack.Version, skills) : SkillText.Imported(lang, p.Pack.Name, skills);
            if (p.Renamed) msg += SkillText.Renamed(lang, p.Pack.Name, p.Id);
            Audit("skills.import", p.Id, "done", $"{(p.Kind == PlanKind.Upgrade ? "upgraded" : "imported")} from {source}; {skills} items; {p.Pack.Scripts.Count} scripts, {p.Pack.Hooks} hooks, {p.Pack.McpServers.Count} MCP servers listed (not run)");
            results.Add(new ImportItemResult(label, p.Id, true, msg, skills));
        }
        return results;
    }

    private PackRecord ToRecord(ScannedPack sp, string id, string source)
    {
        var rec = new PackRecord
        {
            Id = id, Name = sp.Name, Version = sp.Version, Description = sp.Description, Author = sp.Author, Source = source, Identity = sp.Identity,
            ContentHash = sp.ContentHash, LicenceFile = sp.LicenceFile, SizeBytes = sp.SizeBytes, Files = sp.Files, Enabled = true, Trust = SkillTrust.Imported,
            ImportedAt = _o.Time.GetUtcNow(), Hooks = sp.Hooks, McpServers = sp.McpServers.ToList(), Scripts = sp.Scripts.ToList(), Keywords = sp.Keywords.ToList(),
        };
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var it in sp.Items)
        {
            var sid = id + ":" + (it.Kind == "command" ? "cmd-" : it.Kind == "agent" ? "agent-" : "") + it.Name;
            if (!ids.Add(sid)) { var n = 2; while (!ids.Add(sid + "-" + n)) n++; sid = sid + "-" + n; }
            rec.Skills.Add(new SkillRecord
            {
                Id = sid, Name = it.Name, Kind = it.Kind, Description = it.Description, Path = it.RelPath, Bytes = it.Bytes, Scripts = it.Scripts.ToList(),
                Headings = it.Headings.ToList(), BodyTerms = it.BodyTerms.ToList(),
            });
        }
        return rec;
    }

    // ------------------------------------------------------------------ enable / trust / remove

    public void SetPackEnabled(string packId, bool enabled)
    {
        PackRecord? p;
        lock (_sync) p = _file.Packs.FirstOrDefault(x => x.Id == packId);
        if (p is null) return;
        if (enabled && p.Trust == SkillTrust.Blocked)
        {
            Audit("skills.enable", packId, "refused", "the pack is blocked");
            RaiseChanged();
            return;
        }
        if (enabled)
        {
            lock (_sync) p.Health = null;
            if (!Verify(p)) { Save(); RaiseChanged(); return; }
            lock (_sync) _problems.RemoveAll(l => l.StartsWith($"pack \"{p.Name}\"", StringComparison.Ordinal));
        }
        lock (_sync) p.Enabled = enabled;
        Save();
        Audit(enabled ? "skills.enable" : "skills.disable", packId, "done", "");
        RaiseChanged();
    }

    public void SetSkillEnabled(string skillId, bool enabled)
    {
        SkillRecord? s;
        lock (_sync) s = _file.Packs.SelectMany(p => p.Skills).FirstOrDefault(x => x.Id == skillId);
        if (s is null) return;
        lock (_sync) s.Enabled = enabled;
        Save();
        Audit(enabled ? "skills.enable" : "skills.disable", skillId, "done", "");
        RaiseChanged();
    }

    public void SetPackTrust(string packId, SkillTrust trust)
    {
        PackRecord? p;
        lock (_sync)
        {
            p = _file.Packs.FirstOrDefault(x => x.Id == packId);
            if (p is null) return;
            p.Trust = trust;
            if (trust == SkillTrust.Blocked) p.Enabled = false;   // blocked = off; unblocking does not turn it on again
        }
        Save();
        Audit("skills.trust", packId, "done", trust.ToString());
        RaiseChanged();
    }

    public void RemovePack(string packId)
    {
        PackRecord? p;
        lock (_sync) p = _file.Packs.FirstOrDefault(x => x.Id == packId);
        if (p is null) return;
        _importGate.Wait();
        try
        {
            var dir = Path.Combine(PacksDir, p.Id);
            var trash = Path.Combine(StagingDir, "rm-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                if (Directory.Exists(dir)) { Directory.CreateDirectory(StagingDir); Directory.Move(dir, trash); }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Audit("skills.remove", packId, "failed", e.GetType().Name);
                lock (_sync) { var line = $"pack \"{p.Name}\" could not be removed (a file is in use)"; if (!_problems.Contains(line)) _problems.Add(line); }
                RaiseChanged();
                return;
            }
            lock (_sync)
            {
                _file.Packs.RemoveAll(x => x.Id == packId);
                _problems.RemoveAll(l => l.StartsWith($"pack \"{p.Name}\"", StringComparison.Ordinal));
            }
            Save();
            DeleteTree(trash);
            Audit("skills.remove", packId, "done", p.Source);
        }
        finally { _importGate.Release(); }
        RaiseChanged();
    }

    // ------------------------------------------------------------------ ISkillSelectorPort

    public IReadOnlyList<SkillHit> FindSkills(string request, int topK)
    {
        try { return _index.Find(request, Math.Clamp(topK, 0, 50)); }
        catch (Exception) { return Array.Empty<SkillHit>(); }
    }

    public string? ShortlistFor(string request)
    {
        // only a CONFIDENT hit opens the shortlist; it then lists the best candidates that score at least as high as the weakest confident one
        // (a stronger match the acceptance rule was unsure about is offered next to it: the planner model chooses), at most three
        var all = FindSkills(request, 6);
        var confident = all.Where(h => h.Confident).ToList();
        if (confident.Count == 0) return null;
        var floor = confident.Min(h => h.Score);
        var hits = all.Where(h => h.Confident || h.Score >= floor).OrderByDescending(h => h.Score).Take(ShortlistMaxSkills).ToList();
        return Shortlist(hits);
    }

    /// <summary>The JSON list of the shortlist (ids + one line each), at most <see cref="ShortlistMaxChars"/> chars with the prompt's header
    /// (VAANI.Brain ConversationPrompt.SkillShortlistHeader, 120 chars): lines are shortened, then the weakest entries dropped.</summary>
    public static string Shortlist(IReadOnlyList<SkillHit> hits)
    {
        const int budget = ShortlistMaxChars - 120;
        var opts = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        for (var n = hits.Count; n >= 1; n--)
            foreach (var max in new[] { 110, 80, 50 })
            {
                var json = System.Text.Json.JsonSerializer.Serialize(hits.Take(n).Select(h => new Dictionary<string, string> { ["id"] = h.SkillId, ["about"] = Clip(h.Line, max) }), opts);
                if (json.Length <= budget) return json;
            }
        return System.Text.Json.JsonSerializer.Serialize(new[] { new Dictionary<string, string> { ["id"] = Clip(hits[0].SkillId, 120) } }, opts);
    }

    private static string Clip(string s, int max)
    {
        if (s.Length <= max) return s;
        var sp = s.LastIndexOf(' ', max - 3);
        return (sp > max / 2 ? s[..sp] : s[..(max - 3)]) + "...";
    }

    public SkillGuidance? LoadGuidance(string skillId, int maxChars)
    {
        PackRecord? p; SkillRecord? s;
        lock (_sync)
        {
            p = _file.Packs.FirstOrDefault(x => x.Skills.Any(k => k.Id == skillId));
            s = p?.Skills.FirstOrDefault(k => k.Id == skillId);
        }
        if (p is null || s is null || !p.Enabled || !s.Enabled || p.Trust == SkillTrust.Blocked || p.Health is not null) return null;
        var root = Path.GetFullPath(Path.Combine(PacksDir, p.Id)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(root, s.Path.Replace('/', Path.DirectorySeparatorChar)));
        if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var fi = new FileInfo(file);
            if (!fi.Exists) { MarkCorrupt(p, "some of its skill files are missing"); Save(); RaiseChanged(); return null; }
            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0 || fi.Length > PackScanner.MaxSkillFileBytes) { MarkCorrupt(p, "a skill file is a link or too large"); Save(); RaiseChanged(); return null; }
            var (text, clipped) = GuidanceText.Prepare(File.ReadAllText(file), maxChars);
            Audit("skills.use", s.Id, "done", "guidance loaded (" + text.Length + " chars" + (clipped ? ", clipped" : "") + ")");
            return new SkillGuidance(s.Id, p.Id, s.Name, text, s.Scripts.ToList(), clipped);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MarkCorrupt(p, "a skill file could not be read");
            Save();
            RaiseChanged();
            return null;
        }
    }

    public void RecordOutcome(string skillId, bool helped)
    {
        lock (_sync)
        {
            var s = _file.Packs.SelectMany(p => p.Skills).FirstOrDefault(x => x.Id == skillId);
            if (s is null) return;
            s.Uses++;
            if (helped) s.Helped++; else s.Failed++;
        }
        Save();
        RaiseChanged();
    }

    // ------------------------------------------------------------------ ISkillLibraryDetails

    public (long UsedBytes, long CapBytes) Usage() { lock (_sync) return (_file.Packs.Sum(p => p.SizeBytes), _o.CapBytes); }

    public IReadOnlyList<string> Problems() { lock (_sync) return _problems.ToList(); }

    public IReadOnlyList<string> Inert(string packId)
    {
        lock (_sync)
        {
            var p = _file.Packs.FirstOrDefault(x => x.Id == packId);
            if (p is null) return Array.Empty<string>();
            var list = new List<string>();
            list.AddRange(p.Scripts.Select(s => "script: " + s));
            if (p.Hooks > 0) list.Add($"hooks: {p.Hooks} hook file(s)");
            list.AddRange(p.McpServers.Select(m => "MCP server: " + m));
            return list;
        }
    }

    // ------------------------------------------------------------------ files

    private void CleanStaging()
    {
        if (!Directory.Exists(StagingDir)) return;
        foreach (var d in Directory.EnumerateDirectories(StagingDir)) DeleteTree(d);   // leftovers of an import that was cut off (power loss): never half-imported
    }

    /// <summary>Deletes a folder tree inside the library folder only (read-only flags cleared, links removed without following them).</summary>
    private void DeleteTree(string dir)
    {
        try
        {
            var full = Path.GetFullPath(dir);
            if (!full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(full)) return;
            foreach (var f in PackScanner.Walk(full, CancellationToken.None))   // never descends into a link
            {
                try { var a = File.GetAttributes(f); if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly); } catch (Exception) { }
            }
            Directory.Delete(full, recursive: true);
        }
        catch (Exception) { /* a leftover staging folder is cleaned at the next start */ }
    }
}
