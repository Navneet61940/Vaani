// Finds the packs inside an extracted zip / copied folder and indexes what each one holds. Layouts (matched to skill pack
// core/skill-library.mjs + plugin-manager.mjs and the agentskills.io SKILL.md convention):
//   - a Claude / Codex / Cursor plugin: <root>/.claude-plugin/plugin.json (or .codex-plugin, .cursor-plugin, .agents, plugin.json at the root)
//     with skills/<name>/SKILL.md, commands/*.md, agents/*.md or agents/<name>/AGENT.md, hooks/hooks.json, .mcp.json, scripts
//   - a bare skill folder: <root>/SKILL.md (or skills/<x>/SKILL.md without a manifest)
//   - a marketplace: .claude-plugin/marketplace.json listing plugins with "source" sub-folders (each source = one pack)
//   - a wrapper folder (a zip that holds "MyPack/..."): looked through
//   - several packs side by side, or several pack ZIPS inside one zip (each extracted, nesting limited)
// Hooks, MCP servers and scripts are COUNTED and LISTED here; nothing is ever run.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VAANI.Skills;

public sealed record ScannedItem(string Kind, string Name, string Description, string RelPath, long Bytes, IReadOnlyList<string> Scripts,
    IReadOnlyList<string> Headings, IReadOnlyList<string> BodyTerms, bool NameWasFixed);

public sealed record ScannedPack(string Root, string Id, string Name, string Version, string Description, string Author, IReadOnlyList<string> Keywords,
    IReadOnlyList<ScannedItem> Items, int Hooks, IReadOnlyList<string> McpServers, IReadOnlyList<string> Scripts, string? LicenceFile, long SizeBytes,
    int Files, string ContentHash, int InvalidItems)
{
    public int Count(string kind) => Items.Count(i => i.Kind == kind);
    /// <summary>The pack's identity for collision handling: same manifest name + author = the same pack (an upgrade), else a different pack.</summary>
    public string Identity => (Name + "|" + Author).ToLowerInvariant();
}

public static class PackScanner
{
    public static readonly string[] ManifestDirs = { ".claude-plugin", ".codex-plugin", ".cursor-plugin", ".agents", "" };
    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { "node_modules", ".git", "__pycache__", "dist", "build", ".venv", "__MACOSX" };
    private static readonly HashSet<string> ScriptExt = new(StringComparer.OrdinalIgnoreCase) { ".py", ".sh", ".bash", ".ps1", ".psm1", ".bat", ".cmd", ".js", ".mjs", ".cjs", ".ts", ".rb", ".go", ".exe", ".dll", ".vbs" };
    public const int MaxInvalidDescription = 1200, MaxSkillFileBytes = 512 * 1024, MaxListed = 300;

    // ------------------------------------------------------------------ finding packs

    /// <summary>The pack roots under <paramref name="root"/> (an extracted source). Nested pack zips are extracted next to themselves first
    /// (into "&lt;name&gt;.unzipped"), at most <see cref="ExtractLimits.MaxNesting"/> deep. <paramref name="fallbackName"/> names a pack whose root is
    /// the extraction folder itself (the zip's file name).</summary>
    public static IReadOnlyList<(string Dir, string FallbackName)> FindPackRoots(string root, string fallbackName, ExtractLimits limits, int nesting, CancellationToken ct)
    {
        var found = new List<(string, string)>();
        Find(root, fallbackName, limits, nesting, 0, found, ct);
        return found;
    }

