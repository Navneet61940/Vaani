// Ported from the earlier prototype core/reflex-lane.mjs lines 54-80 (SentenceStream), behaviour kept intact:
// a sentence ends at . ! ? or the Hindi danda that is FOLLOWED by white space (so "3." can still become "3.14");
// a short form ("e.g.", "Dr.", "No.", a single letter) does not end one; a sentence is at least MinChars long, so a
// short "Yes." waits and joins the next sentence; <think>...</think> text is never emitted.
using System.Text.RegularExpressions;

namespace VAANI.Brain.Reflex;

public sealed class SentenceStream
{
    private static readonly Regex Closed = new(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Open = new(@"<think>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex OpenTail = new(@"<think>[\s\S]*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EndRx = new(@"[.!?।]+[""')\]]*(?=\s)", RegexOptions.Compiled);
    private static readonly Regex Abbrev = new(@"(?:\b(?:e\.g|i\.e|dr|mr|mrs|ms|vs|etc|no|st|inc|ltd|jr|sr)|\b[A-Za-z])\.$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    private readonly int _min;
    private string _buf = string.Empty;

    public SentenceStream(int minChars = 12) { _min = minChars; }

    /// <summary>Number of sentences emitted so far.</summary>
    public int Count { get; private set; }

    /// <summary>Feed one token piece; returns the sentences that became complete with it.</summary>
    public IReadOnlyList<string> Feed(string? piece)
    {
        var output = new List<string>();
        if (string.IsNullOrEmpty(piece)) return output;
        _buf += piece;
        _buf = Closed.Replace(_buf, string.Empty);
        var hold = string.Empty;
        var open = Open.Match(_buf);
        if (open.Success) { hold = _buf[open.Index..]; _buf = _buf[..open.Index]; }

        var from = Math.Max(0, _min - 1);
        while (true)
        {
            if (from > _buf.Length) break;
            var m = EndRx.Match(_buf, from);
            if (!m.Success) break;
            var end = m.Index + m.Length;
            var sent = _buf[..end];
            if (Abbrev.IsMatch(sent)) { from = end; continue; }
            var clean = Spaces.Replace(sent, " ").Trim();
            _buf = _buf[end..].TrimStart();
            from = Math.Max(0, _min - 1);
            if (clean.Length > 0 && HasContent(clean)) { output.Add(clean); Count++; }
        }
        _buf += hold;
        return output;
    }

    /// <summary>Returns what is left (never thinking text) and resets the buffer.</summary>
    public IReadOnlyList<string> End()
    {
        var rest = Spaces.Replace(OpenTail.Replace(_buf, string.Empty), " ").Trim();
        _buf = string.Empty;
        if (rest.Length > 0 && HasContent(rest)) { Count++; return new[] { rest }; }
        return Array.Empty<string>();
    }

    /// <summary>Alias of End().</summary>
    public IReadOnlyList<string> Flush() => End();

    private static bool HasContent(string s)
    {
        foreach (var c in s)
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || (c >= 'ऀ' && c <= 'ॿ')) return true;
        return false;
    }
}
