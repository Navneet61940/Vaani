// A skill's text as LOWER-AUTHORITY DATA for one turn / work item: frontmatter stripped, capped, and neutralised. Chat-template control tokens
// (<|im_start|>, [INST], <<SYS>>, <think>), invisible / bidi-override characters and control characters are removed so the text cannot pose as
// a system or role boundary. It stays the skill's own words otherwise: the prompt says it is guidance from an imported skill that never grants
// permission, and the runtime holds every act planned under a skill for the person's yes (VaaniRuntime), whatever the text claims.
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Skills;

public static partial class GuidanceText
{
    [GeneratedRegex(@"<\|[^|>\n]{0,40}\|>|</?think>|\[/?INST\]|<</?SYS>>|</?s>|<\|endoftext\|>", RegexOptions.IgnoreCase)]
    private static partial Regex ControlTokens();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyBlankLines();

    /// <summary>The neutralised body of a skill file (no frontmatter), clipped at a paragraph / line boundary to <paramref name="maxChars"/>.</summary>
    public static (string Text, bool Clipped) Prepare(string fileText, int maxChars)
    {
        var body = Frontmatter.Parse(fileText).Body;
        var t = Neutralise(body).Trim();
        if (maxChars < 200) maxChars = 200;
        if (t.Length <= maxChars) return (t, false);
        var cut = t[..maxChars];
        var at = Math.Max(cut.LastIndexOf("\n\n", StringComparison.Ordinal), cut.LastIndexOf('\n'));
        var kept = (at > maxChars * 0.6 ? cut[..at] : cut).TrimEnd();
        if (kept.Length > 0 && char.IsHighSurrogate(kept[^1])) kept = kept[..^1];
        return (kept + "\n[... skill text clipped ...]", true);
    }

    public static string Neutralise(string text)
    {
        var s = ControlTokens().Replace((text ?? "").Replace("\r\n", "\n").Replace('\r', '\n'), "");
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c == '\n' || c == '\t') { sb.Append(c); continue; }
            if (char.IsControl(c)) continue;
            if (c is >= '​' and <= '‏' || c is >= '‪' and <= '‮' || c is >= '⁦' and <= '⁩' || c == '﻿') continue;
            sb.Append(c);
        }
        return ManyBlankLines().Replace(sb.ToString(), "\n\n");
    }
}

/// <summary>Finds the skill pack skills folder on this PC (a folder with index.json and packs\). Reads nothing else (no database, no secrets).</summary>
public static class SkillPackLocator
{
    public const string EnvVar = "VAANI_SKILLPACK_SKILLS";

    public static bool IsSkillPackSkillsFolder(string? dir)
    {
        try { return !string.IsNullOrWhiteSpace(dir) && Directory.Exists(Path.Combine(dir, "packs")) && File.Exists(Path.Combine(dir, "index.json")); }
        catch (Exception) { return false; }
    }

    /// <summary>Candidates in order: env VAANI_SKILLPACK_SKILLS; next to Vaani (every parent of the app folder: &lt;parent&gt;\SkillPacks\skills, so a
    /// sibling checkout of the Vaani repo is found); %USERPROFILE%\SkillPacks\skills; &lt;drive&gt;:\SkillPacks\skills on fixed drives.</summary>
    public static IEnumerable<string> Candidates(Func<string, string?> env, string? appBase, bool includeDrives = true)
    {
        if (env(EnvVar) is { Length: > 0 } e) yield return e;
        var dir = string.IsNullOrWhiteSpace(appBase) ? null : new DirectoryInfo(appBase);
        for (var i = 0; dir is not null && i < 8; i++, dir = dir.Parent)
        {
            yield return Path.Combine(dir.FullName, "SkillPacks", "skills");
            yield return Path.Combine(dir.FullName, "SkillPacks", "skills");
        }
        if (env("USERPROFILE") is { Length: > 0 } home) yield return Path.Combine(home, "SkillPacks", "skills");
        if (!includeDrives) yield break;
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); } catch (Exception) { yield break; }
        foreach (var d in drives)
        {
            bool ok;
            try { ok = d.DriveType == DriveType.Fixed && d.IsReady; } catch (Exception) { ok = false; }
            if (ok) yield return Path.Combine(d.RootDirectory.FullName, "SkillPacks", "skills");
        }
    }

    public static string? Find(Func<string, string?> env, string? appBase, IReadOnlyList<string>? overrideCandidates = null)
    {
        var list = overrideCandidates ?? Candidates(env, appBase);
        foreach (var c in list)
        {
            if (!IsSkillPackSkillsFolder(c)) continue;
            try { return Path.GetFullPath(c); } catch (Exception) { }
        }
        return null;
    }
}