    private static void Find(string dir, string name, ExtractLimits limits, int nesting, int depth, List<(string, string)> found, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 5) return;
        // a marketplace with sub-folder sources: each source is a pack (a source "./" = this folder is the pack)
        var market = Marketplace(dir);
        if (market.Count > 0 && Manifest(dir) is null)
        {
            foreach (var m in market) found.Add((m, Path.GetFileName(m)));
            return;
        }
        if (IsPackRoot(dir)) { found.Add((dir, name)); return; }
        var subDirs = SafeDirs(dir).Where(d => !Path.GetFileName(d).StartsWith('.') && !SkipDirs.Contains(Path.GetFileName(d))).ToList();
        foreach (var zip in SafeFiles(dir).Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
        {
            if (nesting >= limits.MaxNesting) throw new SkillImportException(ImportFailure.TooDeep, $"'{Path.GetFileName(zip)}' is a zip inside a zip inside a zip");
            var target = zip + ".unzipped";
            SafeExtract.ExtractZip(zip, target, limits, ct);
            Find(target, Path.GetFileNameWithoutExtension(zip), limits, nesting + 1, depth + 1, found, ct);
        }
        foreach (var d in subDirs) Find(d, Path.GetFileName(d), limits, nesting, depth + 1, found, ct);
    }

    public static bool IsPackRoot(string dir)
    {
        if (Manifest(dir) is not null) return true;
        if (File.Exists(Path.Combine(dir, "SKILL.md"))) return true;
        foreach (var kind in new[] { "skills", "commands", "agents" })
        {
            var sub = Path.Combine(dir, kind);
            if (Directory.Exists(sub) && Directory.EnumerateFiles(sub, "*.md", SearchOption.AllDirectories).Any()) return true;
        }
        return false;
    }

    /// <summary>The plugin.json of a folder (first of the manifest folders that has a "name"), or null.</summary>
    public static JsonElement? Manifest(string dir)
    {
        foreach (var sub in ManifestDirs)
        {
            var f = Path.Combine(dir, sub, "plugin.json");
            if (ReadJson(f) is { } j && j.ValueKind == JsonValueKind.Object && j.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && n.GetString()!.Trim().Length > 0) return j;
        }
        return null;
    }

