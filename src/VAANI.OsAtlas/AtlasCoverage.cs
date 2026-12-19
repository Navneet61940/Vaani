// COVERAGE: "did we miss anything" made measurable. Two reports:
//   1. the matrix: action x OS, counts per OS by method and verification level, and every gap (not_available) with its reason;
//   2. inventory diffs: a named inventory (data/osatlas/inventories/*.txt: this PC's Get-Command list, a checked-in POSIX / systemd /
//      NetworkManager list, macOS man 1/8 tools, adb shell commands, iOS surfaces) against the commands the atlas variants really use.
// "All actions" cannot be proven; only the share of a NAMED inventory that the atlas covers can be measured, and that is what is reported.
using System.Text;

namespace VAANI.OsAtlas;

public sealed record Inventory(string Name, IReadOnlyList<string> Os, string Kind, IReadOnlyList<string> Items);

public sealed record InventoryCoverage(string Name, string Kind, int Total, int Covered, IReadOnlyList<string> CoveredItems, IReadOnlyList<string> Missing)
{
    public double Percent => Total == 0 ? 0 : Math.Round(100.0 * Covered / Total, 1);
}

public sealed record OsColumn(string Os, int Available, int NotAvailable, int Commands, int VerifiedLocal, int HelpChecked, int ReferenceOnly, IReadOnlyList<string> Gaps);

public static class AtlasCoverage
{
    /// <summary>Reads an inventory file: '# inventory:', '# os:', '# kind:' headers, then one item per line (text before a TAB).</summary>
    public static Inventory ParseInventory(string fileName, string text)
    {
        string name = Path.GetFileNameWithoutExtension(fileName), kind = "";
        var os = new List<string>();
        var items = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith('#'))
            {
                var h = line.TrimStart('#').Trim();
                if (h.StartsWith("inventory:", StringComparison.Ordinal)) name = h[10..].Trim();
                else if (h.StartsWith("os:", StringComparison.Ordinal)) os.AddRange(h[3..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                else if (h.StartsWith("kind:", StringComparison.Ordinal)) kind = h[5..].Trim();
                continue;
            }
            var item = line.Split('\t')[0].Trim();
            if (line.Contains("\tmissing", StringComparison.Ordinal)) continue;   // a tool that is not on this PC is not part of its inventory
            if (item.Length > 0 && !items.Contains(item, StringComparer.OrdinalIgnoreCase)) items.Add(item);
        }
        return new Inventory(name, os, kind, items);
    }

