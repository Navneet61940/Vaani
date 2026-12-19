// Text bounding for the conversation engine (W3Aa). Model output and user text are untrusted: control characters, bidi overrides,
// zero-width characters and lone surrogates are removed, whitespace runs collapse to one space, then the length is checked or cut.
using System.Text;

namespace VAANI.Brain.Conversation;

public static class ConversationText
{
    /// <summary>Cleaned text, or null when the cleaned text is longer than <paramref name="max"/> (strict fields: never cut silently).</summary>
    public static string? CleanStrict(string? s, int max)
    {
        var c = Clean(s, max + 1);
        return c.Length > max ? null : c;
    }

    /// <summary>Cleaned text cut to at most <paramref name="max"/> UTF-16 units (explanatory fields only). Never ends on half a surrogate pair.</summary>
    public static string Clip(string? s, int max) => Clean(s, max);

    /// <summary>A snake_case identifier: starts with a-z, then a-z / 0-9 / '_', at most <paramref name="max"/> chars.</summary>
    public static bool IsIdentifier(string? s, int max = 40)
    {
        if (string.IsNullOrEmpty(s) || s.Length > max || s[0] is < 'a' or > 'z') return false;
        foreach (var ch in s)
            if (ch is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')) return false;
        return true;
    }

    private static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s) || max <= 0) return "";
        var sb = new StringBuilder(Math.Min(s.Length, max));
        var pendingSpace = false;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    if (!Append(sb, ref pendingSpace, max, ch, s[i + 1])) break;
                    i++;
                }
                continue;   // lone high surrogate: dropped
            }
            if (char.IsLowSurrogate(ch)) continue;   // lone low surrogate: dropped
            if (char.IsWhiteSpace(ch)) { pendingSpace = sb.Length > 0; continue; }
            if (char.IsControl(ch) || IsInvisible(ch)) continue;
            if (!Append(sb, ref pendingSpace, max, ch, null)) break;
        }
        return sb.ToString();
    }

    private static bool Append(StringBuilder sb, ref bool pendingSpace, int max, char a, char? b)
    {
        var need = (pendingSpace ? 1 : 0) + (b is null ? 1 : 2);
        if (sb.Length + need > max) return false;
        if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
        sb.Append(a);
        if (b is char c) sb.Append(c);
        return true;
    }

    // zero-width, bidi embedding / override / isolate marks and the BOM: invisible text that can hide or reorder words
    private static bool IsInvisible(char ch) =>
        ch is >= '​' and <= '‏' or >= '‪' and <= '‮' or >= '⁦' and <= '⁩' or '﻿' or '⁠';
}
