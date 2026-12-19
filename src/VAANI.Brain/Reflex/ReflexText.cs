// Shared normaliser for the reflex lane. Ported from the earlier prototype core/reflex-lane.mjs line 27 (`norm`), changed to be
// token based: .NET \b does not treat Devanagari vowel signs (category Mc) as word characters, so a regex
// filler-strip would cut Hindi words. Fillers are removed token by token instead.
using System.Text;

namespace VAANI.Brain.Reflex;

internal static class ReflexText
{
    // forms of address / politeness words that never change what a social or clock turn is (please|plz|ji|yaar|dear)
    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal)
    {
        "vaani", "vani", "vaanee", "please", "plz", "pls", "ji", "yaar", "dear",
        "वाणी", "वाणी", "प्लीज़", "प्लीज", "जी", "यार",
    };

    private const int MaxChars = 60;
    private const int MaxTokens = 8;

    public static bool HasDevanagari(string s)
    {
        foreach (var c in s) if (c >= 'ऀ' && c <= 'ॿ') return true;
        return false;
    }

    /// <summary>Lower-cased, punctuation (incl. danda and apostrophes) turned into spaces, fillers dropped. Null when empty or too long to be a reflex turn.</summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxChars) return null;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.ToLowerInvariant())
        {
            if (ch is '​' or '‌' or '‍' or '﻿') continue;
            if (char.IsPunctuation(ch) || char.IsSymbol(ch) || ch == '।' || ch == '॥') sb.Append(' ');
            else sb.Append(ch);
        }
        var tokens = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => !Fillers.Contains(t)).ToList();
        if (tokens.Count == 0 || tokens.Count > MaxTokens) return null;
        return string.Join(' ', tokens);
    }
}
