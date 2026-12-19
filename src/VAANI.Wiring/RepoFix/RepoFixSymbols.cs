// RF2 2026-12-14: the names a task text talks about (functions, classes, dotted names, file names): the loop shows them to the model and searches the
// best ones BEFORE the first step (no step used), so the first look is at the code the task names instead of a walk through folders.
using System.Text.RegularExpressions;

namespace VAANI.Wiring.RepoFix;

public static partial class RepoFixSymbols
{
    [GeneratedRegex(@"`([^`\r\n]{2,80})`", RegexOptions.CultureInvariant)]
    private static partial Regex Backticked();

    [GeneratedRegex(@"\b([A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Dotted();

    [GeneratedRegex(@"\b([A-Za-z_][A-Za-z0-9_]{2,})\(", RegexOptions.CultureInvariant)]   // "wait()" yes, prose "seconds (30)" no
    private static partial Regex Called();

    [GeneratedRegex(@"\b([A-Z][a-z0-9]+(?:[A-Z][A-Za-z0-9]*)+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Camel();

    [GeneratedRegex(@"\b([a-z][a-z0-9]*(?:_[a-z0-9]+)+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Snake();

    [GeneratedRegex(@"\b([A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex UpperSnake();

    [GeneratedRegex(@"\b([\w/\\.-]+\.(?:py|pyx|js|ts|tsx|cs|go|rs|java|rb|c|h|cpp))\b", RegexOptions.CultureInvariant)]
    private static partial Regex FileName();

    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "print", "len", "str", "int", "float", "list", "dict", "set", "tuple", "range", "type", "isinstance", "super", "self", "None", "True", "False",
        "return", "import", "from", "assert", "raise", "lambda", "def", "class", "object", "repr", "format", "open", "sorted", "sum", "min", "max",
        "numpy", "np", "pd", "plt", "os", "sys", "e.g", "i.e", "etc", "www", "http", "https", "github", "com", "org", "the", "this", "that",
        "Traceback", "TypeError", "ValueError", "KeyError", "AttributeError", "IndexError", "RuntimeError", "Exception", "Python", "Expected", "Actual",
    };

    /// <summary>Up to <paramref name="max"/> distinct names, most specific first (named in backticks / called / CamelCase / snake_case / dotted).</summary>
    public static IReadOnlyList<string> FromTask(string? task, int max = 8)
    {
        var t = task ?? "";
        var scored = new Dictionary<string, (int Score, int First)>(StringComparer.Ordinal);
        void Add(string raw, int score, int at)
        {
            var s = raw.Trim().Trim('(', ')', '.', ',', ':', ';', '"', '\'');
            if (s.Length < 3 || s.Length > 80 || Common.Contains(s) || s.All(char.IsDigit)) return;
            if (s.Contains(' ') || s.Contains("://", StringComparison.Ordinal)) return;
            if (scored.TryGetValue(s, out var have)) scored[s] = (Math.Max(have.Score, score) + 1, Math.Min(have.First, at));
            else scored[s] = (score, at);
        }
        foreach (Match m in Backticked().Matches(t))
        {
            var inner = m.Groups[1].Value;
            var call = Regex.Match(inner, @"^([A-Za-z_][\w\.]*)\s*\(");
            Add(call.Success ? call.Groups[1].Value : inner, 6, m.Index);
        }
        foreach (Match m in FileName().Matches(t)) Add(m.Groups[1].Value.Replace('\\', '/'), 5, m.Index);
        foreach (Match m in Called().Matches(t)) Add(m.Groups[1].Value, 5, m.Index);
        foreach (Match m in Camel().Matches(t)) Add(m.Groups[1].Value, 4, m.Index);
        foreach (Match m in Snake().Matches(t)) Add(m.Groups[1].Value, 4, m.Index);
        foreach (Match m in UpperSnake().Matches(t)) Add(m.Groups[1].Value, 4, m.Index);
        foreach (Match m in Dotted().Matches(t))
        {
            var v = m.Groups[1].Value;
            if (Regex.IsMatch(v, @"\.(py|js|ts|cs|md|txt|rst|html|json|toml|cfg|ini)$")) continue;   // a file name, found above
            Add(v, 3, m.Index);
        }
        return scored.OrderByDescending(kv => kv.Value.Score).ThenBy(kv => kv.Value.First).Select(kv => kv.Key).Take(max).ToList();
    }

    /// <summary>The name to search for in code: the last segment of a dotted name ("a.b.Foo" -> "Foo"), a file name stays as it is.</summary>
    public static string SearchTerm(string symbol)
    {
        if (FileName().IsMatch(symbol)) return Path.GetFileName(symbol.Replace('/', Path.DirectorySeparatorChar));
        var i = symbol.LastIndexOf('.');
        return i >= 0 && i < symbol.Length - 1 ? symbol[(i + 1)..] : symbol;
    }

    public static bool IsFileName(string symbol) => FileName().IsMatch(symbol);
}
