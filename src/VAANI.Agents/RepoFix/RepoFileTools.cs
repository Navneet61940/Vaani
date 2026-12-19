// RF 2026-12-14: the READ tools of the repo-fix loop (list_dir, read_file, search_text). Every path goes through RepoScope; every output is bounded
// (entries, lines, characters, files scanned, time) so one observation never fills the 8,192-token window. Links (junctions / symbolic links) are
// never followed while listing or searching. The text returned is the folder's DATA: the loop fences it, it never becomes an instruction.
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Agents.RepoFix;

/// <summary>One tool answer: <see cref="Ok"/> false = a refusal or an error (the text says why, in plain English for the model).</summary>
public sealed record RepoToolOutput(bool Ok, string Text);

public sealed class RepoFileTools
{
    public const int MaxListEntries = 200;
    public const int MaxReadLines = 500;   // owner 2026-12-15: 500 lines a page; the character cap below (what fits the 8,192-token window) still applies
    public const int MaxReadChars = 9_000;
    public const int MaxLineChars = 400;
    public const int MaxSearchHits = 40;
    public const int MaxSearchLineChars = 160;
    public const int MaxSearchFiles = 25_000;
    public static readonly TimeSpan SearchBudget = TimeSpan.FromSeconds(10);

    private readonly RepoScope _scope;

    public RepoFileTools(RepoScope scope) => _scope = scope ?? throw new ArgumentNullException(nameof(scope));

    public RepoScope Scope => _scope;

    // ------------------------------------------------------------------ list_dir

    public RepoToolOutput ListDir(string? path)
    {
        var p = _scope.Resolve(path, directory: true);
        if (!p.Ok) return new(false, $"list_dir {p.Relative}: {p.Reason}");
        var sb = new StringBuilder();
        sb.Append("Folder ").Append(p.Relative).Append(":\n");
        var n = 0;
        var more = 0;
        try
        {
            var dirs = new DirectoryInfo(p.Full).EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var d in dirs)
            {
                if (RepoScope.ProtectedNames.Contains(d.Name, StringComparer.OrdinalIgnoreCase)) continue;
                if (n >= MaxListEntries) { more++; continue; }
                var link = d.Attributes.HasFlag(FileAttributes.ReparsePoint) ? " (link, not followed)" : "";
                sb.Append(d.Name).Append('/').Append(link).Append('\n');
                n++;
            }
            foreach (var f in new DirectoryInfo(p.Full).EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (n >= MaxListEntries) { more++; continue; }
                sb.Append(f.Name).Append("  (").Append(SizeText(f.Length)).Append(")\n");
                n++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(false, $"list_dir {p.Relative}: cannot be read ({ex.GetType().Name})"); }
        if (n == 0) sb.Append("(empty)\n");
        if (more > 0) sb.Append($"... and {more} more entries (not shown)\n");
        return new(true, sb.ToString().TrimEnd());
    }

    private static string SizeText(long b) => b < 1024 ? b + " B" : b < 1024 * 1024 ? (b / 1024) + " KB" : (b / (1024 * 1024)) + " MB";

    // ------------------------------------------------------------------ read_file

