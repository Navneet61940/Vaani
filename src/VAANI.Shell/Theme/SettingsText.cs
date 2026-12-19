// SU 2026-12-14: text helpers of the redesigned Settings: the search-box matcher (Settings and the skills library) and the plain pack texts.
// They live with the other text code (Theme) - the view-models only call them; nothing here routes on what a person says to Vaani.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using VAANI.Core.Skills;

namespace VAANI.Shell.Theme;

/// <summary>Text matching for the search box: case-insensitive, punctuation-blind, tolerant of the common Roman-Hindi spelling variants
/// (doubled letters, w/v, z/j), and nukta-blind for Devanagari. Every query word must appear somewhere (AND).</summary>
public static class SettingsSearch
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        char prev = '\0';
        foreach (var raw in text.ToLowerInvariant())
        {
            var c = raw;
            if (c == '़') continue;                                         // Devanagari nukta: ज़ = ज
            if (char.IsPunctuation(c) || char.IsSymbol(c)) c = ' ';
            if (c == 'w') c = 'v';
            if (c == 'z') c = 'j';
            if (char.IsWhiteSpace(c)) c = ' ';
            if (c == prev && c != ' ' && c < 128) continue;                     // "awaaz" = "awaz", "bhasha" stays
            if (c == ' ' && prev == ' ') continue;
            sb.Append(c); prev = c;
        }
        return sb.ToString().Trim();
    }

    public static IReadOnlyList<string> Words(string? query) =>
        Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static bool Matches(string normalizedHaystack, IReadOnlyList<string> words) =>
        words.Count > 0 && words.All(w => normalizedHaystack.Contains(w, StringComparison.Ordinal));
}

public static class SkillText
{
    public static string Size(long bytes) => bytes <= 0 ? "-" : bytes < 1024 * 1024
        ? (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB"
        : (bytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.InvariantCulture) + " MB";

    /// <summary>"26 skills · 2 commands · 1 agent" (zero counts left out; skills always shown).</summary>
    public static string Counts(SkillPackInfo p)
    {
        var parts = new List<string> { UiText.Format(p.Skills == 1 ? "skills.count.skill" : "skills.count.skills", p.Skills) };
        if (p.Commands > 0) parts.Add(UiText.Format(p.Commands == 1 ? "skills.count.command" : "skills.count.commands", p.Commands));
        if (p.Agents > 0) parts.Add(UiText.Format(p.Agents == 1 ? "skills.count.agent" : "skills.count.agents", p.Agents));
        return string.Join(" · ", parts);
    }

    /// <summary>"has 2 scripts, 1 hook, 1 tool server" or "" (these are listed but never run without asking).</summary>
    public static string RunnableParts(SkillPackInfo p)
    {
        var parts = new List<string>();
        if (p.Scripts > 0) parts.Add(UiText.Format(p.Scripts == 1 ? "skills.count.script" : "skills.count.scripts", p.Scripts));
        if (p.Hooks > 0) parts.Add(UiText.Format(p.Hooks == 1 ? "skills.count.hook" : "skills.count.hooks", p.Hooks));
        if (p.McpServers > 0) parts.Add(UiText.Format(p.McpServers == 1 ? "skills.count.mcp1" : "skills.count.mcp", p.McpServers));
        return parts.Count == 0 ? "" : UiText.Format("skills.runnable", string.Join(", ", parts));
    }

    public static bool IsFromSkillPack(string? source) => source?.Contains("skillpack", StringComparison.OrdinalIgnoreCase) == true;
}


/// <summary>Orders names the way people read them: "pack 2" before "pack 10", case-insensitive.</summary>
public sealed class NaturalNameComparer : IComparer<string>
{
    public static readonly NaturalNameComparer Instance = new();
    public int Compare(string? x, string? y)
    {
        x ??= ""; y ??= "";
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsDigit(x[i])) i++;
                while (j < y.Length && char.IsDigit(y[j])) j++;
                var a = x[si..i].TrimStart('0'); var b = y[sj..j].TrimStart('0');
                if (a.Length != b.Length) return a.Length.CompareTo(b.Length);
                var c = string.CompareOrdinal(a, b);
                if (c != 0) return c;
            }
            else
            {
                var c = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}