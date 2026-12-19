using System.Globalization;

namespace VAANI.App.Interact;

/// <summary>Wave 7 (EXD-04): the work title was cut with <c>Goal[..60]</c>, which can split an emoji. Cuts text to a length without ever splitting a surrogate pair or a grapheme (an emoji with a skin tone, a letter with its combining mark).</summary>
public static class TextCut
{
    /// <summary>At most <paramref name="maxChars"/> UTF-16 units, ending on a text-element boundary.</summary>
    public static string Cut(string text, int maxChars)
    {
        if (text is null || text.Length <= maxChars) return text ?? "";
        var end = 0;
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            var next = e.ElementIndex + ((string)e.Current).Length;
            if (next > maxChars) break;
            end = next;
        }
        return text[..end];
    }

    /// <summary>2026-12-14 (FW work class: work titles ended "…covering." / "…authenticatio."): at most <paramref name="maxChars"/> characters made of WHOLE
    /// words; a shortened text ends with "…" (counted in the limit). A first word longer than the limit is cut on a text-element boundary. Trailing
    /// spaces and sentence punctuation are dropped.</summary>
    public static string CutAtWord(string? text, int maxChars)
    {
        var t = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        t = t.TrimEnd('.', '।', ',', ';', ':', ' ');
        if (t.Length <= maxChars || maxChars < 2) return t;
        var head = Cut(t, maxChars - 1);
        var space = head.LastIndexOf(' ');
        if (space > 0 && head.Length < t.Length && t[head.Length] != ' ') head = head[..space];   // the cut fell inside a word: drop that word
        head = head.TrimEnd('.', '।', ',', ';', ':', '-', ' ', '/');
        return head + "…";
    }
}
