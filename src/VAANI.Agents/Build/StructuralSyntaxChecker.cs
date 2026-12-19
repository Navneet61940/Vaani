using System.Text;

namespace VAANI.Agents.Build;

/// <summary>
/// STRUCTURAL CHECK, NOT A FULL PARSE. Verifies balanced brackets, closed strings/comments/template literals
/// (JS), balanced braces (CSS) and balanced non-void tags (HTML). It cannot find type errors, undefined names or
/// most grammar errors; a pass means "structurally sane", nothing more.
/// </summary>
public static class StructuralSyntaxChecker
{
    public const string Label = "structural check, not a full parse";

    public static IReadOnlyList<string> CheckByExtension(string fileName, string content)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".js" or ".mjs" or ".cjs" => CheckJs(content),
            ".css" => CheckCss(content),
            ".html" or ".htm" => CheckHtml(content),
            _ => new[] { $"No structural checker for '{ext}' files." }
        };
    }

    public static bool Supports(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".js" or ".mjs" or ".cjs" or ".css" or ".html" or ".htm";

    private static int LineOf(string s, int idx)
    {
        int line = 1;
        for (int i = 0; i < idx && i < s.Length; i++) if (s[i] == '\n') line++;
        return line;
    }

    private static string Close(char open) => open switch { '(' => ")", '[' => "]", '{' => "}", _ => "?" };

    public static IReadOnlyList<string> CheckJs(string src)
    {
        var issues = new List<string>();
        var stack = new Stack<(char ch, int pos)>();
        // Template literal nesting: a '${' pushes a marker so the matching '}' returns to template text.
        var templateDepths = new Stack<int>();
        char prevSig = '\0';
        string prevWord = "";
        int i = 0, n = src.Length;

        void ScanTemplate(ref int idx)
        {
            // idx is just past the opening backtick or past a closing '}' of ${...}
            while (idx < n)
            {
                char c = src[idx];
                if (c == '\\') { idx += 2; continue; }
                if (c == '`') { idx++; prevSig = '`'; return; }
                if (c == '$' && idx + 1 < n && src[idx + 1] == '{')
                {
                    stack.Push(('$', idx));
                    templateDepths.Push(stack.Count);
                    idx += 2;
                    prevSig = '{';
                    return; // resume normal scanning; matching '}' re-enters template
                }
                idx++;
            }
            issues.Add($"Unterminated template literal (opened before end of file).");
        }

        while (i < n)
        {
            char c = src[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < n && src[i + 1] == '/') { while (i < n && src[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < n && src[i + 1] == '*')
            {
                int end = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) { issues.Add($"Unterminated block comment at line {LineOf(src, i)}."); return issues; }
                i = end + 2; continue;
            }
            if (c == '"' || c == '\'')
            {
                int start = i; i++;
                while (i < n && src[i] != c && src[i] != '\n') { if (src[i] == '\\') i++; i++; }
                if (i >= n || src[i] != c) { issues.Add($"Unterminated string literal at line {LineOf(src, start)}."); while (i < n && src[i] != '\n') i++; continue; }
                i++; prevSig = c; prevWord = ""; continue;
            }
            if (c == '`') { i++; ScanTemplate(ref i); prevWord = ""; continue; }
            if (c == '/')
            {
                bool regexAllowed = prevSig == '\0' || "(,=:[!&|?{};+-*%<>~^".IndexOf(prevSig) >= 0
                    || prevWord is "return" or "typeof" or "case" or "in" or "of" or "delete" or "void" or "throw" or "new";
                if (regexAllowed)
                {
                    int start = i; i++; bool inClass = false;
                    while (i < n && src[i] != '\n')
                    {
                        if (src[i] == '\\') { i += 2; continue; }
                        if (src[i] == '[') inClass = true;
                        else if (src[i] == ']') inClass = false;
                        else if (src[i] == '/' && !inClass) break;
                        i++;
                    }
                    if (i >= n || src[i] != '/') { issues.Add($"Unterminated regular expression at line {LineOf(src, start)}."); continue; }
                    i++;
                    while (i < n && char.IsLetter(src[i])) i++;
                    prevSig = '/'; prevWord = ""; continue;
                }
                prevSig = c; prevWord = ""; i++; continue;
            }
            if (c is '(' or '[' or '{') { stack.Push((c, i)); prevSig = c; prevWord = ""; i++; continue; }
            if (c is ')' or ']' or '}')
            {
                if (c == '}' && stack.Count > 0 && stack.Peek().ch == '$' && templateDepths.Count > 0 && templateDepths.Peek() == stack.Count)
                {
                    stack.Pop(); templateDepths.Pop(); i++;
                    ScanTemplate(ref i); prevWord = ""; continue;
                }
                if (stack.Count == 0) { issues.Add($"Unmatched '{c}' at line {LineOf(src, i)}."); }
                else
                {
                    var (o, pos) = stack.Pop();
                    if (Close(o) != c.ToString())
                        issues.Add($"Mismatched '{c}' at line {LineOf(src, i)} (opened '{o}' at line {LineOf(src, pos)}).");
                }
                prevSig = c; prevWord = ""; i++; continue;
            }
            if (char.IsLetterOrDigit(c) || c == '_' || c == '$')
            {
                int s = i; while (i < n && (char.IsLetterOrDigit(src[i]) || src[i] == '_' || src[i] == '$')) i++;
                prevWord = src[s..i]; prevSig = 'a'; continue;
            }
            prevSig = c; prevWord = ""; i++;
        }
        while (stack.Count > 0)
        {
            var (o, pos) = stack.Pop();
            if (o == '$') issues.Add($"Unclosed template expression '${{' at line {LineOf(src, pos)}.");
            else issues.Add($"Unclosed '{o}' opened at line {LineOf(src, pos)}.");
        }
        return issues;
    }

    public static IReadOnlyList<string> CheckCss(string src)
    {
        var issues = new List<string>();
        var stack = new Stack<(char ch, int pos)>();
        for (int i = 0; i < src.Length; i++)
        {
            char c = src[i];
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '*')
            {
                int end = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) { issues.Add($"Unterminated comment at line {LineOf(src, i)}."); return issues; }
                i = end + 1; continue;
            }
            if (c == '"' || c == '\'')
            {
                int start = i; i++;
                while (i < src.Length && src[i] != c && src[i] != '\n') { if (src[i] == '\\') i++; i++; }
                if (i >= src.Length || src[i] != c) issues.Add($"Unterminated string at line {LineOf(src, start)}.");
                continue;
            }
            if (c is '{' or '(' or '[') stack.Push((c, i));
            else if (c is '}' or ')' or ']')
            {
                if (stack.Count == 0) issues.Add($"Unmatched '{c}' at line {LineOf(src, i)}.");
                else { var (o, p) = stack.Pop(); if (Close(o) != c.ToString()) issues.Add($"Mismatched '{c}' at line {LineOf(src, i)} (opened '{o}' at line {LineOf(src, p)})."); }
            }
        }
        while (stack.Count > 0) { var (o, p) = stack.Pop(); issues.Add($"Unclosed '{o}' opened at line {LineOf(src, p)}."); }
        return issues;
    }

    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
    { "area","base","br","col","embed","hr","img","input","link","meta","param","source","track","wbr" };

    private static readonly HashSet<string> OptionalClose = new() { "p", "li", "dt", "dd", "tr", "td", "th", "thead", "tbody", "tfoot", "option", "colgroup", "html", "body", "head" };

    public static IReadOnlyList<string> CheckHtml(string src)
    {
        var issues = new List<string>();
        var stack = new Stack<(string name, int pos)>();
        int i = 0, n = src.Length;
        while (i < n)
        {
            int lt = src.IndexOf('<', i);
            if (lt < 0) break;
            if (string.CompareOrdinal(src, lt, "<!--", 0, 4) == 0)
            {
                int end = src.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                if (end < 0) { issues.Add($"Unterminated comment at line {LineOf(src, lt)}."); return issues; }
                i = end + 3; continue;
            }
            if (lt + 1 < n && (src[lt + 1] == '!' || src[lt + 1] == '?')) { int g = src.IndexOf('>', lt); if (g < 0) { issues.Add($"Unterminated declaration at line {LineOf(src, lt)}."); return issues; } i = g + 1; continue; }
            bool closing = lt + 1 < n && src[lt + 1] == '/';
            int p = lt + (closing ? 2 : 1);
            int ns = p;
            while (p < n && (char.IsLetterOrDigit(src[p]) || src[p] == '-' || src[p] == ':')) p++;
            if (p == ns) { i = lt + 1; continue; } // a lone '<' in text
            var name = src[ns..p].ToLowerInvariant();
            // find end of tag honouring quoted attribute values
            int q = p; char quote = '\0';
            while (q < n)
            {
                char c = src[q];
                if (quote != '\0') { if (c == quote) quote = '\0'; }
                else if (c == '"' || c == '\'') quote = c;
                else if (c == '>') break;
                q++;
            }
            if (q >= n) { issues.Add($"Unterminated <{name}> tag at line {LineOf(src, lt)}."); return issues; }
            bool selfClose = src[q - 1] == '/';
            i = q + 1;
            if (closing)
            {
                if (stack.Count == 0) { issues.Add($"Unexpected </{name}> at line {LineOf(src, lt)}."); continue; }
                if (stack.Peek().name == name) { stack.Pop(); continue; }
                if (stack.Any(s => s.name == name))
                {
                    while (stack.Peek().name != name) { var u = stack.Pop(); if (!OptionalClose.Contains(u.name)) issues.Add($"<{u.name}> opened at line {LineOf(src, u.pos)} is not closed before </{name}> at line {LineOf(src, lt)}."); }
                    stack.Pop();
                }
                else issues.Add($"Unexpected </{name}> at line {LineOf(src, lt)}.");
                continue;
            }
            if (VoidTags.Contains(name) || selfClose) continue;
            if (name is "script" or "style")
            {
                int end = src.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                if (end < 0) { issues.Add($"<{name}> opened at line {LineOf(src, lt)} is never closed."); return issues; }
                i = end; // the closing tag is then processed normally
            }
            stack.Push((name, lt));
        }
        // <p>, <li> etc. may legally omit end tags; only report the structural elements that matter.
        foreach (var (name, pos) in stack.Reverse())
            if (!OptionalClose.Contains(name)) issues.Add($"<{name}> opened at line {LineOf(src, pos)} is never closed.");
        return issues;
    }
}
