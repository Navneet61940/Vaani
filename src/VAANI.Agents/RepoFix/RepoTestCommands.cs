// RF 2026-12-14: the ONLY commands the repo-fix loop may run: the project's own tests, in four fixed shapes. A command is parsed into an argv
// (never a shell line): no shell characters at all, every path argument must resolve INSIDE the granted folder (RepoScope), flags come from a
// short allow-list. Anything else is refused with the allowed shapes, so the model can correct itself.
//   python -m pytest <paths / node ids inside the folder> [-x] [-q] [-v] [-s] [-k EXPR] [--tb=short|line|no|long] [-rN|-ra] [--maxfail=N] [--no-header]
//   python -m unittest <dotted.modules | paths inside the folder> [-v] [-q] [-f]
//   dotnet test [<project / solution / folder inside>] [--filter EXPR]          (Vaani adds --no-restore: no package download)
//   npm test
// python -m pytest also gets "-p no:cacheprovider" (no .pytest_cache in the person's folder).
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Agents.RepoFix;

public enum TestRunnerKind { Pytest, Unittest, DotnetTest, NpmTest }

/// <summary>A parsed, allowed test command. <see cref="Tool"/> = the bare tool name (python / dotnet / npm), <see cref="Args"/> = its argv.</summary>
public sealed record RepoTestCommand(TestRunnerKind Kind, string Tool, IReadOnlyList<string> Args)
{
    /// <summary>The command as shown to the person: "python -m pytest tests/test_x.py -x -q -p no:cacheprovider".</summary>
    public string Display => Tool + " " + string.Join(" ", Args.Select(a => a.Length == 0 || a.Any(char.IsWhiteSpace) ? "\"" + a + "\"" : a));
}

public sealed record RepoTestParse(RepoTestCommand? Command, string? Refusal)
{
    public bool Ok => Command is not null;
}

public static partial class RepoTestCommands
{
    public const string AllowedShapes = "python -m pytest <test files or node ids> [-x -q -k EXPR] | python -m unittest <test modules> | dotnet test [project] [--filter EXPR] | npm test";

    private static readonly HashSet<string> PytestFlags = new(StringComparer.Ordinal)
        { "-x", "-q", "-qq", "-v", "-vv", "-s", "-rN", "-ra", "-rA", "-rf", "--tb=short", "--tb=line", "--tb=no", "--tb=long", "--tb=native", "--no-header", "-l", "--showlocals", "--disable-warnings" };

    private static readonly HashSet<string> UnittestFlags = new(StringComparer.Ordinal) { "-v", "-q", "-f", "-b" };

    private const string ShellChars = "&|;<>^`$%!\r\n\0*?";

