namespace VAANI.Agents.Build;

/// <summary>Why a developer tool was refused. <see cref="None"/> means it is allowed.</summary>
public enum DevToolRefusal { None, NotAllowed, NotABareToolName, Empty }

/// <summary>Typed answer of the dev-tool allowlist. Never an exception string.</summary>
/// <param name="Canonical">Normalised bare tool name (lower-case, no .exe) when it is a valid bare name; otherwise empty.</param>
public sealed record DevToolDecision(bool Allowed, DevToolRefusal Refusal, string Canonical, string Reason);

/// <summary>
/// SEC-07: explicit, user-controlled allowlist of developer tools the agents may launch. The user setting
/// <c>devtools.allowed</c> (comma/semicolon separated bare names) ADDS tools to the defaults (dotnet, git).
/// Only bare tool names are ever accepted: any path form (<c>C:\x\node.exe</c>, <c>../node</c>) is refused, so a
/// planted executable cannot ride on an allowed name. <c>NODE</c>, <c>Node.EXE</c> normalise to <c>node</c>.
/// </summary>
public sealed class DevToolPolicy
{
    public const string SettingKey = "devtools.allowed";

    public static readonly IReadOnlyList<string> DefaultTools = new[] { "dotnet", "git" };

    private static readonly string[] ExecSuffixes = { ".exe", ".cmd", ".bat", ".com" };

    private readonly HashSet<string> _allowed;

    public static DevToolPolicy Default { get; } = new(Array.Empty<string>());

    private DevToolPolicy(IEnumerable<string> extra)
    {
        _allowed = new HashSet<string>(DefaultTools, StringComparer.OrdinalIgnoreCase);
        foreach (var e in extra)
        {
            var n = Normalise(e, out var bare);
            if (bare && n.Length > 0) _allowed.Add(n);   // entries that are paths / junk are ignored, never trusted
        }
    }

    /// <summary>Builds a policy from the raw value of the <c>devtools.allowed</c> setting (null/empty = defaults only).</summary>
    public static DevToolPolicy FromSetting(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? Default
            : new DevToolPolicy(value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public IReadOnlyCollection<string> Allowed => _allowed;

    public DevToolDecision Check(string? tool)
    {
        if (string.IsNullOrWhiteSpace(tool))
            return new DevToolDecision(false, DevToolRefusal.Empty, string.Empty, "No tool name given.");
        var n = Normalise(tool, out var bare);
        if (!bare)
            return new DevToolDecision(false, DevToolRefusal.NotABareToolName, string.Empty,
                "Only a bare tool name is accepted (no path, spaces or shell characters); add allowed tools in the user setting 'devtools.allowed'.");
        if (!_allowed.Contains(n))
            return new DevToolDecision(false, DevToolRefusal.NotAllowed, n,
                $"Tool '{n}' is not allowed. The user controls the list in the setting 'devtools.allowed' (default: {string.Join(", ", DefaultTools)}).");
        return new DevToolDecision(true, DevToolRefusal.None, n, "Allowed.");
    }

    /// <summary>Lower-cases, strips one executable suffix; <paramref name="bare"/> is false for anything that is not a plain name.</summary>
    private static string Normalise(string? raw, out bool bare)
    {
        bare = false;
        var s = (raw ?? string.Empty).Trim();
        if (s.Length == 0) return string.Empty;
        foreach (var c in s)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                return s.ToLowerInvariant();
        if (s.StartsWith('.') || s.Contains("..")) return s.ToLowerInvariant();
        s = s.ToLowerInvariant();
        foreach (var suf in ExecSuffixes)
            if (s.Length > suf.Length && s.EndsWith(suf, StringComparison.Ordinal)) { s = s[..^suf.Length]; break; }
        bare = s.Length > 0;
        return s;
    }
}