    /// <summary>Every command word / word pair / triple, URI and shortcut name the variants of the given OS use (lower case).</summary>
    public static HashSet<string> UsedTerms(AtlasCatalog catalog, IEnumerable<string> osKeys)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var oses = osKeys.ToHashSet(StringComparer.Ordinal);
        foreach (var a in catalog.Actions)
            foreach (var (os, v) in a.Variants)
            {
                if (!oses.Contains(os) || !v.Available) continue;
                var words = v.Argv.Concat(v.Undo?.Argv ?? Array.Empty<string>()).Concat(v.Verify?.Argv ?? Array.Empty<string>())
                    .Select(w => w.Trim().TrimEnd(';')).Where(w => w.Length > 0).ToList();
                for (var i = 0; i < words.Count; i++)
                {
                    var w = words[i];
                    set.Add(w);
                    set.Add(Path.GetFileNameWithoutExtension(w));   // ipconfig.exe -> ipconfig
                    if (i + 1 < words.Count) set.Add(w + " " + words[i + 1]);
                    if (i + 2 < words.Count) set.Add(w + " " + words[i + 1] + " " + words[i + 2]);
                }
                foreach (var w in words.Where(w => w.StartsWith('(') || w.Contains('|'))) set.Add(w.Trim('(', ')'));
                if (v.Uri is { } u) { set.Add(u); set.Add(u.Split('&')[0]); }
                if (v.Shortcut is { } s) set.Add(s);
                if (v.Api is { } api) set.Add(api);
            }
        return set;
    }

    public static InventoryCoverage Diff(AtlasCatalog catalog, Inventory inv)
    {
        var used = UsedTerms(catalog, inv.Os);
        var covered = inv.Items.Where(used.Contains).ToList();
        var missing = inv.Items.Where(i => !used.Contains(i)).ToList();
        return new InventoryCoverage(inv.Name, inv.Kind, inv.Items.Count, covered.Count, covered, missing);
    }

    public static IReadOnlyList<OsColumn> Matrix(AtlasCatalog catalog) => AtlasVocabulary.OsKeys.Select(os =>
    {
        var vs = catalog.Actions.Select(a => (a, v: a.For(os))).ToList();
        return new OsColumn(os,
            vs.Count(x => x.v is { Available: true }),
            vs.Count(x => x.v is null || !x.v.Available),
            vs.Count(x => x.v is { IsCommand: true }),
            vs.Count(x => x.v?.Verified == "VERIFIED_LOCAL"),
            vs.Count(x => x.v?.Verified == "HELP_CHECKED"),
            vs.Count(x => x.v is { Available: true } && x.v.Verified == "REFERENCE_ONLY"),
            vs.Where(x => x.v is null || !x.v.Available).Select(x => x.a.Id + ": " + (x.v?.Reason ?? "missing")).ToList());
    }).ToList();

    /// <summary>The Markdown report (data/osatlas/dist/COVERAGE.md): matrix, per-action table, inventory coverage with the missing items.</summary>
    public static string Report(AtlasCatalog catalog, IEnumerable<Inventory> inventories, int missingListMax = 60)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# OS Atlas coverage");
        sb.AppendLine();
        sb.AppendLine($"Actions: {catalog.Actions.Count}, playbooks: {catalog.Playbooks.Count}, domains: {catalog.Actions.Select(a => a.Domain).Distinct().Count()}, base hash `{catalog.BaseHash[..Math.Min(16, catalog.BaseHash.Length)]}`.");
        sb.AppendLine();
        sb.AppendLine("## Per OS");
        sb.AppendLine("| OS | available | not_available | commands | VERIFIED_LOCAL | HELP_CHECKED | REFERENCE_ONLY |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var c in Matrix(catalog)) sb.AppendLine($"| {c.Os} | {c.Available} | {c.NotAvailable} | {c.Commands} | {c.VerifiedLocal} | {c.HelpChecked} | {c.ReferenceOnly} |");
        sb.AppendLine();
        sb.AppendLine("## Action x OS (method / risk / verification: V = VERIFIED_LOCAL, H = HELP_CHECKED, R = REFERENCE_ONLY, - = not_available)");
        sb.AppendLine("| id | " + string.Join(" | ", AtlasVocabulary.OsKeys) + " |");
        sb.AppendLine("|---|" + string.Concat(AtlasVocabulary.OsKeys.Select(_ => "---|")));
        foreach (var a in catalog.Actions.OrderBy(a => a.Id, StringComparer.Ordinal))
            sb.AppendLine($"| {a.Id} | " + string.Join(" | ", AtlasVocabulary.OsKeys.Select(os => Cell(a.For(os)))) + " |");
        sb.AppendLine();
        sb.AppendLine("## Gaps (not_available, with reason)");
        foreach (var c in Matrix(catalog).Where(c => c.Gaps.Count > 0))
            sb.AppendLine($"- **{c.Os}** ({c.Gaps.Count}): " + string.Join("; ", c.Gaps));
        sb.AppendLine();
        sb.AppendLine("## Inventory coverage (share of a NAMED inventory the atlas variants use; 'all actions' cannot be proven)");
        sb.AppendLine("| inventory | os | items | covered | % |");
        sb.AppendLine("|---|---|---|---|---|");
        var diffs = inventories.Select(i => (i, d: Diff(catalog, i))).ToList();
        foreach (var (i, d) in diffs) sb.AppendLine($"| {i.Name} | {string.Join(",", i.Os)} | {d.Total} | {d.Covered} | {d.Percent} |");
        foreach (var (i, d) in diffs)
        {
            sb.AppendLine();
            sb.AppendLine($"### {i.Name}: missing ({d.Missing.Count})");
            sb.AppendLine(string.Join(", ", d.Missing.Take(missingListMax)) + (d.Missing.Count > missingListMax ? $", ... (+{d.Missing.Count - missingListMax} more)" : ""));
        }
        return sb.ToString();
    }

    private static string Cell(AtlasVariant? v)
    {
        if (v is null || !v.Available) return "-";
        var ver = v.Verified switch { "VERIFIED_LOCAL" => "V", "HELP_CHECKED" => "H", _ => "R" };
        return $"{v.Method} {v.Risk} {ver}";
    }
}