    /// <summary>Lines <paramref name="start"/>..<paramref name="end"/> (1-based, inclusive) with "N| " prefixes, at most 150 lines / 9,000 chars.</summary>
    public RepoToolOutput ReadFile(string? path, int? start, int? end)
    {
        var p = _scope.Resolve(path);
        if (!p.Ok) return new(false, $"read_file {p.Relative}: {p.Reason}");
        string text;
        try { text = ReadText(p.Full); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException) { return new(false, $"read_file {p.Relative}: cannot be read as text ({ex.GetType().Name})"); }
        var lines = SplitLines(text);
        var total = lines.Count;
        if (total == 0) return new(true, $"File {p.Relative} is empty.");
        var s = Math.Max(1, start ?? 1);
        if (s > total) return new(false, $"read_file {p.Relative}: the file has only {total} lines");
        var e = end is { } en && en >= s ? Math.Min(en, total) : Math.Min(total, s + MaxReadLines - 1);
        if (e - s + 1 > MaxReadLines) e = s + MaxReadLines - 1;
        var sb = new StringBuilder();
        sb.Append($"File {p.Relative}, lines {s}-{{END}} of {total}:\n");
        var last = s - 1;
        for (var i = s; i <= e; i++)
        {
            var line = lines[i - 1];
            if (line.Length > MaxLineChars) line = line[..MaxLineChars] + " [line cut]";
            if (sb.Length + line.Length + 8 > MaxReadChars) break;
            sb.Append(i).Append("| ").Append(line).Append('\n');
            last = i;
        }
        var outText = sb.ToString().Replace("{END}", last.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (last < total) outText += $"(more: read_file start {last + 1})";
        return new(true, outText.TrimEnd());
    }

    // ------------------------------------------------------------------ RF2 2026-12-14: long files get an outline first

    /// <summary>A file longer than this, read WITHOUT a start line, answers with its outline (defs / classes with line numbers) instead of its first lines.</summary>
    public const int OutlineAboveLines = 250;
    public const int MaxOutlineEntries = 120;

    private static readonly Regex OutlineLine = new(
        @"^\s*((async\s+)?def\s+\w+|class\s+\w+|(export\s+)?(default\s+)?(async\s+)?function\s*\*?\s*\w+|func\s+(\([^)]*\)\s*)?\w+|(pub\s+)?fn\s+\w+|(public|private|protected|internal)\s+[^=;]*\(|interface\s+\w+|struct\s+\w+|enum\s+\w+)",
        RegexOptions.CultureInvariant);

    /// <summary>Number of lines of a text file inside the folder, or null when it cannot be read.</summary>
    public int? LineCount(string? path)
    {
        var p = _scope.Resolve(path);
        if (!p.Ok) return null;
        try { return SplitLines(ReadText(p.Full)).Count; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException) { return null; }
    }

    /// <summary>The definitions of a file with their line numbers (up to 120): where to read a NARROW range.</summary>
    public RepoToolOutput Outline(string? path)
    {
        var p = _scope.Resolve(path);
        if (!p.Ok) return new(false, $"read_file {p.Relative}: {p.Reason}");
        List<string> lines;
        try { lines = SplitLines(ReadText(p.Full)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException) { return new(false, $"read_file {p.Relative}: cannot be read as text ({ex.GetType().Name})"); }
        var sb = new StringBuilder();
        sb.Append($"File {p.Relative} has {lines.Count} lines: too long to read at once. Its outline (line| definition):\n");
        var n = 0; var more = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (!OutlineLine.IsMatch(lines[i])) continue;
            if (n >= MaxOutlineEntries) { more++; continue; }
            var l = lines[i].TrimEnd();
            if (l.Length > 140) l = l[..140] + " ...";
            sb.Append(i + 1).Append("| ").Append(l).Append('\n');
            n++;
        }
        if (n == 0) sb.Append("(no definitions found)\n");
        if (more > 0) sb.Append($"... {more} more definitions (use search_text)\n");
        sb.Append("Now read a NARROW range around the part you need: read_file with start and end (at most 150 lines).");
        return new(true, sb.ToString());
    }

    /// <summary>Reads a text file as UTF-8 (BOM removed). Invalid UTF-8 throws DecoderFallbackException.</summary>
    public static string ReadText(string full)
    {
        var bytes = File.ReadAllBytes(full);
        return Strict.GetString(bytes, Bom(bytes), bytes.Length - Bom(bytes));
    }

    /// <summary>UTF-8 that refuses invalid bytes (a Latin-1 file is not silently changed).</summary>
    public static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static int Bom(byte[] b) => b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? 3 : 0;

    /// <summary>Splits on \r\n, \n or \r (the line terminators are not kept).</summary>
    public static List<string> SplitLines(string text)
    {
        var list = new List<string>();
        if (text.Length == 0) return list;
        var sr = new StringReader(text);
        while (sr.ReadLine() is { } l) list.Add(l);
        return list;
    }

    // ------------------------------------------------------------------ search_text

    /// <summary>Lines that contain <paramref name="pattern"/> (literal, case-sensitive; or a .NET regex with a 200 ms match timeout), under
    /// <paramref name="path"/>, in files whose name matches <paramref name="glob"/> (e.g. "*.py"). Bounded: 40 hits, 25,000 files, 10 s.</summary>
    public RepoToolOutput Search(string? pattern, string? path = null, string? glob = null, bool regex = false, bool ignoreCase = false)
    {
        if (string.IsNullOrEmpty(pattern)) return new(false, "search_text: the pattern is empty");
        if (pattern.Length > 300) return new(false, "search_text: the pattern is too long (300 characters at most)");
        Regex? rx = null;
        if (regex)
        {
            try { rx = new Regex(pattern, (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)); }
            catch (ArgumentException ex) { return new(false, "search_text: not a valid regex (" + ex.Message.Split('\n')[0] + ")"); }
        }
        var start = _scope.Resolve(path, directory: true);
        if (!start.Ok)
        {
            // a single file is searched too
            var asFile = _scope.Resolve(path);
            if (!asFile.Ok) return new(false, $"search_text {start.Relative}: {start.Reason}");
            start = asFile;
        }
        Regex? globRx = null;
        if (!string.IsNullOrWhiteSpace(glob))
        {
            var g = glob.Trim();
            if (g.Length > 60 || g.IndexOfAny(new[] { '/', '\\' }) >= 0) return new(false, "search_text: glob is a file-name pattern like *.py (no folders)");
            globRx = new Regex("^" + Regex.Escape(g).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        var cmp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var hits = new List<string>();
        var files = 0; var matchedFiles = 0; var extra = 0; var skippedBig = 0;
        var timedOut = false;
        var sw = Stopwatch.StartNew();
        foreach (var file in Files(start.Full, File.Exists(start.Full)))
        {
            if (sw.Elapsed > SearchBudget || files >= MaxSearchFiles) { timedOut = true; break; }
            if (globRx is not null && !globRx.IsMatch(Path.GetFileName(file))) continue;
            files++;
            try
            {
                var fi = new FileInfo(file);
                if (fi.Length > RepoScope.MaxFileBytes) { skippedBig++; continue; }
                var bytes = File.ReadAllBytes(file);
                if (RepoScope.IsBinary(bytes.AsSpan(0, Math.Min(bytes.Length, 8000)))) continue;
                var text = Encoding.UTF8.GetString(bytes);
                if (rx is null ? text.IndexOf(pattern, cmp) < 0 : !rx.IsMatch(text)) continue;
                matchedFiles++;
                var lines = SplitLines(text);
                for (var i = 0; i < lines.Count; i++)
                {
                    var l = lines[i];
                    var m = rx is null ? l.Contains(pattern, cmp) : rx.IsMatch(l);
                    if (!m) continue;
                    if (hits.Count >= MaxSearchHits) { extra++; continue; }
                    var shown = l.Trim();
                    if (shown.Length > MaxSearchLineChars) shown = shown[..MaxSearchLineChars] + " [cut]";
                    hits.Add($"{_scope.Rel(file)}:{i + 1}: {shown}");
                }
            }
            catch (RegexMatchTimeoutException) { continue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
        }
        var sb = new StringBuilder();
        sb.Append($"search_text \"{Clip(pattern, 80)}\"{(start.Relative != "." ? " in " + start.Relative : "")}{(globRx is not null ? " (" + glob!.Trim() + ")" : "")}: ");
        sb.Append(hits.Count + extra).Append(" matching lines in ").Append(matchedFiles).Append(" files (").Append(files).Append(" files searched)\n");
        foreach (var h in hits) sb.Append(h).Append('\n');
        if (extra > 0) sb.Append($"... {extra} more matching lines not shown: narrow the pattern or the path\n");
        if (skippedBig > 0) sb.Append($"({skippedBig} files over 1 MB skipped)\n");
        if (timedOut) sb.Append("(search stopped early at its time / file limit: narrow the path)\n");
        return new(true, sb.ToString().TrimEnd());
    }

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n] + "...";

    /// <summary>Every file below <paramref name="root"/>, skipping protected / noise folders and NEVER following a link.</summary>
    private static IEnumerable<string> Files(string root, bool single)
    {
        if (single) { yield return root; yield break; }
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var subdirs = new List<string>();
            foreach (var e in entries)
            {
                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;   // a junction / symlink is never followed
                if (e is DirectoryInfo d)
                {
                    if (RepoScope.ProtectedNames.Contains(d.Name, StringComparer.OrdinalIgnoreCase) || RepoScope.SkippedNames.Contains(d.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    subdirs.Add(d.FullName);
                }
                else yield return e.FullName;
            }
            for (var i = subdirs.Count - 1; i >= 0; i--) stack.Push(subdirs[i]);
        }
    }
}
