// The hardened command builder: atlas variant + the person's argument values -> a process start plan. NO shell string is ever built from a
// value. Per-shell escaping rules (docs/OS_ATLAS.md "Executor"):
//   none / shortcuts_app  direct process start; each argv element is one ProcessStartInfo.ArgumentList entry (the runtime quotes it)
//   powershell            powershell.exe -NoProfile -NonInteractive -EncodedCommand <script>; the script holds ONLY the atlas's literal tokens;
//                         a path / string value is referenced as $env:VAANI_ARG_<NAME> and handed over in the child's environment, so it is
//                         never parsed as code; int / bool / enum values are validated first and written as literals
//   cmd                   cmd.exe /d /c with literal tokens; only int / bool / enum placeholders are allowed (the validator refuses free text)
//   bash / zsh            direct exec when the argv has no shell operator; otherwise bash -c '<literal script>' vaani v1 v2 ... and the
//                         script reads "$1", "$2" (positional parameters, never re-parsed)
//   adb                   adb runs on the host; after "shell" the device's sh joins the words, so each value there is single-quoted for sh
// Every value is checked BEFORE building: declared arg, type, range / enum / anchored pattern, no control or invisible (bidi, zero-width)
// characters, Unicode NFKC-stable (no full-width look-alikes of ; | & $), no leading '-' (option injection) unless the arg allows it, paths
// without '..' segments and without \\server or // device prefixes, length caps.
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.OsAtlas;

public sealed record CommandPlan(string ActionId, string Os, string Shell, string FileName, IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment, string Display, int TimeoutSeconds, string? Script = null);

public sealed record BuildResult(CommandPlan? Plan, string? Code, string? Reason)
{
    public bool Ok => Plan is not null;
    public static BuildResult Fail(string code, string reason) => new(null, code, reason);
}

public static class CommandBuilder
{
    public const int MaxValueLength = 512, MaxPathLength = 400;
    public const string EnvPrefix = "VAANI_ARG_";
    private static readonly HashSet<string> ShellOperators = new(StringComparer.Ordinal) { "|", "&&", "||", ";", ">", ">>", "2>&1", "2>/dev/null", "<" };
    private static readonly Regex Placeholder = new(@"\{\{([a-z][a-z0-9_]*)\}\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Checks every value against the action's argument specs; returns the canonical values (enum spelling, "true"/"false") or a refusal.</summary>
    public static (IReadOnlyDictionary<string, string>? Values, string? Code, string? Reason) CheckArgs(AtlasAction action, IReadOnlyDictionary<string, string>? given)
    {
        given ??= new Dictionary<string, string>();
        var specs = action.Args.ToDictionary(a => a.Name, StringComparer.Ordinal);
        var outv = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in given)
        {
            if (!specs.TryGetValue(k ?? "", out var spec)) return (null, "unknown_arg", $"'{Clip(k, 30)}' is not an argument of {action.Id}");
            if (string.IsNullOrEmpty(v)) { if (spec.Required) return (null, "missing_arg", $"{action.Id} needs {spec.Name} ({spec.Hint})"); continue; }
            var (ok, canon, why) = CheckValue(spec, v);
            if (!ok) return (null, "bad_arg", $"{spec.Name}: {why}");
            outv[k!] = canon!;
        }
        foreach (var s in action.Args.Where(a => a.Required && !outv.ContainsKey(a.Name)))
            return (null, "missing_arg", $"{action.Id} needs {s.Name} ({s.Hint})");
        return (outv, null, null);
    }

