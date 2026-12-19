// OS ATLAS compiled model + loader. The loader reads JSON sources (files, embedded resources or strings), resolves "inherit" between sibling
// variants and returns the raw records with their file names; AtlasValidator checks them; AtlasCatalog.Compile turns valid records into these
// immutable typed records that the index and the executor use.
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VAANI.OsAtlas;

public enum AtlasRisk { L1 = 1, L2 = 2, L3 = 3 }

public enum EntryStatus { Shipped, Active, Quarantined, Retired }

public sealed record AtlasArg(string Name, string Type, bool Required, string? Pattern, long? Min, long? Max, IReadOnlyList<string> Values, bool Sensitive,
    string Hint, bool AllowLeadingDash);

public sealed record AtlasStepRef(string? ActionId, IReadOnlyList<string> Argv, IReadOnlyList<string> Steps, string? Note)
{
    public static AtlasStepRef? From(StepRefDto? d) => d is null ? null
        : new(d.ActionId, (IReadOnlyList<string>?)d.Argv ?? Array.Empty<string>(), (IReadOnlyList<string>?)d.Steps ?? Array.Empty<string>(), d.Note);
}

public sealed record AtlasVariant(string Os, string Method, string Shell, IReadOnlyList<string> Argv, string? Uri, string? Api, string? Shortcut,
    IReadOnlyList<string> Steps, string Privilege, AtlasRisk Risk, bool Reversible, bool Irreversible, AtlasStepRef? Undo, AtlasStepRef? Verify,
    string OutputParse, IReadOnlyList<string> Requires, string? Since, string? Until, string? Source, string Verified, string? VerifiedEvidence,
    string? Reason, string? Notes, int TimeoutS)
{
    public bool Available => Method != "not_available";
    /// <summary>The variant runs as a command line (cli method with an argv).</summary>
    public bool IsCommand => Method == "cli" && Argv.Count > 0;
    public bool NeedsElevation => Privilege is "admin" or "root";
}

public sealed record AtlasIntents(IReadOnlyList<string> En, IReadOnlyList<string> Hi, IReadOnlyList<string> Hinglish)
{
    public IEnumerable<string> All => En.Concat(Hi).Concat(Hinglish);
}

public sealed record AtlasConfirm(string En, string Hi, string Hinglish);

public sealed record AtlasAction(string Id, string Domain, string Title, string Summary, AtlasIntents Intents, IReadOnlyList<AtlasArg> Args,
    AtlasConfirm? Confirm, IReadOnlyDictionary<string, AtlasVariant> Variants, IReadOnlyList<string> Tags, EntryStatus Status, LearnedMetaDto? Learned,
    string SourceFile, IReadOnlyDictionary<string, string>? ExampleArgs = null)
{
    public AtlasVariant? For(string os) => Variants.TryGetValue(os, out var v) ? v : null;
    public bool IsLearned => Learned is not null;
    public AtlasRisk MaxRisk => Variants.Values.Where(v => v.Available).Select(v => v.Risk).DefaultIfEmpty(AtlasRisk.L1).Max();
}

public sealed record AtlasPlaybookStep(string ActionId, IReadOnlyDictionary<string, string> Args, string? Why, AtlasRisk Risk, AtlasConfirm? Confirm, string? When);

public sealed record AtlasPlaybook(string Id, string Title, string Summary, AtlasIntents Intents, IReadOnlyList<AtlasPlaybookStep> Diagnose,
    IReadOnlyList<string> Hints, IReadOnlyList<AtlasPlaybookStep> Fixes, IReadOnlyList<AtlasPlaybookStep> Verify, string SourceFile);

/// <summary>One JSON source: a file name (for messages) and its text.</summary>
public sealed record AtlasSource(string Name, string Text);

/// <summary>A raw action / playbook as read, with its file and the variants after "inherit" was resolved.</summary>
public sealed record RawAction(AtlasActionDto Dto, string File, IReadOnlyDictionary<string, VariantDto> Resolved, IReadOnlyList<string> InheritErrors);
public sealed record RawPlaybook(AtlasPlaybookDto Dto, string File);

public sealed record AtlasLoadResult(IReadOnlyList<RawAction> Actions, IReadOnlyList<RawPlaybook> Playbooks, IReadOnlyList<AtlasIssue> LoadIssues,
    IReadOnlyList<int> SchemaVersions);

public static class AtlasLoader
{
    public const string ResourcePrefix = "osatlas/";

    /// <summary>The shipped data embedded in this assembly (data/osatlas/actions + playbooks), sorted by name.</summary>
    public static IReadOnlyList<AtlasSource> EmbeddedSources()
    {
        var asm = typeof(AtlasLoader).Assembly;
        var list = new List<AtlasSource>();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
        {
            using var s = asm.GetManifestResourceStream(name)!;
            using var r = new StreamReader(s, Encoding.UTF8);
            list.Add(new AtlasSource(name, r.ReadToEnd()));
        }
        return list;
    }