    private static List<string> Marketplace(string dir)
    {
        var list = new List<string>();
        foreach (var sub in ManifestDirs)
        {
            if (ReadJson(Path.Combine(dir, sub, "marketplace.json")) is not { ValueKind: JsonValueKind.Object } j || !j.TryGetProperty("plugins", out var ps) || ps.ValueKind != JsonValueKind.Array) continue;
            var root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var p in ps.EnumerateArray())
            {
                if (!p.TryGetProperty("source", out var s) || s.ValueKind != JsonValueKind.String) continue;
                var rel = s.GetString()!.Replace('\\', '/').Trim();
                if (rel is "" or "." or "./") continue;
                if (SafeExtract.SafeRelative(rel.TrimStart('.', '/'), 240, out _) is not { } safe) continue;
                var full = Path.GetFullPath(Path.Combine(dir, safe.Replace('/', Path.DirectorySeparatorChar)));
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && Directory.Exists(full) && IsPackRoot(full) && !list.Contains(full)) list.Add(full);
            }
            if (list.Count > 0) break;
        }
        return list;
    }

    // ------------------------------------------------------------------ indexing one pack

    /// <summary>Indexes one pack folder. Never runs anything; unreadable files are skipped.</summary>
    public static ScannedPack Index(string packRoot, string fallbackName, CancellationToken ct)
    {
        var root = Path.GetFullPath(packRoot).TrimEnd(Path.DirectorySeparatorChar);
        var manifest = Manifest(root);
        string Str(string key) => manifest is { } m && m.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
        var name = Str("name");
        var version = Str("version");
        var description = Str("description");
        var author = manifest is { } mm && mm.TryGetProperty("author", out var a) ? a.ValueKind == JsonValueKind.String ? a.GetString()! : a.ValueKind == JsonValueKind.Object && a.TryGetProperty("name", out var an) && an.ValueKind == JsonValueKind.String ? an.GetString()! : "" : "";
        var keywords = manifest is { } mk && mk.TryGetProperty("keywords", out var kw) && kw.ValueKind == JsonValueKind.Array
            ? kw.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(12).ToList() : new List<string>();
        var parsed = ParsePackName(fallbackName);
        if (version.Length == 0) version = parsed.Version;
        if (name.Length == 0) name = parsed.Base.Length > 0 ? parsed.Base : Path.GetFileName(root);
        var id = Frontmatter.Slug(name);
        if (id.Length == 0) id = "pack";

        var items = new List<ScannedItem>();
        var scripts = new List<string>();
        var mcp = new List<string>();
        int hooks = 0, files = 0, invalid = 0;
        long size = 0;
        string? licence = null;
        var seenHashes = new HashSet<string>(StringComparer.Ordinal);
        var all = new List<(string Rel, string Full)>();
        foreach (var f in Walk(root, ct))
        {
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            all.Add((rel, f));
        }
        all.Sort((x, y) => string.CompareOrdinal(x.Rel, y.Rel));
        foreach (var (rel, full) in all)
        {
            ct.ThrowIfCancellationRequested();
            files++;
            try { size += new FileInfo(full).Length; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            var baseName = Path.GetFileName(full);
            var parts = rel.Split('/');
            if (ScriptExt.Contains(Path.GetExtension(baseName))) { if (scripts.Count < MaxListed) scripts.Add(rel); }
            if (licence is null && parts.Length <= 2 && (baseName.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase) || baseName.StartsWith("LICENCE", StringComparison.OrdinalIgnoreCase) || baseName.StartsWith("COPYING", StringComparison.OrdinalIgnoreCase)))
                licence = rel;
            if (baseName.Equals("hooks.json", StringComparison.OrdinalIgnoreCase)) { hooks++; continue; }
            if (baseName.Equals(".mcp.json", StringComparison.OrdinalIgnoreCase))
            {
                if (ReadJson(full) is { ValueKind: JsonValueKind.Object } mj && mj.TryGetProperty("mcpServers", out var servers) && servers.ValueKind == JsonValueKind.Object)
                    foreach (var s in servers.EnumerateObject()) { if (mcp.Count < MaxListed) mcp.Add(s.Name); }
                else mcp.Add(rel);
                continue;
            }
            string? kind = null;
            if (baseName == "SKILL.md") kind = "skill";
            else if (baseName.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2 && parts[^2] == "commands" && !baseName.Equals("README.md", StringComparison.OrdinalIgnoreCase)) kind = "command";
            else if (baseName.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2 && parts[^2] == "agents" && !baseName.Equals("README.md", StringComparison.OrdinalIgnoreCase)
                     || baseName == "AGENT.md" && parts.Contains("agents")) kind = "agent";
            if (kind is null) continue;
            string text;
            try
            {
                var fl = new FileInfo(full).Length;
                if (fl > MaxSkillFileBytes) { invalid++; continue; }
                text = File.ReadAllText(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { invalid++; continue; }
            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"))));
            if (!seenHashes.Add(hash)) continue;   // the same file shipped for several platforms: one entry
            var fm = Frontmatter.Parse(text);
            var dirName = kind == "skill" || baseName == "AGENT.md" ? Path.GetFileName(Path.GetDirectoryName(full)!) : Path.GetFileNameWithoutExtension(baseName);
            if (kind == "skill" && parts.Length == 1) dirName = id;   // a bare skill at the pack root is named after the pack
            fm.Meta.TryGetValue("name", out var rawName);
            var itemName = Frontmatter.Slug(string.IsNullOrWhiteSpace(rawName) ? dirName : rawName);
            if (itemName.Length == 0) itemName = Frontmatter.Slug(dirName);
            var fixedName = !string.IsNullOrWhiteSpace(rawName) && !Frontmatter.IsValidName(rawName.Trim());
            fm.Meta.TryGetValue("description", out var desc);
            desc = string.IsNullOrWhiteSpace(desc) ? Frontmatter.FirstParagraph(fm.Body) : desc;
            desc = System.Text.RegularExpressions.Regex.Replace(desc ?? "", @"\s+", " ").Trim();
            if (desc.Length > MaxInvalidDescription) desc = desc[..MaxInvalidDescription];
            if (itemName.Length == 0 || desc.Length == 0) { invalid++; continue; }
            var dirOfItem = Path.GetDirectoryName(rel.Replace('/', Path.DirectorySeparatorChar)) ?? "";
            var itemScripts = kind == "skill" ? scripts.Concat(all.Select(x => x.Rel)).Distinct()
                .Where(s => ScriptExt.Contains(Path.GetExtension(s)) && (dirOfItem.Length == 0 ? !s.Contains('/') || s.StartsWith("scripts/", StringComparison.Ordinal) : s.StartsWith(dirOfItem.Replace('\\', '/') + "/", StringComparison.Ordinal)))
                .Take(40).ToList() : new List<string>();
            items.Add(new ScannedItem(kind, itemName, desc, rel, text.Length, itemScripts, Headings(fm.Body), SkillTokens.BodyTerms(fm.Body), fixedName));
        }
        var content = ContentHash(all);
        return new ScannedPack(root, id, name, version, description.Length > 600 ? description[..600] : description, author, keywords, items, hooks, mcp, scripts, licence, size, files, content, invalid);
    }

    private static IReadOnlyList<string> Headings(string body) =>
        System.Text.RegularExpressions.Regex.Matches(body, @"^#{1,3}\s+(.{3,80})$", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value.Replace("`", "").Replace("*", "").Replace("#", "").Trim()).Take(10).ToList();

    private static string ContentHash(List<(string Rel, string Full)> files)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (rel, full) in files)
        {
            h.AppendData(Encoding.UTF8.GetBytes(rel + "\n"));
            try
            {
                using var s = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                var buf = new byte[65536];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) h.AppendData(buf, 0, n);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return Convert.ToHexString(h.GetHashAndReset())[..32];
    }

    /// <summary>Every file below <paramref name="root"/> (skipping node_modules / .git / build folders and every link).</summary>
    public static IEnumerable<string> Walk(string root, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var d = stack.Pop();
            IEnumerable<FileSystemInfo> list;
            try { list = new DirectoryInfo(d).EnumerateFileSystemInfos().ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var fsi in list)
            {
                if ((fsi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (fsi is DirectoryInfo di) { if (!SkipDirs.Contains(di.Name)) stack.Push(di.FullName); }
                else yield return fsi.FullName;
            }
        }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).Select(d => d.FullName).OrderBy(x => x, StringComparer.Ordinal).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeFiles(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFiles().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).Select(d => d.FullName).OrderBy(x => x, StringComparer.Ordinal).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static JsonElement? ReadJson(string file)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 1024 * 1024) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.Clone();
        }
        catch (Exception) { return null; }
    }

    /// <summary>"SearchFit SEO-1.0.0-v41.zip" -> ("searchfit-seo", "1.0.0"), the pack file-name convention.</summary>
    public static (string Base, string Version) ParsePackName(string file)
    {
        var n = Path.GetFileName(file ?? "");
        if (n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        if (n.EndsWith(".unzipped", StringComparison.OrdinalIgnoreCase)) n = n[..^9];
        var m = System.Text.RegularExpressions.Regex.Match(n, @"^(.*?)-(\d+(?:\.\d+)*)(?:-(?!v\d+$)[A-Za-z][\w.]*)?(?:-v(\d+))?$");
        if (m.Success) return (Frontmatter.Slug(m.Groups[1].Value), m.Groups[2].Value);
        m = System.Text.RegularExpressions.Regex.Match(n, @"^(.*?)-v(\d+)$");
        if (m.Success) return (Frontmatter.Slug(m.Groups[1].Value), "");
        return (Frontmatter.Slug(n), "");
    }

    /// <summary>Compares two dotted versions ("1.2.10" &gt; "1.2.9"); a missing part is 0, non-numbers compare as text.</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var x = (a ?? "").Split('.', '-', '+');
        var y = (b ?? "").Split('.', '-', '+');
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var p = i < x.Length ? x[i] : "0";
            var q = i < y.Length ? y[i] : "0";
            if (int.TryParse(p, out var pi) && int.TryParse(q, out var qi)) { if (pi != qi) return pi.CompareTo(qi); }
            else { var c = string.CompareOrdinal(p, q); if (c != 0) return c; }
        }
        return 0;
    }
}