    public static (bool Ok, string? Canonical, string? Why) CheckValue(AtlasArg spec, string raw)
    {
        var v = raw;
        if (v.Any(char.IsControl)) return (false, null, "control characters (new line, tab, NUL) are not allowed");
        if (v.Any(TextNormalizer.IsInvisible)) return (false, null, "invisible characters (zero-width, direction marks) are not allowed");
        string nfkc;
        try { nfkc = v.Normalize(NormalizationForm.FormKC); } catch (ArgumentException) { return (false, null, "the text is not valid Unicode"); }
        if (!string.Equals(nfkc, v, StringComparison.Ordinal)) return (false, null, "look-alike (full-width / compatibility) characters are not allowed");
        if (v.Length > (spec.Type == "path" ? MaxPathLength : MaxValueLength)) return (false, null, "the value is too long");
        switch (spec.Type)
        {
            case "int":
                if (!long.TryParse(v.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var n))
                    return (false, null, $"'{Clip(v, 20)}' is not a whole number");
                if ((spec.Min is { } mn && n < mn) || (spec.Max is { } mx && n > mx)) return (false, null, $"{n} is outside {spec.Min}..{spec.Max}");
                return (true, n.ToString(System.Globalization.CultureInfo.InvariantCulture), null);
            case "bool":
                var b = v.Trim().ToLowerInvariant();
                return b is "true" or "false" ? (true, b, null) : (false, null, "must be true or false");
            case "enum":
                var match = spec.Values.FirstOrDefault(x => string.Equals(x, v.Trim(), StringComparison.OrdinalIgnoreCase));
                return match is null ? (false, null, $"must be one of {string.Join(", ", spec.Values)}") : (true, match, null);
            case "path":
                var p = v.Trim();
                if (p.Length == 0) return (false, null, "the path is empty");
                if (p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith("//", StringComparison.Ordinal)) return (false, null, "network and device paths are not allowed");
                if (p.Replace('\\', '/').Split('/').Any(s => s == "..")) return (false, null, "'..' is not allowed in a path");
                if (p.StartsWith('-') && !spec.AllowLeadingDash) return (false, null, "a value may not start with '-'");
                if (spec.Pattern is not null && !SafeMatch(spec.Pattern, p)) return (false, null, "the path does not have the expected form");
                return (true, p, null);
            default: // string
                if (v.StartsWith('-') && !spec.AllowLeadingDash) return (false, null, "a value may not start with '-'");
                if (spec.Pattern is null) return (false, null, "this argument has no pattern, so free text is refused");
                if (!SafeMatch(spec.Pattern, v)) return (false, null, $"'{Clip(v, 40)}' does not have the expected form");
                return (true, v, null);
        }
    }

    private static bool SafeMatch(string pattern, string value)
    {
        try { return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
        catch (RegexMatchTimeoutException) { return false; }
        catch (ArgumentException) { return false; }
    }

    /// <summary>Builds the plan for one variant (which must be a cli variant). Values must come from <see cref="CheckArgs"/>.</summary>
    public static BuildResult Build(AtlasAction action, AtlasVariant variant, IReadOnlyDictionary<string, string>? given)
    {
        if (!variant.IsCommand) return BuildResult.Fail("not_a_command", $"{action.Id} on {variant.Os} is {variant.Method}, not a command");
        var (values, code, reason) = CheckArgs(action, given);
        if (values is null) return BuildResult.Fail(code!, reason!);
        var specs = action.Args.ToDictionary(a => a.Name, StringComparer.Ordinal);
        var display = Display(variant.Argv, values, specs);
        try
        {
            return variant.Shell switch
            {
                "powershell" => Planned(PowerShell(action, variant, values, specs, display)),
                "cmd" => Planned(Cmd(action, variant, values, specs, display)),
                "bash" or "zsh" => Planned(Posix(action, variant, values, specs, display)),
                "adb" => Planned(Adb(action, variant, values, specs, display)),
                _ => Planned(Direct(action, variant, values, specs, display)),
            };
        }
        catch (InvalidOperationException ex) { return BuildResult.Fail("unsafe_template", ex.Message); }
    }

    private static BuildResult Planned(CommandPlan p) => new(p, null, null);

    // ---- per shell ----

    private static CommandPlan Direct(AtlasAction a, AtlasVariant v, IReadOnlyDictionary<string, string> values, Dictionary<string, AtlasArg> specs, string display)
    {
        var argv = v.Argv.Select(el => Substitute(el, values, specs, (spec, val) => val)).Where(x => x is not null).Select(x => x!).ToList();
        return new CommandPlan(a.Id, v.Os, v.Shell, argv[0], argv.Skip(1).ToList(), new Dictionary<string, string>(), display, v.TimeoutS);
    }

    private static CommandPlan PowerShell(AtlasAction a, AtlasVariant v, IReadOnlyDictionary<string, string> values, Dictionary<string, AtlasArg> specs, string display)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        var parts = new List<string>();
        foreach (var el in v.Argv)
        {
            var s = Substitute(el, values, specs, (spec, val) =>
            {
                switch (spec.Type)
                {
                    case "path":
                    case "string":
                        var name = EnvPrefix + spec.Name.ToUpperInvariant();
                        env[name] = val;
                        return "$env:" + name;
                    case "bool": return val == "true" ? "$true" : "$false";
                    case "enum": return "'" + val + "'";          // enum values are [A-Za-z0-9_.:+-] only (validator)
                    default: return val;                         // int: digits and sign only
                }
            });
            if (s is not null) parts.Add(s);
        }
        var script = "$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[System.Text.Encoding]::UTF8; " + string.Join(' ', parts);
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return new CommandPlan(a.Id, v.Os, v.Shell, "powershell.exe", new[] { "-NoProfile", "-NonInteractive", "-NoLogo", "-EncodedCommand", encoded }, env, display,
            v.TimeoutS, script);
    }

