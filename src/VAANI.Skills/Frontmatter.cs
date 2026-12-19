// SKILL.md / command / agent frontmatter (agentskills.io + Claude plugin conventions): "---\nname: x\ndescription: y\n---\nbody".
// Flat keys; quoted, folded (>) and literal (|) values, continuation lines, simple "- item" lists (joined with "; "); nested maps are ignored.
// Ported from skill pack core/skill-library.mjs parseFrontmatter. Never throws.
using System.Text.RegularExpressions;

namespace VAANI.Skills;

public sealed record FrontmatterResult(IReadOnlyDictionary<string, string> Meta, string Body, bool HadFrontmatter);

public static partial class Frontmatter
{
    [GeneratedRegex(@"\A---[ \t]*\n([\s\S]*?)\n---[ \t]*(?:\n|\z)")]
    private static partial Regex Block();

    [GeneratedRegex(@"^([A-Za-z_][\w-]*):[ \t]*(.*)$")]
    private static partial Regex KeyValue();

    public static FrontmatterResult Parse(string? text)
    {
        var src = (text ?? "").TrimStart('﻿').Replace("\r\n", "\n").Replace('\r', '\n');
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var m = Block().Match(src);
        if (!m.Success) return new(meta, src, false);
        var lines = m.Groups[1].Value.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var kv = KeyValue().Match(lines[i]);
            if (!kv.Success) continue;
            var key = kv.Groups[1].Value;
            var v = kv.Groups[2].Value.Trim();
            var cont = new List<string>();
            while (i + 1 < lines.Length && (lines[i + 1].Length > 0 && (lines[i + 1][0] == ' ' || lines[i + 1][0] == '\t' || lines[i + 1].StartsWith("- ", StringComparison.Ordinal)) || lines[i + 1].Trim().Length == 0 && i + 2 < lines.Length && !KeyValue().IsMatch(lines[i + 2]) && lines[i + 2].Length > 0 && (lines[i + 2][0] == ' ' || lines[i + 2][0] == '\t')))
                cont.Add(lines[++i]);
            string? value;
            if (v.Length > 0 && (v[0] == '>' || v[0] == '|') && v.Length <= 2)
                value = v[0] == '>' ? string.Join(' ', cont.Select(l => l.Trim()).Where(l => l.Length > 0)) : string.Join('\n', cont.Select(l => l.StartsWith("  ", StringComparison.Ordinal) ? l[2..] : l.Trim())).Trim();
            else if (v.Length == 0 && cont.Count > 0)
            {
                // a "- item" list becomes "a; b"; a nested map (metadata:, allowed-tools: with keys) is not needed and is skipped
                var items = cont.Select(l => l.Trim()).Where(l => l.StartsWith("- ", StringComparison.Ordinal)).Select(l => Unquote(l[2..].Trim())).Where(l => l.Length > 0 && !l.Contains(": ", StringComparison.Ordinal)).ToList();
                value = items.Count > 0 ? string.Join("; ", items) : null;
            }
            else
            {
                if (cont.Count > 0 && v.Length > 0 && v[0] != '"' && v[0] != '\'') v = string.Join(' ', new[] { v }.Concat(cont.Select(l => l.Trim()).Where(l => l.Length > 0)));
                else if (cont.Count > 0) v = string.Join(' ', new[] { v }.Concat(cont.Select(l => l.Trim()))).Trim();
                value = Unquote(v);
            }
            if (value is not null) meta[key] = value.Trim();
        }
        return new(meta, src[m.Length..], true);
    }

    private static string Unquote(string v)
    {
        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"')
            return v[1..^1].Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\");
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return v[1..^1].Replace("''", "'");
        if (v.Length >= 1 && (v[0] == '"' || v[0] == '\'')) return v.Trim('"', '\'');
        return v;
    }

    /// <summary>agentskills.io name rule: 1-64 chars, a-z 0-9 and single hyphens, no hyphen at either end.</summary>
    public static bool IsValidName(string? name) =>
        name is { Length: >= 1 and <= 64 } n && n.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') && n[0] != '-' && n[^1] != '-' && !n.Contains("--", StringComparison.Ordinal);

    /// <summary>"SearchFit SEO" -> "searchfit-seo" (max 60 chars).</summary>
    public static string Slug(string? s)
    {
        var sb = new System.Text.StringBuilder();
        var dash = false;
        foreach (var ch in (s ?? "").ToLowerInvariant())
        {
            if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9')) { sb.Append(ch); dash = false; }
            else if (!dash && sb.Length > 0) { sb.Append('-'); dash = true; }
            if (sb.Length >= 60) break;
        }
        return sb.ToString().Trim('-');
    }

    /// <summary>The first paragraph of a body that reads like a sentence (headings removed), at most 300 chars; "" when none.</summary>
    public static string FirstParagraph(string body)
    {
        foreach (var para in body.Replace("\r\n", "\n").Split("\n\n"))
        {
            var t = Regex.Replace(Regex.Replace(para, @"^#.*$", "", RegexOptions.Multiline), @"\s+", " ").Trim();
            if (t.Length > 30) return t.Length > 300 ? t[..300] : t;
        }
        return "";
    }
}