    [GeneratedRegex(@"^[A-Za-z0-9_ ()\.\-\[\]]{1,120}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeywordExpr();

    [GeneratedRegex(@"^[A-Za-z0-9_\.\-\[\]:,= ]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex NodeSuffix();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex DottedModule();

    [GeneratedRegex(@"^[A-Za-z0-9_\.=!&|~ ()\-]{1,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex DotnetFilter();

    [GeneratedRegex(@"^--maxfail=([1-9][0-9]?)$", RegexOptions.CultureInvariant)]
    private static partial Regex MaxFail();

    /// <summary>Parses <paramref name="command"/> against the allowed shapes for <paramref name="scope"/>. Never throws.</summary>
    public static RepoTestParse Parse(string? command, RepoScope scope)
    {
        var c = (command ?? "").Trim();
        if (c.Length == 0) return Refuse("no command was given");
        if (c.Length > 500) return Refuse("the command is too long");
        foreach (var ch in c)
            if (ShellChars.IndexOf(ch) >= 0) return Refuse($"the character '{(ch == '\n' ? "\\n" : ch.ToString())}' is not allowed (no shell: one plain test command only)");
        var tokens = Tokenize(c, out var bad);
        if (bad is not null) return Refuse(bad);
        if (tokens.Count == 0) return Refuse("no command was given");
        var tool = tokens[0].ToLowerInvariant();
        if (tool.EndsWith(".exe", StringComparison.Ordinal)) tool = tool[..^4];
        switch (tool)
        {
            case "python" or "python3" or "py":
                if (tokens.Count < 3 || tokens[1] != "-m") return Refuse("python must be run as 'python -m pytest ...' or 'python -m unittest ...'");
                return tokens[2] switch
                {
                    "pytest" => Pytest(tokens.Skip(3).ToList(), scope),
                    "unittest" => Unittest(tokens.Skip(3).ToList(), scope),
                    _ => Refuse($"'python -m {tokens[2]}' is not a test runner I may use"),
                };
            case "pytest":
                return Pytest(tokens.Skip(1).ToList(), scope);
            case "dotnet":
                if (tokens.Count < 2 || !string.Equals(tokens[1], "test", StringComparison.Ordinal)) return Refuse("only 'dotnet test' is allowed");
                return Dotnet(tokens.Skip(2).ToList(), scope);
            case "npm":
                if (tokens.Count == 2 && tokens[1] == "test") return new(new RepoTestCommand(TestRunnerKind.NpmTest, "npm", new[] { "test" }), null);
                return Refuse("only 'npm test' (with nothing after it) is allowed");
            default:
                return Refuse($"'{Clip(tokens[0])}' is not an allowed test command");
        }
    }

    private static RepoTestParse Pytest(List<string> rest, RepoScope scope)
    {
        var args = new List<string> { "-m", "pytest" };
        var paths = 0;
        for (var i = 0; i < rest.Count; i++)
        {
            var t = rest[i];
            if (t == "-k")
            {
                if (i + 1 >= rest.Count || !KeywordExpr().IsMatch(rest[i + 1])) return Refuse("-k needs a simple test-name expression (letters, digits, _, and / or / not, brackets)");
                args.Add("-k"); args.Add(rest[++i]);
                continue;
            }
            if (t.StartsWith('-'))
            {
                if (PytestFlags.Contains(t) || MaxFail().IsMatch(t)) { args.Add(t); continue; }
                return Refuse($"the pytest option '{Clip(t)}' is not allowed (allowed: {string.Join(" ", PytestFlags)} -k EXPR --maxfail=N)");
            }
            var why = CheckPathArg(t, scope, allowNodeId: true);
            if (why is not null) return Refuse(why);
            args.Add(t.Replace('\\', '/'));
            paths++;
        }
        if (paths == 0) return Refuse("name the test file(s) to run (a path filter), e.g. python -m pytest tests/test_x.py -x -q");
        args.Add("-p"); args.Add("no:cacheprovider");
        return new(new RepoTestCommand(TestRunnerKind.Pytest, "python", args), null);
    }

    private static RepoTestParse Unittest(List<string> rest, RepoScope scope)
    {
        var args = new List<string> { "-m", "unittest" };
        var targets = 0;
        foreach (var t in rest)
        {
            if (t.StartsWith('-'))
            {
                if (UnittestFlags.Contains(t)) { args.Add(t); continue; }
                return Refuse($"the unittest option '{Clip(t)}' is not allowed (allowed: -v -q -f -b)");
            }
            if (DottedModule().IsMatch(t) && !t.EndsWith(".py", StringComparison.OrdinalIgnoreCase)) { args.Add(t); targets++; continue; }
            var why = CheckPathArg(t, scope, allowNodeId: false);
            if (why is not null) return Refuse(why);
            args.Add(t.Replace('\\', '/'));
            targets++;
        }
        if (targets == 0) return Refuse("name the test module(s) to run, e.g. python -m unittest tests.test_x");
        return new(new RepoTestCommand(TestRunnerKind.Unittest, "python", args), null);
    }

    private static RepoTestParse Dotnet(List<string> rest, RepoScope scope)
    {
        var args = new List<string> { "test" };
        var target = false;
        for (var i = 0; i < rest.Count; i++)
        {
            var t = rest[i];
            if (t == "--filter")
            {
                if (i + 1 >= rest.Count || !DotnetFilter().IsMatch(rest[i + 1])) return Refuse("--filter needs a simple filter expression");
                args.Add("--filter"); args.Add(rest[++i]);
                continue;
            }
            if (t is "--no-build" or "--nologo") { args.Add(t); continue; }
            if (t.StartsWith('-')) return Refuse($"the dotnet test option '{Clip(t)}' is not allowed (allowed: [project] --filter EXPR --no-build --nologo)");
            if (target) return Refuse("name at most one project / solution");
            var p = scope.Resolve(t, directory: Directory.Exists(Path.Combine(scope.Root, t)));
            if (!p.Ok) return Refuse($"'{Clip(t)}': {p.Reason}");
            args.Add(p.Relative);
            target = true;
        }
        args.Add("--no-restore");
        return new(new RepoTestCommand(TestRunnerKind.DotnetTest, "dotnet", args), null);
    }

    /// <summary>A test path ("tests/test_x.py", "tests/test_x.py::TestA::test_b", "tests") must exist inside the folder.</summary>
    private static string? CheckPathArg(string t, RepoScope scope, bool allowNodeId)
    {
        var path = t;
        if (allowNodeId)
        {
            var cut = t.IndexOf("::", StringComparison.Ordinal);
            if (cut >= 0)
            {
                path = t[..cut];
                var suffix = t[(cut + 2)..];
                if (!NodeSuffix().IsMatch(suffix)) return $"'{Clip(t)}' is not a plain test id";
            }
        }
        if (path.Length == 0) return "an empty path";
        var isDir = Directory.Exists(Path.Combine(scope.Root, path.Replace('/', Path.DirectorySeparatorChar)));
        var r = scope.Resolve(path, directory: isDir);
        if (!r.Ok) return $"the test path '{Clip(path)}': {r.Reason}";
        return null;
    }

    /// <summary>Splits on spaces; double or single quotes group (no escapes). An unbalanced quote is refused.</summary>
    public static List<string> Tokenize(string s, out string? bad)
    {
        bad = null;
        var list = new List<string>();
        var sb = new StringBuilder();
        char? quote = null;
        var any = false;
        foreach (var ch in s)
        {
            if (quote is { } q)
            {
                if (ch == q) { quote = null; continue; }
                sb.Append(ch);
                continue;
            }
            if (ch is '"' or '\'') { quote = ch; any = true; continue; }
            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0 || any) { list.Add(sb.ToString()); sb.Clear(); any = false; }
                continue;
            }
            sb.Append(ch);
        }
        if (quote is not null) { bad = "a quote is not closed"; return new List<string>(); }
        if (sb.Length > 0 || any) list.Add(sb.ToString());
        return list;
    }

    private static string Clip(string s) => s.Length <= 60 ? s : s[..60] + "...";

    private static RepoTestParse Refuse(string why) => new(null, why + ". Allowed: " + AllowedShapes);
}