    private static CommandPlan Cmd(AtlasAction a, AtlasVariant v, IReadOnlyDictionary<string, string> values, Dictionary<string, AtlasArg> specs, string display)
    {
        var argv = v.Argv.Select(el => Substitute(el, values, specs, (spec, val) => spec.Type is "path" or "string"
            ? throw new InvalidOperationException("cmd.exe variants cannot take free-text values")
            : val)).Where(x => x is not null).Select(x => x!).ToList();
        return new CommandPlan(a.Id, v.Os, v.Shell, "cmd.exe", new[] { "/d", "/c" }.Concat(argv).ToList(), new Dictionary<string, string>(), display, v.TimeoutS);
    }

    private static CommandPlan Posix(AtlasAction a, AtlasVariant v, IReadOnlyDictionary<string, string> values, Dictionary<string, AtlasArg> specs, string display)
    {
        if (!v.Argv.Any(el => ShellOperators.Contains(el))) return Direct(a, v, values, specs, display);
        var positional = new List<string>();
        var parts = new List<string>();
        foreach (var el in v.Argv)
        {
            var s = Substitute(el, values, specs, (spec, val) =>
            {
                if (spec.Type is "path" or "string") { positional.Add(val); return "\"$" + positional.Count + "\""; }
                return val;
            });
            if (s is not null) parts.Add(s);
        }
        var script = string.Join(' ', parts);
        var shell = v.Shell == "zsh" ? "/bin/zsh" : "/bin/bash";
        return new CommandPlan(a.Id, v.Os, v.Shell, shell, new[] { "-c", script, "vaani" }.Concat(positional).ToList(), new Dictionary<string, string>(), display, v.TimeoutS, script);
    }

    private static CommandPlan Adb(AtlasAction a, AtlasVariant v, IReadOnlyDictionary<string, string> values, Dictionary<string, AtlasArg> specs, string display)
    {
        var argv = new List<string>();
        var afterShell = false;
        foreach (var el in v.Argv)
        {
            var s = Substitute(el, values, specs, (spec, val) => afterShell && spec.Type is "path" or "string" ? ShSingleQuote(val) : val);
            if (s is null) continue;
            argv.Add(s);
            if (el == "shell") afterShell = true;
        }
        if (argv.Count == 0 || argv[0] != "adb") throw new InvalidOperationException("an adb variant must start with \"adb\"");
        return new CommandPlan(a.Id, v.Os, v.Shell, "adb", argv.Skip(1).ToList(), new Dictionary<string, string>(), display, v.TimeoutS);
    }

    // ---- OA decision B (owner 2026-12-14): an ADMIN variant started through the Windows consent prompt (UAC, verb "runas") ----
    // ShellExecute cannot hand the child an environment, so a value cannot travel as $env:VAANI_ARG_*. The elevated plan is ALWAYS one PowerShell
    // script (-EncodedCommand): the atlas's literal tokens, int / bool / enum values (validated) and path / string values as single-quoted PowerShell
    // literals ONLY when the value consists of a conservative character set (letters, digits, space and _ . , : @ \ / ( ) + = -; no quote of any kind,
    // so no literal can be closed). Anything else is refused (the person then runs it in an admin terminal themselves). A non-PowerShell variant is
    // run with the call operator & 'exe' 'arg' ... (every token single-quoted). The script writes everything the command prints into ONE temp file
    // that Vaani created a fresh name for (the only way to read output back from an elevated process) and exits with the command's exit code.

