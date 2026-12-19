// FX 2026-12-14 (acceptance run 3, heavy-app class): "build me a to-do web app" is a CODE DELIVERABLE AS TEXT. It is written into Vaani's own work folder
// in the person's profile (<data>\work\<yyyyMMdd-HHmm>-<slug>\: result.md + one file per code block), which is Level 2 (a new folder of hers, nothing
// overwritten, nothing executed). RUNNING, installing or launching what was written is a separate Level-3 step that asks the person (run_sandbox /
// open_app), never done here. Paths never leave the work root (the slug and every file name are cleaned and checked).
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Wiring.Actions;

public sealed record WorkFolderResult(string Folder, IReadOnlyList<string> Files);

public static partial class WorkFolder
{
    public const int MaxFiles = 20, MaxFileBytes = 512 * 1024;

    private static readonly Dictionary<string, string> Ext = new(StringComparer.OrdinalIgnoreCase)
    {
        ["html"] = ".html", ["htm"] = ".html", ["css"] = ".css", ["js"] = ".js", ["javascript"] = ".js", ["jsx"] = ".jsx", ["ts"] = ".ts", ["typescript"] = ".ts", ["tsx"] = ".tsx",
        ["json"] = ".json", ["py"] = ".py", ["python"] = ".py", ["cs"] = ".cs", ["csharp"] = ".cs", ["c#"] = ".cs", ["java"] = ".java", ["sql"] = ".sql", ["sh"] = ".sh", ["bash"] = ".sh",
        ["powershell"] = ".ps1", ["ps1"] = ".ps1", ["yaml"] = ".yaml", ["yml"] = ".yml", ["xml"] = ".xml", ["md"] = ".md", ["markdown"] = ".md", ["go"] = ".go", ["php"] = ".php",
        ["rb"] = ".rb", ["ruby"] = ".rb", ["kotlin"] = ".kt", ["swift"] = ".swift", ["c"] = ".c", ["cpp"] = ".cpp", ["c++"] = ".cpp", ["rust"] = ".rs", ["dockerfile"] = ".dockerfile", ["env"] = ".txt",
    };

    [GeneratedRegex(@"```[ \t]*([A-Za-z0-9#+._-]*)[^\n]*\n([\s\S]*?)```")]
    private static partial Regex Fence();

    [GeneratedRegex(@"(?<![\w/\\.-])([A-Za-z0-9_-]{1,40}(?:/[A-Za-z0-9_-]{1,40}){0,3}\.(?:html|css|js|jsx|ts|tsx|json|py|cs|java|sql|sh|ps1|ya?ml|xml|md|go|php|rb|kt|swift|c|cpp|rs))\b")]
    private static partial Regex FileName();

    /// <summary>The code blocks of a deliverable as (relative file name, content). The name comes from the block's first line comment or the line before
    /// the block when it names a file ("index.html", "// app.js", "### server/app.py"), else "file{n}.{ext}" from the language. Pure.</summary>
    public static IReadOnlyList<(string Name, string Content)> CodeFiles(string? deliverable)
    {
        var list = new List<(string, string)>();
        if (string.IsNullOrEmpty(deliverable)) return list;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var n = 0;
        foreach (Match m in Fence().Matches(deliverable))
        {
            if (list.Count >= MaxFiles) break;
            var lang = m.Groups[1].Value;
            var body = m.Groups[2].Value;
            if (body.Trim().Length == 0) continue;
            n++;
            var before = deliverable[..m.Index];
            var lastLine = before.TrimEnd().Split('\n').LastOrDefault() ?? "";
            var firstLine = body.Split('\n').FirstOrDefault() ?? "";
            var name = FileName().Match(firstLine) is { Success: true } a && firstLine.TrimStart().StartsWith("//") | firstLine.TrimStart().StartsWith("#") | firstLine.TrimStart().StartsWith("<!--") | firstLine.TrimStart().StartsWith("/*")
                ? a.Groups[1].Value
                : FileName().Match(lastLine) is { Success: true } b ? b.Groups[1].Value
                : "file" + n + (Ext.TryGetValue(lang, out var e) ? e : ".txt");
            name = SafeRelative(name) ?? ("file" + n + ".txt");
            var unique = name;
            for (var i = 2; !used.Add(unique); i++) unique = Path.ChangeExtension(name, null) + "-" + i + Path.GetExtension(name);
            list.Add((unique, body));
        }
        return list;
    }

    /// <summary>A relative path of 1-4 clean segments (letters, digits, _ - .), no "..", no drive, no leading slash; null otherwise.</summary>
    public static string? SafeRelative(string? name)
    {
        var p = (name ?? "").Replace('\\', '/').Trim().Trim('/');
        if (p.Length == 0 || p.Length > 160) return null;
        var parts = p.Split('/');
        if (parts.Length > 4) return null;
        foreach (var s in parts)
            if (s.Length == 0 || s is "." or ".." || !Regex.IsMatch(s, @"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,59}$")) return null;
        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    /// <summary>"to-do-web-app" from a title (ASCII letters / digits, at most 40 characters; "work" when nothing is left).</summary>
    public static string Slug(string? title)
    {
        var s = Regex.Replace((title ?? "").ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (s.Length > 40) s = s[..40].Trim('-');
        return s.Length == 0 ? "work" : s;
    }

    /// <summary>Writes the deliverable into a NEW folder under <paramref name="root"/>: result.md + the code files. Never overwrites, never runs anything.
    /// Null when there is nothing to save or the folder could not be written.</summary>
    public static WorkFolderResult? Save(string root, string title, string deliverable, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(deliverable)) return null;
        try
        {
            var baseDir = Path.GetFullPath(root);
            var folder = Path.Combine(baseDir, now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Slug(title));
            for (var i = 2; Directory.Exists(folder); i++) folder = folder.TrimEnd() + "-" + i;
            Directory.CreateDirectory(folder);
            var files = new List<string>();
            void Write(string rel, string content)
            {
                var full = Path.GetFullPath(Path.Combine(folder, rel));
                if (!full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || File.Exists(full)) return;
                var bytes = Encoding.UTF8.GetBytes(content);
                if (bytes.Length > MaxFileBytes) return;
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllBytes(full, bytes);
                files.Add(rel);
            }
            Write("result.md", deliverable);
            foreach (var (name, content) in CodeFiles(deliverable)) Write(name, content);
            return new WorkFolderResult(folder, files);
        }
        catch (Exception) { return null; }
    }
}