    /// <summary>Every *.json under the actions / playbooks folders of an atlas data folder (data/osatlas), sorted by relative path.</summary>
    public static IReadOnlyList<AtlasSource> DirectorySources(string dataDir)
    {
        var list = new List<AtlasSource>();
        foreach (var sub in new[] { "actions", "playbooks" })
        {
            var dir = Path.Combine(dataDir, sub);
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
                list.Add(new AtlasSource(Path.GetRelativePath(dataDir, f).Replace('\\', '/'), File.ReadAllText(f, Encoding.UTF8)));
        }
        return list;
    }

    /// <summary>A stable SHA-256 over the sources (name + text, sorted): the base hash the installer signs and the health check compares.</summary>
    public static string HashOf(IEnumerable<AtlasSource> sources)
    {
        using var sha = SHA256.Create();
        foreach (var s in sources.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            var b = Encoding.UTF8.GetBytes(s.Name + "\n" + s.Text.Replace("\r\n", "\n") + "\n\0");
            sha.TransformBlock(b, 0, b.Length, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    public static AtlasLoadResult Load(IEnumerable<AtlasSource> sources)
    {
        var actions = new List<RawAction>();
        var playbooks = new List<RawPlaybook>();
        var issues = new List<AtlasIssue>();
        var versions = new List<int>();
        foreach (var src in sources)
        {
            AtlasFileDto? file = null;
            try
            {
                // a file is either { "schema_version", "actions": [...], "playbooks": [...] } or ONE action object with "schema_version" alongside
                using var doc = JsonDocument.Parse(src.Text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("the file must hold one JSON object");
                if (doc.RootElement.TryGetProperty("actions", out _) || doc.RootElement.TryGetProperty("playbooks", out _))
                    file = JsonSerializer.Deserialize<AtlasFileDto>(src.Text, AtlasJson.Options);
                else
                {
                    var single = SingleWithVersion(src.Text, out var version);
                    file = new AtlasFileDto { SchemaVersion = version, Actions = new List<AtlasActionDto> { single } };
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                issues.Add(new AtlasIssue("AT00", src.Name, null, "the file is not valid atlas JSON: " + Clip(ex.Message, 200)));
                continue;
            }
            if (file is null) { issues.Add(new AtlasIssue("AT00", src.Name, null, "the file is empty")); continue; }
            versions.Add(file.SchemaVersion);
            if (file.SchemaVersion != AtlasVocabulary.SchemaVersion)
                issues.Add(new AtlasIssue("AT01", src.Name, null, $"schema_version is {file.SchemaVersion}, this build reads {AtlasVocabulary.SchemaVersion}"));
            foreach (var a in file.Actions ?? new()) actions.Add(Resolve(a, src.Name));
            foreach (var p in file.Playbooks ?? new()) playbooks.Add(new RawPlaybook(p, src.Name));
        }
        return new AtlasLoadResult(actions, playbooks, issues, versions);
    }

    private static AtlasActionDto SingleWithVersion(string text, out int version)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        version = node.TryGetPropertyValue("schema_version", out var v) && v is not null ? v.GetValue<int>() : 0;
        node.Remove("schema_version");
        return node.Deserialize<AtlasActionDto>(AtlasJson.Options) ?? throw new JsonException("empty action");
    }

    /// <summary>Resolves "inherit" (one level or a chain, cycles refused). "verified" and "verified_evidence" are never copied from the parent.</summary>
    public static RawAction Resolve(AtlasActionDto a, string file)
    {
        var raw = a.Variants ?? new Dictionary<string, VariantDto>();
        var resolved = new Dictionary<string, VariantDto>(StringComparer.Ordinal);
        var errors = new List<string>();
        foreach (var (os, v) in raw)
        {
            var chain = new List<string> { os };
            var cur = v;
            var stack = new Stack<VariantDto>();
            stack.Push(v);
            while (cur?.Inherit is { } parent)
            {
                if (chain.Contains(parent)) { errors.Add($"variant {os}: inherit cycle {string.Join(" -> ", chain)} -> {parent}"); cur = null; break; }
                if (!raw.TryGetValue(parent, out var p)) { errors.Add($"variant {os}: inherits '{parent}', which this action does not have"); cur = null; break; }
                chain.Add(parent);
                stack.Push(p);
                cur = p;
            }
            if (cur is null) { resolved[os] = v; continue; }
            var merged = new VariantDto();
            while (stack.Count > 0) Overlay(merged, stack.Pop());
            merged.Inherit = null;
            merged.Verified = v.Verified;                 // never inherited
            merged.VerifiedEvidence = v.VerifiedEvidence;
            resolved[os] = merged;
        }
        return new RawAction(a, file, resolved, errors);
    }

    private static void Overlay(VariantDto t, VariantDto s)
    {
        foreach (var p in typeof(VariantDto).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var val = p.GetValue(s);
            if (val is not null) p.SetValue(t, val);
        }
    }

    internal static string Clip(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max];
}