    private static readonly Regex ElevatedSafeValue = new(@"^[A-Za-z0-9 _.,:@\\/()+=-]{1,400}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>True when a path / string value may be written as a single-quoted literal into an elevated script.</summary>
    public static bool IsElevatedSafeValue(string? v) => v is { Length: > 0 } && ElevatedSafeValue.IsMatch(v);

    /// <summary>A single-quoted PowerShell literal (every ASCII and typographic single quote doubled). Callers pass checked values only.</summary>
    public static string PsQuote(string value) =>
        "'" + value.Replace("'", "''").Replace("‘", "‘‘").Replace("’", "’’").Replace("‚", "‚‚").Replace("‛", "‛‛") + "'";

    /// <summary>The plan of an admin / root variant on Windows, started through the OS consent prompt by an <see cref="IElevatedRunner"/>.
    /// <paramref name="outputFile"/> = a fresh temp file the script writes its output into (no control characters).</summary>
    public static BuildResult BuildElevated(AtlasAction action, AtlasVariant variant, IReadOnlyDictionary<string, string>? given, string outputFile)
    {
        if (!variant.IsCommand) return BuildResult.Fail("not_a_command", $"{action.Id} on {variant.Os} is {variant.Method}, not a command");
        if (variant.Shell is not ("powershell" or "none" or "cmd")) return BuildResult.Fail("explain_only", $"{action.Id}: only Windows commands can be started as administrator here");
        if (string.IsNullOrWhiteSpace(outputFile) || outputFile.Any(char.IsControl)) return BuildResult.Fail("unsafe_template", "no safe output file");
        var (values, code, reason) = CheckArgs(action, given);
        if (values is null) return BuildResult.Fail(code!, reason!);
        var specs = action.Args.ToDictionary(a => a.Name, StringComparer.Ordinal);
        var display = Display(variant.Argv, values, specs);
        try
        {
            string inner;
            if (variant.Shell == "powershell")
            {
                var parts = new List<string>();
                foreach (var el in variant.Argv)
                {
                    var s = Substitute(el, values, specs, (spec, val) => spec.Type switch
                    {
                        "path" or "string" => IsElevatedSafeValue(val) ? PsQuote(val) : throw new InvalidOperationException($"{spec.Name} has characters that cannot be passed to an administrator process safely"),
                        "bool" => val == "true" ? "$true" : "$false",
                        "enum" => "'" + val + "'",
                        _ => val,
                    });
                    if (s is not null) parts.Add(s);
                }
                inner = string.Join(' ', parts);
            }
            else
            {
                var argv = new List<string>();
                if (variant.Shell == "cmd") argv.AddRange(new[] { "cmd.exe", "/d", "/c" });
                foreach (var el in variant.Argv)
                {
                    var s = Substitute(el, values, specs, (spec, val) => spec.Type is "path" or "string"
                        ? (variant.Shell == "cmd" ? throw new InvalidOperationException("cmd.exe variants cannot take free-text values")
                            : IsElevatedSafeValue(val) ? val : throw new InvalidOperationException($"{spec.Name} has characters that cannot be passed to an administrator process safely"))
                        : val);
                    if (s is not null) argv.Add(s);
                }
                if (argv.Count == 0) throw new InvalidOperationException("empty command");
                inner = "& " + string.Join(' ', argv.Select(PsQuote));
            }
            var script = "$ProgressPreference='SilentlyContinue'; $o=" + PsQuote(outputFile) + "; $c=0; "
                + "try { & { " + inner + " } *>&1 | Out-File -LiteralPath $o -Encoding utf8 -Width 200; if ($LASTEXITCODE) { $c = $LASTEXITCODE } } "
                + "catch { ($_ | Out-String) | Out-File -LiteralPath $o -Append -Encoding utf8; $c = 1 }; exit $c";
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            return Planned(new CommandPlan(action.Id, variant.Os, "powershell", "powershell.exe",
                new[] { "-NoProfile", "-NonInteractive", "-NoLogo", "-WindowStyle", "Hidden", "-EncodedCommand", encoded }, new Dictionary<string, string>(), display,
                variant.TimeoutS, script));
        }
        catch (InvalidOperationException ex) { return BuildResult.Fail("unsafe_template", ex.Message); }
    }

    /// <summary>sh quoting: 'value' with every ' written as '\'' (the only safe universal form).</summary>
    public static string ShSingleQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>Replaces the placeholders of ONE argv element. An element that is only an OPTIONAL placeholder with no value is dropped (null).
    /// A path / string placeholder concatenated with other text is refused (the validator forbids it; this is defence in depth).</summary>
    private static string? Substitute(string el, IReadOnlyDictionary<string, string> values, Dictionary<string, AtlasArg> specs, Func<AtlasArg, string, string> render)
    {
        var ms = Placeholder.Matches(el);
        if (ms.Count == 0) return el;
        var whole = ms.Count == 1 && ms[0].Length == el.Length;
        var sb = new StringBuilder();
        var last = 0;
        foreach (Match m in ms)
        {
            var name = m.Groups[1].Value;
            if (!specs.TryGetValue(name, out var spec)) throw new InvalidOperationException($"placeholder {name} is not declared");
            if (!whole && spec.Type is "path" or "string") throw new InvalidOperationException($"{name} would be concatenated into a larger argument");
            if (!values.TryGetValue(name, out var val))
            {
                if (whole) return null;   // optional and not given: the element disappears
                throw new InvalidOperationException($"{name} has no value");
            }
            sb.Append(el, last, m.Index - last).Append(render(spec, val));
            last = m.Index + m.Length;
        }
        sb.Append(el, last, el.Length - last);
        return sb.ToString();
    }

    /// <summary>The command as the person sees it in the confirmation: values in place (quoted when they contain spaces), sensitive ones masked.</summary>
    public static string Display(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, AtlasArg> specs)
    {
        var parts = new List<string>();
        foreach (var el in argv)
        {
            var missing = false;
            var s = Placeholder.Replace(el, m =>
            {
                var name = m.Groups[1].Value;
                if (!values.TryGetValue(name, out var val)) { missing = true; return ""; }
                if (specs.TryGetValue(name, out var sp) && sp.Sensitive) return "****";
                return val.Contains(' ') ? "\"" + val + "\"" : val;
            });
            if (missing && s.Length == 0) continue;
            parts.Add(s);
        }
        return string.Join(' ', parts);
    }

    private static string Clip(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max];
}
